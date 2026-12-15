using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.World;
using SFS.WorldBase;

namespace CareerMode.Patches
{
    /// <summary>
    /// Guards WorldBaseManager, WorldReference, and HubManager against accidental
    /// Career -> Sandbox (mode 1 -> mode 0) downgrades across load, playtime updates,
    /// settings saves, and ExitWorld, and automatically recovers affected Career worlds.
    /// </summary>
    internal static class WorldIntegrityPatches
    {
        private static bool IsSafeMethod(MethodInfo m)
        {
            if (m == null || m.IsAbstract || m.IsGenericMethod || m.ContainsGenericParameters || m.IsSpecialName)
                return false;
            try
            {
                if (m.ReturnType != null && (m.ReturnType.IsByRef || m.ReturnType.IsPointer))
                    return false;
                foreach (ParameterInfo p in m.GetParameters())
                {
                    if (p.ParameterType.IsByRef || p.ParameterType.IsPointer)
                        return false;
                }
            }
            catch
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch]
        private static class GuardWorldBaseManager
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                Type wbm = typeof(WorldBaseManager);
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(wbm))
                {
                    if (!IsSafeMethod(m)) continue;
                    string n = m.Name;
                    if (n == "EnterWorld" || n == "ExitWorld" ||
                        n.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("Playtime", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(WorldBaseManager __instance, MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (__instance == null || __originalMethod == null) return;
                    string n = __originalMethod.Name;

                    if (n == "EnterWorld")
                    {
                        if (__args != null)
                        {
                            foreach (object arg in __args)
                            {
                                if (arg == null) continue;
                                if (CareerSafe.TryGetWorldFolderFromReference(arg, out string f, out _) &&
                                    CareerSafe.HasCareerMarkersOnDisk(f))
                                {
                                    CareerSafe.MarkPendingCareerFolder(f);
                                    break;
                                }
                            }
                        }
                        return;
                    }

                    if (n == "ExitWorld")
                    {
                        if (CareerSafe.IsCareerActive())
                        {
                            CareerSnapshotManager.FlushMutableBuffers();
                            CareerSafe.SaveCareerPersistentState("ExitWorld", recordSnapshot: true, markHubOrBuildAuthoritative: false);
                        }
                        CareerSafe.ProtectWorldSettingsBeforeSave(__instance.settings);
                        return;
                    }

                    if (__instance.settings != null)
                        CareerSafe.ProtectWorldSettingsBeforeSave(__instance.settings);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardWorldBaseManager.Prefix warning: " + e.Message);
                }
            }

            [HarmonyPostfix]
            private static void Postfix(WorldBaseManager __instance, MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (__instance == null || __originalMethod == null) return;
                    string n = __originalMethod.Name;

                    if (n == "EnterWorld")
                    {
                        string folderHint = null;
                        if (__args != null)
                        {
                            foreach (object arg in __args)
                            {
                                if (arg == null) continue;
                                if (CareerSafe.TryGetWorldFolderFromReference(arg, out string f, out _) && !string.IsNullOrEmpty(f))
                                {
                                    folderHint = f;
                                    break;
                                }
                            }
                        }

                        CareerSafe.TryHealCareerWorldIfNeeded(
                            __instance,
                            allowOutsideWorldFlag: true,
                            explicitFolderHint: folderHint);
                        return;
                    }

                    if (n == "ExitWorld")
                    {
                        CareerSafe.ProtectWorldSettingsBeforeSave(__instance.settings);
                        CareerSafe.ResetSessionState();
                        return;
                    }

                    if (CareerSafe.IsInsideWorld())
                        CareerSafe.TryHealCareerWorldIfNeeded(__instance);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardWorldBaseManager.Postfix warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch]
        private static class GuardWorldReferenceSettingsSave
        {
            [HarmonyPrepare]
            private static bool Prepare()
            {
                foreach (MethodBase _ in TargetMethods())
                    return true;
                return false;
            }

            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                Type wrType = AccessTools.TypeByName("SFS.WorldBase.WorldReference");
                if (wrType == null) yield break;

                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(wrType))
                {
                    if (!IsSafeMethod(m)) continue;
                    if (m.Name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        (m.Name.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         m.Name.IndexOf("Write", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(object __instance, object[] __args)
            {
                try
                {
                    if (__instance == null) return;
                    CareerSafe.TryGetWorldFolderFromReference(__instance, out string folder, out _);
                    if (__args != null)
                    {
                        foreach (object arg in __args)
                        {
                            if (arg is WorldSettings ws)
                                CareerSafe.ProtectWorldSettingsBeforeSave(ws, folder);
                        }
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardWorldReferenceSettingsSave.Prefix warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch]
        private static class GuardWorldReferenceSettingsLoad
        {
            [HarmonyPrepare]
            private static bool Prepare()
            {
                foreach (MethodBase _ in TargetMethods())
                    return true;
                return false;
            }

            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                Type wrType = AccessTools.TypeByName("SFS.WorldBase.WorldReference");
                if (wrType == null) yield break;

                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(wrType))
                {
                    if (!IsSafeMethod(m)) continue;
                    if (m.Name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        m.ReturnType == typeof(WorldSettings))
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPostfix]
            private static void Postfix(object __instance, WorldSettings __result)
            {
                try
                {
                    if (__instance == null || __result == null) return;
                    if (!CareerSafe.TryGetWorldFolderFromReference(__instance, out string folder, out string worldName) ||
                        string.IsNullOrEmpty(folder))
                        return;

                    CareerSafe.TryHealWorldSettingsObjectForFolder(__result, folder, worldName);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardWorldReferenceSettingsLoad.Postfix warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(HubManager), "Start")]
        [HarmonyPriority(Priority.First)]
        private static class HealCareerOnHubStart
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    CareerSafe.TryHealCareerWorldIfNeeded(Base.worldBase);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("HealCareerOnHubStart warning: " + e.Message);
                }
            }
        }
    }
}
