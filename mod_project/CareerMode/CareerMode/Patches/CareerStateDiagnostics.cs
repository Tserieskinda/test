using CareerMode.Core;
using HarmonyLib;
using SFS.Career;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// First hook, read-only: logs the career save whenever the game loads it.
    /// Confirms the mod is loaded in the right mode and shows what vanilla unlocked.
    /// </summary>
    [HarmonyPatch(typeof(CareerState), nameof(CareerState.SetState))]
    internal static class CareerStateDiagnostics
    {
        [HarmonyPostfix]
        private static void Postfix(WorldSave.CareerState state)
        {
            if (state == null) return;
            int parts = state.unlocked_Parts != null ? state.unlocked_Parts.Count : 0;
            int upgrades = state.unlocked_Upgrades != null ? state.unlocked_Upgrades.Count : 0;
            CareerLog.Info("Career state loaded: funds=" + state.funds +
                           ", parts=" + parts +
                           ", upgrades=" + upgrades);
        }
    }
}
