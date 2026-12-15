using System;
using CareerMode.Core;
using HarmonyLib;
using SFS.Parts.Modules;

namespace CareerMode.Patches
{
    /// <summary>
    /// A part whose MathModule formula names a missing variable throws while it is created. The build menu creates
    /// every part variant up front, so one bad part (often from a custom asset pack) empties the whole menu.
    /// Log which part it is and carry on.
    /// </summary>
    [HarmonyPatch(typeof(MathModule), "RegisterAll")]
    internal static class MathModuleGuard
    {
        private static int logged;

        [HarmonyFinalizer]
        private static Exception Finalizer(MathModule __instance, Exception __exception)
        {
            if (__exception == null) return null;
            if (logged++ < 20)
                CareerLog.Warn("Ignored a broken MathModule on part '" + (__instance != null ? __instance.gameObject.name : "?") + "': " + __exception.GetType().Name + " " + __exception.Message);
            return null;
        }
    }
}
