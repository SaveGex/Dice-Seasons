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

// Snowdrifts as a soft layer of snow: a grid of snow depths every 7 cm, laid in pieces of about a metre, drawn with
// smooth normals. Through the winter the snow piles up in the lee of trees, rocks and houses and here and there in the
// open. The cursor ploughs it: a slow stroke leaves a dent, a fast one shoves the snow into a ridge in front and to the
// sides and throws some of it up; a heap that grows too steep slides down. While it snows, dents fill up again. A new
// building clears its ground, spring melts it all. Only a piece that changed and can be seen is rebuilt. Looks only.
internal static class Drifts
{
    const float Cell = 0.07f;
    const int N = 16;             // snow samples a piece owns along each side
    const int M = N + 1;          // vertices along each side (the last row is the next piece's first)
    const float Sink = 0.02f;     // snow thinner than this stays under the ground
    const float MaxDepth = 0.5f;
    const float Cliff = 0.06f;    // ground steps higher than this break the snow
    const float Talus = Cell * 0.85f;
    const int MaxPieces = 2400;

    sealed class Piece
    {
        public int Cx, Cz;
        public float X0, Z0;
        public IntPtr Island;
        public readonly float[] G = new float[M * M];   // ground height at each vertex; NaN over the sea
        public readonly float[] D = new float[N * N];   // snow depth now
        public readonly float[] R0 = new float[N * N];  // depth it piles up to by the last turn of winter
        public readonly bool[] Off = new bool[N * N];   // no snow can lie here: sea, a cliff edge, a building
        public readonly Vector3[] V = new Vector3[M * M], Nn = new Vector3[M * M];
        public readonly float[] Y = new float[M * M];
        public readonly float[] Taper = new float[M * M];  // 0 near a cliff or the shore, 1 well away from it
        public Il2CppStructArray<UV3> GV, GN;
        public GameObject Go;
        public Mesh Mesh;
        public Vector3 Centre;
        public bool Settling, Snap, Showing = true;
        public float NextBuild;
    }

    static readonly Dictionary<long, Piece> Pieces = new();
    static readonly HashSet<long> Sea = new();
    static readonly HashSet<Piece> Dirty = new();
    static readonly List<Piece> DirtyList = new();
    static readonly Dictionary<IntPtr, List<(Vector3 Min, Vector3 Max)>> Houses = new();
    static readonly Dictionary<IntPtr, HashSet<IntPtr>> KnownBuildings = new();
    static readonly HashSet<IntPtr> Stamped = new();
    static readonly Dictionary<IntPtr, float> FastUntil = new();
    static readonly Queue<Job> ToMake = new();
    static readonly Queue<long> ToReground = new();
    static readonly System.Random R = new();
    static float Rnd => (float)R.NextDouble();
    static SeasonKind _season = SeasonKind.Spring;
    static float _factor = 1f, _nextSettle, _nextScan, _lastBrushT = -9f;
    static Vector3 _lastBrush;
    static int _madeThisFrame;
    static Vector2[] _uv;
    static Material _paper;
    // The snow has a palette of its own in one colour, the one the ground is painted with in winter, a shade darker so
    // its sunny side is not burnt out and its shaded side shows.
    static Texture2D _tex;
    static MaterialPropertyBlock _block;
    static readonly int PaletteId = Shader.PropertyToID("_ColorPalette");
    static bool _shown = true;

    public static int Count => Pieces.Count;
    public static int Broken;

    static float FactorFor(int ti) => ti == 0 ? 0.55f : ti == 1 ? 0.8f : 1f;
    static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;
    static int Div(int i) => i >= 0 ? i / N : (i - N + 1) / N;

    // ---- seasons ----

    public static void Season(SeasonKind s, int ti, bool animate)
    {
        _season = s;
        float now = Time.time;
        if (s == SeasonKind.Winter)
        {
            if (!Plugin.Drifts.Value) return;
            _factor = FactorFor(ti);
            foreach (var grid in Ground.All)
            {
                bool seen = animate && Seen(grid);
                if (seen) FastUntil[grid.Pointer] = now + 16f;
                if (Stamped.Add(grid.Pointer)) ToMake.Enqueue(new Job { Grid = grid, Animate = seen });
            }
        }
        else
        {
            Stamped.Clear();
            FastUntil.Clear();
            ToMake.Clear();
        }
        foreach (var p in Pieces.Values)
        {
            p.Settling = true;
            p.Snap = !animate;
        }
        _nextSettle = 0f;
    }

    static bool Seen(IslandGrid g)
    {
        var size = g.size;
        Vector3 o = g.transform.position;
        return View.Visible(o + new Vector3(size.x * 0.5f, 0f, size.y * 0.5f), Mathf.Sqrt(size.x * size.x + size.y * size.y) * 0.5f + 2f);
    }

    // Test command: hide the snow meshes, keep everything else running.
    public static void Show(bool on)
    {
        _shown = on;
        foreach (var p in Pieces.Values) if (p.Go != null) p.Go.SetActive(on && p.Showing);
        Plugin.L.LogInfo($"Snow meshes {(on ? "shown" : "hidden")} ({Pieces.Count} pieces).");
    }

    public static void Clear()
    {
        foreach (var p in Pieces.Values) Drop(p);
        Pieces.Clear(); Sea.Clear(); Dirty.Clear(); Houses.Clear(); KnownBuildings.Clear(); Stamped.Clear(); FastUntil.Clear(); ToMake.Clear(); ToReground.Clear();
        _paper = null;
        if (_tex != null) Object.Destroy(_tex);
        _tex = null;
    }

    static void Drop(Piece p)
    {
        if (p.Go != null) Object.Destroy(p.Go);
        if (p.Mesh != null) Object.Destroy(p.Mesh);
    }

    // ---- where the snow piles up ----

    sealed class Job
    {
        public IslandGrid Grid;
        public bool Animate;
        public List<(Vector3 At, float Big)> Spots;
        public List<(Vector3 Min, Vector3 Max)> Houses;
        public int Next, Made;
        public readonly HashSet<Piece> Touched = new();
    }

    // Where the snow will pile up on an island: in the lee of trees, rocks and houses, and in the open.
    static void Prepare(Job job)
    {
        var grid = job.Grid;
        var size = grid.size;
        Vector3 origin = grid.transform.position;
        job.Houses = HouseBounds(grid);
        var lee = Wind.Dir;
        var spots = new List<(Vector3 At, float Big)>();
        foreach (var p in Trees.Standing(grid)) if (Rnd < 0.35f) spots.Add((p + lee * (0.5f + Rnd * 0.5f), 1f));
        var nature = grid.natureParent;
        if (nature != null)
            for (int i = 0; i < nature.childCount; i++)
            {
                var c = nature.GetChild(i);
                if (c.name.StartsWith("rock-") && Rnd < 0.6f) spots.Add(((Vector3)c.position + lee * (0.6f + Rnd * 0.5f), 1.15f));
            }
        foreach (var (min, max) in job.Houses)
            if (Rnd < 0.85f)
            {
                var mid = new Vector3((min.x + max.x) * 0.5f, 0f, (min.z + max.z) * 0.5f);
                float half = Mathf.Max(max.x - min.x, max.z - min.z) * 0.5f;
                spots.Add((mid + lee * (half + 0.6f + Rnd * 0.4f), 1.35f));
            }
        for (int i = 0; i < 28; i++) spots.Add((origin + new Vector3(Rnd * size.x, 0f, Rnd * size.y), 1.2f));
        for (int i = spots.Count - 1; i > 0; i--) { int j = R.Next(i + 1); (spots[i], spots[j]) = (spots[j], spots[i]); }
        job.Spots = spots;
    }

    // A few drifts a frame, so an island full of snow does not cost one long frame.
    static bool StampSome(Job job)
    {
        int budget = 4;
        while (budget > 0 && job.Next < job.Spots.Count && job.Made < 85)
        {
            var (at, big) = job.Spots[job.Next++];
            if (!Ground.Solid(at, out _) || Inside(job.Houses, at, 0.35f)) continue;
            float length = (1.1f + Rnd * 1.0f) * big, width = (0.55f + Rnd * 0.4f) * big, height = (0.13f + Rnd * 0.1f) * big;
            var along = (Wind.Dir + new Vector3((Rnd - 0.5f) * 0.6f, 0f, (Rnd - 0.5f) * 0.6f)).normalized;
            _madeThisFrame = 0;
            Stamp(at, along, length, width, height, job.Touched);
            job.Made++;
            budget--;
        }
        if (job.Next < job.Spots.Count && job.Made < 85) return false;
        bool seen = job.Animate && Seen(job.Grid);
        foreach (var p in job.Touched) { p.Settling = true; p.Snap = !seen; }
        _nextSettle = 0f;
        Plugin.L.LogInfo($"Snow on '{job.Grid.name}': {job.Made} drifts over {job.Touched.Count} pieces.");
        return true;
    }

    // One drift: a long soft mound along the wind, steeper at the windward end, its top a little uneven.
    static void Stamp(Vector3 at, Vector3 along, float length, float width, float height, HashSet<Piece> touched)
    {
        float hl = length * 0.5f, hw = width * 0.5f, reach = hl + Cell;
        int x0 = Mathf.FloorToInt((at.x - reach) / Cell), x1 = Mathf.FloorToInt((at.x + reach) / Cell) + 1;
        int z0 = Mathf.FloorToInt((at.z - reach) / Cell), z1 = Mathf.FloorToInt((at.z + reach) / Cell) + 1;
        float seed = Rnd * 50f;
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = ix * Cell - at.x, dz = iz * Cell - at.z;
                float u = dx * along.x + dz * along.z, v = -dx * along.z + dz * along.x;
                float uu = u < 0f ? u / (hl * 0.7f) : u / hl;
                float e = uu * uu + (v / hw) * (v / hw);
                if (e >= 1f) continue;
                var p = At(ix, iz, true, out int k);
                if (p is null || p.Off[k]) continue;
                float f = (1f - e) * Mathf.Sqrt(1f - e);
                float h = height * f * (0.8f + 0.4f * Noise.Perlin(ix * Cell * 2.5f + seed, iz * Cell * 2.5f));
                if (h > p.R0[k]) p.R0[k] = Mathf.Min(h, MaxDepth);
                touched.Add(p);
            }
    }

    static List<(Vector3 Min, Vector3 Max)> HouseBounds(IslandGrid grid)
    {
        if (!Houses.TryGetValue(grid.Pointer, out var list))
        {
            Houses[grid.Pointer] = list = new List<(Vector3, Vector3)>();
            KnownBuildings[grid.Pointer] = new HashSet<IntPtr>();
        }
        var known = KnownBuildings[grid.Pointer];
        var root = grid.transform.Find("Buildings");
        if (root == null) return list;
        for (int i = 0; i < root.childCount; i++)
        {
            var b = root.GetChild(i);
            if (known.Add(b.Pointer) && Bounds(b, out var min, out var max)) list.Add((min, max));
        }
        return list;
    }

    static bool Bounds(Transform b, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(1e9f, 0f, 1e9f); max = new Vector3(-1e9f, 0f, -1e9f);
        bool any = false;
        foreach (var r in b.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (r == null) continue;
            var bb = r.bounds;
            Vector3 lo = bb.min, hi = bb.max;
            min = new Vector3(Mathf.Min(min.x, lo.x), 0f, Mathf.Min(min.z, lo.z));
            max = new Vector3(Mathf.Max(max.x, hi.x), 0f, Mathf.Max(max.z, hi.z));
            any = true;
        }
        return any;
    }

    static bool Inside(List<(Vector3 Min, Vector3 Max)> houses, Vector3 p, float margin)
    {
        foreach (var (min, max) in houses)
            if (p.x > min.x - margin && p.x < max.x + margin && p.z > min.z - margin && p.z < max.z + margin) return true;
        return false;
    }

    // ---- the pieces ----

    // The piece holding snow sample (ix, iz), made on demand over land; k is the sample's index in it.
    static Piece At(int ix, int iz, bool create, out int k)
    {
        int cx = Div(ix), cz = Div(iz);
        k = (iz - cz * N) * N + (ix - cx * N);
        long key = Key(cx, cz);
        if (Pieces.TryGetValue(key, out var p)) return p;
        if (!create || Sea.Contains(key) || Pieces.Count >= MaxPieces || _madeThisFrame >= 4) return null;
        return Create(cx, cz, key);
    }

    static Piece Create(int cx, int cz, long key, Piece from = null)
    {
        var p = new Piece { Cx = cx, Cz = cz, X0 = cx * N * Cell, Z0 = cz * N * Cell };
        // Ground six cells beyond the piece on each side: the snow thins out toward cliff edges and the shore, so a
        // drift is never cut off there.
        const int Ring = 6, W = M + 2 * Ring;
        var e = new float[W * W];
        bool land = false;
        float lo = 1e9f, hi = -1e9f;
        IslandGrid island = null;
        for (int j = 0; j < W; j++)
            for (int i = 0; i < W; i++)
            {
                var at = new Vector3(p.X0 + (i - Ring) * Cell, 0f, p.Z0 + (j - Ring) * Cell);
                if (Ground.Height(at, out float y, out var g)) { e[j * W + i] = y; land = true; island ??= g; lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y); }
                else e[j * W + i] = float.NaN;
            }
        if (!land) { Sea.Add(key); return null; }
        _madeThisFrame++;
        p.Island = island.Pointer;
        // Distance in cells from each vertex to ground that drops away or is the sea: within 2 it stays bare,
        // from 3 to 6 the snow grows from nothing to full.
        var edge = new bool[M * M];
        for (int j = 0; j < M; j++)
            for (int i = 0; i < M; i++)
            {
                float h = e[(j + Ring) * W + i + Ring];
                int far = float.IsNaN(h) ? 0 : Ring + 1;
                for (int dj = -Ring; dj <= Ring && far > 0; dj++)
                    for (int di = -Ring; di <= Ring; di++)
                    {
                        int dist = Math.Max(Math.Abs(di), Math.Abs(dj));
                        if (dist >= far) continue;
                        float n = e[(j + Ring + dj) * W + i + Ring + di];
                        if (!(Mathf.Abs(n - h) <= Cliff)) far = dist;
                    }
                edge[j * M + i] = far <= 2;
                p.Taper[j * M + i] = Mathf.Clamp01((far - 3) / 3f);
                p.G[j * M + i] = h;
            }
        Houses.TryGetValue(p.Island, out var houses);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                bool off = edge[j * M + i];
                if (!off && houses != null) off = Inside(houses, new Vector3(p.X0 + i * Cell, 0f, p.Z0 + j * Cell), 0.02f);
                if (!off) off = Ground.Lava(new Vector3(p.X0 + i * Cell, 0f, p.Z0 + j * Cell));
                p.Off[j * N + i] = off;
                // Made again after the ground changed: the snow it had, where it can still lie.
                if (from != null && !off) { p.D[j * N + i] = from.D[j * N + i]; p.R0[j * N + i] = from.R0[j * N + i]; }
            }
        // Quads over level ground only: no snow hangs over a cliff or the sea.
        var tris = new List<int>(N * N * 6);
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int a = j * M + i, b = a + 1, c = a + M, d = c + 1;
                if (edge[a] || edge[b] || edge[c] || edge[d]) continue;
                // Diagonals alternate, so where the snow meets the ground its edge does not run in steps.
                if (((i + j) & 1) == 0) { tris.Add(a); tris.Add(c); tris.Add(b); tris.Add(b); tris.Add(c); tris.Add(d); }
                else { tris.Add(a); tris.Add(c); tris.Add(d); tris.Add(a); tris.Add(d); tris.Add(b); }
            }
        p.Centre = new Vector3(p.X0 + N * Cell * 0.5f, (lo + hi) * 0.5f, p.Z0 + N * Cell * 0.5f);
        Pieces[key] = p;
        if (tris.Count == 0) return p;

        _paper ??= Ground.Paper();
        if (_uv == null) { _uv = new Vector2[M * M]; var w = Cells.Uv(Cells.White); for (int i = 0; i < _uv.Length; i++) _uv[i] = w; }
        if (_tex == null)
        {
            var sc = Tuning.Looks.For(SeasonKind.Winter).SnowColour;
            var colour = new Color(sc[0] * 0.9f, sc[1] * 0.9f, sc[2] * 0.92f, 1f);
            _tex = new Texture2D(8, 8, TextureFormat.RGBA32, false, false) { filterMode = FilterMode.Point, name = "seasons-snow" };
            _tex.hideFlags = HideFlags.HideAndDontSave;
            var px = new Color[64];
            for (int i = 0; i < 64; i++) px[i] = colour;
            _tex.SetPixels(px);
            _tex.Apply(false);
            _block = new MaterialPropertyBlock();
            _block.SetTexture(PaletteId, _tex);
        }
        p.Go = new GameObject("dice-seasons-snow");
        Object.DontDestroyOnLoad(p.Go);
        p.Go.layer = Ground.Layer();
        if (!_shown) p.Go.SetActive(false);
        p.Mesh = new Mesh { name = "dice-seasons-snow" };
        p.Mesh.MarkDynamic();
        p.GV = new Il2CppStructArray<UV3>(M * M);
        p.GN = new Il2CppStructArray<UV3>(M * M);
        Fill(p);
        p.Mesh.vertices = p.GV;
        p.Mesh.normals = p.GN;
        var guv = new Il2CppStructArray<UV2>(M * M);
        Fall.Copy(_uv, guv);
        p.Mesh.uv = guv;
        p.Mesh.triangles = new Il2CppStructArray<int>(tris.ToArray());
        p.Mesh.bounds = new Bounds(new Vector3(p.Centre.x, (lo + hi + MaxDepth) * 0.5f, p.Centre.z), new Vector3(N * Cell + 0.1f, hi - lo + MaxDepth + 0.1f, N * Cell + 0.1f));
        p.Go.AddComponent<MeshFilter>().sharedMesh = p.Mesh;
        var r = p.Go.AddComponent<MeshRenderer>();
        r.sharedMaterial = _paper;
        r.SetPropertyBlock(_block);
        r.shadowCastingMode = ShadowCastingMode.On;
        // The pieces before it along x and z draw their last row from this one.
        if (Pieces.TryGetValue(Key(cx - 1, cz), out var na)) Mark(na);
        if (Pieces.TryGetValue(Key(cx, cz - 1), out var nb)) Mark(nb);
        if (Pieces.TryGetValue(Key(cx - 1, cz - 1), out var nc)) Mark(nc);
        return p;
    }

    static void Mark(Piece p) { if (p.Mesh is not null) Dirty.Add(p); }

    // The island's ground changed under the snow (a wave, a meteor): each of its pieces is made again on the ground as
    // it is now, a few a frame, keeping its snow where there is still ground for it; over what is now the sea it goes.
    // Whether the ground under a piece is still as it was when the piece was made (the game builds the island's mesh
    // again for other reasons too).
    static bool Same(Piece p)
    {
        for (int j = 0; j < M; j++)
            for (int i = 0; i < M; i++)
            {
                float was = p.G[j * M + i];
                bool land = Ground.Height(new Vector3(p.X0 + i * Cell, 0f, p.Z0 + j * Cell), out float y, out _);
                if (float.IsNaN(was) ? land : !land || Mathf.Abs(y - was) > 0.005f) return false;
            }
        // (Lava can come without the height changing.)
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
                if (!p.Off[j * N + i] && Ground.Lava(new Vector3(p.X0 + i * Cell, 0f, p.Z0 + j * Cell))) return false;
        return true;
    }

    public static void Reground(IntPtr island)
    {
        Sea.Clear();
        foreach (var pair in Pieces) if (pair.Value.Island == island && !ToReground.Contains(pair.Key)) ToReground.Enqueue(pair.Key);
    }

    static void RegroundSome()
    {
        int checks = 48;
        for (int n = 0; n < 12 && checks > 0 && ToReground.Count > 0; checks--)
        {
            long key = ToReground.Dequeue();
            if (!Pieces.TryGetValue(key, out var old)) continue;
            if (Same(old)) continue;
            n++;
            Pieces.Remove(key);
            Dirty.Remove(old);
            Drop(old);
            var p = Create(old.Cx, old.Cz, key, old);
            if (p == null) continue;
            p.Settling = old.Settling;
            p.Snap = true;
            p.Showing = old.Showing;
            if (p.Go != null) p.Go.SetActive(_shown && p.Showing);
            Mark(p);
            // Its neighbours draw their last row from it.
            if (Pieces.TryGetValue(Key(p.Cx - 1, p.Cz), out var na)) Mark(na);
            if (Pieces.TryGetValue(Key(p.Cx, p.Cz - 1), out var nb)) Mark(nb);
        }
    }

    // A changed sample: its piece, and the pieces whose last row or column it is.
    static void Changed(Piece p, int k)
    {
        Mark(p);
        int i = k % N, j = k / N;
        if (i == 0 && Pieces.TryGetValue(Key(p.Cx - 1, p.Cz), out var a)) Mark(a);
        if (j == 0 && Pieces.TryGetValue(Key(p.Cx, p.Cz - 1), out var b)) Mark(b);
        if (i == 0 && j == 0 && Pieces.TryGetValue(Key(p.Cx - 1, p.Cz - 1), out var c)) Mark(c);
    }

    static float DepthAt(Piece p, int i, int j)
    {
        if (i < N && j < N) return p.D[j * N + i];
        int cx = p.Cx + (i >= N ? 1 : 0), cz = p.Cz + (j >= N ? 1 : 0);
        return Pieces.TryGetValue(Key(cx, cz), out var q) ? q.D[(j % N) * N + (i % N)] : 0f;
    }

    // Vertices and smooth normals from the depths. A piece with no snow above the ground is switched off.
    static void Fill(Piece p)
    {
        float low = p.Centre.y - 1f;
        bool shows = false;
        for (int j = 0; j < M; j++)
            for (int i = 0; i < M; i++)
            {
                int k = j * M + i;
                float g = p.G[k];
                float dd = DepthAt(p, i, j) * p.Taper[k];
                if (dd > Sink) shows = true;
                float y = float.IsNaN(g) ? low : g + dd - Sink;
                p.Y[k] = y;
                p.V[k] = new Vector3(p.X0 + i * Cell, y, p.Z0 + j * Cell);
            }
        for (int j = 0; j < M; j++)
            for (int i = 0; i < M; i++)
            {
                int k = j * M + i;
                float y = p.Y[k], g = p.G[k];
                float l = Near(p, i > 0 ? k - 1 : -1, g, y), r = Near(p, i < M - 1 ? k + 1 : -1, g, y);
                float d = Near(p, j > 0 ? k - M : -1, g, y), u = Near(p, j < M - 1 ? k + M : -1, g, y);
                p.Nn[k] = new Vector3((l - r) / (2f * Cell), 1f, (d - u) / (2f * Cell)).normalized;
            }
        Fall.Copy(p.V, p.GV);
        Fall.Copy(p.Nn, p.GN);
        if (shows != p.Showing && p.Go != null)
        {
            p.Showing = shows;
            p.Go.SetActive(shows && _shown);
        }
    }

    static float Near(Piece p, int n, float g, float y)
    {
        if (n < 0) return y;
        float gn = p.G[n];
        return float.IsNaN(gn) || float.IsNaN(g) || Mathf.Abs(gn - g) > Cliff ? y : p.Y[n];
    }

    // ---- every frame ----

    public static void Frame(float dt, float t)
    {
        _madeThisFrame = 0;
        if (ToReground.Count > 0) Plugin.Try("snow reground", RegroundSome);
        if (ToMake.Count > 0)
        {
            var job = ToMake.Peek();
            bool done = true;
            if (job.Grid != null)
                Plugin.Try("snow make", () => { if (job.Spots == null) { Prepare(job); done = false; } else done = StampSome(job); });
            if (done) ToMake.Dequeue();
            _madeThisFrame = 0;
        }
        if (Pieces.Count == 0) return;
        if (t >= _nextSettle) Settle(t);
        if (Dirty.Count == 0) return;
        DirtyList.Clear();
        DirtyList.AddRange(Dirty);
        int budget = 8;
        foreach (var p in DirtyList)
        {
            if (p.Mesh is null) { Dirty.Remove(p); continue; }
            if (t < p.NextBuild || !View.Visible(p.Centre, 0.9f)) continue;
            if (budget-- <= 0) break;
            Fill(p);
            p.Mesh.vertices = p.GV;
            p.Mesh.normals = p.GN;
            p.NextBuild = t + 0.04f;
            Dirty.Remove(p);
        }
    }

    // Five times a second: snow piles up toward its drift shape, fills dents while it snows, melts out of winter.
    static void Settle(float t)
    {
        const float step = 0.2f;
        _nextSettle = t + step;
        bool winter = _season == SeasonKind.Winter;
        float snowing = Fall.SnowIntensity;
        List<long> gone = null;
        foreach (var pair in Pieces)
        {
            var p = pair.Value;
            if (!p.Settling) continue;
            bool seen = p.Mesh is not null && View.Visible(p.Centre, 0.9f);
            bool snap = p.Snap || !seen;
            bool fast = FastUntil.TryGetValue(p.Island, out float until) && t < until;
            bool growing = false, any = false;
            for (int k = 0; k < p.D.Length; k++)
            {
                float d = p.D[k], target = winter && !p.Off[k] ? p.R0[k] * _factor : 0f;
                float n = d;
                if (d < target)
                    n = snap ? target : Mathf.Min(target, d + target * (fast ? 0.13f : 0.004f + 0.02f * snowing) * step + 0.0004f);
                else if (d > target && (!winter || p.Off[k]))
                    n = snap ? target : Mathf.Max(target, d - 0.03f * step);
                if (n != d) { p.D[k] = n; Changed(p, k); }
                if (n < target) growing = true;
                if (n > 0f) any = true;
            }
            p.Snap = false;
            if (!growing && (winter || !any)) p.Settling = false;
            if (!winter && !any) (gone ??= new List<long>()).Add(pair.Key);
        }
        if (gone != null)
            foreach (var key in gone)
            {
                var p = Pieces[key];
                Dirty.Remove(p);
                Drop(p);
                Pieces.Remove(key);
            }
    }

    // ---- the cursor ----

    public static void Brush(Vector3 at, Vector3 dir, float speed)
    {
        if (Pieces.Count == 0 || speed < 0.3f) return;
        float t = Time.time;
        dir = new Vector3(dir.x, 0f, dir.z).normalized;
        var from = _lastBrush;
        float gap = Vector3.Distance(from, at);
        if (t - _lastBrushT < 0.25f && gap < 2f && gap > 0.05f)
        {
            int steps = Mathf.Min(40, (int)(gap / 0.05f) + 1);
            for (int s = 1; s <= steps; s++) Push(Vector3.Lerp(from, at, s / (float)steps), dir, speed);
        }
        else Push(at, dir, speed);
        _lastBrush = at;
        _lastBrushT = t;
    }

    static void Push(Vector3 q, Vector3 dir, float speed)
    {
        const float r = 0.12f;
        float k = Mathf.Clamp(speed / 5f, 0.1f, 0.7f);
        float removed = 0f;
        int x0 = Mathf.FloorToInt((q.x - r) / Cell), x1 = Mathf.CeilToInt((q.x + r) / Cell);
        int z0 = Mathf.FloorToInt((q.z - r) / Cell), z1 = Mathf.CeilToInt((q.z + r) / Cell);
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = ix * Cell - q.x, dz = iz * Cell - q.z, e = (dx * dx + dz * dz) / (r * r);
                if (e >= 1f) continue;
                var p = At(ix, iz, false, out int i);
                // Snow thinner than Sink lies under the ground: the cursor cannot see it, so it cannot move it either.
                float shows = p is null ? 0f : p.D[i] * p.Taper[(i / N) * M + i % N] - Sink;
                if (shows <= 0.002f) continue;
                float take = shows * k * (1f - e);
                p.D[i] -= take;
                removed += take;
                p.Settling = true;
                Changed(p, i);
            }
        if (removed < 0.004f) return;
        Broken++;
        // A fast stroke throws part of it up as powder; the rest is shoved ahead and to both sides.
        float spray = speed > 3f ? Mathf.Clamp01((speed - 3f) / 6f) * 0.35f : 0f;
        float keep = removed * (1f - spray);
        var side = new Vector3(-dir.z, 0f, dir.x);
        Add(q + dir * (r + 0.05f), keep * 0.6f, 0.09f);
        Add(q + side * (r + 0.03f) + dir * 0.02f, keep * 0.2f, 0.06f);
        Add(q - side * (r + 0.03f) + dir * 0.02f, keep * 0.2f, 0.06f);
        Relax(q, 0.32f);
        if (spray > 0f && Fall.Particles && View.Visible(q, 0.5f))
        {
            int n = Mathf.Min(8, (int)(removed * spray * 30f));
            for (int s = 0; s < n; s++)
                Fall.Flake(q + dir * r + Rand.InSphere() * 0.06f + Vector3.up * 0.05f,
                    dir * (0.6f + Rnd * 0.8f) * Mathf.Min(speed / 6f, 1.5f) + Vector3.up * (0.5f + Rnd * 0.8f) + Rand.InSphere() * 0.3f, 0.025f + Rnd * 0.025f);
        }
    }

    // Puts snow down around a point; what would land on the sea or off a cliff falls away.
    static void Add(Vector3 c, float volume, float r)
    {
        if (volume <= 0f) return;
        int x0 = Mathf.FloorToInt((c.x - r) / Cell), x1 = Mathf.CeilToInt((c.x + r) / Cell);
        int z0 = Mathf.FloorToInt((c.z - r) / Cell), z1 = Mathf.CeilToInt((c.z + r) / Cell);
        float sum = 0f;
        for (int pass = 0; pass < 2; pass++)
            for (int iz = z0; iz <= z1; iz++)
                for (int ix = x0; ix <= x1; ix++)
                {
                    float dx = ix * Cell - c.x, dz = iz * Cell - c.z, e = (dx * dx + dz * dz) / (r * r);
                    if (e >= 1f) continue;
                    var p = At(ix, iz, pass == 0, out int i);
                    if (p is null || p.Off[i]) continue;
                    float w = 1f - e;
                    if (pass == 0) { sum += w; continue; }
                    p.D[i] = Mathf.Min(MaxDepth, p.D[i] + volume * w / sum);
                    p.Settling = true;
                    Changed(p, i);
                }
        if (sum <= 0f && volume > 0.03f && Fall.Particles && View.Visible(c, 0.5f))
            for (int s = 0; s < 4; s++) Fall.Flake(c + Rand.InSphere() * 0.05f, Vector3.down * 0.3f + Rand.InSphere() * 0.2f, 0.03f);
    }

    // Snow heaped steeper than it can hold slides down to its neighbours.
    static void Relax(Vector3 c, float r)
    {
        int x0 = Mathf.FloorToInt((c.x - r) / Cell), x1 = Mathf.CeilToInt((c.x + r) / Cell);
        int z0 = Mathf.FloorToInt((c.z - r) / Cell), z1 = Mathf.CeilToInt((c.z + r) / Cell);
        for (int pass = 0; pass < 2; pass++)
            for (int iz = z0; iz <= z1; iz++)
                for (int ix = x0; ix <= x1; ix++)
                {
                    var a = At(ix, iz, false, out int ia);
                    if (a is null || a.Off[ia]) continue;
                    for (int n = 0; n < 2; n++)
                    {
                        var b = At(ix + (n == 0 ? 1 : 0), iz + (n == 1 ? 1 : 0), false, out int ib);
                        if (b is null || b.Off[ib]) continue;
                        float ha = GroundAt(a, ia) + a.D[ia], hb = GroundAt(b, ib) + b.D[ib], diff = ha - hb;
                        if (Mathf.Abs(diff) <= Talus) continue;
                        float move = (Mathf.Abs(diff) - Talus) * 0.5f;
                        if (diff > 0f) { move = Mathf.Min(move, a.D[ia]); a.D[ia] -= move; b.D[ib] += move; }
                        else { move = Mathf.Min(move, b.D[ib]); b.D[ib] -= move; a.D[ia] += move; }
                        if (move <= 0f) continue;
                        Changed(a, ia); Changed(b, ib);
                    }
                }
    }

    static float GroundAt(Piece p, int k) => p.G[(k / N) * M + (k % N)];

    // Test command: a stroke of the cursor through the deepest snow near a point, as if the mouse went through it.
    public static void TestPlough(Vector3 around, float speed)
    {
        Piece best = null; int bk = -1; float bd = 0f;
        float reach = 36f;
        if (_hasLooked) { around = _looked; reach = 1.5f; }
        foreach (var p in Pieces.Values)
        {
            if ((new Vector3(p.Centre.x, 0f, p.Centre.z) - new Vector3(around.x, 0f, around.z)).sqrMagnitude > reach) continue;
            for (int k = 0; k < p.D.Length; k++) if (p.D[k] > bd) { bd = p.D[k]; best = p; bk = k; }
        }
        if (best is null) { Plugin.L.LogInfo("Plough: no snow near the view."); return; }
        var at = new Vector3(best.X0 + (bk % N) * Cell, 0f, best.Z0 + (bk / N) * Cell);
        float a = Rnd * Mathf.PI * 2f;
        var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
        int before = Broken;
        _lastBrushT = -9f;
        for (int s = 0; s <= 12; s++) Brush(at + dir * (s * 0.1f - 0.6f), dir, speed);
        Plugin.L.LogInfo($"Plough at ({at.x:0.00}, {at.z:0.00}), speed {speed}: deepest {bd:0.000} -> {best.D[bk]:0.000}, {Broken - before} pushes.");
    }

    // Test command: the deepest drift that is not right under the last one looked at, for "look snow".
    static int _lookIndex;
    static Vector3 _looked;
    static bool _hasLooked;
    public static bool Deepest(out Vector3 at)
    {
        var list = new List<(float D, Vector3 At)>();
        foreach (var p in Pieces.Values)
        {
            float sum = 0f; int best = 0;
            for (int k = 0; k < p.R0.Length; k++) { sum += p.R0[k]; if (p.R0[k] > p.R0[best]) best = k; }
            if (sum > 0f) list.Add((sum, new Vector3(p.X0 + (best % N) * Cell, p.G[(best / N) * M + best % N], p.Z0 + (best / N) * Cell)));
        }
        at = default;
        if (list.Count == 0) return false;
        list.Sort((a, b) => b.D.CompareTo(a.D));
        at = list[_lookIndex++ % Math.Min(list.Count, 12)].At;
        _looked = at; _hasLooked = true;
        return true;
    }

    // ---- villagers ----

    static float Shows(Piece p, int k) => p.D[k] * p.Taper[(k / N) * M + k % N] - Sink;

    // The nearest snow deep enough to shovel within r of a point.
    public static bool NearestDeep(Vector3 at, float r, out Vector3 pos)
    {
        pos = default;
        if (Pieces.Count == 0) return false;
        int x0 = Mathf.FloorToInt((at.x - r) / Cell), x1 = Mathf.CeilToInt((at.x + r) / Cell);
        int z0 = Mathf.FloorToInt((at.z - r) / Cell), z1 = Mathf.CeilToInt((at.z + r) / Cell);
        float best = r * r;
        bool found = false;
        for (int iz = z0; iz <= z1; iz += 2)
            for (int ix = x0; ix <= x1; ix += 2)
            {
                var p = At(ix, iz, false, out int k);
                if (p is null || p.Off[k] || Shows(p, k) < 0.05f) continue;
                float dx = ix * Cell - at.x, dz = iz * Cell - at.z, d = dx * dx + dz * dz;
                if (d < best) { best = d; pos = new Vector3(ix * Cell, p.G[(k / N) * M + k % N], iz * Cell); found = true; }
            }
        return found;
    }

    // A shovelful: snow from in front of a villager thrown onto a heap at `to`, with a spray of flakes.
    public static float Dig(Vector3 at, Vector3 to)
    {
        const float r = 0.16f;
        float removed = 0f;
        int x0 = Mathf.FloorToInt((at.x - r) / Cell), x1 = Mathf.CeilToInt((at.x + r) / Cell);
        int z0 = Mathf.FloorToInt((at.z - r) / Cell), z1 = Mathf.CeilToInt((at.z + r) / Cell);
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = ix * Cell - at.x, dz = iz * Cell - at.z, e = (dx * dx + dz * dz) / (r * r);
                if (e >= 1f) continue;
                var p = At(ix, iz, false, out int i);
                if (p is null) continue;
                float shows = Shows(p, i);
                if (shows <= 0.002f) continue;
                float take = shows * 0.45f * (1f - e);
                p.D[i] -= take;
                removed += take;
                p.Settling = true;
                p.R0[i] *= 0.6f;   // a cleared spot fills up again only slowly
                Changed(p, i);
            }
        if (removed < 0.004f) return 0f;
        Add(to, removed, 0.13f);
        Relax(to, 0.3f);
        if (Fall.Particles && View.Visible(at, 0.5f))
        {
            var dir = to - at; dir.y = 0f;
            int n = Mathf.Min(10, (int)(removed * 25f) + 2);
            for (int s = 0; s < n; s++)
                Fall.Flake(at + Vector3.up * (0.08f + Rnd * 0.06f), dir.normalized * (0.6f + Rnd * 0.5f) + Vector3.up * (0.9f + Rnd * 0.6f) + Rand.InSphere() * 0.2f, 0.03f + Rnd * 0.02f);
        }
        return removed;
    }

    // A twister's foot: the snow within r of it blown up and away in a swirl of powder.
    public static void Blast(Vector3 at, float r, float strength)
    {
        if (Pieces.Count == 0 || strength <= 0f) return;
        float removed = 0f;
        int x0 = Mathf.FloorToInt((at.x - r) / Cell), x1 = Mathf.CeilToInt((at.x + r) / Cell);
        int z0 = Mathf.FloorToInt((at.z - r) / Cell), z1 = Mathf.CeilToInt((at.z + r) / Cell);
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                float dx = ix * Cell - at.x, dz = iz * Cell - at.z, e = (dx * dx + dz * dz) / (r * r);
                if (e >= 1f) continue;
                var p = At(ix, iz, false, out int i);
                if (p is null) continue;
                float shows = Shows(p, i);
                if (shows <= 0.002f) continue;
                float take = shows * strength * (1f - e);
                p.D[i] -= take;
                removed += take;
                p.Settling = true;
                Changed(p, i);
            }
        if (removed < 0.002f || !Fall.Particles || !View.Visible(at, 2f)) return;
        int n = Mathf.Min(25, (int)(removed * 4f) + 3);
        for (int s = 0; s < n; s++)
        {
            float a = Rnd * Mathf.PI * 2f, d = Mathf.Sqrt(Rnd) * r;
            var q = at + new Vector3(Mathf.Cos(a) * d, 0.05f, Mathf.Sin(a) * d);
            Fall.Flake(q, new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a)) * (1.5f + Rnd) + Vector3.up * (1f + Rnd * 1.5f), 0.03f + Rnd * 0.03f);
        }
    }

    // Feet in the snow: where a villager walks the snow is trodden down into a path.
    public static void Tread(Vector3 at)
    {
        if (Pieces.Count == 0) return;
        const float r = 0.09f;
        int x0 = Mathf.FloorToInt((at.x - r) / Cell), x1 = Mathf.CeilToInt((at.x + r) / Cell);
        int z0 = Mathf.FloorToInt((at.z - r) / Cell), z1 = Mathf.CeilToInt((at.z + r) / Cell);
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                var p = At(ix, iz, false, out int i);
                if (p is null) continue;
                float shows = Shows(p, i);
                if (shows <= 0.01f) continue;
                p.D[i] -= shows * 0.35f;
                p.R0[i] *= 0.85f;
                p.Settling = true;
                Changed(p, i);
            }
    }

    // ---- buildings ----

    // Every two seconds: a building put up in winter clears the snow off its ground.
    public static void Scan()
    {
        if (Pieces.Count == 0 || Time.unscaledTime < _nextScan) return;
        _nextScan = Time.unscaledTime + 2f;
        foreach (var grid in Ground.All)
        {
            if (!Houses.TryGetValue(grid.Pointer, out var list)) continue;
            int before = list.Count;
            HouseBounds(grid);
            for (int h = before; h < list.Count; h++) Clearing(list[h].Min, list[h].Max);
        }
    }

    static void Clearing(Vector3 min, Vector3 max)
    {
        int x0 = Mathf.FloorToInt(min.x / Cell), x1 = Mathf.CeilToInt(max.x / Cell);
        int z0 = Mathf.FloorToInt(min.z / Cell), z1 = Mathf.CeilToInt(max.z / Cell);
        float cleared = 0f;
        for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                var p = At(ix, iz, false, out int i);
                if (p is null) continue;
                cleared += p.D[i];
                p.D[i] = 0f; p.R0[i] = 0f; p.Off[i] = true;
                Changed(p, i);
            }
        var mid = new Vector3((min.x + max.x) * 0.5f, 0f, (min.z + max.z) * 0.5f);
        if (cleared < 0.05f || !Fall.Particles || !Ground.Height(mid, out float y, out _) || !View.Visible(mid, 1f)) return;
        int n = Mathf.Min(40, (int)(cleared * 4f) + 6);
        for (int s = 0; s < n; s++)
        {
            var at = new Vector3(Mathf.Lerp(min.x, max.x, Rnd), y + 0.05f + Rnd * 0.1f, Mathf.Lerp(min.z, max.z, Rnd));
            Fall.Flake(at, Vector3.up * (0.6f + Rnd * 0.8f) + Rand.InSphere() * 0.5f, 0.03f + Rnd * 0.03f);
        }
    }
}
