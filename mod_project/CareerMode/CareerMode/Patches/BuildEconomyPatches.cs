using System;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Audio;
using SFS.Builds;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// 1) Displays each part's launch cost inside Build part descriptions / stats menus.
    /// 2) Checks available Career funds on launch and deducts the rocket's launch cost
    ///    (which SFS automatically restores if the player reverts to Launch / Build).
    /// </summary>
    internal static class BuildEconomyPatches
    {
        [HarmonyPatch(typeof(Part), nameof(Part.DrawPartStats),
            new Type[] { typeof(Part[]), typeof(StatsMenu), typeof(PartDrawSettings) })]
        private static class ShowPartCostInStats
        {
            [HarmonyPostfix]
            private static void Postfix(Part __instance, Part[] allParts, StatsMenu drawer, PartDrawSettings settings)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (__instance == null || drawer == null) return;
                if (!settings.build && !settings.showDescription) return;

                double unitCostK = CareerEconomy.GetPartCostK(__instance);
                string text;
                if (allParts != null && allParts.Length > 1)
                {
                    double totalCostK = CareerEconomy.GetRocketCostK(allParts);
                    text = "Cost: " + CareerEconomy.FormatFunds(unitCostK) + " (Selected: " + CareerEconomy.FormatFunds(totalCostK) + ")";
                }
                else
                {
                    text = "Cost: " + CareerEconomy.FormatFunds(unitCostK);
                }

                if (CareerState.main != null && !CareerState.main.HasPart(__instance))
                    text += "  [LOCKED - Research Required]";
                else if (!TreeInjector.IsPartPermanentlyUnlocked(__instance.name))
                {
                    if (CareerMissions.IsPartTemporarilyLoaned(__instance.name))
                        text += "  [MISSION LOAN]";
                    else if (CareerExperiments.IsPartTemporarilyLoaned(__instance.name))
                        text += "  [EXPERIMENT LOAN]";
                }

                drawer.DrawStat(-100, text, null);

                ScienceInstrumentSpec instSpec;
                if (CompositeScienceParts.TryGetById(__instance.name, out instSpec))
                {
                    drawer.DrawStat(-99, "Science Yield: " + instSpec.FormatBonusSummary(), null);
                }
            }
        }

        [HarmonyPatch]
        private static class ChargeLaunchCost
        {
            private const BindingFlags AllFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            [HarmonyTargetMethod]
            private static MethodBase TargetMethod()
            {
                MethodBase found = FindMethod(typeof(BuildManager), "<Launch>g__Launch_2")
                    ?? FindMethod(typeof(BuildManager), "Launch_2")
                    ?? FindMethod(typeof(BuildManager), "<Launch>g__Launch")
                    ?? AccessTools.Method(typeof(BuildManager), nameof(BuildManager.Launch));

                if (found != null)
                    CareerLog.Info("ChargeLaunchCost hooked " + found.DeclaringType.Name + "." + found.Name);
                else
                    CareerLog.Warn("ChargeLaunchCost could not find any Launch method on BuildManager.");

                return found;
            }

            private static MethodBase FindMethod(Type root, string prefixOrContains)
            {
                foreach (MethodInfo m in root.GetMethods(AllFlags))
                    if (m.Name.StartsWith(prefixOrContains, StringComparison.Ordinal) || m.Name.Contains(prefixOrContains))
                        return m;
                foreach (Type nested in root.GetNestedTypes(AllFlags))
                    foreach (MethodInfo m in nested.GetMethods(AllFlags))
                        if (m.Name.StartsWith(prefixOrContains, StringComparison.Ordinal) || m.Name.Contains(prefixOrContains))
                            return m;
                return null;
            }

            [HarmonyPrefix]
            private static bool Prefix()
            {
                if (!CareerSafe.IsCareerActive()) return true;
                if (BuildManager.main == null || BuildManager.main.buildGrid == null ||
                    BuildManager.main.buildGrid.activeGrid == null ||
                    BuildManager.main.buildGrid.activeGrid.partsHolder == null)
                    return true;

                if (CareerState.main == null || CareerState.main.state == null) return true;

                var parts = BuildManager.main.buildGrid.activeGrid.partsHolder.parts;
                if (parts == null || parts.Count == 0) return true;

                int maxParts;
                if (!VabManager.IsPartCountAllowed(parts.Count, out maxParts))
                {
                    MsgDrawer.main.Log(string.Format(
                        "VAB Tier {0} limit exceeded ({1}/{2} parts)! Upgrade VAB to launch.",
                        VabManager.GetCurrentLevel(), parts.Count, maxParts));
                    CareerAudio.PlayDeny();
                    return false;
                }

                // Close loaded-blueprint loophole: refuse launch if any locked part is on the craft,
                // and strip any stale pending science or pod ledger variables baked into imported blueprints.
                foreach (Part p in parts)
                {
                    if (p == null) continue;
                    ScienceSystem.StripPendingScience(p);
                    PodLedger.StripImportedPartState(p);

                    if (!CareerState.main.HasPart(p))
                    {
                        string pname = p.name;
                        try { pname = p.GetDisplayName(); } catch { }
                        MsgDrawer.main.Log("Cannot launch: '" + pname + "' is locked! Research it in Hub first.");
                        CareerAudio.PlayDeny();
                        return false;
                    }
                }

                double rocketCostK = CareerEconomy.GetRocketCostK(parts);
                if (rocketCostK > 0 && CareerState.main.state.funds + 0.001 < rocketCostK)
                {
                    MsgDrawer.main.Log("Insufficient funds! Launch costs " + CareerEconomy.FormatFunds(rocketCostK) +
                                       " (have " + CareerEconomy.FormatFunds(CareerState.main.state.funds) + ").");
                    CareerAudio.PlayDeny();
                    CareerSnapshotManager.NotifyLaunchCancelled();
                    return false;
                }

                // Capture pre-launch Career snapshot BEFORE deducting launch funds so Revert to Build always restores pre-launch state cleanly.
                CareerSnapshotManager.NotifyLaunchingFromBuild();

                if (rocketCostK > 0)
                {
                    CareerState.main.TryBuy(rocketCostK, null);
                    CareerAudio.PlaySuccess();
                    CareerLog.Info("Launched rocket: -" + CareerEconomy.FormatFunds(rocketCostK) +
                                   ", remaining funds=" + CareerEconomy.FormatFunds(CareerState.main.state.funds));
                }
                return true;
            }
        }
    }
}
