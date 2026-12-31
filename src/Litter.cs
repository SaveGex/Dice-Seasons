using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Seasons;

// Fallen leaves lying on the ground, one mesh per island. Gusts and the mouse can lift them again. Looks only.
internal static class Litter
{
    const int Cap = 2600;
    struct Item { public Vector3 Pos; public float Yaw, Size, Tilt; public byte Cell; }
    sealed class Set
    {
        public IslandGrid Grid;
        public readonly List<Item> Items = new();
        public GameObject Go;
        public Mesh Mesh;
        public bool Dirty;
    }

    static readonly Dictionary<IntPtr, Set> Sets = new();
    static readonly System.Random R = new();
    static float _nextBuild;
    static float Rnd => (float)R.NextDouble();

    public static void Add(Vector3 pos, byte cell, float yaw, float size)
    {
        var grid = Ground.At(pos);
        if (grid == null) return;
        var set = SetOf(grid);
        if (set == null) return;
        if (set.Items.Count >= Cap) set.Items.RemoveAt(R.Next(set.Items.Count));
        set.Items.Add(new Item { Pos = pos, Yaw = yaw, Size = size, Tilt = (Rnd - 0.5f) * 0.3f, Cell = cell });
        set.Dirty = true;
    }

    static Set SetOf(IslandGrid grid)
    {
        if (Sets.TryGetValue(grid.Pointer, out var set) && set.Go != null) return set;
        var paper = Ground.Paper();
        if (paper == null) return null;
        set = new Set { Grid = grid };
        set.Go = new GameObject("dice-seasons-litter");
        Object.DontDestroyOnLoad(set.Go);
        set.Go.layer = Ground.Layer();
        set.Mesh = new Mesh { name = "dice-seasons-litter" };
        set.Mesh.MarkDynamic();
        set.Go.AddComponent<MeshFilter>().sharedMesh = set.Mesh;
        var r = set.Go.AddComponent<MeshRenderer>();
        r.sharedMaterial = paper;
        r.shadowCastingMode = ShadowCastingMode.Off;
        Sets[grid.Pointer] = set;
        return set;
    }

    public static int Count(IslandGrid grid) => grid != null && Sets.TryGetValue(grid.Pointer, out var s) ? s.Items.Count : 0;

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
    public static int Kick(Vector3 at, float radius, Vector3 push)
    {
        var grid = Ground.At(at);
        if (grid == null || !Sets.TryGetValue(grid.Pointer, out var set)) return 0;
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
        // A few leaves inside strong gusts take off.
        if (Fall.Particles)
            foreach (var s in Sets.Values)
            {
                if (s.Items.Count == 0) continue;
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
        foreach (var s in Sets.Values) if (s.Dirty) Build(s);
    }

    static void Build(Set s)
    {
        s.Dirty = false;
        if (s.Mesh == null) return;
        int n = s.Items.Count;
        var v = new Vector3[n * 4];
        var uv = new Vector2[n * 4];
        var tri = new int[n * 6];
        for (int i = 0; i < n; i++)
        {
            var it = s.Items[i];
            var rot = Quaternion.Euler(it.Tilt * 40f, it.Yaw, it.Tilt * 25f);
            float w = it.Size * 0.6f;
            var p = it.Pos + Vector3.up * (0.012f + (i % 7) * 0.0012f);
            int b = i * 4;
            v[b] = p + rot * new Vector3(0f, 0f, it.Size);
            v[b + 1] = p + rot * new Vector3(w, 0f, 0f);
            v[b + 2] = p + rot * new Vector3(0f, 0f, -it.Size);
            v[b + 3] = p + rot * new Vector3(-w, 0f, 0f);
            var c = Cells.Uv(it.Cell);
            uv[b] = uv[b + 1] = uv[b + 2] = uv[b + 3] = c;
            int o = i * 6;
            tri[o] = b; tri[o + 1] = b + 1; tri[o + 2] = b + 2; tri[o + 3] = b; tri[o + 4] = b + 2; tri[o + 5] = b + 3;
        }
        s.Mesh.Clear();
        s.Mesh.vertices = new Il2CppStructArray<Vector3>(v);
        s.Mesh.uv = new Il2CppStructArray<Vector2>(uv);
        s.Mesh.triangles = new Il2CppStructArray<int>(tri);
        s.Mesh.RecalculateNormals();
        s.Mesh.RecalculateBounds();
    }
}
