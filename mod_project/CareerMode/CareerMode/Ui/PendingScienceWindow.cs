using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.UI.ModGUI;
using SFS.World;
using UITools;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Button = SFS.UI.ModGUI.Button;
using Image = UnityEngine.UI.Image;
using Text = UnityEngine.UI.Text;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// In-flight Pending Science & Mission Data window listing unrecovered experiments,
    /// Moon/Mars Tour progress, returnable mission tokens, click-based pod-to-pod
    /// science/data transfer, and a right-click Capsule/Probe data inspector.
    /// </summary>
    public static class PendingScienceWindow
    {
        private const int WindowId = 0x43484D46;
        private const int InspectorWindowId = 0x43484D48;
        private const float ClickDragThresholdPx = 10f;

        private enum TransferStep
        {
            Idle,
            PickingSource,
            PickingTarget
        }

        private static GameObject holderGo;
        private static GameObject windowGo;
        private static ClosableWindow window;
        private static Label controlLabel;
        private static Label totalLabel;
        private static Label missionLabel;
        private static Label listLabel;
        private static Label transferLabel;
        private static Button transferBtn;
        private static bool isVisible;

        // Click-based transfer state
        private static TransferStep transferStep = TransferStep.Idle;
        private static Part selectedSourcePod;
        private static Rocket selectedSourceRocket;
        private static bool leftClickPending;
        private static Vector2 leftDownPos;
        private static bool rightClickPending;
        private static Vector2 rightDownPos;

        // Right-click Capsule/Probe inspector state
        private static GameObject inspectorGo;
        private static ClosableWindow inspectorWindow;
        private static Label inspectorHeaderLabel;
        private static Label inspectorSummaryLabel;
        private static Label inspectorBodyLabel;
        private static Part inspectedPod;
        private static bool inspectorVisible;

        // On-screen pod badges shown while picking source/target pods (raycastTarget = false)
        private static GameObject badgeCanvasGo;
        private static Sprite badgeSprite;
        private static Font badgeFont;
        private static readonly List<PodBadgeView> badgePool = new List<PodBadgeView>();

        private class PodBadgeView
        {
            public GameObject Root;
            public RectTransform Rect;
            public Image Bg;
            public Text Label;
        }

        public static void ResetForScene()
        {
            if (holderGo != null)
                UnityEngine.Object.Destroy(holderGo);
            holderGo = null;
            windowGo = null;
            window = null;
            controlLabel = null;
            totalLabel = null;
            missionLabel = null;
            listLabel = null;
            transferLabel = null;
            transferBtn = null;
            isVisible = false;

            transferStep = TransferStep.Idle;
            selectedSourcePod = null;
            selectedSourceRocket = null;
            leftClickPending = false;
            rightClickPending = false;

            inspectorGo = null;
            inspectorWindow = null;
            inspectorHeaderLabel = null;
            inspectorSummaryLabel = null;
            inspectorBodyLabel = null;
            inspectedPod = null;
            inspectorVisible = false;

            if (badgeCanvasGo != null)
                UnityEngine.Object.Destroy(badgeCanvasGo);
            badgeCanvasGo = null;
            badgeSprite = null;
            badgeFont = null;
            badgePool.Clear();
        }

        public static void Create()
        {
            if (!CareerSafe.IsCareerActive()) return;

            ResetForScene();
            holderGo = UiHost.CreateHolder("World_PC", "CareerMode PendingScience");
            window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 580, 720, -240, -180, true, true, 0.96f, "Pending Science & Data", false);
            window.RegisterPermanentSaving("CareerMode.PendingSciWindow");
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperLeft, 8f, new RectOffset(18, 18, 14, 14), true);

            controlLabel = Builder.CreateLabel(window, 544, 30, 0, 0, "Control: -");
            controlLabel.FontSize = 21;
            controlLabel.AutoFontResize = false;
            DisableLabelRaycast(controlLabel.gameObject);

            totalLabel = Builder.CreateLabel(window, 544, 32, 0, 0, "Total Onboard: 0 Sci");
            totalLabel.FontSize = 23;
            totalLabel.AutoFontResize = false;
            DisableLabelRaycast(totalLabel.gameObject);

            missionLabel = Builder.CreateLabel(window, 544, 30, 0, 0, "Tours / Tokens: -");
            missionLabel.FontSize = 20;
            missionLabel.AutoFontResize = false;
            DisableLabelRaycast(missionLabel.gameObject);

            listLabel = Builder.CreateLabel(window, 544, 286, 0, 0, "No unrecovered experiments onboard.");
            listLabel.FontSize = 20;
            listLabel.AutoFontResize = false;
            DisableLabelRaycast(listLabel.gameObject);

            transferLabel = Builder.CreateLabel(window, 544, 94, 0, 0, "Pod Transfer: Dock 2+ Capsules/Probes to transfer");
            transferLabel.FontSize = 20;
            transferLabel.AutoFontResize = false;
            DisableLabelRaycast(transferLabel.gameObject);

            transferBtn = Builder.CreateButton(window, 544, 50, 0, 0, OnTransferClicked, "Transfer Science");

            Builder.CreateButton(window, 544, 48, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                Close();
            }, "Close");

            windowGo = window.gameObject;
            windowGo.AddComponent<WindowRefresher>();
            windowGo.SetActive(false);
            isVisible = false;

            CreateInspectorWindow(holderGo.transform);
        }

        private static void DisableLabelRaycast(GameObject go)
        {
            if (go == null) return;
            foreach (Graphic g in go.GetComponentsInChildren<Graphic>(true))
                if (g != null) g.raycastTarget = false;
        }

        public static bool IsOpen =>
            (isVisible && windowGo != null && windowGo.activeSelf) ||
            (inspectorVisible && inspectorGo != null && inspectorGo.activeSelf);

        private static void CreateInspectorWindow(Transform holderParent)
        {
            inspectorWindow = UIToolsBuilder.CreateClosableWindow(
                holderParent, InspectorWindowId, 540, 580, 260, -120, true, true, 0.96f, "Capsule / Probe Storage", false);
            inspectorWindow.RegisterPermanentSaving("CareerMode.PodInspector");
            inspectorWindow.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperLeft, 8f, new RectOffset(18, 18, 14, 14), true);

            inspectorHeaderLabel = Builder.CreateLabel(inspectorWindow, 504, 34, 0, 0, "Pod: -");
            inspectorHeaderLabel.FontSize = 23;
            inspectorHeaderLabel.AutoFontResize = false;
            DisableLabelRaycast(inspectorHeaderLabel.gameObject);

            inspectorSummaryLabel = Builder.CreateLabel(inspectorWindow, 504, 30, 0, 0, "Pending: 0 Sci");
            inspectorSummaryLabel.FontSize = 20;
            inspectorSummaryLabel.AutoFontResize = false;
            DisableLabelRaycast(inspectorSummaryLabel.gameObject);

            inspectorBodyLabel = Builder.CreateLabel(inspectorWindow, 504, 350, 0, 0, "No experiments stored in this pod.");
            inspectorBodyLabel.FontSize = 20;
            inspectorBodyLabel.AutoFontResize = false;
            DisableLabelRaycast(inspectorBodyLabel.gameObject);

            Builder.CreateButton(inspectorWindow, 504, 48, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                ClosePodInspector();
            }, "Close");

            inspectorGo = inspectorWindow.gameObject;
            inspectorGo.AddComponent<InspectorRefresher>();
            inspectorGo.SetActive(false);
            inspectorVisible = false;
        }

        private static void OnTransferClicked()
        {
            if (transferStep != TransferStep.Idle)
            {
                CareerAudio.PlayClick();
                CancelTransferMode("Pod transfer cancelled.");
                return;
            }

            Rocket rocket = GetActiveRocket();
            if (rocket == null)
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log("Switch to an active rocket first.");
                return;
            }

            var pods = PodLedger.GetCommandPods(rocket);
            if (pods.Count < 2)
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log("Requires at least 2 docked Capsules/Probes to transfer data.");
                return;
            }

            transferStep = TransferStep.PickingSource;
            selectedSourcePod = null;
            selectedSourceRocket = rocket;
            leftClickPending = false;
            CareerAudio.PlayClick();
            MsgDrawer.main.Log("Click the SOURCE Capsule/Probe on your rocket (ESC to cancel).");
            RefreshNow();
            UpdatePodBadges();
        }

        public static void CancelTransferModeExternal()
        {
            if (transferStep != TransferStep.Idle)
                CancelTransferMode();
        }

        private static void CancelTransferMode(string logMessage = null)
        {
            bool wasPicking = transferStep != TransferStep.Idle;
            transferStep = TransferStep.Idle;
            selectedSourcePod = null;
            selectedSourceRocket = null;
            leftClickPending = false;
            HideAllBadges();
            if (wasPicking && !string.IsNullOrEmpty(logMessage) && MsgDrawer.main != null)
                MsgDrawer.main.Log(logMessage);
            RefreshNow();
        }

        public static void Open()
        {
            if (windowGo == null) Create();
            if (windowGo == null) return;
            if (holderGo != null) holderGo.transform.SetAsLastSibling();
            windowGo.SetActive(true);
            windowGo.transform.SetAsLastSibling();
            isVisible = true;
            RefreshNow();
        }

        public static void Close()
        {
            isVisible = false;
            if (transferStep != TransferStep.Idle)
                CancelTransferMode();
            if (windowGo != null) windowGo.SetActive(false);
        }

        public static void Toggle()
        {
            if (windowGo != null && windowGo.activeSelf) Close();
            else Open();
        }

        public static void OpenPodInspector(Part pod)
        {
            if (pod == null) return;
            if (windowGo == null) Create();
            if (inspectorGo == null) return;

            if (holderGo != null) holderGo.transform.SetAsLastSibling();
            inspectedPod = pod;
            inspectorVisible = true;
            inspectorGo.SetActive(true);
            inspectorGo.transform.SetAsLastSibling();
            RefreshPodInspector();
        }

        public static void ClosePodInspector()
        {
            inspectorVisible = false;
            inspectedPod = null;
            if (inspectorGo != null) inspectorGo.SetActive(false);
        }

        /// <summary>
        /// Called every frame from CareerHud so right-clicking any Capsule/Probe works at all times,
        /// and click-based Transfer Science picking works smoothly even if PendingScienceWindow is moved aside.
        /// </summary>
        public static void TickPodInteraction()
        {
            if (!CareerSafe.IsCareerActive()) return;

            Rocket activeRocket = GetActiveRocket();

            // Validate active transfer picking session
            if (transferStep != TransferStep.Idle)
            {
                if (InputHelper.GetKeyDown("escape"))
                {
                    CareerAudio.PlayClick();
                    CancelTransferMode("Pod transfer cancelled.");
                    return;
                }

                if (activeRocket == null || !ReferenceEquals(activeRocket, selectedSourceRocket))
                {
                    CancelTransferMode("Pod transfer cancelled (active vessel changed).");
                    return;
                }

                var pods = PodLedger.GetCommandPods(activeRocket);
                if (pods.Count < 2)
                {
                    CancelTransferMode("Pod transfer cancelled (requires 2+ docked pods).");
                    return;
                }

                if (transferStep == TransferStep.PickingTarget &&
                    (selectedSourcePod == null || !pods.Contains(selectedSourcePod)))
                {
                    CancelTransferMode("Source pod is no longer attached.");
                    return;
                }

                if (windowGo == null || !windowGo.activeSelf)
                {
                    CancelTransferMode();
                    return;
                }

                UpdatePodBadges();
                HandleTransferMouse(activeRocket);
            }
            else
            {
                HideAllBadges();
            }

            HandleRightClickInspect();
        }

        private static void HandleTransferMouse(Rocket activeRocket)
        {
            if (IsMapOpen())
            {
                leftClickPending = false;
                return;
            }

            Vector3 mpos3 = InputHelper.GetMousePosition();
            Vector2 mpos = new Vector2(mpos3.x, mpos3.y);

            if (InputHelper.GetMouseButtonDown(0))
            {
                if (!IsPointerOverUi())
                {
                    leftClickPending = true;
                    leftDownPos = mpos;
                }
                else
                {
                    leftClickPending = false;
                }
            }

            if (leftClickPending && InputHelper.GetMouseButtonUp(0))
            {
                leftClickPending = false;
                if (IsPointerOverUi()) return;
                if (Vector2.Distance(leftDownPos, mpos) > ClickDragThresholdPx) return;

                Part hitPod = FindPodAtScreenPos(mpos, activeRocket);
                if (hitPod == null)
                {
                    CareerAudio.PlayDeny();
                    MsgDrawer.main.Log("Click directly on a Capsule or Probe on your active rocket.");
                    return;
                }

                if (transferStep == TransferStep.PickingSource)
                {
                    if (!PodHasAnyTransferableData(activeRocket, hitPod))
                    {
                        CareerAudio.PlayDeny();
                        MsgDrawer.main.Log("Selected pod has no science or mission logs. Click a pod holding data.");
                        return;
                    }

                    selectedSourcePod = hitPod;
                    transferStep = TransferStep.PickingTarget;
                    CareerAudio.PlayClick();
                    MsgDrawer.main.Log("Source: " + GetPodDisplayTitle(hitPod) + ". Now click the TARGET Capsule/Probe.");
                    RefreshNow();
                    UpdatePodBadges();
                }
                else if (transferStep == TransferStep.PickingTarget)
                {
                    if (ReferenceEquals(hitPod, selectedSourcePod))
                    {
                        CareerAudio.PlayDeny();
                        MsgDrawer.main.Log("Target must be a different Capsule/Probe than the Source.");
                        return;
                    }

                    string msg;
                    if (PodLedger.TransferAllData(selectedSourcePod, hitPod, out msg))
                        CareerAudio.PlaySuccess();
                    else
                        CareerAudio.PlayDeny();

                    MsgDrawer.main.Log(msg);
                    transferStep = TransferStep.Idle;
                    selectedSourcePod = null;
                    selectedSourceRocket = null;
                    HideAllBadges();
                    RefreshNow();
                }
            }
        }

        private static void HandleRightClickInspect()
        {
            if (IsMapOpen())
            {
                rightClickPending = false;
                return;
            }

            Vector3 mpos3 = InputHelper.GetMousePosition();
            Vector2 mpos = new Vector2(mpos3.x, mpos3.y);

            if (InputHelper.GetMouseButtonDown(1))
            {
                if (!IsPointerOverUi())
                {
                    rightClickPending = true;
                    rightDownPos = mpos;
                }
                else
                {
                    rightClickPending = false;
                }
            }

            if (rightClickPending && InputHelper.GetMouseButtonUp(1))
            {
                rightClickPending = false;
                if (IsPointerOverUi()) return;
                if (Vector2.Distance(rightDownPos, mpos) > ClickDragThresholdPx) return;

                Part hitPod = FindPodAtScreenPos(mpos, null);
                if (hitPod != null)
                {
                    CareerAudio.PlayClick();
                    OpenPodInspector(hitPod);
                }
            }
        }

        private static bool PodHasAnyTransferableData(Rocket rocket, Part pod)
        {
            if (rocket == null || pod == null) return false;
            foreach (var s in PodLedger.GetRocketPodSummaries(rocket))
            {
                if (ReferenceEquals(s.Part, pod))
                    return s.HasAnyData;
            }
            int cnt;
            return ScienceSystem.GetPartPendingScience(pod, out cnt) > 0 || PodLedger.GetPodMissionLogLines(pod).Count > 0;
        }

        private static string GetPodDisplayTitle(Part pod)
        {
            if (pod == null) return "Pod";
            string title = pod.name;
            try { title = pod.GetDisplayName(); } catch { }
            string id = PodLedger.GetOrCreatePodId(pod);
            if (!string.IsNullOrEmpty(id))
                return title + " [" + id.Substring(0, Math.Min(4, id.Length)) + "]";
            return title;
        }

        private static Rocket GetActiveRocket()
        {
            return PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
        }

        private static bool IsPointerOverUi()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        private static Camera ResolveWorldCamera()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.isActiveAndEnabled && cam.targetTexture == null)
                return cam;

            foreach (Camera c in Camera.allCameras)
            {
                if (c != null && c.isActiveAndEnabled && c.targetTexture == null)
                    return c;
            }
            return null;
        }

        private static Part FindPodAtScreenPos(Vector2 screenPos, Rocket limitToRocket)
        {
            Camera cam = ResolveWorldCamera();
            if (cam == null) return null;

            var rockets = new List<Rocket>();
            if (limitToRocket != null)
            {
                rockets.Add(limitToRocket);
            }
            else
            {
                Rocket active = GetActiveRocket();
                if (active != null) rockets.Add(active);
                foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None))
                {
                    if (r != null && !ReferenceEquals(r, active))
                        rockets.Add(r);
                }
            }

            Part bestPod = null;
            float bestDistSq = float.MaxValue;

            foreach (Rocket r in rockets)
            {
                if (r == null) continue;
                foreach (Part pod in PodLedger.GetCommandPods(r))
                {
                    if (pod == null || !pod.gameObject.activeInHierarchy) continue;

                    Rect screenRect;
                    Vector2 screenCenter;
                    if (!TryGetPodScreenRect(cam, pod, out screenRect, out screenCenter))
                        continue;

                    if (!screenRect.Contains(screenPos))
                        continue;

                    float dSq = (screenPos - screenCenter).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestPod = pod;
                    }
                }
            }

            return bestPod;
        }

        private static bool TryGetPodScreenRect(Camera cam, Part pod, out Rect screenRect, out Vector2 screenCenter)
        {
            screenRect = default(Rect);
            screenCenter = default(Vector2);
            if (cam == null || pod == null) return false;

            Bounds bounds = default(Bounds);
            bool hasBounds = false;

            foreach (Renderer r in pod.GetComponentsInChildren<Renderer>(false))
            {
                if (r == null || !r.enabled) continue;
                Bounds rb = r.bounds;
                if (rb.size.sqrMagnitude < 0.0001f) continue;

                if (!hasBounds)
                {
                    bounds = rb;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(rb);
                }
            }

            if (!hasBounds)
                bounds = new Bounds(pod.transform.position, new Vector3(1.8f, 1.8f, 1.8f));

            bounds.Expand(0.35f);

            Vector3 c = bounds.center;
            Vector3 cScreen = cam.WorldToScreenPoint(c);
            if (cScreen.z <= 0.01f) return false;
            screenCenter = new Vector2(cScreen.x, cScreen.y);

            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            float sxMin = float.MaxValue, syMin = float.MaxValue;
            float sxMax = float.MinValue, syMax = float.MinValue;
            bool anyCorner = false;

            for (int xi = 0; xi < 2; xi++)
                for (int yi = 0; yi < 2; yi++)
                    for (int zi = 0; zi < 2; zi++)
                    {
                        Vector3 corner = new Vector3(
                            xi == 0 ? min.x : max.x,
                            yi == 0 ? min.y : max.y,
                            zi == 0 ? min.z : max.z);
                        Vector3 sp = cam.WorldToScreenPoint(corner);
                        if (sp.z <= 0.01f) continue;
                        anyCorner = true;
                        if (sp.x < sxMin) sxMin = sp.x;
                        if (sp.y < syMin) syMin = sp.y;
                        if (sp.x > sxMax) sxMax = sp.x;
                        if (sp.y > syMax) syMax = sp.y;
                    }

            if (!anyCorner) return false;

            const float minSizePx = 38f;
            float w = Mathf.Max(minSizePx, (sxMax - sxMin) + 12f);
            float h = Mathf.Max(minSizePx, (syMax - syMin) + 12f);
            float cx = (sxMin + sxMax) * 0.5f;
            float cy = (syMin + syMax) * 0.5f;

            screenRect = new Rect(cx - w * 0.5f, cy - h * 0.5f, w, h);
            return true;
        }

        private static void EnsureBadgeCanvas()
        {
            if (badgeCanvasGo != null) return;

            if (badgeFont == null)
            {
                if (windowGo != null)
                {
                    Text existing = windowGo.GetComponentInChildren<Text>(true);
                    if (existing != null) badgeFont = existing.font;
                }
                if (badgeFont == null)
                {
                    foreach (Font f in UnityEngine.Resources.FindObjectsOfTypeAll<Font>())
                    {
                        if (f != null) { badgeFont = f; break; }
                    }
                }
                if (badgeFont == null)
                    badgeFont = UnityEngine.Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            if (badgeSprite == null && windowGo != null)
            {
                Image winImg = windowGo.GetComponentInChildren<Image>(true);
                if (winImg != null) badgeSprite = winImg.sprite;
            }

            badgeCanvasGo = new GameObject(
                "CareerMode_PodBadges",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler));

            Scene worldScene = SceneManager.GetSceneByName("World_PC");
            if (worldScene.IsValid() && worldScene.isLoaded)
                SceneManager.MoveGameObjectToScene(badgeCanvasGo, worldScene);

            Canvas c = badgeCanvasGo.GetComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = 500;

            CanvasScaler cs = badgeCanvasGo.GetComponent<CanvasScaler>();
            cs.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            cs.scaleFactor = 1f;
        }

        private static PodBadgeView GetOrCreateBadge(int index)
        {
            while (badgePool.Count <= index)
            {
                GameObject root = new GameObject("PodBadge_" + badgePool.Count, typeof(RectTransform), typeof(Image));
                root.transform.SetParent(badgeCanvasGo.transform, false);

                RectTransform rt = root.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.zero;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(210f, 32f);

                Image bg = root.GetComponent<Image>();
                if (badgeSprite != null)
                {
                    bg.sprite = badgeSprite;
                    bg.type = Image.Type.Sliced;
                }
                bg.raycastTarget = false;

                GameObject txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
                txtGo.transform.SetParent(root.transform, false);
                RectTransform trt = txtGo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = new Vector2(6f, 2f);
                trt.offsetMax = new Vector2(-6f, -2f);

                Text lbl = txtGo.GetComponent<Text>();
                lbl.font = badgeFont;
                lbl.fontSize = 15;
                lbl.fontStyle = FontStyle.Bold;
                lbl.alignment = TextAnchor.MiddleCenter;
                lbl.horizontalOverflow = HorizontalWrapMode.Overflow;
                lbl.verticalOverflow = VerticalWrapMode.Overflow;
                lbl.raycastTarget = false;

                badgePool.Add(new PodBadgeView { Root = root, Rect = rt, Bg = bg, Label = lbl });
            }
            return badgePool[index];
        }

        private static void HideAllBadges()
        {
            for (int i = 0; i < badgePool.Count; i++)
            {
                if (badgePool[i].Root != null && badgePool[i].Root.activeSelf)
                    badgePool[i].Root.SetActive(false);
            }
        }

        private static void UpdatePodBadges()
        {
            if (transferStep == TransferStep.Idle || IsMapOpen())
            {
                HideAllBadges();
                return;
            }

            Rocket rocket = GetActiveRocket();
            Camera cam = ResolveWorldCamera();
            if (rocket == null || cam == null)
            {
                HideAllBadges();
                return;
            }

            EnsureBadgeCanvas();
            var summaries = PodLedger.GetRocketPodSummaries(rocket);
            int used = 0;

            for (int i = 0; i < summaries.Count; i++)
            {
                var s = summaries[i];
                if (s.Part == null || !s.Part.gameObject.activeInHierarchy) continue;

                Rect rect;
                Vector2 center;
                if (!TryGetPodScreenRect(cam, s.Part, out rect, out center)) continue;

                PodBadgeView badge = GetOrCreateBadge(used++);
                badge.Root.SetActive(true);

                float px = Mathf.Clamp(center.x, 115f, Mathf.Max(115f, Screen.width - 115f));
                float py = Mathf.Clamp(rect.yMax + 20f, 24f, Mathf.Max(24f, Screen.height - 24f));
                badge.Rect.anchoredPosition = new Vector2(px, py);

                if (transferStep == TransferStep.PickingSource)
                {
                    if (s.HasAnyData)
                    {
                        badge.Label.text = string.Format("CLICK SOURCE (+{0:0} Sci)", s.PendingScienceTotal);
                        badge.Bg.color = new Color(0.08f, 0.36f, 0.58f, 0.92f);
                        badge.Label.color = new Color(0.84f, 0.96f, 1.00f, 1f);
                    }
                    else
                    {
                        badge.Label.text = "EMPTY POD";
                        badge.Bg.color = new Color(0.16f, 0.19f, 0.25f, 0.80f);
                        badge.Label.color = new Color(0.68f, 0.74f, 0.82f, 1f);
                    }
                }
                else
                {
                    if (ReferenceEquals(s.Part, selectedSourcePod))
                    {
                        badge.Label.text = "SOURCE POD";
                        badge.Bg.color = new Color(0.66f, 0.40f, 0.08f, 0.95f);
                        badge.Label.color = new Color(1.00f, 0.94f, 0.72f, 1f);
                    }
                    else
                    {
                        badge.Label.text = "CLICK TARGET";
                        badge.Bg.color = new Color(0.10f, 0.48f, 0.28f, 0.94f);
                        badge.Label.color = new Color(0.84f, 1.00f, 0.88f, 1f);
                    }
                }
            }

            for (int i = used; i < badgePool.Count; i++)
            {
                if (badgePool[i].Root != null && badgePool[i].Root.activeSelf)
                    badgePool[i].Root.SetActive(false);
            }
        }

        public static void RefreshNow()
        {
            if (windowGo == null || !windowGo.activeSelf) return;

            Rocket rocket = GetActiveRocket();
            if (rocket == null)
            {
                controlLabel.Text = "Control: No active vessel";
                totalLabel.Text = "Total Onboard: 0 Sci";
                missionLabel.Text = "Tours / Tokens: -";
                listLabel.Text = "Switch to a vessel with a Capsule or Probe to view pending experiments.";
                transferLabel.Text = "Pod Transfer: No active vessel\nTip: Right-click any Capsule/Probe to inspect its stored data.";
                if (transferBtn != null) transferBtn.Text = "Transfer Science";
                return;
            }

            bool hasControl = ScienceSystem.HasValidControl(rocket);
            Part cmd = ScienceSystem.FindCommandPart(rocket);
            string cmdName = cmd != null ? cmd.name : "None";
            if (cmd != null)
            {
                try { cmdName = cmd.GetDisplayName(); } catch { }
            }

            controlLabel.Text = hasControl
                ? ("Control: Active (" + cmdName + ")")
                : "Control: NONE — No Probe/Capsule (Data Lost)";

            List<ScienceSystem.PendingExperimentRecord> items = ScienceSystem.GetRocketPendingDetails(rocket);
            int count;
            double total = ScienceSystem.GetRocketPendingScience(rocket, out count);

            totalLabel.Text = string.Format("Total Onboard: +{0:0} Sci ({1} {2})",
                total, count, count == 1 ? "experiment" : "experiments");

            int moonSites = PodLedger.GetRocketMaxMoonTourSites(rocket);
            int marsBodies = PodLedger.GetRocketBestMarsGrandTourCount(rocket);
            var pods = PodLedger.GetRocketPodSummaries(rocket);
            int totalTokens = 0;
            foreach (var p in pods) totalTokens += p.ReturnTokenCount;

            missionLabel.Text = string.Format("Moon Tour: {0}/3  |  Mars Tour: {1}/3  |  Return Tokens: {2}",
                moonSites, marsBodies, totalTokens);

            if (items.Count == 0)
            {
                listLabel.Text = "No pending science experiments stored onboard.\n\nUse 'Conduct Science' or click/stage mounted Science Parts (or press 'Run Science Parts') across different bodies & zones.\n\nRight-click any Capsule or Probe on your rocket to inspect its individual data.";
            }
            else
            {
                var sb = new StringBuilder();
                int shown = 0;
                int maxShow = 10;
                foreach (var rec in items)
                {
                    if (shown >= maxShow)
                    {
                        sb.AppendLine(string.Format("... and {0} more experiment(s)", items.Count - maxShow));
                        break;
                    }
                    string instTag = string.IsNullOrEmpty(rec.InstrumentTitle) ? "" : ("[" + rec.InstrumentTitle + "] ");
                    sb.AppendLine(string.Format("- {0}{1} ({2}): +{3:0} Sci {4}",
                        instTag,
                        rec.BodyDisplay,
                        rec.SituationLabel,
                        rec.Yield,
                        rec.IsRepeat ? "[Telemetry]" : "[1st Survey]"));
                    shown++;
                }
                listLabel.Text = sb.ToString().TrimEnd();
            }

            if (pods.Count < 2)
            {
                transferLabel.Text = "Pod Transfer: 1 command pod onboard.\nDock a 2nd Capsule/Probe to transfer science.\nRight-click any pod to view its stored experiments.";
                if (transferBtn != null) transferBtn.Text = "Transfer Unavailable (Need 2 Pods)";
            }
            else if (transferStep == TransferStep.PickingSource)
            {
                transferLabel.Text = "Step 1/2: Left-click the SOURCE Capsule/Probe on your rocket.\n(Press ESC or click Cancel Transfer to abort)";
                if (transferBtn != null) transferBtn.Text = "Cancel Transfer";
            }
            else if (transferStep == TransferStep.PickingTarget)
            {
                string srcTitle = GetPodDisplayTitle(selectedSourcePod);
                transferLabel.Text = string.Format(
                    "Step 2/2: Source = {0}.\nLeft-click the TARGET Capsule/Probe on your rocket.",
                    srcTitle);
                if (transferBtn != null) transferBtn.Text = "Cancel Transfer";
            }
            else
            {
                transferLabel.Text = string.Format(
                    "Pod Transfer ({0} command pods docked):\nClick 'Transfer Science', then click Source -> Target on rocket.\nTip: Right-click any pod to inspect its experiments.",
                    pods.Count);
                if (transferBtn != null) transferBtn.Text = "Transfer Science";
            }
        }

        private static void RefreshPodInspector()
        {
            if (inspectorGo == null || !inspectorGo.activeSelf) return;

            if (inspectedPod == null)
            {
                inspectorHeaderLabel.Text = "Pod: Unavailable";
                inspectorSummaryLabel.Text = "This Capsule/Probe is no longer loaded.";
                inspectorBodyLabel.Text = "Right-click another Capsule or Probe on your rocket to inspect its stored science and mission logs.";
                return;
            }

            string podTitle = GetPodDisplayTitle(inspectedPod);
            int expCount;
            double sciTotal = ScienceSystem.GetPartPendingScience(inspectedPod, out expCount);
            List<ScienceSystem.PendingExperimentRecord> exps = ScienceSystem.GetPartPendingDetails(inspectedPod);
            List<string> logs = PodLedger.GetPodMissionLogLines(inspectedPod);

            inspectorHeaderLabel.Text = podTitle;
            inspectorSummaryLabel.Text = string.Format("Stored: +{0:0} Sci  ({1} exp, {2} mission log{3})",
                sciTotal, expCount, logs.Count, logs.Count == 1 ? "" : "s");

            if (exps.Count == 0 && logs.Count == 0)
            {
                inspectorBodyLabel.Text = "No pending experiments or mission logs stored inside this pod.\n\nConduct science while controlled by this pod, or transfer data into it using 'Transfer Science'.";
                return;
            }

            var sb = new StringBuilder();
            if (exps.Count > 0)
            {
                sb.AppendLine("Experiments:");
                int shown = 0;
                foreach (var rec in exps)
                {
                    if (shown >= 9)
                    {
                        sb.AppendLine(string.Format("... and {0} more experiment(s)", exps.Count - shown));
                        break;
                    }
                    string instTag = string.IsNullOrEmpty(rec.InstrumentTitle) ? "" : ("[" + rec.InstrumentTitle + "] ");
                    sb.AppendLine(string.Format("- {0}{1} ({2}): +{3:0} Sci {4}",
                        instTag,
                        rec.BodyDisplay,
                        rec.SituationLabel,
                        rec.Yield,
                        rec.IsRepeat ? "[Telemetry]" : "[1st Survey]"));
                    shown++;
                }
            }

            if (logs.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine("Mission Logs:");
                int shownLogs = 0;
                foreach (string line in logs)
                {
                    if (shownLogs >= 5)
                    {
                        sb.AppendLine(string.Format("... and {0} more log(s)", logs.Count - shownLogs));
                        break;
                    }
                    sb.AppendLine("- " + line);
                    shownLogs++;
                }
            }

            inspectorBodyLabel.Text = sb.ToString().TrimEnd();
        }

        private class WindowRefresher : MonoBehaviour
        {
            private float next;
            private void Update()
            {
                if (!isVisible || Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.35f;
                RefreshNow();
            }
        }

        private class InspectorRefresher : MonoBehaviour
        {
            private float next;
            private void Update()
            {
                if (!inspectorVisible || Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.35f;
                RefreshPodInspector();
            }
        }

        // Reflection helpers so we don't require InputLegacyModule or Map assembly compile-time refs
        private static bool mapResolved;
        private static FieldInfo mapManagerField;
        private static PropertyInfo mapManagerProp;
        private static MemberInfo mapModeMember;
        private static PropertyInfo boolLocalValueProp;

        private static bool IsMapOpen()
        {
            try
            {
                if (!mapResolved)
                {
                    mapResolved = true;
                    System.Type mapType = AccessTools.TypeByName("SFS.World.Maps.Map");
                    if (mapType != null)
                    {
                        mapManagerField = mapType.GetField("manager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        mapManagerProp = mapType.GetProperty("manager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    }
                }

                object mgr = mapManagerField != null ? mapManagerField.GetValue(null)
                    : (mapManagerProp != null ? mapManagerProp.GetValue(null, null) : null);
                if (mgr == null) return false;

                if (mapModeMember == null)
                {
                    System.Type mt = mgr.GetType();
                    mapModeMember = (MemberInfo)mt.GetField("mapMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        ?? mt.GetProperty("mapMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }
                if (mapModeMember == null) return false;

                object modeObj = mapModeMember is FieldInfo fi
                    ? fi.GetValue(mgr)
                    : ((PropertyInfo)mapModeMember).GetValue(mgr, null);
                if (modeObj == null) return false;
                if (modeObj is bool b) return b;

                if (boolLocalValueProp == null)
                    boolLocalValueProp = modeObj.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (boolLocalValueProp != null)
                {
                    object val = boolLocalValueProp.GetValue(modeObj, null);
                    if (val is bool bv) return bv;
                }
            }
            catch { }
            return false;
        }

        private static class InputHelper
        {
            private static bool resolved;
            private static MethodInfo getMouseDown;
            private static MethodInfo getMouseUp;
            private static MethodInfo getKeyDown;
            private static PropertyInfo mousePosProp;

            private static void EnsureResolved()
            {
                if (resolved) return;
                resolved = true;
                System.Type inputType = AccessTools.TypeByName("UnityEngine.Input");
                if (inputType == null) return;
                getMouseDown = inputType.GetMethod("GetMouseButtonDown", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                getMouseUp = inputType.GetMethod("GetMouseButtonUp", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                getKeyDown = inputType.GetMethod("GetKeyDown", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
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

            public static bool GetKeyDown(string keyName)
            {
                EnsureResolved();
                if (getKeyDown == null) return false;
                try { return (bool)getKeyDown.Invoke(null, new object[] { keyName }); }
                catch { return false; }
            }

            public static Vector3 GetMousePosition()
            {
                EnsureResolved();
                if (mousePosProp == null) return Vector3.zero;
                try { return (Vector3)mousePosProp.GetValue(null, null); }
                catch { return Vector3.zero; }
            }
        }
    }
}
