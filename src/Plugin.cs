using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Core = DiceModders.ModCore.ModCore;

namespace Seasons;

[BepInPlugin(Id, "Dice Seasons", Number)]
[BepInDependency("DiceModders.ModCore")]
public sealed class Plugin : BasePlugin
{
    public const string Id = "dicekingdoms.seasons", Number = "0.4.0";
    internal static ManualLogSource L;
    internal static ConfigEntry<bool> TestCommands, DumpOnStart, Particles, SeasonalTrees, Mouse, Thaw, Roofs, Drifts, Villagers, AutoUpdate;
    static readonly HashSet<string> Reported = new();

    public override void Load()
    {
        L = Log;
        // Changes the food of every harvest, so ModCore makes sure that everybody in the lobby has the mod.
        var on = Core.Mods.Switch(Config, true, true, "Seasons: spring, summer, autumn and winter change how the islands look and how much food they give.");
        TestCommands = Config.Bind("Debug", "TestCommands", false, "Runs the lines written to BepInEx/cache/seasons/cmd.txt (season previews, screenshots, probes). For tuning and testing only.");
        DumpOnStart = Config.Bind("Debug", "DumpOnStart", false, "Writes what the scene is made of (palettes, lights, volumes, particles, texts) to BepInEx/cache/seasons when a match starts. For tuning.");
        Particles = Config.Bind("Looks", "WeatherParticles", true, "Falling snow, leaves and petals, and leaves on the ground that gusts and the mouse blow around. Off for simpler graphics (F6 in a match).");
        SeasonalTrees = Config.Bind("Looks", "SeasonalTrees", true, "Generated oaks and palms in place of the islands' trees: oaks blossom, turn yellow and red, shed their leaves and stand bare in winter. Snow islands keep their firs.");
        Mouse = Config.Bind("Looks", "MouseInTrees", true, "Trees shake and drop leaves, petals or snow when the mouse brushes through them; the mouse pushes fallen leaves.");
        Thaw = Config.Bind("Looks", "ThawSnowIslands", true, "Snow islands (Vikings) thaw to tundra in spring and summer and freeze again for winter.");
        Roofs = Config.Bind("Looks", "SlateRoofs", true, "Viking buildings lose the snow on their roofs outside winter: grey slate in spring, summer and autumn.");
        Drifts = Config.Bind("Looks", "Snowdrifts", true, "Snowdrifts pile up through the winter behind trees, rocks and houses; the mouse breaks them, new buildings clear them, spring melts them. Looks only.");
        Villagers = Config.Bind("Life", "Villagers", true, "While you build, villagers rake fallen leaves into heaps in autumn and shovel snow away from their cottages in winter; they tread paths in the snow and step out of the way of a fast cursor. Looks only.");
        AutoUpdate = Config.Bind("Updates", "AutoUpdate", true, "Looks for a newer version on GitHub when the game starts and puts it in place for the next start.");
        Fall.Particles = Particles.Value; Trees.Enabled = SeasonalTrees.Value; Trees.Mouse = Mouse.Value;
        if (!on.IsOn) { Log.LogInfo("Switched off in the config."); return; }

        var harmony = new Harmony(Id);
        int ok = 0, bad = 0;
        foreach (var type in new[] { typeof(NatureYieldHook), typeof(FixedYieldHook), typeof(AmplifierYieldHook), typeof(NatureVisualHook), typeof(UpdateTextHook) })
        {
            try { harmony.CreateClassProcessor(type).Patch(); ok++; }
            catch (Exception e) { bad++; Log.LogError(type.Name + " not installed: " + e); }
        }

        Core.Hotkeys.Add(Config, "WeatherParticles", "Falling snow and leaves on or off (simpler graphics)", "F6", () => Try("particles", () =>
        {
            Particles.Value = !Particles.Value;
            Fall.Particles = Particles.Value;
            if (!Particles.Value) Fall.KillAll();
            Log.LogInfo("Weather particles " + (Particles.Value ? "on" : "off"));
        }));
        Core.Hotkeys.Add(Config, "PreviewSeason", "Show the next season's looks (only the looks, the harvest stays)", "F8", () => Try("preview", Looks.PreviewNext));
        Core.Hotkeys.Add(Config, "Dump", "Write the scene dump again", "F7", () => Try("dump", Dump.Write));
        Core.Match.IslandsSpawned += () => Try("islands", Looks.OnIslands);
        Core.Match.Rejoined += () => Try("rejoin", Looks.OnIslands);
        Core.Match.Ended += () => Try("end", Looks.OnEnd);
        Core.Match.PhaseEntered += phase => Try("phase", () => Looks.OnPhase(phase));
        Core.Match.Reset += () => Try("reset", Looks.OnEnd);
        AddComponent<Driver>();
        Updater.Start(AutoUpdate.Value);
        Log.LogInfo($"Hooks installed: {ok}, failed: {bad}. {Season.Describe()}");
    }

    internal static void Try(string what, Action action)
    {
        try { action(); } catch (Exception e) { Report(what, e); }
    }

    internal static void Report(string what, Exception e)
    {
        if (Reported.Add(what + e.GetType().Name)) L.LogError(what + ": " + e);
    }
}
