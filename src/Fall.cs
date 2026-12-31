using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using UV2 = UnityEngine.Vector2;
using UV3 = UnityEngine.Vector3;

namespace Seasons;

internal enum Bit : byte { None, Leaf, Petal, Flake }

// Everything that flies: leaves, petals and snow. Each one has its own little physics (wind, eddies, the swing of a
// falling leaf, its own spin) and all are drawn as one mesh in the game's paper material. Looks only.
internal static class Fall
{
    const int Max = 3000, Per = 8;
    struct P
    {
        public Bit Kind;
        public Vector3 Pos, Vel, Spin;
        public Quaternion Rot;
        public Vector2 Swing;
        public float Phase, Freq, Size, Sink, Age, Life, GroundY, Shrink;
        public int Tile;
        public bool OnLand, Floating;
        public byte Cell;
    }

    static readonly P[] Ps = new P[Max];
    static readonly Stack<int> Free = new();
    static readonly System.Random R = new();
    static GameObject _go;
    static Mesh _mesh;
    // Written here, then copied into the game's arrays in one block per frame.
    static readonly Vector3[] _v = new Vector3[Max * Per];
    static readonly Vector3[] _n = new Vector3[Max * Per];
    static readonly Vector2[] _uv = new Vector2[Max * Per];
    static Il2CppStructArray<UV3> _gv, _gn;
    static Il2CppStructArray<UV2> _guv;
    static bool _uvDirty, _broken, _ready;
    static float _carry, _snowStart = -1f;
    static readonly Vector3 Away = new(0f, -9999f, 0f);
    public static int Alive { get; private set; }
    public static float SnowIntensity { get; private set; }
    public static bool Particles = true;

    static float Rnd => (float)R.NextDouble();
    static float Range(float a, float b) => a + (b - a) * Rnd;

    static bool Ready()
    {
        if (_broken) return false;
        if (_ready) return true;
        var paper = Ground.Paper();
        if (paper == null) return false;
        try
        {
            _go = new GameObject("dice-seasons-fall");
            Object.DontDestroyOnLoad(_go);
            _go.layer = Ground.Layer();
            _mesh = new Mesh { name = "dice-seasons-fall" };
            _mesh.MarkDynamic();
            _gv = new Il2CppStructArray<UV3>(Max * Per);
            _gn = new Il2CppStructArray<UV3>(Max * Per);
            _guv = new Il2CppStructArray<UV2>(Max * Per);
            var tris = new int[Max * 12];
            for (int i = 0; i < Max; i++)
            {
                int b = i * Per, o = i * 12;
                tris[o] = b; tris[o + 1] = b + 1; tris[o + 2] = b + 2;
                tris[o + 3] = b; tris[o + 4] = b + 2; tris[o + 5] = b + 3;
                tris[o + 6] = b + 4; tris[o + 7] = b + 5; tris[o + 8] = b + 6;
                tris[o + 9] = b + 4; tris[o + 10] = b + 6; tris[o + 11] = b + 7;
            }
            for (int i = 0; i < Max * Per; i++) { _v[i] = Away; _n[i] = Vector3.up; }
            Copy(_v, _gv);
            Copy(_n, _gn);
            Copy(_uv, _guv);
            _mesh.vertices = _gv;
            _mesh.normals = _gn;
            _mesh.uv = _guv;
            _mesh.triangles = new Il2CppStructArray<int>(tris);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 5000f);
            _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var r = _go.AddComponent<MeshRenderer>();
            r.sharedMaterial = paper;
            r.shadowCastingMode = ShadowCastingMode.Off;
            Free.Clear();
            for (int i = Max - 1; i >= 0; i--) { Ps[i].Kind = Bit.None; Free.Push(i); }
            Alive = 0;
            _ready = true;
            return true;
        }
        catch (Exception e) { _broken = true; Plugin.Report("fall mesh", e); return false; }
    }

    public static void Clear()
    {
        if (_go != null) Object.Destroy(_go);
        if (_mesh != null) Object.Destroy(_mesh);
        _go = null; _mesh = null; _gv = null; _gn = null; _guv = null; _ready = false;
        Free.Clear();
        Alive = 0;
        _snowStart = -1f;
    }

    public static void KillAll()
    {
        if (!_ready) return;
        for (int i = 0; i < Max; i++) if (Ps[i].Kind != Bit.None) Kill(i);
    }

    static int Take(Bit kind, Vector3 pos, Vector3 vel, byte cell, float size)
    {
        if (!Particles || !Ready() || Free.Count == 0) return -1;
        int i = Free.Pop();
        ref var p = ref Ps[i];
        p = new P
        {
            Kind = kind, Pos = pos, Vel = vel, Cell = cell, Size = size,
            Rot = Rand.Rotation(R),
            Spin = new Vector3(Range(-260f, 260f), Range(-200f, 200f), Range(-260f, 260f)),
            Phase = Range(0f, 6.28f), Freq = Range(0.6f, 1.6f),
            Swing = Rand.OnCircle(R),
            Sink = kind == Bit.Flake ? Range(0.45f, 0.8f) : kind == Bit.Petal ? Range(0.22f, 0.38f) : Range(0.32f, 0.55f),
            Tile = int.MinValue,
        };
        var uv = Cells.Uv(cell);
        for (int k = 0; k < Per; k++) _uv[i * Per + k] = uv;
        _uvDirty = true;
        Alive++;
        return i;
    }

    public static void Leaf(Vector3 pos, Vector3 vel, byte cell, float size = 0.06f) => Take(Bit.Leaf, pos, vel, cell, size * Range(0.8f, 1.25f));
    public static void Petal(Vector3 pos, Vector3 vel, byte cell) => Take(Bit.Petal, pos, vel, cell, Range(0.035f, 0.05f));
    public static void Flake(Vector3 pos, Vector3 vel, float size = 0.035f) => Take(Bit.Flake, pos, vel, Cells.White, size * Range(0.7f, 1.4f));

    static void Kill(int i)
    {
        Ps[i].Kind = Bit.None;
        int b = i * Per;
        for (int k = 0; k < Per; k++) _v[b + k] = Away;
        Free.Push(i);
        Alive--;
    }

    // Every frame from the driver.
    public static void Frame(float dt, float t, SeasonKind season, SeasonLook look)
    {
        if (!_ready && !Particles) return;
        if (Particles) Weather(dt, t, season, look);
        if (!_ready) return;
        try { Step(dt, t); }
        catch (Exception e) { Plugin.Report("fall step", e); }
    }

    // Weather that comes from the sky. Snowfall drifts between light flurries and blizzards.
    static void Weather(float dt, float t, SeasonKind season, SeasonLook look)
    {
        Wind.Storm = 0f;
        if (season != SeasonKind.Winter || look.WeatherRate <= 0) { _snowStart = -1f; SnowIntensity = 0f; return; }
        float n = Noise.Perlin(t * 0.011f, 4.2f);
        float intensity = Mathf.Lerp(0.12f, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n - 0.25f) * 1.8f)));
        SnowIntensity = intensity;
        if (intensity > 0.8f) Wind.Storm = (intensity - 0.8f) * 3f;
        float area = Mathf.Clamp(View.Wide / 60f, 0.5f, 3f);
        float top = Mathf.Clamp(View.Height * 0.3f, 5f, 16f);
        if (_snowStart < 0f)
        {
            _snowStart = t;
            int fill = (int)Mathf.Min(look.WeatherRate * intensity * area * area * 3f, 700f);
            for (int i = 0; i < fill; i++) SnowAt(Range(0f, top));
        }
        _carry += look.WeatherRate * intensity * area * area * dt;
        int count = Mathf.Min((int)_carry, 120);
        _carry -= count;
        for (int i = 0; i < count && Alive < 1100; i++) SnowAt(top * Range(0.8f, 1.1f));

        void SnowAt(float height)
        {
            var w = Wind.At(View.Focus, t);
            var pos = View.Focus + new Vector3(Range(-0.6f, 0.6f) * View.Wide, height, Range(-0.6f, 0.6f) * View.Wide) - w * (height / 0.6f) * 0.8f;
            Flake(pos, w + Vector3.down * 0.6f, look.WeatherSize * 0.18f);
        }
    }

    static void Step(float dt, float t)
    {
        dt = Mathf.Min(dt, 0.05f);
        float blend = 1f - Mathf.Exp(-dt * 2.6f);
        for (int i = 0; i < Max; i++)
        {
            ref var p = ref Ps[i];
            if (p.Kind == Bit.None) continue;
            p.Age += dt;
            if (p.Floating)
            {
                // A leaf on the sea floats for a moment, soaks through and sinks out of sight.
                p.Vel = Vector3.Lerp(p.Vel, Wind.At(p.Pos, t) * 0.12f, dt);
                p.Pos += p.Vel * dt;
                float sunk = Mathf.Max(0f, p.Age - p.Life);
                p.Pos.y = Ground.WaterLevel + 0.01f - sunk * 0.1f;
                p.Shrink = 1f - sunk / 1.2f;
                p.Rot = Quaternion.AngleAxis(p.Spin.y * 0.08f * dt, Vector3.up) * p.Rot;
                if (p.Shrink <= 0f) { Kill(i); continue; }
            }
            else
            {
                var w = Wind.At(p.Pos, t);
                float ph = p.Phase + p.Age * p.Freq * 6.2832f;
                float s = Mathf.Sin(ph);
                Vector3 target;
                if (p.Kind == Bit.Flake)
                {
                    var eddy = Wind.Eddy(p.Pos, t) * 0.45f;
                    target = w * 0.9f + eddy + new Vector3(p.Swing.x, 0f, p.Swing.y) * (s * 0.12f) + Vector3.down * p.Sink + Gale.Swirl(p.Pos);
                }
                else
                {
                    // A falling leaf swings like a pendulum and sinks faster while edge-on.
                    var eddy = Wind.Eddy(p.Pos, t) * (p.Kind == Bit.Petal ? 0.55f : 0.4f);
                    float sink = p.Sink * (0.5f + 0.8f * Mathf.Abs(Mathf.Cos(ph)));
                    target = w * 0.85f + eddy + new Vector3(p.Swing.x, 0f, p.Swing.y) * (s * 0.5f) + Vector3.down * sink + Gale.Swirl(p.Pos);
                }
                p.Vel = Vector3.Lerp(p.Vel, target, blend);
                p.Pos += p.Vel * dt;
                p.Rot = (p.Rot * Quaternion.Euler(p.Spin * dt)).normalized;

                int tile = Mathf.FloorToInt(p.Pos.x * 4f) * 73856093 ^ Mathf.FloorToInt(p.Pos.z * 4f) * 19349663;
                if (tile != p.Tile)
                {
                    p.Tile = tile;
                    p.OnLand = Ground.Height(p.Pos, out p.GroundY, out _);
                    // Drifted into the side of a hill or a cliff: gone.
                    if (p.Pos.y < p.GroundY - 0.08f) { Kill(i); continue; }
                }
                if (p.Pos.y <= p.GroundY + 0.01f)
                {
                    if (p.Kind == Bit.Flake) { Kill(i); continue; }
                    if (p.OnLand)
                    {
                        if (Ground.Solid(p.Pos, out float gy))
                        {
                            Litter.Add(new Vector3(p.Pos.x, gy, p.Pos.z), p.Cell, p.Rot.Yaw, p.Size);
                            Kill(i);
                            continue;
                        }
                        // On the very edge: it slides off and falls on below.
                        p.GroundY = Ground.Below(p.Pos, out p.OnLand);
                        p.Vel += new Vector3(p.Vel.x, 0f, p.Vel.z).normalized * 0.2f;
                    }
                    else
                    {
                        p.Floating = true; p.Age = 0f; p.Life = Range(0.6f, 1.6f); p.Shrink = 1f;
                        p.Vel *= 0.2f;
                    }
                }
                if (p.Age > 90f || !View.Near(p.Pos, 25f)) { Kill(i); continue; }
            }
            Write(i, ref p);
        }
        Copy(_v, _gv);
        Copy(_n, _gn);
        _mesh.vertices = _gv;
        _mesh.normals = _gn;
        if (_uvDirty) { Copy(_uv, _guv); _mesh.uv = _guv; _uvDirty = false; }
    }

    internal static unsafe void Copy(Vector3[] from, Il2CppStructArray<UV3> to)
    {
        long bytes = (long)from.Length * sizeof(Vector3);
        fixed (Vector3* src = from) Buffer.MemoryCopy(src, (void*)(to.Pointer + 4 * IntPtr.Size), bytes, bytes);
    }

    internal static unsafe void Copy(Vector3[] from, int count, Il2CppStructArray<UV3> to)
    {
        long bytes = (long)Math.Min(count, Math.Min(from.Length, to.Length)) * sizeof(Vector3);
        fixed (Vector3* src = from) Buffer.MemoryCopy(src, (void*)(to.Pointer + 4 * IntPtr.Size), bytes, bytes);
    }

    internal static unsafe void Copy(Vector2[] from, int count, Il2CppStructArray<UV2> to)
    {
        long bytes = (long)Math.Min(count, Math.Min(from.Length, to.Length)) * sizeof(Vector2);
        fixed (Vector2* src = from) Buffer.MemoryCopy(src, (void*)(to.Pointer + 4 * IntPtr.Size), bytes, bytes);
    }

    internal static unsafe void Copy(Vector2[] from, Il2CppStructArray<UV2> to)
    {
        long bytes = (long)from.Length * sizeof(Vector2);
        fixed (Vector2* src = from) Buffer.MemoryCopy(src, (void*)(to.Pointer + 4 * IntPtr.Size), bytes, bytes);
    }

    static void Write(int i, ref P p)
    {
        int b = i * Per;
        float size = p.Size;
        if (p.Floating) size *= Mathf.Clamp01(p.Shrink);
        var rot = p.Rot;
        if (p.Kind == Bit.Flake)
        {
            var a = rot * new Vector3(size, 0f, 0f);
            var u = rot * new Vector3(0f, size, 0f);
            var f = rot * new Vector3(0f, 0f, size);
            _v[b] = p.Pos - a; _v[b + 1] = p.Pos + u; _v[b + 2] = p.Pos + a; _v[b + 3] = p.Pos - u;
            _v[b + 4] = p.Pos - f; _v[b + 5] = p.Pos + u; _v[b + 6] = p.Pos + f; _v[b + 7] = p.Pos - u;
            for (int k = 0; k < Per; k++) _n[b + k] = Vector3.up;
            return;
        }
        float width = p.Kind == Bit.Petal ? size * 0.85f : size * 0.55f;
        var c0 = p.Pos + rot * new Vector3(0f, 0f, size);
        var c1 = p.Pos + rot * new Vector3(width, width * 0.25f, 0f);
        var c2 = p.Pos + rot * new Vector3(0f, 0f, -size);
        var c3 = p.Pos + rot * new Vector3(-width, width * 0.25f, 0f);
        _v[b] = c0; _v[b + 1] = c1; _v[b + 2] = c2; _v[b + 3] = c3;
        _v[b + 4] = c0; _v[b + 5] = c3; _v[b + 6] = c2; _v[b + 7] = c1;
        var n = rot * Vector3.up;
        var back = -n;
        _n[b] = n; _n[b + 1] = n; _n[b + 2] = n; _n[b + 3] = n;
        _n[b + 4] = back; _n[b + 5] = back; _n[b + 6] = back; _n[b + 7] = back;
    }
}
