using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Seasons;

internal enum Style { Oak, Palm }

// One generated tree standing in for one of the game's trees. Its crown is made of parts that change colour, thin out
// and fall bare with the seasons. Looks only: the game's tree stays where it is, just unseen.
internal sealed class Tree
{
    public Style Style;
    public Transform Game;
    public readonly List<Renderer> Hidden = new();
    public GameObject Root;
    public Transform Crown;
    public Mesh TrunkMesh, CrownMesh;
    public Vector3 Base, Pivot;
    public Quaternion Yaw;
    public float Scale;
    public System.Random Rng;

    public Vector3[] TV; public float[] TUp; public byte[] TCell;
    public Vector3[] CV; public float[] CUp; public int[] CPart; public byte[] CRole;

    public Vector3[] PartCentre; public float[] PartRadius, PartScale, PartTarget, PartTurnAt, PartFallAt;
    public byte[] PartLight, PartDark; public int[] PartFamily;
    public bool Blossom; public float Early, SwayPhase, StartAt, Flurry;
    public float ShakeT = 99f, ShakeAmp, NextTouch;
    public Vector3 ShakeAxis = Vector3.right;
    public bool CrownDirty, TrunkDirty, Winter;
    public int SeededTurn = -1;

    float Rnd => (float)Rng.NextDouble();

    public Vector3 World(Vector3 local) => Base + Yaw * (local * Scale);
    public Vector3 HoverCentre => World(Pivot + new Vector3(0f, Style == Style.Palm ? 0f : 0.32f, 0f));
    public float HoverRadius
    {
        get
        {
            if (Style == Style.Palm) return 0.6f * Scale;
            float present = 0f;
            for (int i = 0; i < PartScale.Length; i++) present = Mathf.Max(present, PartScale[i]);
            return Mathf.Lerp(0.32f, 0.62f, present) * Scale;
        }
    }

    public Vector3 RandomCrownPoint(out byte cell)
    {
        if (Style == Style.Palm)
        {
            int v = Rng.Next(CV.Length);
            cell = PalmCell(CRole[v], CUp[v], v, Trees.Shown);
            return World(Pivot + CV[v]);
        }
        int tries = 0, p;
        do p = Rng.Next(PartScale.Length); while (PartScale[p] < 0.05f && ++tries < 8);
        cell = Rnd < 0.6f ? PartLight[p] : PartDark[p];
        var dir = UnityEngine.Random.onUnitSphere;
        return World(Pivot + PartCentre[p] + dir * PartRadius[p] * Mathf.Max(PartScale[p], 0.3f) * 0.9f);
    }

    public int Present()
    {
        int n = 0;
        if (PartScale != null) foreach (var s in PartScale) if (s > 0.05f) n++;
        return n;
    }

    // Colours and sizes of the crown parts for a season and the turn in it (0..2).
    public void Targets(SeasonKind s, int ti, bool animate, float now)
    {
        bool winter = s == SeasonKind.Winter;
        if (winter != Winter) { Winter = winter; TrunkDirty = true; }
        if (Style == Style.Palm) { CrownDirty = true; return; }
        for (int p = 0; p < PartScale.Length; p++)
        {
            float target;
            byte light, dark;
            switch (s)
            {
                case SeasonKind.Spring:
                    target = ti == 0 ? 0.5f : ti == 1 ? 0.82f : 1f;
                    if (Blossom && ti < 2 && PartTurnAt[p] < 0.75f)
                    { bool pink = (PartFamily[p] & 1) == 0; light = pink ? Cells.PinkLight : Cells.BlossomLight; dark = pink ? Cells.PinkDark : Cells.BlossomDark; }
                    else { light = Cells.SpringLight; dark = Cells.SpringDark; }
                    break;
                case SeasonKind.Summer:
                    target = 1f;
                    light = Cells.SummerLight; dark = Cells.SummerDark;
                    break;
                case SeasonKind.Autumn:
                    float prog = (ti + 1) / 3f + Early;
                    float turn = PartTurnAt[p];
                    if (turn < prog * 1.25f) Family(PartFamily[p], out light, out dark);
                    else if (turn < prog * 1.25f + 0.3f) { light = Cells.TurningLight; dark = Cells.TurningDark; }
                    else { light = Cells.SummerLight; dark = Cells.SummerDark; }
                    bool gone = PartFallAt[p] < (prog - 0.5f) * 1.4f;
                    target = gone ? 0f : 1f - 0.16f * prog;
                    break;
                default:
                    target = 0f;
                    light = Cells.BrownLight; dark = Cells.BrownDark;
                    break;
            }
            if (PartLight[p] != light || PartDark[p] != dark) CrownDirty = true;
            PartLight[p] = light; PartDark[p] = dark;
            PartTarget[p] = target;
            if (!animate && PartScale[p] != target) { PartScale[p] = target; CrownDirty = true; }
        }
        StartAt = now + (animate ? Rnd * 3f : 0f);
    }

    static void Family(int f, out byte light, out byte dark)
    {
        switch (f % 4)
        {
            case 0: light = Cells.YellowLight; dark = Cells.YellowDark; break;
            case 1: light = Cells.OrangeLight; dark = Cells.OrangeDark; break;
            case 2: light = Cells.RedLight; dark = Cells.RedDark; break;
            default: light = Cells.BrownLight; dark = Cells.BrownDark; break;
        }
    }

    // Moves the parts towards their sizes; parts that shrink shed their leaves.
    public void Grow(float dt, float now, bool shed)
    {
        if (Style == Style.Palm || now < StartAt) return;
        for (int p = 0; p < PartScale.Length; p++)
        {
            float d = PartTarget[p] - PartScale[p];
            if (Mathf.Abs(d) < 0.001f) continue;
            float step = Mathf.Sign(d) * Mathf.Min(Mathf.Abs(d), dt * (d < 0 ? 0.3f : 0.2f));
            PartScale[p] += step;
            CrownDirty = true;
            if (step < 0 && shed)
            {
                Flurry += -step * 30f * (0.5f + PartRadius[p] * 2f);
                while (Flurry >= 1f)
                {
                    Flurry -= 1f;
                    var dir = UnityEngine.Random.onUnitSphere;
                    var pos = World(Pivot + PartCentre[p] + dir * PartRadius[p] * 0.9f);
                    Fall.Leaf(pos, dir * 0.15f, Rnd < 0.6f ? PartLight[p] : PartDark[p]);
                }
            }
        }
    }

    public static byte PalmCell(byte role, float up, int v, SeasonKind s)
    {
        int face = v / 3;
        switch (role)
        {
            case 2: return Cells.SummerDark;
            case 3: return Cells.BrownDark;
            case 1:
                return s switch
                {
                    SeasonKind.Spring => up > 0.2f ? Cells.SpringLight : Cells.SpringDark,
                    SeasonKind.Autumn => up > 0.2f ? Cells.TurningLight : Cells.YellowDark,
                    SeasonKind.Winter => (face % 3 == 0 && up > 0.4f) ? Cells.Snow : up > 0.2f ? Cells.BrownLight : Cells.BrownDark,
                    _ => up > 0.2f ? Cells.SummerLight : Cells.SummerDark,
                };
            default:
                if (s == SeasonKind.Winter && up > 0.5f && face % 3 == 0) return Cells.Snow;
                return up > 0.2f ? Cells.SummerLight : Cells.SummerDark;
        }
    }

    public void BuildCrown(SeasonKind s)
    {
        CrownDirty = false;
        int n = CV.Length;
        var v = new Vector3[n];
        var uv = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            if (Style == Style.Palm)
            {
                v[i] = CV[i];
                uv[i] = Cells.Uv(PalmCell(CRole[i], CUp[i], i, s));
                continue;
            }
            int p = CPart[i];
            float sc = PartScale[p];
            v[i] = sc < 0.03f ? PartCentre[p] : PartCentre[p] + CV[i] * sc;
            uv[i] = Cells.Uv(CUp[i] > 0.1f ? PartLight[p] : PartDark[p]);
        }
        Upload(CrownMesh, v, uv);
    }

    public void BuildTrunk()
    {
        TrunkDirty = false;
        var uv = new Vector2[TV.Length];
        for (int i = 0; i < uv.Length; i++)
            uv[i] = Cells.Uv(Winter && TUp[i] > 0.55f ? Cells.Snow : TCell[i]);
        Upload(TrunkMesh, TV, uv);
    }

    static void Upload(Mesh m, Vector3[] v, Vector2[] uv)
    {
        bool first = m.vertexCount != v.Length;
        if (first) m.Clear();
        m.vertices = new Il2CppStructArray<Vector3>(v);
        m.uv = new Il2CppStructArray<Vector2>(uv);
        if (first)
        {
            var tri = new int[v.Length];
            for (int i = 0; i < tri.Length; i++) tri[i] = i;
            m.triangles = new Il2CppStructArray<int>(tri);
        }
        m.RecalculateNormals();
        m.RecalculateBounds();
    }

    public void Destroy()
    {
        if (Root != null) Object.Destroy(Root);
        if (TrunkMesh != null) Object.Destroy(TrunkMesh);
        if (CrownMesh != null) Object.Destroy(CrownMesh);
        foreach (var r in Hidden) if (r != null) r.enabled = true;
        Hidden.Clear();
    }
}

internal static class TreeMaker
{
    public static Tree Make(Style style, Transform game, Material paper, int layer)
    {
        var at = game.position;
        int seed = Mathf.RoundToInt(at.x * 10f) * 73856093 ^ Mathf.RoundToInt(at.z * 10f) * 19349663 ^ (int)style * 83492791;
        var rng = new System.Random(seed);
        float R() => (float)rng.NextDouble();
        var t = new Tree { Style = style, Game = game, Rng = rng, SwayPhase = R() * 100f, Early = (R() - 0.5f) * 0.24f };
        t.Base = at + new Vector3((R() - 0.5f) * 0.22f, 0f, (R() - 0.5f) * 0.22f);
        t.Yaw = Quaternion.Euler(0f, R() * 360f, 0f);
        var trunk = new MeshKit();
        var crown = new MeshKit();
        if (style == Style.Oak) Oak(t, trunk, crown, rng); else Palm(t, trunk, crown, rng);

        t.TV = trunk.V.ToArray(); t.TUp = trunk.Up.ToArray(); t.TCell = trunk.Cell.ToArray();
        t.CV = crown.V.ToArray(); t.CUp = crown.Up.ToArray(); t.CPart = crown.Part.ToArray(); t.CRole = crown.Cell.ToArray();

        t.Root = new GameObject("dice-seasons-tree");
        t.Root.layer = layer;
        t.Root.transform.SetPositionAndRotation(t.Base, t.Yaw);
        t.Root.transform.localScale = Vector3.one * t.Scale;
        t.TrunkMesh = new Mesh { name = "dice-seasons-trunk" };
        t.CrownMesh = new Mesh { name = "dice-seasons-crown" };
        t.TrunkMesh.MarkDynamic(); t.CrownMesh.MarkDynamic();
        t.Root.AddComponent<MeshFilter>().sharedMesh = t.TrunkMesh;
        var tr = t.Root.AddComponent<MeshRenderer>();
        tr.sharedMaterial = paper;
        tr.shadowCastingMode = ShadowCastingMode.On;
        var c = new GameObject("crown");
        c.layer = layer;
        c.transform.SetParent(t.Root.transform, false);
        c.transform.localPosition = t.Pivot;
        t.Crown = c.transform;
        c.AddComponent<MeshFilter>().sharedMesh = t.CrownMesh;
        var cr = c.AddComponent<MeshRenderer>();
        cr.sharedMaterial = paper;
        cr.shadowCastingMode = ShadowCastingMode.On;
        return t;
    }

    static void Oak(Tree t, MeshKit trunk, MeshKit crown, System.Random rng)
    {
        float R() => (float)rng.NextDouble();
        t.Scale = 1.25f * (0.86f + R() * 0.28f);
        float h = 0.5f + R() * 0.2f;
        var lean = new Vector3((R() - 0.5f) * 0.14f, 0f, (R() - 0.5f) * 0.14f);
        var mid = new Vector3(lean.x * 0.4f, h * 0.55f, lean.z * 0.4f);
        var top = new Vector3(lean.x, h, lean.z);
        trunk.Limb(new Vector3(0f, -0.05f, 0f), mid, 0.085f, 0.068f, 6, 0, Cells.Trunk, false);
        trunk.Limb(mid, top, 0.068f, 0.05f, 6, 0, Cells.Trunk);
        t.Pivot = top;

        int n = 4 + rng.Next(3);
        t.PartCentre = new Vector3[n]; t.PartRadius = new float[n];
        t.PartCentre[0] = new Vector3((R() - 0.5f) * 0.08f, 0.34f + R() * 0.08f, (R() - 0.5f) * 0.08f);
        t.PartRadius[0] = 0.33f + R() * 0.08f;
        float a0 = R() * 6.283f;
        for (int i = 1; i < n; i++)
        {
            float ang = a0 + i * 6.283f / (n - 1) + (R() - 0.5f) * 0.9f;
            float rad = 0.2f + R() * 0.11f;
            t.PartCentre[i] = new Vector3(Mathf.Cos(ang) * rad, 0.16f + R() * 0.26f, Mathf.Sin(ang) * rad);
            t.PartRadius[i] = 0.2f + R() * 0.1f;
        }
        for (int i = 0; i < n; i++) crown.Blob(t.PartRadius[i], 0.82f + R() * 0.12f, rng, i, 0);

        // Branches reach into the crown parts, so a bare tree in winter still has its shape.
        for (int i = 0; i < n; i++)
        {
            var from = top - new Vector3(0f, h * (0.05f + R() * 0.22f), 0f);
            var to = top + t.PartCentre[i] * 0.85f;
            trunk.Limb(from, to, i == 0 ? 0.045f : 0.036f, 0.016f, 4, 0, Cells.Trunk);
            var dir = (t.PartCentre[i] + new Vector3(0f, 0.3f, 0f)).normalized;
            var twig = to + dir * (0.1f + R() * 0.08f) + new Vector3((R() - 0.5f) * 0.1f, 0f, (R() - 0.5f) * 0.1f);
            trunk.Limb(to, twig, 0.016f, 0.006f, 4, 0, Cells.Trunk);
            if (R() < 0.6f)
            {
                var side = Vector3.Cross(dir, Vector3.up).normalized * (R() < 0.5f ? -1f : 1f);
                trunk.Limb(Vector3.Lerp(from, to, 0.6f), Vector3.Lerp(from, to, 0.6f) + (side * 0.14f + Vector3.up * 0.1f), 0.012f, 0.005f, 4, 0, Cells.Trunk);
            }
        }

        t.PartScale = new float[n]; t.PartTarget = new float[n]; t.PartTurnAt = new float[n]; t.PartFallAt = new float[n];
        t.PartLight = new byte[n]; t.PartDark = new byte[n]; t.PartFamily = new int[n];
        float pick = R();
        int family = pick < 0.3f ? 0 : pick < 0.65f ? 1 : pick < 0.85f ? 2 : 3;
        t.Blossom = R() < 0.3f;
        for (int i = 0; i < n; i++)
        {
            t.PartScale[i] = 1f; t.PartTarget[i] = 1f;
            t.PartTurnAt[i] = R();
            t.PartFallAt[i] = R() + (i == 0 ? 0.25f : 0f);
            t.PartFamily[i] = R() < 0.75f ? family : rng.Next(4);
        }
    }

    static void Palm(Tree t, MeshKit trunk, MeshKit crown, System.Random rng)
    {
        float R() => (float)rng.NextDouble();
        t.Scale = 1.2f * (0.85f + R() * 0.3f);
        float h = 1.2f + R() * 0.35f;
        float bendAng = R() * 6.283f, bend = 0.18f + R() * 0.25f;
        var bendDir = new Vector3(Mathf.Cos(bendAng), 0f, Mathf.Sin(bendAng));
        Vector3 Point(float u) => bendDir * (u * u * bend) + Vector3.up * (u * h);
        const int segs = 6;
        for (int k = 0; k < segs; k++)
        {
            float u0 = k / (float)segs, u1 = (k + 1) / (float)segs;
            trunk.Limb(Point(u0) - (k == 0 ? Vector3.up * 0.05f : Vector3.zero), Point(u1), Mathf.Lerp(0.075f, 0.045f, u0), Mathf.Lerp(0.075f, 0.045f, u1) * 1.12f, 5, 0,
                k % 2 == 0 ? Cells.Trunk : Cells.BrownLight, k == segs - 1);
        }
        t.Pivot = Point(1f);
        crown.Blob(0.075f, 1f, rng, 0, 2);
        int nuts = rng.Next(4);
        for (int i = 0; i < nuts; i++)
        {
            float a = R() * 6.283f;
            var at = new Vector3(Mathf.Cos(a) * 0.06f, -0.06f, Mathf.Sin(a) * 0.06f);
            var nut = new MeshKit();
            nut.Blob(0.045f, 1f, rng, 0, 3);
            for (int v = 0; v < nut.V.Count; v++) { crown.V.Add(nut.V[v] + at); crown.Up.Add(nut.Up[v]); crown.Part.Add(0); crown.Cell.Add(3); }
        }
        int fronds = 6 + rng.Next(3);
        float f0 = R() * 6.283f;
        for (int f = 0; f < fronds; f++)
        {
            float ang = f0 + f * 6.283f / fronds + (R() - 0.5f) * 0.5f;
            var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
            var side = Vector3.Cross(Vector3.up, dir);
            float len = 0.55f + R() * 0.28f, lift = 0.1f + R() * 0.12f, droop = 0.45f + R() * 0.3f;
            const int steps = 5;
            Vector3 Mid(float u) => dir * (u * len) + Vector3.up * (lift * Mathf.Sin(u * Mathf.PI * 0.85f) - droop * u * u * len);
            for (int s = 0; s < steps; s++)
            {
                float u0 = s / (float)steps, u1 = (s + 1) / (float)steps;
                float w0 = 0.13f * (1f - u0) + 0.02f, w1 = 0.13f * (1f - u1) + 0.02f;
                var m0 = Mid(u0); var m1 = Mid(u1);
                var c0 = m0 + Vector3.up * w0 * 0.3f; var c1 = m1 + Vector3.up * w1 * 0.3f;
                byte role = (byte)(s >= 3 ? 1 : 0);
                var up = Vector3.up;
                crown.TwoSided(c0, m0 + side * w0, m1 + side * w1, up, f + 1, role);
                crown.TwoSided(c0, m1 + side * w1, c1, up, f + 1, role);
                crown.TwoSided(c0, m0 - side * w0, m1 - side * w1, up, f + 1, role);
                crown.TwoSided(c0, m1 - side * w1, c1, up, f + 1, role);
            }
        }
    }
}

// All the generated trees, the wind in them and the mouse.
internal static class Trees
{
    sealed class Fir
    {
        public Transform T;
        public Vector3 Base;
        public Quaternion Rest;
        public bool Moved;
        public float ShakeT = 99f, Amp, NextTouch;
        public Vector3 Axis;
    }

    static readonly Dictionary<IntPtr, Tree> All = new();
    static readonly List<Tree> List = new();
    static readonly Dictionary<IntPtr, Fir> Firs = new();
    static readonly HashSet<IntPtr> Seen = new();
    static readonly Queue<(Transform T, Style S)> Waiting = new();
    static readonly System.Random R = new();
    public static bool Enabled = true, Mouse = true, ForcePalms;
    public static SeasonKind Shown = SeasonKind.Spring;
    static int _ti;
    static float _nextScan;
    static object _hover;
    static Vector3 _lastGround;
    static bool _haveGround, _noMouse;
    static float Rnd => (float)R.NextDouble();

    public static int Count => List.Count;
    public static int Touches, Kicked;

    public static Style? StyleOf(IslandGrid g)
    {
        DiceKingdoms.Interface.Biome biome;
        try { biome = g.island.Skins.Biome; } catch (Exception) { return Style.Oak; }
        return biome switch
        {
            DiceKingdoms.Interface.Biome.SNOW => null,
            DiceKingdoms.Interface.Biome.DESERT or DiceKingdoms.Interface.Biome.JUNGLE => Style.Palm,
            _ => ForcePalms ? Style.Palm : Style.Oak,
        };
    }

    public static void Season(SeasonKind s, int ti)
    {
        bool changed = s != Shown || ti != _ti;
        Shown = s; _ti = ti;
        float now = Time.time;
        foreach (var t in List) t.Targets(s, ti, changed, now);
        if (s != SeasonKind.Autumn) Litter.Clear();
        else foreach (var t in List) Seed(t);
    }

    // Leaves already on the ground when autumn is under way.
    static void Seed(Tree t)
    {
        if (t.Style != Style.Oak || t.SeededTurn >= _ti) return;
        int want = _ti == 0 ? 3 : _ti == 1 ? 9 : 16;
        int have = t.SeededTurn < 0 ? 0 : (t.SeededTurn == 0 ? 3 : 9);
        t.SeededTurn = _ti;
        var down = Wind.Dir * 0.25f;
        for (int i = 0; i < want - have; i++)
        {
            float a = Rnd * 6.283f, r = (0.12f + 0.85f * Mathf.Sqrt(Rnd)) * t.Scale;
            var p = t.Base + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r) + down * Rnd;
            if (!Ground.Height(p, out float y, out _)) continue;
            int part = R.Next(t.PartLight.Length);
            byte cell = t.PartLight[part] == Cells.SummerLight ? Cells.TurningLight : (Rnd < 0.6f ? t.PartLight[part] : t.PartDark[part]);
            Litter.Add(new Vector3(p.x, y, p.z), cell, Rnd * 360f, 0.06f * (0.8f + Rnd * 0.5f));
        }
    }

    // Once a second: follows the game's trees as they are cut down, burnt or grown.
    public static void Scan()
    {
        if (Time.unscaledTime < _nextScan) return;
        _nextScan = Time.unscaledTime + 1f;
        for (int i = List.Count - 1; i >= 0; i--)
        {
            var t = List[i];
            if (t.Game == null || !Enabled)
            {
                t.Destroy();
                All.Remove(KeyOf(t));
                List.RemoveAt(i);
                continue;
            }
            bool on = t.Game.gameObject.activeInHierarchy;
            if (t.Root.activeSelf != on) t.Root.SetActive(on);
            foreach (var r in t.Hidden) if (r != null && r.enabled) r.enabled = false;
        }
        foreach (var key in new List<IntPtr>(Firs.Keys))
            if (Firs[key].T == null) Firs.Remove(key);
        if (!Enabled) return;
        foreach (var grid in Ground.All)
        {
            var parent = grid.natureParent;
            if (parent == null) continue;
            var style = StyleOf(grid);
            int n = parent.childCount;
            for (int i = 0; i < n; i++)
            {
                var child = parent.GetChild(i);
                var key = child.Pointer;
                if (All.ContainsKey(key) || Firs.ContainsKey(key) || Seen.Contains(key)) continue;
                if (!child.name.StartsWith("tree-")) { Seen.Add(key); continue; }
                if (style == null) Firs[key] = new Fir { T = child, Base = child.position };
                else { Seen.Add(key); Waiting.Enqueue((child, style.Value)); }
            }
        }
    }

    static IntPtr KeyOf(Tree t) { foreach (var e in All) if (e.Value == t) return e.Key; return IntPtr.Zero; }

    public static void Clear()
    {
        foreach (var t in List) t.Destroy();
        List.Clear(); All.Clear(); Seen.Clear(); Waiting.Clear();
        foreach (var f in Firs.Values) if (f.T != null && f.Moved) f.T.localRotation = f.Rest;
        Firs.Clear();
        _hover = null;
    }

    public static void Frame(float dt, float t)
    {
        var paper = Ground.Paper();
        if (paper == null) return;
        int layer = Ground.Layer();
        // A few new trees per frame, so a match starts without a hitch.
        for (int k = 0; k < 25 && Waiting.Count > 0; k++)
        {
            var (game, style) = Waiting.Dequeue();
            if (game == null) continue;
            var tree = TreeMaker.Make(style, game, paper, layer);
            foreach (var r in game.GetComponentsInChildren<MeshRenderer>(true)) { r.enabled = false; tree.Hidden.Add(r); }
            tree.Targets(Shown, _ti, false, t);
            if (Shown == SeasonKind.Autumn) Seed(tree);
            tree.BuildTrunk();
            tree.BuildCrown(Shown);
            All[game.Pointer] = tree;
            List.Add(tree);
        }

        int rebuilt = 0;
        bool autumn = Shown == SeasonKind.Autumn;
        foreach (var tree in List)
        {
            if (tree.Root == null || !tree.Root.activeSelf) continue;
            bool near = View.Near(tree.Base, 4f);
            tree.Grow(dt, t, near && Fall.Particles);
            if (tree.TrunkDirty && rebuilt < 40) { tree.BuildTrunk(); rebuilt++; }
            if (tree.CrownDirty && rebuilt < 40) { tree.BuildCrown(Shown); rebuilt++; }
            if (!near) continue;
            Sway(tree, dt, t);
            if (!Fall.Particles) continue;
            // Leaves let go now and then, more in gusts and late in autumn.
            float g = Wind.Gust(tree.Base, t);
            float rate = 0f;
            if (tree.Style == Style.Oak)
            {
                if (autumn) rate = tree.Present() * (0.012f + 0.012f * _ti) * (1f + g * 5f);
                else if (Shown == SeasonKind.Spring && tree.Blossom && _ti < 2) rate = 0.03f * (1f + g * 4f);
                else if (Shown == SeasonKind.Summer) rate = 0.0015f * (1f + g * 3f);
            }
            if (rate > 0 && Rnd < rate * dt)
            {
                var pos = tree.RandomCrownPoint(out byte cell);
                if (Shown == SeasonKind.Spring && cell != Cells.SpringLight && cell != Cells.SpringDark) Fall.Petal(pos, Wind.At(pos, t) * 0.5f, cell);
                else Fall.Leaf(pos, Wind.At(pos, t) * 0.4f, cell);
            }
        }
        foreach (var fir in Firs.Values) ShakeFir(fir, dt);
        if (Mouse) Plugin.Try("mouse", () => Cursor(t));
    }

    static void Sway(Tree tree, float dt, float t)
    {
        float g = Wind.Gust(tree.Base, t);
        float str = Wind.Strength * (1f + g * 1.6f);
        float ph = tree.SwayPhase;
        float flick = Mathf.Sin(t * (1.2f + (ph % 1f) * 0.4f) + ph) * 0.35f + Mathf.Sin(t * 2.9f + ph * 1.7f) * 0.15f;
        float lean = str * (tree.Style == Style.Palm ? 6f : 3f) * (0.75f + flick);
        var axis = new Vector3(Wind.Dir.z, 0f, -Wind.Dir.x);
        float shake = 0f;
        if (tree.ShakeT < 2f)
        {
            tree.ShakeT += dt;
            shake = tree.ShakeAmp * Mathf.Exp(-tree.ShakeT * 3.2f) * Mathf.Sin(tree.ShakeT * 15f);
        }
        tree.Root.transform.rotation = Quaternion.AngleAxis(lean * 0.3f, axis) * Quaternion.AngleAxis(shake, tree.ShakeAxis) * tree.Yaw;
        var local = Quaternion.Inverse(tree.Yaw) * axis;
        var localShake = Quaternion.Inverse(tree.Yaw) * tree.ShakeAxis;
        tree.Crown.localRotation = Quaternion.AngleAxis(lean * 0.7f, local) * Quaternion.AngleAxis(shake * 0.8f, localShake);
    }

    static void ShakeFir(Fir f, float dt)
    {
        if (f.ShakeT >= 2f || f.T == null) return;
        f.ShakeT += dt;
        float a = f.Amp * Mathf.Exp(-f.ShakeT * 3.2f) * Mathf.Sin(f.ShakeT * 15f);
        f.T.localRotation = f.ShakeT >= 2f ? f.Rest : Quaternion.AngleAxis(a, f.Axis) * f.Rest;
    }

    // The mouse brushes through the trees: they shake, leaves, petals or snow come down, and leaves on the ground are
    // pushed around.
    static void Cursor(float t)
    {
        if (_noMouse || View.Cam == null) return;
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse == null) return;
        Vector2 m;
        try { m = mouse.position.ReadValue(); } catch (Exception) { _noMouse = true; throw; }
        var ray = View.Cam.ScreenPointToRay(new Vector3(m.x, m.y, 0f));
        if (ray.direction.y > -0.01f) return;
        var ground = ray.origin + ray.direction * (-ray.origin.y / ray.direction.y);
        var moved = ground - _lastGround;
        bool moving = _haveGround && moved.magnitude > 0.01f && moved.magnitude < 6f;
        _lastGround = ground; _haveGround = true;
        var dir = moving ? new Vector3(moved.x, 0f, moved.z).normalized : Vector3.zero;
        float speed = moving ? Mathf.Clamp(moved.magnitude / Mathf.Max(Time.deltaTime, 0.005f), 0f, 30f) : 0f;

        object best = null;
        float bestScore = 1f;
        foreach (var tree in List)
        {
            if (tree.Root == null || !tree.Root.activeSelf || !View.Near(tree.Base)) continue;
            float d = Vector3.Cross(ray.direction, tree.HoverCentre - ray.origin).magnitude / tree.HoverRadius;
            if (d < bestScore) { bestScore = d; best = tree; }
        }
        foreach (var fir in Firs.Values)
        {
            if (fir.T == null || !View.Near(fir.Base)) continue;
            var c = fir.Base + Vector3.up * 1.1f;
            float d = Vector3.Cross(ray.direction, c - ray.origin).magnitude / 0.55f;
            if (d < bestScore) { bestScore = d; best = fir; }
        }
        if (best != null && best != _hover && moving) { Touch(best, dir, speed, t); Touches++; }
        _hover = best;
        if (moving && speed > 1.5f && Fall.Particles)
            Kicked += Litter.Kick(new Vector3(ground.x, 0f, ground.z), 0.22f + Mathf.Min(speed, 12f) * 0.01f, dir * Mathf.Min(speed * 0.12f, 1.6f));
    }

    static void Touch(object what, Vector3 dir, float speed, float t)
    {
        float amp = Mathf.Lerp(4f, 11f, Mathf.Clamp01(speed / 12f));
        var axis = new Vector3(dir.z, 0f, -dir.x);
        if (what is Fir fir)
        {
            if (Time.time < fir.NextTouch) return;
            fir.NextTouch = Time.time + 0.6f;
            if (!fir.Moved) { fir.Rest = fir.T.localRotation; fir.Moved = true; }
            fir.ShakeT = 0f; fir.Amp = amp * 0.7f; fir.Axis = axis;
            if (Shown == SeasonKind.Winter && Fall.Particles)
                for (int i = 0; i < 14; i++)
                {
                    var p = fir.Base + new Vector3((Rnd - 0.5f) * 0.7f, 0.6f + Rnd * 1.2f, (Rnd - 0.5f) * 0.7f);
                    Fall.Flake(p, dir * 0.4f + UnityEngine.Random.insideUnitSphere * 0.3f, 0.03f);
                }
            return;
        }
        var tree = (Tree)what;
        if (Time.time < tree.NextTouch) return;
        tree.NextTouch = Time.time + 0.6f;
        tree.ShakeT = 0f; tree.ShakeAmp = amp; tree.ShakeAxis = axis;
        if (!Fall.Particles) return;
        if (Shown == SeasonKind.Winter)
        {
            for (int i = 0; i < 16; i++)
            {
                var p = tree.World(tree.Pivot + new Vector3((Rnd - 0.5f) * 0.8f, Rnd * 0.6f, (Rnd - 0.5f) * 0.8f));
                Fall.Flake(p, dir * 0.4f + UnityEngine.Random.insideUnitSphere * 0.3f, 0.03f);
            }
            return;
        }
        int count = tree.Style == Style.Palm ? 1 + R.Next(2)
            : Shown == SeasonKind.Autumn ? 5 + R.Next(10)
            : Shown == SeasonKind.Spring && tree.Blossom && _ti < 2 ? 5 + R.Next(6)
            : 1 + R.Next(3);
        for (int i = 0; i < count; i++)
        {
            var p = tree.RandomCrownPoint(out byte cell);
            var v = dir * (0.3f + Rnd * 0.5f) + (p - tree.HoverCentre).normalized * 0.3f + Vector3.up * 0.2f;
            if (Shown == SeasonKind.Spring && cell != Cells.SpringLight && cell != Cells.SpringDark) Fall.Petal(p, v, cell);
            else Fall.Leaf(p, v, cell);
        }
        // Shaking an autumn tree really thins it out.
        if (tree.Style == Style.Oak && Shown == SeasonKind.Autumn)
        {
            int part = R.Next(tree.PartTarget.Length);
            tree.PartTarget[part] = Mathf.Max(0.3f, tree.PartTarget[part] - 0.08f);
            tree.StartAt = Mathf.Min(tree.StartAt, Time.time);
        }
    }
}
