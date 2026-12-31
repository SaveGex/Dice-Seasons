using System;
using Core = DiceModders.ModCore.ModCore;

namespace Seasons;

internal enum SeasonKind { Spring, Summer, Autumn, Winter }

// The season follows the game's own turn counter, so every player in the lobby has the same one without any messages.
// Nothing here may depend on a local setting: the food changes must be the same on every computer.
internal static class Season
{
    public const int TurnsPerSeason = 3;

    // Food of every producing building, in percent. Most buildings give 1 or 2, so the rounding decides a lot: summer
    // rounds half up (2 -> 3, 1 stays 1), autumn rounds up (1 -> 2: the harvest always grows), winter rounds down
    // (1 -> 0, 3 -> 1: fields rest). Fishing boats keep their catch in winter: the sea does not freeze.
    // Snow islands (Vikings) are used to the cold: no winter loss, but less from summer and autumn. Over a year both
    // come to the same food.
    static readonly int[] FoodPercent = { 100, 125, 150, 50 };
    static readonly int[] SnowFoodPercent = { 100, 100, 125, 100 };

    public static int Turn => Math.Max(1, Core.Match.Turn);

    public static SeasonKind Of(int turn) => (SeasonKind)(((Math.Max(1, turn) - 1) / TurnsPerSeason) % 4);

    public static SeasonKind Current => Of(Turn);

    public static int TurnsLeft(int turn) => TurnsPerSeason - (Math.Max(1, turn) - 1) % TurnsPerSeason;

    public static int TurnIndex(int turn) => (Math.Max(1, turn) - 1) % TurnsPerSeason;

    public static int Food(SeasonKind s, bool snow = false) => (snow ? SnowFoodPercent : FoodPercent)[(int)s];

    // The biome comes from the players' synced skins, so every computer gets the same numbers.
    public static int ScaleFood(int food, bool fishing, bool snow)
    {
        if (food <= 0) return food;
        int percent = Food(Current, snow);
        if (percent == 100) return food;
        if (percent < 100) return fishing ? food : food * percent / 100;
        return percent >= 150 ? (food * percent + 99) / 100 : (food * percent + 50) / 100;
    }

    public static bool LocalSnow()
    {
        try { return DiceKingdoms.Game.Player.LocalPlayer?.Skins?.Biome == DiceKingdoms.Interface.Biome.SNOW; }
        catch (Exception) { return false; }
    }

    public static string Describe() =>
        $"Seasons last {TurnsPerSeason} turns; food: spring {FoodPercent[0]}%, summer {FoodPercent[1]}%, autumn {FoodPercent[2]}%, winter {FoodPercent[3]}% (fishing boats keep theirs); snow islands {string.Join("/", SnowFoodPercent)}%.";

    public static string Name(SeasonKind s, bool uk) => s switch
    {
        SeasonKind.Spring => uk ? "Весна" : "Spring",
        SeasonKind.Summer => uk ? "Літо" : "Summer",
        SeasonKind.Autumn => uk ? "Осінь" : "Autumn",
        _ => uk ? "Зима" : "Winter",
    };

    public static string Label(int turn, bool snow)
    {
        bool uk = (Core.Texts.Language ?? "").StartsWith("uk", StringComparison.OrdinalIgnoreCase);
        var s = Of(turn);
        int food = Food(s, snow) - 100, left = TurnsLeft(turn);
        string foodText = food == 0 ? "" : (uk ? $"  їжа {food:+0;-0}%" : $"  food {food:+0;-0}%");
        string leftText = uk ? $"  (ще {left} {Plural(left)})" : $"  ({left} turn{(left == 1 ? "" : "s")} left)";
        return Name(s, uk) + foodText + leftText;
    }

    static string Plural(int n) => (n % 10 == 1 && n % 100 != 11) ? "хід" : (n % 10 is >= 2 and <= 4 && (n % 100 < 12 || n % 100 > 14)) ? "ходи" : "ходів";
}
