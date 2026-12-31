using System;
using System.IO;
using BepInEx;
using UnityEngine;

namespace Seasons;

// For testing without touching the game: lines written to BepInEx/cache/seasons/cmd.txt are run once and the file is
// removed. Only looks and pictures, with one exception for test matches: "press" clicks a button of the game's interface
// (to move a test match on to its next turns), just as a player would.
//   shot NAME      picture of the game into BepInEx/cache/seasons/NAME.png
//   preview        the next season's looks (like F8)
//   season N [T]   looks of season N (0 spring .. 3 winter) at its turn T (0..2); "season off" goes back to the real one
//   islands        what each island is made of, into islands.txt
//   litter keep|seasons  fallen leaves stay where they lie (to test the mouse), or follow the seasons again
//   palms on|off   palms on every green island, to look at them without a desert civilization
//   people         every animated or skinned thing in the scene, into people.txt
//   dump           scene dump (like F7)
//   buttons        the clickable buttons of the interface and their labels
//   press TEXT     click the first button whose label or name contains TEXT (e.g. "press Ready")
internal static class Commands
{
    static Vector3 _firAt;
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
                    Plugin.L.LogInfo($"FPS {Driver.Frames / Math.Max(Driver.Seconds, 0.001f):0.0} (worst frame {Driver.Worst * 1000f:0} ms, {Driver.Frames} frames), trees {Trees.Count}, flying {Fall.Alive}, lying {Litter.Total}, drifts {Drifts.Count}, broken {Drifts.Broken}, villagers {Villagers.Count} raked {Villagers.Raked} shovelled {Villagers.Shovelled}, touched {Trees.Touches}, kicked {Trees.Kicked}, twister {(Gale.On ? "on at " + string.Join("/", Gale.Twisters.ConvertAll(x => $"{x.At.x:0.0},{x.At.z:0.0} r{x.Radius:0.0}")) : "off")} focus {View.Focus.x:0.0},{View.Focus.z:0.0} ({(Gale.On ? Trees.Nearest(Gale.Twisters[0].At) : "")}) seen {Gale.Seen} lifted {Gale.Lifted} shaken {Gale.Shaken} felled {Trees.Broken} bent {Trees.BentNow}, game turn {Season.Turn}, shown turn {Looks.VisualTurn}, phase {DiceModders.ModCore.ModCore.Match.Phase}; ms per frame: {Driver.Report()}");
                    Driver.Frames = 0; Driver.Seconds = 0; Driver.Worst = 0; Array.Clear(Driver.Spent, 0, Driver.Spent.Length);
                    break;
                case "litter": Litter.Keep = arg == "keep"; Plugin.L.LogInfo("Fallen leaves " + (Litter.Keep ? "stay (test)" : "follow the seasons")); break;
                case "drifts": Drifts.Show(arg != "hide"); break;
                case "villagers": Villagers.Report(); break;
                case "buttons":
                case "press":
                {
                    // buttons: list the clickable buttons with their labels; press TEXT: click the first one whose label contains TEXT.
                    foreach (var b in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Button>())
                    {
                        if (b == null || !b.isActiveAndEnabled || !b.interactable) continue;
                        var label = b.GetComponentInChildren<TMPro.TMP_Text>();
                        string text = label != null ? label.text : "";
                        if (parts[0] == "buttons") { Plugin.L.LogInfo($"Button '{b.name}' label '{text}' at {Looks.Path(b.transform)}"); continue; }
                        if ((text ?? "").IndexOf(arg, StringComparison.OrdinalIgnoreCase) < 0 && b.name.IndexOf(arg, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        b.onClick.Invoke();
                        Plugin.L.LogInfo($"Pressed '{b.name}' ('{text}').");
                        break;
                    }
                    break;
                }
                case "shake": Trees.TestShake(_firAt, 1.2f); break;
                case "wind":
                {
                    // wind: the wind the trees sway and the leaves fall in at the view (from Dice Weather's, if it is there).
                    bool linked = WeatherLink.WindAt(View.Focus, out _, out _);
                    var wv = Wind.At(View.Focus, Time.time);
                    Plugin.L.LogInfo($"Seasons wind at the view {View.Focus}: ({wv.x:0.00}, {wv.z:0.00}) gust {Wind.Gust(View.Focus, Time.time):0.00}, from Dice Weather {linked}");
                    break;
                }
                case "look":
                {
                    // look snow [radius] | look X Z [radius]: fly the game's camera there.
                    var a = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    Vector3 at; float radius;
                    if (a.Length > 0 && a[0] == "snow") { if (!Drifts.Deepest(out at)) break; radius = a.Length > 1 ? float.Parse(a[1], inv) : 2.5f; }
                    else if (a.Length > 0 && a[0] == "villager") { if (!Villagers.Some(out at)) break; radius = a.Length > 1 ? float.Parse(a[1], inv) : 2.5f; }
                    else if (a.Length > 0 && a[0] == "oak") { if (!Trees.SomeOak(out at)) break; radius = a.Length > 1 ? float.Parse(a[1], inv) : 2.5f; }
                    else if (a.Length > 0 && a[0] == "fir") { if (!Trees.SomeFir(out at)) break; _firAt = at; radius = a.Length > 1 ? float.Parse(a[1], inv) : 2.5f; }
                    // The game's camera breaks below about this (its pitch curve has nothing for lower heights).
                    else { at = new Vector3(float.Parse(a[0], inv), 0f, float.Parse(a[1], inv)); radius = a.Length > 2 ? float.Parse(a[2], inv) : 3f; }
                    radius = Math.Max(radius, 2f);
                    var cm = UnityEngine.Object.FindObjectOfType<DiceKingdoms.Interface.CameraMovement>();
                    if (cm == null) { Plugin.L.LogInfo("No camera movement found."); break; }
                    var f = new DiceKingdoms.Interface.CameraMovement.Focus(new Unity.Mathematics.float2(at.x, at.z), radius, Time.time + 0.6f, true);
                    cm.focus = new Il2CppSystem.Nullable<DiceKingdoms.Interface.CameraMovement.Focus>(f);
                    Plugin.L.LogInfo($"Camera to ({at.x:0.00}, {at.z:0.00}), radius {radius}.");
                    break;
                }
                case "plough": Drifts.TestPlough(View.Focus, arg.Length > 0 ? float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) : 6f); break;
                case "vikings": Probe.Showcase(arg != "off"); break;
                case "palms": Trees.ForcePalms = arg == "on"; Trees.Clear(); break;
                case "dump": Dump.Write(); break;
                case "islands": Probe.Islands(); break;
                case "tornado": Probe.Tornado(arg != "off", arg == "fir"); break;
                case "vikingput": Probe.VikingPut(); break;
            }
        }
    }
}
