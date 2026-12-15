using System;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// Initializes new Career saves with StartingFundsK from career_tech_tree.json and fixes
    /// Units.ToFundsString to format sub-1k$ part/refund amounts cleanly (e.g. $400, $12,500).
    /// </summary>
    internal static class CareerInitPatches
    {
        [HarmonyPatch(typeof(CareerState), nameof(CareerState.SetState))]
        private static class InitCareerFundsOnLoad
        {
            [HarmonyPostfix]
            private static void Postfix(WorldSave.CareerState state)
            {
                try { CareerEconomy.EnsureInitialized(); }
                catch (Exception e) { CareerLog.Warn("InitCareerFundsOnLoad warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(HubManager), "Start")]
        private static class InitCareerFundsInHub
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try { CareerEconomy.EnsureInitialized(); }
                catch (Exception e) { CareerLog.Warn("InitCareerFundsInHub warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(Units), nameof(Units.ToFundsString))]
        private static class CleanFundsFormatting
        {
            [HarmonyPrefix]
            private static bool Prefix(double a, ref string __result)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return true;
                    __result = CareerEconomy.FormatFunds(a);
                    return false;
                }
                catch { return true; }
            }
        }
    }
}
