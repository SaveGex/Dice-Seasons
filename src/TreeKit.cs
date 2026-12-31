using System.Collections.Generic;
using UnityEngine;

namespace Seasons;

// Low-poly pieces in the game's flat-shaded paper style: every triangle has its own vertices, so the shader lights each
// face on its own, and each face takes one palette cell.
internal sealed class MeshKit
{
    public readonly List<Vector3> V = new();
    public readonly List<float> Up = new();     // normal.y of the face, for light/dark cells and snow
    public readonly List<int> Part = new();     // which crown part or ring a vertex belongs to
    public readonly List<byte> Cell = new();
    public readonly List<Vector3> N = new();    // face normal of each vertex (flat shading)

    public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, int part, byte cell)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (Vector3.Dot(n, outward) < 0) { (b, c) = (c, b); n = -n; }
        var unit = n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
        float up = unit.y;
        V.Add(a); V.Add(b); V.Add(c);
        for (int i = 0; i < 3; i++) { Up.Add(up); Part.Add(part); Cell.Add(cell); N.Add(unit); }
    }

    // Both sides of a thin surface (palm fronds).
    public void TwoSided(Vector3 a, Vector3 b, Vector3 c, Vector3 side, int part, byte cell)
    {
        Tri(a, b, c, side, part, cell);
        Tri(a, b, c, -side, part, cell);
    }

    static readonly Vector3[] Ico;
    static readonly int[] IcoTris =
    {
        0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
        3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
    };

    static MeshKit()
    {
        float t = (1f + Mathf.Sqrt(5f)) / 2f;
        Ico = new[]
        {
            new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
            new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
            new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
        };
        for (int i = 0; i < Ico.Length; i++) Ico[i] = Ico[i].normalized;
    }

    // A lumpy ball around the origin of its part (the part's centre is added later, so it can grow and shrink).
    public void Blob(float radius, float squash, System.Random rng, int part, byte cell)
    {
        var p = new Vector3[Ico.Length];
        for (int i = 0; i < p.Length; i++)
        {
            float k = radius * (0.82f + 0.32f * (float)rng.NextDouble());
            p[i] = new Vector3(Ico[i].x * k, Ico[i].y * k * squash, Ico[i].z * k);
        }
        for (int i = 0; i < IcoTris.Length; i += 3)
        {
            var a = p[IcoTris[i]]; var b = p[IcoTris[i + 1]]; var c = p[IcoTris[i + 2]];
            Tri(a, b, c, a + b + c, part, cell);
        }
    }

    // A tapered prism from a to b.
    public void Limb(Vector3 a, Vector3 b, float r0, float r1, int sides, int part, byte cell, bool cap = true)
    {
        var axis = (b - a).normalized;
        var side = Vector3.Cross(axis, Mathf.Abs(axis.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
        var side2 = Vector3.Cross(axis, side);
        var ring0 = new Vector3[sides];
        var ring1 = new Vector3[sides];
        for (int i = 0; i < sides; i++)
        {
            float ang = i * Mathf.PI * 2f / sides;
            var d = side * Mathf.Cos(ang) + side2 * Mathf.Sin(ang);
            ring0[i] = a + d * r0;
            ring1[i] = b + d * r1;
        }
        var mid = (a + b) * 0.5f;
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            var outward = (ring0[i] + ring0[j] + ring1[i] + ring1[j]) * 0.25f - mid;
            outward -= axis * Vector3.Dot(outward, axis);
            Tri(ring0[i], ring0[j], ring1[j], outward, part, cell);
            Tri(ring0[i], ring1[j], ring1[i], outward, part, cell);
            if (cap) Tri(ring1[i], ring1[j], b, axis, part, cell);
        }
    }
}
