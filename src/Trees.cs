using System;
using System.Collections.Generic;
using DiceKingdoms.Game;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using UV2 = UnityEngine.Vector2;
using UV3 = UnityEngine.Vector3;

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
    public Transform RootT, Crown;
    public Mesh TrunkMesh, CrownMesh;
    public Vector3 Base, Pivot;
    public Quaternion Yaw;
    public float Scale;
    public System.Random Rng;

    public Vector3[] TV, TN; public float[] TUp; public byte[] TCell;
    public Vector3[] CV, CN; public float[] CUp; public int[] CPart; public byte[] CRole;
    Il2CppStructArray<UV3> _cv;
    Il2CppStructArray<UV2> _cuv;
    public bool Active = true, Moving, ShapeDirty, ColourDirty;
    // Shared scratch space for building meshes.
    static Vector3[] _sv = new Vector3[2048];
    static Vector2[] _suv = new Vector2[2048];

    public Vector3[] PartCentre; public float[] PartRadius, PartScale, PartTarget, PartTurnAt, PartFallAt;
    public byte[] PartLight, PartDark, NextLight, NextDark; public int[] PartFamily;
    public bool Pending, NextWinter;
    public bool Blossom; public float Early, SwayPhase, StartAt, Flurry;
    public float ShakeT = 99f, ShakeAmp, NextTouch;
    public Vector3 ShakeAxis = Vector3.right;
    // A twister: how far it bends the tree (degrees) and which way, and a tree it broke lying on its side (0..1).
    public float Bend, Down;
    public Vector3 BendAxis = Vector3.right, FallAxis = Vector3.right;
    public bool TrunkDirty, Winter;
    public bool CrownDirty => ShapeDirty || ColourDirty;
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
        var dir = Rand.OnSphere(Rng);
        return World(Pivot + PartCentre[p] + dir * PartRadius[p] * Mathf.Max(PartScale[p], 0.3f) * 0.9f);
    }

    public int Present()
    {
        int n = 0;
        if (PartScale != null) foreach (var s in PartScale) if (s > 0.05f) n++;
        return n;
    }

    // Colours and sizes of the crown parts for a season and the turn in it (0..2).
    public void Targets(SeasonKind s, int ti, bool animate, float now, float spread)
    {
        NextWinter = s == SeasonKind.Winter;
        StartAt = now + (animate ? Rnd * spread : 0f);
        if (animate) { Pending = true; Moving = true; }
        else { Pending = false; if (NextWinter != Winter) { Winter = NextWinter; TrunkDirty = true; } }
        if (Style == Style.Palm) { if (!animate) ColourDirty = true; return; }
        NextLight ??= new byte[PartScale.Length];
        NextDark ??= new byte[PartScale.Length];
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
            NextLight[p] = light; NextDark[p] = dark;
            PartTarget[p] = target;
            if (!animate)
            {
                if (PartLight[p] != light || PartDark[p] != dark) ColourDirty = true;
                PartLight[p] = light; PartDark[p] = dark;
                if (PartScale[p] != target) { PartScale[p] = target; ShapeDirty = true; }
            }
        }
    }

    // The tree's turn has come: new colours on the parts that stay; parts on their way out keep their old colour until
    // they are gone, so the leaves come down in the colours they had.
    bool Recolour(bool all)
    {
        if (NextWinter != Winter) { Winter = NextWinter; TrunkDirty = true; }
        if (Style == Style.Palm) { ColourDirty = true; return true; }
        bool done = true;
        for (int p = 0; p < PartScale.Length; p++)
        {
            if (PartLight[p] == NextLight[p] && PartDark[p] == NextDark[p]) continue;
            if (!all && PartTarget[p] < 0.001f && PartScale[p] >= 0.03f) { done = false; continue; }
            PartLight[p] = NextLight[p]; PartDark[p] = NextDark[p];
            ColourDirty = true;
        }
        return done;
    }

    // Straight to the season's shape, with no leaves let go: for trees nobody is looking at.
    public void Snap()
    {
        Moving = false;
        if (Pending) { Recolour(true); Pending = false; }
        if (PartScale == null) return;
        for (int p = 0; p < PartScale.Length; p++)
            if (PartScale[p] != PartTarget[p]) { PartScale[p] = PartTarget[p]; ShapeDirty = true; }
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
        if (now < StartAt) return;
        if (Pending) Pending = !Recolour(false);
        if (Style == Style.Palm) { Moving = false; Pending = false; return; }
        bool moving = false;
        for (int p = 0; p < PartScale.Length; p++)
        {
            float d = PartTarget[p] - PartScale[p];
            if (Mathf.Abs(d) < 0.001f) { if (d != 0f) { PartScale[p] = PartTarget[p]; ShapeDirty = true; } continue; }
            moving = true;
            float step = Mathf.Sign(d) * Mathf.Min(Mathf.Abs(d), dt * (d < 0 ? 0.3f : 0.2f));
            PartScale[p] += step;
            ShapeDirty = true;
            if (step < 0 && shed)
            {
                Flurry += -step * 26f * (0.5f + PartRadius[p] * 2f);
                while (Flurry >= 1f)
                {
                    Flurry -= 1f;
                    var dir = Rand.OnSphere(Rng);
                    var pos = World(Pivot + PartCentre[p] + dir * PartRadius[p] * 0.9f);
                    Fall.Leaf(pos, dir * 0.15f, Rnd < 0.6f ? PartLight[p] : PartDark[p]);
                }
            }
        }
        if (Pending) Pending = !Recolour(false);
        Moving = moving || Pending;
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
        int n = CV.Length;
        bool first = _cv == null;
        if (first) { _cv = new Il2CppStructArray<UV3>(n); _cuv = new Il2CppStructArray<UV2>(n); ShapeDirty = ColourDirty = true; }
        if (_sv.Length < n) { _sv = new Vector3[n]; _suv = new Vector2[n]; }
        if (ShapeDirty)
        {
            var v = _sv;
            if (Style == Style.Palm) Array.Copy(CV, v, n);
            else
                for (int i = 0; i < n; i++)
                {
                    int p = CPart[i];
                    float sc = PartScale[p];
                    v[i] = sc < 0.03f ? PartCentre[p] : PartCentre[p] + CV[i] * sc;
                }
            Fall.Copy(v, n, _cv);
            CrownMesh.vertices = _cv;
        }
        if (ColourDirty)
        {
            var uv = _suv;
            for (int i = 0; i < n; i++)
                uv[i] = Style == Style.Palm ? Cells.Uv(PalmCell(CRole[i], CUp[i], i, s)) : Cells.Uv(CUp[i] > 0.1f ? PartLight[CPart[i]] : PartDark[CPart[i]]);
            Fall.Copy(uv, n, _cuv);
            CrownMesh.uv = _cuv;
        }
        if (first)
        {
            // Parts grow and shrink evenly around their centres, so the face normals never change.
            var gn = new Il2CppStructArray<UV3>(n);
            Fall.Copy(CN, n, gn);
            CrownMesh.normals = gn;
            CrownMesh.triangles = Sequence(n);
            Vector3 lo = new(1e9f, 1e9f, 1e9f), hi = new(-1e9f, -1e9f, -1e9f);
            for (int i = 0; i < n; i++)
            {
                var q = Style == Style.Palm ? CV[i] : PartCentre[CPart[i]] + CV[i];
                lo = new(Mathf.Min(lo.x, q.x), Mathf.Min(lo.y, q.y), Mathf.Min(lo.z, q.z));
                hi = new(Mathf.Max(hi.x, q.x), Mathf.Max(hi.y, q.y), Mathf.Max(hi.z, q.z));
            }
            CrownMesh.bounds = new Bounds((lo + hi) * 0.5f, hi - lo + Vector3.one * 0.1f);
        }
        ShapeDirty = ColourDirty = false;
    }

    public void BuildTrunk()
    {
        TrunkDirty = false;
        int n = TUp.Length;
        var uv = new Vector2[n];
        for (int i = 0; i < n; i++)
            uv[i] = Cells.Uv(Winter && TUp[i] > 0.55f ? Cells.Snow : TCell[i]);
        var guv = new Il2CppStructArray<UV2>(n);
        Fall.Copy(uv, n, guv);
        if (TV != null)
        {
            var gv = new Il2CppStructArray<UV3>(n);
            var gn = new Il2CppStructArray<UV3>(n);
            Fall.Copy(TV, n, gv);
            Fall.Copy(TN, n, gn);
            TrunkMesh.vertices = gv;
            TrunkMesh.normals = gn;
            TrunkMesh.uv = guv;
            TrunkMesh.triangles = Sequence(n);
            TrunkMesh.RecalculateBounds();
            TV = null; TN = null;
        }
        else TrunkMesh.uv = guv;
    }

    static Il2CppStructArray<int> Sequence(int n)
    {
        var tri = new int[n];
        for (int i = 0; i < n; i++) tri[i] = i;
        return new Il2CppStructArray<int>(tri);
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
        Vector3 at = game.position;
        int seed = Mathf.RoundToInt(at.x * 10f) * 73856093 ^ Mathf.RoundToInt(at.z * 10f) * 19349663 ^ (int)style * 83492791;
        var rng = new System.Random(seed);
        float R() => (float)rng.NextDouble();
        var t = new Tree { Style = style, Game = game, Rng = rng, SwayPhase = R() * 100f, Early = (R() - 0.5f) * 0.24f };
        t.Base = at + new Vector3((R() - 0.5f) * 0.22f, 0f, (R() - 0.5f) * 0.22f);
        t.Yaw = Quaternion.Euler(0f, R() * 360f, 0f);
        var trunk = new MeshKit();
        var crown = new MeshKit();
        if (style == Style.Oak) Oak(t, trunk, crown, rng); else Palm(t, trunk, crown, rng);

        t.TV = trunk.V.ToArray(); t.TN = trunk.N.ToArray(); t.TUp = trunk.Up.ToArray(); t.TCell = trunk.Cell.ToArray();
        t.CV = crown.V.ToArray(); t.CN = crown.N.ToArray(); t.CUp = crown.Up.ToArray(); t.CPart = crown.Part.ToArray(); t.CRole = crown.Cell.ToArray();

        t.Root = new GameObject("dice-seasons-tree");
        t.Root.layer = layer;
        t.RootT = t.Root.transform;
        t.RootT.SetPositionAndRotation(t.Base, t.Yaw);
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
            for (int v = 0; v < nut.V.Count; v++) { crown.V.Add(nut.V[v] + at); crown.N.Add(nut.N[v]); crown.Up.Add(nut.Up[v]); crown.Part.Add(0); crown.Cell.Add(3); }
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
        public List<Renderer> Renderers;
        public float Bend, Down;
        public Vector3 BendAxis = Vector3.right, FallAxis = Vector3.right;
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
    static bool _haveGround, _noMouse, _haveMouse;
    static Vector2 _lastMouse;
    static float _lastGroundT;
    // Where the cursor meets the ground, how fast it went and when (for villagers who step out of its way).
    public static Vector3 CursorGround => _lastGround;
    public static float CursorSpeed { get; private set; }
    public static float CursorT => _lastGroundT;
    static float Rnd => (float)R.NextDouble();

    public static int Count => List.Count;

    // Where trees stand on one island (for snowdrifts in their lee).
    public static IEnumerable<Vector3> Standing(IslandGrid g)
    {
        var key = g.Pointer;
        foreach (var t in List) if (t.Active && Ground.At(t.Base)?.Pointer == key) yield return t.Base;
        foreach (var f in Firs.Values) if (Ground.At(f.Base)?.Pointer == key) yield return f.Base;
    }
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

    // A new season (or turn of it). Trees in sight change one after another over several seconds; the rest just are
    // the new season when the camera gets there.
    public static void Season(SeasonKind s, int ti, bool animate = true)
    {
        bool changed = s != Shown || ti != _ti;
        Shown = s; _ti = ti;
        float now = Time.time;
        foreach (var t in List) t.Targets(s, ti, animate && changed && t.Active && View.Visible(t.Base, 2.5f), now, Spread);
        if (s == SeasonKind.Spring || s == SeasonKind.Summer) Litter.Fade(animate && changed ? Spread * 1.3f : 0f);
        Litter.Winter(s == SeasonKind.Winter);
        if (s == SeasonKind.Autumn) foreach (var t in List) Seed(t);
        Flowers(s, animate && changed, now);
    }

    public const float Spread = 7f;

    // Wild flowers are under the snow in winter and come back in spring.
    static void Flowers(SeasonKind s, bool animate, float now)
    {
        bool hide = s == SeasonKind.Winter;
        foreach (var f in Blooms.Values)
        {
            f.Hide = hide;
            f.At = animate && f.T != null && View.Visible(f.T.position, 1f) ? now + Rnd * Spread * 1.2f : now;
        }
    }

    sealed class Bloom { public Transform T; public List<Renderer> R = new(); public bool Hide, Hidden; public float At; }
    static readonly Dictionary<IntPtr, Bloom> Blooms = new();

    static void FlowerFrame(float t)
    {
        foreach (var f in Blooms.Values)
        {
            if (f.Hide == f.Hidden || t < f.At) continue;
            f.Hidden = f.Hide;
            foreach (var r in f.R) if (r != null) r.enabled = !f.Hidden;
        }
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
            if (!Ground.Solid(p, out float y)) continue;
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
            if (t.Active != on) { t.Active = on; t.Root.SetActive(on); }
            foreach (var r in t.Hidden) if (r != null && r.enabled) r.enabled = false;
        }
        foreach (var key in new List<IntPtr>(Firs.Keys))
            if (Firs[key].T == null) Firs.Remove(key);
        foreach (var key in new List<IntPtr>(Blooms.Keys))
            if (Blooms[key].T == null) Blooms.Remove(key);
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
                var name = child.name;
                if (name.Contains("flower-flower") || name.Contains("plains-flower"))
                {
                    Seen.Add(key);
                    var b = new Bloom { T = child, Hide = Shown == SeasonKind.Winter };
                    foreach (var r in child.GetComponentsInChildren<MeshRenderer>(true)) b.R.Add(r);
                    Blooms[key] = b;
                    continue;
                }
                if (!name.StartsWith("tree-")) { Seen.Add(key); continue; }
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
        foreach (var f in Blooms.Values) if (f.Hidden) foreach (var r in f.R) if (r != null) r.enabled = true;
        Blooms.Clear();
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
            tree.Targets(Shown, _ti, false, t, 0f);
            if (Shown == SeasonKind.Autumn) Seed(tree);
            tree.BuildTrunk();
            tree.BuildCrown(Shown);
            All[game.Pointer] = tree;
            List.Add(tree);
        }

        int seenBuilt = 0, hiddenBuilt = 0;
        bool autumn = Shown == SeasonKind.Autumn;
        foreach (var tree in List)
        {
            if (!tree.Active) continue;
            bool seen = View.Visible(tree.Base, 2.5f);
            if (tree.Moving)
            {
                if (seen) tree.Grow(dt, t, Fall.Particles);
                else tree.Snap();
            }
            if (tree.TrunkDirty && (seen ? seenBuilt++ < 80 : hiddenBuilt++ < 20)) tree.BuildTrunk();
            if (tree.CrownDirty && (seen ? seenBuilt++ < 80 : hiddenBuilt++ < 20)) tree.BuildCrown(Shown);
            if (!seen) continue;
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
        FlowerFrame(t);
        if (Mouse) Plugin.Try("mouse", () => Cursor(t));
    }

    static void Sway(Tree tree, float dt, float t)
    {
        // The wind where this tree stands: its own direction and strength, gusts included.
        var wv = Wind.At(tree.Base, t);
        float str = wv.magnitude;
        var wd = str > 1e-4f ? wv / str : Wind.Dir;
        float ph = tree.SwayPhase;
        float flick = Mathf.Sin(t * (1.2f + (ph % 1f) * 0.4f) + ph) * 0.35f + Mathf.Sin(t * 2.9f + ph * 1.7f) * 0.15f;
        float lean = str * (tree.Style == Style.Palm ? 6f : 3f) * (0.75f + flick);
        var axis = new Vector3(wd.z, 0f, -wd.x);
        float shake = 0f;
        if (tree.ShakeT < 2f)
        {
            tree.ShakeT += dt;
            shake = tree.ShakeAmp * Mathf.Exp(-tree.ShakeT * 3.2f) * Mathf.Sin(tree.ShakeT * 15f);
        }
        if (tree.Down > 0f)
        {
            // Broken: down on its side, the crown still stirring a little.
            tree.RootT.rotation = Quaternion.AngleAxis(FallAngle(tree.Down), tree.FallAxis) * tree.Yaw;
            tree.Crown.localRotation = Quaternion.AngleAxis(lean * 0.2f, Quaternion.Inverse(tree.Yaw) * axis);
            return;
        }
        tree.RootT.rotation = Quaternion.AngleAxis(tree.Bend * 0.55f, tree.BendAxis) * Quaternion.AngleAxis(lean * 0.3f, axis) * Quaternion.AngleAxis(shake, tree.ShakeAxis) * tree.Yaw;
        var local = Quaternion.Inverse(tree.Yaw) * axis;
        var localShake = Quaternion.Inverse(tree.Yaw) * tree.ShakeAxis;
        var localBend = Quaternion.Inverse(tree.Yaw) * tree.BendAxis;
        tree.Crown.localRotation = Quaternion.AngleAxis(tree.Bend * 0.45f, localBend) * Quaternion.AngleAxis(lean * 0.7f, local) * Quaternion.AngleAxis(shake * 0.8f, localShake);
    }

    static void ShakeFir(Fir f, float dt)
    {
        if (f.T == null) return;
        bool twisted = f.Bend > 0.01f || f.Down > 0f;
        if (f.ShakeT >= 2f && !twisted) return;
        float a = 0f;
        if (f.ShakeT < 2f)
        {
            f.ShakeT += dt;
            a = f.Amp * Mathf.Exp(-f.ShakeT * 3.2f) * Mathf.Sin(f.ShakeT * 15f);
        }
        if (f.Down > 0f) { f.T.localRotation = Quaternion.AngleAxis(FallAngle(f.Down), f.FallAxis) * f.Rest; return; }
        f.T.localRotation = Quaternion.AngleAxis(f.Bend, f.BendAxis) * Quaternion.AngleAxis(a, f.Axis) * f.Rest;
    }

    // ---- twisters: bending trees, and breaking those right in their path ----

    public static int Broken, BentNow;
    static int _fallTurn = -1;
    static bool _anyTwisted;
    static float FallAngle(float fall) => 84f * fall * fall;

    // How hard the twisters pull at a point (0..1), which way the top is flung (as a rotation axis), and whether it is
    // close enough to snap a trunk.
    static float Pull(Vector3 at, List<Gale.Twist> tws, out Vector3 axis, out bool snaps)
    {
        float best = 0f;
        axis = Vector3.right;
        snaps = false;
        foreach (var tw in tws)
        {
            float dx = at.x - tw.At.x, dz = at.z - tw.At.z, d = Mathf.Sqrt(dx * dx + dz * dz);
            float reach = Mathf.Max(2.2f, tw.Radius * 2.6f);
            if (d > reach || d < 0.001f) continue;
            float k = Mathf.Pow(1f - d / reach, 1.2f) * tw.Power;
            if (k <= best) continue;
            best = k;
            // Round it and in toward it, the way its wind goes.
            var w = (new Vector3(-dz, 0f, dx) / d * 0.85f + new Vector3(-dx, 0f, -dz) / d * 0.4f).normalized;
            axis = new Vector3(w.z, 0f, -w.x);
            snaps = d < Mathf.Max(1.3f, tw.Radius * 0.95f) && tw.Power > 0.5f;
        }
        return best;
    }

    public static void Twist(List<Gale.Twist> tws, float dt, float t)
    {
        // What fell stands again with the next turn: as far as anyone can tell a new one has grown.
        int turn = global::Seasons.Season.Turn;
        if (turn != _fallTurn)
        {
            _fallTurn = turn;
            foreach (var tree in List) { tree.Down = 0f; tree.Bend = 0f; }
            foreach (var f in Firs.Values) { if (f.Down > 0f || f.Bend > 0f) { f.Down = 0f; f.Bend = 0f; if (f.T != null && f.Moved) f.T.localRotation = f.Rest; } }
        }
        if (tws.Count == 0 && !_anyTwisted) return;
        bool any = false;
        int bent = 0;
        foreach (var tree in List)
        {
            if (!tree.Active) continue;
            if (tree.Down > 0f) { if (tree.Down < 1f) tree.Down = Mathf.Min(1f, tree.Down + dt / 0.9f); continue; }
            var axis = Vector3.right; bool snaps = false;
            float k = tws.Count > 0 ? Pull(tree.Base, tws, out axis, out snaps) : 0f;
            if (k > 0f)
            {
                tree.BendAxis = axis;
                if (snaps && Rnd < dt * 0.8f) { Snap(tree, axis); continue; }
            }
            float target = k * 40f * (0.85f + 0.15f * Mathf.Sin(t * 5f + tree.SwayPhase));
            tree.Bend = Mathf.MoveTowards(tree.Bend, target, dt * (target > tree.Bend ? 70f : 25f));
            if (tree.Bend > 0.01f) any = true;
            if (tree.Bend > 5f) bent++;
        }
        foreach (var f in Firs.Values)
        {
            if (f.T == null) continue;
            if (f.Down > 0f) { if (f.Down < 1f) f.Down = Mathf.Min(1f, f.Down + dt / 0.9f); continue; }
            var axis = Vector3.right; bool snaps = false;
            float k = tws.Count > 0 ? Pull(f.Base, tws, out axis, out snaps) : 0f;
            if (k > 0f)
            {
                if (!f.Moved) { f.Rest = f.T.localRotation; f.Moved = true; }
                f.BendAxis = axis;
                if (snaps && Rnd < dt * 0.8f) { SnapFir(f, axis); continue; }
            }
            float target = k * 32f * (0.85f + 0.15f * Mathf.Sin(t * 5f + f.Base.x));
            f.Bend = Mathf.MoveTowards(f.Bend, target, dt * (target > f.Bend ? 60f : 22f));
            if (f.Bend > 0.01f) any = true;
            if (f.Bend > 5f) bent++;
        }
        _anyTwisted = any;
        BentNow = bent;
    }

    static void Snap(Tree tree, Vector3 axis)
    {
        tree.Down = 0.0001f;
        tree.FallAxis = axis;
        Broken++;
        if (!Fall.Particles) return;
        // The crown thrashes as it goes down: leaves (or snow) torn off it.
        var fling = new Vector3(axis.z, 0f, -axis.x) * -1f;
        for (int i = 0; i < 24; i++)
        {
            var pos = tree.RandomCrownPoint(out byte cell);
            var vel = fling * (1.5f + Rnd * 2f) + Rand.InSphere() * 1.2f + Vector3.up * Rnd;
            if (Shown == SeasonKind.Winter || tree.Winter) Fall.Flake(pos, vel, 0.035f);
            else Fall.Leaf(pos, vel, cell);
        }
    }

    static void SnapFir(Fir f, Vector3 axis)
    {
        f.Down = 0.0001f;
        f.FallAxis = axis;
        Broken++;
        if (!Fall.Particles || Shown != SeasonKind.Winter) return;
        for (int i = 0; i < 20; i++)
        {
            float h = Rnd;
            var p = f.Base + new Vector3((Rnd - 0.5f) * 0.8f, 0.4f + h * 1.4f, (Rnd - 0.5f) * 0.8f);
            Fall.Flake(p, Rand.InSphere() * 0.8f + Vector3.up * 0.3f, 0.04f);
        }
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
        // Nothing to do while the mouse rests away from the trees (moves come in bursts, so the last point stays).
        if (_haveMouse && Mathf.Abs(m.x - _lastMouse.x) + Mathf.Abs(m.y - _lastMouse.y) < 0.5f && _hover == null) return;
        _lastMouse = m; _haveMouse = true;
        var ray = View.Cam.ScreenPointToRay(new Vector3(m.x, m.y, 0f));
        Vector3 ro = ray.origin, rd = ray.direction;
        if (rd.y > -0.01f) return;
        var ground = ro + rd * (-ro.y / rd.y);
        var moved = ground - _lastGround;
        float since = t - _lastGroundT;
        bool moving = _haveGround && since < 0.3f && moved.magnitude > 0.01f && moved.magnitude < 6f;
        _lastGround = ground; _haveGround = true; _lastGroundT = t;
        var dir = moving ? new Vector3(moved.x, 0f, moved.z).normalized : Vector3.zero;
        float speed = moving ? Mathf.Clamp(moved.magnitude / Mathf.Max(since, 0.005f), 0f, 30f) : 0f;
        CursorSpeed = speed;

        object best = null;
        float bestScore = 1f;
        // Only trees close to where the ray meets the ground can be under the cursor.
        foreach (var tree in List)
        {
            float gx = tree.Base.x - ground.x, gz = tree.Base.z - ground.z;
            if (gx * gx + gz * gz > 9f || !tree.Active) continue;
            float d = Vector3.Cross(rd, tree.HoverCentre - ro).magnitude / tree.HoverRadius;
            if (d < bestScore) { bestScore = d; best = tree; }
        }
        foreach (var fir in Firs.Values)
        {
            float gx = fir.Base.x - ground.x, gz = fir.Base.z - ground.z;
            if (gx * gx + gz * gz > 9f || fir.T == null) continue;
            var c = fir.Base + Vector3.up * 1.1f;
            float d = Vector3.Cross(rd, c - ro).magnitude / 0.55f;
            if (d < bestScore) { bestScore = d; best = fir; }
        }
        if (best != null && best != _hover && moving) { Touch(best, dir, speed, t); Touches++; }
        _hover = best;
        if (moving) Drifts.Brush(new Vector3(ground.x, 0f, ground.z), dir, speed);
        if (moving && speed > 1.5f && Fall.Particles)
            Kicked += Litter.Kick(new Vector3(ground.x, 0f, ground.z), 0.22f + Mathf.Min(speed, 12f) * 0.01f, dir * Mathf.Min(speed * 0.12f, 1.6f));
    }

    // Test commands: a fir to look at, and the cursor knocking into every fir near a point.
    static int _firPick;
    // Test: a generated oak in the middle of others (the one with most neighbours among a few picks).
    public static bool SomeOak(out Vector3 at)
    {
        at = default;
        int best = -1;
        for (int k = 0; k < 40 && List.Count > 0; k++)
        {
            var tr = List[(k * 7919 + 13) % List.Count];
            if (!tr.Active || tr.Style != Style.Oak) continue;
            int n = 0;
            foreach (var o in List) { var d = o.Base - tr.Base; d.y = 0f; if (d.sqrMagnitude < 4f) n++; }
            if (n > best) { best = n; at = tr.Base; }
        }
        return best >= 0;
    }

    public static bool SomeFir(out Vector3 at)
    {
        at = default;
        var list = new List<Fir>(Firs.Values);
        if (list.Count == 0) return false;
        at = list[(_firPick++ * 7919) % list.Count].Base;
        return true;
    }

    // A twister passing: the trees and firs within radius are shaken, swung round its turning (each now and then).
    public static bool FirNear(Vector3 at, out Vector3 fir)
    {
        fir = at; float best = 1e9f;
        foreach (var f in Firs.Values) { var d = f.Base - at; d.y = 0f; if (d.sqrMagnitude < best) { best = d.sqrMagnitude; fir = f.Base; } }
        return best < 1e8f;
    }

    public static string Nearest(Vector3 at)
    {
        float fb = 1e9f, tb = 1e9f; int fa = 0, ta = 0;
        foreach (var f in Firs.Values) { var d = f.Base - at; d.y = 0f; fb = Mathf.Min(fb, d.magnitude); fa++; }
        foreach (var tree in List) { if (!tree.Active) continue; var d = tree.Base - at; d.y = 0f; tb = Mathf.Min(tb, d.magnitude); ta++; }
        return $"fir {fb:0.0} of {fa}, tree {tb:0.0} of {ta}";
    }

    public static int Gale(Vector3 at, float radius, float power)
    {
        float t = Time.time, r2 = radius * radius, speed = 5f + 7f * power;
        int n = 0;
        foreach (var f in Firs.Values)
        {
            var d = f.Base - at; d.y = 0f;
            if (d.sqrMagnitude > r2 || t < f.NextTouch) continue;
            Touch(f, new Vector3(-d.z, 0f, d.x).normalized, speed, t);
            n++;
        }
        foreach (var tree in List)
        {
            if (!tree.Active) continue;
            var d = tree.Base - at; d.y = 0f;
            if (d.sqrMagnitude > r2 || t < tree.NextTouch) continue;
            Touch(tree, new Vector3(-d.z, 0f, d.x).normalized, speed, t);
            n++;
        }
        return n;
    }

    public static void TestShake(Vector3 around, float radius)
    {
        int n = 0;
        var dir = new Vector3(1f, 0f, 0.3f).normalized;
        foreach (var f in Firs.Values)
        {
            var d = f.Base - around; d.y = 0f;
            if (d.sqrMagnitude > radius * radius) continue;
            f.NextTouch = 0f;
            Touch(f, dir, 6f, Time.time);
            n++;
        }
        Plugin.L.LogInfo($"Shook {n} firs near ({around.x:0.00}, {around.z:0.00}).");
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
            if (Shown != SeasonKind.Winter) return;
            if (fir.Renderers == null) { fir.Renderers = new List<Renderer>(); foreach (var r in fir.T.GetComponentsInChildren<MeshRenderer>(true)) fir.Renderers.Add(r); }
            // The snow on its branches comes down in one go; a fir shaken bare only lets go of a few flakes.
            bool snowy = Looks.ShakeSnow(fir.T, fir.Renderers);
            if (!Fall.Particles) return;
            int flakes = snowy ? 45 : 8;
            for (int i = 0; i < flakes; i++)
            {
                float h = Rnd;
                var p = fir.Base + new Vector3((Rnd - 0.5f) * (1f - h * 0.6f), 0.4f + h * 1.4f, (Rnd - 0.5f) * (1f - h * 0.6f));
                Fall.Flake(p, dir * (0.3f + Rnd * 0.4f) + Rand.InSphere() * 0.35f + Vector3.up * 0.2f, snowy ? 0.035f + Rnd * 0.035f : 0.03f);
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
                Fall.Flake(p, dir * 0.4f + Rand.InSphere() * 0.3f, 0.03f);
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
            tree.Moving = true;
        }
    }
}
