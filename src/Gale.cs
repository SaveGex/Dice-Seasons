using System.Collections.Generic;
using DiceKingdoms.Interface;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Seasons;

// What storms and twisters do to the seasons. The storm wind of Dice Weather bends the trees harder and drives the
// falling leaves and the snow (the same way the rain slants). A twister, Dice Weather's or the game's own tornado of
// the disasters, rips up the leaves on the ground and the snow around its foot, shakes the trees and firs it passes,
// and spins everything loose up into its funnel.
internal static class Gale
{
    public struct Twist { public Vector3 At; public float Radius, Power; }
    public static readonly List<Twist> Twisters = new();
    public static bool On => Twisters.Count > 0;
    public static int Lifted, Shaken, Seen;

    static float _next, _nextLook;
    static readonly List<TornadoVisual> GameTornadoes = new();
    static readonly System.Random R = new();
    static float Rnd => (float)R.NextDouble();

    // After the seasons' own wind is worked out: the weather's wind direction, and its storms added to the strength.
    public static void Wind_(float t)
    {
        var g = WeatherLink.Gust;
        if (g.sqrMagnitude > 1e-4f) Wind.Dir = g.normalized;
        Wind.Strength += WeatherLink.Storm * 1.3f;
    }

    public static void Frame(float dt, float t)
    {
        Collect(t);
        Plugin.Try("twisted trees", () => Trees.Twist(Twisters, dt, t));
        if (Twisters.Count == 0 || t < _next) return;
        _next = t + 0.1f;
        foreach (var tw in Twisters) Plugin.Try("twister", () => Work(tw));
    }

    // Dice Weather's twister, and the game's tornadoes on the board (their visuals, looked for twice a second).
    static void Collect(float t)
    {
        Twisters.Clear();
        bool weather = WeatherLink.Twister(out var at, out float radius, out float power) && power > 0.05f;
        if (weather) Twisters.Add(new Twist { At = at, Radius = radius, Power = power });
        if (t > _nextLook)
        {
            _nextLook = t + 0.5f;
            GameTornadoes.Clear();
            foreach (var tv in Object.FindObjectsOfType<TornadoVisual>())
                if (tv != null && tv.gameObject.activeInHierarchy && tv.name != "dice-weather-twister") GameTornadoes.Add(tv);
        }
        foreach (var tv in GameTornadoes)
        {
            if (tv == null || !tv.gameObject.activeInHierarchy) continue;
            Vector3 p = tv.transform.position;
            // The one Dice Weather drives is already counted.
            if (weather && (new Vector3(p.x - at.x, 0f, p.z - at.z)).sqrMagnitude < 4f) continue;
            Twisters.Add(new Twist { At = new Vector3(p.x, 0f, p.z), Radius = 1.5f, Power = 0.85f });
        }
    }

    static void Work(Twist tw)
    {
        if (!View.Visible(tw.At, 8f)) return;
        Seen++;
        float r = Mathf.Max(1f, tw.Radius * 1.6f);
        // Leaves torn up from around its foot, flung round it.
        if (Fall.Particles)
            for (int i = 0; i < 3; i++)
            {
                float a = Rnd * Mathf.PI * 2f, d = Mathf.Sqrt(Rnd) * r;
                var p = tw.At + new Vector3(Mathf.Cos(a) * d, 0f, Mathf.Sin(a) * d);
                var tangent = new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a));
                Lifted += Litter.Kick(p, 0.5f, tangent * (1.5f + 2f * tw.Power));
            }
        // The snow blown away.
        Drifts.Blast(tw.At, Mathf.Min(r * 0.8f, 2f), 0.3f * tw.Power);
        // Trees and firs shaken as it passes.
        Shaken += Trees.Gale(tw.At, r * 1.6f, tw.Power);
    }

    // The swirl the twisters put into the air: round and inward near the ground, up the funnel, flung out at the top.
    public static Vector3 Swirl(Vector3 p)
    {
        if (Twisters.Count == 0) return Vector3.zero;
        var sum = Vector3.zero;
        foreach (var tw in Twisters)
        {
            float dx = p.x - tw.At.x, dz = p.z - tw.At.z, d = Mathf.Sqrt(dx * dx + dz * dz);
            float reach = Mathf.Max(2f, tw.Radius * 4f);
            if (d > reach || d < 0.01f) continue;
            float k = tw.Power * (1f - d / reach);
            float h = p.y - tw.At.y;
            var tangent = new Vector3(-dz, 0f, dx) / d;
            var inward = new Vector3(-dx, 0f, -dz) / d;
            sum += tangent * (7f * k) + inward * (2.5f * k * Mathf.Clamp01(1f - h / 6f)) + Vector3.up * (6f * k * Mathf.Clamp01(1f - h / 10f));
        }
        return sum;
    }
}
