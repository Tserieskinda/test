using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using SFS.Career;
using SFS.Logs;
using SFS.Parts;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CareerMode.Core
{
    public enum CareerLoadKind
    {
        None,
        Revert30s,
        Revert3m,
        Revert30m,
        RevertLaunch,
        RevertBuild,
        LoadSave
    }

    public class PodStateSnapshot
    {
        public string PodId;
        public string PartName;
        public string RocketName;
        public int RocketIndex;
        public int PodIndexInRocket;
        public bool IsActiveRocket;
        public string PlanetName;
        public double LocX;
        public double LocY;
        public string PendingSciRaw;
        public string LedgerRaw;
    }

    public class CareerSnapshot
    {
        public double WorldTime;
        public long UtcTicks;
        public string Tag;
        public double Funds;
        public List<string> UnlockedParts = new List<string>();
        public List<string> UnlockedUpgrades = new List<string>();
        public List<string> CompleteChallenges = new List<string>();
        public Dictionary<string, double> ExperimentHoldTimers = new Dictionary<string, double>();
        public bool HasPodStates;
        public List<PodStateSnapshot> PodStates = new List<PodStateSnapshot>();
    }

    internal class CareerTimelineStore
    {
        public int SchemaVersion = 3;
        public double ActiveLaunchWorldTime = -1.0;
        public List<CareerSnapshot> Timeline = new List<CareerSnapshot>();
        public Dictionary<string, CareerSnapshot> NamedSlots = new Dictionary<string, CareerSnapshot>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Maintains a persistent per-world timeline and named-slot snapshot store so
    /// Revert 30 Seconds, Revert 3 Minutes, Revert to Launch, Revert to Build,
    /// Quicksaves, and Persistent saves always restore exact Funds, Tech, Science,
    /// Missions, Experiments, VAB tiers, and Repeatable Challenge state.
    /// </summary>
    public static class CareerSnapshotManager
    {
        private const int MaxTimelineEntries = 360;
        private const float PendingOperationTimeoutSec = 25.0f;

        public static event Action OnPostSnapshotApplied;

        private static string loadedWorldKey;
        private static string loadedStorePath;
        private static CareerTimelineStore store = new CareerTimelineStore();
        private static bool storeDirty;
        private static float nextDiskSaveRealtime;

        private static double lastTickWorldTime = -1.0;
        private static double lastSampleWorldTime = -1.0;
        private static string lastSampleSig;
        private static float lastTimelineSampleRealtime = -10f;

        private static float lastSetStateRealtime = -100f;
        private static string lastSetStateCareerSig;
        private static bool applyingSnapshot;
        private static bool awaitingPostLaunchCapture;

        private static CareerLoadKind lastResolvedOpKind = CareerLoadKind.None;
        private static float lastResolvedOpRealtime = -100f;

        private static float authoritativePersistentRealtime = -100f;
        private static string authoritativePersistentSig;
        private static string authoritativePersistentWorldKey;
        private static bool authoritativePersistentActive;
        private static CareerSnapshot authoritativePersistentSnap;
        private static CareerSnapshot pendingPostSetStateAuthSnap;
        private static float postRevertGraceUntilRealtime = -100f;

        private static bool lastKnownHasPodStates;
        private static List<PodStateSnapshot> lastKnownWorldPodStates = new List<PodStateSnapshot>();
        private static CareerSnapshot pendingPodRestoreSnap;
        private static bool pendingPodRestoreSkipLaunchpad;
        private static float pendingPodRestoreDeadlineRealtime = -100f;

        private static readonly HashSet<int> preRevertRocketIds = new HashSet<int>();
        private static readonly HashSet<int> restoredCommandPodInstanceIds = new HashSet<int>();
        private static CareerSnapshot activePostRevertPodSnap;
        private static bool activePostRevertSkipLaunchpad;
        private static float activePostRevertUntilRealtime = -100f;
        private static string lastObservedWorldPodKey = "";

        private static PendingLoadOperation pendingOp;

        private class PendingLoadOperation
        {
            public CareerLoadKind Kind;
            public string SlotName;
            public double PreWorldTime;
            public string PreCareerSignature;
            public string PreFullSignature;
            public bool SawSetState;
            public bool SawSetStateDistinct;
            public float StartedRealtime;
        }

        public static bool IsApplyingSnapshot => applyingSnapshot;
        public static bool IsRevertOrLoadInProgress => pendingOp != null;
        public static bool IsRecentRevert(float seconds = 4.0f) =>
            lastResolvedOpKind != CareerLoadKind.None &&
            lastResolvedOpKind != CareerLoadKind.LoadSave &&
            (Time.unscaledTime - lastResolvedOpRealtime) <= seconds;

        public static bool IsInPostRevertGracePeriod() =>
            Time.unscaledTime <= postRevertGraceUntilRealtime ||
            pendingPodRestoreSnap != null ||
            (activePostRevertPodSnap != null && Time.unscaledTime <= activePostRevertUntilRealtime);

        public static void NotifyPodStateMutatedByGameplay()
        {
            activePostRevertPodSnap = null;
            activePostRevertUntilRealtime = -100f;
        }

        public static void MarkAuthoritativePersistentSaved()
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();
            CareerSnapshot snap = null;
            if (store != null && store.NamedSlots != null)
                store.NamedSlots.TryGetValue("persistent", out snap);
            if (snap == null)
                snap = CaptureLiveSnapshot("persistent");

            authoritativePersistentRealtime = Time.unscaledTime;
            authoritativePersistentSig = ComputeCurrentCareerSignature();
            authoritativePersistentWorldKey = loadedWorldKey;
            authoritativePersistentSnap = snap;
            authoritativePersistentActive = !string.IsNullOrEmpty(authoritativePersistentSig) &&
                                            !string.IsNullOrEmpty(authoritativePersistentWorldKey) &&
                                            snap != null;
        }

        private static void ClearAuthoritativePersistent()
        {
            authoritativePersistentRealtime = -100f;
            authoritativePersistentSig = null;
            authoritativePersistentWorldKey = null;
            authoritativePersistentActive = false;
            authoritativePersistentSnap = null;
            pendingPostSetStateAuthSnap = null;
        }

        private static bool IsSameAuthoritativeWorld()
        {
            return authoritativePersistentActive &&
                   authoritativePersistentSnap != null &&
                   !string.IsNullOrEmpty(authoritativePersistentSig) &&
                   !string.IsNullOrEmpty(authoritativePersistentWorldKey) &&
                   string.Equals(loadedWorldKey, authoritativePersistentWorldKey, StringComparison.Ordinal);
        }

        public static void CancelPendingRevertBuildIfEnteringHub()
        {
            if (pendingOp != null && pendingOp.Kind == CareerLoadKind.RevertBuild)
                pendingOp = null;
        }

        public static void EnsureWorldStoreLoaded()
        {
            if (!CareerSafe.IsCareerActive()) return;

            string folder, worldName;
            CareerSafe.TryGetWorldFolder(out folder, out worldName);
            string key = !string.IsNullOrEmpty(folder) ? folder : (worldName ?? "__career_default");

            if (string.Equals(loadedWorldKey, key, StringComparison.Ordinal))
                return;

            SaveStoreToDiskIfDirty(force: true);
            ClearAuthoritativePersistent();

            loadedWorldKey = key;
            loadedStorePath = ResolveStoreFilePath(folder, worldName);
            store = LoadStoreFromDisk(loadedStorePath) ?? new CareerTimelineStore();
            storeDirty = false;
            lastTickWorldTime = -1.0;
            lastSampleWorldTime = -1.0;
            lastSampleSig = null;
            pendingPodRestoreSnap = null;
            SeedLastKnownPodStatesFromStore();
        }

        public static void OnWorldExited()
        {
            SaveStoreToDiskIfDirty(force: true);
            loadedWorldKey = null;
            loadedStorePath = null;
            store = new CareerTimelineStore();
            storeDirty = false;
            lastTickWorldTime = -1.0;
            lastSampleWorldTime = -1.0;
            lastSampleSig = null;
            pendingOp = null;
            awaitingPostLaunchCapture = false;
            lastResolvedOpKind = CareerLoadKind.None;
            lastResolvedOpRealtime = -100f;
            ClearAuthoritativePersistent();
            postRevertGraceUntilRealtime = -100f;
            lastKnownHasPodStates = false;
            lastKnownWorldPodStates.Clear();
            pendingPodRestoreSnap = null;
            pendingPodRestoreSkipLaunchpad = false;
            pendingPodRestoreDeadlineRealtime = -100f;
            preRevertRocketIds.Clear();
            restoredCommandPodInstanceIds.Clear();
            activePostRevertPodSnap = null;
            activePostRevertSkipLaunchpad = false;
            activePostRevertUntilRealtime = -100f;
            lastObservedWorldPodKey = "";
        }

        public static void FlushMutableBuffers()
        {
            if (!CareerSafe.IsCareerActive()) return;
            try { CareerEconomy.EnsureInitialized(); } catch { }
            try { CareerMissions.FlushProgressBuffers(); } catch { }
            try { CareerExperiments.FlushProgressBuffers(); } catch { }
            try { PodLedger.EnsureAllPodsVariablesPersist(); } catch { }
        }

        public static void NotifyLaunchingFromBuild()
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();
            ClearAuthoritativePersistent();
            RecordNamedSlot("prelaunch", saveNow: true);
            awaitingPostLaunchCapture = true;
        }

        public static void NotifyLaunchCancelled()
        {
            awaitingPostLaunchCapture = false;
        }

        public static void NotifyEnteredWorldScene()
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();
            ClearAuthoritativePersistent();
            postRevertGraceUntilRealtime = Time.unscaledTime + 1.5f;

            if (awaitingPostLaunchCapture)
            {
                awaitingPostLaunchCapture = false;
                pendingPodRestoreSnap = null;

                // Restore any existing in-flight orbital/surface vessels' pending science & ledger tokens
                // if SFS reloaded them from PartSave without custom stringVariables.
                if (lastKnownHasPodStates && lastKnownWorldPodStates.Count > 0)
                {
                    var preExistingSnap = new CareerSnapshot
                    {
                        HasPodStates = true,
                        PodStates = ClonePodStates(lastKnownWorldPodStates)
                    };
                    if (SnapshotHasAnyPodData(preExistingSnap))
                        RestorePodStatesFromSnapshot(preExistingSnap, skipEarthLaunchpadPods: true, forceQueueIfNoRockets: false, trackPostRevertStabilization: false);
                }

                RecordNamedSlot("postlaunch", saveNow: true);
                if (store.NamedSlots.TryGetValue("postlaunch", out CareerSnapshot postSnap) &&
                    postSnap != null && postSnap.WorldTime >= 0)
                {
                    store.ActiveLaunchWorldTime = postSnap.WorldTime;
                    storeDirty = true;
                    SaveStoreToDiskIfDirty(force: true);
                }
            }
            else if (pendingOp != null &&
                     (pendingOp.Kind == CareerLoadKind.RevertLaunch ||
                      pendingOp.Kind == CareerLoadKind.LoadSave ||
                      pendingOp.Kind == CareerLoadKind.Revert30s ||
                      pendingOp.Kind == CareerLoadKind.Revert3m ||
                      pendingOp.Kind == CareerLoadKind.Revert30m))
            {
                TryResolvePendingOperation(fromTick: false, fromSceneLoad: true);
            }
            else
            {
                // Resuming World from Home / Hub: restore saved pod pending science & ledger tokens
                // if SFS stripped custom stringVariables when deserializing rockets.
                CareerSnapshot resumeSnap = FindBestResumePodSnapshot();
                if (resumeSnap != null && SnapshotHasAnyPodData(resumeSnap) && !LiveWorldHasAnyPodData())
                {
                    RestorePodStatesFromSnapshot(resumeSnap, skipEarthLaunchpadPods: false, forceQueueIfNoRockets: true, trackPostRevertStabilization: true);
                }
                if (pendingPodRestoreSnap == null && activePostRevertPodSnap == null)
                    RecordTimelineIfNeeded(force: true);
            }

            if (CareerSafe.TryGetWorldTime(out double wt))
                lastTickWorldTime = wt;
        }

        public static void NotifyEnteredBuildScene()
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();
            awaitingPostLaunchCapture = false;

            if (pendingOp != null &&
                (pendingOp.Kind == CareerLoadKind.RevertBuild || pendingOp.Kind == CareerLoadKind.LoadSave))
            {
                TryResolvePendingOperation(fromTick: false, fromSceneLoad: true);
            }
            else if (pendingOp == null &&
                     lastResolvedOpKind == CareerLoadKind.RevertBuild &&
                     (Time.unscaledTime - lastResolvedOpRealtime) <= 30.0f &&
                     store.NamedSlots.TryGetValue("prelaunch", out CareerSnapshot postRevertPreSnap) &&
                     postRevertPreSnap != null)
            {
                string curSig = ComputeCurrentCareerSignature();
                string preSig = ComputeCareerSignature(postRevertPreSnap);
                if (!string.Equals(curSig, preSig, StringComparison.Ordinal))
                {
                    CareerLog.Warn("Build scene loaded stale state after RevertToBuild; restoring pre-launch state.");
                    ApplySnapshotToLiveState(postRevertPreSnap, "PostRevertToBuildSceneGuard");
                    CareerSafe.SyncLiveCareerStateToPersistentHolders();
                    CareerSafe.TryWritePersistentCareerStateToDisk("PostRevertToBuildSceneGuard");
                    NotifyPostSnapshotApplied();
                }
            }
            else if (pendingOp == null &&
                     IsSameAuthoritativeWorld() &&
                     !(lastResolvedOpKind == CareerLoadKind.RevertBuild && (Time.unscaledTime - lastResolvedOpRealtime) <= 30.0f))
            {
                CareerSnapshot persistentSnap = authoritativePersistentSnap;
                if (persistentSnap == null && store.NamedSlots != null)
                    store.NamedSlots.TryGetValue("persistent", out persistentSnap);

                if (persistentSnap != null)
                {
                    string curSig = ComputeCurrentCareerSignature();
                    string persSig = ComputeCareerSignature(persistentSnap);
                    if (!string.Equals(curSig, persSig, StringComparison.Ordinal) &&
                        string.Equals(persSig, authoritativePersistentSig, StringComparison.Ordinal))
                    {
                        CareerLog.Warn("Build scene loaded stale CareerState; restoring authoritative persistent state.");
                        ApplySnapshotToLiveState(persistentSnap, "HubToBuildPersistentGuard");
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                        CareerSafe.TryWritePersistentCareerStateToDisk("HubToBuildPersistentGuard");
                        NotifyPostSnapshotApplied();
                    }
                }
            }

            RecordTimelineIfNeeded(force: false);
        }

        public static void NotifyEnteredHubScene()
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();
            awaitingPostLaunchCapture = false;

            if (pendingOp == null &&
                !(lastResolvedOpKind == CareerLoadKind.RevertBuild && (Time.unscaledTime - lastResolvedOpRealtime) <= 30.0f) &&
                IsSameAuthoritativeWorld())
            {
                CareerSnapshot persistentSnap = authoritativePersistentSnap;
                if (persistentSnap == null && store.NamedSlots != null)
                    store.NamedSlots.TryGetValue("persistent", out persistentSnap);

                if (persistentSnap != null)
                {
                    string curSig = ComputeCurrentCareerSignature();
                    string persSig = ComputeCareerSignature(persistentSnap);
                    if (!string.Equals(curSig, persSig, StringComparison.Ordinal) &&
                        string.Equals(persSig, authoritativePersistentSig, StringComparison.Ordinal))
                    {
                        CareerLog.Warn("Hub scene loaded stale CareerState; restoring authoritative persistent state.");
                        ApplySnapshotToLiveState(persistentSnap, "WorldToHubPersistentGuard");
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                        CareerSafe.TryWritePersistentCareerStateToDisk("WorldToHubPersistentGuard");
                        NotifyPostSnapshotApplied();
                    }
                }
            }

            if (IsSameAuthoritativeWorld())
                RecordNamedSlot("persistent", saveNow: true);
        }

        public static void VerifyAuthoritativePersistentAfterManagerStart()
        {
            if (!CareerSafe.IsCareerActive() || applyingSnapshot || pendingOp != null) return;
            EnsureWorldStoreLoaded();
            if (!IsHubOrBuildSceneLoadedOrActive()) return;
            if (lastResolvedOpKind == CareerLoadKind.RevertBuild && (Time.unscaledTime - lastResolvedOpRealtime) <= 30.0f)
                return;

            if (IsSameAuthoritativeWorld())
            {
                CareerSnapshot persistentSnap = authoritativePersistentSnap;
                if (persistentSnap != null)
                {
                    string curSig = ComputeCurrentCareerSignature();
                    string persSig = ComputeCareerSignature(persistentSnap);
                    if (!string.Equals(curSig, persSig, StringComparison.Ordinal) &&
                        string.Equals(persSig, authoritativePersistentSig, StringComparison.Ordinal))
                    {
                        CareerLog.Warn("Hub/Build Manager.Start loaded stale CareerState; restoring authoritative persistent state.");
                        ApplySnapshotToLiveState(persistentSnap, "ManagerStartPersistentGuard");
                        CareerSafe.SyncLiveCareerStateToPersistentHolders();
                        CareerSafe.TryWritePersistentCareerStateToDisk("ManagerStartPersistentGuard");
                        NotifyPostSnapshotApplied();
                    }
                    else
                    {
                        SyncChallengesAndTimersFromSnapshot(persistentSnap);
                    }
                }
            }
            else if (CareerState.main != null && CareerState.main.state != null)
            {
                RecordNamedSlot("persistent", saveNow: true);
                MarkAuthoritativePersistentSaved();
            }
        }

        public static void RecordNamedSlot(string slotName, bool saveNow = false)
        {
            if (!CareerSafe.IsCareerActive() || string.IsNullOrEmpty(slotName)) return;
            EnsureWorldStoreLoaded();
            FlushMutableBuffers();

            CareerSnapshot snap = CaptureLiveSnapshot(slotName);
            if (snap == null) return;

            store.NamedSlots[slotName] = snap;

            // Never place pre-deduction "prelaunch" onto the in-flight timeline, or an early
            // Revert 30s/3m right after launch could restore launch-cost-free Funds.
            if (snap.WorldTime >= 0 && !string.Equals(slotName, "prelaunch", StringComparison.OrdinalIgnoreCase))
                AppendToTimeline(snap);

            storeDirty = true;
            if (saveNow)
                SaveStoreToDiskIfDirty(force: true);
        }

        public static void RecordTimelineIfNeeded(bool force = false)
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();

            if (!force &&
                (pendingOp != null ||
                 pendingPodRestoreSnap != null ||
                 (activePostRevertPodSnap != null && Time.unscaledTime <= activePostRevertUntilRealtime)))
            {
                return;
            }

            if (force && pendingOp == null && pendingPodRestoreSnap == null &&
                activePostRevertPodSnap != null && Time.unscaledTime <= activePostRevertUntilRealtime)
            {
                TryStabilizePostRevertPodsIfNeeded();
                activePostRevertPodSnap = null;
                activePostRevertUntilRealtime = -100f;
            }

            FlushMutableBuffers();
            bool hasWt = CareerSafe.TryGetWorldTime(out double wt);
            double effectiveWt = hasWt ? wt : -1.0;

            string curSig = ComputeCurrentFullSignature();
            if (!force)
            {
                if (hasWt)
                {
                    bool sigChanged = !string.Equals(curSig, lastSampleSig, StringComparison.Ordinal);
                    bool timeMovedEnough = lastSampleWorldTime < 0 ||
                                           wt < lastSampleWorldTime - 0.1 ||
                                           (wt - lastSampleWorldTime) >= 1.5 ||
                                           (sigChanged && (wt - lastSampleWorldTime) >= 0.2);
                    if (!timeMovedEnough && !sigChanged)
                        return;
                    if (!sigChanged && (Time.unscaledTime - lastTimelineSampleRealtime) < 0.8f)
                        return;
                }
                else
                {
                    if (string.Equals(curSig, lastSampleSig, StringComparison.Ordinal))
                        return;
                }
            }

            CareerSnapshot snap = CaptureLiveSnapshot("timeline", effectiveWt);
            if (snap == null) return;

            lastSampleSig = curSig;
            lastTimelineSampleRealtime = Time.unscaledTime;
            if (hasWt)
                lastSampleWorldTime = wt;

            AppendToTimeline(snap);
            storeDirty = true;
        }

        public static void TickInWorld()
        {
            if (!CareerSafe.IsCareerActive() || applyingSnapshot) return;
            EnsureWorldStoreLoaded();

            if (pendingOp != null)
                TryResolvePendingOperation(fromTick: true);

            if (pendingPodRestoreSnap != null)
            {
                if (Time.unscaledTime > pendingPodRestoreDeadlineRealtime)
                {
                    pendingPodRestoreSnap = null;
                }
                else if (RestorePodStatesFromSnapshot(pendingPodRestoreSnap, pendingPodRestoreSkipLaunchpad, forceQueueIfNoRockets: false, trackPostRevertStabilization: true))
                {
                    pendingPodRestoreSnap = null;
                    lastSampleSig = ComputeCurrentFullSignature();
                    NotifyPostSnapshotApplied();
                }
            }

            if (pendingOp == null && pendingPodRestoreSnap == null && activePostRevertPodSnap != null)
                TryStabilizePostRevertPodsIfNeeded();

            if (CareerSafe.TryGetWorldTime(out double wt))
            {
                if (lastTickWorldTime >= 0 && wt < lastTickWorldTime - 0.8)
                {
                    bool justLoadedSave = lastResolvedOpKind == CareerLoadKind.LoadSave &&
                                          (Time.unscaledTime - lastResolvedOpRealtime) <= 3.0f;

                    if (!justLoadedSave)
                    {
                        CareerSnapshot match = FindBestTimelineSnapshot(wt, respectLaunchFloor: true);
                        if (match != null)
                        {
                            string curSig = ComputeCurrentCareerSignature();
                            string matchSig = ComputeCareerSignature(match);
                            bool mismatch = !string.Equals(curSig, matchSig, StringComparison.Ordinal);
                            bool podMismatch = match.HasPodStates &&
                                !string.Equals(ComputeLivePodStatesSignature(), ComputePodStatesSignature(match.PodStates), StringComparison.Ordinal);
                            bool noRecentSetState = (Time.unscaledTime - lastSetStateRealtime) > 2.0f;

                            if (noRecentSetState || mismatch || podMismatch)
                            {
                                CareerLog.Warn(string.Format(CultureInfo.InvariantCulture,
                                    "Detected WorldTime rollback ({0:0.0}s -> {1:0.0}s) — restoring Career snapshot at T={2:0.0}s.",
                                    lastTickWorldTime, wt, match.WorldTime));
                                ClearAuthoritativePersistent();
                                CapturePreRevertRocketIds();
                                postRevertGraceUntilRealtime = Math.Max(postRevertGraceUntilRealtime, Time.unscaledTime + 2.5f);
                                ApplySnapshotToLiveState(match, "WorldTimeRollbackWatchdog");
                                PruneTimelineAfter(wt + 0.25);
                                NotifyPostSnapshotApplied();
                            }
                            else
                            {
                                PruneTimelineAfter(wt + 0.25);
                            }
                        }
                        else
                        {
                            PruneTimelineAfter(wt + 0.25);
                        }
                    }
                    else
                    {
                        PruneTimelineAfter(wt + 0.25);
                    }
                }
                lastTickWorldTime = wt;
            }

            RecordTimelineIfNeeded(force: false);
            SaveStoreToDiskIfDirty(force: false);
        }

        private static bool IsHubOrBuildSceneLoadedOrActive()
        {
            try
            {
                Scene active = SceneManager.GetActiveScene();
                if (active.IsValid() && !string.IsNullOrEmpty(active.name) &&
                    (active.name.IndexOf("Hub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     active.name.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;

                Scene hub = SceneManager.GetSceneByName("Hub_PC");
                if (hub.IsValid() && hub.isLoaded) return true;
                Scene build = SceneManager.GetSceneByName("Build_PC");
                if (build.IsValid() && build.isLoaded) return true;
            }
            catch { }
            return false;
        }

        public static void OnCareerStateSetPrefix(ref WorldSave.CareerState state)
        {
            if (state != null && !applyingSnapshot)
                state = CareerSafe.DeepCloneCareerState(state);

            if (applyingSnapshot || pendingOp != null || !CareerSafe.IsCareerActive())
                return;

            EnsureWorldStoreLoaded();
            if (IsSameAuthoritativeWorld() &&
                !(lastResolvedOpKind == CareerLoadKind.RevertBuild && (Time.unscaledTime - lastResolvedOpRealtime) <= 10.0f) &&
                IsHubOrBuildSceneLoadedOrActive())
            {
                string incomingSig = ComputeCareerSignature(state);
                if (!string.Equals(incomingSig, authoritativePersistentSig, StringComparison.Ordinal))
                {
                    CareerLog.Warn("Intercepted stale CareerState.SetState in Hub/Build transition; preserving authoritative persistent state.");
                    state = new WorldSave.CareerState
                    {
                        funds = authoritativePersistentSnap.Funds,
                        unlocked_Parts = authoritativePersistentSnap.UnlockedParts != null
                            ? new List<string>(authoritativePersistentSnap.UnlockedParts)
                            : new List<string>(),
                        unlocked_Upgrades = authoritativePersistentSnap.UnlockedUpgrades != null
                            ? new List<string>(authoritativePersistentSnap.UnlockedUpgrades)
                            : new List<string>()
                    };
                    pendingPostSetStateAuthSnap = authoritativePersistentSnap;
                }
            }
        }

        public static void OnCareerStateSetPostfix(WorldSave.CareerState state)
        {
            if (!CareerSafe.IsCareerActive()) return;

            if (pendingPostSetStateAuthSnap != null)
            {
                CareerSnapshot snap = pendingPostSetStateAuthSnap;
                pendingPostSetStateAuthSnap = null;
                try
                {
                    SyncChallengesAndTimersFromSnapshot(snap);
                    CareerSafe.SyncLiveCareerStateToPersistentHolders();
                }
                catch { }
            }

            string sig = ComputeCareerSignature(state);
            lastSetStateRealtime = Time.unscaledTime;
            lastSetStateCareerSig = sig;

            if (pendingOp != null && (Time.unscaledTime - pendingOp.StartedRealtime) <= PendingOperationTimeoutSec)
            {
                pendingOp.SawSetState = true;
                if (!string.Equals(sig, pendingOp.PreCareerSignature, StringComparison.Ordinal))
                    pendingOp.SawSetStateDistinct = true;
            }
        }

        public static void DeepCloneWorldSaveCareer(object worldSave)
        {
            if (worldSave == null || !CareerSafe.IsCareerActive()) return;
            try
            {
                Type wsType = worldSave.GetType();
                FieldInfo careerField = AccessTools.Field(wsType, "career");
                if (careerField == null) return;

                WorldSave.CareerState cs = careerField.GetValue(worldSave) as WorldSave.CareerState;
                if (cs != null)
                    careerField.SetValue(worldSave, CareerSafe.DeepCloneCareerState(cs));
            }
            catch { }
        }

        private static void CapturePreRevertRocketIds()
        {
            preRevertRocketIds.Clear();
            restoredCommandPodInstanceIds.Clear();
            lastObservedWorldPodKey = "";
            if (!IsWorldSceneActive()) return;
            try
            {
                Rocket[] cur = UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None);
                if (cur != null)
                {
                    foreach (Rocket r in cur)
                    {
                        if (r != null)
                            preRevertRocketIds.Add(r.GetInstanceID());
                    }
                }
            }
            catch { }
        }

        public static void BeginRevertOrLoad(CareerLoadKind kind, string slotName = null)
        {
            if (!CareerSafe.IsCareerActive()) return;
            EnsureWorldStoreLoaded();

            if (kind == CareerLoadKind.None) return;

            if (pendingOp != null && (Time.unscaledTime - pendingOp.StartedRealtime) <= 5.0f)
            {
                bool existingIsRevert = pendingOp.Kind == CareerLoadKind.Revert30s ||
                                        pendingOp.Kind == CareerLoadKind.Revert3m ||
                                        pendingOp.Kind == CareerLoadKind.Revert30m ||
                                        pendingOp.Kind == CareerLoadKind.RevertLaunch ||
                                        pendingOp.Kind == CareerLoadKind.RevertBuild;
                if (existingIsRevert && kind == CareerLoadKind.LoadSave)
                {
                    CareerLog.Info("Ignoring nested LoadSave during active " + pendingOp.Kind + " operation.");
                    return;
                }
                if (pendingOp.Kind == CareerLoadKind.LoadSave && kind == CareerLoadKind.LoadSave &&
                    !string.IsNullOrEmpty(pendingOp.SlotName) && string.IsNullOrEmpty(slotName))
                {
                    return;
                }
                if (pendingOp.Kind == kind && string.Equals(pendingOp.SlotName ?? "", slotName ?? "", StringComparison.OrdinalIgnoreCase))
                    return;
            }

            ClearAuthoritativePersistent();
            postRevertGraceUntilRealtime = Time.unscaledTime + 2.5f;
            CapturePreRevertRocketIds();

            CareerSafe.TryGetWorldTime(out double wt);
            pendingOp = new PendingLoadOperation
            {
                Kind = kind,
                SlotName = slotName,
                PreWorldTime = wt,
                PreCareerSignature = ComputeCurrentCareerSignature(),
                PreFullSignature = ComputeCurrentFullSignature(),
                SawSetState = false,
                SawSetStateDistinct = false,
                StartedRealtime = Time.unscaledTime
            };
            CareerLog.Info("Tracking " + kind + (string.IsNullOrEmpty(slotName) ? "" : " (" + slotName + ")") + " from T=" + wt.ToString("0.0", CultureInfo.InvariantCulture) + "s");
        }

        public static void EndRevertOrLoad(bool fromSceneLoad = false)
        {
            if (!CareerSafe.IsCareerActive()) return;
            TryResolvePendingOperation(fromTick: false, fromSceneLoad: fromSceneLoad);
        }

        private static void TryResolvePendingOperation(bool fromTick, bool fromSceneLoad = false)
        {
            PendingLoadOperation op = pendingOp;
            if (op == null) return;

            float age = Time.unscaledTime - op.StartedRealtime;
            if (age > PendingOperationTimeoutSec)
            {
                pendingOp = null;
                return;
            }

            CareerSafe.TryGetWorldTime(out double curTime);

            if (op.Kind == CareerLoadKind.Revert30s || op.Kind == CareerLoadKind.Revert3m || op.Kind == CareerLoadKind.Revert30m)
            {
                bool timeRolledBack = op.PreWorldTime >= 0 && curTime < op.PreWorldTime - 0.25;
                if (!timeRolledBack && !fromSceneLoad)
                {
                    if (!op.SawSetState && age < 4.5f)
                        return;
                    if (op.SawSetState && age < 0.8f)
                        return;
                    if (!op.SawSetState)
                    {
                        pendingOp = null;
                        return;
                    }
                }

                double rollbackSec = op.Kind == CareerLoadKind.Revert30m
                    ? 1800.0
                    : (op.Kind == CareerLoadKind.Revert3m ? 180.0 : 30.0);

                double floorTime = (store.ActiveLaunchWorldTime >= 0 && op.PreWorldTime >= store.ActiveLaunchWorldTime - 0.5)
                    ? store.ActiveLaunchWorldTime
                    : 0.0;

                double targetTime = timeRolledBack
                    ? curTime
                    : Math.Max(floorTime, op.PreWorldTime - rollbackSec);

                CareerSnapshot match = FindBestTimelineSnapshot(targetTime, respectLaunchFloor: true);
                if (match != null)
                {
                    string matchSig = ComputeCareerSignature(match);
                    string curCareerSig = ComputeCurrentCareerSignature();

                    if (!string.Equals(matchSig, curCareerSig, StringComparison.Ordinal) &&
                        (!op.SawSetState || Math.Abs(match.WorldTime - targetTime) <= 20.0 || timeRolledBack))
                    {
                        CareerLog.Info(string.Format(CultureInfo.InvariantCulture,
                            "{0}: Restoring Career timeline snapshot T={1:0.0}s (curWorldTime={2:0.0}s).",
                            op.Kind, match.WorldTime, curTime));
                        ApplySnapshotToLiveState(match, op.Kind.ToString());
                    }
                    else
                    {
                        SyncChallengesAndTimersFromSnapshot(match);
                    }
                }

                if (timeRolledBack)
                {
                    PruneTimelineAfter(curTime + 0.25);
                    lastTickWorldTime = curTime;
                }

                lastResolvedOpKind = op.Kind;
                lastResolvedOpRealtime = Time.unscaledTime;
                pendingOp = null;
                NotifyPostSnapshotApplied();
                return;
            }

            if (op.Kind == CareerLoadKind.RevertLaunch)
            {
                bool timeRolledBack = op.PreWorldTime >= 0 && curTime < op.PreWorldTime - 0.25;
                if (!fromSceneLoad && !op.SawSetState && !timeRolledBack)
                {
                    if (age < 4.5f) return;
                    pendingOp = null;
                    return;
                }

                CareerSnapshot postLaunch;
                if (store.NamedSlots.TryGetValue("postlaunch", out postLaunch) && postLaunch != null)
                {
                    bool launchAligned = postLaunch.WorldTime < 0 || curTime < 0 ||
                                         Math.Abs(curTime - postLaunch.WorldTime) <= 20.0 || !op.SawSetState;
                    if (launchAligned)
                    {
                        string curSig = ComputeCurrentCareerSignature();
                        string postSig = ComputeCareerSignature(postLaunch);
                        if (!string.Equals(curSig, postSig, StringComparison.Ordinal))
                        {
                            CareerLog.Info("RevertToLaunch: Enforcing post-launch Funds, Science, Missions, and VAB state.");
                            ApplySnapshotToLiveState(postLaunch, "RevertToLaunch");
                        }
                        else
                        {
                            SyncChallengesAndTimersFromSnapshot(postLaunch);
                        }
                    }
                }

                if (curTime >= 0)
                {
                    PruneTimelineAfter(curTime + 0.25);
                    lastTickWorldTime = curTime;
                }

                lastResolvedOpKind = op.Kind;
                lastResolvedOpRealtime = Time.unscaledTime;
                pendingOp = null;
                NotifyPostSnapshotApplied();
                return;
            }

            if (op.Kind == CareerLoadKind.RevertBuild)
            {
                if (!fromSceneLoad && age < 1.5f)
                {
                    Scene active = SceneManager.GetActiveScene();
                    string sceneName = active.IsValid() ? (active.name ?? "") : "";
                    if (sceneName.IndexOf("Build", StringComparison.OrdinalIgnoreCase) < 0)
                        return;
                }

                CareerSnapshot preLaunch;
                if (store.NamedSlots.TryGetValue("prelaunch", out preLaunch) && preLaunch != null)
                {
                    string curSig = ComputeCurrentCareerSignature();
                    string preSig = ComputeCareerSignature(preLaunch);
                    if (!string.Equals(curSig, preSig, StringComparison.Ordinal))
                    {
                        CareerLog.Info("RevertToBuild: Restoring pre-launch Funds, Science, Missions, and VAB state.");
                        ApplySnapshotToLiveState(preLaunch, "RevertToBuild");
                    }
                    else
                    {
                        SyncChallengesAndTimersFromSnapshot(preLaunch);
                    }
                }

                lastResolvedOpKind = op.Kind;
                lastResolvedOpRealtime = Time.unscaledTime;
                pendingOp = null;

                CareerSafe.SyncLiveCareerStateToPersistentHolders();
                CareerSafe.TryWritePersistentCareerStateToDisk("PostRevertToBuild");
                NotifyPostSnapshotApplied();
                return;
            }

            if (op.Kind == CareerLoadKind.LoadSave)
            {
                if (!fromSceneLoad && !op.SawSetState && age < 1.2f && op.PreWorldTime >= 0 && Math.Abs(curTime - op.PreWorldTime) < 0.2)
                    return;

                string key = !string.IsNullOrEmpty(op.SlotName) ? NormalizeSlotKey(op.SlotName) : null;
                CareerSnapshot qsSnap = null;
                if (!string.IsNullOrEmpty(key))
                {
                    if (!store.NamedSlots.TryGetValue("quicksave:" + key, out qsSnap) &&
                        !store.NamedSlots.TryGetValue(key, out qsSnap) &&
                        string.Equals(key, "persistent", StringComparison.OrdinalIgnoreCase))
                    {
                        store.NamedSlots.TryGetValue("persistent", out qsSnap);
                    }
                }

                if (qsSnap != null)
                {
                    string curSig = ComputeCurrentCareerSignature();
                    string snapSig = ComputeCareerSignature(qsSnap);
                    bool timeMatches = qsSnap.WorldTime < 0 || curTime < 0 || Math.Abs(curTime - qsSnap.WorldTime) <= 5.0;

                    if ((!op.SawSetState || timeMatches) && !string.Equals(curSig, snapSig, StringComparison.Ordinal))
                    {
                        CareerLog.Info("LoadSave (" + key + "): Syncing exact saved Career state.");
                        ApplySnapshotToLiveState(qsSnap, "QuickloadSync:" + key);
                    }
                    else if (string.Equals(curSig, snapSig, StringComparison.Ordinal))
                    {
                        SyncChallengesAndTimersFromSnapshot(qsSnap);
                    }
                    else
                    {
                        ResetRuntimeCachesAfterExternalLoad();
                    }
                }
                else
                {
                    CareerSnapshot timeMatch = curTime >= 0 ? FindBestTimelineSnapshot(curTime, respectLaunchFloor: false) : null;
                    if (timeMatch != null && Math.Abs(timeMatch.WorldTime - curTime) <= 3.0)
                    {
                        string curSig = ComputeCurrentCareerSignature();
                        string matchSig = ComputeCareerSignature(timeMatch);
                        if (!op.SawSetState && !string.Equals(curSig, matchSig, StringComparison.Ordinal))
                            ApplySnapshotToLiveState(timeMatch, "LoadSaveTimelineFallback");
                        else if (string.Equals(curSig, matchSig, StringComparison.Ordinal))
                            SyncChallengesAndTimersFromSnapshot(timeMatch);
                        else
                            ResetRuntimeCachesAfterExternalLoad();
                    }
                    else
                    {
                        ResetRuntimeCachesAfterExternalLoad();
                    }
                }

                if (curTime >= 0)
                {
                    if (op.PreWorldTime >= 0 && curTime < op.PreWorldTime - 0.5)
                    {
                        PruneTimelineAfter(curTime + 0.25);
                        if (store.ActiveLaunchWorldTime > curTime + 1.0)
                        {
                            store.ActiveLaunchWorldTime = -1.0;
                            storeDirty = true;
                        }
                    }
                    lastTickWorldTime = curTime;
                }

                lastResolvedOpKind = op.Kind;
                lastResolvedOpRealtime = Time.unscaledTime;
                pendingOp = null;
                NotifyPostSnapshotApplied();
            }
        }

        private static void ResetRuntimeCachesAfterExternalLoad()
        {
            CareerMissions.ClearRuntimeState();
            CareerExperiments.ClearRuntimeState();
            PodLedger.ClearRuntimeState();
            CareerChallenges.SyncRepeatableCompletionFlags();
        }

        public static string NormalizeSlotKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "default";
            string trimmed = raw.Trim();
            try
            {
                if (trimmed.IndexOf(Path.DirectorySeparatorChar) >= 0 || trimmed.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
                    trimmed = Path.GetFileName(trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            catch { }
            return string.IsNullOrEmpty(trimmed) ? "default" : trimmed;
        }

        private static void NotifyPostSnapshotApplied()
        {
            try
            {
                Action handler = OnPostSnapshotApplied;
                if (handler != null) handler();
            }
            catch (Exception e)
            {
                CareerLog.Warn("OnPostSnapshotApplied warning: " + e.Message);
            }
        }

        private static CareerSnapshot CaptureLiveSnapshot(string tag, double? forcedWorldTime = null)
        {
            if (CareerState.main == null || CareerState.main.state == null) return null;

            double wt;
            if (forcedWorldTime.HasValue)
                wt = forcedWorldTime.Value;
            else if (!CareerSafe.TryGetWorldTime(out wt))
                wt = -1.0;

            bool hasPodStates = false;
            List<PodStateSnapshot> capturedPods;
            if (IsWorldSceneActive() && pendingOp == null && pendingPodRestoreSnap == null)
            {
                capturedPods = CaptureLiveWorldPodStates(assignMissingIds: true);
                hasPodStates = true;
                lastKnownHasPodStates = true;
                lastKnownWorldPodStates = ClonePodStates(capturedPods);
            }
            else
            {
                hasPodStates = lastKnownHasPodStates;
                capturedPods = ClonePodStates(lastKnownWorldPodStates);
            }

            var cs = CareerState.main.state;
            var snap = new CareerSnapshot
            {
                WorldTime = wt,
                UtcTicks = DateTime.UtcNow.Ticks,
                Tag = tag ?? "timeline",
                Funds = cs.funds,
                UnlockedParts = cs.unlocked_Parts != null ? new List<string>(cs.unlocked_Parts) : new List<string>(),
                UnlockedUpgrades = cs.unlocked_Upgrades != null ? new List<string>(cs.unlocked_Upgrades) : new List<string>(),
                CompleteChallenges = (LogManager.main != null && LogManager.main.completeChallenges != null)
                    ? new List<string>(LogManager.main.completeChallenges)
                    : new List<string>(),
                ExperimentHoldTimers = CareerExperiments.ExportHoldTimersSnapshot(),
                HasPodStates = hasPodStates,
                PodStates = capturedPods
            };
            return snap;
        }

        private static void ApplySnapshotToLiveState(CareerSnapshot snap, string reason)
        {
            if (snap == null || CareerState.main == null) return;

            applyingSnapshot = true;
            try
            {
                var restored = new WorldSave.CareerState
                {
                    funds = snap.Funds,
                    unlocked_Parts = snap.UnlockedParts != null ? new List<string>(snap.UnlockedParts) : new List<string>(),
                    unlocked_Upgrades = snap.UnlockedUpgrades != null ? new List<string>(snap.UnlockedUpgrades) : new List<string>()
                };

                CareerState.main.SetState(restored);
                SyncChallengesAndTimersFromSnapshot(snap);

                lastSampleSig = ComputeCurrentFullSignature();
                lastSetStateCareerSig = ComputeCurrentCareerSignature();
                lastSetStateRealtime = Time.unscaledTime;

                CareerLog.Info(string.Format(CultureInfo.InvariantCulture,
                    "Applied CareerSnapshot ({0}) at T={1:0.0}s: Funds={2}, Upgrades={3}, Challenges={4}, Pods={5}",
                    reason, snap.WorldTime, CareerEconomy.FormatFunds(restored.funds),
                    restored.unlocked_Upgrades.Count,
                    snap.CompleteChallenges != null ? snap.CompleteChallenges.Count : 0,
                    snap.HasPodStates && snap.PodStates != null ? snap.PodStates.Count : -1));
            }
            finally
            {
                applyingSnapshot = false;
            }
        }

        private static void SyncChallengesAndTimersFromSnapshot(CareerSnapshot snap)
        {
            if (snap == null) return;

            if (LogManager.main != null && LogManager.main.completeChallenges != null && snap.CompleteChallenges != null)
            {
                LogManager.main.completeChallenges.Clear();
                foreach (string c in snap.CompleteChallenges)
                {
                    if (!string.IsNullOrEmpty(c) && !LogManager.main.completeChallenges.Contains(c))
                        LogManager.main.completeChallenges.Add(c);
                }
            }

            CareerMissions.ClearRuntimeState();
            CareerExperiments.RestoreHoldTimersSnapshot(snap.ExperimentHoldTimers);
            PodLedger.ClearRuntimeState();
            CareerChallenges.SyncRepeatableCompletionFlags();
            RestorePodStatesFromSnapshot(snap, skipEarthLaunchpadPods: false, forceQueueIfNoRockets: true);
        }

        private struct LivePodEntry
        {
            public Rocket Rocket;
            public int RocketIndex;
            public Part Pod;
            public int PodIndexInRocket;
            public bool IsActiveRocket;
            public string PodId;
            public string PartName;
            public string RocketName;
            public string PlanetName;
            public double LocX;
            public double LocY;
            public bool IsEarthLaunchpad;
        }

        private static bool IsWorldSceneActive()
        {
            try
            {
                Scene active = SceneManager.GetActiveScene();
                if (!active.IsValid() || string.IsNullOrEmpty(active.name)) return false;
                return active.name.IndexOf("World", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static List<PodStateSnapshot> ClonePodStates(IEnumerable<PodStateSnapshot> source)
        {
            var copy = new List<PodStateSnapshot>();
            if (source == null) return copy;
            foreach (PodStateSnapshot p in source)
            {
                if (p == null) continue;
                copy.Add(new PodStateSnapshot
                {
                    PodId = p.PodId ?? "",
                    PartName = p.PartName ?? "",
                    RocketName = p.RocketName ?? "",
                    RocketIndex = p.RocketIndex,
                    PodIndexInRocket = p.PodIndexInRocket,
                    IsActiveRocket = p.IsActiveRocket,
                    PlanetName = p.PlanetName ?? "",
                    LocX = p.LocX,
                    LocY = p.LocY,
                    PendingSciRaw = p.PendingSciRaw ?? "",
                    LedgerRaw = p.LedgerRaw ?? ""
                });
            }
            return copy;
        }

        private static List<PodStateSnapshot> CaptureLiveWorldPodStates(bool assignMissingIds)
        {
            var list = new List<PodStateSnapshot>();
            Rocket active = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            Rocket[] rockets = UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None);
            if (rockets == null || rockets.Length == 0)
                return list;

            for (int ri = 0; ri < rockets.Length; ri++)
            {
                Rocket r = rockets[ri];
                if (r == null) continue;
                bool isActive = ReferenceEquals(r, active);

                string planetName = "";
                double locX = 0.0, locY = 0.0;
                if (r.location != null && r.location.Value != null)
                {
                    Location loc = r.location.Value;
                    if (loc.planet != null)
                        planetName = string.IsNullOrEmpty(loc.planet.codeName) ? (loc.planet.DisplayName ?? "") : loc.planet.codeName;
                    locX = loc.position.x;
                    locY = loc.position.y;
                }

                List<Part> pods = PodLedger.GetCommandPods(r);
                for (int pi = 0; pi < pods.Count; pi++)
                {
                    Part pod = pods[pi];
                    if (pod == null) continue;
                    string podId = assignMissingIds ? PodLedger.GetOrCreatePodId(pod) : PodLedger.GetRawPodId(pod);
                    string pendingRaw = ScienceSystem.GetRawPendingScience(pod);
                    string ledgerRaw = PodLedger.GetRawPodLedger(pod);

                    list.Add(new PodStateSnapshot
                    {
                        PodId = podId ?? "",
                        PartName = pod.name ?? "",
                        RocketName = r.name ?? "",
                        RocketIndex = ri,
                        PodIndexInRocket = pi,
                        IsActiveRocket = isActive,
                        PlanetName = planetName,
                        LocX = locX,
                        LocY = locY,
                        PendingSciRaw = pendingRaw ?? "",
                        LedgerRaw = ledgerRaw ?? ""
                    });
                }
            }
            return list;
        }

        private static void SeedLastKnownPodStatesFromStore()
        {
            lastKnownHasPodStates = false;
            lastKnownWorldPodStates.Clear();
            if (store == null) return;

            CareerSnapshot best = null;
            if (store.NamedSlots != null &&
                store.NamedSlots.TryGetValue("persistent", out CareerSnapshot pers) &&
                pers != null && pers.HasPodStates)
            {
                best = pers;
            }
            if (best == null && store.Timeline != null)
            {
                for (int i = store.Timeline.Count - 1; i >= 0; i--)
                {
                    CareerSnapshot t = store.Timeline[i];
                    if (t != null && t.HasPodStates)
                    {
                        best = t;
                        break;
                    }
                }
            }

            if (best != null && best.HasPodStates)
            {
                lastKnownHasPodStates = true;
                lastKnownWorldPodStates = ClonePodStates(best.PodStates);
            }
        }

        private static CareerSnapshot FindBestResumePodSnapshot()
        {
            if (store == null) return null;
            CareerSafe.TryGetWorldTime(out double curTime);

            CareerSnapshot pers = null;
            if (store.NamedSlots != null)
                store.NamedSlots.TryGetValue("persistent", out pers);
            if (pers != null && !pers.HasPodStates)
                pers = null;

            CareerSnapshot timeline = curTime >= 0 ? FindBestTimelineSnapshot(curTime, respectLaunchFloor: false) : null;
            if (timeline != null && !timeline.HasPodStates)
                timeline = null;

            if (pers != null && timeline != null)
            {
                bool persClose = pers.WorldTime < 0 || curTime < 0 || Math.Abs(pers.WorldTime - curTime) <= 5.0;
                bool tlClose = curTime >= 0 && Math.Abs(timeline.WorldTime - curTime) <= 5.0;
                if (tlClose && (!persClose || timeline.UtcTicks > pers.UtcTicks))
                    return timeline;
                return pers;
            }

            return pers ?? timeline;
        }

        private static bool SnapshotHasAnyPodData(CareerSnapshot snap)
        {
            if (snap == null || !snap.HasPodStates || snap.PodStates == null) return false;
            foreach (PodStateSnapshot p in snap.PodStates)
            {
                if (p == null) continue;
                if (!string.IsNullOrEmpty(p.PendingSciRaw) || !string.IsNullOrEmpty(p.LedgerRaw))
                    return true;
            }
            return false;
        }

        private static bool LiveWorldHasAnyPodData()
        {
            if (!IsWorldSceneActive()) return false;
            foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None))
            {
                if (r == null) continue;
                foreach (Part pod in PodLedger.GetCommandPods(r))
                {
                    if (!string.IsNullOrEmpty(ScienceSystem.GetRawPendingScience(pod)) ||
                        !string.IsNullOrEmpty(PodLedger.GetRawPodLedger(pod)))
                        return true;
                }
            }
            return false;
        }

        private static List<Rocket> FilterLiveRocketsForRestore(Rocket[] rockets)
        {
            var result = new List<Rocket>();
            if (rockets == null || rockets.Length == 0) return result;

            bool hasNewRocketInstance = false;
            if (preRevertRocketIds.Count > 0)
            {
                for (int i = 0; i < rockets.Length; i++)
                {
                    Rocket r = rockets[i];
                    if (r != null && !preRevertRocketIds.Contains(r.GetInstanceID()))
                    {
                        hasNewRocketInstance = true;
                        break;
                    }
                }
            }

            for (int i = 0; i < rockets.Length; i++)
            {
                Rocket r = rockets[i];
                if (r == null) continue;
                if (hasNewRocketInstance && preRevertRocketIds.Contains(r.GetInstanceID()))
                    continue;
                result.Add(r);
            }
            return result;
        }

        private static string BuildLiveCommandPodInstanceKey(List<Rocket> rockets, out bool anyUnrestoredPod)
        {
            anyUnrestoredPod = false;
            if (rockets == null || rockets.Count == 0) return "";
            var parts = new List<string>();
            for (int ri = 0; ri < rockets.Count; ri++)
            {
                Rocket r = rockets[ri];
                if (r == null) continue;
                int rid = r.GetInstanceID();
                foreach (Part pod in PodLedger.GetCommandPods(r))
                {
                    if (pod == null) continue;
                    int pid = pod.GetInstanceID();
                    if (!restoredCommandPodInstanceIds.Contains(pid))
                        anyUnrestoredPod = true;
                    parts.Add(rid + ":" + pid);
                }
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join("|", parts.ToArray());
        }

        public static void TryStabilizePostRevertPodsIfNeeded()
        {
            if (activePostRevertPodSnap == null) return;
            if (Time.unscaledTime > activePostRevertUntilRealtime)
            {
                activePostRevertPodSnap = null;
                activePostRevertUntilRealtime = -100f;
                return;
            }
            if (!IsWorldSceneActive()) return;

            Rocket[] rawRockets = UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None);
            List<Rocket> rockets = FilterLiveRocketsForRestore(rawRockets);
            if (rockets.Count == 0) return;

            bool anyUnrestoredPod;
            string curKey = BuildLiveCommandPodInstanceKey(rockets, out anyUnrestoredPod);
            if (string.IsNullOrEmpty(curKey)) return;

            bool keyChanged = !string.Equals(curKey, lastObservedWorldPodKey, StringComparison.Ordinal);
            bool dataWipedInPlace = SnapshotHasAnyPodData(activePostRevertPodSnap) && !LiveWorldHasAnyPodData();

            if (anyUnrestoredPod || keyChanged || dataWipedInPlace)
            {
                if (RestorePodStatesFromSnapshot(activePostRevertPodSnap, activePostRevertSkipLaunchpad, forceQueueIfNoRockets: false, trackPostRevertStabilization: false))
                {
                    lastSampleSig = ComputeCurrentFullSignature();
                    NotifyPostSnapshotApplied();
                }
            }
        }

        private static bool RestorePodStatesFromSnapshot(CareerSnapshot snap, bool skipEarthLaunchpadPods, bool forceQueueIfNoRockets, bool trackPostRevertStabilization = true)
        {
            if (snap == null || !snap.HasPodStates)
                return true;

            if (!IsWorldSceneActive())
                return true;

            if (trackPostRevertStabilization)
            {
                activePostRevertPodSnap = snap;
                activePostRevertSkipLaunchpad = skipEarthLaunchpadPods;
                activePostRevertUntilRealtime = Math.Max(activePostRevertUntilRealtime, Time.unscaledTime + 2.5f);
            }

            Rocket[] rawRockets = UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None);
            List<Rocket> rockets = FilterLiveRocketsForRestore(rawRockets);
            if (rockets.Count == 0)
            {
                if (forceQueueIfNoRockets && snap.PodStates != null && snap.PodStates.Count > 0)
                {
                    pendingPodRestoreSnap = snap;
                    pendingPodRestoreSkipLaunchpad = skipEarthLaunchpadPods;
                    pendingPodRestoreDeadlineRealtime = Time.unscaledTime + 6.0f;
                }
                return false;
            }

            Rocket active = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            var livePods = new List<LivePodEntry>();
            for (int ri = 0; ri < rockets.Count; ri++)
            {
                Rocket r = rockets[ri];
                if (r == null) continue;
                bool isActive = ReferenceEquals(r, active);

                Location loc = r.location != null ? r.location.Value : null;
                string planetName = "";
                double locX = 0.0, locY = 0.0;
                bool isEarthLaunchpad = false;
                if (loc != null)
                {
                    if (loc.planet != null)
                        planetName = string.IsNullOrEmpty(loc.planet.codeName) ? (loc.planet.DisplayName ?? "") : loc.planet.codeName;
                    locX = loc.position.x;
                    locY = loc.position.y;
                    isEarthLaunchpad = string.Equals(planetName, "Earth", StringComparison.OrdinalIgnoreCase) &&
                                       ScienceSystem.GetAgl(loc) < 60.0 &&
                                       loc.velocity.magnitude < 5.0;
                }

                List<Part> pods = PodLedger.GetCommandPods(r);
                for (int pi = 0; pi < pods.Count; pi++)
                {
                    Part pod = pods[pi];
                    if (pod == null) continue;
                    livePods.Add(new LivePodEntry
                    {
                        Rocket = r,
                        RocketIndex = ri,
                        Pod = pod,
                        PodIndexInRocket = pi,
                        IsActiveRocket = isActive,
                        PodId = PodLedger.GetRawPodId(pod),
                        PartName = pod.name ?? "",
                        RocketName = r.name ?? "",
                        PlanetName = planetName,
                        LocX = locX,
                        LocY = locY,
                        IsEarthLaunchpad = isEarthLaunchpad
                    });
                }
            }

            if (livePods.Count == 0)
            {
                if (forceQueueIfNoRockets && snap.PodStates != null && snap.PodStates.Count > 0)
                {
                    pendingPodRestoreSnap = snap;
                    pendingPodRestoreSkipLaunchpad = skipEarthLaunchpadPods;
                    pendingPodRestoreDeadlineRealtime = Time.unscaledTime + 6.0f;
                }
                return false;
            }

            List<PodStateSnapshot> saved = snap.PodStates ?? new List<PodStateSnapshot>();
            bool[] snapUsed = new bool[saved.Count];
            bool[] liveUsed = new bool[livePods.Count];
            int[] matchForLive = new int[livePods.Count];
            for (int i = 0; i < matchForLive.Length; i++) matchForLive[i] = -1;

            // Pass 1: exact PodId match
            for (int li = 0; li < livePods.Count; li++)
            {
                if (skipEarthLaunchpadPods && livePods[li].IsEarthLaunchpad) continue;
                string liveId = livePods[li].PodId;
                if (string.IsNullOrEmpty(liveId)) continue;
                for (int si = 0; si < saved.Count; si++)
                {
                    if (snapUsed[si] || saved[si] == null) continue;
                    if (string.Equals(saved[si].PodId, liveId, StringComparison.Ordinal))
                    {
                        snapUsed[si] = true;
                        liveUsed[li] = true;
                        matchForLive[li] = si;
                        break;
                    }
                }
            }

            // Pass 2: same PartName + PlanetName + closest (LocX, LocY) within 50 km (handles SFS dropping PodId on revert/reload)
            for (int li = 0; li < livePods.Count; li++)
            {
                if (liveUsed[li] || (skipEarthLaunchpadPods && livePods[li].IsEarthLaunchpad)) continue;
                LivePodEntry live = livePods[li];
                int bestSi = -1;
                double bestDistSq = 2500000000.0; // 50km squared
                for (int si = 0; si < saved.Count; si++)
                {
                    if (snapUsed[si] || saved[si] == null) continue;
                    PodStateSnapshot sp = saved[si];
                    if (!string.Equals(sp.PartName, live.PartName, StringComparison.Ordinal)) continue;
                    if (!string.IsNullOrEmpty(sp.PlanetName) && !string.IsNullOrEmpty(live.PlanetName) &&
                        !string.Equals(sp.PlanetName, live.PlanetName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double dx = sp.LocX - live.LocX;
                    double dy = sp.LocY - live.LocY;
                    double dSq = dx * dx + dy * dy;
                    if (dSq <= bestDistSq &&
                        (bestSi < 0 || dSq < bestDistSq - 1.0 ||
                         (Math.Abs(dSq - bestDistSq) <= 1.0 && sp.PodIndexInRocket == live.PodIndexInRocket)))
                    {
                        bestDistSq = dSq;
                        bestSi = si;
                    }
                }
                if (bestSi >= 0)
                {
                    snapUsed[bestSi] = true;
                    liveUsed[li] = true;
                    matchForLive[li] = bestSi;
                }
            }

            // Pass 3: (IsActiveRocket or null active) + RocketName + PodIndexInRocket + PartName
            for (int li = 0; li < livePods.Count; li++)
            {
                if (liveUsed[li] || (skipEarthLaunchpadPods && livePods[li].IsEarthLaunchpad)) continue;
                LivePodEntry live = livePods[li];
                for (int si = 0; si < saved.Count; si++)
                {
                    if (snapUsed[si] || saved[si] == null) continue;
                    PodStateSnapshot sp = saved[si];
                    if ((active == null || sp.IsActiveRocket == live.IsActiveRocket) &&
                        sp.PodIndexInRocket == live.PodIndexInRocket &&
                        string.Equals(sp.PartName, live.PartName, StringComparison.Ordinal) &&
                        string.Equals(sp.RocketName ?? "", live.RocketName ?? "", StringComparison.Ordinal))
                    {
                        snapUsed[si] = true;
                        liveUsed[li] = true;
                        matchForLive[li] = si;
                        break;
                    }
                }
            }

            // Pass 4: RocketIndex + PodIndexInRocket + PartName, then PodIndexInRocket + PartName
            for (int li = 0; li < livePods.Count; li++)
            {
                if (liveUsed[li] || (skipEarthLaunchpadPods && livePods[li].IsEarthLaunchpad)) continue;
                LivePodEntry live = livePods[li];
                int bestSi = -1;
                for (int si = 0; si < saved.Count; si++)
                {
                    if (snapUsed[si] || saved[si] == null) continue;
                    PodStateSnapshot sp = saved[si];
                    if (!string.Equals(sp.PartName, live.PartName, StringComparison.Ordinal)) continue;
                    if (sp.RocketIndex == live.RocketIndex && sp.PodIndexInRocket == live.PodIndexInRocket)
                    {
                        bestSi = si;
                        break;
                    }
                    if (bestSi < 0 && sp.PodIndexInRocket == live.PodIndexInRocket)
                        bestSi = si;
                }
                if (bestSi < 0 && saved.Count == 1 && livePods.Count == 1 && !snapUsed[0])
                    bestSi = 0;

                if (bestSi >= 0)
                {
                    snapUsed[bestSi] = true;
                    liveUsed[li] = true;
                    matchForLive[li] = bestSi;
                }
            }

            int restoredCount = 0;
            for (int li = 0; li < livePods.Count; li++)
            {
                LivePodEntry live = livePods[li];
                if (live.Pod != null)
                    restoredCommandPodInstanceIds.Add(live.Pod.GetInstanceID());

                if (skipEarthLaunchpadPods && live.IsEarthLaunchpad)
                    continue;

                int si = matchForLive[li];
                if (si >= 0)
                {
                    PodStateSnapshot sp = saved[si];
                    string targetId = !string.IsNullOrEmpty(sp.PodId) ? sp.PodId : live.PodId;
                    PodLedger.SetRawPodState(live.Pod, targetId, sp.LedgerRaw);
                    ScienceSystem.SetRawPendingScience(live.Pod, sp.PendingSciRaw);
                    restoredCount++;
                }
                else
                {
                    ScienceSystem.SetRawPendingScience(live.Pod, "");
                    PodLedger.SetRawPodState(live.Pod, live.PodId, "");
                }
            }

            bool dummyAny;
            lastObservedWorldPodKey = BuildLiveCommandPodInstanceKey(rockets, out dummyAny);
            lastKnownHasPodStates = true;
            lastKnownWorldPodStates = CaptureLiveWorldPodStates(assignMissingIds: true);
            postRevertGraceUntilRealtime = Math.Max(postRevertGraceUntilRealtime, Time.unscaledTime + 2.0f);
            if (restoredCount > 0)
                CareerLog.Info("Restored pod science & ledger state for " + restoredCount + " command pod(s).");
            return true;
        }

        private static CareerSnapshot FindBestTimelineSnapshot(double targetWorldTime, bool respectLaunchFloor)
        {
            if (store == null || store.Timeline == null || store.Timeline.Count == 0)
                return null;

            double floor = (respectLaunchFloor && store.ActiveLaunchWorldTime >= 0 &&
                            targetWorldTime >= store.ActiveLaunchWorldTime - 0.5)
                ? store.ActiveLaunchWorldTime - 0.1
                : double.NegativeInfinity;

            CareerSnapshot bestBefore = null;
            CareerSnapshot closestAny = null;
            double bestAnyDiff = double.MaxValue;

            foreach (CareerSnapshot s in store.Timeline)
            {
                if (s == null || s.WorldTime < 0) continue;
                if (string.Equals(s.Tag, "prelaunch", StringComparison.OrdinalIgnoreCase)) continue;
                if (s.WorldTime < floor) continue;

                if (s.WorldTime <= targetWorldTime + 0.15)
                {
                    if (bestBefore == null ||
                        s.WorldTime > bestBefore.WorldTime + 0.01 ||
                        (Math.Abs(s.WorldTime - bestBefore.WorldTime) <= 0.01 && s.UtcTicks > bestBefore.UtcTicks))
                    {
                        bestBefore = s;
                    }
                }

                double diff = Math.Abs(s.WorldTime - targetWorldTime);
                if (diff < bestAnyDiff)
                {
                    bestAnyDiff = diff;
                    closestAny = s;
                }
            }

            if (bestBefore != null) return bestBefore;
            if (closestAny != null && bestAnyDiff <= 35.0) return closestAny;
            return null;
        }

        private static void PruneTimelineAfter(double maxWorldTime)
        {
            if (store == null || store.Timeline == null) return;
            for (int i = store.Timeline.Count - 1; i >= 0; i--)
            {
                CareerSnapshot s = store.Timeline[i];
                if (s != null && s.WorldTime > maxWorldTime)
                {
                    store.Timeline.RemoveAt(i);
                    storeDirty = true;
                }
            }
            if (lastSampleWorldTime > maxWorldTime)
                lastSampleWorldTime = maxWorldTime;
        }

        private static void AppendToTimeline(CareerSnapshot snap)
        {
            if (snap == null) return;
            store.Timeline.Add(snap);
            if (store.Timeline.Count <= MaxTimelineEntries) return;

            CompactTimeline();
        }

        private static void CompactTimeline()
        {
            if (store.Timeline.Count <= 200) return;

            double headTime = store.Timeline[store.Timeline.Count - 1].WorldTime;
            var kept = new List<CareerSnapshot>(MaxTimelineEntries);
            double prevKeptTime = -999999.0;
            string prevKeptSig = null;

            for (int i = 0; i < store.Timeline.Count; i++)
            {
                CareerSnapshot cur = store.Timeline[i];
                if (cur == null) continue;

                bool isLast = (i == store.Timeline.Count - 1);
                string curSig = ComputeCareerSignature(cur) + "|pods:" + ComputePodStatesSignature(cur.PodStates);
                bool sigChanged = !string.Equals(curSig, prevKeptSig, StringComparison.Ordinal);

                double age = headTime >= 0 && cur.WorldTime >= 0 ? (headTime - cur.WorldTime) : 0.0;
                double minSpacing = age <= 120.0 ? 1.2 : (age <= 2700.0 ? 12.0 : 60.0);

                if (isLast || sigChanged || (cur.WorldTime - prevKeptTime) >= minSpacing)
                {
                    kept.Add(cur);
                    prevKeptTime = cur.WorldTime;
                    prevKeptSig = curSig;
                }
            }

            while (kept.Count > MaxTimelineEntries)
                kept.RemoveAt(0);

            store.Timeline = kept;
        }

        private static string ComputeCurrentCareerSignature()
        {
            return CareerState.main != null ? ComputeCareerSignature(CareerState.main.state) : "";
        }

        private static string ComputeCareerSignature(WorldSave.CareerState cs)
        {
            if (cs == null) return "";
            var sb = new StringBuilder();
            sb.Append(Math.Round(cs.funds, 3).ToString(CultureInfo.InvariantCulture));
            sb.Append('|');
            AppendSortedList(sb, cs.unlocked_Parts);
            sb.Append('|');
            AppendSortedList(sb, cs.unlocked_Upgrades);
            return sb.ToString();
        }

        private static string ComputeCareerSignature(CareerSnapshot snap)
        {
            if (snap == null) return "";
            var sb = new StringBuilder();
            sb.Append(Math.Round(snap.Funds, 3).ToString(CultureInfo.InvariantCulture));
            sb.Append('|');
            AppendSortedList(sb, snap.UnlockedParts);
            sb.Append('|');
            AppendSortedList(sb, snap.UnlockedUpgrades);
            return sb.ToString();
        }

        private static string ComputePodStatesSignature(List<PodStateSnapshot> pods)
        {
            if (pods == null || pods.Count == 0) return "0";
            var entries = new List<string>(pods.Count);
            foreach (PodStateSnapshot p in pods)
            {
                if (p == null) continue;
                entries.Add((p.PartName ?? "") + ":" + (p.PendingSciRaw ?? "") + ":" + (p.LedgerRaw ?? ""));
            }
            entries.Sort(StringComparer.Ordinal);
            return entries.Count + "[" + string.Join(",", entries.ToArray()) + "]";
        }

        private static string ComputeLivePodStatesSignature()
        {
            if (IsWorldSceneActive())
                return ComputePodStatesSignature(CaptureLiveWorldPodStates(assignMissingIds: false));
            return ComputePodStatesSignature(lastKnownWorldPodStates);
        }

        private static string ComputeCurrentFullSignature()
        {
            var sb = new StringBuilder();
            sb.Append(ComputeCurrentCareerSignature());
            sb.Append('|');
            if (LogManager.main != null && LogManager.main.completeChallenges != null)
                AppendSortedList(sb, LogManager.main.completeChallenges);
            sb.Append('|');
            sb.Append(ComputeLivePodStatesSignature());
            return sb.ToString();
        }

        private static void AppendSortedList(StringBuilder sb, IEnumerable<string> list)
        {
            if (list == null)
            {
                sb.Append('0');
                return;
            }
            var copy = new List<string>(list);
            if (copy.Count == 0)
            {
                sb.Append('0');
                return;
            }
            copy.Sort(StringComparer.Ordinal);
            sb.Append(copy.Count);
            foreach (string s in copy)
            {
                sb.Append(';');
                sb.Append(s);
            }
        }

        private static string ResolveStoreFilePath(string worldFolder, string worldName)
        {
            if (!string.IsNullOrEmpty(worldFolder) && Directory.Exists(worldFolder))
                return Path.Combine(worldFolder, "CareerMode_Timeline.json");

            string safeName = SanitizeFileName(string.IsNullOrEmpty(worldName) ? "DefaultWorld" : worldName);
            string dir = Path.Combine(Path.Combine(Application.persistentDataPath, "CareerMode"), "Timelines");
            return Path.Combine(dir, safeName + ".json");
        }

        private static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            return sb.Length > 0 ? sb.ToString() : "World";
        }

        private static CareerTimelineStore LoadStoreFromDisk(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                string json = File.ReadAllText(path);
                if (string.IsNullOrEmpty(json)) return null;
                var loaded = JsonConvert.DeserializeObject<CareerTimelineStore>(json);
                if (loaded != null)
                {
                    if (loaded.Timeline == null) loaded.Timeline = new List<CareerSnapshot>();
                    if (loaded.NamedSlots == null) loaded.NamedSlots = new Dictionary<string, CareerSnapshot>(StringComparer.OrdinalIgnoreCase);
                }
                return loaded;
            }
            catch (Exception e)
            {
                CareerLog.Warn("Could not read timeline cache '" + path + "': " + e.Message);
                return null;
            }
        }

        private static void SaveStoreToDiskIfDirty(bool force)
        {
            if (!storeDirty || string.IsNullOrEmpty(loadedStorePath)) return;
            if (!force && Time.unscaledTime < nextDiskSaveRealtime) return;

            nextDiskSaveRealtime = Time.unscaledTime + 12.0f;
            storeDirty = false;
            try
            {
                string dir = Path.GetDirectoryName(loadedStorePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                string json = JsonConvert.SerializeObject(store);
                File.WriteAllText(loadedStorePath, json);
            }
            catch (Exception e)
            {
                CareerLog.Warn("Could not write timeline cache '" + loadedStorePath + "': " + e.Message);
            }
        }
    }
}
