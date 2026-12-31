using System;
using System.IO;
using System.Text.Json;
using BepInEx;

namespace Seasons;

// How each season looks. Read from BepInEx/config/dicekingdoms.seasons.looks.json and read again whenever that file
// changes, so the looks can be tuned while a match is running. Only looks live here: nothing in it touches the harvest.
public sealed class SeasonLook
{
    // Greens of the ground, the hills and what grows there.
    public float HueTarget { get; set; } = -1f;       // -1: keep the hue; 0..1 otherwise (0.07 orange, 0.12 yellow)
    public float HueAmount { get; set; } = 0f;        // 0..1, how far towards HueTarget
    public float Saturation { get; set; } = 1f;
    public float Brightness { get; set; } = 1f;
    public float Snow { get; set; } = 0f;             // 0..1, ground towards snow
    // The game's own trees (firs): they keep their colour, only saturation, brightness and snow.
    public float ConiferSaturation { get; set; } = 1f;
    public float ConiferBrightness { get; set; } = 1f;
    public float SnowDark { get; set; } = 0f;         // 0..1, firs towards snow
    public float[] SnowColour { get; set; } = { 0.93f, 0.96f, 1f };
    // Snow islands (Vikings): how far their snow thaws, and to what.
    public float Melt { get; set; } = 0f;
    public float[] MeltByTurn { get; set; } = null;   // the thaw on each turn of the season, in place of Melt
    public float[] Tundra { get; set; } = { 0.45f, 0.6f, 0.38f };
    public float TreeMelt { get; set; } = 0f;
    public float[] Needles { get; set; } = { 0.27f, 0.45f, 0.31f };
    // Viking roofs: how far their snow gives way to slate (0 in winter), and the slate's colour.
    public float RoofMelt { get; set; } = 1f;
    public float[] Slate { get; set; } = { 0.47f, 0.51f, 0.58f };
    // Sun.
    public float[] SunTint { get; set; } = { 1f, 1f, 1f };
    public float SunIntensity { get; set; } = 1f;
    // Whole picture (HDRP volume).
    public float Temperature { get; set; } = 0f;      // -100..100
    public float Tint { get; set; } = 0f;             // -100..100
    public float PictureSaturation { get; set; } = 0f; // -100..100
    public float Contrast { get; set; } = 0f;         // -100..100
    public float Exposure { get; set; } = 0f;         // EV
    // Snowfall: flakes per second over a normal view at full strength (it drifts between flurries and blizzards).
    public float WeatherRate { get; set; } = 0f;
    public float WeatherSize { get; set; } = 0.2f;
}

public sealed class LookSet
{
    // Defaults change between versions; a file with an older revision is replaced (and kept beside as .old).
    public const int Current = 3;
    public int Revision { get; set; }
    internal static LookSet Defaults() => new() { Revision = Current };
    public SeasonLook Spring { get; set; } = new() { Melt = 1f, Tundra = new[] { 0.40f, 0.50f, 0.32f }, TreeMelt = 1f };
    public SeasonLook Summer { get; set; } = new() { HueTarget = 0.20f, HueAmount = 0.35f, Saturation = 1.12f, Brightness = 1.04f, Temperature = 8f, PictureSaturation = 6f, SunTint = new[] { 1f, 0.97f, 0.9f }, SunIntensity = 1.05f, Melt = 0.93f, Tundra = new[] { 0.40f, 0.60f, 0.33f }, TreeMelt = 1f };
    public SeasonLook Autumn { get; set; } = new() { HueTarget = 0.14f, HueAmount = 0.55f, Saturation = 0.92f, ConiferSaturation = 0.95f, Temperature = 10f, PictureSaturation = 4f, SunTint = new[] { 1f, 0.92f, 0.82f }, Melt = 1f, Tundra = new[] { 0.5f, 0.48f, 0.34f }, TreeMelt = 1f };
    public SeasonLook Winter { get; set; } = new() { Snow = 0.85f, SnowDark = 0.35f, WeatherRate = 90f, WeatherSize = 0.2f, Saturation = 0.75f, ConiferSaturation = 0.8f, Temperature = -22f, PictureSaturation = -22f, Exposure = 0.15f, SunTint = new[] { 0.88f, 0.94f, 1f }, SunIntensity = 0.9f, RoofMelt = 0f };

    internal SeasonLook For(SeasonKind s) => s switch { SeasonKind.Spring => Spring, SeasonKind.Summer => Summer, SeasonKind.Autumn => Autumn, _ => Winter };
}

internal static class Tuning
{
    static readonly string File_ = Path.Combine(Paths.ConfigPath, "dicekingdoms.seasons.looks.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static DateTime _stamp;
    public static LookSet Looks { get; private set; } = LookSet.Defaults();
    public static int Version { get; private set; }

    // True when the looks changed since the last call.
    public static bool Refresh()
    {
        try
        {
            if (!File.Exists(File_)) { Looks = LookSet.Defaults(); File.WriteAllText(File_, JsonSerializer.Serialize(Looks, Json)); _stamp = File.GetLastWriteTimeUtc(File_); return false; }
            var stamp = File.GetLastWriteTimeUtc(File_);
            if (stamp == _stamp) return false;
            _stamp = stamp;
            var read = JsonSerializer.Deserialize<LookSet>(File.ReadAllText(File_), Json) ?? LookSet.Defaults();
            if (read.Revision < LookSet.Current)
            {
                File.Copy(File_, File_ + ".old", true);
                read = LookSet.Defaults();
                File.WriteAllText(File_, JsonSerializer.Serialize(read, Json));
                _stamp = File.GetLastWriteTimeUtc(File_);
                Plugin.L.LogInfo("Looks file was from an older version: replaced with the new defaults (the old one is kept as .old).");
            }
            Looks = read;
            Version++;
            Plugin.L.LogInfo("Looks read from " + Path.GetFileName(File_));
            return true;
        }
        catch (Exception e) { Plugin.L.LogWarning("Looks file not read, the old looks stay: " + e.Message); return false; }
    }
}
