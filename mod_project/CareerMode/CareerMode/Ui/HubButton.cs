using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Translations;
using SFS.UI;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace CareerMode.Ui
{
    /// <summary>
    /// Space-centre (Hub) UI matching vanilla SFS 1.7:
    /// - Clones vanilla Hub bottom-bar buttons directly into the vanilla bottom bar alongside
    ///   Build New Rocket / Resume Game / Challenges / Astronauts (same prefab, font, border, and dock).
    /// - Renders a matching SFS charcoal-slate top bar displaying Funds, Science, Upgrades, and VAB Tier &amp; Parts.
    /// </summary>
    public static class HubButton
    {
        private static readonly Color SfsBarBorder = new Color(1f, 1f, 1f, 0.18f);
        private static readonly Color SfsBarFill = new Color(0.118f, 0.137f, 0.165f, 0.88f);
        private static readonly Color SfsDivider = new Color(1f, 1f, 1f, 0.20f);
        private static readonly Color SfsTextWhite = new Color(0.95f, 0.96f, 0.98f, 1f);

        private static GameObject topCanvasGo;
        private static CanvasGroup topCanvasGroup;
        private static RectTransform topBarRt;

        private static Text fundsText;
        private static Text scienceText;
        private static Text upgradesText;
        private static Text vabText;

        private static readonly List<GameObject> clonedBottomButtons = new List<GameObject>();
        private static TextAdapter experimentsBtnLabel;
        private static TextAdapter missionsBtnLabel;

        private static Font sfsFont;
        private static Sprite topDockSprite;
        private static bool buttonsAttachedToVanillaBar;

        public static void ResetForScene()
        {
            foreach (GameObject go in clonedBottomButtons)
            {
                if (go != null)
                    UnityEngine.Object.Destroy(go);
            }
            clonedBottomButtons.Clear();

            if (topCanvasGo != null)
                UnityEngine.Object.Destroy(topCanvasGo);

            topCanvasGo = null;
            topCanvasGroup = null;
            topBarRt = null;
            fundsText = null;
            scienceText = null;
            upgradesText = null;
            vabText = null;
            experimentsBtnLabel = null;
            missionsBtnLabel = null;
            buttonsAttachedToVanillaBar = false;
        }

        public static void Create()
        {
            bool career = CareerSafe.IsCareerActive();
            CareerLog.Info("Hub UI: IsCareer=" + career);
            if (!career) return;

            ResetForScene();
            TreeInjector.EnsureBuilt();
            CareerEconomy.EnsureInitialized();

            EnsureEventSystemExists();
            EnsureSprites();

            BuildTopInfoCanvas();
            topCanvasGo.AddComponent<HubUiCoordinator>();
            Refresh();
            CareerLog.Info("Hub top info bar initialized; attaching Career buttons to vanilla bottom bar.");
        }

        private static void BuildTopInfoCanvas()
        {
            topCanvasGo = new GameObject(
                "CareerMode_HubTopBarCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster),
                typeof(CanvasGroup));

            Scene hubScene = SceneManager.GetSceneByName("Hub_PC");
            if (!hubScene.IsValid() || !hubScene.isLoaded)
                hubScene = SceneManager.GetActiveScene();
            if (hubScene.IsValid() && hubScene.isLoaded)
                SceneManager.MoveGameObjectToScene(topCanvasGo, hubScene);

            Canvas c = topCanvasGo.GetComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = 5;
            c.overrideSorting = true;

            CanvasScaler scaler = topCanvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            topCanvasGroup = topCanvasGo.GetComponent<CanvasGroup>();
            topCanvasGroup.alpha = 1f;
            topCanvasGroup.interactable = false;
            topCanvasGroup.blocksRaycasts = false;

            GameObject dock = new GameObject(
                "HubTopInfoBar",
                typeof(RectTransform),
                typeof(Image),
                typeof(HorizontalLayoutGroup),
                typeof(ContentSizeFitter));
            dock.transform.SetParent(topCanvasGo.transform, false);

            topBarRt = dock.GetComponent<RectTransform>();
            topBarRt.anchorMin = new Vector2(0.5f, 1f);
            topBarRt.anchorMax = new Vector2(0.5f, 1f);
            topBarRt.pivot = new Vector2(0.5f, 1f);
            topBarRt.anchoredPosition = Vector2.zero;

            Image borderImg = dock.GetComponent<Image>();
            borderImg.sprite = topDockSprite;
            borderImg.type = Image.Type.Sliced;
            borderImg.color = SfsBarBorder;
            borderImg.raycastTarget = false;

            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            fill.transform.SetParent(dock.transform, false);
            RectTransform fillRt = fill.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = new Vector2(1f, 1f);
            fillRt.offsetMax = new Vector2(-1f, 0f);

            Image fillImg = fill.GetComponent<Image>();
            fillImg.sprite = topDockSprite;
            fillImg.type = Image.Type.Sliced;
            fillImg.color = SfsBarFill;
            fillImg.raycastTarget = false;
            fill.GetComponent<LayoutElement>().ignoreLayout = true;

            HorizontalLayoutGroup hlg = dock.GetComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(20, 20, 7, 8);
            hlg.spacing = 14f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            ContentSizeFitter csf = dock.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            fundsText = CreateTopMetric(dock.transform, "FundsText", "Funds: -");
            CreateTopDivider(dock.transform);
            scienceText = CreateTopMetric(dock.transform, "ScienceText", "Science: 0");
            CreateTopDivider(dock.transform);
            upgradesText = CreateTopMetric(dock.transform, "UpgradesText", "Upgrades: -");
            CreateTopDivider(dock.transform);
            vabText = CreateTopMetric(dock.transform, "VabText", "VAB: Tier 1 (10 parts)");
        }

        private static Text CreateTopMetric(Transform parent, string name, string initial)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 26f;
            le.preferredHeight = 26f;

            Text t = go.GetComponent<Text>();
            t.font = ResolveFont();
            t.text = initial;
            t.fontSize = 17;
            t.fontStyle = FontStyle.Normal;
            t.color = SfsTextWhite;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        private static void CreateTopDivider(Transform parent)
        {
            GameObject go = new GameObject("Divider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            Image img = go.GetComponent<Image>();
            img.color = SfsDivider;
            img.raycastTarget = false;

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minWidth = 1f;
            le.preferredWidth = 1f;
            le.minHeight = 18f;
            le.preferredHeight = 18f;
        }

        private static bool TryAttachToVanillaBottomBar()
        {
            if (buttonsAttachedToVanillaBar) return true;

            SFS.UI.Button templateBtn = FindNativeBottomBarTemplate();
            if (templateBtn == null || templateBtn.transform.parent == null)
                return false;

            // Sync top bar font & background style from the vanilla Hub bottom bar
            SyncTopBarAppearanceFromVanilla(templateBtn);

            Transform barParent = templateBtn.transform.parent;

            CreateClonedBottomButton(templateBtn, barParent, "Research", "Research", () =>
            {
                CareerAudio.PlayClick();
                VabUpgradeWindow.Close();
                MissionsWindow.Close();
                ExperimentsWindow.Close();
                CareerWelcomePopup.Close();
                ResearchWindow.Toggle();
            }, out _);

            CreateClonedBottomButton(templateBtn, barParent, "Experiments", "Experiments", () =>
            {
                CareerAudio.PlayClick();
                ResearchWindow.Close();
                VabUpgradeWindow.Close();
                MissionsWindow.Close();
                CareerWelcomePopup.Close();
                ExperimentsWindow.Toggle();
            }, out experimentsBtnLabel);

            CreateClonedBottomButton(templateBtn, barParent, "Missions", "Missions", () =>
            {
                CareerAudio.PlayClick();
                ResearchWindow.Close();
                VabUpgradeWindow.Close();
                ExperimentsWindow.Close();
                CareerWelcomePopup.Close();
                MissionsWindow.Toggle();
            }, out missionsBtnLabel);

            CreateClonedBottomButton(templateBtn, barParent, "VABUpgrades", "VAB Upgrades", () =>
            {
                CareerAudio.PlayClick();
                ResearchWindow.Close();
                MissionsWindow.Close();
                ExperimentsWindow.Close();
                CareerWelcomePopup.Close();
                VabUpgradeWindow.Toggle();
            }, out _);

            CreateClonedBottomButton(templateBtn, barParent, "Guide", "Guide", () =>
            {
                ResearchWindow.Close();
                VabUpgradeWindow.Close();
                MissionsWindow.Close();
                ExperimentsWindow.Close();
                CareerWelcomePopup.Open(playSound: true);
            }, out _);

            buttonsAttachedToVanillaBar = true;
            RebuildVanillaBottomBarLayout(barParent);
            Refresh();
            CareerLog.Info("Cloned 5 Career buttons directly into vanilla Hub bottom bar.");
            return true;
        }

        private static SFS.UI.Button FindNativeBottomBarTemplate()
        {
            SFS.UI.Button buildBtn = null;
            SFS.UI.Button challengeBtn = null;
            SFS.UI.Button resumeBtn = null;
            Vector3[] corners = new Vector3[4];

            List<SFS.UI.Button> candidates = new List<SFS.UI.Button>();
            Scene hubScene = SceneManager.GetSceneByName("Hub_PC");
            if (hubScene.IsValid() && hubScene.isLoaded)
            {
                foreach (GameObject root in hubScene.GetRootGameObjects())
                {
                    if (root == null || root == topCanvasGo) continue;
                    candidates.AddRange(root.GetComponentsInChildren<SFS.UI.Button>(true));
                }
            }
            if (candidates.Count == 0)
                candidates.AddRange(UnityEngine.Object.FindObjectsByType<SFS.UI.Button>(FindObjectsSortMode.None));

            foreach (SFS.UI.Button b in candidates)
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                if (clonedBottomButtons.Contains(b.gameObject)) continue;
                if (topCanvasGo != null && b.transform.IsChildOf(topCanvasGo.transform)) continue;

                RectTransform rt = b.transform as RectTransform;
                if (rt == null) continue;

                Canvas canvas = b.GetComponentInParent<Canvas>();
                Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                    ? canvas.worldCamera
                    : null;

                rt.GetWorldCorners(corners);
                Vector2 s0 = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
                Vector2 s2 = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
                float h = Mathf.Abs(s2.y - s0.y);
                float w = Mathf.Abs(s2.x - s0.x);
                float minY = Mathf.Min(s0.y, s2.y);
                float maxY = Mathf.Max(s0.y, s2.y);

                if (w < 20f || w > Screen.width * 0.50f) continue;
                if (h < 10f || h > Screen.height * 0.22f) continue;
                if (minY < -30f || maxY > Screen.height * 0.30f) continue;

                TextAdapter ta = b.GetComponentInChildren<TextAdapter>(true);
                string txt = ta != null ? (ta.Text ?? "") : "";
                if (string.IsNullOrEmpty(txt))
                {
                    Text t = b.GetComponentInChildren<Text>(true);
                    if (t != null) txt = t.text ?? "";
                }
                string objName = b.gameObject.name ?? "";

                bool isAstronaut = txt.IndexOf("Astronaut", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   objName.IndexOf("Astronaut", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isChallenge = txt.IndexOf("Challenge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   txt.IndexOf("Mission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   objName.IndexOf("Challenge", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isBuild = txt.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               objName.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isResume = txt.IndexOf("Resume", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                objName.IndexOf("Resume", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isAstronaut && !isChallenge && !isBuild && !isResume) continue;

                if (isAstronaut)
                    return b;
                if (isBuild && buildBtn == null)
                    buildBtn = b;
                if (isChallenge && challengeBtn == null)
                    challengeBtn = b;
                if (isResume && resumeBtn == null)
                    resumeBtn = b;
            }

            return buildBtn ?? challengeBtn ?? resumeBtn;
        }

        private static void SyncTopBarAppearanceFromVanilla(SFS.UI.Button templateBtn)
        {
            try
            {
                Text nativeTxt = templateBtn.GetComponentInChildren<Text>(true);
                if (nativeTxt != null && nativeTxt.font != null)
                {
                    sfsFont = nativeTxt.font;
                    foreach (Text t in new[] { fundsText, scienceText, upgradesText, vabText })
                    {
                        if (t != null) t.font = sfsFont;
                    }
                }

                // Check parent container for vanilla dock bar sprite/color
                Transform p = templateBtn.transform.parent;
                for (int i = 0; i < 3 && p != null; i++, p = p.parent)
                {
                    Image bg = p.GetComponent<Image>();
                    if (bg != null && bg.gameObject.activeInHierarchy && bg.color.a > 0.15f)
                    {
                        Image fillImg = topBarRt != null ? topBarRt.Find("Fill")?.GetComponent<Image>() : null;
                        if (fillImg != null)
                        {
                            Color c = bg.color;
                            c.a = Mathf.Clamp(c.a, 0.80f, 0.92f);
                            fillImg.color = c;
                        }
                        break;
                    }
                }
            }
            catch { }
        }

        private static void CreateClonedBottomButton(
            SFS.UI.Button template,
            Transform parent,
            string id,
            string label,
            Action rawClick,
            out TextAdapter labelAdapter)
        {
            labelAdapter = null;
            GameObject btnGo = UnityEngine.Object.Instantiate(template.gameObject, parent);
            btnGo.name = "CareerMode_HubBtn_" + id;
            btnGo.SetActive(true);
            clonedBottomButtons.Add(btnGo);

            foreach (TranslationSelector ts in btnGo.GetComponentsInChildren<TranslationSelector>(true))
                UnityEngine.Object.DestroyImmediate(ts);

            WipeClickHandlers(btnGo);

            foreach (CanvasGroup cg in btnGo.GetComponentsInChildren<CanvasGroup>(true))
            {
                if (cg == null) continue;
                cg.alpha = 1f;
                cg.interactable = true;
                cg.blocksRaycasts = true;
            }

            foreach (TextAdapter ta in btnGo.GetComponentsInChildren<TextAdapter>(true))
            {
                if (ta == null) continue;
                if (labelAdapter == null)
                {
                    ta.Text = label;
                    labelAdapter = ta;
                }
                else
                {
                    ta.Text = "";
                }
            }

            bool setPlainText = false;
            foreach (Text t in btnGo.GetComponentsInChildren<Text>(true))
            {
                if (t == null) continue;
                t.raycastTarget = false;
                if (labelAdapter == null)
                {
                    if (!setPlainText)
                    {
                        t.text = label;
                        setPlainText = true;
                    }
                    else
                    {
                        t.text = "";
                    }
                }
            }

            bool hasHitbox = false;
            foreach (Image img in btnGo.GetComponentsInChildren<Image>(true))
            {
                if (img != null && img.raycastTarget)
                {
                    hasHitbox = true;
                    break;
                }
            }
            if (!hasHitbox)
            {
                Image primaryImg = btnGo.GetComponent<Image>() ?? btnGo.GetComponentInChildren<Image>(true);
                if (primaryImg != null) primaryImg.raycastTarget = true;
            }

            var gate = new ClickGate();
            Action guarded = () =>
            {
                if (IsAnyCareerModalOpen()) return;
                if (!gate.TryEnter()) return;
                rawClick?.Invoke();
            };

            SFS.UI.Button sfsBtn = btnGo.GetComponent<SFS.UI.Button>() ?? btnGo.GetComponentInChildren<SFS.UI.Button>(true);
            if (sfsBtn != null)
            {
                sfsBtn.SetEnabled(true);
                sfsBtn.onClick += guarded;
                if (btnGo.activeInHierarchy)
                {
                    sfsBtn.enabled = false;
                    sfsBtn.enabled = true;
                }
            }

            UnityEngine.UI.Button uBtn = btnGo.GetComponent<UnityEngine.UI.Button>() ?? btnGo.GetComponentInChildren<UnityEngine.UI.Button>(true);
            if (uBtn != null)
                uBtn.onClick.AddListener(() => guarded());

            var guard = btnGo.AddComponent<ClonedButtonGuard>();
            guard.Configure(guarded, gate);
        }

        private static void WipeClickHandlers(GameObject go)
        {
            const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                Type t = mb.GetType();
                if (t == typeof(UnityEngine.UI.Image) ||
                    t == typeof(UnityEngine.UI.Text) ||
                    t == typeof(TextAdapter) ||
                    t == typeof(LayoutElement) ||
                    t == typeof(HorizontalLayoutGroup) ||
                    t == typeof(ContentSizeFitter))
                    continue;

                if (mb is UnityEngine.UI.Button ub && ub.onClick != null)
                    ClearUnityEvent(ub.onClick);

                for (Type cur = t; cur != null && cur != typeof(MonoBehaviour) && cur != typeof(object); cur = cur.BaseType)
                {
                    foreach (FieldInfo f in cur.GetFields(bf | BindingFlags.DeclaredOnly))
                    {
                        try
                        {
                            if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType))
                            {
                                if (f.GetValue(mb) is UnityEventBase ue)
                                    ClearUnityEvent(ue);
                            }
                            else if (typeof(Delegate).IsAssignableFrom(f.FieldType) &&
                                     IsClickOrInputFieldName(f.Name))
                            {
                                f.SetValue(mb, null);
                            }
                            else if (f.FieldType.Namespace != null &&
                                     f.FieldType.Namespace.StartsWith("SFS", StringComparison.Ordinal) &&
                                     IsClickOrInputFieldName(f.Name))
                            {
                                object wrapper = f.GetValue(mb);
                                if (wrapper != null)
                                    ClearWrapperEventFields(wrapper);
                            }
                        }
                        catch { }
                    }
                }
            }
        }

        private static bool IsClickOrInputFieldName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("click", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("down", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("up", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("hold", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("press", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("event", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ClearUnityEvent(UnityEventBase ue)
        {
            if (ue == null) return;
            try { ue.RemoveAllListeners(); } catch { }
            try
            {
                FieldInfo pcField = typeof(UnityEventBase).GetField("m_PersistentCalls", BindingFlags.Instance | BindingFlags.NonPublic);
                object pc = pcField != null ? pcField.GetValue(ue) : null;
                if (pc != null)
                {
                    MethodInfo clearMethod = pc.GetType().GetMethod("Clear", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    clearMethod?.Invoke(pc, null);
                }
            }
            catch { }
        }

        private static void ClearWrapperEventFields(object wrapper)
        {
            const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            for (Type cur = wrapper.GetType(); cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (FieldInfo f in cur.GetFields(bf))
                {
                    try
                    {
                        if (typeof(Delegate).IsAssignableFrom(f.FieldType))
                            f.SetValue(wrapper, null);
                        else if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType))
                            ClearUnityEvent(f.GetValue(wrapper) as UnityEventBase);
                        else if (f.GetValue(wrapper) is IList list)
                            list.Clear();
                    }
                    catch { }
                }
            }
        }

        private static void RebuildVanillaBottomBarLayout(Transform barParent)
        {
            if (barParent == null) return;
            try
            {
                Canvas.ForceUpdateCanvases();
                RectTransform rt = barParent as RectTransform;
                if (rt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
                if (barParent.parent is RectTransform prt) LayoutRebuilder.ForceRebuildLayoutImmediate(prt);
                if (barParent.parent != null && barParent.parent.parent is RectTransform gprt) LayoutRebuilder.ForceRebuildLayoutImmediate(gprt);

                // Ensure the full row fits inside narrow viewports without clipping
                if (rt != null && rt.rect.width > 10f)
                {
                    Canvas parentCanvas = rt.GetComponentInParent<Canvas>();
                    Camera cam = (parentCanvas != null && parentCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                        ? parentCanvas.worldCamera
                        : null;
                    Vector3[] barCorners = new Vector3[4];
                    rt.GetWorldCorners(barCorners);
                    Vector2 s0 = RectTransformUtility.WorldToScreenPoint(cam, barCorners[0]);
                    Vector2 s2 = RectTransformUtility.WorldToScreenPoint(cam, barCorners[2]);
                    float currentPixelWidth = Mathf.Abs(s2.x - s0.x);

                    Transform scaleTarget = (barParent.parent != null && barParent.parent.GetComponent<Image>() != null)
                        ? barParent.parent
                        : barParent;
                    float unscaledPixelWidth = currentPixelWidth / Mathf.Max(0.1f, Mathf.Abs(scaleTarget.localScale.x));
                    float maxAllowed = Screen.width * 0.96f;
                    if (unscaledPixelWidth > maxAllowed && unscaledPixelWidth > 10f)
                    {
                        float scale = Mathf.Clamp(maxAllowed / unscaledPixelWidth, 0.70f, 1f);
                        scaleTarget.localScale = new Vector3(scale, scale, 1f);
                    }
                    else
                    {
                        scaleTarget.localScale = Vector3.one;
                    }
                }
            }
            catch { }
        }

        public static void Refresh()
        {
            try
            {
                if (fundsText != null && CareerState.main != null && CareerState.main.state != null)
                    fundsText.text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

                if (scienceText != null)
                    scienceText.text = "Science: " + ScienceSystem.GetScience().ToString("0");

                if (upgradesText != null)
                {
                    int total = TreeInjector.ElementByCode.Count;
                    int unlocked = 0;
                    foreach (string code in TreeInjector.ElementByCode.Keys)
                        if (TreeInjector.IsPackUnlocked(code)) unlocked++;
                    upgradesText.text = "Upgrades: " + unlocked + " / " + total + " tiles";
                }

                if (vabText != null)
                {
                    int lvl = VabManager.GetCurrentLevel();
                    int cap = VabManager.GetMaxParts();
                    vabText.text = string.Format("VAB: Tier {0} ({1})", lvl, VabManager.FormatMaxParts(cap));
                }

                int activeExp = CareerExperiments.GetActiveCount();
                string expLabel = activeExp > 0
                    ? string.Format("Experiments ({0}/{1})", activeExp, CareerExperiments.MaxActiveExperiments)
                    : "Experiments";
                if (experimentsBtnLabel != null)
                    experimentsBtnLabel.Text = expLabel;

                int activeMis = CareerMissions.GetActiveCount();
                string misLabel = activeMis > 0
                    ? string.Format("Missions ({0}/{1})", activeMis, CareerMissions.MaxActiveMissions)
                    : "Missions";
                if (missionsBtnLabel != null)
                    missionsBtnLabel.Text = misLabel;

                if (topBarRt != null)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(topBarRt);

                if (buttonsAttachedToVanillaBar && clonedBottomButtons.Count > 0 && clonedBottomButtons[0] != null)
                    RebuildVanillaBottomBarLayout(clonedBottomButtons[0].transform.parent);
            }
            catch { }
        }

        private static bool IsAnyCareerModalOpen()
        {
            return ResearchWindow.IsOpen ||
                   MissionsWindow.IsOpen ||
                   ExperimentsWindow.IsOpen ||
                   VabUpgradeWindow.IsOpen ||
                   CareerWelcomePopup.IsOpen;
        }

        private static bool IsFullscreenModalOpen()
        {
            return ResearchWindow.IsOpen ||
                   MissionsWindow.IsOpen ||
                   ExperimentsWindow.IsOpen;
        }

        private static void EnsureEventSystemExists()
        {
            if (EventSystem.current != null || UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None).Length > 0)
                return;
            GameObject esGo = new GameObject("CareerMode_HubEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Scene hub = SceneManager.GetSceneByName("Hub_PC");
            if (hub.IsValid() && hub.isLoaded)
                SceneManager.MoveGameObjectToScene(esGo, hub);
        }

        private static Font ResolveFont()
        {
            if (sfsFont != null) return sfsFont;

            foreach (Text t in UnityEngine.Object.FindObjectsByType<Text>(FindObjectsSortMode.None))
            {
                if (t != null && t.font != null)
                {
                    sfsFont = t.font;
                    return sfsFont;
                }
            }

            foreach (Font f in Resources.FindObjectsOfTypeAll<Font>())
            {
                if (f != null)
                {
                    sfsFont = f;
                    return sfsFont;
                }
            }

            sfsFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (sfsFont == null)
                sfsFont = Font.CreateDynamicFontFromOSFont("Arial", 16);
            return sfsFont;
        }

        private static void EnsureSprites()
        {
            if (topDockSprite == null || topDockSprite.texture == null)
                topDockSprite = CreateRoundedSprite(28, 8, false, false, true, true);
        }

        private static Sprite CreateRoundedSprite(int size, int radius, bool roundTL, bool roundTR, bool roundBL, bool roundBR)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = 0f;
                    float dy = 0f;
                    bool checkCorner = false;

                    if (x < radius && y >= size - radius && roundTL)
                    {
                        dx = radius - x - 0.5f;
                        dy = y - (size - radius) + 0.5f;
                        checkCorner = true;
                    }
                    else if (x >= size - radius && y >= size - radius && roundTR)
                    {
                        dx = x - (size - radius) + 0.5f;
                        dy = y - (size - radius) + 0.5f;
                        checkCorner = true;
                    }
                    else if (x < radius && y < radius && roundBL)
                    {
                        dx = radius - x - 0.5f;
                        dy = radius - y - 0.5f;
                        checkCorner = true;
                    }
                    else if (x >= size - radius && y < radius && roundBR)
                    {
                        dx = x - (size - radius) + 0.5f;
                        dy = radius - y - 0.5f;
                        checkCorner = true;
                    }

                    float alpha = 1f;
                    if (checkCorner)
                    {
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        alpha = dist <= radius ? Mathf.Clamp01(radius - dist + 0.5f) : 0f;
                    }
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();

            Sprite sp = Sprite.Create(
                tex,
                new Rect(0, 0, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        private sealed class ClickGate
        {
            private float lastInvokeTime = -10f;
            public bool WasInvokedRecently() => (Time.unscaledTime - lastInvokeTime) < 0.20f;
            public bool TryEnter()
            {
                float now = Time.unscaledTime;
                if (now - lastInvokeTime < 0.20f) return false;
                lastInvokeTime = now;
                return true;
            }
        }

        private class HubUiCoordinator : MonoBehaviour
        {
            private float nextRefresh;

            private void Start()
            {
                StartCoroutine(AttachAfterHubModsLoad());
            }

            private IEnumerator AttachAfterHubModsLoad()
            {
                // Give HubManager.Start() and Astronauts mod 2 frames to populate the native bottom bar
                yield return null;
                yield return null;

                float deadline = Time.unscaledTime + 2.0f;
                while (Time.unscaledTime < deadline && !buttonsAttachedToVanillaBar)
                {
                    if (TryAttachToVanillaBottomBar())
                        yield break;
                    yield return new WaitForSecondsRealtime(0.15f);
                }

                if (!buttonsAttachedToVanillaBar)
                {
                    int total = UnityEngine.Object.FindObjectsByType<SFS.UI.Button>(FindObjectsSortMode.None).Length;
                    CareerLog.Warn("Could not locate vanilla Hub bottom bar button after 2s (scene SFS.UI.Button count=" + total + ").");
                }
            }

            private void Update()
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;

                    if (topCanvasGroup != null)
                        topCanvasGroup.alpha = IsFullscreenModalOpen() ? 0f : 1f;

                    if (Time.unscaledTime >= nextRefresh)
                    {
                        nextRefresh = Time.unscaledTime + 0.45f;
                        if (!buttonsAttachedToVanillaBar)
                            TryAttachToVanillaBottomBar();
                        Refresh();
                    }
                }
                catch { }
            }
        }

        private class ClonedButtonGuard : MonoBehaviour
        {
            private Action action;
            private ClickGate gate;
            private RectTransform rt;
            private bool downInside;
            private Vector2 downPos;
            private bool pendingFallback;
            private Vector2 upPos;

            private static bool resolvedInput;
            private static MethodInfo getMouseDown;
            private static MethodInfo getMouseUp;
            private static PropertyInfo mousePosProp;

            public void Configure(Action act, ClickGate clickGate)
            {
                action = act;
                gate = clickGate;
                rt = transform as RectTransform;
            }

            private void Update()
            {
                if (rt == null || action == null || !gameObject.activeInHierarchy || IsAnyCareerModalOpen())
                {
                    downInside = false;
                    pendingFallback = false;
                    return;
                }

                if (GetMouseDown())
                {
                    Vector2 pos = GetMousePos();
                    if (RectTransformUtility.RectangleContainsScreenPoint(rt, pos, GetCanvasCamera()) && !IsBlockedByExternalUi(pos))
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
                    if (Vector2.Distance(downPos, pos) <= 12f &&
                        RectTransformUtility.RectangleContainsScreenPoint(rt, pos, GetCanvasCamera()))
                    {
                        upPos = pos;
                        pendingFallback = true;
                    }
                }
            }

            private void LateUpdate()
            {
                if (!pendingFallback) return;
                pendingFallback = false;
                if (gate != null && gate.WasInvokedRecently()) return;
                if (IsAnyCareerModalOpen() || !gameObject.activeInHierarchy) return;
                if (IsBlockedByExternalUi(upPos)) return;
                action?.Invoke();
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
                    if (top == gameObject || top.transform.IsChildOf(transform))
                        return false;
                    return true;
                }
                catch
                {
                    return false;
                }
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
