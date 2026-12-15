using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.UI;
using SFS.UI.ModGUI;
using SFS.World;
using UITools;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Type = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;
using Text = UnityEngine.UI.Text;

namespace CareerMode.Ui
{
    /// <summary>
    /// Draggable panel in the world scene (career mode only):
    /// displays Funds, banked Science + unrecovered pending Science, current Body/Situation,
    /// experiment availability (first-time vs repeatable telemetry), Conduct Science action,
    /// Pending Science toggle, and active Mission tracking / Run Test action.
    /// </summary>
    public static class CareerHud
    {
        private const int WindowId = 0x43484D44;
        private static GameObject holderGo;

        public static void ResetForScene()
        {
            if (holderGo != null)
                UnityEngine.Object.Destroy(holderGo);
            holderGo = null;
        }

        public static void Create()
        {
            if (!CareerSafe.IsCareerActive()) return;

            ResetForScene();
            CareerEconomy.EnsureInitialized();

            holderGo = UiHost.CreateHolder("World_PC", "CareerMode HUD");
            ClosableWindow window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 410, 684, 200, -200, true, true, 0.95f, "Career", false);
            window.RegisterPermanentSaving("CareerMode.Hud");
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8f, new RectOffset(16, 16, 14, 14), true);

            Label funds = Builder.CreateLabel(window, 376, 30, 0, 0, "Funds: -");
            funds.FontSize = 22;
            funds.AutoFontResize = false;
            DisableRaycasts(funds.gameObject);

            Label science = Builder.CreateLabel(window, 376, 30, 0, 0, "Science: 0");
            science.FontSize = 22;
            science.AutoFontResize = false;
            DisableRaycasts(science.gameObject);

            Label locationLabel = Builder.CreateLabel(window, 376, 30, 0, 0, "Situation: -");
            locationLabel.FontSize = 21;
            locationLabel.AutoFontResize = false;
            DisableRaycasts(locationLabel.gameObject);

            Label expLabel = Builder.CreateLabel(window, 376, 56, 0, 0, "");
            expLabel.FontSize = 20;
            expLabel.AutoFontResize = false;
            DisableRaycasts(expLabel.gameObject);

            Action conductAction = () =>
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                string msg;
                if (ScienceSystem.ConductExperiment(rocket, out msg))
                    CareerAudio.PlaySuccess();
                else
                    CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                PendingScienceWindow.RefreshNow();
            };

            Action pendingAction = () =>
            {
                CareerAudio.PlayClick();
                PendingScienceWindow.Toggle();
            };

            Label missionLabel = null;
            Action missionAction = () =>
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                MissionDef readyTest;
                if (CareerMissions.TryGetReadyPartTest(rocket, out readyTest))
                {
                    string msg;
                    if (CareerMissions.TryRunActivePartTest(rocket, out msg))
                        CareerAudio.PlaySuccess();
                    else
                        CareerAudio.PlayDeny();
                    if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                    if (MissionsWindow.IsOpen) MissionsWindow.RefreshAll();
                }
                else
                {
                    CareerAudio.PlayClick();
                    ExperimentsWindow.Close();
                    MissionsWindow.Toggle();
                }
            };

            Action expMissionAction = () =>
            {
                CareerAudio.PlayClick();
                MissionsWindow.Close();
                ExperimentsWindow.Toggle();
            };

            Button conductBtn = CreateGuardedButton(window, 376, 48, "Conduct Science", conductAction);

            Label instLabel = Builder.CreateLabel(window, 376, 26, 0, 0, "Instruments: None mounted");
            instLabel.FontSize = 18;
            instLabel.AutoFontResize = false;
            DisableRaycasts(instLabel.gameObject);

            Action instAction = () =>
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                int count;
                double totalYield;
                string msg;
                if (ScienceSystem.ConductAllAttachedInstruments(rocket, out count, out totalYield, out msg))
                    CareerAudio.PlaySuccess();
                else
                    CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                PendingScienceWindow.RefreshNow();
            };

            Button instBtn = CreateGuardedButton(window, 376, 46, "Run Science Parts", instAction);
            Button pendingBtn = CreateGuardedButton(window, 376, 44, "Pending Science (0)", pendingAction);

            missionLabel = Builder.CreateLabel(window, 376, 40, 0, 0, "Missions: None active");
            missionLabel.FontSize = 18;
            missionLabel.AutoFontResize = false;
            DisableRaycasts(missionLabel.gameObject);

            Button missionBtn = CreateGuardedButton(window, 376, 44, "Missions (0/4 Active)", missionAction);

            Label expMissionLabel = Builder.CreateLabel(window, 376, 40, 0, 0, "Experiments: None active");
            expMissionLabel.FontSize = 18;
            expMissionLabel.AutoFontResize = false;
            DisableRaycasts(expMissionLabel.gameObject);

            Button expMissionBtn = CreateGuardedButton(window, 376, 44, "Experiments (0/4 Active)", expMissionAction);

            holderGo.AddComponent<Refresher>().Init(holderGo, window.gameObject, funds, science, locationLabel, expLabel, conductBtn, instLabel, instBtn, pendingBtn, missionLabel, missionBtn, expMissionLabel, expMissionBtn);
        }

        private static void DisableRaycasts(GameObject go)
        {
            if (go == null) return;
            foreach (Graphic g in go.GetComponentsInChildren<Graphic>(true))
            {
                if (g != null) g.raycastTarget = false;
            }
        }

        private static Button CreateGuardedButton(ClosableWindow window, int width, int height, string initialText, Action rawAction)
        {
            var gate = new ClickGate();
            Action guarded = () =>
            {
                if (!gate.TryEnter()) return;
                if (rawAction != null) rawAction();
            };

            Button btn = Builder.CreateButton(window, width, height, 0, 0, guarded, initialText);
            if (btn != null && btn.gameObject != null)
            {
                foreach (Text t in btn.gameObject.GetComponentsInChildren<Text>(true))
                {
                    if (t != null) t.raycastTarget = false;
                }
                var guard = btn.gameObject.AddComponent<HudButtonClickGuard>();
                guard.Configure(window.gameObject, guarded, gate);
            }
            return btn;
        }

        private sealed class ClickGate
        {
            private float lastInvokeTime = -10f;
            public bool WasInvokedRecently() => (Time.unscaledTime - lastInvokeTime) < 0.18f;
            public bool TryEnter()
            {
                float now = Time.unscaledTime;
                if (now - lastInvokeTime < 0.18f) return false;
                lastInvokeTime = now;
                return true;
            }
        }

        private class HudButtonClickGuard : MonoBehaviour
        {
            private GameObject windowRoot;
            private Action action;
            private ClickGate gate;
            private RectTransform rt;
            private bool downInside;
            private Vector2 downPos;
            private bool pendingFallbackCheck;
            private Vector2 upPos;

            public void Configure(GameObject winRoot, Action act, ClickGate clickGate)
            {
                windowRoot = winRoot;
                action = act;
                gate = clickGate;
                rt = transform as RectTransform;
            }

            private void Update()
            {
                if (rt == null || action == null || !gameObject.activeInHierarchy)
                {
                    downInside = false;
                    pendingFallbackCheck = false;
                    return;
                }

                if (IsModalOpen())
                {
                    downInside = false;
                    pendingFallbackCheck = false;
                    return;
                }

                if (HudInput.GetMouseButtonDown(0))
                {
                    Vector2 pos = HudInput.GetMousePosition();
                    Camera cam = GetCanvasCamera();
                    if (RectTransformUtility.RectangleContainsScreenPoint(rt, pos, cam) && !IsBlockedByExternalUi(pos))
                    {
                        downInside = true;
                        downPos = pos;
                    }
                    else
                    {
                        downInside = false;
                    }
                }

                if (downInside && HudInput.GetMouseButtonUp(0))
                {
                    downInside = false;
                    Vector2 pos = HudInput.GetMousePosition();
                    Camera cam = GetCanvasCamera();
                    if (Vector2.Distance(downPos, pos) <= 12f &&
                        RectTransformUtility.RectangleContainsScreenPoint(rt, pos, cam))
                    {
                        upPos = pos;
                        pendingFallbackCheck = true;
                    }
                }
            }

            private void LateUpdate()
            {
                if (!pendingFallbackCheck) return;
                pendingFallbackCheck = false;

                if (gate != null && gate.WasInvokedRecently()) return;
                if (IsModalOpen() || !gameObject.activeInHierarchy) return;
                if (IsBlockedByExternalUi(upPos)) return;

                if (action != null) action();
            }

            private Camera GetCanvasCamera()
            {
                Canvas c = GetComponentInParent<Canvas>();
                if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay)
                    return c.worldCamera;
                return null;
            }

            private static bool IsModalOpen()
            {
                return MissionsWindow.IsOpen || ExperimentsWindow.IsOpen || ResearchWindow.IsOpen || VabUpgradeWindow.IsOpen || CareerWelcomePopup.IsOpen;
            }

            private bool IsBlockedByExternalUi(Vector2 screenPos)
            {
                if (EventSystem.current == null) return false;
                try
                {
                    var ped = new PointerEventData(EventSystem.current) { position = screenPos };
                    var results = new List<RaycastResult>();
                    EventSystem.current.RaycastAll(ped, results);
                    if (results.Count == 0) return false;

                    GameObject top = results[0].gameObject;
                    if (top == null) return false;

                    // Allow clicks when top hit belongs to this button or its own CareerHud window
                    if (windowRoot != null && (top == windowRoot || top.transform.IsChildOf(windowRoot.transform)))
                        return false;

                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static class HudInput
        {
            private static bool resolved;
            private static MethodInfo getMouseDown;
            private static MethodInfo getMouseUp;
            private static PropertyInfo mousePosProp;

            private static void EnsureResolved()
            {
                if (resolved) return;
                resolved = true;
                System.Type inputType = AccessTools.TypeByName("UnityEngine.Input");
                if (inputType == null) return;
                getMouseDown = inputType.GetMethod("GetMouseButtonDown", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                getMouseUp = inputType.GetMethod("GetMouseButtonUp", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                mousePosProp = inputType.GetProperty("mousePosition", BindingFlags.Public | BindingFlags.Static);
            }

            public static bool GetMouseButtonDown(int button)
            {
                EnsureResolved();
                if (getMouseDown == null) return false;
                try { return (bool)getMouseDown.Invoke(null, new object[] { button }); }
                catch { return false; }
            }

            public static bool GetMouseButtonUp(int button)
            {
                EnsureResolved();
                if (getMouseUp == null) return false;
                try { return (bool)getMouseUp.Invoke(null, new object[] { button }); }
                catch { return false; }
            }

            public static Vector2 GetMousePosition()
            {
                EnsureResolved();
                if (mousePosProp == null) return Vector2.zero;
                try
                {
                    Vector3 v = (Vector3)mousePosProp.GetValue(null, null);
                    return new Vector2(v.x, v.y);
                }
                catch { return Vector2.zero; }
            }
        }

        private class Refresher : MonoBehaviour
        {
            private GameObject holder, windowGo;
            private Label funds, science, locationLabel, expLabel, instLabel, missionLabel, expMissionLabel;
            private Button conductBtn, instBtn, pendingBtn, missionBtn, expMissionBtn;
            private float next;
            private float nextWorldCheck;
            private float lastWorldCheckTime;

            public void Init(GameObject h, GameObject winGo, Label f, Label s, Label loc, Label exp, Button btn, Label iLbl, Button iBtn, Button pBtn, Label mLbl, Button mBtn, Label emLbl, Button emBtn)
            {
                holder = h;
                windowGo = winGo;
                funds = f;
                science = s;
                locationLabel = loc;
                expLabel = exp;
                conductBtn = btn;
                instLabel = iLbl;
                instBtn = iBtn;
                pendingBtn = pBtn;
                missionLabel = mLbl;
                missionBtn = mBtn;
                expMissionLabel = emLbl;
                expMissionBtn = emBtn;
                lastWorldCheckTime = Time.unscaledTime;
            }

            private void Start()
            {
                StartCoroutine(StabilizeAfterWorldLoad());
            }

            private IEnumerator StabilizeAfterWorldLoad()
            {
                // Wait until World_PC becomes active and Build_PC finishes unloading (max ~2.5s)
                float deadline = Time.unscaledTime + 2.5f;
                while (Time.unscaledTime < deadline)
                {
                    Scene active = SceneManager.GetActiveScene();
                    Scene build = SceneManager.GetSceneByName("Build_PC");
                    if (active.IsValid() && active.name == "World_PC" && (!build.IsValid() || !build.isLoaded))
                        break;
                    yield return null;
                }

                yield return null;
                yield return null;
                ApplyStabilizationPass();

                // Second pass shortly after fade-in completes in case World_PC HUD/TouchElements re-order late
                yield return new WaitForSecondsRealtime(0.45f);
                ApplyStabilizationPass();
            }

            private void ApplyStabilizationPass()
            {
                if (holder == null || windowGo == null) return;

                try
                {
                    Canvas.ForceUpdateCanvases();
                    RectTransform wrt = windowGo.GetComponent<RectTransform>();
                    if (wrt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(wrt);

                    if (!PendingScienceWindow.IsOpen)
                        holder.transform.SetAsLastSibling();

                    // Re-cycle SFS.UI.Button registration in TouchElements after World_PC UI settles
                    foreach (SFS.UI.Button sfsBtn in windowGo.GetComponentsInChildren<SFS.UI.Button>(true))
                    {
                        if (sfsBtn == null) continue;
                        sfsBtn.SetEnabled(true);
                        if (sfsBtn.gameObject.activeInHierarchy)
                        {
                            sfsBtn.enabled = false;
                            sfsBtn.enabled = true;
                        }
                    }
                }
                catch { }
            }

            private void Update()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;

                    CareerSnapshotManager.TickInWorld();
                    PendingScienceWindow.TickPodInteraction();

                    if (Time.unscaledTime < next) return;
                    next = Time.unscaledTime + 0.35f;

                    if (Time.unscaledTime >= nextWorldCheck)
                    {
                        float elapsed = Math.Max(0.1f, Math.Min(2.0f, Time.unscaledTime - lastWorldCheckTime));
                        lastWorldCheckTime = Time.unscaledTime;
                        nextWorldCheck = Time.unscaledTime + 0.5f;
                        ScienceSystem.ValidateAllRocketsControl();
                        PodLedger.TickAllRockets(elapsed);
                        if (MissionsWindow.IsOpen)
                            MissionsWindow.RefreshAll();
                        if (ExperimentsWindow.IsOpen)
                            ExperimentsWindow.RefreshAll();
                    }

                if (CareerState.main != null && CareerState.main.state != null)
                    funds.Text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

                double banked = ScienceSystem.GetScience();
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;

                if (missionLabel != null)
                    missionLabel.Text = CareerMissions.GetHudStatusText(rocket);

                if (missionBtn != null)
                {
                    MissionDef readyTest;
                    if (rocket != null && CareerMissions.TryGetReadyPartTest(rocket, out readyTest))
                    {
                        missionBtn.Text = "Run Test: " + readyTest.Title;
                        if (missionLabel != null)
                            missionLabel.Color = new Color(0.46f, 0.94f, 0.68f, 1f);
                    }
                    else
                    {
                        missionBtn.Text = string.Format("Missions ({0}/{1} Active)", CareerMissions.GetActiveCount(), CareerMissions.MaxActiveMissions);
                        if (missionLabel != null)
                            missionLabel.Color = CareerMissions.GetActiveCount() > 0
                                ? new Color(0.95f, 0.84f, 0.44f, 1f)
                                : new Color(0.75f, 0.83f, 0.92f, 1f);
                    }
                }

                bool expHighlight;
                if (expMissionLabel != null)
                    expMissionLabel.Text = CareerExperiments.GetHudStatusText(rocket, out expHighlight);
                else
                    expHighlight = false;

                if (expMissionBtn != null)
                {
                    expMissionBtn.Text = string.Format("Experiments ({0}/{1} Active)", CareerExperiments.GetActiveCount(), CareerExperiments.MaxActiveExperiments);
                    if (expMissionLabel != null)
                    {
                        expMissionLabel.Color = expHighlight
                            ? new Color(0.42f, 0.92f, 0.98f, 1f)
                            : (CareerExperiments.GetActiveCount() > 0
                                ? new Color(0.95f, 0.84f, 0.44f, 1f)
                                : new Color(0.75f, 0.83f, 0.92f, 1f));
                    }
                }

                if (rocket == null)
                {
                    Astronaut_EVA eva = ScienceSystem.GetActiveEva();
                    science.Text = "Science: " + banked.ToString("0");

                    if (eva != null && eva.location != null && eva.location.Value != null)
                    {
                        string bName, bDisp, sKey, sLabel;
                        ScienceSystem.DetectLocationSituation(eva.location.Value, out bName, out bDisp, out sKey, out sLabel);
                        string astroName = eva.astronaut != null && !string.IsNullOrEmpty(eva.astronaut.astronautName)
                            ? eva.astronaut.astronautName
                            : "Astronaut";
                        int flags = ScienceSystem.GetBodyFlagCount(bName);
                        int rocks = ScienceSystem.GetBodyRockCount(bName);

                        locationLabel.Text = string.Format("EVA ({0}): {1} - {2}", astroName, bDisp, sLabel);
                        expLabel.Text = string.Format("EVA Surface Data — Flags: {0}  |  Rocks: {1} ({2})", flags, rocks, bDisp);
                        expLabel.Color = new Color(0.46f, 0.92f, 0.72f, 1f);
                        if (instLabel != null)
                        {
                            instLabel.Text = "EVA Mode: Plant Flags & Collect Surface Rocks";
                            instLabel.Color = new Color(0.42f, 0.92f, 0.98f, 1f);
                        }
                        if (instBtn != null) instBtn.Text = "Board Vessel for Instruments";
                        if (conductBtn != null) conductBtn.Text = "EVA Active (Flags & Rocks Tracked)";
                        if (pendingBtn != null) pendingBtn.Text = "Pending Science (On Vessel)";
                    }
                    else
                    {
                        locationLabel.Text = "No active vessel";
                        expLabel.Text = "";
                        if (instLabel != null) instLabel.Text = "Instruments: None mounted";
                        if (instBtn != null) instBtn.Text = "Run Science Parts";
                        if (conductBtn != null) conductBtn.Text = "Conduct Science";
                        if (pendingBtn != null) pendingBtn.Text = "Pending Science (0)";
                    }
                    return;
                }

                double lostSci;
                int lostCount;
                ScienceSystem.ValidateControlOrDestroyPendingScience(rocket, out lostSci, out lostCount);
                if (lostSci > 0 && MsgDrawer.main != null)
                {
                    CareerAudio.PlayDeny();
                    MsgDrawer.main.Log(string.Format("No probe/capsule control — {0:0} pending Science destroyed!", lostSci));
                    PendingScienceWindow.RefreshNow();
                }

                int pendingCount;
                double pending = ScienceSystem.GetRocketPendingScience(rocket, out pendingCount);
                science.Text = pending > 0
                    ? string.Format("Science: {0:0} (+{1:0} pending)", banked, pending)
                    : string.Format("Science: {0:0}", banked);

                if (pendingBtn != null)
                {
                    pendingBtn.Text = pending > 0
                        ? string.Format("Pending Science: +{0:0} ({1})", pending, pendingCount)
                        : "Pending Science (0)";
                }

                ScienceSystem.ExperimentPreview prev = ScienceSystem.EvaluateCurrent(rocket);
                locationLabel.Text = prev.BodyDisplay + "  -  " + prev.SituationLabel;
                expLabel.Text = prev.StatusText;
                expLabel.Color = prev.Valid
                    ? (prev.IsRepeat ? new Color(0.95f, 0.84f, 0.42f, 1f) : new Color(0.46f, 0.92f, 0.72f, 1f))
                    : (prev.HasControl ? new Color(0.75f, 0.83f, 0.92f, 1f) : new Color(1f, 0.50f, 0.50f, 1f));

                if (conductBtn != null)
                {
                    if (prev.Valid)
                        conductBtn.Text = prev.IsRepeat
                            ? ("Conduct Telemetry (+" + prev.Yield.ToString("0") + " Sci)")
                            : ("Conduct Science (+" + prev.Yield.ToString("0") + " Sci)");
                    else if (prev.AlreadyPendingOnVessel)
                        conductBtn.Text = "Experiment Onboard";
                    else if (!prev.HasControl)
                        conductBtn.Text = "No Vessel Control";
                    else
                        conductBtn.Text = "Survey Complete";
                }

                ScienceSystem.AttachedInstrumentsPreview instPrev = ScienceSystem.EvaluateAttachedInstruments(rocket);
                if (instLabel != null)
                {
                    instLabel.Text = "Instruments: " + instPrev.StatusText;
                    instLabel.Color = instPrev.ReadyCount > 0
                        ? new Color(0.42f, 0.92f, 0.98f, 1f)
                        : (instPrev.AttachedCount > 0
                            ? new Color(0.75f, 0.83f, 0.92f, 1f)
                            : new Color(0.62f, 0.68f, 0.76f, 1f));
                }

                if (instBtn != null)
                {
                    if (instPrev.AttachedCount == 0)
                        instBtn.Text = "Run Science Parts (0 mounted)";
                    else if (!instPrev.HasControl)
                        instBtn.Text = "Science Parts: No Control";
                    else if (instPrev.ReadyCount > 0)
                        instBtn.Text = string.Format("Run {0} Science Part{1} (+{2:0} Sci)",
                            instPrev.ReadyCount,
                            instPrev.ReadyCount == 1 ? "" : "s",
                            instPrev.ReadyYield);
                    else
                        instBtn.Text = string.Format("Science Parts ({0} complete)", instPrev.AttachedCount);
                }
                }
                catch { }
            }
        }
    }
}
