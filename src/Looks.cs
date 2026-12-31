using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using DiceKingdoms.Game;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Unity.Mathematics;
using Object = UnityEngine.Object;

namespace Seasons;

// Everything the season changes on screen. Only looks: the harvest is in Yields and follows the turn alone.
// The looks follow the turn a little late: a new season starts showing when the dice are done and the island is in view
// again (the build phase), and then it comes on over several seconds.
internal static class Looks
{
    static readonly int Palette = Shader.PropertyToID("_ColorPalette");
    static readonly Regex TurnText = new(@"^\s*(?:<[^>]+>)*\s*(Turn|Хід|Ход|Tour|Runde|Turno|Tura|Kolo)\b", RegexOptions.IgnoreCase);
    public const float BlendSeconds = 8f;

    // What a renderer is, for its palette: ground or firs, on a green or a snow island, or a Viking building.
    internal enum Kind { Ground, Firs, SnowGround, SnowFirs, VikingBuilding }

    // One palette texture per game palette and kind; its colours are eased from one season to the next.
    sealed class Live
    {
        public Texture2D Source, Tex;
        public Kind Kind;
        public Color[] Base, From, To, Now;
    }

    static readonly Dictionary<(IntPtr, Kind), Live> Lives = new();
    static readonly Dictionary<IntPtr, (Renderer R, IntPtr Material, Texture Source)> Buildings = new();
    static readonly HashSet<IntPtr> Ours = new();
    static readonly MaterialPropertyBlock Block = new();
    static readonly List<(Light Light, Color Colour, float Intensity)> Suns = new();
    static SeasonKind? _preview;
    static int _previewTurn = 1, _visualTurn;
    static SeasonKind? _applied;
    static int _appliedVersion = -1, _appliedTi = -1, _labelTurn = -1;
    static SeasonKind? _labelSeason;
    static bool _inMatch, _dumped;
    static float _blendStart = -100f, _blendLength = 0f, _nextBuildings, _waitSince = -1f;
    static Pic _picFrom, _picTo, _picNow;
    static bool _picSet;
    static GameObject _volumeObject;
    static WhiteBalance _balance;
    static ColorAdjustments _colour;
    static TMP_Text _label;
    static float _nextLabelSearch;

    public static SeasonKind Shown => _preview ?? Season.Of(VisualTurn);
    public static int ShownTurn => _preview.HasValue ? _previewTurn : Season.TurnIndex(VisualTurn);
    public static int VisualTurn => _visualTurn > 0 ? _visualTurn : Season.Turn;
    public static bool InMatch => _inMatch;

    public static void OnIslands()
    {
        _inMatch = true;
        _applied = null;
        _visualTurn = Season.Turn;
        Suns.Clear();
        Buildings.Clear();
        if (Plugin.DumpOnStart.Value && !_dumped) { _dumped = true; Plugin.Try("dump", Dump.Write); }
        Ground.Refresh();
        Apply(animate: false);
    }

    public static void OnEnd()
    {
        if (!_inMatch) return;
        _inMatch = false;
        VikingRoots.Clear();
        _rootsSign = int.MinValue;
        _preview = null;
        _applied = null;
        _labelTurn = -1;
        _visualTurn = 0;
        Plugin.Try("restore", Restore);
        if (_volumeObject != null) Object.Destroy(_volumeObject);
        _volumeObject = null; _balance = null; _colour = null; _picSet = false;
        Plugin.Try("trees", Trees.Clear);
        Plugin.Try("litter", Litter.Clear);
        Plugin.Try("drifts", Drifts.Clear);
        Plugin.Try("villagers", Villagers.Clear);
        Plugin.Try("clothes", Clothes.Clear);
        Plugin.Try("fall", Fall.Clear);
        if (_label != null) Object.Destroy(_label.gameObject);
        _label = null;
        Suns.Clear();
        Buildings.Clear();
    }

    // The season on screen moves on once the dice are rolled and the island can be seen.
    public static void OnPhase(DiceModders.ModCore.MatchPhase phase)
    {
        if (!_inMatch) return;
        if (phase is DiceModders.ModCore.MatchPhase.Build or DiceModders.ModCore.MatchPhase.Combat or DiceModders.ModCore.MatchPhase.Win) Follow(true);
    }

    static void Follow(bool now)
    {
        int actual = Season.Turn;
        if (_visualTurn == 0 || actual < _visualTurn) { _visualTurn = actual; return; }
        if (actual == _visualTurn) { _waitSince = -1f; return; }
        if (_waitSince < 0f) _waitSince = Time.unscaledTime;
        var phase = DiceModders.ModCore.ModCore.Match.Phase;
        bool open = phase is DiceModders.ModCore.MatchPhase.Build or DiceModders.ModCore.MatchPhase.Combat or DiceModders.ModCore.MatchPhase.Win;
        // Should the phase never be known, the looks still follow after a while.
        if (now || open || Time.unscaledTime - _waitSince > 45f)
        {
            Plugin.L.LogInfo($"Turn {actual} comes into view now (phase {phase}).");
            _visualTurn = actual; _waitSince = -1f;
        }
    }

    public static void Preview(SeasonKind? season, int turn = 1)
    {
        _preview = season;
        _previewTurn = Math.Clamp(turn, 0, Season.TurnsPerSeason - 1);
        Plugin.L.LogInfo("Preview of the looks: " + (season?.ToString() ?? "off"));
        if (_inMatch) Apply(animate: true);
    }

    public static void PreviewNext()
    {
        if (!_inMatch) return;
        _preview = (SeasonKind)(((int)Shown + 1) % 4);
        Plugin.L.LogInfo("Preview of the looks: " + _preview);
        Apply(animate: true);
    }

    // Twice a second from Driver.
    public static void Tick()
    {
        Plugin.Try("commands", Commands.Poll);
        bool changed = Tuning.Refresh();
        if (!_inMatch) return;
        Follow(false);
        if (changed || _applied != Shown || _appliedTi != ShownTurn || _appliedVersion != Tuning.Version) { Ground.Refresh(); Apply(animate: true); }
        Ground.Tick();
        Plugin.Try("trees scan", Trees.Scan);
        Plugin.Try("buildings", ScanBuildings);
        Plugin.Try("drift scan", Drifts.Scan);
        Plugin.Try("label", UpdateLabel);
    }

    static void Apply(bool animate)
    {
        var s = Shown;
        int ti = ShownTurn;
        bool turned = _applied != s || _appliedTi != ti;
        var look = Tuning.Looks.For(s);
        int recoloured = 0;
        foreach (var grid in Ground.All)
        {
            bool snow = Ground.IsSnow(grid);
            foreach (var (r, conifer) in Renderers(grid)) if (Recolour(r, KindOf(conifer, snow))) recoloured++;
        }
        foreach (var live in Lives.Values) Target(live, s, ti);
        // Shaken firs keep their own palette until their snow is back.
        foreach (var b in Bares.Values) Assign(b.R, b.Tex);
        _blendStart = Time.time;
        _blendLength = animate ? BlendSeconds : 0f;
        Plugin.Try("picture", () => PictureTarget(look, animate));
        Blend(Time.time);
        _applied = s;
        _appliedTi = ti;
        _appliedVersion = Tuning.Version;
        Plugin.Try("trees season", () => Trees.Season(s, ti, animate && turned));
        Plugin.Try("drifts season", () => Drifts.Season(s, ti, animate && turned));
        Plugin.L.LogInfo($"Looks of {s} (turn {ti + 1} of it) on {recoloured} island parts{(animate ? ", easing in" : "")} (game turn {Season.Turn}{(_preview.HasValue ? ", preview" : "")}).");
    }

    // Every frame from Driver: eases the palettes, the sun and the picture towards the season.
    public static void Frame(float t, float dt)
    {
        BareFrame(t, dt);
        Plugin.Try("new buildings", WatchBuildings);
        if (_blendLength <= 0f || t > _blendStart + _blendLength + 0.5f) return;
        Blend(t);
    }

    static void Blend(float t)
    {
        float k = _blendLength <= 0f ? 1f : Mathf.SmoothStep(0f, 1f, (t - _blendStart) / _blendLength);
        foreach (var live in Lives.Values)
        {
            if (live.Tex == null) continue;
            for (int i = 0; i < live.Now.Length; i++)
            {
                Color a = live.From[i], b = live.To[i];
                Color c = default;
                c.r = a.r + (b.r - a.r) * k; c.g = a.g + (b.g - a.g) * k; c.b = a.b + (b.b - a.b) * k; c.a = b.a;
                live.Now[i] = c;
            }
            live.Tex.SetPixels(live.Now);
            live.Tex.Apply(false);
        }
        _picNow = Pic.Lerp(_picFrom, _picTo, k);
        Plugin.Try("sun", () => Sun(_picNow, false));
        Plugin.Try("volume", () => Picture(_picNow));
    }

    static void Restore()
    {
        foreach (var grid in Ground.All)
            foreach (var (r, _) in Renderers(grid)) Original(r);
        foreach (var (r, _, source) in Buildings.Values)
        {
            if (r == null || source == null) continue;
            Block.Clear();
            r.GetPropertyBlock(Block);
            Block.SetTexture(Palette, source);
            r.SetPropertyBlock(Block);
        }
        Sun(default, true);
        foreach (var live in Lives.Values) if (live.Tex != null) Object.Destroy(live.Tex);
        foreach (var b in Bares.Values) if (b.Tex != null) Object.Destroy(b.Tex);
        Lives.Clear();
        Ours.Clear();
        ByTex.Clear();
        Bares.Clear();
    }

    static void Original(Renderer r)
    {
        if (r == null) return;
        var m = r.sharedMaterial;
        if (m == null || !m.HasProperty(Palette)) return;
        var block = new MaterialPropertyBlock();
        r.GetPropertyBlock(block);
        var original = m.GetTexture(Palette);
        if (original != null) block.SetTexture(Palette, original);
        r.SetPropertyBlock(block);
    }

    internal static Kind KindOf(bool conifer, bool snow) => snow && Plugin.Thaw.Value ? (conifer ? Kind.SnowFirs : Kind.SnowGround) : (conifer ? Kind.Firs : Kind.Ground);

    // The ground, its hills, and what grows on it. True for the game's own trees (firs), which never turn yellow.
    static IEnumerable<(Renderer R, bool Conifer)> Renderers(IslandGrid grid)
    {
        if (grid.groundMeshFilter != null)
        {
            var g = grid.groundMeshFilter.GetComponent<MeshRenderer>();
            if (g != null) yield return (g, false);
        }
        var cliffs = grid.innerCliffVisuals;
        var hills = new HashSet<IntPtr>();
        if (cliffs != null)
            for (int i = 0; i < cliffs.Count; i++)
                if (cliffs[i] != null)
                    foreach (var r in cliffs[i].GetComponentsInChildren<MeshRenderer>(true)) { hills.Add(r.Pointer); yield return (r, false); }
        if (grid.natureParent != null)
            foreach (var r in grid.natureParent.GetComponentsInChildren<MeshRenderer>(true))
                if (!hills.Contains(r.Pointer)) yield return (r, IsConifer(r));
    }

    internal static bool IsConifer(Renderer r)
    {
        var m = r.sharedMaterial;
        return m != null && m.name.StartsWith("Windy-Trees");
    }

    // One renderer gets the live palette of its kind through a property block; the shared material stays as it is.
    // A palette the game itself put in the renderer's block (player colours) is the one followed.
    internal static bool Recolour(Renderer r, Kind kind) => Recolour(r, kind, out _);

    static bool Recolour(Renderer r, Kind kind, out Texture source)
    {
        source = null;
        if (r == null) return false;
        var m = r.sharedMaterial;
        if (m == null || !m.HasProperty(Palette)) return false;
        Block.Clear();
        r.GetPropertyBlock(Block);
        var inBlock = Block.GetTexture(Palette);
        source = inBlock != null && !Ours.Contains(inBlock.Pointer) ? inBlock : m.GetTexture(Palette);
        var tex = source?.TryCast<Texture2D>();
        if (tex == null) return false;
        var live = LiveFor(tex, kind);
        if (live == null) return false;
        Block.SetTexture(Palette, live.Tex);
        r.SetPropertyBlock(Block);
        return true;
    }

    static Live LiveFor(Texture2D source, Kind kind)
    {
        var key = (source.Pointer, kind);
        if (Lives.TryGetValue(key, out var live) && live.Tex != null) return live;
        var readable = Readable(source);
        var px = readable.GetPixels();
        var basePx = new Color[px.Length];
        for (int i = 0; i < basePx.Length; i++) basePx[i] = px[i];
        Object.Destroy(readable);
        live = new Live { Source = source, Kind = kind, Base = basePx };
        live.Tex = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, false) { filterMode = source.filterMode, wrapMode = source.wrapMode };
        live.Tex.name = $"seasons-{kind}-{source.name}";
        live.Tex.hideFlags = HideFlags.HideAndDontSave;
        live.To = Paint(live.Base, Tuning.Looks.For(Shown), kind, ShownTurn, Shown);
        live.From = (Color[])live.To.Clone();
        live.Now = (Color[])live.To.Clone();
        live.Tex.SetPixels(live.Now);
        live.Tex.Apply(false);
        Lives[key] = live;
        Ours.Add(live.Tex.Pointer);
        ByTex[live.Tex.Pointer] = live;
        return live;
    }

    // A fir shaken in winter drops its snow: it gets a palette of its own without snow, which eases back to the
    // shared one while it snows. True when there was snow to drop.
    sealed class Bare { public List<Renderer> R; public Live Shared; public Texture2D Tex; public Color[] From, Now; public float Back, K, Next; }
    static readonly Dictionary<IntPtr, Live> ByTex = new();
    static readonly Dictionary<IntPtr, Bare> Bares = new();

    public static bool ShakeSnow(Transform fir, List<Renderer> renderers)
    {
        if (Shown != SeasonKind.Winter || renderers.Count == 0) return false;
        float now = Time.time;
        if (Bares.TryGetValue(fir.Pointer, out var had))
        {
            // Shaken again before the snow came back: what had built up falls too.
            bool some = had.K > 0.25f;
            had.K = 0f; had.Back = now + 8f + UnityEngine.Random.value * 6f; had.Next = 0f;
            return some;
        }
        Live shared = null;
        foreach (var r in renderers)
        {
            if (r == null) continue;
            Block.Clear();
            r.GetPropertyBlock(Block);
            var tex = Block.GetTexture(Palette);
            if (tex != null && ByTex.TryGetValue(tex.Pointer, out shared)) break;
        }
        if (shared == null || shared.Kind is not (Kind.Firs or Kind.SnowFirs)) return false;
        var b = new Bare { R = renderers, Shared = shared, Back = now + 8f + UnityEngine.Random.value * 6f };
        b.From = Paint(shared.Base, Tuning.Looks.For(Shown), shared.Kind, ShownTurn, Shown, bare: true);
        // Only the branches lose their snow: palette cells the model uses just at its foot (the patch of ground it
        // stands on) keep the shared winter colour.
        var branches = BranchCells(renderers);
        if (!_toldCells) { _toldCells = true; Plugin.L.LogInfo($"Shaken fir: {(branches == null ? "model not readable, whole palette" : branches.Count + " palette cells on its branches")}."); }
        if (branches != null)
            for (int i = 0; i < b.From.Length && i < shared.Now.Length; i++)
                if (!branches.Contains(i)) b.From[i] = shared.Now[i];
        b.Now = (Color[])b.From.Clone();
        b.Tex = new Texture2D(shared.Tex.width, shared.Tex.height, TextureFormat.RGBA32, false, false) { filterMode = shared.Tex.filterMode, wrapMode = shared.Tex.wrapMode, name = "seasons-shaken-fir" };
        b.Tex.hideFlags = HideFlags.HideAndDontSave;
        b.Tex.SetPixels(b.Now);
        b.Tex.Apply(false);
        Ours.Add(b.Tex.Pointer);
        Assign(b.R, b.Tex);
        Bares[fir.Pointer] = b;
        return true;
    }

    static readonly Dictionary<IntPtr, HashSet<int>> CellsOfMesh = new();
    static bool _toldCells;

    static HashSet<int> BranchCells(List<Renderer> renderers)
    {
        HashSet<int> all = null;
        foreach (var r in renderers)
        {
            var mf = r == null ? null : r.GetComponent<MeshFilter>();
            var mesh = mf == null ? null : mf.sharedMesh;
            if (mesh == null) continue;
            if (!CellsOfMesh.TryGetValue(mesh.Pointer, out var cells))
            {
                cells = null;
                if (mesh.isReadable)
                {
                    var v = mesh.vertices;
                    var uv = mesh.uv;
                    if (v != null && uv != null && uv.Length == v.Length && v.Length > 0)
                    {
                        float lo = float.MaxValue, hi = float.MinValue;
                        for (int i = 0; i < v.Length; i++) { float y = v[i].y; if (y < lo) lo = y; if (y > hi) hi = y; }
                        float foot = lo + (hi - lo) * 0.06f;
                        cells = new HashSet<int>();
                        for (int i = 0; i < v.Length; i++)
                        {
                            if (v[i].y <= foot) continue;
                            int x = Mathf.Clamp((int)(uv[i].x * 8f), 0, 7), y = Mathf.Clamp((int)(uv[i].y * 8f), 0, 7);
                            cells.Add(x + y * 8);
                        }
                    }
                }
                CellsOfMesh[mesh.Pointer] = cells;
            }
            if (cells == null) return null;
            (all ??= new HashSet<int>()).UnionWith(cells);
        }
        return all;
    }

    static void Assign(List<Renderer> renderers, Texture tex)
    {
        foreach (var r in renderers)
        {
            if (r == null) continue;
            Block.Clear();
            r.GetPropertyBlock(Block);
            Block.SetTexture(Palette, tex);
            r.SetPropertyBlock(Block);
        }
    }

    static void BareFrame(float t, float dt)
    {
        if (Bares.Count == 0) return;
        List<IntPtr> done = null;
        float snowing = Fall.SnowIntensity;
        foreach (var pair in Bares)
        {
            var b = pair.Value;
            if (Shown != SeasonKind.Winter) b.K = 1f;
            else if (t > b.Back) b.K = Mathf.Min(1f, b.K + dt * (0.012f + 0.04f * snowing));
            if (b.K >= 1f)
            {
                Assign(b.R, b.Shared.Tex);
                Ours.Remove(b.Tex.Pointer);
                Object.Destroy(b.Tex);
                (done ??= new List<IntPtr>()).Add(pair.Key);
                continue;
            }
            if (t < b.Next || b.K <= 0f) continue;
            b.Next = t + 0.1f;
            var to = b.Shared.Now;
            for (int i = 0; i < b.Now.Length && i < to.Length; i++)
            {
                Color a = b.From[i], c = to[i], n = default;
                n.r = a.r + (c.r - a.r) * b.K; n.g = a.g + (c.g - a.g) * b.K; n.b = a.b + (c.b - a.b) * b.K; n.a = c.a;
                b.Now[i] = n;
            }
            b.Tex.SetPixels(b.Now);
            b.Tex.Apply(false);
        }
        if (done != null) foreach (var k in done) Bares.Remove(k);
    }

    static void Target(Live live, SeasonKind s, int ti)
    {
        live.From = (Color[])live.Now.Clone();
        live.To = Paint(live.Base, Tuning.Looks.For(s), live.Kind, ti, s);
    }

    // The game's palette may not be readable from the CPU, so it is drawn into a render texture and read back.
    internal static Texture2D Readable(Texture2D source)
    {
        int w = source.width, h = source.height;
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var before = RenderTexture.active;
        Graphics.Blit(source, rt);
        RenderTexture.active = rt;
        var copy = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
        copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        copy.Apply(false);
        RenderTexture.active = before;
        RenderTexture.ReleaseTemporary(rt);
        copy.hideFlags = HideFlags.HideAndDontSave;
        return copy;
    }

    // Greens follow the season. On snow islands (Vikings) the snow itself thaws to tundra; the snow on Viking roofs
    // gives way to grey slate outside winter.
    static Color[] Paint(Color[] source, SeasonLook l, Kind kind, int ti, SeasonKind season, bool bare = false)
    {
        float groundMelt = l.MeltByTurn != null && l.MeltByTurn.Length == 3 ? l.MeltByTurn[ti] : l.Melt;
        var pixels = (Color[])source.Clone();
        var snow = new Color(l.SnowColour[0], l.SnowColour[1], l.SnowColour[2]);
        var tundra = new Color(l.Tundra[0], l.Tundra[1], l.Tundra[2]);
        var needles = new Color(l.Needles[0], l.Needles[1], l.Needles[2]);
        var slate = new Color(l.Slate[0], l.Slate[1], l.Slate[2]);
        bool conifer = kind is Kind.Firs or Kind.SnowFirs;
        bool snowIsland = kind is Kind.SnowGround or Kind.SnowFirs;
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            Color.RGBToHSV(c, out float hue, out float sat, out float val);
            Color n;
            bool white = sat < 0.15f && val > 0.72f;
            if (kind == Kind.VikingBuilding)
            {
                if (!white || l.RoofMelt <= 0f) continue;
                n = Color.Lerp(c, slate * (val / 0.92f), l.RoofMelt);
            }
            else if (snowIsland && white)
            {
                float melt = conifer ? (bare ? 1f : l.TreeMelt) : groundMelt;
                if (melt <= 0) continue;
                var to = (conifer ? needles : tundra) * (val / 0.9f);
                n = Color.Lerp(c, to, melt);
            }
            else
            {
                bool green = hue >= 0.17f && hue <= 0.47f && sat >= 0.15f && val >= 0.08f;
                if (!green) continue;
                if (conifer)
                {
                    n = Color.HSVToRGB(hue, Mathf.Clamp01(sat * l.ConiferSaturation), Mathf.Clamp01(val * l.ConiferBrightness));
                    if (l.SnowDark > 0 && !bare) n = Color.Lerp(n, snow * Mathf.Lerp(0.82f, 1f, val), l.SnowDark);
                }
                else
                {
                    if (l.HueTarget >= 0 && l.HueAmount > 0) hue = Mathf.Lerp(hue, l.HueTarget, l.HueAmount);
                    n = Color.HSVToRGB(hue, Mathf.Clamp01(sat * l.Saturation), Mathf.Clamp01(val * l.Brightness));
                    if (l.Snow > 0) n = Color.Lerp(n, snow * Mathf.Lerp(0.82f, 1f, val), l.Snow);
                }
            }
            n.a = c.a;
            pixels[i] = n;
        }
        return pixels;
    }

    // Viking buildings carry snow on their roofs all year in the game; outside winter it turns to slate. A building just
    // put down is seen in the same frame (WatchBuildings), so it never shows the game's white roof first; repainted
    // ones are picked up every two seconds.
    static readonly List<Transform> VikingRoots = new();
    static int _rootsSign = int.MinValue;

    // Cheap, every frame: how many things stand under the Viking islands' buildings (two levels deep). A change means a
    // building was put down, finished or swapped: look at once.
    static void WatchBuildings()
    {
        if (!Plugin.Roofs.Value || VikingRoots.Count == 0) return;
        int sign = 17;
        foreach (var root in VikingRoots)
        {
            if (root == null) { _nextBuildings = 0f; return; }
            int n = root.childCount;
            sign = sign * 31 + n;
            for (int i = 0; i < n; i++)
            {
                var c = root.GetChild(i);
                int m = c.childCount;
                sign = sign * 31 + m;
                for (int j = 0; j < m; j++) sign = sign * 7 + c.GetChild(j).childCount;
            }
        }
        if (sign == _rootsSign) return;
        bool first = _rootsSign == int.MinValue;
        _rootsSign = sign;
        if (first) return;
        _nextBuildings = 0f;
        ScanBuildings();
    }

    static void ScanBuildings()
    {
        if (Time.unscaledTime < _nextBuildings) return;
        _nextBuildings = Time.unscaledTime + 2f;
        if (!Plugin.Roofs.Value) return;
        int fresh = 0;
        VikingRoots.Clear();
        foreach (var grid in Ground.All)
        {
            bool viking;
            try { viking = grid.island?.Skins?.Civilization == DiceKingdoms.Interface.Civilization.VIKING; } catch (Exception) { continue; }
            if (!viking) continue;
            var root = grid.transform.Find("Buildings");
            if (root == null) continue;
            VikingRoots.Add(root);
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null) continue;
                var m = r.sharedMaterial;
                if (m == null || !m.HasProperty(Palette)) continue;
                // Still ours, on the same material: nothing to do.
                if (Buildings.TryGetValue(r.Pointer, out var had) && had.Material == m.Pointer)
                {
                    Block.Clear();
                    r.GetPropertyBlock(Block);
                    var now = Block.GetTexture(Palette);
                    if (now != null && Ours.Contains(now.Pointer)) continue;
                }
                if (r.gameObject.name.IndexOf("ship", StringComparison.OrdinalIgnoreCase) >= 0) { Buildings[r.Pointer] = (r, m.Pointer, null); continue; }
                if (Recolour(r, Kind.VikingBuilding, out var source)) { Buildings[r.Pointer] = (r, m.Pointer, source); fresh++; }
            }
        }
        if (fresh > 0) Plugin.L.LogInfo($"Slate roofs: {fresh} more Viking building parts ({Buildings.Count} in all), frame {Time.frameCount}.");
    }

    struct Pic
    {
        public float Temp, Tint, Sat, Contrast, Exposure, SunR, SunG, SunB, SunI;
        public static Pic Of(SeasonLook l) => new() { Temp = l.Temperature, Tint = l.Tint, Sat = l.PictureSaturation, Contrast = l.Contrast, Exposure = l.Exposure, SunR = l.SunTint[0], SunG = l.SunTint[1], SunB = l.SunTint[2], SunI = l.SunIntensity };
        static float L(float a, float b, float k) => a + (b - a) * k;
        public static Pic Lerp(Pic a, Pic b, float k) => new()
        {
            Temp = L(a.Temp, b.Temp, k), Tint = L(a.Tint, b.Tint, k), Sat = L(a.Sat, b.Sat, k), Contrast = L(a.Contrast, b.Contrast, k), Exposure = L(a.Exposure, b.Exposure, k),
            SunR = L(a.SunR, b.SunR, k), SunG = L(a.SunG, b.SunG, k), SunB = L(a.SunB, b.SunB, k), SunI = L(a.SunI, b.SunI, k),
        };
    }

    static void PictureTarget(SeasonLook l, bool animate)
    {
        var to = Pic.Of(l);
        _picFrom = animate && _picSet ? _picNow : to;
        _picTo = to;
        if (!_picSet) _picNow = to;
        _picSet = true;
    }

    static void Sun(Pic p, bool restore)
    {
        if (Suns.Count == 0)
            foreach (var light in Object.FindObjectsOfType<Light>())
                if (light != null && light.type == LightType.Directional) Suns.Add((light, light.color, light.intensity));
        foreach (var (light, colour, intensity) in Suns)
        {
            if (light == null) continue;
            Color c = colour;
            if (!restore) { c.r = colour.r * p.SunR; c.g = colour.g * p.SunG; c.b = colour.b * p.SunB; }
            light.color = c;
            var hd = light.GetComponent<HDAdditionalLightData>();
            float wanted = restore ? intensity : intensity * p.SunI;
            if (hd != null) hd.intensity = wanted; else light.intensity = wanted;
        }
    }

    static void Picture(Pic p)
    {
        if (_volumeObject == null)
        {
            _volumeObject = new GameObject("dice-seasons-volume");
            var volume = _volumeObject.AddComponent<Volume>();
            var profile = ScriptableObject.CreateInstance(Il2CppType.Of<VolumeProfile>()).Cast<VolumeProfile>();
            profile.name = "dice-seasons";
            _balance = profile.Add(Il2CppType.Of<WhiteBalance>(), true).Cast<WhiteBalance>();
            _colour = profile.Add(Il2CppType.Of<ColorAdjustments>(), true).Cast<ColorAdjustments>();
            volume.isGlobal = true;
            volume.priority = 50f;
            volume.weight = 1f;
            volume.sharedProfile = profile;
        }
        _balance.temperature.value = p.Temp;
        _balance.tint.value = p.Tint;
        _colour.saturation.value = p.Sat;
        _colour.contrast.value = p.Contrast;
        _colour.postExposure.value = p.Exposure;
    }

    // A copy of the game's turn counter, one line lower, with the season on it.
    static void UpdateLabel()
    {
        if (_label == null)
        {
            if (Time.unscaledTime < _nextLabelSearch) return;
            _nextLabelSearch = Time.unscaledTime + 2f;
            TMP_Text turn = null;
            foreach (var t in Object.FindObjectsOfType<TMP_Text>())
                if (t != null && t.isActiveAndEnabled && t.text != null && TurnText.IsMatch(t.text)) { turn = t; break; }
            if (turn == null) return;
            var root = turn.canvas != null ? turn.canvas.rootCanvas.transform : turn.transform.parent;
            var copy = Object.Instantiate(turn.gameObject, root);
            copy.name = "dice-seasons-label";
            foreach (var mb in copy.GetComponents<MonoBehaviour>())
                if (mb.TryCast<TMP_Text>() == null) Object.Destroy(mb);
            _label = copy.GetComponent<TMP_Text>();
            var rt = copy.GetComponent<RectTransform>();
            var src = turn.GetComponent<RectTransform>();
            var rootScale = root.lossyScale;
            var scale = src.lossyScale;
            rt.localScale = new Vector3(scale.x / Math.Max(rootScale.x, 1e-4f), scale.y / Math.Max(rootScale.y, 1e-4f), 1f);
            rt.sizeDelta = new Vector2(Math.Max(src.rect.width, 600f), src.rect.height);
            rt.position = (Vector3)src.position + Vector3.down * (src.rect.height * scale.y * 2.05f);
            _label.enableWordWrapping = false;
            _label.overflowMode = TextOverflowModes.Overflow;
            _label.alignment = TextAlignmentOptions.Center;
            _label.enableAutoSizing = false;
            _label.fontSize = turn.fontSize * 0.9f;
            _label.color = Color.white;
            _label.outlineWidth = 0.18f;
            _label.outlineColor = new Color32(20, 24, 40, 255);
            Plugin.L.LogInfo($"Season label added under '{Path(turn.transform)}'.");
            _labelTurn = -1;
        }
        int now = Season.Turn;
        bool snowFolk = Season.LocalSnow();
        if (now != _labelTurn) Plugin.L.LogInfo($"Turn {now}: {Season.Of(now)}, food {Season.Food(Season.Of(now), snowFolk)}%{(snowFolk ? " (snow island)" : "")}.");
        if (now == _labelTurn && _labelSeason == _preview) return;
        _labelTurn = now; _labelSeason = _preview;
        _label.text = _preview.HasValue
            ? Season.Name(_preview.Value, Ukrainian()) + (Ukrainian() ? "  (перегляд, F8)" : "  (preview, F8)")
            : Season.Label(now, snowFolk);
    }

    static bool Ukrainian() => (DiceModders.ModCore.ModCore.Texts.Language ?? "").StartsWith("uk", StringComparison.OrdinalIgnoreCase);

    internal static string Path(Transform t)
    {
        var parts = new List<string>();
        for (var p = t; p != null && parts.Count < 12; p = p.parent) parts.Insert(0, p.name);
        return string.Join("/", parts);
    }
}

// Trees and fields that grow back during a match get the season's palette at once.
[HarmonyPatch(typeof(IslandGrid), nameof(IslandGrid.UpdateNatureVisual))]
static class NatureVisualHook
{
    static void Postfix(IslandGrid __instance, int2 position)
    {
        try
        {
            var v = __instance.natureVisuals?[position];
            if (v == null) return;
            bool snow = Ground.IsSnow(__instance);
            foreach (var r in v.GetComponentsInChildren<MeshRenderer>(true)) Looks.Recolour(r, Looks.KindOf(Looks.IsConifer(r), snow));
        }
        catch (Exception e) { Plugin.Report("new nature", e); }
    }
}

public sealed class Driver : MonoBehaviour
{
    public Driver(IntPtr pointer) : base(pointer) { }
    float _next;
    public static int Frames;
    public static float Seconds, Worst;
    // Time spent in each part of the mod since the last report (test command "fps").
    public static readonly long[] Spent = new long[8];
    public static readonly string[] Parts = { "view", "looks", "trees", "fall", "litter", "drifts", "tick", "people" };
    static long _mark;
    static void Lap(int part) { long now = System.Diagnostics.Stopwatch.GetTimestamp(); Spent[part] += now - _mark; _mark = now; }
    public static string Report()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < Spent.Length; i++)
            sb.Append($"{Parts[i]} {Spent[i] * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(Frames, 1):0.00} ");
        return sb.ToString().TrimEnd();
    }
    void Update()
    {
        float dt = Time.deltaTime, t = Time.time;
        Frames++; Seconds += Time.unscaledDeltaTime; Worst = Math.Max(Worst, Time.unscaledDeltaTime);
        _mark = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            View.Update();
            Wind.Update(t);
            Gale.Wind_(t);
            Lap(0);
            if (Looks.InMatch)
            {
                Looks.Frame(t, dt); Lap(1);
                Trees.Frame(dt, t); Lap(2);
                Fall.Frame(dt, t, Looks.Shown, Tuning.Looks.For(Looks.Shown)); Lap(3);
                Litter.Frame(t); Lap(4);
                Drifts.Frame(dt, t); Lap(5);
                Villagers.Frame(dt, t);
                Clothes.Frame(t);
                Gale.Frame(dt, t); Lap(7);
            }
        }
        catch (Exception e) { Plugin.Report("frame", e); }
        try { Updater.Frame(); } catch (Exception e) { Plugin.Report("update message", e); }
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.5f;
        _mark = System.Diagnostics.Stopwatch.GetTimestamp();
        try { Looks.Tick(); } catch (Exception e) { Plugin.Report("tick", e); }
        Lap(6);
    }
}
