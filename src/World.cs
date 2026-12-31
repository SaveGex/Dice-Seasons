using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Seasons;

// Where the camera looks, which island is under a point and how high its ground is there.
internal static class View
{
    public static Camera Cam;
    public static Vector3 Focus;
    public static float Wide = 60f, Height = 30f;

    public static void Update()
    {
        if (Cam == null || !Cam.isActiveAndEnabled) Cam = Camera.main ?? Object.FindObjectOfType<Camera>();
        if (Cam == null) return;
        var t = Cam.transform;
        var f = t.forward;
        var p = t.position;
        Focus = f.y < -0.05f ? p + f * (p.y / -f.y) : p + f * 80f;
        Focus.y = 0;
        Height = Mathf.Clamp(p.y, 5f, 400f);
        Wide = Mathf.Clamp(Height * 1.8f, 20f, 500f);
    }

    public static bool Near(Vector3 p, float extra = 0f) =>
        Mathf.Abs(p.x - Focus.x) < Wide * 0.6f + extra && Mathf.Abs(p.z - Focus.z) < Wide * 0.6f + extra;
}

internal static class Ground
{
    public const float WaterLevel = -0.06f;
    struct Entry { public IslandGrid Grid; public Vector3 Origin; public int2 Size; public bool Snow; }
    static readonly List<Entry> Grids = new();
    static Material _paper;

    public static IEnumerable<IslandGrid> All { get { foreach (var e in Grids) if (e.Grid != null) yield return e.Grid; } }

    public static void Refresh()
    {
        Grids.Clear();
        foreach (var g in Resources.FindObjectsOfTypeAll<IslandGrid>())
        {
            if (g == null || !g.gameObject.scene.IsValid()) continue;
            bool snow = false;
            try { snow = g.island?.Skins?.Biome == DiceKingdoms.Interface.Biome.SNOW; } catch (System.Exception) { }
            Grids.Add(new Entry { Grid = g, Origin = g.transform.position, Size = g.size, Snow = snow });
        }
    }

    public static IslandGrid At(Vector3 p)
    {
        foreach (var e in Grids)
        {
            float x = p.x - e.Origin.x, z = p.z - e.Origin.z;
            if (x >= 0 && z >= 0 && x < e.Size.x && z < e.Size.y && e.Grid != null) return e.Grid;
        }
        return null;
    }

    public static bool IsSnow(IslandGrid g)
    {
        foreach (var e in Grids) if (e.Grid == g) return e.Snow;
        return false;
    }

    // Ground height under a point; false over the sea (y is then the water level).
    public static bool Height(Vector3 p, out float y, out IslandGrid grid)
    {
        grid = At(p);
        y = WaterLevel;
        if (grid == null) return false;
        var o = grid.transform.position;
        float h;
        try { h = grid.Height(new float2(p.x - o.x, p.z - o.z)); } catch (System.Exception) { return false; }
        if (h < -0.3f) return false;
        y = o.y + h;
        return true;
    }

    // The islands' own paper material with the untouched palette: falling leaves, litter and the new trees use it, so
    // they are lit and coloured like everything else in the game.
    public static Material Paper()
    {
        if (_paper != null) return _paper;
        foreach (var e in Grids)
        {
            var r = e.Grid?.groundMeshFilter?.GetComponent<MeshRenderer>();
            if (r?.sharedMaterial == null) continue;
            _paper = new Material(r.sharedMaterial) { name = "dice-seasons-paper" };
            _paper.hideFlags = HideFlags.HideAndDontSave;
            return _paper;
        }
        return null;
    }

    public static int Layer()
    {
        foreach (var e in Grids) if (e.Grid?.natureParent != null) return e.Grid.natureParent.gameObject.layer;
        return 0;
    }
}

// Palette cells (x from the left, y from the bottom of the game's 8x8 palette).
internal static class Cells
{
    public static Vector2 Uv(byte cell) => new(((cell & 7) + 0.5f) / 8f, ((cell >> 3) + 0.5f) / 8f);
    static byte C(int x, int y) => (byte)(x | (y << 3));
    public static readonly byte Trunk = C(0, 2), Snow = C(2, 2), White = C(5, 2), Rain = C(2, 1);
    public static readonly byte SpringLight = C(1, 2), SpringDark = C(1, 1), SummerLight = C(4, 0), SummerDark = C(6, 1);
    public static readonly byte TurningLight = C(4, 1), TurningDark = C(5, 3);
    public static readonly byte YellowLight = C(1, 4), YellowDark = C(1, 3), OrangeLight = C(1, 5), OrangeDark = C(0, 6);
    public static readonly byte RedLight = C(1, 6), RedDark = C(0, 0), BrownLight = C(3, 0), BrownDark = C(0, 3);
    public static readonly byte PinkLight = C(3, 2), PinkDark = C(7, 2), BlossomLight = C(5, 2), BlossomDark = C(3, 1);
}

// Gradient noise like Mathf.PerlinNoise (0..1), but computed here: the game's own one is a native call, and the
// flakes and leaves ask for it thousands of times a frame.
internal static class Noise
{
    static readonly int[] P = new int[512];

    static Noise()
    {
        var r = new System.Random(1501690);
        var p = new int[256];
        for (int i = 0; i < 256; i++) p[i] = i;
        for (int i = 255; i > 0; i--) { int j = r.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
        for (int i = 0; i < 512; i++) P[i] = p[i & 255];
    }

    static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
    static float Grad(int h, float x, float y) => (h & 3) switch { 0 => x + y, 1 => -x + y, 2 => x - y, _ => -x - y };

    public static float Perlin(float x, float y)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
        float xf = x - xi, yf = y - yi;
        xi &= 255; yi &= 255;
        float u = Fade(xf), v = Fade(yf);
        int aa = P[P[xi] + yi], ab = P[P[xi] + yi + 1], ba = P[P[xi + 1] + yi], bb = P[P[xi + 1] + yi + 1];
        float x1 = Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1f, yf), u);
        float x2 = Lerp(Grad(ab, xf, yf - 1f), Grad(bb, xf - 1f, yf - 1f), u);
        return Lerp(x1, x2, v) * 0.5f + 0.5f;
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

// The wind: its direction wanders, its strength breathes, and gusts sweep across the map downwind. Looks only.
internal static class Wind
{
    static readonly float Seed = (float)new System.Random().NextDouble() * 1000f;
    public static Vector3 Dir = Vector3.right;
    public static float Strength = 0.3f, Storm;

    public static void Update(float t)
    {
        float a = Seed + (Noise.Perlin(t * 0.004f, Seed) - 0.5f) * 5f + (Noise.Perlin(t * 0.03f, Seed + 7f) - 0.5f) * 0.8f;
        Dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
        Strength = 0.12f + 0.55f * Noise.Perlin(t * 0.025f, Seed + 13f) + Storm;
    }

    // 0 in calm air, up to about 1.2 inside a gust. Gust fronts travel downwind.
    public static float Gust(Vector3 p, float t)
    {
        float along = p.x * Dir.x + p.z * Dir.z, across = p.z * Dir.x - p.x * Dir.z;
        float n = Noise.Perlin((along - t * 3.5f) * 0.07f + Seed, across * 0.045f + t * 0.04f);
        return Mathf.Max(0f, n - 0.52f) * 2.6f;
    }

    public static Vector3 At(Vector3 p, float t) => Dir * (Strength * (1f + Gust(p, t) * 1.6f));

    // Small eddies, -1..1 on each axis.
    public static Vector3 Eddy(Vector3 p, float t)
    {
        float x = Noise.Perlin(p.x * 0.35f + t * 0.5f, p.z * 0.35f + Seed) - 0.5f;
        float y = Noise.Perlin(p.z * 0.35f - t * 0.4f, p.y * 0.5f + Seed + 3f) - 0.5f;
        float z = Noise.Perlin(p.y * 0.5f + Seed + 9f, p.x * 0.35f - t * 0.45f) - 0.5f;
        return new Vector3(x, y * 0.6f, z) * 2f;
    }
}
