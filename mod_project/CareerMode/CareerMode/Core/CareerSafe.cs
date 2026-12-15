using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SFS;
using SFS.Career;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Null-safe, boot-safe guards around SFS 1.7 WorldBaseManager, WorldTime, WorldSave,
    /// and CareerState cloning, plus automatic Career WorldSettings recovery & protection
    /// so Career worlds never silently downgrade to Sandbox or fail to reload CareerState.
    /// </summary>
    public static class CareerSafe
    {
        private const BindingFlags AnyFlags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private const string CareerInitMarker = "__career:init";

        private static bool insideWorldResolved;
        private static MemberInfo insideWorldMember;
        private static PropertyInfo boolLocalValueProp;

        private static bool worldTimeResolved;
        private static MemberInfo worldTimeMainMember;
        private static MemberInfo worldTimeValueMember;

        private static bool pathsResolved;
        private static MemberInfo worldPathsMember;

        private static bool sessionConfirmedCareer;
        private static string sessionCareerFolder;
        private static string pendingCareerFolder;

        /// <summary>
        /// Safe replacement for <c>Base.worldBase != null &amp;&amp; Base.worldBase.IsCareer</c>.
        /// Vanilla <c>WorldBaseManager.get_IsCareer()</c> throws NullReferenceException when called
        /// before entering a world (for example during initial ResourcesLoader.Awake on boot).
        /// </summary>
        public static bool IsCareerActive()
        {
            try
            {
                WorldBaseManager wb = Base.worldBase;
                if (wb == null) return false;

                if (!TryGetInsideWorldFlag(wb, out bool inside) || !inside)
                    return false;

                WorldSettings settings = wb.settings;
                if (settings == null || settings.mode == null)
                    return false;

                return settings.mode.mode == WorldMode.Mode.Career;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsInsideWorld()
        {
            try
            {
                WorldBaseManager wb = Base.worldBase;
                if (wb == null) return false;
                if (TryGetInsideWorldFlag(wb, out bool inside))
                    return inside;
                return wb.settings != null && wb.settings.mode != null;
            }
            catch
            {
                return false;
            }
        }

        public static void ResetSessionState()
        {
            sessionConfirmedCareer = false;
            sessionCareerFolder = null;
            pendingCareerFolder = null;
        }

        public static void MarkPendingCareerFolder(string folderPath)
        {
            if (!string.IsNullOrEmpty(folderPath))
                pendingCareerFolder = folderPath;
        }

        public static bool ConsumeAutoHealedNotice()
        {
            return false;
        }

        public static bool IsSessionCareerWorld(string folderHint = null)
        {
            if (sessionConfirmedCareer)
            {
                if (string.IsNullOrEmpty(folderHint) || string.IsNullOrEmpty(sessionCareerFolder))
                    return true;
                return PathsEqual(folderHint, sessionCareerFolder);
            }

            if (!string.IsNullOrEmpty(pendingCareerFolder))
            {
                if (string.IsNullOrEmpty(folderHint))
                    return true;
                if (PathsEqual(folderHint, pendingCareerFolder))
                    return true;
            }

            return false;
        }

        private static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                string na = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string nb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool TryGetInsideWorldFlag(WorldBaseManager wb, out bool inside)
        {
            inside = false;
            if (wb == null) return false;

            if (!insideWorldResolved)
            {
                insideWorldResolved = true;
                Type t = wb.GetType();
                insideWorldMember = (MemberInfo)t.GetField("insideWorld", AnyFlags)
                                 ?? t.GetProperty("insideWorld", AnyFlags);
            }

            if (insideWorldMember == null)
            {
                inside = wb.settings != null && wb.settings.mode != null;
                return true;
            }

            object raw = GetMemberValue(wb, insideWorldMember);
            if (raw == null) return false;
            if (raw is bool b)
            {
                inside = b;
                return true;
            }

            if (boolLocalValueProp == null)
                boolLocalValueProp = raw.GetType().GetProperty("Value", AnyFlags);
            if (boolLocalValueProp != null)
            {
                object val = boolLocalValueProp.GetValue(raw, null);
                if (val is bool bv)
                {
                    inside = bv;
                    return true;
                }
            }

            return false;
        }

        public static bool TryGetWorldTime(out double worldTime)
        {
            worldTime = 0.0;
            try
            {
                if (!worldTimeResolved)
                {
                    worldTimeResolved = true;
                    Type wtType = typeof(WorldTime);
                    worldTimeMainMember = (MemberInfo)wtType.GetField("main", AnyFlags)
                                       ?? wtType.GetProperty("main", AnyFlags);
                    worldTimeValueMember = (MemberInfo)wtType.GetField("worldTime", AnyFlags)
                                        ?? wtType.GetProperty("worldTime", AnyFlags)
                                        ?? (MemberInfo)wtType.GetField("WorldTime", AnyFlags)
                                        ?? wtType.GetProperty("WorldTime", AnyFlags);
                }

                if (worldTimeMainMember == null || worldTimeValueMember == null)
                    return false;

                object mainObj = GetMemberValue(null, worldTimeMainMember);
                if (mainObj == null) return false;

                object raw = GetMemberValue(mainObj, worldTimeValueMember);
                if (!TryUnwrapDouble(raw, out worldTime)) return false;
                return !double.IsNaN(worldTime) && !double.IsInfinity(worldTime);
            }
            catch
            {
                worldTime = 0.0;
                return false;
            }
        }

        public static bool TryGetWorldFolder(out string folderPath, out string worldName)
        {
            folderPath = null;
            worldName = null;
            try
            {
                WorldBaseManager wb = Base.worldBase;
                if (wb == null) return false;

                if (!pathsResolved)
                {
                    pathsResolved = true;
                    Type t = wb.GetType();
                    worldPathsMember = (MemberInfo)t.GetField("paths", AnyFlags)
                                    ?? t.GetProperty("paths", AnyFlags);
                }

                if (worldPathsMember == null) return false;
                object pathsObj = GetMemberValue(wb, worldPathsMember);
                if (pathsObj == null) return false;

                return TryGetWorldFolderFromReference(pathsObj, out folderPath, out worldName);
            }
            catch
            {
                folderPath = null;
                worldName = null;
                return false;
            }
        }

        public static bool TryGetWorldFolderFromReference(object pathsObj, out string folderPath, out string worldName)
        {
            folderPath = null;
            worldName = null;
            if (pathsObj == null) return false;

            try
            {
                if (pathsObj is string rawPathStr)
                {
                    folderPath = rawPathStr;
                    worldName = Path.GetFileName(rawPathStr.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    return !string.IsNullOrEmpty(folderPath);
                }

                Type pt = pathsObj.GetType();

                string[] nameCandidates = { "worldName", "WorldName", "name", "Name" };
                foreach (string nc in nameCandidates)
                {
                    MemberInfo nm = (MemberInfo)pt.GetField(nc, AnyFlags) ?? pt.GetProperty(nc, AnyFlags);
                    if (nm == null) continue;
                    object wn = GetMemberValue(pathsObj, nm);
                    string s = wn as string ?? (wn != null ? wn.ToString() : null);
                    if (!string.IsNullOrEmpty(s))
                    {
                        worldName = s;
                        break;
                    }
                }

                string[] folderCandidates = { "path", "worldPath", "FolderPath", "folderPath", "worldFolder", "WorldFolder", "folder", "Folder" };
                foreach (string fc in folderCandidates)
                {
                    MemberInfo fm = (MemberInfo)pt.GetField(fc, AnyFlags) ?? pt.GetProperty(fc, AnyFlags);
                    if (fm == null) continue;
                    string candidate = ExtractPathString(GetMemberValue(pathsObj, fm));
                    if (!string.IsNullOrEmpty(candidate))
                    {
                        if (Directory.Exists(candidate))
                        {
                            folderPath = candidate;
                            break;
                        }
                        if (string.IsNullOrEmpty(folderPath))
                            folderPath = candidate;
                    }
                }

                // Scan any FolderPath/BasePath typed fields or properties in case SFS 1.7 renamed it
                if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                {
                    foreach (FieldInfo fi in pt.GetFields(AnyFlags))
                    {
                        string ftName = fi.FieldType.Name;
                        if (ftName.IndexOf("FolderPath", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            ftName.IndexOf("BasePath", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string candidate = ExtractPathString(fi.GetValue(pathsObj));
                            if (!string.IsNullOrEmpty(candidate) && Directory.Exists(candidate))
                            {
                                folderPath = candidate;
                                break;
                            }
                        }
                    }
                }

                if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                {
                    foreach (PropertyInfo pi in pt.GetProperties(AnyFlags))
                    {
                        if (pi.GetIndexParameters().Length > 0) continue;
                        string ptName = pi.PropertyType.Name;
                        if (ptName.IndexOf("FolderPath", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            ptName.IndexOf("BasePath", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            try
                            {
                                string candidate = ExtractPathString(pi.GetValue(pathsObj, null));
                                if (!string.IsNullOrEmpty(candidate) && Directory.Exists(candidate))
                                {
                                    folderPath = candidate;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }

                // Fallback: resolve via SFS.IO.FileLocations.WorldsFolder + worldName
                if ((string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) && !string.IsNullOrEmpty(worldName))
                {
                    string worldsRoot = TryGetWorldsRootFolder();
                    if (!string.IsNullOrEmpty(worldsRoot))
                    {
                        string combined = Path.Combine(worldsRoot, worldName);
                        if (Directory.Exists(combined))
                            folderPath = combined;
                    }
                }

                if (string.IsNullOrEmpty(worldName) && !string.IsNullOrEmpty(folderPath))
                    worldName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                return !string.IsNullOrEmpty(folderPath) || !string.IsNullOrEmpty(worldName);
            }
            catch
            {
                folderPath = null;
                worldName = null;
                return false;
            }
        }

        private static string TryGetWorldsRootFolder()
        {
            try
            {
                Type flType = AccessTools.TypeByName("SFS.IO.FileLocations");
                if (flType == null) return null;

                MemberInfo m = (MemberInfo)flType.GetProperty("WorldsFolder", AnyFlags)
                            ?? flType.GetField("WorldsFolder", AnyFlags);
                if (m == null) return null;

                return ExtractPathString(GetMemberValue(null, m));
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractPathString(object pathObj)
        {
            if (pathObj == null) return null;
            if (pathObj is string s) return s;

            Type t = pathObj.GetType();
            PropertyInfo p = t.GetProperty("Path", AnyFlags) ?? t.GetProperty("path", AnyFlags);
            if (p != null && p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0)
            {
                string v = p.GetValue(pathObj, null) as string;
                if (!string.IsNullOrEmpty(v)) return v;
            }

            FieldInfo f = t.GetField("path", AnyFlags) ?? t.GetField("folderPath", AnyFlags);
            if (f != null && f.FieldType == typeof(string))
            {
                string v = f.GetValue(pathObj) as string;
                if (!string.IsNullOrEmpty(v)) return v;
            }

            return pathObj.ToString();
        }

        public static bool HasCareerMarkersOnDisk(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                return false;

            try
            {
                string persistentCareer = Path.Combine(Path.Combine(folderPath, "Persistent"), "CareerState.txt");
                if (FileContainsCareerMarkers(persistentCareer))
                    return true;

                string timelinePath = Path.Combine(folderPath, "CareerMode_Timeline.json");
                if (File.Exists(timelinePath))
                    return true;

                string revertCareer = Path.Combine(Path.Combine(folderPath, "RevertLaunch"), "CareerState.txt");
                if (FileContainsCareerMarkers(revertCareer))
                    return true;
            }
            catch { }

            return false;
        }

        private static bool FileContainsCareerMarkers(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                string txt = File.ReadAllText(path);
                if (string.IsNullOrEmpty(txt)) return false;
                return txt.IndexOf(CareerInitMarker, StringComparison.Ordinal) >= 0 ||
                       txt.IndexOf("__vab:tier:", StringComparison.Ordinal) >= 0 ||
                       txt.IndexOf("__sci:", StringComparison.Ordinal) >= 0 ||
                       txt.IndexOf("__mis:", StringComparison.Ordinal) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Ensures a Career world whose WorldSettings.txt or in-memory WorldSettings.mode
        /// unexpectedly reverted to Sandbox (0) keeps WorldMode.Mode.Career.
        /// Only touches the world's mode — never modifies CareerState, save progress, difficulty, or cheats.
        /// </summary>
        public static bool TryHealCareerWorldIfNeeded(
            WorldBaseManager wb = null,
            bool allowOutsideWorldFlag = false,
            string explicitFolderHint = null)
        {
            try
            {
                if (wb == null) wb = Base.worldBase;
                if (wb == null || wb.settings == null || wb.settings.mode == null)
                    return false;

                if (!allowOutsideWorldFlag)
                {
                    if (!TryGetInsideWorldFlag(wb, out bool inside) || !inside)
                        return false;
                }

                string folder, worldName;
                TryGetWorldFolder(out folder, out worldName);
                if (string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(explicitFolderHint))
                    folder = explicitFolderHint;
                if (string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(pendingCareerFolder))
                    folder = pendingCareerFolder;

                if (wb.settings.mode.mode == WorldMode.Mode.Career)
                {
                    sessionConfirmedCareer = true;
                    if (!string.IsNullOrEmpty(folder))
                        sessionCareerFolder = folder;
                    return true;
                }

                // Never hijack Challenge worlds (Mode.Challenge); only restore Sandbox (0) worlds that carry Career markers.
                if (wb.settings.mode.mode != WorldMode.Mode.Sandbox)
                    return false;

                bool isKnownCareer = (!string.IsNullOrEmpty(folder) && HasCareerMarkersOnDisk(folder)) ||
                                     IsSessionCareerWorld(folder);
                if (!isKnownCareer)
                    return false;

                wb.settings.mode.mode = WorldMode.Mode.Career;
                sessionConfirmedCareer = true;
                if (!string.IsNullOrEmpty(folder))
                {
                    sessionCareerFolder = folder;
                    TryPatchWorldSettingsFileOnDisk(folder);
                }

                CareerLog.Warn("Restored world mode to Career (1) for '" + (worldName ?? folder ?? "unknown") + "'.");
                return true;
            }
            catch (Exception e)
            {
                CareerLog.Warn("TryHealCareerWorldIfNeeded warning: " + e.Message);
                return false;
            }
        }

        public static bool TryHealWorldSettingsObjectForFolder(WorldSettings settings, string folderPath, string worldName = null)
        {
            if (settings == null || settings.mode == null) return false;
            if (settings.mode.mode == WorldMode.Mode.Career) return true;
            if (settings.mode.mode != WorldMode.Mode.Sandbox) return false;

            if (!HasCareerMarkersOnDisk(folderPath))
                return false;

            settings.mode.mode = WorldMode.Mode.Career;
            TryPatchWorldSettingsFileOnDisk(folderPath);
            MarkPendingCareerFolder(folderPath);
            CareerLog.Warn("Restored WorldSettings.mode to Career (1) on load for '" + (worldName ?? folderPath) + "'.");
            return true;
        }

        public static void ProtectWorldSettingsBeforeSave(WorldSettings settings, string folderHint = null)
        {
            try
            {
                if (settings == null || settings.mode == null) return;

                if (string.IsNullOrEmpty(folderHint))
                {
                    string f, wn;
                    if (TryGetWorldFolder(out f, out wn))
                        folderHint = f;
                }

                bool shouldBeCareer = settings.mode.mode == WorldMode.Mode.Career ||
                                      (settings.mode.mode == WorldMode.Mode.Sandbox &&
                                       (IsSessionCareerWorld(folderHint) || HasCareerMarkersOnDisk(folderHint)));

                if (!shouldBeCareer) return;

                if (settings.mode.mode != WorldMode.Mode.Career)
                {
                    CareerLog.Warn("Prevented WorldSettings save from downgrading Career world '" +
                        (folderHint ?? sessionCareerFolder ?? "active") + "' mode to Sandbox (0).");
                    settings.mode.mode = WorldMode.Mode.Career;
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("ProtectWorldSettingsBeforeSave warning: " + e.Message);
            }
        }

        public static bool TryPatchWorldSettingsFileOnDisk(string folderPath)
        {
            try
            {
                if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                    return false;

                string settingsPath = Path.Combine(folderPath, "WorldSettings.txt");
                if (!File.Exists(settingsPath))
                    return false;

                string raw = File.ReadAllText(settingsPath);
                if (string.IsNullOrEmpty(raw))
                    return false;

                JObject root = JObject.Parse(raw);
                JObject modeObj = root["mode"] as JObject ?? new JObject();
                bool changed = false;

                JToken curModeTok = modeObj["mode"];
                if (curModeTok == null || curModeTok.Type != JTokenType.Integer || (int)curModeTok != (int)WorldMode.Mode.Career)
                {
                    modeObj["mode"] = (int)WorldMode.Mode.Career;
                    root["mode"] = modeObj;
                    changed = true;
                }

                if (changed)
                {
                    File.WriteAllText(settingsPath, root.ToString(Formatting.None));
                    CareerLog.Info("Patched WorldSettings.txt mode back to Career at '" + settingsPath + "'.");
                }
                return true;
            }
            catch (Exception e)
            {
                CareerLog.Warn("TryPatchWorldSettingsFileOnDisk warning: " + e.Message);
                return false;
            }
        }

        public static void ClearWorldSettingsCheats(object cheats)
        {
            if (cheats == null) return;
            string[] cheatFlags =
            {
                "partClipping",
                "infiniteBuildArea",
                "infiniteFuel",
                "noGravity",
                "noAtmosphericDrag",
                "unbreakableParts",
                "noHeatDamage",
                "noBurnMarks"
            };

            Type t = cheats.GetType();
            foreach (string flag in cheatFlags)
            {
                try
                {
                    FieldInfo fi = t.GetField(flag, AnyFlags);
                    if (fi != null && fi.FieldType == typeof(bool))
                    {
                        fi.SetValue(cheats, false);
                        continue;
                    }
                    PropertyInfo pi = t.GetProperty(flag, AnyFlags);
                    if (pi != null && pi.CanWrite && pi.PropertyType == typeof(bool))
                        pi.SetValue(cheats, false, null);
                }
                catch { }
            }
        }

        public static WorldSave.CareerState DeepCloneCareerState(WorldSave.CareerState src)
        {
            if (src == null) return null;

            var clone = new WorldSave.CareerState
            {
                funds = src.funds,
                unlocked_Parts = src.unlocked_Parts != null
                    ? new List<string>(src.unlocked_Parts)
                    : new List<string>(),
                unlocked_Upgrades = src.unlocked_Upgrades != null
                    ? new List<string>(src.unlocked_Upgrades)
                    : new List<string>()
            };

            // Preserve any extra fields added by game updates without sharing list references
            try
            {
                foreach (FieldInfo f in typeof(WorldSave.CareerState).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.Name == "funds" || f.Name == "unlocked_Parts" || f.Name == "unlocked_Upgrades")
                        continue;

                    object val = f.GetValue(src);
                    if (val is List<string> sl)
                        f.SetValue(clone, new List<string>(sl));
                    else if (f.FieldType.IsValueType || val is string || val == null)
                        f.SetValue(clone, val);
                }
            }
            catch { }

            return clone;
        }

        public static void CloneCareerStateListsInPlace(WorldSave.CareerState state)
        {
            if (state == null) return;
            state.unlocked_Parts = state.unlocked_Parts != null
                ? new List<string>(state.unlocked_Parts)
                : new List<string>();
            state.unlocked_Upgrades = state.unlocked_Upgrades != null
                ? new List<string>(state.unlocked_Upgrades)
                : new List<string>();
        }

        private static bool savingPersistentInProgress;

        /// <summary>
        /// Ensures CareerState.main.state changes (tech tree unlocks, spent science, VAB upgrades,
        /// accepted/cancelled missions &amp; experiments, Earth recovery rewards) are propagated to
        /// HubManager/BuildManager/GameManager, SavingCache persistent WorldSave, Persistent/CareerState.txt,
        /// and CareerSnapshotManager.
        /// </summary>
        public static void SaveCareerPersistentState(string reason, bool recordSnapshot = true, bool markHubOrBuildAuthoritative = false)
        {
            if (savingPersistentInProgress) return;
            if (!IsCareerActive() || CareerState.main == null || CareerState.main.state == null)
                return;

            savingPersistentInProgress = true;
            try
            {
                CareerSnapshotManager.FlushMutableBuffers();

                if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                    SyncLiveCareerStateToPersistentHolders();

                if (HubManager.main != null)
                    InvokeUpdatePersistentSafe(HubManager.main, "HubManager");

                try
                {
                    if (SFS.Builds.BuildManager.main != null)
                        InvokeUpdatePersistentSafe(SFS.Builds.BuildManager.main, "BuildManager");
                }
                catch { }

                try
                {
                    if (GameManager.main != null)
                        InvokeUpdatePersistentSafe(GameManager.main, "GameManager");
                }
                catch { }

                if (!CareerSnapshotManager.IsRevertOrLoadInProgress && !CareerSnapshotManager.IsApplyingSnapshot)
                    SyncLiveCareerStateToPersistentHolders();

                TryWritePersistentCareerStateToDisk(reason);

                if (recordSnapshot)
                    CareerSnapshotManager.RecordNamedSlot("persistent", saveNow: true);

                if (markHubOrBuildAuthoritative)
                    CareerSnapshotManager.MarkAuthoritativePersistentSaved();
            }
            catch (Exception e)
            {
                CareerLog.Warn("SaveCareerPersistentState (" + (reason ?? "?") + ") warning: " + e.Message);
            }
            finally
            {
                savingPersistentInProgress = false;
            }
        }

        public static bool InvokeUpdatePersistentSafe(object target, string label = null)
        {
            if (target == null) return false;
            try
            {
                MethodInfo m = AccessTools.Method(target.GetType(), "UpdatePersistent");
                if (m == null) return false;

                ParameterInfo[] ps = m.GetParameters();
                object[] args = null;
                if (ps.Length > 0)
                {
                    args = new object[ps.Length];
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (ps[i].HasDefaultValue)
                            args[i] = ps[i].DefaultValue;
                        else if (ps[i].ParameterType == typeof(bool))
                            args[i] = true;
                        else
                            args[i] = null;
                    }
                }

                m.Invoke(target, args);
                return true;
            }
            catch (Exception e)
            {
                CareerLog.Warn((label ?? target.GetType().Name) + ".UpdatePersistent invoke warning: " + e.Message);
                return false;
            }
        }

        public static void SyncLiveCareerStateToPersistentHolders()
        {
            if (!IsCareerActive() || CareerState.main == null || CareerState.main.state == null)
                return;
            if (CareerSnapshotManager.IsRevertOrLoadInProgress || CareerSnapshotManager.IsApplyingSnapshot)
                return;

            try
            {
                SyncHolderObjectCareerState(HubManager.main, includeAllWorldSaves: true);
            }
            catch { }

            try
            {
                SyncHolderObjectCareerState(SFS.Builds.BuildManager.main, includeAllWorldSaves: true);
            }
            catch { }

            try
            {
                SyncHolderObjectCareerState(GameManager.main, includeAllWorldSaves: false);
            }
            catch { }

            try
            {
                object savingCache = GetSavingCacheMain();
                if (savingCache != null)
                    SyncSavingCachePersistentAndUnaliasAll(savingCache, syncPersistent: true);
            }
            catch { }
        }

        public static void DeepCloneAllSavingCacheWorldSaves()
        {
            if (!IsCareerActive()) return;
            try
            {
                object savingCache = GetSavingCacheMain();
                if (savingCache != null)
                    SyncSavingCachePersistentAndUnaliasAll(savingCache, syncPersistent: false);
            }
            catch { }
        }

        private static object GetSavingCacheMain()
        {
            Type scType = AccessTools.TypeByName("SFS.World.SavingCache");
            if (scType == null)
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        foreach (Type t in asm.GetTypes())
                        {
                            if (t != null && string.Equals(t.Name, "SavingCache", StringComparison.Ordinal))
                            {
                                scType = t;
                                break;
                            }
                        }
                        if (scType != null) break;
                    }
                    catch { }
                }
            }
            if (scType == null) return null;
            MemberInfo mainMember = (MemberInfo)scType.GetField("main", AnyFlags)
                                 ?? scType.GetProperty("main", AnyFlags);
            return mainMember != null ? GetMemberValue(null, mainMember) : null;
        }

        private static void SyncHolderObjectCareerState(object holder, bool includeAllWorldSaves)
        {
            if (holder == null || CareerState.main == null || CareerState.main.state == null) return;
            Type t = holder.GetType();

            foreach (FieldInfo f in t.GetFields(AnyFlags))
            {
                if (f.IsStatic) continue;
                try
                {
                    if (f.FieldType == typeof(WorldSave))
                    {
                        if (!includeAllWorldSaves && IsNonPersistentSaveMemberName(f.Name)) continue;
                        if (f.GetValue(holder) is WorldSave ws)
                            ws.career = DeepCloneCareerState(CareerState.main.state);
                    }
                    else if (f.FieldType == typeof(WorldSave.CareerState))
                    {
                        if (!includeAllWorldSaves && IsNonPersistentSaveMemberName(f.Name)) continue;
                        f.SetValue(holder, DeepCloneCareerState(CareerState.main.state));
                    }
                }
                catch { }
            }

            foreach (PropertyInfo p in t.GetProperties(AnyFlags))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                MethodInfo getter = p.GetGetMethod(true);
                if (getter == null || getter.IsStatic) continue;

                try
                {
                    if (p.PropertyType == typeof(WorldSave))
                    {
                        if (!includeAllWorldSaves && IsNonPersistentSaveMemberName(p.Name)) continue;
                        if (p.GetValue(holder, null) is WorldSave ws)
                            ws.career = DeepCloneCareerState(CareerState.main.state);
                    }
                    else if (p.PropertyType == typeof(WorldSave.CareerState) && p.CanWrite)
                    {
                        if (!includeAllWorldSaves && IsNonPersistentSaveMemberName(p.Name)) continue;
                        p.SetValue(holder, DeepCloneCareerState(CareerState.main.state), null);
                    }
                }
                catch { }
            }
        }

        private static bool IsNonPersistentSaveMemberName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("revert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("quick", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("backup", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsLikelyPersistentMemberName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("persistent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   string.Equals(name, "save", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "worldSave", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "currentSave", StringComparison.OrdinalIgnoreCase);
        }

        private static void SyncSavingCachePersistentAndUnaliasAll(object savingCache, bool syncPersistent)
        {
            if (savingCache == null || CareerState.main == null || CareerState.main.state == null) return;
            WorldSave.CareerState liveState = CareerState.main.state;
            Type scType = savingCache.GetType();
            var visited = new HashSet<object>();

            foreach (FieldInfo f in scType.GetFields(AnyFlags))
            {
                if (f.IsStatic) continue;
                try
                {
                    object val = f.GetValue(savingCache);
                    if (val == null) continue;

                    if (val is WorldSave directWs)
                    {
                        if (syncPersistent && IsLikelyPersistentMemberName(f.Name) && !IsNonPersistentSaveMemberName(f.Name))
                            directWs.career = DeepCloneCareerState(liveState);
                        else if (directWs.career == null || ReferenceEquals(directWs.career, liveState))
                            directWs.career = DeepCloneCareerState(directWs.career ?? liveState);
                        continue;
                    }

                    UnaliasWorldSavesInObjectGraph(val, liveState, syncPersistent && IsLikelyPersistentMemberName(f.Name) && !IsNonPersistentSaveMemberName(f.Name), visited, 0);
                }
                catch { }
            }

            foreach (PropertyInfo p in scType.GetProperties(AnyFlags))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                MethodInfo getter = p.GetGetMethod(true);
                if (getter == null || getter.IsStatic) continue;

                try
                {
                    object val = p.GetValue(savingCache, null);
                    if (val == null) continue;

                    if (val is WorldSave directWs)
                    {
                        if (syncPersistent && IsLikelyPersistentMemberName(p.Name) && !IsNonPersistentSaveMemberName(p.Name))
                            directWs.career = DeepCloneCareerState(liveState);
                        else if (directWs.career == null || ReferenceEquals(directWs.career, liveState))
                            directWs.career = DeepCloneCareerState(directWs.career ?? liveState);
                        continue;
                    }

                    UnaliasWorldSavesInObjectGraph(val, liveState, syncPersistent && IsLikelyPersistentMemberName(p.Name) && !IsNonPersistentSaveMemberName(p.Name), visited, 0);
                }
                catch { }
            }
        }

        private static void UnaliasWorldSavesInObjectGraph(
            object obj,
            WorldSave.CareerState liveState,
            bool syncPersistent,
            HashSet<object> visited,
            int depth)
        {
            if (obj == null || depth > 3) return;
            Type objType = obj.GetType();
            if (obj is string || objType.IsPrimitive || objType.IsEnum ||
                obj is UnityEngine.Object || obj is Delegate || obj is Type || obj is MemberInfo)
                return;

            if (!objType.IsValueType && !visited.Add(obj))
                return;

            if (obj is WorldSave ws)
            {
                if (syncPersistent)
                    ws.career = DeepCloneCareerState(liveState);
                else if (ws.career == null || ReferenceEquals(ws.career, liveState))
                    ws.career = DeepCloneCareerState(ws.career ?? liveState);
                return;
            }

            if (obj is IEnumerable seq)
            {
                foreach (object item in seq)
                {
                    if (item is WorldSave itemWs)
                    {
                        if (itemWs.career == null || ReferenceEquals(itemWs.career, liveState))
                            itemWs.career = DeepCloneCareerState(itemWs.career ?? liveState);
                    }
                    else if (item != null && depth < 3)
                    {
                        UnaliasWorldSavesInObjectGraph(item, liveState, false, visited, depth + 1);
                    }
                }
                return;
            }

            foreach (FieldInfo f in objType.GetFields(AnyFlags))
            {
                if (f.IsStatic) continue;
                try
                {
                    object fv = f.GetValue(obj);
                    if (fv == null) continue;
                    bool nonPersistentMember = IsNonPersistentSaveMemberName(f.Name);
                    bool childSync = syncPersistent && !nonPersistentMember;

                    if (fv is WorldSave fws)
                    {
                        if (childSync)
                            fws.career = DeepCloneCareerState(liveState);
                        else if (fws.career == null || ReferenceEquals(fws.career, liveState))
                            fws.career = DeepCloneCareerState(fws.career ?? liveState);
                    }
                    else if (depth < 3 && !nonPersistentMember)
                    {
                        UnaliasWorldSavesInObjectGraph(fv, liveState, childSync, visited, depth + 1);
                    }
                }
                catch { }
            }

            foreach (PropertyInfo p in objType.GetProperties(AnyFlags))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                MethodInfo getter = p.GetGetMethod(true);
                if (getter == null || getter.IsStatic) continue;
                try
                {
                    object pv = p.GetValue(obj, null);
                    if (pv == null) continue;
                    bool nonPersistentMember = IsNonPersistentSaveMemberName(p.Name);
                    bool childSync = syncPersistent && !nonPersistentMember;

                    if (pv is WorldSave pws)
                    {
                        if (childSync)
                            pws.career = DeepCloneCareerState(liveState);
                        else if (pws.career == null || ReferenceEquals(pws.career, liveState))
                            pws.career = DeepCloneCareerState(pws.career ?? liveState);
                    }
                    else if (depth < 3 && !nonPersistentMember)
                    {
                        UnaliasWorldSavesInObjectGraph(pv, liveState, childSync, visited, depth + 1);
                    }
                }
                catch { }
            }
        }

        public static bool TryWritePersistentCareerStateToDisk(string reason = null)
        {
            if (!IsCareerActive() || CareerState.main == null || CareerState.main.state == null)
                return false;

            try
            {
                if (!TryGetWorldFolder(out string folder, out _))
                    folder = sessionCareerFolder ?? pendingCareerFolder;

                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    return false;

                string persistentDir = Path.Combine(folder, "Persistent");
                if (!Directory.Exists(persistentDir))
                    return false;

                string careerPath = Path.Combine(persistentDir, "CareerState.txt");
                string json = JsonConvert.SerializeObject(CareerState.main.state, Formatting.Indented);
                File.WriteAllText(careerPath, json);
                return true;
            }
            catch (Exception e)
            {
                CareerLog.Warn("TryWritePersistentCareerStateToDisk (" + (reason ?? "?") + ") warning: " + e.Message);
                return false;
            }
        }

        private static object GetMemberValue(object instance, MemberInfo member)
        {
            if (member is FieldInfo fi) return fi.GetValue(instance);
            if (member is PropertyInfo pi) return pi.GetValue(instance, null);
            return null;
        }

        private static bool TryUnwrapDouble(object raw, out double result)
        {
            result = 0.0;
            if (raw == null) return false;
            if (raw is double d) { result = d; return true; }
            if (raw is float f) { result = f; return true; }
            if (raw is int i) { result = i; return true; }
            if (raw is long l) { result = l; return true; }

            PropertyInfo vp = raw.GetType().GetProperty("Value", AnyFlags);
            if (vp != null)
            {
                object v = vp.GetValue(raw, null);
                if (v is double vd) { result = vd; return true; }
                if (v is float vf) { result = vf; return true; }
            }
            return false;
        }
    }
}
