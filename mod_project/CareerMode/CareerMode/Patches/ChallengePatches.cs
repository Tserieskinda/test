using System.Collections.Generic;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Logs;
using SFS.Stats;
using SFS.UI;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// Integrates custom + repeatable Career Missions into SFS's native Missions UI,
    /// renames Hub "Challenges" labels/titles to "Missions", and pays verified rewards.
    /// </summary>
    internal static class ChallengePatches
    {
        private static void RenameChallengesTextToMissions(HubManager hub)
        {
            if (hub == null) return;
            if (!CareerSafe.IsCareerActive()) return;

            try
            {
                foreach (TextAdapter ta in hub.GetComponentsInChildren<TextAdapter>(true))
                {
                    if (ta == null || string.IsNullOrEmpty(ta.Text)) continue;
                    if (ta.Text.Contains("Challenges"))
                        ta.Text = ta.Text.Replace("Challenges", "Missions");
                    else if (ta.Text.Contains("CHALLENGES"))
                        ta.Text = ta.Text.Replace("CHALLENGES", "MISSIONS");
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(Challenge), nameof(Challenge.CollectChallenges))]
        private static class AppendAndDecorateCareerMissions
        {
            [HarmonyPostfix]
            private static void Postfix(ref List<Challenge> __result)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (__result == null) __result = new List<Challenge>();
                CareerChallenges.AppendCustomChallenges(__result);
            }
        }

        [HarmonyPatch(typeof(ChallengeRecorder), "CompleteStep")]
        private static class PayNonReturnMissionsInFlight
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                CareerChallenges.AwardNewlyCompletedChallenges();
            }
        }

        [HarmonyPatch(typeof(EndMissionMenu), "SaveLogsAndRewardFunds")]
        private static class PayReturnMissionsOnRecovery
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                CareerChallenges.AwardNewlyCompletedChallenges();
            }
        }

        [HarmonyPatch(typeof(HubManager), "Start")]
        private static class RenameHubChallengesButtonOnStart
        {
            [HarmonyPostfix]
            private static void Postfix(HubManager __instance)
            {
                if (!CareerSafe.IsCareerActive()) return;
                CareerChallenges.SyncRepeatableCompletionFlags();
                RenameChallengesTextToMissions(__instance);
            }
        }

        [HarmonyPatch(typeof(HubManager), "DrawChallenges")]
        private static class SyncMissionsAndRenameInHub
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                CareerChallenges.AwardNewlyCompletedChallenges();
            }

            [HarmonyPostfix]
            private static void Postfix(HubManager __instance)
            {
                if (!CareerSafe.IsCareerActive()) return;
                RenameChallengesTextToMissions(__instance);
            }
        }
    }
}
