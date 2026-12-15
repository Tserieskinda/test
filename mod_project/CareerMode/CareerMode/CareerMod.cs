using System;
using System.Collections.Generic;
using CareerMode.Core;
using CareerMode.Patches;
using CareerMode.Ui;
using HarmonyLib;
using ModLoader;
using ModLoader.Helpers;
using UnityEngine.SceneManagement;

namespace CareerMode
{
    /// <summary>
    /// Entry point. The SFS ModLoader finds the single Mod subclass in CareerMode.dll.
    /// </summary>
    public class CareerMod : Mod
    {
        public static CareerMod Main;

        public override string ModNameID => "CareerMode";
        public override string DisplayName => "Realistic Career Mode";
        public override string Author => "Tserieskinda";
        public override string MinimumGameVersionNecessary => "1.6.0";
        public override string ModVersion => "0.1.0";
        public override string Description =>
            "Realistic Career Mode: full 67-tile tech tree, recovery-only science with pending telemetry tracking, " +
            "per-launch part costs, Earth recovery refunds, and solar-system challenges.";

        public override Dictionary<string, string> Dependencies => new Dictionary<string, string>
        {
            { "UITools", "1.1.6" },
            { "CompositeParts", "1.0.0" }
        };

        /// <summary>Loaded tech tree + economy. Null if the data file is missing or invalid.</summary>
        public static CareerData Data;

        public override void Early_Load()
        {
            Main = this;
            CareerLog.Info("Early_Load");
            Data = CareerData.Load(ModFolder);
            PartResolver.LoadAliases(ModFolder);

            SceneHelper.OnWorldSceneLoaded += OnWorld;
            SceneHelper.OnBuildSceneLoaded += OnBuild;
            SceneHelper.OnHubSceneLoaded += OnHub;
            SceneManager.sceneLoaded += OnAnySceneLoaded;

            ApplyAllPatchesSafe(new Harmony(ModNameID));
            SaveRevertPatches.EnsureInitialized();
        }

        private static void OnAnySceneLoaded(Scene scene, LoadSceneMode mode)
        {
            try
            {
                if (scene.IsValid() && !string.IsNullOrEmpty(scene.name) &&
                    scene.name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    CareerLog.Info("Home scene loaded — resetting Career session UI & notifications.");
                    SafeRun("ResetWorldSessionNotification", AntiCheatModPatches.ResetWorldSessionNotification);
                    SafeRun("ResearchWindow.ResetForScene", ResearchWindow.ResetForScene);
                    SafeRun("VabUpgradeWindow.ResetForScene", VabUpgradeWindow.ResetForScene);
                    SafeRun("CareerWelcomePopup.ResetForScene", CareerWelcomePopup.ResetForScene);
                    SafeRun("BuildHud.ResetForScene", BuildHud.ResetForScene);
                    SafeRun("CareerHud.ResetForScene", CareerHud.ResetForScene);
                    SafeRun("PendingScienceWindow.ResetForScene", PendingScienceWindow.ResetForScene);
                    SafeRun("HubButton.ResetForScene", HubButton.ResetForScene);
                    SafeRun("MissionsWindow.ResetForScene", MissionsWindow.ResetForScene);
                    SafeRun("CareerMissions.ClearRuntimeState", CareerMissions.ClearRuntimeState);
                    SafeRun("ExperimentsWindow.ResetForScene", ExperimentsWindow.ResetForScene);
                    SafeRun("CareerExperiments.ClearRuntimeState", CareerExperiments.ClearRuntimeState);
                    SafeRun("PodLedger.ClearRuntimeState", PodLedger.ClearRuntimeState);
                    SafeRun("CareerChallenges.ClearSessionState", CareerChallenges.ClearSessionState);
                    SafeRun("PartIconRenderer.ResetSession", PartIconRenderer.ResetSession);
                    SafeRun("CareerSnapshotManager.OnWorldExited", CareerSnapshotManager.OnWorldExited);
                    SafeRun("CareerSafe.ResetSessionState", CareerSafe.ResetSessionState);
                    SafeRun("TreeInjector.RestoreVanillaPacks", TreeInjector.RestoreVanillaPacks);
                    SafeRun("SceneSafetyPatches.OnHomeSceneLoadedGuard", () => SceneSafetyPatches.OnHomeSceneLoadedGuard(scene));
                    SafeRun("RecoveryPatches.ResetForScene", RecoveryPatches.ResetForScene);
                }
            }
            catch (Exception e)
            {
                CareerLog.Error("OnAnySceneLoaded error: " + e);
            }
        }

        private static void SafeRun(string label, Action action)
        {
            try
            {
                if (action != null) action();
            }
            catch (Exception e)
            {
                CareerLog.Warn(label + " error during scene transition: " + e.Message);
            }
        }

        private static void ApplyAllPatchesSafe(Harmony harmony)
        {
            int patched = 0;
            int failed = 0;
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(CareerMod).Assembly))
            {
                try
                {
                    if (HarmonyMethodExtensions.GetFromType(type).Count == 0 &&
                        type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0)
                        continue;

                    harmony.CreateClassProcessor(type).Patch();
                    patched++;
                }
                catch (Exception e)
                {
                    failed++;
                    CareerLog.Warn("Skipped Harmony patch " + type.FullName + ": " + e.Message);
                }
            }
            CareerLog.Info(string.Format("Harmony initialized: {0} patch classes applied, {1} skipped.", patched, failed));
        }

        public override void Load()
        {
            CareerLog.Info("Load");
            SafeRun("CompositeScienceParts.RegisterAll", () => CompositeScienceParts.RegisterAll(ModFolder));
        }

        private static bool dumped;
        private void DumpCatalogOnce()
        {
            if (dumped || SFS.Base.partsLoader == null) return;
            dumped = true;
            PartCatalogDump.Write(ModFolder);
        }

        private void OnWorld()
        {
            try
            {
                CareerLog.Info("World scene loaded");
                SafeRun("ResearchWindow.ResetForScene", ResearchWindow.ResetForScene);
                SafeRun("VabUpgradeWindow.ResetForScene", VabUpgradeWindow.ResetForScene);
                SafeRun("CareerWelcomePopup.ResetForScene", CareerWelcomePopup.ResetForScene);
                SafeRun("BuildHud.ResetForScene", BuildHud.ResetForScene);
                SafeRun("CareerHud.ResetForScene", CareerHud.ResetForScene);
                SafeRun("PendingScienceWindow.ResetForScene", PendingScienceWindow.ResetForScene);
                SafeRun("MissionsWindow.ResetForScene", MissionsWindow.ResetForScene);
                SafeRun("CareerMissions.ClearRuntimeState", CareerMissions.ClearRuntimeState);
                SafeRun("ExperimentsWindow.ResetForScene", ExperimentsWindow.ResetForScene);
                SafeRun("CareerExperiments.ClearRuntimeState", CareerExperiments.ClearRuntimeState);
                SafeRun("PodLedger.ClearRuntimeState", PodLedger.ClearRuntimeState);
                SafeRun("HubButton.ResetForScene", HubButton.ResetForScene);
                SafeRun("RecoveryPatches.ResetForScene", RecoveryPatches.ResetForScene);

                CareerSafe.TryHealCareerWorldIfNeeded(SFS.Base.worldBase);

                if (!CareerSafe.IsCareerActive())
                {
                    TreeInjector.RestoreVanillaPacks();
                    return;
                }

                TreeInjector.EnsureBuilt();
                TreeInjector.InstallPacks();
                CareerSnapshotManager.NotifyEnteredWorldScene();
                AntiCheatModPatches.NotifyDisabledModsOnceOnWorldLoad();
                PodLedger.EnsureAllPodsInitialized();
                CareerChallenges.SyncRepeatableCompletionFlags();
                CareerHud.Create();
                PendingScienceWindow.Create();
            }
            catch (Exception e)
            {
                CareerLog.Error("OnWorld error: " + e);
            }
        }

        private void OnBuild()
        {
            try
            {
                CareerLog.Info("Build scene loaded");
                SafeRun("ResearchWindow.ResetForScene", ResearchWindow.ResetForScene);
                SafeRun("VabUpgradeWindow.ResetForScene", VabUpgradeWindow.ResetForScene);
                SafeRun("CareerWelcomePopup.ResetForScene", CareerWelcomePopup.ResetForScene);
                SafeRun("BuildHud.ResetForScene", BuildHud.ResetForScene);
                SafeRun("CareerHud.ResetForScene", CareerHud.ResetForScene);
                SafeRun("MissionsWindow.ResetForScene", MissionsWindow.ResetForScene);
                SafeRun("CareerMissions.ClearRuntimeState", CareerMissions.ClearRuntimeState);
                SafeRun("ExperimentsWindow.ResetForScene", ExperimentsWindow.ResetForScene);
                SafeRun("CareerExperiments.ClearRuntimeState", CareerExperiments.ClearRuntimeState);
                SafeRun("PodLedger.ClearRuntimeState", PodLedger.ClearRuntimeState);
                SafeRun("HubButton.ResetForScene", HubButton.ResetForScene);
                SafeRun("RecoveryPatches.ResetForScene", RecoveryPatches.ResetForScene);
                DumpCatalogOnce();

                CareerSafe.TryHealCareerWorldIfNeeded(SFS.Base.worldBase);

                if (!CareerSafe.IsCareerActive())
                {
                    TreeInjector.RestoreVanillaPacks();
                    return;
                }

                TreeInjector.EnsureBuilt();
                TreeInjector.InstallPacks();
                BuildCategoryPatches.ResetDiagFlag();
                BuildCategoryPatches.PrepareBuildCategoriesBeforeStart();
                CareerSnapshotManager.NotifyEnteredBuildScene();
                AntiCheatModPatches.EnsureExternalGuardsInstalled();
                AntiCheatModPatches.EnforceBuildRestrictions(notify: false);
                BuildHud.Create();
            }
            catch (Exception e)
            {
                CareerLog.Error("OnBuild error: " + e);
            }
        }

        private void OnHub()
        {
            try
            {
                CareerLog.Info("Hub scene loaded");
                DumpCatalogOnce();
                SafeRun("ResearchWindow.ResetForScene", ResearchWindow.ResetForScene);
                SafeRun("VabUpgradeWindow.ResetForScene", VabUpgradeWindow.ResetForScene);
                SafeRun("CareerWelcomePopup.ResetForScene", CareerWelcomePopup.ResetForScene);
                SafeRun("BuildHud.ResetForScene", BuildHud.ResetForScene);
                SafeRun("CareerHud.ResetForScene", CareerHud.ResetForScene);
                SafeRun("PendingScienceWindow.ResetForScene", PendingScienceWindow.ResetForScene);
                SafeRun("MissionsWindow.ResetForScene", MissionsWindow.ResetForScene);
                SafeRun("CareerMissions.ClearRuntimeState", CareerMissions.ClearRuntimeState);
                SafeRun("ExperimentsWindow.ResetForScene", ExperimentsWindow.ResetForScene);
                SafeRun("CareerExperiments.ClearRuntimeState", CareerExperiments.ClearRuntimeState);
                SafeRun("PodLedger.ClearRuntimeState", PodLedger.ClearRuntimeState);
                SafeRun("HubButton.ResetForScene", HubButton.ResetForScene);
                SafeRun("RecoveryPatches.ResetForScene", RecoveryPatches.ResetForScene);

                CareerSafe.TryHealCareerWorldIfNeeded(SFS.Base.worldBase);

                if (!CareerSafe.IsCareerActive())
                {
                    TreeInjector.RestoreVanillaPacks();
                    return;
                }

                TreeInjector.EnsureBuilt();
                TreeInjector.InstallPacks();
                CareerSnapshotManager.NotifyEnteredHubScene();
                AntiCheatModPatches.NotifyDisabledModsOnceOnWorldLoad();
                CareerChallenges.SyncRepeatableCompletionFlags();
                HubButton.Create();
                CareerWelcomePopup.TryShowFirstTime();
            }
            catch (Exception e)
            {
                CareerLog.Error("OnHub error: " + e);
            }
        }
    }
}
