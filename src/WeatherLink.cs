using System;
using System.Reflection;
using UnityEngine;

namespace Seasons;

// Dice Weather, if it is installed: its storms and twisters reach the seasons. Its state is a public array of numbers,
// found once by reflection and then read straight away each frame, so neither mod needs the other.
internal static class WeatherLink
{
    static float[] _s;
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
                    var f = asm.GetType("Weather.Api")?.GetField("State", BindingFlags.Public | BindingFlags.Static);
                    _s = f?.GetValue(null) as float[];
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

    // The weather's wind at the view (units a second) and how stormy it is there.
    public static Vector3 Gust { get { var s = S; return s == null ? Vector3.zero : new Vector3(s[6], 0f, s[7]); } }
    public static float Storm { get { var s = S; return s == null ? 0f : s[8]; } }
}
