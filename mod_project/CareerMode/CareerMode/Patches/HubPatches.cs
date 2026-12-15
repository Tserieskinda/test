using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Translations;

namespace CareerMode.Patches
{
    /// <summary>
    /// Allows entering VAB anytime in Career Mode, guards null 1.7 Hub research UI references,
    /// and routes HubManager.OpenResearch to our custom ResearchWindow.
    /// </summary>
    [HarmonyPatch(typeof(HubManager), nameof(HubManager.EnterBuild))]
    internal static class EnterBuildAlways
    {
        [HarmonyPrefix]
        private static bool Prefix(HubManager __instance)
        {
            if (!CareerSafe.IsCareerActive()) return true;
            CareerSafe.SaveCareerPersistentState("EnterBuild", recordSnapshot: true, markHubOrBuildAuthoritative: true);
            Base.sceneLoader.LoadBuildScene(askBuildNew: true);
            return false;
        }
    }

    [HarmonyPatch(typeof(HubManager), nameof(HubManager.OpenResearch))]
    internal static class OpenResearchCustom
    {
        [HarmonyPrefix]
        private static bool Prefix()
        {
            if (!CareerSafe.IsCareerActive()) return true;
            ResearchWindow.Open();
            return false;
        }
    }

    [HarmonyPatch(typeof(HubManager), nameof(HubManager.CloseResearch))]
    internal static class CloseResearchAlways
    {
        [HarmonyPrefix]
        private static bool Prefix(HubManager __instance)
        {
            if (!CareerSafe.IsCareerActive()) return true;
            ResearchWindow.Close();
            if (__instance.researchTab != null) __instance.researchTab.Close();
            return false;
        }
    }

    [HarmonyPatch(typeof(HubManager), nameof(HubManager.UpdateCareerProgressText))]
    internal static class ProgressText
    {
        [HarmonyPrefix]
        private static bool Prefix(HubManager __instance)
        {
            if (!CareerSafe.IsCareerActive()) return true;
            if (!TreeInjector.Built) return true;
            if (__instance.tree_Research == null || __instance.researchButtonText == null)
                return false;

            var progress = TT_Creator.GetProgress(__instance.tree_Research);
            int rootValue = TreeInjector.Packs[TreeInjector.RootCode].Value;
            __instance.researchButtonText.Text = Loc.main.Research_And_Development
                .Inject((progress.countComplete - rootValue).ToString(), "complete")
                .Inject((progress.countTotal - rootValue).ToString(), "total");
            return false;
        }
    }
}
