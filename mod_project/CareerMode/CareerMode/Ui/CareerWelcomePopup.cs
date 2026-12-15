using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.UI.ModGUI;
using UITools;
using UnityEngine;
using UnityEngine.UI;
using Button = SFS.UI.ModGUI.Button;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// Native SFS ModGUI Welcome & Rules briefing window matching SFS's Challenges window style
    /// (frosted slate-blue panel with rounded translucent cards and SFS pill button).
    /// Uses zero separate Canvases, zero EventSystems, and zero TouchBlockers so Hub controls
    /// remain 100% clickable immediately after closing.
    /// </summary>
    public static class CareerWelcomePopup
    {
        public const string SeenUpgradeKey = "__career:seen_welcome";
        private const int WindowId = 0x43484D52;

        private static readonly Color CardTint = new Color(0.05f, 0.08f, 0.14f, 0.52f);
        private static readonly Color WarnCardTint = new Color(0.28f, 0.09f, 0.11f, 0.68f);

        private static GameObject holderGo;
        private static ClosableWindow window;
        private static GameObject windowGo;
        private static bool isOpen;

        public static bool IsOpen => isOpen && windowGo != null && windowGo.activeSelf;

        public static void ResetForScene()
        {
            if (holderGo != null)
                UnityEngine.Object.Destroy(holderGo);
            holderGo = null;
            window = null;
            windowGo = null;
            isOpen = false;
        }

        public static bool HasSeenWelcome()
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return false;
            return CareerState.main.state.unlocked_Upgrades.Contains(SeenUpgradeKey);
        }

        public static void MarkSeen()
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();
            if (!CareerState.main.state.unlocked_Upgrades.Contains(SeenUpgradeKey))
            {
                CareerState.main.state.unlocked_Upgrades.Add(SeenUpgradeKey);
                CareerSafe.SaveCareerPersistentState("WelcomeSeen", recordSnapshot: true, markHubOrBuildAuthoritative: true);
            }
        }

        public static void TryShowFirstTime()
        {
            if (!CareerSafe.IsCareerActive()) return;
            CareerEconomy.EnsureInitialized();
            if (!HasSeenWelcome())
            {
                MarkSeen();
                Open(playSound: false);
            }
        }

        public static void Open(bool playSound = true)
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (windowGo == null)
                Build();
            if (windowGo == null) return;

            if (holderGo != null)
                holderGo.transform.SetAsLastSibling();
            windowGo.SetActive(true);
            windowGo.transform.SetAsLastSibling();
            isOpen = true;
            EnsureTopSortingAndButtons();
            if (playSound)
                CareerAudio.PlayClick();
        }

        public static void Close()
        {
            if (!isOpen && (windowGo == null || !windowGo.activeSelf)) return;
            MarkSeen();
            CareerAudio.PlaySuccess();
            isOpen = false;
            if (windowGo != null)
                windowGo.SetActive(false);
        }

        private static void Build()
        {
            ResetForScene();

            holderGo = UiHost.CreateHolder("Hub_PC", "CareerMode Welcome");
            window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 960, 790, 0, 0, true, false, 0.96f, "Welcome to Realistic Career Mode", false);
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 12f, new RectOffset(24, 24, 16, 18), true);

            windowGo = window.gameObject;

            // Resolve SFS's native rounded sprite and the window's inner layout parent
            Label probe = Builder.CreateLabel(window, 10, 10, 0, 0, "");
            Transform contentParent = probe.gameObject.transform.parent;
            UnityEngine.Object.Destroy(probe.gameObject);

            Image winImg = windowGo.GetComponentInChildren<Image>(true);
            Sprite cardSprite = winImg != null ? winImg.sprite : null;

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Funds & Recovery", new Color(0.55f, 0.92f, 0.72f, 1f),
                "Parts cost Funds on launch. Recover crafts on Earth to refund 85% near the Space Center or 60% elsewhere on Earth.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "VAB Part Limits", new Color(0.58f, 0.85f, 1.00f, 1f),
                "VAB starts at Tier 1 (10 parts max). Upgrade through 5 tiers up to Unlimited parts as your Funds grow.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Recovery-Only Science", new Color(0.98f, 0.85f, 0.45f, 1f),
                "Run science in flight (>5 km AGL for Atmospheric Flight), orbit, and landings. Science banks when recovered on Earth.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Missions & Pod Transfers", new Color(0.80f, 0.74f, 1.00f, 1f),
                "Docking never clones mission logs or science. Open Pending Science to transfer data, or right-click a pod to inspect it.");

            AddCard(window, contentParent, cardSprite, 910, 138, WarnCardTint,
                "Notice: BP Editing & Part Clipping Are Not Supported", new Color(1.00f, 0.78f, 0.36f, 1f),
                "BP editing and Part Clipping are unsupported for Career Mode. PartEditor, PartText, and BuildSettings are automatically disabled in Career worlds only (Sandbox & Challenge remain untouched).");

            var gate = new ClickGate();
            Action closeAction = () =>
            {
                if (!gate.TryEnter()) return;
                Close();
            };
            Button contBtn = Builder.CreateButton(window, 460, 56, 0, 0, closeAction, "Understood — Continue");
            DisableRaycasts(contBtn.gameObject, keepRootRaycast: true);
            var guard = contBtn.gameObject.AddComponent<PopupButtonGuard>();
            guard.Configure(() => IsOpen, closeAction, gate);

            EnsureTopSortingAndButtons();
            windowGo.SetActive(false);
            isOpen = false;
        }

        private static void AddCard(
            ClosableWindow owner,
            Transform contentParent,
            Sprite cardSprite,
            int width,
            int height,
            Color bgTint,
            string title,
            Color titleColor,
            string body)
        {
            GameObject card = new GameObject("Card_" + title, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            card.transform.SetParent(contentParent, false);

            RectTransform rt = card.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, height);

            LayoutElement cardLe = card.GetComponent<LayoutElement>();
            cardLe.minWidth = width;
            cardLe.preferredWidth = width;
            cardLe.minHeight = height;
            cardLe.preferredHeight = height;

            Image img = card.GetComponent<Image>();
            if (cardSprite != null)
            {
                img.sprite = cardSprite;
                img.type = Image.Type.Sliced;
            }
            img.color = bgTint;
            img.raycastTarget = false;

            VerticalLayoutGroup vlg = card.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(18, 18, 10, 10);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            int innerW = width - 36;
            int bodyH = height - 54;

            Label headLbl = Builder.CreateLabel(owner, innerW, 30, 0, 0, title);
            headLbl.FontSize = 24;
            headLbl.Color = titleColor;
            headLbl.AutoFontResize = false;
            DisableRaycasts(headLbl.gameObject);
            ReParentWithLayout(headLbl.gameObject, card.transform, innerW, 30);

            Label bodyLbl = Builder.CreateLabel(owner, innerW, bodyH, 0, 0, body);
            bodyLbl.FontSize = 20;
            bodyLbl.Color = new Color(0.88f, 0.93f, 0.99f, 1f);
            bodyLbl.AutoFontResize = false;
            DisableRaycasts(bodyLbl.gameObject);
            ReParentWithLayout(bodyLbl.gameObject, card.transform, innerW, bodyH);
        }

        private static void ReParentWithLayout(GameObject go, Transform parent, int w, int h)
        {
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.minWidth = w;
            le.preferredWidth = w;
            le.minHeight = h;
            le.preferredHeight = h;
        }

        private static void EnsureTopSortingAndButtons()
        {
            if (windowGo == null) return;
            try
            {
                Canvas c = windowGo.GetComponent<Canvas>() ?? windowGo.AddComponent<Canvas>();
                c.overrideSorting = true;
                c.sortingOrder = 455;
                if (windowGo.GetComponent<GraphicRaycaster>() == null)
                    windowGo.AddComponent<GraphicRaycaster>();

                foreach (SFS.UI.Button sfsBtn in windowGo.GetComponentsInChildren<SFS.UI.Button>(true))
                {
                    if (sfsBtn == null) continue;
                    if (sfsBtn.gameObject.activeInHierarchy)
                    {
                        sfsBtn.enabled = false;
                        sfsBtn.enabled = true;
                    }
                }
            }
            catch { }
        }

        private static void DisableRaycasts(GameObject go, bool keepRootRaycast = false)
        {
            if (go == null) return;
            foreach (Graphic g in go.GetComponentsInChildren<Graphic>(true))
            {
                if (g == null) continue;
                if (keepRootRaycast && g.gameObject == go && !(g is UnityEngine.UI.Text)) continue;
                if (g is UnityEngine.UI.Text || !keepRootRaycast)
                    g.raycastTarget = false;
            }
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

        private class PopupButtonGuard : MonoBehaviour
        {
            private Func<bool> canInvoke;
            private Action action;
            private ClickGate gate;
            private RectTransform rt;
            private bool downInside;
            private Vector2 downPos;
            private bool pendingFallback;

            private static bool resolvedInput;
            private static MethodInfo getMouseDown;
            private static MethodInfo getMouseUp;
            private static PropertyInfo mousePosProp;

            public void Configure(Func<bool> allow, Action act, ClickGate clickGate)
            {
                canInvoke = allow;
                action = act;
                gate = clickGate;
                rt = transform as RectTransform;
            }

            private void Update()
            {
                if (rt == null || action == null || !gameObject.activeInHierarchy || (canInvoke != null && !canInvoke()))
                {
                    downInside = false;
                    pendingFallback = false;
                    return;
                }

                if (GetMouseDown())
                {
                    Vector2 pos = GetMousePos();
                    if (RectTransformUtility.RectangleContainsScreenPoint(rt, pos, GetCanvasCamera()))
                    {
                        downInside = true;
                        downPos = pos;
                    }
                    else
                    {
                        downInside = false;
                    }
                }

                if (downInside && GetMouseUp())
                {
                    downInside = false;
                    Vector2 pos = GetMousePos();
                    if (Vector2.Distance(downPos, pos) <= 14f &&
                        RectTransformUtility.RectangleContainsScreenPoint(rt, pos, GetCanvasCamera()))
                    {
                        pendingFallback = true;
                    }
                }
            }

            private void LateUpdate()
            {
                if (!pendingFallback) return;
                pendingFallback = false;
                if (gate != null && gate.WasInvokedRecently()) return;
                if (canInvoke != null && !canInvoke()) return;
                action?.Invoke();
            }

            private Camera GetCanvasCamera()
            {
                Canvas c = GetComponentInParent<Canvas>();
                if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay)
                    return c.worldCamera;
                return null;
            }

            private static void EnsureInput()
            {
                if (resolvedInput) return;
                resolvedInput = true;
                System.Type t = AccessTools.TypeByName("UnityEngine.Input");
                if (t == null) return;
                getMouseDown = t.GetMethod("GetMouseButtonDown", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                getMouseUp = t.GetMethod("GetMouseButtonUp", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                mousePosProp = t.GetProperty("mousePosition", BindingFlags.Public | BindingFlags.Static);
            }

            private static bool GetMouseDown()
            {
                EnsureInput();
                if (getMouseDown == null) return false;
                try { return (bool)getMouseDown.Invoke(null, new object[] { 0 }); }
                catch { return false; }
            }

            private static bool GetMouseUp()
            {
                EnsureInput();
                if (getMouseUp == null) return false;
                try { return (bool)getMouseUp.Invoke(null, new object[] { 0 }); }
                catch { return false; }
            }

            private static Vector2 GetMousePos()
            {
                EnsureInput();
                if (mousePosProp == null) return Vector2.zero;
                try
                {
                    Vector3 v = (Vector3)mousePosProp.GetValue(null, null);
                    return new Vector2(v.x, v.y);
                }
                catch { return Vector2.zero; }
            }
        }
    }
}
