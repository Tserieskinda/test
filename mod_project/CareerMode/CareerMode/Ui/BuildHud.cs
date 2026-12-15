using CareerMode.Core;
using SFS;
using SFS.Builds;
using SFS.Career;
using SFS.UI.ModGUI;
using UITools;
using UnityEngine;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// Native SFS ModGUI Career Funds window in the Build scene, matching Build Settings /
    /// Functions / Career HUD chrome. Draggable with permanent position saving.
    /// </summary>
    public static class BuildHud
    {
        private const int WindowId = 0x43484D47;
        private static GameObject holderGo;
        private static BuildHudRefresher activeRefresher;

        public static void ResetForScene()
        {
            if (holderGo != null)
                Object.Destroy(holderGo);
            holderGo = null;
            activeRefresher = null;
        }

        public static void RefreshNow()
        {
            if (activeRefresher != null)
                activeRefresher.ForceRefresh();
        }

        public static void Create()
        {
            if (!CareerSafe.IsCareerActive()) return;

            ResetForScene();
            CareerEconomy.EnsureInitialized();
            TreeInjector.EnsureBuilt();

            holderGo = UiHost.CreateHolder("Build_PC", "CareerMode BuildHUD");
            ClosableWindow window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 355, 295, 0, 385, true, true, 0.95f, "Career Funds", false);
            window.RegisterPermanentSaving("CareerMode.BuildHud");
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperLeft, 7f, new RectOffset(16, 16, 12, 12), true);

            Label fundsLabel = Builder.CreateLabel(window, 320, 30, 0, 0, "Funds: -");
            fundsLabel.FontSize = 21;
            fundsLabel.AutoFontResize = false;
            Label costLabel = Builder.CreateLabel(window, 320, 30, 0, 0, "Rocket Cost: $0");
            costLabel.FontSize = 21;
            costLabel.AutoFontResize = false;
            Label afterLabel = Builder.CreateLabel(window, 320, 30, 0, 0, "After Launch: -");
            afterLabel.FontSize = 21;
            afterLabel.AutoFontResize = false;
            Label partsLabel = Builder.CreateLabel(window, 320, 30, 0, 0, "Parts: 0 / 10 (VAB T1)");
            partsLabel.FontSize = 20;
            partsLabel.AutoFontResize = false;

            Builder.CreateButton(window, 320, 46, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                VabUpgradeWindow.Toggle();
            }, "Upgrade VAB");

            activeRefresher = holderGo.AddComponent<BuildHudRefresher>();
            activeRefresher.Init(fundsLabel, costLabel, afterLabel, partsLabel);
            activeRefresher.ForceRefresh();
            CareerLog.Info("Build Economy ModGUI window created.");
        }

        private class BuildHudRefresher : MonoBehaviour
        {
            private Label fundsLabel, costLabel, afterLabel, partsLabel;
            private float nextUpdate;
            private int lateSweepFrames = 4;

            public void Init(Label f, Label c, Label a, Label p)
            {
                fundsLabel = f;
                costLabel = c;
                afterLabel = a;
                partsLabel = p;
                lateSweepFrames = 4;
            }

            public void ForceRefresh()
            {
                nextUpdate = 0f;
                RefreshInternal();
            }

            private void Update()
            {
                try
                {
                    if (BuildManager.main == null || !CareerSafe.IsCareerActive()) return;

                    if (lateSweepFrames > 0)
                    {
                        lateSweepFrames--;
                        if (lateSweepFrames == 0)
                        {
                            Patches.AntiCheatModPatches.EnforceBuildRestrictions(notify: false);
                            Patches.BuildCategoryPatches.EnsureBuildUiReadyDeferred();
                        }
                    }

                    if (fundsLabel == null || Time.unscaledTime < nextUpdate) return;
                    nextUpdate = Time.unscaledTime + 0.2f;
                    RefreshInternal();
                }
                catch { }
            }

            private void RefreshInternal()
            {
                if (fundsLabel == null || BuildManager.main == null || CareerState.main == null || CareerState.main.state == null) return;

                double fundsK = CareerState.main.state.funds;
                double rocketCostK = 0;
                int partCount = 0;

                if (BuildManager.main != null && BuildManager.main.buildGrid != null &&
                    BuildManager.main.buildGrid.activeGrid != null &&
                    BuildManager.main.buildGrid.activeGrid.partsHolder != null &&
                    BuildManager.main.buildGrid.activeGrid.partsHolder.parts != null)
                {
                    var parts = BuildManager.main.buildGrid.activeGrid.partsHolder.parts;
                    partCount = parts.Count;
                    rocketCostK = CareerEconomy.GetRocketCostK(parts);
                }

                double afterK = fundsK - rocketCostK;
                bool affordable = afterK >= -0.0001;

                fundsLabel.Text = "Funds: " + CareerEconomy.FormatFunds(fundsK);
                costLabel.Text = "Rocket Cost: " + CareerEconomy.FormatFunds(rocketCostK);
                afterLabel.Text = affordable
                    ? ("After Launch: " + CareerEconomy.FormatFunds(afterK))
                    : ("Shortfall: " + CareerEconomy.FormatFunds(afterK));
                afterLabel.Color = affordable
                    ? new Color(0.86f, 0.94f, 1f, 1f)
                    : new Color(1f, 0.45f, 0.45f, 1f);

                int vabTier = VabManager.GetCurrentLevel();
                int maxParts;
                bool countOk = VabManager.IsPartCountAllowed(partCount, out maxParts);
                partsLabel.Text = string.Format("Parts: {0} / {1} (VAB T{2})",
                    partCount, VabManager.FormatCapShort(maxParts), vabTier);

                if (!countOk)
                    partsLabel.Color = new Color(1f, 0.45f, 0.45f, 1f);
                else if (maxParts > 0 && partCount >= maxParts)
                    partsLabel.Color = new Color(0.98f, 0.80f, 0.38f, 1f);
                else
                    partsLabel.Color = new Color(0.75f, 0.92f, 0.98f, 1f);
            }
        }
    }
}
