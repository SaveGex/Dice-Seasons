using DiceKingdoms.Game;
using HarmonyLib;

namespace Seasons;

// Every producing building asks its type for a yield; the food part of it follows the season. The build menu and the
// dice show the same numbers, because they ask the same functions.
internal static class Yields
{
    static int _logged;
    public static void Scale(Island island, ref ResourceAmount result, bool fishing = false)
    {
        try
        {
            int before = result.food;
            if (before <= 0) return;
            bool snow = false;
            try { snow = island?.Skins?.Biome == DiceKingdoms.Interface.Biome.SNOW; } catch (System.Exception) { }
            result.food = Season.ScaleFood(before, fishing, snow);
            if (_logged < 40 && (result.food != before || fishing && Season.Current == SeasonKind.Winter)) { _logged++; Plugin.L.LogInfo($"Food {before} -> {result.food}{(fishing ? " (fishing)" : "")}{(snow ? " (snow island)" : "")} ({Season.Current}, turn {Season.Turn})."); }
        }
        catch (System.Exception e) { Plugin.Report("yield", e); }
    }
}

[HarmonyPatch(typeof(BuildingTypeProducerNature), nameof(BuildingTypeProducerNature.Yield))]
static class NatureYieldHook
{
    static void Postfix(BuildingTypeProducerNature __instance, Island island, ref ResourceAmount __result)
    {
        bool fishing = false;
        try { fishing = __instance != null && __instance.natureTile == NatureTile.FISH; } catch (System.Exception e) { Plugin.Report("fishing", e); }
        Yields.Scale(island, ref __result, fishing);
    }
}

[HarmonyPatch(typeof(BuildingTypeProducerFixed), nameof(BuildingTypeProducerFixed.Yield))]
static class FixedYieldHook { static void Postfix(Island island, ref ResourceAmount __result) => Yields.Scale(island, ref __result); }

[HarmonyPatch(typeof(BuildingTypeProducerAmplifier), nameof(BuildingTypeProducerAmplifier.Yield))]
static class AmplifierYieldHook { static void Postfix(Island island, ref ResourceAmount __result) => Yields.Scale(island, ref __result); }
