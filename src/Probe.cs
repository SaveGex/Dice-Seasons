using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using DiceKingdoms.Game;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Seasons;

// Test command "islands": what each island is made of (civilization, tiles, trees, palette cells), for tuning.
internal static class Probe
{
    public static void Islands()
    {
        var sb = new StringBuilder();
        foreach (var grid in Resources.FindObjectsOfTypeAll<IslandGrid>())
        {
            if (grid == null || !grid.gameObject.scene.IsValid()) continue;
            try { One(grid, sb); } catch (Exception e) { sb.AppendLine("  failed: " + e); }
        }
        string dir = Path.Combine(Paths.CachePath, "seasons");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "islands.txt"), sb.ToString());
        Plugin.L.LogInfo("Islands written to " + Path.Combine(dir, "islands.txt"));
    }

    static void One(IslandGrid grid, StringBuilder sb)
    {
        {
            PlayerSkins skins = null;
            try { skins = grid.island?.Skins; } catch (Exception e) { sb.AppendLine("  no skins: " + e.Message); }

            var t = grid.transform;
            sb.AppendLine($"== island '{grid.name}' civ {skins?.Civilization} biome {skins?.Biome} size {grid.size.x}x{grid.size.y} pos {t.position} rot {t.rotation.eulerAngles} scale {t.lossyScale}");
            var kinds = new Dictionary<string, int>();
            int shown = 0;
            for (int x = 0; x < grid.size.x; x++)
                for (int y = 0; y < grid.size.y; y++)
                {
                    var p = new int2(x, y);
                    if (!grid.IsWithin(p)) continue;
                    var g = grid.Ground(p);
                    NatureVisual v = null;
                    try { v = grid.natureVisuals?[p]; } catch (Exception) { }
                    string k = g + (v != null ? "/" + v.name : "");
                    kinds[k] = kinds.GetValueOrDefault(k) + 1;
                    if (shown < 4 && v != null)
                    {
                        shown++;
                        var local = grid.WithHeight(new float2(x, y));
                        string vis = v == null ? "-" : $"'{v.name}' at {v.transform.position}";
                        sb.AppendLine($"  tree tile {x},{y}: WithHeight {local} world {t.TransformPoint(new Vector3(local.x, local.y, local.z))} visual {vis}");
                    }
                }
            sb.AppendLine("  tiles: " + string.Join(", ", kinds.OrderByDescending(e => e.Value).Select(e => $"{e.Key} {e.Value}")));

            if (grid.natureParent != null)
            {
                var meshes = new Dictionary<string, int>();
                foreach (var r in grid.natureParent.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var f = r.GetComponent<MeshFilter>();
                    string k = $"{f?.sharedMesh?.name} [{r.sharedMaterial?.name}] parent '{r.transform.parent?.name}' readable {f?.sharedMesh?.isReadable}";
                    meshes[k] = meshes.GetValueOrDefault(k) + 1;
                }
                foreach (var e in meshes.OrderByDescending(e => e.Value).Take(25)) sb.AppendLine($"  nature mesh x{e.Value}: {e.Key}");
                var sample = grid.natureParent.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.name.StartsWith("Windy-Trees"));
                if (sample != null)
                {
                    sb.AppendLine($"  sample tree '{sample.name}' bounds {sample.bounds.center} size {sample.bounds.size}, path {Looks.Path(sample.transform)}");
                    Cells(sb, "sample tree", sample.GetComponent<MeshFilter>()?.sharedMesh);
                }
            }
            Cells(sb, "ground", grid.groundMeshFilter?.sharedMesh);
        }
    }

    // Which palette cells glow (the material's emission palette).
    public static void Emission()
    {
        var paper = Ground.Paper();
        if (paper == null) return;
        var sb = new StringBuilder();
        foreach (var name in paper.GetTexturePropertyNames())
        {
            var tex = paper.GetTexture(name)?.TryCast<Texture2D>();
            sb.AppendLine($"{name}: {tex?.name} {tex?.width}x{tex?.height}");
            if (tex == null || tex.width != 8) continue;
            var px = Looks.Readable(tex).GetPixels();
            for (int y = 0; y < 8; y++)
            {
                sb.Append($"  y{y}");
                for (int x = 0; x < 8; x++) sb.Append(" " + ColorUtility.ToHtmlStringRGB(px[y * 8 + x]));
                sb.AppendLine();
            }
        }
        File.WriteAllText(Path.Combine(Paths.CachePath, "seasons", "emission.txt"), sb.ToString());
        Plugin.L.LogInfo("Emission written.");
    }

    // Anything that moves on its own: animators, skinned meshes, units. To find the islanders.
    public static void People()
    {
        var sb = new StringBuilder();
        var names = new Dictionary<string, int>();
        void Count(string kind, Component c)
        {
            if (c == null || !c.gameObject.scene.IsValid()) return;
            var path = Looks.Path(c.transform);
            string k = kind + " " + System.Text.RegularExpressions.Regex.Replace(path, @"\d+", "#");
            names[k] = names.GetValueOrDefault(k) + 1;
        }
        foreach (var a in Object.FindObjectsOfType<Animator>()) Count("animator", a);
        foreach (var s in Object.FindObjectsOfType<SkinnedMeshRenderer>()) Count("skinned", s);
        foreach (var e in names.OrderByDescending(e => e.Value).Take(80)) sb.AppendLine($"{e.Value,5}  {e.Key}");
        var types = new Dictionary<string, int>();
        foreach (var mb in Object.FindObjectsOfType<MonoBehaviour>())
        {
            if (mb == null) continue;
            string n = mb.GetIl2CppType().FullName;
            types[n] = types.GetValueOrDefault(n) + 1;
        }
        sb.AppendLine("\n== behaviour types");
        foreach (var e in types.OrderByDescending(e => e.Value)) sb.AppendLine($"{e.Value,5}  {e.Key}");
        string dir = Path.Combine(Paths.CachePath, "seasons");
        File.WriteAllText(Path.Combine(dir, "people.txt"), sb.ToString());
        Plugin.L.LogInfo("People written.");
    }

    // Which 8x8 palette cells a mesh uses, by vertex count.
    static void Cells(StringBuilder sb, string what, Mesh mesh)
    {
        if (mesh == null) return;
        if (!mesh.isReadable) { sb.AppendLine($"  {what} mesh '{mesh.name}' is not readable"); return; }
        var uv = mesh.uv;
        var cells = new Dictionary<(int, int), int>();
        foreach (var u in uv)
        {
            var c = (Math.Clamp((int)(u.x * 8), 0, 7), Math.Clamp((int)(u.y * 8), 0, 7));
            cells[c] = cells.GetValueOrDefault(c) + 1;
        }
        sb.AppendLine($"  {what} mesh '{mesh.name}' {uv.Length} vertices, cells (x,y from bottom): " + string.Join(" ", cells.OrderByDescending(e => e.Value).Select(e => $"{e.Key.Item1},{e.Key.Item2}:{e.Value}")));
    }

    // Copies of every Viking building's looks in a row where the camera looks, to see their roofs through the seasons
    // (a test match rarely has them all). Only meshes: the copies have no scripts and take no part in the game.
    static GameObject _showcase;

    public static void Showcase(bool on)
    {
        if (_showcase != null) Object.Destroy(_showcase);
        _showcase = null;
        if (!on) return;
        var root = new GameObject("dice-seasons-showcase");
        root.SetActive(false);
        var names = new List<string>();
        var seen = new HashSet<string>();
        foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (t == null || t.parent != null || t.gameObject.scene.IsValid()) continue;
            var name = t.name;
            if (!name.Contains("Viking") || !seen.Add(name)) continue;
            var visual = t.Find("Visual");
            if (visual == null) continue;
            var copy = Object.Instantiate(visual.gameObject, root.transform);
            foreach (var mb in copy.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(mb);
            foreach (var a in copy.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
            copy.name = name;
            names.Add(name);
        }
        int n = names.Count, perRow = 6;
        for (int i = 0; i < n; i++)
        {
            var c = root.transform.GetChild(i);
            var p = View.Focus + new Vector3((i % perRow - perRow / 2f) * 3.2f, 0f, -(i / perRow) * 3.2f);
            Ground.Height(p, out float y, out _);
            c.position = new Vector3(p.x, y, p.z);
            c.rotation = Quaternion.identity;
        }
        root.SetActive(true);
        int parts = 0;
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            if (r.gameObject.name.IndexOf("ship", StringComparison.OrdinalIgnoreCase) < 0 && Looks.Recolour(r, Looks.Kind.VikingBuilding)) parts++;
        _showcase = root;
        Plugin.L.LogInfo($"Showcase of {n} Viking buildings ({parts} parts recoloured): {string.Join(", ", names)}");
    }

    // Test: one of the game's own disaster tornadoes (its visual) standing at the view.
    static GameObject _tornado;
    public static void Tornado(bool on, bool atFir = false)
    {
        if (_tornado != null) Object.Destroy(_tornado);
        _tornado = null;
        if (!on) return;
        foreach (var tv in Resources.FindObjectsOfTypeAll<DiceKingdoms.Interface.TornadoVisual>())
        {
            if (tv == null || tv.gameObject.scene.IsValid()) continue;
            var p = View.Focus;
            if (atFir && Trees.FirNear(p, out var fir)) p = fir;
            Ground.Height(p, out float y, out _);
            _tornado = Object.Instantiate(tv.gameObject, new Vector3(p.x, y, p.z), Quaternion.identity);
            _tornado.name = "seasons-test-tornado";
            _tornado.SetActive(true);
            var v = _tornado.GetComponent<DiceKingdoms.Interface.TornadoVisual>();
            if (v != null) { v.startTime = Time.time; v.duration = 60f; v.dying = false; }
            Plugin.L.LogInfo($"Test tornado at {p}.");
            return;
        }
        Plugin.L.LogInfo("No tornado prefab found.");
    }

    // Test: put a fresh Viking building (the game's own, white-roofed) on a Viking island and note the frame.
    public static void VikingPut()
    {
        foreach (var grid in Ground.All)
        {
            bool viking;
            try { viking = grid.island?.Skins?.Civilization == DiceKingdoms.Interface.Civilization.VIKING; } catch (Exception) { continue; }
            if (!viking) continue;
            var root = grid.transform.Find("Buildings");
            if (root == null) continue;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || t.parent != null || t.gameObject.scene.IsValid() || !t.name.Contains("Viking")) continue;
                var visual = t.Find("Visual");
                if (visual == null) continue;
                var copy = Object.Instantiate(visual.gameObject, root);
                foreach (var mb in copy.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(mb);
                var p = View.Focus;
                Ground.Height(p, out float y, out _);
                copy.transform.position = new Vector3(p.x, y, p.z);
                copy.name = "seasons-test-" + t.name;
                Plugin.L.LogInfo($"Put {t.name} on a Viking island at frame {Time.frameCount}.");
                return;
            }
        }
        Plugin.L.LogInfo("No Viking island.");
    }
}
