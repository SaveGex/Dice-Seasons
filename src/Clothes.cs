using System;
using System.Collections.Generic;
using DiceKingdoms.Interface;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Seasons;

// A little dressing for the seasons: the villagers pull on a knitted cap with a bobble and a scarf in winter, a scarf in
// autumn, and a straw hat against the summer sun (the kings keep their crowns). Small low-poly pieces in the game's
// paper, on the villager's own head and neck, so they move with it.
internal static class Clothes
{
    sealed class Worn
    {
        public InhabitantVisual Iv;
        public Transform Model;
        public GameObject Cap, Scarf, Straw;
        public SeasonKind For = (SeasonKind)(-1);
        public int Look;
    }

    static readonly Dictionary<IntPtr, Worn> Dressed = new();
    static readonly List<IntPtr> Gone = new();
    static Mesh[] _caps, _scarves;
    static Mesh _straw;
    static float _next;
    static readonly byte[] CapCells = { Cells.RedDark, Cells.SummerDark, Cells.OrangeDark, Cells.BrownDark, Cells.PinkDark };
    static readonly byte[] ScarfCells = { Cells.RedLight, Cells.YellowDark, Cells.SpringLight, Cells.OrangeLight, Cells.PinkLight };

    public static void Frame(float t)
    {
        if (t < _next) return;
        _next = t + 1f;
        if (!Plugin.Villagers.Value) { Clear(); return; }
        Plugin.Try("clothes", () => Dress(Looks.Shown));
    }

    static void Dress(SeasonKind season)
    {
        if (_caps == null && !Make()) return;
        Gone.Clear();
        foreach (var pair in Dressed) if (pair.Value.Iv == null) Gone.Add(pair.Key);
        foreach (var k in Gone) { Strip(Dressed[k]); Dressed.Remove(k); }
        foreach (var iv in Villagers.All)
        {
            if (iv.name.Contains("King")) continue;
            var model = iv.animator != null ? iv.animator.transform : null;
            if (model == null) continue;
            if (!Dressed.TryGetValue(iv.Pointer, out var w))
                Dressed[iv.Pointer] = w = new Worn { Iv = iv, Look = (int)((ulong)iv.Pointer.ToInt64() / 16 % 997) };
            // The game swaps the model when a villager changes hands (another civilisation): dress the new one.
            if (w.Model != model) { Strip(w); w.Model = model; w.For = (SeasonKind)(-1); }
            if (w.For == season) continue;
            w.For = season;
            Wear(w, season);
        }
    }

    static void Wear(Worn w, SeasonKind season)
    {
        Transform head = null, headEnd = null, neck = null;
        foreach (var tr in w.Model.GetComponentsInChildren<Transform>(true))
        {
            string n = tr.name;
            if (n == "DEF-spine.006") head = tr;
            else if (n == "DEF-spine.006_end") headEnd = tr;
            else if (n == "DEF-spine.004") neck = tr;
        }
        if (head == null || headEnd == null) return;
        Vector3 hp = head.position, he = headEnd.position;
        var up = he - hp;
        float len = up.magnitude;
        if (len < 1e-4f) return;
        up /= len;
        var paper = Ground.Paper();
        if (paper == null) return;
        bool winter = season == SeasonKind.Winter, autumn = season == SeasonKind.Autumn, summer = season == SeasonKind.Summer;
        if (winter) w.Cap ??= Piece("dice-seasons-cap", _caps[w.Look % _caps.Length], paper, head, hp + up * (len * 0.78f), up, len * 0.62f);
        if (winter || autumn) w.Scarf ??= Piece("dice-seasons-scarf", _scarves[w.Look % _scarves.Length], paper, neck ?? head, hp + up * (len * 0.02f), up, len * 0.5f);
        if (summer) w.Straw ??= Piece("dice-seasons-straw", _straw, paper, head, hp + up * (len * 0.8f), up, len * 0.6f);
        Show(w.Cap, winter);
        Show(w.Scarf, winter || autumn);
        Show(w.Straw, summer);
    }

    static void Show(GameObject go, bool on) { if (go != null && go.activeSelf != on) go.SetActive(on); }

    static GameObject Piece(string name, Mesh mesh, Material paper, Transform bone, Vector3 at, Vector3 up, float size)
    {
        var go = new GameObject(name);
        go.layer = bone.gameObject.layer;
        go.transform.position = at;
        // Turned so its up is the head's (or the neck's) own up.
        var axis = Vector3.Cross(Vector3.up, up);
        float angle = MathF.Acos(Mathf.Clamp(Vector3.Dot(Vector3.up, up), -1f, 1f)) * 57.29578f;
        go.transform.rotation = axis.sqrMagnitude > 1e-8f ? Quaternion.AngleAxis(angle, axis.normalized) : Quaternion.identity;
        go.transform.localScale = Vector3.one * size;
        go.transform.SetParent(bone, true);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = paper;
        return go;
    }

    // ---- the pieces, in unit size ----

    static bool Make()
    {
        _caps = new Mesh[CapCells.Length];
        _scarves = new Mesh[ScarfCells.Length];
        for (int i = 0; i < CapCells.Length; i++) _caps[i] = Cap(CapCells[i]);
        for (int i = 0; i < ScarfCells.Length; i++) _scarves[i] = Scarf(ScarfCells[i]);
        _straw = Straw();
        return true;
    }

    // A knitted cap: a dome, a turned-up white cuff, a bobble on top.
    static Mesh Cap(byte cell)
    {
        var k = new MeshKit();
        const int sides = 8;
        float[] ring = { 0f, 0.35f, 0.7f, 0.95f };
        float[] rad = { 1f, 0.92f, 0.66f, 0.2f };
        for (int j = 0; j < ring.Length - 1; j++)
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                var p0 = new Vector3(Mathf.Cos(a0) * rad[j], ring[j], Mathf.Sin(a0) * rad[j]);
                var p1 = new Vector3(Mathf.Cos(a1) * rad[j], ring[j], Mathf.Sin(a1) * rad[j]);
                var p2 = new Vector3(Mathf.Cos(a1) * rad[j + 1], ring[j + 1], Mathf.Sin(a1) * rad[j + 1]);
                var p3 = new Vector3(Mathf.Cos(a0) * rad[j + 1], ring[j + 1], Mathf.Sin(a0) * rad[j + 1]);
                var o = (p0 + p1 + p2 + p3) * 0.25f;
                k.Tri(p0, p1, p2, o, 0, cell);
                k.Tri(p0, p2, p3, o, 0, cell);
            }
        k.Limb(new Vector3(0f, -0.12f, 0f), new Vector3(0f, 0.16f, 0f), 1.08f, 1.06f, sides, 0, Cells.Snow, false);
        var rng = new System.Random(7);
        var bob = new MeshKit();
        bob.Blob(0.28f, 1f, rng, 0, Cells.Snow);
        for (int i = 0; i < bob.V.Count; i += 3)
            k.Tri(bob.V[i] + Vector3.up * 1.05f, bob.V[i + 1] + Vector3.up * 1.05f, bob.V[i + 2] + Vector3.up * 1.05f, bob.N[i], 0, Cells.Snow);
        return Build(k, "dice-seasons-cap");
    }

    // A scarf: a thick ring round the neck with a short loose end hanging down the front.
    static Mesh Scarf(byte cell)
    {
        var k = new MeshKit();
        const int seg = 10;
        for (int i = 0; i < seg; i++)
        {
            float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
            var c0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)) * 0.95f;
            var c1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)) * 0.95f;
            k.Limb(c0, c1, 0.32f, 0.32f, 5, 0, cell, false);
        }
        k.Limb(new Vector3(0f, -0.1f, 0.95f), new Vector3(0.15f, -1.3f, 1.2f), 0.26f, 0.22f, 4, 0, cell);
        return Build(k, "dice-seasons-scarf");
    }

    // A straw hat: a wide flat brim and a low crown.
    static Mesh Straw()
    {
        var k = new MeshKit();
        const int sides = 10;
        for (int i = 0; i < sides; i++)
        {
            float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
            var o = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0)) * 1.9f;
            var o1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1)) * 1.9f;
            var n0 = new Vector3(Mathf.Cos(a0), 0.1f, Mathf.Sin(a0)) * 0.85f;
            var n1 = new Vector3(Mathf.Cos(a1), 0.1f, Mathf.Sin(a1)) * 0.85f;
            var droop = Vector3.down * 0.12f;
            k.Tri(n0, o1 + droop, o + droop, Vector3.up, 0, Cells.YellowLight);
            k.Tri(n0, n1, o1 + droop, Vector3.up, 0, Cells.YellowLight);
            k.Tri(n0, o + droop, o1 + droop, Vector3.down, 0, Cells.YellowDark);
            k.Tri(n0, o1 + droop, n1, Vector3.down, 0, Cells.YellowDark);
        }
        k.Limb(new Vector3(0f, 0f, 0f), new Vector3(0f, 0.75f, 0f), 0.95f, 0.8f, sides, 0, Cells.YellowLight);
        k.Limb(new Vector3(0f, 0.02f, 0f), new Vector3(0f, 0.22f, 0f), 0.98f, 0.97f, sides, 0, Cells.RedDark, false);
        return Build(k, "dice-seasons-straw");
    }

    static Mesh Build(MeshKit k, string name)
    {
        int n = k.V.Count;
        var v = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector3>(n);
        var nr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector3>(n);
        var uv = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<UnityEngine.Vector2>(n);
        var tris = new int[n];
        for (int i = 0; i < n; i++) { v[i] = k.V[i]; nr[i] = k.N[i]; uv[i] = Cells.Uv(k.Cell[i]); tris[i] = i; }
        var m = new Mesh { name = name };
        m.hideFlags = HideFlags.HideAndDontSave;
        m.vertices = v; m.normals = nr; m.uv = uv;
        m.triangles = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(tris);
        m.RecalculateBounds();
        return m;
    }

    static void Strip(Worn w)
    {
        if (w.Cap != null) Object.Destroy(w.Cap);
        if (w.Scarf != null) Object.Destroy(w.Scarf);
        if (w.Straw != null) Object.Destroy(w.Straw);
        w.Cap = w.Scarf = w.Straw = null;
    }

    public static void Clear()
    {
        foreach (var w in Dressed.Values) Strip(w);
        Dressed.Clear();
    }
}
