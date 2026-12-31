using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using DiceKingdoms.Game;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Seasons;

// What the match scene is made of, for tuning the looks: palettes as PNG, lights, volumes, particles, water, texts.
internal static class Dump
{
    static readonly int Palette = Shader.PropertyToID("_ColorPalette");

    public static void Write()
    {
        string dir = Path.Combine(Paths.CachePath, "seasons");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine($"Dice Seasons dump, turn {Season.Turn}, season {Season.Current}");
        var seen = new HashSet<IntPtr>();

        sb.AppendLine("\n== island materials");
        foreach (var grid in Resources.FindObjectsOfTypeAll<IslandGrid>())
        {
            if (grid == null || !grid.gameObject.scene.IsValid()) continue;
            sb.AppendLine($"island grid '{grid.name}'");
            void Mat(string what, Renderer r)
            {
                if (r == null) return;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || !seen.Add(m.Pointer)) continue;
                    sb.AppendLine($"  {what}: material '{m.name}' shader '{m.shader?.name}' palette={m.HasProperty(Palette)}");
                    foreach (var p in m.GetTexturePropertyNames())
                    {
                        var t = m.GetTexture(p);
                        sb.AppendLine($"    {p}: {(t == null ? "-" : $"'{t.name}' {t.width}x{t.height} {t.filterMode}")}");
                        if (t != null && p == "_ColorPalette") Png(t.TryCast<Texture2D>(), Path.Combine(dir, $"palette-{Safe(m.name)}.png"));
                    }
                    foreach (var p in new[] { "_BaseColor", "_Color", "_WaterColor", "_ShallowColor", "_DeepColor" })
                        if (m.HasProperty(p)) sb.AppendLine($"    {p} = {m.GetColor(p)}");
                }
            }
            if (grid.groundMeshFilter != null) Mat("ground", grid.groundMeshFilter.GetComponent<MeshRenderer>());
            if (grid.natureParent != null) foreach (var r in grid.natureParent.GetComponentsInChildren<MeshRenderer>(true)) Mat("nature " + r.name, r);
            if (grid.buildingsParent != null) foreach (var r in grid.buildingsParent.GetComponentsInChildren<MeshRenderer>(true)) Mat("building " + r.name, r);
        }

        sb.AppendLine("\n== other big renderers (water, sky)");
        foreach (var r in Object.FindObjectsOfType<MeshRenderer>())
        {
            if (r == null) continue;
            string n = (r.name + " " + r.sharedMaterial?.name + " " + r.sharedMaterial?.shader?.name).ToLowerInvariant();
            if (!(n.Contains("water") || n.Contains("sea") || n.Contains("ocean") || n.Contains("sky") || n.Contains("cloud"))) continue;
            sb.AppendLine($"  '{Looks.Path(r.transform)}' material '{r.sharedMaterial?.name}' shader '{r.sharedMaterial?.shader?.name}' bounds {r.bounds.size}");
        }

        sb.AppendLine("\n== lights");
        foreach (var l in Object.FindObjectsOfType<Light>())
            sb.AppendLine($"  '{Looks.Path(l.transform)}' {l.type} colour {l.color} intensity {l.intensity} temperature {(l.useColorTemperature ? l.colorTemperature.ToString() : "off")} shadows {l.shadows}");
        sb.AppendLine($"  ambient {RenderSettings.ambientMode} {RenderSettings.ambientLight} fog {RenderSettings.fog}");

        sb.AppendLine("\n== volumes");
        foreach (var v in Object.FindObjectsOfType<Volume>())
        {
            sb.AppendLine($"  '{Looks.Path(v.transform)}' global={v.isGlobal} priority={v.priority} weight={v.weight} profile '{v.sharedProfile?.name}'");
            var p = v.sharedProfile;
            if (p == null) continue;
            foreach (var c in p.components) sb.AppendLine($"    {c?.GetIl2CppType().Name} active={c?.active}");
        }

        sb.AppendLine("\n== particle systems (loaded)");
        int n2 = 0;
        foreach (var ps in Resources.FindObjectsOfTypeAll<ParticleSystem>())
        {
            if (ps == null || n2++ > 150) continue;
            var pr = ps.GetComponent<ParticleSystemRenderer>();
            sb.AppendLine($"  '{Looks.Path(ps.transform)}' scene={ps.gameObject.scene.IsValid()} material '{pr?.sharedMaterial?.name}' shader '{pr?.sharedMaterial?.shader?.name}'");
        }

        sb.AppendLine("\n== texts on screen");
        foreach (var t in Object.FindObjectsOfType<TMP_Text>())
        {
            if (t == null || !t.isActiveAndEnabled) continue;
            string text = (t.text ?? "").Replace("\n", " ");
            if (text.Length > 60) text = text[..60];
            var rt = t.GetComponent<RectTransform>();
            sb.AppendLine($"  '{Looks.Path(t.transform)}' size {t.fontSize} pos {rt?.anchoredPosition} rect {rt?.rect.size}: {text}");
        }

        sb.AppendLine("\n== cameras");
        foreach (var c in Object.FindObjectsOfType<Camera>())
            sb.AppendLine($"  '{Looks.Path(c.transform)}' clear {c.clearFlags} background {c.backgroundColor} fov {c.fieldOfView}");

        File.WriteAllText(Path.Combine(dir, "dump.txt"), sb.ToString());
        Plugin.L.LogInfo("Scene dump written to " + dir);
    }

    static string Safe(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }

    static void Png(Texture2D t, string file)
    {
        if (t == null || File.Exists(file)) return;
        try
        {
            var readable = Looks.Readable(t);
            File.WriteAllBytes(file, (byte[])ImageConversion.EncodeToPNG(readable));
            Object.Destroy(readable);
        }
        catch (Exception e) { Plugin.L.LogWarning("palette not saved: " + e.Message); }
    }
}
