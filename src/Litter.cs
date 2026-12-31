using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using UV2 = UnityEngine.Vector2;
using UV3 = UnityEngine.Vector3;

namespace Seasons;

// Fallen leaves lying on the ground, one mesh per island. Gusts and the mouse can lift them again, and in winter the
// snow covers them. Looks only.
internal static class Litter
{
    const int Cap = 2600;
    struct Item { public Vector3 Pos; public float Yaw, Size, Tilt, BuryAt, Lift; public byte Cell; public bool Heap; }
    sealed class Set
    {
        public IslandGrid Grid;
        public Vector3 Centre;
        public float Radius;
        public readonly List<Item> Items = new();
        public GameObject Go;
        public Mesh Mesh;
        public bool Dirty;
        public int Shown;
        public Vector3[] V;
        public Vector2[] Uv;
        public Il2CppStructArray<UV3> GV;
        public Il2CppStructArray<UV2> GUv;
    }

    static readonly Dictionary<IntPtr, Set> Sets = new();
    static readonly System.Random R = new();
    static readonly Vector3 Away = new(0f, -9999f, 0f);
    static float _nextBuild;
    static bool _winter;
    static float Rnd => (float)R.NextDouble();

    public static void Add(Vector3 pos, byte cell, float yaw, float size)
    {
        var grid = Ground.At(pos);
        if (grid is null) return;
        var set = SetOf(grid);
        if (set is null) return;
        if (set.Items.Count >= Cap) set.Items.RemoveAt(R.Next(set.Items.Count));
        // Each leaf keeps its own small height above the ground, so overlapping leaves never swap places.
        float tilt = (Rnd - 0.5f) * 0.3f;
        set.Items.Add(new Item { Pos = pos, Yaw = yaw, Size = size, Tilt = tilt, Lift = 0.01f + Mathf.Abs(tilt) * size * 0.7f + Rnd * 0.008f, Cell = cell, BuryAt = _winter && !Keep ? Time.time + 12f + Rnd * 30f : 0f });
        set.Dirty = true;
    }

    // The island's ground changed: leaves over what is now the sea go, the others settle on the ground as it is now.
    public static void Reground(IntPtr grid)
    {
        if (!Sets.TryGetValue(grid, out var set)) return;
        int gone = 0;
        for (int i = set.Items.Count - 1; i >= 0; i--)
        {
            var it = set.Items[i];
            if (!Ground.Height(it.Pos, out float y, out _) || Ground.Lava(it.Pos)) { set.Items.RemoveAt(i); gone++; continue; }
            if (Mathf.Abs(y - it.Pos.y) > 0.005f) { it.Pos.y = y; set.Items[i] = it; }
        }
        set.Dirty = true;
        if (gone > 0) Plugin.L.LogInfo($"Leaves: {gone} washed away with the ground.");
    }

    // In winter the snow covers the leaves bit by bit; in spring the last ones rot away while the snow thaws.
    // Keep (a test switch) leaves them all lying where they are.
    public static bool Keep;

    public static void Winter(bool on)
    {
        _winter = on;
        if (on) Fade(36f, 4f);
    }

    public static void Fade(float spread, float after = 0f)
    {
        if (Keep) return;
        float now = Time.time;
        foreach (var s in Sets.Values)
        {
            bool seen = View.Visible(s.Centre, s.Radius);
            for (int i = 0; i < s.Items.Count; i++)
            {
                var it = s.Items[i];
                if (it.BuryAt > 0f) continue;
                it.BuryAt = seen ? now + after + Rnd * spread : now;
                s.Items[i] = it;
            }
            s.Dirty = true;
        }
    }

    static Set SetOf(IslandGrid grid)
    {
        if (Sets.TryGetValue(grid.Pointer, out var set)) return set;
        var paper = Ground.Paper();
        if (paper == null) return null;
        var size = grid.size;
        Vector3 origin = grid.transform.position;
        set = new Set
        {
            Grid = grid,
            Centre = origin + new Vector3(size.x * 0.5f, 0f, size.y * 0.5f),
            Radius = Mathf.Sqrt(size.x * size.x + size.y * size.y) * 0.5f + 2f,
            V = new Vector3[Cap * 4],
            Uv = new Vector2[Cap * 4],
            GV = new Il2CppStructArray<UV3>(Cap * 4),
            GUv = new Il2CppStructArray<UV2>(Cap * 4),
        };
        set.Go = new GameObject("dice-seasons-litter");
        Object.DontDestroyOnLoad(set.Go);
        set.Go.layer = Ground.Layer();
        set.Mesh = new Mesh { name = "dice-seasons-litter" };
        set.Mesh.MarkDynamic();
        // Fixed layout: every item has its four corners; unused ones wait far below the sea.
        var normals = new Vector3[Cap * 4];
        var tri = new int[Cap * 6];
        for (int i = 0; i < Cap; i++)
        {
            int b = i * 4, o = i * 6;
            tri[o] = b; tri[o + 1] = b + 1; tri[o + 2] = b + 2; tri[o + 3] = b; tri[o + 4] = b + 2; tri[o + 5] = b + 3;
        }
        for (int i = 0; i < normals.Length; i++) { normals[i] = Vector3.up; set.V[i] = Away; }
        var gn = new Il2CppStructArray<UV3>(Cap * 4);
        Fall.Copy(normals, gn);
        Fall.Copy(set.V, set.GV);
        Fall.Copy(set.Uv, set.GUv);
        set.Mesh.vertices = set.GV;
        set.Mesh.normals = gn;
        set.Mesh.uv = set.GUv;
        set.Mesh.triangles = new Il2CppStructArray<int>(tri);
        set.Mesh.bounds = new Bounds(set.Centre, new Vector3(size.x + 4f, 12f, size.y + 4f));
        set.Go.AddComponent<MeshFilter>().sharedMesh = set.Mesh;
        var r = set.Go.AddComponent<MeshRenderer>();
        r.sharedMaterial = paper;
        r.shadowCastingMode = ShadowCastingMode.Off;
        Sets[grid.Pointer] = set;
        return set;
    }

    public static int Count(IslandGrid grid) => grid != null && Sets.TryGetValue(grid.Pointer, out var s) ? s.Items.Count : 0;

    public static int Total { get { int n = 0; foreach (var s in Sets.Values) n += s.Items.Count; return n; } }

    public static void Clear()
    {
        foreach (var s in Sets.Values)
        {
            if (s.Go != null) Object.Destroy(s.Go);
            if (s.Mesh != null) Object.Destroy(s.Mesh);
        }
        Sets.Clear();
    }

    // Leaves blown up by gusts or pushed by the mouse fly again.
    // Villagers: the nearest loose leaf (not one already raked into a heap) within r of a point.
    public static bool Nearest(Vector3 at, float r, out Vector3 pos)
    {
        pos = default;
        var grid = Ground.At(at);
        if (grid is null || !Sets.TryGetValue(grid.Pointer, out var set)) return false;
        float best = r * r;
        bool found = false;
        foreach (var it in set.Items)
        {
            if (it.Heap || it.BuryAt > 0f) continue;
            float dx = it.Pos.x - at.x, dz = it.Pos.z - at.z, d = dx * dx + dz * dz;
            if (d < best) { best = d; pos = it.Pos; found = true; }
        }
        return found;
    }

    // A villager's rake: up to max loose leaves within r of `at` go onto the heap at `heap`, a low cone of leaves
    // lying every which way; a few fly up on the way.
    public static int Rake(Vector3 at, float r, int max, Vector3 heap)
    {
        var grid = Ground.At(at);
        if (grid is null || !Sets.TryGetValue(grid.Pointer, out var set) || !Ground.Height(heap, out float hy, out _)) return 0;
        int n = 0;
        float r2 = r * r;
        bool seen = View.Visible(at, 1f);
        for (int i = set.Items.Count - 1; i >= 0 && n < max; i--)
        {
            var it = set.Items[i];
            if (it.Heap) continue;
            float dx = it.Pos.x - at.x, dz = it.Pos.z - at.z;
            if (dx * dx + dz * dz > r2) continue;
            if (seen && Fall.Particles && Rnd < 0.35f)
            {
                var to = (heap - it.Pos); to.y = 0f;
                Fall.Leaf(it.Pos + Vector3.up * 0.03f, to.normalized * (0.4f + Rnd * 0.4f) + Vector3.up * (0.4f + Rnd * 0.5f), it.Cell, it.Size);
            }
            float d = 0.24f * Mathf.Sqrt(Rnd), a = Rnd * Mathf.PI * 2f;
            it.Pos = new Vector3(heap.x + Mathf.Cos(a) * d, hy, heap.z + Mathf.Sin(a) * d);
            it.Lift = 0.012f + 0.1f * Mathf.Pow(1f - d / 0.24f, 1.3f) * (0.6f + 0.4f * Rnd);
            it.Tilt = (Rnd - 0.5f) * 1.1f;
            it.Yaw = Rnd * 360f;
            it.Heap = true;
            set.Items[i] = it;
            set.Dirty = true;
            n++;
        }
        return n;
    }

    public static int Kick(Vector3 at, float radius, Vector3 push)
    {
        var grid = Ground.At(at);
        if (grid is null || !Sets.TryGetValue(grid.Pointer, out var set)) return 0;
        int n = 0;
        float r2 = radius * radius;
        for (int i = set.Items.Count - 1; i >= 0 && n < 40; i--)
        {
            var it = set.Items[i];
            float dx = it.Pos.x - at.x, dz = it.Pos.z - at.z;
            if (dx * dx + dz * dz > r2) continue;
            var away = new Vector3(dx, 0f, dz).normalized;
            Fall.Leaf(it.Pos + Vector3.up * 0.03f, push * (0.6f + Rnd * 0.8f) + away * (0.3f + Rnd * 0.4f) + Vector3.up * (0.6f + Rnd * 0.9f), it.Cell, it.Size);
            set.Items.RemoveAt(i);
            set.Dirty = true;
            n++;
        }
        return n;
    }

    public static void Frame(float t)
    {
        if (Sets.Count == 0) return;
        foreach (var s in Sets.Values)
        {
            if (s.Items.Count == 0) continue;
            bool seen = View.Visible(s.Centre, s.Radius);
            if (!Keep) Bury(s, t, seen);
            // A few leaves inside strong gusts take off.
            if (!Fall.Particles || !seen || _winter) continue;
            for (int k = 0; k < 6 && s.Items.Count > 0; k++)
            {
                int i = R.Next(s.Items.Count);
                var it = s.Items[i];
                if (!View.Near(it.Pos)) continue;
                float g = Wind.Gust(it.Pos, t);
                if (g < 0.55f || Rnd > (g - 0.5f) * 0.35f) continue;
                var w = Wind.At(it.Pos, t);
                Fall.Leaf(it.Pos + Vector3.up * 0.02f, w * 1.4f + Vector3.up * (0.4f + Rnd * 0.8f), it.Cell, it.Size);
                s.Items.RemoveAt(i);
                s.Dirty = true;
            }
        }
        if (Time.unscaledTime < _nextBuild) return;
        _nextBuild = Time.unscaledTime + 0.25f;
        foreach (var s in Sets.Values)
            if (s.Dirty && View.Visible(s.Centre, s.Radius)) Build(s, t);
    }

    // Covered or rotting leaves shrink away over a few seconds.
    static void Bury(Set s, float t, bool seen)
    {
        for (int i = s.Items.Count - 1; i >= 0; i--)
        {
            var it = s.Items[i];
            if (it.BuryAt <= 0f || t < it.BuryAt) continue;
            if (!seen || t > it.BuryAt + 5f) s.Items.RemoveAt(i);
            s.Dirty = true;
        }
    }

    static void Build(Set s, float t)
    {
        s.Dirty = false;
        if (s.Mesh == null) return;
        int n = Math.Min(s.Items.Count, Cap);
        var v = s.V;
        for (int i = 0; i < n; i++)
        {
            var it = s.Items[i];
            float size = it.Size;
            if (it.BuryAt > 0f && t > it.BuryAt) { size *= Mathf.Clamp01(1f - (t - it.BuryAt) / 5f); s.Dirty = true; }
            var rot = Quaternion.Euler(it.Tilt * 40f, it.Yaw, it.Tilt * 25f);
            float w = size * 0.6f;
            var p = it.Pos + Vector3.up * it.Lift;
            int b = i * 4;
            v[b] = p + rot * new Vector3(0f, 0f, size);
            v[b + 1] = p + rot * new Vector3(w, 0f, 0f);
            v[b + 2] = p + rot * new Vector3(0f, 0f, -size);
            v[b + 3] = p + rot * new Vector3(-w, 0f, 0f);
            var c = Cells.Uv(it.Cell);
            s.Uv[b] = c; s.Uv[b + 1] = c; s.Uv[b + 2] = c; s.Uv[b + 3] = c;
        }
        for (int i = n * 4; i < s.Shown * 4; i++) v[i] = Away;
        s.Shown = n;
        Fall.Copy(v, s.GV);
        Fall.Copy(s.Uv, s.GUv);
        s.Mesh.vertices = s.GV;
        s.Mesh.uv = s.GUv;
    }
}
