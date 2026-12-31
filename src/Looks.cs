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
        _preview = null;
        _applied = null;
        _labelTurn = -1;
        _visualTurn = 0;
        Plugin.Try("restore", Restore);
        if (_volumeObject != null) Object.Destroy(_volumeObject);
        _volumeObject = null; _balance = null; _colour = null; _picSet = false;
        Plugin.Try("trees", Trees.Clear);
        Plugin.Try("litter", Litter.Clear);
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
        _blendStart = Time.time;
        _blendLength = animate ? BlendSeconds : 0f;
        Plugin.Try("picture", () => PictureTarget(look, animate));
        Blend(Time.time);
        _applied = s;
        _appliedTi = ti;
        _appliedVersion = Tuning.Version;
        Plugin.Try("trees season", () => Trees.Season(s, ti, animate && turned));
        Plugin.L.LogInfo($"Looks of {s} (turn {ti + 1} of it) on {recoloured} island parts{(animate ? ", easing in" : "")} (game turn {Season.Turn}{(_preview.HasValue ? ", preview" : "")}).");
    }

    // Every frame from Driver: eases the palettes, the sun and the picture towards the season.
    public static void Frame(float t)
    {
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
        Lives.Clear();
        Ours.Clear();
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
        return live;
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
    static Color[] Paint(Color[] source, SeasonLook l, Kind kind, int ti, SeasonKind season)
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
                float melt = conifer ? l.TreeMelt : groundMelt;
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
                    if (l.SnowDark > 0) n = Color.Lerp(n, snow * Mathf.Lerp(0.82f, 1f, val), l.SnowDark);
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

    // Viking buildings carry snow on their roofs all year in the game; outside winter it turns to slate. New buildings
    // and repainted ones are picked up every two seconds.
    static void ScanBuildings()
    {
        if (Time.unscaledTime < _nextBuildings) return;
        _nextBuildings = Time.unscaledTime + 2f;
        if (!Plugin.Roofs.Value) return;
        int fresh = 0;
        foreach (var grid in Ground.All)
        {
            bool viking;
            try { viking = grid.island?.Skins?.Civilization == DiceKingdoms.Interface.Civilization.VIKING; } catch (Exception) { continue; }
            if (!viking) continue;
            var root = grid.transform.Find("Buildings");
            if (root == null) continue;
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
        if (fresh > 0) Plugin.L.LogInfo($"Slate roofs: {fresh} more Viking building parts ({Buildings.Count} in all).");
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
    void Update()
    {
        float dt = Time.deltaTime, t = Time.time;
        Frames++; Seconds += Time.unscaledDeltaTime; Worst = Math.Max(Worst, Time.unscaledDeltaTime);
        try
        {
            View.Update();
            Wind.Update(t);
            if (Looks.InMatch)
            {
                Looks.Frame(t);
                Trees.Frame(dt, t);
                Fall.Frame(dt, t, Looks.Shown, Tuning.Looks.For(Looks.Shown));
                Litter.Frame(t);
            }
        }
        catch (Exception e) { Plugin.Report("frame", e); }
        try { Updater.Frame(); } catch (Exception e) { Plugin.Report("update message", e); }
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.5f;
        try { Looks.Tick(); } catch (Exception e) { Plugin.Report("tick", e); }
    }
}
