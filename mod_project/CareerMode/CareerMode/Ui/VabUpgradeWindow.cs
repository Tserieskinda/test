using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.UI;
using SFS.UI.ModGUI;
using UITools;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Button = SFS.UI.ModGUI.Button;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// Native SFS ModGUI VAB Upgrades window matching SFS's Challenges / Career window aesthetic:
    /// translucent dark-slate rounded Tier cards inside a native ClosableWindow, using genuine SFS
    /// fonts, buttons, and sprites. Works seamlessly in both Hub and Build scenes.
    /// </summary>
    public static class VabUpgradeWindow
    {
        private const int WindowId = 0x43484D51;

        private static readonly Color CardDefaultTint = new Color(0.05f, 0.08f, 0.14f, 0.52f);
        private static readonly Color CardOwnedTint = new Color(0.08f, 0.22f, 0.22f, 0.65f);
        private static readonly Color CardNextTint = new Color(0.11f, 0.22f, 0.36f, 0.72f);

        private static GameObject holderGo;
        private static ClosableWindow window;
        private static GameObject windowGo;
        private static Label fundsLabel;
        private static Label capSummaryLabel;
        private static readonly List<TierRow> tierRows = new List<TierRow>();
        private static bool isOpen;

        private class TierRow
        {
            public VabLevel Info;
            public Image CardBg;
            public Label Title;
            public Label Details;
            public Button ActionBtn;
            public SFS.UI.Button SfsBtn;
            public bool CanUpgrade;
        }

        public static bool IsOpen => isOpen && windowGo != null && windowGo.activeSelf;

        public static void ResetForScene()
        {
            if (holderGo != null)
                UnityEngine.Object.Destroy(holderGo);
            holderGo = null;
            window = null;
            windowGo = null;
            fundsLabel = null;
            capSummaryLabel = null;
            tierRows.Clear();
            isOpen = false;
        }

        public static void Open()
        {
            if (!CareerSafe.IsCareerActive()) return;
            CareerEconomy.EnsureInitialized();

            if (windowGo == null)
                Build();
            if (windowGo == null) return;

            if (holderGo != null)
                holderGo.transform.SetAsLastSibling();
            windowGo.SetActive(true);
            windowGo.transform.SetAsLastSibling();
            isOpen = true;
            Refresh();
            EnsureTopSortingAndButtons();
        }

        public static void Close()
        {
            if (!isOpen && (windowGo == null || !windowGo.activeSelf)) return;
            CareerAudio.PlayClick();
            isOpen = false;
            if (windowGo != null)
                windowGo.SetActive(false);
        }

        public static void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        private static string ResolveTargetSceneName()
        {
            Scene build = SceneManager.GetSceneByName("Build_PC");
            if (build.IsValid() && build.isLoaded) return "Build_PC";
            Scene hub = SceneManager.GetSceneByName("Hub_PC");
            if (hub.IsValid() && hub.isLoaded) return "Hub_PC";
            return SceneManager.GetActiveScene().name;
        }

        private static void Build()
        {
            ResetForScene();

            string sceneName = ResolveTargetSceneName();
            holderGo = UiHost.CreateHolder(sceneName, "CareerMode VAB");
            window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 960, 770, 0, 0, true, false, 0.96f, "VAB Upgrades", false);
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 10f, new RectOffset(24, 24, 16, 18), true);

            windowGo = window.gameObject;

            Label probe = Builder.CreateLabel(window, 10, 10, 0, 0, "");
            Transform contentParent = probe.gameObject.transform.parent;
            UnityEngine.Object.Destroy(probe.gameObject);

            Image winImg = windowGo.GetComponentInChildren<Image>(true);
            Sprite cardSprite = winImg != null ? winImg.sprite : null;

            // Header summary card (Funds & Active Cap)
            GameObject headerCard = CreateCardObject("SummaryCard", contentParent, cardSprite, 910, 58, CardDefaultTint, horizontal: true);
            HorizontalLayoutGroup hlg = headerCard.GetComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(18, 18, 10, 10);
            hlg.spacing = 14f;
            hlg.childAlignment = TextAnchor.MiddleLeft;

            fundsLabel = Builder.CreateLabel(window, 430, 34, 0, 0, "Funds: -");
            fundsLabel.FontSize = 22;
            fundsLabel.Color = new Color(0.55f, 0.92f, 0.72f, 1f);
            fundsLabel.AutoFontResize = false;
            DisableRaycasts(fundsLabel.gameObject);
            SetParentAndSize(fundsLabel.gameObject, headerCard.transform, 430, 34);

            capSummaryLabel = Builder.CreateLabel(window, 430, 34, 0, 0, "Active Limit: -");
            capSummaryLabel.FontSize = 22;
            capSummaryLabel.Color = new Color(0.58f, 0.85f, 1.00f, 1f);
            capSummaryLabel.AutoFontResize = false;
            DisableRaycasts(capSummaryLabel.gameObject);
            SetParentAndSize(capSummaryLabel.gameObject, headerCard.transform, 430, 34);

            // 5 Tier Cards styled like SFS Challenges rows
            tierRows.Clear();
            List<VabLevel> levels = VabManager.GetLevels();
            foreach (VabLevel lvl in levels)
            {
                GameObject row = CreateCardObject("TierRow_" + lvl.Level, contentParent, cardSprite, 910, 98, CardDefaultTint, horizontal: true);
                HorizontalLayoutGroup rHlg = row.GetComponent<HorizontalLayoutGroup>();
                rHlg.padding = new RectOffset(18, 16, 10, 10);
                rHlg.spacing = 14f;
                rHlg.childAlignment = TextAnchor.MiddleLeft;

                GameObject leftCol = new GameObject("LeftText", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                leftCol.transform.SetParent(row.transform, false);
                LayoutElement leftLe = leftCol.GetComponent<LayoutElement>();
                leftLe.minWidth = 565;
                leftLe.preferredWidth = 565;
                leftLe.minHeight = 74;
                leftLe.preferredHeight = 74;

                VerticalLayoutGroup lVlg = leftCol.GetComponent<VerticalLayoutGroup>();
                lVlg.spacing = 4f;
                lVlg.childAlignment = TextAnchor.MiddleLeft;
                lVlg.childControlWidth = true;
                lVlg.childControlHeight = true;
                lVlg.childForceExpandWidth = false;
                lVlg.childForceExpandHeight = false;

                string tierTitle = string.Format("Tier {0}  -  {1}", lvl.Level, string.IsNullOrEmpty(lvl.Name) ? ("VAB Level " + lvl.Level) : lvl.Name);
                Label tLbl = Builder.CreateLabel(window, 565, 34, 0, 0, tierTitle);
                tLbl.FontSize = 24;
                tLbl.AutoFontResize = false;
                DisableRaycasts(tLbl.gameObject);
                SetParentAndSize(tLbl.gameObject, leftCol.transform, 565, 34);

                string costStr = lvl.UpgradeCostK <= 0 ? "Starting Tier (Free)" : ("Cost: " + CareerEconomy.FormatFunds(lvl.UpgradeCostK));
                string detailStr = "Max Size: " + VabManager.FormatMaxParts(lvl.MaxParts) + "   |   " + costStr;
                Label dLbl = Builder.CreateLabel(window, 565, 30, 0, 0, detailStr);
                dLbl.FontSize = 20;
                dLbl.Color = new Color(0.80f, 0.87f, 0.96f, 1f);
                dLbl.AutoFontResize = false;
                DisableRaycasts(dLbl.gameObject);
                SetParentAndSize(dLbl.gameObject, leftCol.transform, 565, 30);

                int capturedLevel = lvl.Level;
                var gate = new ClickGate();
                var tierRow = new TierRow
                {
                    Info = lvl,
                    CardBg = row.GetComponent<Image>(),
                    Title = tLbl,
                    Details = dLbl,
                };
                Action clickAction = () =>
                {
                    if (!gate.TryEnter()) return;
                    OnTierButtonClicked(capturedLevel);
                };
                Button btn = Builder.CreateButton(window, 290, 56, 0, 0, clickAction, "Locked");
                SetParentAndSize(btn.gameObject, row.transform, 290, 56);
                DisableRaycasts(btn.gameObject, keepRootRaycast: true);

                SFS.UI.Button sfsBtn = btn.gameObject.GetComponent<SFS.UI.Button>() ?? btn.gameObject.GetComponentInChildren<SFS.UI.Button>(true);
                tierRow.ActionBtn = btn;
                tierRow.SfsBtn = sfsBtn;
                var guard = btn.gameObject.AddComponent<ModalButtonGuard>();
                guard.Configure(() => IsOpen && tierRow.CanUpgrade, clickAction, gate);

                tierRows.Add(tierRow);
            }

            var closeGate = new ClickGate();
            Action closeAction = () =>
            {
                if (!closeGate.TryEnter()) return;
                Close();
            };
            Button closeBtn = Builder.CreateButton(window, 320, 52, 0, 0, closeAction, "Close");
            DisableRaycasts(closeBtn.gameObject, keepRootRaycast: true);
            var closeGuard = closeBtn.gameObject.AddComponent<ModalButtonGuard>();
            closeGuard.Configure(() => IsOpen, closeAction, closeGate);

            EnsureTopSortingAndButtons();
            windowGo.SetActive(false);
            isOpen = false;
        }

        private static GameObject CreateCardObject(string name, Transform parent, Sprite sprite, int width, int height, Color tint, bool horizontal)
        {
            GameObject go = horizontal
                ? new GameObject(name, typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement))
                : new GameObject(name, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            go.GetComponent<RectTransform>().sizeDelta = new Vector2(width, height);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.minHeight = height;
            le.preferredHeight = height;

            Image img = go.GetComponent<Image>();
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = Image.Type.Sliced;
            }
            img.color = tint;
            img.raycastTarget = false;

            if (horizontal)
            {
                HorizontalLayoutGroup h = go.GetComponent<HorizontalLayoutGroup>();
                h.childControlWidth = true;
                h.childControlHeight = true;
                h.childForceExpandWidth = false;
                h.childForceExpandHeight = false;
            }
            else
            {
                VerticalLayoutGroup v = go.GetComponent<VerticalLayoutGroup>();
                v.childControlWidth = true;
                v.childControlHeight = true;
                v.childForceExpandWidth = false;
                v.childForceExpandHeight = false;
            }

            return go;
        }

        private static void SetParentAndSize(GameObject go, Transform parent, int w, int h)
        {
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.minWidth = w;
            le.preferredWidth = w;
            le.minHeight = h;
            le.preferredHeight = h;
        }

        private static void OnTierButtonClicked(int level)
        {
            VabLevel next = VabManager.GetNextLevelInfo();
            if (next == null || next.Level != level)
            {
                CareerAudio.PlayDeny();
                return;
            }

            string msg;
            if (VabManager.TryUpgradeNext(out msg))
            {
                CareerAudio.PlaySuccess();
                MsgDrawer.main.Log(msg);
                Refresh();
                HubButton.Refresh();
                BuildHud.RefreshNow();
            }
            else
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log(msg);
            }
        }

        public static void Refresh()
        {
            if (windowGo == null) return;
            int curLvl = VabManager.GetCurrentLevel();
            VabLevel next = VabManager.GetNextLevelInfo();
            double fundsK = CareerState.main != null && CareerState.main.state != null ? CareerState.main.state.funds : 0;

            if (fundsLabel != null)
                fundsLabel.Text = "Funds: " + CareerEconomy.FormatFunds(fundsK);
            if (capSummaryLabel != null)
                capSummaryLabel.Text = string.Format("Active VAB: Tier {0} ({1})", curLvl, VabManager.FormatMaxParts(VabManager.GetMaxParts()));

            foreach (TierRow row in tierRows)
            {
                bool owned = row.Info.Level <= curLvl;
                bool isCurrent = row.Info.Level == curLvl;
                bool isNext = next != null && row.Info.Level == next.Level;
                bool canAfford = isNext && fundsK + 0.001 >= row.Info.UpgradeCostK;
                row.CanUpgrade = isNext && canAfford;

                if (isCurrent)
                {
                    row.CardBg.color = CardOwnedTint;
                    row.Title.Color = new Color(0.55f, 0.94f, 0.78f, 1f);
                    row.ActionBtn.Text = "Current Tier";
                    if (row.SfsBtn != null) row.SfsBtn.SetEnabled(false);
                }
                else if (owned)
                {
                    row.CardBg.color = CardOwnedTint;
                    row.Title.Color = new Color(0.75f, 0.92f, 0.88f, 1f);
                    row.ActionBtn.Text = "Unlocked";
                    if (row.SfsBtn != null) row.SfsBtn.SetEnabled(false);
                }
                else if (isNext && canAfford)
                {
                    row.CardBg.color = CardNextTint;
                    row.Title.Color = Color.white;
                    row.ActionBtn.Text = "Upgrade (" + CareerEconomy.FormatFunds(row.Info.UpgradeCostK) + ")";
                    if (row.SfsBtn != null) row.SfsBtn.SetEnabled(true);
                }
                else if (isNext)
                {
                    row.CardBg.color = CardNextTint;
                    row.Title.Color = new Color(0.98f, 0.84f, 0.45f, 1f);
                    row.ActionBtn.Text = "Need " + CareerEconomy.FormatFunds(row.Info.UpgradeCostK - fundsK);
                    if (row.SfsBtn != null) row.SfsBtn.SetEnabled(false);
                }
                else
                {
                    row.CardBg.color = CardDefaultTint;
                    row.Title.Color = new Color(0.72f, 0.80f, 0.90f, 1f);
                    row.ActionBtn.Text = "Requires Tier " + (row.Info.Level - 1);
                    if (row.SfsBtn != null) row.SfsBtn.SetEnabled(false);
                }
            }
        }

        private static void EnsureTopSortingAndButtons()
        {
            if (windowGo == null) return;
            try
            {
                Canvas c = windowGo.GetComponent<Canvas>() ?? windowGo.AddComponent<Canvas>();
                c.overrideSorting = true;
                c.sortingOrder = 450;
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

        private class ModalButtonGuard : MonoBehaviour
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
