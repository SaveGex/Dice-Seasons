using UnityEngine;

namespace Seasons;

// What the storms of Dice Weather do to the seasons: the storm wind bends the trees harder and drives the falling
// leaves and the snow (the same way the rain slants), and a twister rips up the leaves on the ground and the snow around
// its foot, shakes the trees and firs it passes, and spins everything loose up into its funnel.
internal static class Gale
{
    public static bool On { get; private set; }
    public static Vector3 At { get; private set; }
    public static float Radius { get; private set; }
    public static float Power { get; private set; }
    static float _next;
    public static int Lifted, Shaken, Seen;
    static readonly System.Random R = new();
    static float Rnd => (float)R.NextDouble();

    // After the seasons' own wind is worked out: the weather's wind direction, and its storms added to the strength.
    public static void Wind_(float t)
    {
        var g = WeatherLink.Gust;
        if (g.sqrMagnitude > 1e-4f) Wind.Dir = g.normalized;
        Wind.Strength += WeatherLink.Storm * 0.9f;
    }

    public static void Frame(float dt, float t)
    {
        On = WeatherLink.Twister(out var at, out float radius, out float power) && power > 0.05f;
        At = at; Radius = radius; Power = power;
        if (!On || t < _next) return;
        _next = t + 0.1f;
        if (!View.Visible(At, 8f)) return;
        Seen++;
        float r = Mathf.Max(1f, Radius * 1.6f);
        // Leaves torn up from around its foot, flung round it.
        if (Fall.Particles)
            for (int i = 0; i < 3; i++)
            {
                float a = Rnd * Mathf.PI * 2f, d = Mathf.Sqrt(Rnd) * r;
                var p = At + new Vector3(Mathf.Cos(a) * d, 0f, Mathf.Sin(a) * d);
                var tangent = new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a));
                Lifted += Litter.Kick(p, 0.5f, tangent * (1.5f + 2f * Power));
            }
        // The snow blown away.
        Drifts.Blast(At, Mathf.Min(r * 0.8f, 2f), 0.3f * Power);
        // Trees and firs shaken as it passes.
        Shaken += Trees.Gale(At, r * 1.6f, Power);
    }

    // The swirl a twister puts into the air: round and inward near the ground, up the funnel, flung out at the top.
    public static Vector3 Swirl(Vector3 p)
    {
        if (!On) return Vector3.zero;
        float dx = p.x - At.x, dz = p.z - At.z, d = Mathf.Sqrt(dx * dx + dz * dz);
        float reach = Mathf.Max(2f, Radius * 4f);
        if (d > reach || d < 0.01f) return Vector3.zero;
        float k = Power * (1f - d / reach);
        float h = p.y - At.y;
        var tangent = new Vector3(-dz, 0f, dx) / d;
        var inward = new Vector3(-dx, 0f, -dz) / d;
        return tangent * (7f * k) + inward * (2.5f * k * Mathf.Clamp01(1f - h / 6f)) + Vector3.up * (6f * k * Mathf.Clamp01(1f - h / 10f));
    }
}
