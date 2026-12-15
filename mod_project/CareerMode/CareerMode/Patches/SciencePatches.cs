using System;
using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Parts;
using SFS.Stats;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// Ensures pending science is destroyed whenever a command module is destroyed or
    /// a craft splits/merges and loses its probe or capsule control.
    /// </summary>
    internal static class SciencePatches
    {
        [HarmonyPatch(typeof(Part), nameof(Part.DestroyPart))]
        private static class DestroyScienceWhenCommandDestroyed
        {
            [HarmonyPrefix]
            private static void Prefix(Part __instance)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    if (CareerSnapshotManager.IsRevertOrLoadInProgress ||
                        CareerSnapshotManager.IsApplyingSnapshot ||
                        CareerSnapshotManager.IsInPostRevertGracePeriod())
                        return;
                    if (RecoveryPatches.IsProtectedRecoveryPart(__instance))
                        return;
                    if (PlayerController.main != null)
                        ScienceSystem.OnPartDestroying(__instance);
                    PodLedger.StripImportedPartState(__instance);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(StatsRecorder), nameof(StatsRecorder.OnSplit))]
        private static class ValidateScienceOnSplit
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                ScienceSystem.ValidateAllRocketsControl();
                PodLedger.EnsureAllPodsInitialized();
                PendingScienceWindow.RefreshNow();
            }
        }

        [HarmonyPatch(typeof(StatsRecorder), nameof(StatsRecorder.OnMerge))]
        private static class ValidateScienceOnMerge
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                ScienceSystem.ValidateAllRocketsControl();
                PodLedger.EnsureAllPodsInitialized();
                PendingScienceWindow.RefreshNow();
            }
        }
    }
}
