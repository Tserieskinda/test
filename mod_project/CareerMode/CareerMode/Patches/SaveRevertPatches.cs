using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Builds;
using SFS.Career;
using SFS.World;
using UnityEngine.SceneManagement;

namespace CareerMode.Patches
{
    /// <summary>
    /// Ensures runtime caches, UI overlays, pod timers, Funds, Tech, Science,
    /// Missions, Experiments, VAB tiers, and Repeatable Challenges stay strictly
    /// synchronized across Revert 30 Seconds, Revert 3 Minutes, Revert 30 Minutes,
    /// Revert to Launch, Revert to Build, Quicksaves, Quickloads, and Persistent saves.
    /// </summary>
    internal static class SaveRevertPatches
    {
        private static bool initialized;

        public static void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;
            CareerSnapshotManager.OnPostSnapshotApplied += OnPostSnapshotAppliedHandler;
        }

        private static void OnPostSnapshotAppliedHandler()
        {
            OnWorldOrSaveSynced(refreshPickGrid: true);
        }

        public static void OnWorldOrSaveSynced(bool refreshPickGrid = false)
        {
            if (!CareerSafe.IsCareerActive()) return;

            CareerEconomy.EnsureInitialized();
            CareerMissions.ClearRuntimeState();
            CareerExperiments.ClearRuntimeState();
            PodLedger.ClearRuntimeState();
            CareerChallenges.SyncRepeatableCompletionFlags();
            PodLedger.EnsureAllPodsInitialized();
            ScienceSystem.ValidateAllRocketsControl();

            try { PendingScienceWindow.CancelTransferModeExternal(); } catch { }
            try { PendingScienceWindow.ClosePodInspector(); } catch { }
            try { VabUpgradeWindow.Close(); } catch { }
            try
            {
                if (!RecoveryPatches.IsUnpaidRecoveryMenuOpen())
                    RecoveryPatches.ResetForScene();
            }
            catch { }

            if (refreshPickGrid)
            {
                try { BuildCategoryPatches.RefreshPickGridIfReady(); } catch { }
            }

            try { HubButton.Refresh(); } catch { }
            try { BuildHud.RefreshNow(); } catch { }
            try { VabUpgradeWindow.Refresh(); } catch { }
            try { PendingScienceWindow.RefreshNow(); } catch { }
            try { if (MissionsWindow.IsOpen) MissionsWindow.RefreshAll(); } catch { }
            try { if (ExperimentsWindow.IsOpen) ExperimentsWindow.RefreshAll(); } catch { }
            try { if (ResearchWindow.IsOpen) ResearchWindow.RefreshAll(); } catch { }
        }

        private static string ExtractEffectiveActionName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return "";
            int gIdx = rawName.IndexOf(">g__", StringComparison.Ordinal);
            if (gIdx >= 0)
            {
                string after = rawName.Substring(gIdx + 4);
                int pipe = after.IndexOf('|');
                return pipe >= 0 ? after.Substring(0, pipe) : after;
            }
            return rawName;
        }

        private static bool IsUiOrQueryMethodName(string rawName)
        {
            string eff = ExtractEffectiveActionName(rawName);
            if (string.IsNullOrEmpty(eff)) return true;
            if (eff == "MoveNext" || eff == "SetStateMachine") return true;

            string[] uiPrefixes =
            {
                "Open", "Close", "Show", "Hide", "Draw", "Render",
                "Can", "Has", "Get", "Is", "TryGet", "Delete", "Remove", "Rename", "Exists", "Check"
            };
            foreach (string p in uiPrefixes)
            {
                if (eff.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsSaveMethodName(string rawName)
        {
            string eff = ExtractEffectiveActionName(rawName);
            if (string.IsNullOrEmpty(eff)) return false;
            if (IsUiOrQueryMethodName(eff)) return false;

            return eff.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("Quicksave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("QuickSave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("CreateRevert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("UpdatePersistent", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsLoadOrRevertMethodName(string rawName)
        {
            string eff = ExtractEffectiveActionName(rawName);
            if (string.IsNullOrEmpty(eff)) return false;
            if (IsUiOrQueryMethodName(eff)) return false;
            if (IsSaveMethodName(eff)) return false;

            if (eff.StartsWith("Set", StringComparison.OrdinalIgnoreCase) ||
                eff.StartsWith("Add", StringComparison.OrdinalIgnoreCase) ||
                eff.StartsWith("Update", StringComparison.OrdinalIgnoreCase) ||
                eff.StartsWith("Create", StringComparison.OrdinalIgnoreCase))
                return false;

            return eff.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadPersistent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadWorld", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadSave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadGame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadQuicksave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("Quickload", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("QuickLoad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("TryLoadRevert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   eff.IndexOf("LoadRevert", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static CareerLoadKind ClassifyMethod(string methodName, bool isSavingCache, object[] args = null)
        {
            string eff = ExtractEffectiveActionName(methodName);
            if (string.IsNullOrEmpty(eff) || IsSaveMethodName(eff))
                return CareerLoadKind.None;

            if (eff.IndexOf("RevertToLaunch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("RevertLaunch", StringComparison.OrdinalIgnoreCase) >= 0)
                return isSavingCache && eff.IndexOf("Load", StringComparison.OrdinalIgnoreCase) < 0
                    ? CareerLoadKind.None
                    : CareerLoadKind.RevertLaunch;

            if (eff.IndexOf("RevertToBuild", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("RevertBuild", StringComparison.OrdinalIgnoreCase) >= 0)
                return CareerLoadKind.RevertBuild;

            if (eff.IndexOf("30", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (eff.IndexOf("Min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    eff.IndexOf("30m", StringComparison.OrdinalIgnoreCase) >= 0)
                    return CareerLoadKind.Revert30m;
                return CareerLoadKind.Revert30s;
            }

            if (eff.IndexOf("3Min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("3_Min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("3m", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("ThreeMin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("Three_Min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("180", StringComparison.OrdinalIgnoreCase) >= 0)
                return CareerLoadKind.Revert3m;

            if (eff.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) >= 0 && args != null)
            {
                foreach (object a in args)
                {
                    if (a == null) continue;
                    if (a is double d)
                    {
                        if (Math.Abs(d - 180.0) <= 5.0) return CareerLoadKind.Revert3m;
                        if (Math.Abs(d - 1800.0) <= 10.0) return CareerLoadKind.Revert30m;
                        if (Math.Abs(d - 30.0) <= 5.0) return CareerLoadKind.Revert30s;
                    }
                    else if (a is float f)
                    {
                        if (Math.Abs(f - 180f) <= 5f) return CareerLoadKind.Revert3m;
                        if (Math.Abs(f - 1800f) <= 10f) return CareerLoadKind.Revert30m;
                        if (Math.Abs(f - 30f) <= 5f) return CareerLoadKind.Revert30s;
                    }
                    else if (a is int iv)
                    {
                        if (Math.Abs(iv - 180) <= 5) return CareerLoadKind.Revert3m;
                        if (Math.Abs(iv - 1800) <= 10) return CareerLoadKind.Revert30m;
                        if (Math.Abs(iv - 30) <= 5) return CareerLoadKind.Revert30s;
                    }

                    string text = ExtractStringHint(a);
                    if (string.IsNullOrEmpty(text)) continue;

                    if (text.IndexOf("launch", StringComparison.OrdinalIgnoreCase) >= 0)
                        return CareerLoadKind.RevertLaunch;
                    if (text.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0)
                        return CareerLoadKind.RevertBuild;
                    if (text.IndexOf("30min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("30_min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("30m", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("1800", StringComparison.OrdinalIgnoreCase) >= 0)
                        return CareerLoadKind.Revert30m;
                    if (text.IndexOf("3min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("3_min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("3m", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("180", StringComparison.OrdinalIgnoreCase) >= 0)
                        return CareerLoadKind.Revert3m;
                    if (text.IndexOf("30sec", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("30_sec", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("30s", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("30", StringComparison.OrdinalIgnoreCase) >= 0)
                        return CareerLoadKind.Revert30s;
                }
            }

            if (eff.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) >= 0)
                return isSavingCache ? CareerLoadKind.None : CareerLoadKind.Revert30s;

            if (eff.IndexOf("Load", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("Quickload", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eff.IndexOf("QuickLoad", StringComparison.OrdinalIgnoreCase) >= 0)
                return CareerLoadKind.LoadSave;

            return CareerLoadKind.None;
        }

        private static string ExtractStringHint(object arg)
        {
            if (arg == null) return null;
            if (arg is string s) return s;
            if (arg is Enum) return arg.ToString();
            Type t = arg.GetType();
            if (t.Name.IndexOf("Path", StringComparison.OrdinalIgnoreCase) >= 0)
                return arg.ToString();
            return null;
        }

        private static void ExtractSlotTagAndKey(string methodName, object[] args, out string slotTag, out string slotKey)
        {
            slotTag = null;
            slotKey = null;

            string eff = ExtractEffectiveActionName(methodName);
            bool isRevert = !string.IsNullOrEmpty(eff) && eff.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isQuickByName = !string.IsNullOrEmpty(eff) && eff.IndexOf("Quick", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isPersistentByName = !string.IsNullOrEmpty(eff) && eff.IndexOf("Persistent", StringComparison.OrdinalIgnoreCase) >= 0;

            string rawSlot = null;
            bool isQuickByPath = false;
            bool isPersistentByPath = false;

            if (args != null)
            {
                foreach (object a in args)
                {
                    if (a == null) continue;
                    string candidate = ExtractStringHint(a);
                    if (string.IsNullOrEmpty(candidate)) continue;

                    if (candidate.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isRevert = true;
                        break;
                    }
                    if (candidate.IndexOf("Quicksave", StringComparison.OrdinalIgnoreCase) >= 0)
                        isQuickByPath = true;
                    if (string.Equals(CareerSnapshotManager.NormalizeSlotKey(candidate), "persistent", StringComparison.OrdinalIgnoreCase))
                        isPersistentByPath = true;

                    if (string.IsNullOrEmpty(rawSlot))
                        rawSlot = candidate;
                }
            }

            if (isRevert)
                return;

            if (isQuickByName || isQuickByPath)
            {
                string normalized = !string.IsNullOrEmpty(rawSlot)
                    ? CareerSnapshotManager.NormalizeSlotKey(rawSlot)
                    : "quicksave";
                slotKey = normalized;
                slotTag = "quicksave:" + normalized;
                return;
            }

            if (isPersistentByName || isPersistentByPath)
            {
                slotKey = "persistent";
                slotTag = "persistent";
                return;
            }

            if (!string.IsNullOrEmpty(rawSlot))
            {
                string normalized = CareerSnapshotManager.NormalizeSlotKey(rawSlot);
                if (!string.IsNullOrEmpty(normalized))
                {
                    slotKey = normalized;
                    slotTag = string.Equals(normalized, "persistent", StringComparison.OrdinalIgnoreCase)
                        ? "persistent"
                        : ("quicksave:" + normalized);
                }
            }
        }

        private static bool IsHubOrBuildSceneActive()
        {
            try
            {
                Scene active = SceneManager.GetActiveScene();
                if (!active.IsValid() || string.IsNullOrEmpty(active.name)) return false;
                return active.name.IndexOf("Hub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       active.name.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static void DeepCloneWorldSaveArgsAndResult(object result, object[] args)
        {
            if (result is WorldSave wsResult)
                CareerSnapshotManager.DeepCloneWorldSaveCareer(wsResult);

            if (args != null)
            {
                foreach (object arg in args)
                {
                    if (arg is WorldSave wsArg)
                        CareerSnapshotManager.DeepCloneWorldSaveCareer(wsArg);
                }
            }

            CareerSafe.DeepCloneAllSavingCacheWorldSaves();
        }

        private static void SyncWorldSaveArgIfPersistent(object[] args)
        {
            if (args == null || CareerState.main == null || CareerState.main.state == null) return;
            if (CareerSnapshotManager.IsRevertOrLoadInProgress || CareerSnapshotManager.IsApplyingSnapshot) return;

            foreach (object arg in args)
            {
                if (arg is WorldSave ws)
                    ws.career = CareerSafe.DeepCloneCareerState(CareerState.main.state);
            }
        }

        [HarmonyPatch(typeof(CareerState), nameof(CareerState.SetState))]
        private static class GuardAndSyncCareerStateSet
        {
            [HarmonyPrefix]
            private static void Prefix(ref WorldSave.CareerState state)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    CareerSnapshotManager.OnCareerStateSetPrefix(ref state);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardAndSyncCareerStateSet.Prefix error: " + e.Message);
                }
            }

            [HarmonyPostfix]
            private static void Postfix(WorldSave.CareerState state)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    CareerSnapshotManager.OnCareerStateSetPostfix(state);
                    OnWorldOrSaveSynced(refreshPickGrid: false);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GuardAndSyncCareerStateSet.Postfix error: " + e.Message);
                }
            }
        }

        [HarmonyPatch]
        private static class DeepCloneWorldSaveOnCreate
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (ConstructorInfo c in AccessTools.GetDeclaredConstructors(typeof(WorldSave)))
                {
                    if (c != null) yield return c;
                }
            }

            [HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    if (CareerSafe.IsCareerActive())
                        CareerSnapshotManager.FlushMutableBuffers();
                }
                catch { }
            }

            [HarmonyPostfix]
            private static void Postfix(WorldSave __instance)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __instance == null) return;
                    CareerSnapshotManager.DeepCloneWorldSaveCareer(__instance);
                    if (!CareerSnapshotManager.IsRevertOrLoadInProgress &&
                        !CareerSnapshotManager.IsApplyingSnapshot &&
                        !CareerSnapshotManager.IsInPostRevertGracePeriod())
                    {
                        CareerSnapshotManager.RecordTimelineIfNeeded(force: false);
                    }
                }
                catch { }
            }
        }

        private static bool IsSafePatchableMethod(MethodInfo m)
        {
            if (m == null || m.IsAbstract || m.IsGenericMethod || m.ContainsGenericParameters || m.IsSpecialName)
                return false;
            if (m.Name == "MoveNext" || m.Name == "SetStateMachine")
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

        private static Type FindSavingCacheType()
        {
            Type scType = AccessTools.TypeByName("SFS.World.SavingCache")
                       ?? AccessTools.TypeByName("SFS.WorldBase.SavingCache");
            if (scType != null) return scType;

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (Type t in asm.GetTypes())
                    {
                        if (t != null && string.Equals(t.Name, "SavingCache", StringComparison.Ordinal))
                            return t;
                    }
                }
                catch { }
            }
            return null;
        }

        [HarmonyPatch]
        private static class HookGameManagerSaveLoadAndReverts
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
                var seen = new HashSet<MethodBase>();
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(GameManager)))
                {
                    if (!IsSafePatchableMethod(m)) continue;
                    if (IsLoadOrRevertMethodName(m.Name) || IsSaveMethodName(m.Name) || m.ReturnType == typeof(WorldSave))
                    {
                        if (seen.Add(m)) yield return m;
                    }
                }

                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                foreach (Type nested in typeof(GameManager).GetNestedTypes(flags))
                {
                    foreach (MethodInfo m in nested.GetMethods(flags))
                    {
                        if (!IsSafePatchableMethod(m)) continue;
                        if (IsLoadOrRevertMethodName(m.Name) || IsSaveMethodName(m.Name))
                        {
                            if (seen.Add(m)) yield return m;
                        }
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    string name = __originalMethod.Name;

                    if (IsLoadOrRevertMethodName(name))
                    {
                        CareerLoadKind kind = ClassifyMethod(name, isSavingCache: false, args: __args);
                        if (kind != CareerLoadKind.None)
                        {
                            string slotKey = null;
                            if (kind == CareerLoadKind.LoadSave)
                            {
                                ExtractSlotTagAndKey(name, __args, out _, out slotKey);
                                if (string.Equals(slotKey, "persistent", StringComparison.OrdinalIgnoreCase) && IsHubOrBuildSceneActive())
                                    return;
                            }
                            CareerSnapshotManager.BeginRevertOrLoad(kind, slotKey);
                        }
                        return;
                    }

                    if (IsSaveMethodName(name) ||
                        (!IsUiOrQueryMethodName(name) && __originalMethod is MethodInfo mi && mi.ReturnType == typeof(WorldSave)))
                    {
                        CareerSnapshotManager.FlushMutableBuffers();
                        ExtractSlotTagAndKey(name, __args, out string slotTag, out _);
                        if (!string.IsNullOrEmpty(slotTag))
                        {
                            if (string.Equals(slotTag, "persistent", StringComparison.OrdinalIgnoreCase) &&
                                !CareerSnapshotManager.IsRevertOrLoadInProgress &&
                                !CareerSnapshotManager.IsApplyingSnapshot)
                            {
                                CareerSafe.SyncLiveCareerStateToPersistentHolders();
                            }
                            CareerSnapshotManager.RecordNamedSlot(slotTag, saveNow: true);
                        }
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GameManager save/revert prefix warning: " + e.Message);
                }
            }

            [HarmonyPostfix]
            private static void Postfix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    string name = __originalMethod.Name;

                    if (IsLoadOrRevertMethodName(name))
                    {
                        DeepCloneWorldSaveArgsAndResult(null, __args);
                        CareerSnapshotManager.EndRevertOrLoad(fromSceneLoad: false);
                        OnWorldOrSaveSynced(refreshPickGrid: false);
                        return;
                    }

                    if (IsSaveMethodName(name) ||
                        (!IsUiOrQueryMethodName(name) && __originalMethod is MethodInfo mi && mi.ReturnType == typeof(WorldSave)))
                    {
                        DeepCloneWorldSaveArgsAndResult(null, __args);
                        if (name.IndexOf("UpdatePersistent", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            !CareerSnapshotManager.IsRevertOrLoadInProgress &&
                            !CareerSnapshotManager.IsApplyingSnapshot)
                        {
                            CareerSafe.SyncLiveCareerStateToPersistentHolders();
                            CareerSafe.TryWritePersistentCareerStateToDisk("GameManager." + name);
                        }
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("GameManager save/revert postfix warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch]
        private static class HookSavingCacheMethods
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
                Type scType = FindSavingCacheType();
                if (scType == null) yield break;

                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(scType))
                {
                    if (!IsSafePatchableMethod(m)) continue;
                    if (IsSaveMethodName(m.Name) || IsLoadOrRevertMethodName(m.Name) ||
                        (!IsUiOrQueryMethodName(m.Name) && m.ReturnType == typeof(WorldSave)))
                        yield return m;
                }
            }

            [HarmonyPrefix]
            private static void Prefix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    string name = __originalMethod.Name;

                    if (IsLoadOrRevertMethodName(name))
                    {
                        CareerLoadKind kind = ClassifyMethod(name, isSavingCache: true, args: __args);
                        if (kind != CareerLoadKind.None)
                        {
                            string slotKey = null;
                            if (kind == CareerLoadKind.LoadSave)
                            {
                                ExtractSlotTagAndKey(name, __args, out _, out slotKey);
                                if (string.Equals(slotKey, "persistent", StringComparison.OrdinalIgnoreCase) && IsHubOrBuildSceneActive())
                                    return;
                            }
                            CareerSnapshotManager.BeginRevertOrLoad(kind, slotKey);
                        }
                        return;
                    }

                    if (IsSaveMethodName(name) ||
                        (!IsUiOrQueryMethodName(name) && __originalMethod is MethodInfo mi && mi.ReturnType == typeof(WorldSave)))
                    {
                        CareerSnapshotManager.FlushMutableBuffers();
                        ExtractSlotTagAndKey(name, __args, out string slotTag, out _);

                        if (string.Equals(slotTag, "persistent", StringComparison.OrdinalIgnoreCase) &&
                            name.IndexOf("Revert", StringComparison.OrdinalIgnoreCase) < 0 &&
                            name.IndexOf("Quick", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            SyncWorldSaveArgIfPersistent(__args);
                            CareerSnapshotManager.RecordNamedSlot("persistent", saveNow: true);
                        }
                        else if (!string.IsNullOrEmpty(slotTag) &&
                                 slotTag.StartsWith("quicksave:", StringComparison.OrdinalIgnoreCase))
                        {
                            CareerSnapshotManager.RecordNamedSlot(slotTag, saveNow: true);
                        }
                    }
                }
                catch { }
            }

            [HarmonyPostfix]
            private static void Postfix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    DeepCloneWorldSaveArgsAndResult(null, __args);

                    if (IsLoadOrRevertMethodName(__originalMethod.Name))
                    {
                        CareerSnapshotManager.EndRevertOrLoad(fromSceneLoad: false);
                        OnWorldOrSaveSynced(refreshPickGrid: false);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch]
        private static class HookGameMenusAndLoadMenu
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
                string[] typeNames =
                {
                    "SFS.World.GameMenus",
                    "SFS.World.LoadMenu",
                    "SFS.IO.LoadMenu",
                    "SFS.World.EndMissionMenu",
                    "SFS.World.EscapeMenu",
                    "SFS.World.RevertMenu",
                    "SFS.World.PauseMenu"
                };
                var seen = new HashSet<MethodBase>();
                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

                foreach (string tn in typeNames)
                {
                    Type t = AccessTools.TypeByName(tn);
                    if (t == null) continue;

                    foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
                    {
                        if (!IsSafePatchableMethod(m)) continue;
                        if (IsLoadOrRevertMethodName(m.Name) || IsSaveMethodName(m.Name))
                        {
                            if (seen.Add(m)) yield return m;
                        }
                    }

                    foreach (Type nested in t.GetNestedTypes(flags))
                    {
                        foreach (MethodInfo m in nested.GetMethods(flags))
                        {
                            if (!IsSafePatchableMethod(m)) continue;
                            if (IsLoadOrRevertMethodName(m.Name) || IsSaveMethodName(m.Name))
                            {
                                if (seen.Add(m)) yield return m;
                            }
                        }
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    string name = __originalMethod.Name;

                    if (IsSaveMethodName(name))
                    {
                        CareerSnapshotManager.FlushMutableBuffers();
                        ExtractSlotTagAndKey(name, __args, out string slotTag, out _);
                        if (!string.IsNullOrEmpty(slotTag))
                            CareerSnapshotManager.RecordNamedSlot(slotTag, saveNow: true);
                        return;
                    }

                    if (IsLoadOrRevertMethodName(name))
                    {
                        CareerLoadKind kind = ClassifyMethod(name, isSavingCache: false, args: __args);
                        if (kind != CareerLoadKind.None)
                        {
                            string slotKey = null;
                            if (kind == CareerLoadKind.LoadSave)
                            {
                                ExtractSlotTagAndKey(name, __args, out _, out slotKey);
                                if (string.Equals(slotKey, "persistent", StringComparison.OrdinalIgnoreCase) && IsHubOrBuildSceneActive())
                                    return;
                            }
                            CareerSnapshotManager.BeginRevertOrLoad(kind, slotKey);
                        }
                    }
                }
                catch { }
            }

            [HarmonyPostfix]
            private static void Postfix(MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    DeepCloneWorldSaveArgsAndResult(null, __args);

                    if (IsLoadOrRevertMethodName(__originalMethod.Name))
                    {
                        CareerSnapshotManager.EndRevertOrLoad(fromSceneLoad: false);
                        OnWorldOrSaveSynced(refreshPickGrid: false);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(HubManager), "UpdatePersistent")]
        private static class SnapshotBeforeHubPersistentSave
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    CareerSnapshotManager.FlushMutableBuffers();
                    if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                    CareerSnapshotManager.RecordNamedSlot("persistent", saveNow: true);
                }
                catch { }
            }

            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                    {
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                        CareerSafe.TryWritePersistentCareerStateToDisk("HubUpdatePersistent");
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch]
        private static class SnapshotBeforeBuildPersistentSave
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
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(BuildManager)))
                {
                    if (!IsSafePatchableMethod(m)) continue;
                    if (m.Name == "UpdatePersistent" ||
                        m.Name.IndexOf("UpdatePersistent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        m.Name.IndexOf("SaveBlueprint", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        m.Name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    CareerSnapshotManager.FlushMutableBuffers();
                    if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                    CareerSnapshotManager.RecordNamedSlot("persistent", saveNow: true);
                }
                catch { }
            }

            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                    {
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                        CareerSafe.TryWritePersistentCareerStateToDisk("BuildUpdatePersistent");
                    }
                }
                catch { }
            }
        }

        private static bool IsGameplaySceneActive()
        {
            try
            {
                Scene active = SceneManager.GetActiveScene();
                if (!active.IsValid() || string.IsNullOrEmpty(active.name)) return false;
                return active.name.IndexOf("World", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       active.name.IndexOf("Hub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       active.name.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        [HarmonyPatch]
        private static class PreserveCareerStateOnHubAndBuildTransitions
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
                Type slType = AccessTools.TypeByName("SFS.SceneLoader");
                if (slType == null) yield break;

                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(slType))
                {
                    if (!IsSafePatchableMethod(m)) continue;
                    if (m.Name.IndexOf("LoadHub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        m.Name.IndexOf("LoadBuild", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(MethodBase __originalMethod)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive() || __originalMethod == null) return;
                    if (!IsGameplaySceneActive()) return;

                    RecoveryPatches.FlushUnpaidConsumedRecoveryBeforeSceneExit();

                    bool isLoadHub = __originalMethod.Name.IndexOf("LoadHub", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isLoadHub)
                    {
                        CareerSnapshotManager.CancelPendingRevertBuildIfEnteringHub();
                        if (CareerSnapshotManager.IsApplyingSnapshot)
                            return;
                    }
                    else
                    {
                        if (CareerSnapshotManager.IsRevertOrLoadInProgress ||
                            CareerSnapshotManager.IsApplyingSnapshot ||
                            CareerSnapshotManager.IsRecentRevert(4.0f))
                            return;
                    }

                    CareerSafe.SaveCareerPersistentState(
                        "SceneTransition:" + __originalMethod.Name,
                        recordSnapshot: true,
                        markHubOrBuildAuthoritative: true);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("PreserveCareerStateOnHubAndBuildTransitions warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch]
        private static class VerifyAuthoritativeOnHubAndBuildStart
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
                MethodInfo hubStart = AccessTools.Method(typeof(HubManager), "Start");
                if (IsSafePatchableMethod(hubStart))
                    yield return hubStart;

                MethodInfo buildStart = AccessTools.Method(typeof(BuildManager), "Start");
                if (IsSafePatchableMethod(buildStart))
                    yield return buildStart;
            }

            [HarmonyPostfix]
            [HarmonyPriority(Priority.Last)]
            private static void Postfix()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    CareerSnapshotManager.VerifyAuthoritativePersistentAfterManagerStart();
                    OnWorldOrSaveSynced(refreshPickGrid: false);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("VerifyAuthoritativeOnHubAndBuildStart warning: " + e.Message);
                }
            }
        }
    }
}
