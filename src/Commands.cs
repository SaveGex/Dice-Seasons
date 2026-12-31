using System;
using System.IO;
using BepInEx;
using UnityEngine;

namespace Seasons;

// For testing without touching the game: lines written to BepInEx/cache/seasons/cmd.txt are run once and the file is
// removed. Only looks and pictures: nothing here can change the match.
//   shot NAME      picture of the game into BepInEx/cache/seasons/NAME.png
//   preview        the next season's looks (like F8)
//   season N [T]   looks of season N (0 spring .. 3 winter) at its turn T (0..2); "season off" goes back to the real one
//   islands        what each island is made of, into islands.txt
//   litter keep|seasons  fallen leaves stay where they lie (to test the mouse), or follow the seasons again
//   palms on|off   palms on every green island, to look at them without a desert civilization
//   people         every animated or skinned thing in the scene, into people.txt
//   dump           scene dump (like F7)
internal static class Commands
{
    static readonly string Dir = Path.Combine(Paths.CachePath, "seasons");
    static readonly string File_ = Path.Combine(Dir, "cmd.txt");

    public static void Poll()
    {
        if (!Plugin.TestCommands.Value || !File.Exists(File_)) return;
        string[] lines;
        try { lines = File.ReadAllLines(File_); File.Delete(File_); } catch (Exception) { return; }
        foreach (var raw in lines)
        {
            var parts = raw.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            string arg = parts.Length > 1 ? parts[1].Trim() : "";
            Plugin.L.LogInfo("Test command: " + raw.Trim());
            switch (parts[0])
            {
                case "shot":
                    Directory.CreateDirectory(Dir);
                    ScreenCapture.CaptureScreenshot(Path.Combine(Dir, (arg.Length > 0 ? arg : "shot") + ".png"));
                    break;
                case "preview": Looks.PreviewNext(); break;
                case "season":
                {
                    var a = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (a.Length == 0 || a[0] == "off") Looks.Preview(null);
                    else Looks.Preview((SeasonKind)(int.Parse(a[0]) % 4), a.Length > 1 ? int.Parse(a[1]) : 1);
                    break;
                }
                case "people": Probe.People(); break;
                case "emission": Probe.Emission(); break;
                case "particles": Fall.Particles = arg != "off"; if (!Fall.Particles) Fall.KillAll(); break;
                case "fps":
                    Plugin.L.LogInfo($"FPS {Driver.Frames / Math.Max(Driver.Seconds, 0.001f):0.0} (worst frame {Driver.Worst * 1000f:0} ms, {Driver.Frames} frames), trees {Trees.Count}, flying {Fall.Alive}, lying {Litter.Total}, touched {Trees.Touches}, kicked {Trees.Kicked}, game turn {Season.Turn}, shown turn {Looks.VisualTurn}, phase {DiceModders.ModCore.ModCore.Match.Phase}");
                    Driver.Frames = 0; Driver.Seconds = 0; Driver.Worst = 0;
                    break;
                case "litter": Litter.Keep = arg == "keep"; Plugin.L.LogInfo("Fallen leaves " + (Litter.Keep ? "stay (test)" : "follow the seasons")); break;
                case "vikings": Probe.Showcase(arg != "off"); break;
                case "palms": Trees.ForcePalms = arg == "on"; Trees.Clear(); break;
                case "dump": Dump.Write(); break;
                case "islands": Probe.Islands(); break;
            }
        }
    }
}
