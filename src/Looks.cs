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
internal static class Looks
{
    static readonly int Palette = Shader.PropertyToID("_ColorPalette");
    static readonly Regex TurnText = new(@"^\s*(?:<[^>]+>)*\s*(Turn|Хід|Ход|Tour|Runde|Turno|Tura|Kolo)\b", RegexOptions.IgnoreCase);

    // Palette textures of the islands and their seasonal copies, by the original texture.
    static readonly Dictionary<IntPtr, (Texture2D Readable, Texture2D[] Variants)> Palettes = new();
    static readonly List<(Light Light, Color Colour, float Intensity)> Suns = new();
    static SeasonKind? _preview;
    static int _previewTurn = 1;
    static SeasonKind? _applied;
    static int _appliedVersion = -1, _appliedTi = -1, _labelTurn = -1;
    static SeasonKind? _labelSeason;
    static bool _inMatch, _dumped;
    static GameObject _volumeObject;
    static WhiteBalance _balance;
    static ColorAdjustments _colour;
    static TMP_Text _label;
    static float _nextLabelSearch;

    public static SeasonKind Shown => _preview ?? Season.Current;
    public static int ShownTurn => _preview.HasValue ? _previewTurn : Season.TurnIndex(Season.Turn);
    public static bool InMatch => _inMatch;

    public static void OnIslands()
    {
        _inMatch = true;
        _applied = null;
        Suns.Clear();
        if (Plugin.DumpOnStart.Value && !_dumped) { _dumped = true; Plugin.Try("dump", Dump.Write); }
        Ground.Refresh();
        Apply();
    }

    public static void OnEnd()
    {
        if (!_inMatch) return;
        _inMatch = false;
        _preview = null;
        _applied = null;
        _labelTurn = -1;
        Plugin.Try("restore", () => ApplyTo(SeasonKind.Spring, restore: true));
        if (_volumeObject != null) Object.Destroy(_volumeObject);
        _volumeObject = null; _balance = null; _colour = null;
        Plugin.Try("trees", Trees.Clear);
        Plugin.Try("litter", Litter.Clear);
        Plugin.Try("fall", Fall.Clear);
        if (_label != null) Object.Destroy(_label.gameObject);
        _label = null;
        Suns.Clear();
    }

    public static void Preview(SeasonKind? season, int turn = 1)
    {
        _preview = season;
        _previewTurn = Math.Clamp(turn, 0, Season.TurnsPerSeason - 1);
        Plugin.L.LogInfo("Preview of the looks: " + (season?.ToString() ?? "off"));
        if (_inMatch) Apply();
    }

    public static void PreviewNext()
    {
        if (!_inMatch) return;
        _preview = (SeasonKind)(((int)Shown + 1) % 4);
        Plugin.L.LogInfo("Preview of the looks: " + _preview);
        Apply();
    }

    // Twice a second from Driver.
    public static void Tick()
    {
        Plugin.Try("commands", Commands.Poll);
        bool changed = Tuning.Refresh();
        if (!_inMatch) return;
        if (changed || _applied != Shown || _appliedTi != ShownTurn || _appliedVersion != Tuning.Version) { Ground.Refresh(); Apply(); }
        Plugin.Try("trees scan", Trees.Scan);
        Plugin.Try("label", UpdateLabel);
    }

    static void Apply()
    {
        var s = Shown;
        ApplyTo(s, restore: false);
        _applied = s;
        _appliedTi = ShownTurn;
        _appliedVersion = Tuning.Version;
        Plugin.Try("trees season", () => Trees.Season(s, ShownTurn));
    }

    static void ApplyTo(SeasonKind s, bool restore)
    {
        var look = Tuning.Looks.For(s);
        int recoloured = 0;
        foreach (var grid in Ground.All)
        {
            bool snow = Ground.IsSnow(grid);
            foreach (var (r, conifer) in Renderers(grid)) if (Recolour(r, s, restore, conifer, snow)) recoloured++;
        }
        Plugin.Try("sun", () => Sun(look, restore));
        Plugin.Try("volume", () => Picture(look, restore));
        if (!restore) Plugin.L.LogInfo($"Looks of {s} on {recoloured} island parts (turn {Season.Turn}{(_preview.HasValue ? ", preview" : "")}).");
    }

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

    // One renderer: its palette is swapped through a property block, so the shared material and the buildings stay as they are.
    internal static bool Recolour(Renderer r, SeasonKind s, bool restore, bool conifer, bool snow)
    {
        if (r == null) return false;
        var m = r.sharedMaterial;
        if (m == null || !m.HasProperty(Palette)) return false;
        var block = new MaterialPropertyBlock();
        r.GetPropertyBlock(block);
        if (restore || s == SeasonKind.Spring && IsPlain(Tuning.Looks.Spring) && !(snow && Plugin.Thaw.Value))
        {
            var original = m.GetTexture(Palette);
            if (original != null) block.SetTexture(Palette, original);
            r.SetPropertyBlock(block);
            return true;
        }
        var source = m.GetTexture(Palette)?.TryCast<Texture2D>();
        if (source == null) return false;
        var variant = Variant(source, s, conifer, snow, snow ? ShownTurn : 0);
        if (variant == null) return false;
        block.SetTexture(Palette, variant);
        r.SetPropertyBlock(block);
        return true;
    }

    static bool IsPlain(SeasonLook l) => l.HueAmount == 0 && l.Snow == 0 && l.SnowDark == 0 && l.Saturation == 1 && l.Brightness == 1 && l.ConiferSaturation == 1 && l.ConiferBrightness == 1;

    static Texture2D Variant(Texture2D source, SeasonKind s, bool conifer, bool snow, int ti)
    {
        int slot = (((int)s * 2 + (conifer ? 1 : 0)) * 2 + (snow ? 1 : 0)) * 3 + ti;
        var key = source.Pointer;
        if (!Palettes.TryGetValue(key, out var entry) || entry.Readable == null)
        {
            entry = (Readable(source), new Texture2D[48]);
            Palettes[key] = entry;
        }
        var cached = entry.Variants[slot];
        if (cached != null && cached.name.EndsWith("#" + Tuning.Version)) return cached;
        if (cached != null) Object.Destroy(cached);
        var made = Paint(entry.Readable, Tuning.Looks.For(s), source, conifer, snow && Plugin.Thaw.Value, ti);
        made.name = $"seasons-{s}{ti}-{(conifer ? "firs" : "ground")}-{(snow ? "snow" : "green")}-{source.name}#{Tuning.Version}";
        entry.Variants[slot] = made;
        return made;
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

    // Greens follow the season. On snow islands (Vikings) the snow itself thaws to tundra in spring and summer.
    static Texture2D Paint(Texture2D readable, SeasonLook l, Texture2D like, bool conifer, bool snowIsland, int ti)
    {
        float groundMelt = l.MeltByTurn != null && l.MeltByTurn.Length == 3 ? l.MeltByTurn[ti] : l.Melt;
        int w = readable.width, h = readable.height;
        var pixels = readable.GetPixels();
        var snow = new Color(l.SnowColour[0], l.SnowColour[1], l.SnowColour[2]);
        var tundra = new Color(l.Tundra[0], l.Tundra[1], l.Tundra[2]);
        var needles = new Color(l.Needles[0], l.Needles[1], l.Needles[2]);
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            Color.RGBToHSV(c, out float hue, out float sat, out float val);
            Color n;
            if (snowIsland && sat < 0.15f && val > 0.72f)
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
        var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { filterMode = like.filterMode, wrapMode = like.wrapMode };
        t.SetPixels(pixels);
        t.Apply(false);
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    static void Sun(SeasonLook l, bool restore)
    {
        if (Suns.Count == 0)
            foreach (var light in Object.FindObjectsOfType<Light>())
                if (light != null && light.type == LightType.Directional) Suns.Add((light, light.color, light.intensity));
        foreach (var (light, colour, intensity) in Suns)
        {
            if (light == null) continue;
            light.color = restore ? colour : new Color(colour.r * l.SunTint[0], colour.g * l.SunTint[1], colour.b * l.SunTint[2], colour.a);
            var hd = light.GetComponent<HDAdditionalLightData>();
            float wanted = restore ? intensity : intensity * l.SunIntensity;
            if (hd != null) hd.intensity = wanted; else light.intensity = wanted;
        }
    }

    static void Picture(SeasonLook l, bool restore)
    {
        if (restore) return;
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
        _balance.temperature.value = l.Temperature;
        _balance.tint.value = l.Tint;
        _colour.saturation.value = l.PictureSaturation;
        _colour.contrast.value = l.Contrast;
        _colour.postExposure.value = l.Exposure;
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
            rt.position = src.position + Vector3.down * (src.rect.height * scale.y * 2.05f);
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
            foreach (var r in v.GetComponentsInChildren<MeshRenderer>(true)) Looks.Recolour(r, Looks.Shown, false, Looks.IsConifer(r), snow);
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
