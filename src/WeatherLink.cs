using System;
using System.Reflection;
using UnityEngine;

namespace Seasons;

// Dice Weather, if it is installed: its storms and twisters reach the seasons. Its state is a public array of numbers,
// found once by reflection and then read straight away each frame, so neither mod needs the other.
internal static class WeatherLink
{
    static float[] _s, _wind;
    static float _nextLook;

    static float[] S
    {
        get
        {
            if (_s != null) return _s;
            if (Time.unscaledTime < _nextLook) return null;
            _nextLook = Time.unscaledTime + 5f;
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "DiceWeather") continue;
                    var api = asm.GetType("Weather.Api");
                    _s = api?.GetField("State", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as float[];
                    _wind = api?.GetField("Wind", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as float[];
                    if (_s != null) Plugin.L.LogInfo("Dice Weather found: its storms and twisters reach the seasons.");
                }
            }
            catch (Exception) { }
            return _s;
        }
    }

    public static bool Twister(out Vector3 at, out float radius, out float power)
    {
        var s = S;
        if (s == null || s[0] < 0.5f) { at = default; radius = power = 0f; return false; }
        at = new Vector3(s[1], s[2], s[3]);
        radius = s[4];
        power = s[5];
        return true;
    }

    // The weather's wind at a point (units a second) and how gusty it is there, from its grid over the map: the same wind
    // its rain falls in. False without Dice Weather (or before its grid is first filled).
    public static bool WindAt(Vector3 p, out Vector3 wind, out float gust)
    {
        var s = S;
        var g = _wind;
        int n = s == null || g == null ? 0 : (int)s[14];
        if (n < 2 || g.Length < n * n * 3) { wind = default; gust = 0f; return false; }
        float cell = s[13];
        float fx = Mathf.Clamp((p.x - s[11]) / cell, 0f, n - 1.001f), fz = Mathf.Clamp((p.z - s[12]) / cell, 0f, n - 1.001f);
        int x = (int)fx, z = (int)fz;
        float u = fx - x, v = fz - z;
        int i00 = (z * n + x) * 3, i10 = i00 + 3, i01 = i00 + n * 3, i11 = i01 + 3;
        float w00 = (1f - u) * (1f - v), w10 = u * (1f - v), w01 = (1f - u) * v, w11 = u * v;
        gust = g[i00 + 2] * w00 + g[i10 + 2] * w10 + g[i01 + 2] * w01 + g[i11 + 2] * w11;
        wind = new Vector3(g[i00] * w00 + g[i10] * w10 + g[i01] * w01 + g[i11] * w11, 0f, g[i00 + 1] * w00 + g[i10 + 1] * w10 + g[i01 + 1] * w01 + g[i11 + 1] * w11);
        return true;
    }

    // The weather's wind at the view (units a second) and how stormy it is there.
    public static Vector3 Gust { get { var s = S; return s == null ? Vector3.zero : new Vector3(s[6], 0f, s[7]); } }
    public static float Storm { get { var s = S; return s == null ? 0f : s[8]; } }
}
