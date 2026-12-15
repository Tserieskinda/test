using System;
using System.Collections.Generic;
using CareerMode.Core;
using SFS;
using SFS.Career;
using SFS.Input;
using SFS.UI;
using SFS.World;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Button = UnityEngine.UI.Button;

namespace CareerMode.Ui
{
    /// <summary>
    /// Full-screen KSP-style Tiered Missions window styled identically to ResearchWindow:
    /// dark slate-navy backdrop, blueprint grid, left-to-right tiered flowchart tracks,
    /// orthogonal connectors, part-loan PNG previews, and right-side contract inspector.
    /// </summary>
    public static class MissionsWindow
    {
        private const float NodeW = 228f;
        private const float NodeH = 78f;
        private const float ColSpacing = 286f;
        private const float RowSpacing = 154f;
        private const float MinZoom = 0.35f;
        private const float MaxZoom = 1.65f;

        // Shared SFS 1.7 blueprint & frosted slate palette (matches ResearchWindow)
        private static readonly Color SfsBgNavy = new Color(0.118f, 0.165f, 0.239f, 0.98f);
        private static readonly Color SfsPanelSlate = new Color(0.153f, 0.216f, 0.306f, 0.98f);
        private static readonly Color SfsViewportBg = new Color(0.145f, 0.228f, 0.353f, 1.00f);
        private static readonly Color SfsGridLine = new Color(0.420f, 0.600f, 0.840f, 0.14f);
        private static readonly Color SfsGridLineMajor = new Color(0.550f, 0.720f, 0.940f, 0.24f);
        private static readonly Color SfsBorderSubtle = new Color(0.520f, 0.650f, 0.820f, 0.40f);
        private static readonly Color SfsBtnDark = new Color(0.122f, 0.180f, 0.271f, 1.00f);
        private static readonly Color SfsBtnBorder = new Color(0.450f, 0.580f, 0.760f, 0.58f);
        private static readonly Color SfsWhiteActive = new Color(0.945f, 0.961f, 0.984f, 1.00f);
        private static readonly Color SfsDarkText = new Color(0.078f, 0.102f, 0.145f, 1.00f);
        private static readonly Color SfsTextPrimary = new Color(0.955f, 0.972f, 0.995f, 1.00f);
        private static readonly Color SfsTextMuted = new Color(0.755f, 0.825f, 0.915f, 1.00f);

        private static GameObject canvasGo;
        private static CanvasGroup canvasGroup;
        private static RectTransform backdropRt;
        private static UiAnimator animator;
        private static Canvas canvas;
        private static TouchBlocker touchBlocker;
        private static Font uiFont;
        private static Sprite roundedSprite;

        private static RectTransform viewportRt;
        private static RectTransform contentRt;

        private static Text headerFundsText;
        private static Text headerActiveText;
        private static Text headerDoneText;
        private static Text zoomText;

        private static Text inspTitleText;
        private static Text inspCategoryText;
        private static Text inspStatusText;
        private static Text inspRewardText;
        private static Text inspPrereqText;
        private static Text inspDescText;
        private static Text inspProgressText;
        private static Text inspPartsHeaderText;
        private static RectTransform inspPartsGridRt;
        private static ScrollRect inspPartsScroll;
        private static Text inspPartsEmptyText;

        private static Button actionBtn;
        private static Image actionBtnBg;
        private static Text actionBtnText;

        private class MissionNodeView
        {
            public MissionDef Def;
            public RectTransform Rect;
            public Image Background;
            public Image Border;
            public Image Accent;
            public Text Title;
            public Text Meta;
            public bool HighlightAvailable;
        }

        private class ConnectorView
        {
            public string PrereqId;
            public List<Image> Segments = new List<Image>();
        }

        private static readonly Dictionary<string, MissionNodeView> nodeViews = new Dictionary<string, MissionNodeView>(StringComparer.Ordinal);
        private static readonly List<ConnectorView> connectorViews = new List<ConnectorView>();

        private static string selectedId;
        private static string hoveredId;
        private static float zoom = 0.82f;
        private static bool isOpen;
        private static bool suppressClickAfterDrag;

        private static bool glidingCamera;
        private static Vector2 glideTargetPos;
        private static float glideTargetZoom;

        public static bool IsOpen => isOpen && canvasGo != null && canvasGo.activeSelf;

        public static void ResetForScene()
        {
            if (touchBlocker != null)
            {
                try { TouchElements.RemoveElement(touchBlocker); }
                catch { }
            }
            if (canvasGo != null)
                UnityEngine.Object.Destroy(canvasGo);

            canvasGo = null;
            canvasGroup = null;
            backdropRt = null;
            animator = null;
            canvas = null;
            touchBlocker = null;
            viewportRt = null;
            contentRt = null;
            inspPartsGridRt = null;
            inspPartsScroll = null;
            inspPartsEmptyText = null;
            actionBtn = null;
            nodeViews.Clear();
            connectorViews.Clear();
            selectedId = null;
            hoveredId = null;
            isOpen = false;
            glidingCamera = false;
            suppressClickAfterDrag = false;
        }

        public static void Open()
        {
            if (canvasGo == null)
                Build();
            if (canvasGo == null) return;

            canvasGo.SetActive(true);
            canvasGo.transform.SetAsLastSibling();
            isOpen = true;
            if (touchBlocker != null)
                TouchElements.AddElement(touchBlocker);
            CareerMissions.EnsureRotatingOffers();
            RefreshAll();
            if (canvasGroup != null)
            {
                canvasGroup.blocksRaycasts = true;
                canvasGroup.interactable = true;
            }
            if (animator != null)
                animator.PlayOpen(0.16f, 0.985f);
        }

        public static void Close()
        {
            if (!isOpen && (canvasGo == null || !canvasGo.activeSelf)) return;
            CareerAudio.PlayClick();
            isOpen = false;
            glidingCamera = false;
            if (touchBlocker != null)
                TouchElements.RemoveElement(touchBlocker);
            if (canvasGroup != null)
            {
                canvasGroup.blocksRaycasts = false;
                canvasGroup.interactable = false;
            }

            if (animator != null && canvasGo != null && canvasGo.activeSelf)
            {
                animator.PlayClose(() =>
                {
                    if (canvasGo != null && !isOpen)
                        canvasGo.SetActive(false);
                }, 0.11f, 0.99f);
            }
            else if (canvasGo != null)
            {
                canvasGo.SetActive(false);
            }
        }

        public static void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        private static Sprite GetRoundedSprite()
        {
            if (roundedSprite != null && roundedSprite.texture != null) return roundedSprite;
            roundedSprite = null;

            const int size = 32;
            const int radius = 8;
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
                    if (x < radius) dx = radius - x - 0.5f;
                    else if (x >= size - radius) dx = x - (size - radius) + 0.5f;
                    if (y < radius) dy = radius - y - 0.5f;
                    else if (y >= size - radius) dy = y - (size - radius) + 0.5f;

                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = dist <= radius ? Mathf.Clamp01(radius - dist + 0.5f) : 0f;
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();

            roundedSprite = Sprite.Create(
                tex,
                new Rect(0, 0, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
            roundedSprite.hideFlags = HideFlags.HideAndDontSave;
            return roundedSprite;
        }

        private static Font ResolveFont()
        {
            if (uiFont != null) return uiFont;

            foreach (Text t in UnityEngine.Object.FindObjectsByType<Text>(FindObjectsSortMode.None))
            {
                if (t != null && t.font != null)
                {
                    uiFont = t.font;
                    return uiFont;
                }
            }

            foreach (Font f in UnityEngine.Resources.FindObjectsOfTypeAll<Font>())
            {
                if (f != null)
                {
                    uiFont = f;
                    return uiFont;
                }
            }

            uiFont = UnityEngine.Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (uiFont == null)
                uiFont = Font.CreateDynamicFontFromOSFont("Arial", 16);
            return uiFont;
        }

        private static void EnsureEventSystemExists()
        {
            if (EventSystem.current != null || UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None).Length > 0)
                return;
            GameObject esGo = new GameObject("CareerMode_MissionsEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.isLoaded)
                SceneManager.MoveGameObjectToScene(esGo, active);
        }

        private static void Build()
        {
            ResolveFont();
            GetRoundedSprite();
            EnsureEventSystemExists();

            canvasGo = new GameObject(
                "CareerMode_MissionsOverlay",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster),
                typeof(CanvasGroup));

            Scene targetScene = SceneManager.GetActiveScene();
            if (targetScene.IsValid() && targetScene.isLoaded)
                SceneManager.MoveGameObjectToScene(canvasGo, targetScene);

            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 505;
            canvas.overrideSorting = true;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGroup = canvasGo.GetComponent<CanvasGroup>();

            GameObject bgGo = CreateFlatPanel("Backdrop", canvasGo.transform, SfsBgNavy, true);
            backdropRt = bgGo.GetComponent<RectTransform>();
            StretchFull(backdropRt);

            // Header bar (height 72, matches ResearchWindow)
            GameObject headerGo = CreateFlatPanel("Header", bgGo.transform, SfsPanelSlate, true);
            RectTransform headerRt = headerGo.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.offsetMin = new Vector2(0f, -72f);
            headerRt.offsetMax = new Vector2(0f, 0f);

            CreateHairline(headerRt, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(0f, 1.5f), SfsBorderSubtle);

            CreateLabel("Title", headerRt, "Mission Control", 24, FontStyle.Bold, SfsTextPrimary,
                TextAnchor.MiddleLeft, new Vector2(0f, 0f), new Vector2(0.22f, 1f), new Vector2(28f, 0f), new Vector2(0f, 0f));

            headerFundsText = CreateLabel("HeaderFunds", headerRt, "Funds: $0", 19, FontStyle.Bold, new Color(0.48f, 0.88f, 0.68f, 1f),
                TextAnchor.MiddleLeft, new Vector2(0.22f, 0f), new Vector2(0.38f, 1f), Vector2.zero, Vector2.zero);

            headerActiveText = CreateLabel("HeaderActive", headerRt, "Active: 0 / 4", 19, FontStyle.Bold, new Color(0.96f, 0.82f, 0.36f, 1f),
                TextAnchor.MiddleLeft, new Vector2(0.38f, 0f), new Vector2(0.51f, 1f), Vector2.zero, Vector2.zero);

            headerDoneText = CreateLabel("HeaderDone", headerRt, "Completed: 0 / 0", 18, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleLeft, new Vector2(0.51f, 0f), new Vector2(0.60f, 1f), Vector2.zero, Vector2.zero);

            Button cycleBtn = CreateSfsButton("CycleOffersBtn", headerRt, "Cycle Offers", new Color(0.18f, 0.34f, 0.38f, 1f), SfsTextPrimary, 14,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-634f, 0f), new Vector2(120f, 38f));
            cycleBtn.onClick.AddListener(CycleRotatingOffersClicked);

            Button nextBtn = CreateSfsButton("NextMissionBtn", headerRt, "Next Open", new Color(0.16f, 0.30f, 0.45f, 1f), SfsTextPrimary, 15,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-508f, 0f), new Vector2(114f, 38f));
            nextBtn.onClick.AddListener(JumpToNextAvailableMission);

            Button zoomOutBtn = CreateSfsButton("ZoomOutBtn", headerRt, "-", SfsBtnDark, SfsTextPrimary, 20,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-416f, 0f), new Vector2(44f, 38f));
            zoomOutBtn.onClick.AddListener(() => { CareerAudio.PlayClick(); glidingCamera = false; SetZoomCentered(zoom * 0.85f); });

            zoomText = CreateLabel("ZoomText", headerRt, "82%", 16, FontStyle.Bold, SfsTextPrimary,
                TextAnchor.MiddleCenter, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-384f, -19f), new Vector2(-310f, 19f));
            RectTransform ztRt = zoomText.rectTransform;
            ztRt.anchorMin = ztRt.anchorMax = new Vector2(1f, 0.5f);
            ztRt.pivot = new Vector2(0.5f, 0.5f);
            ztRt.anchoredPosition = new Vector2(-347f, 0f);
            ztRt.sizeDelta = new Vector2(74f, 38f);

            Button zoomInBtn = CreateSfsButton("ZoomInBtn", headerRt, "+", SfsBtnDark, SfsTextPrimary, 20,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-278f, 0f), new Vector2(44f, 38f));
            zoomInBtn.onClick.AddListener(() => { CareerAudio.PlayClick(); glidingCamera = false; SetZoomCentered(zoom * 1.18f); });

            Button centerBtn = CreateSfsButton("CenterBtn", headerRt, "Center", SfsBtnDark, SfsTextPrimary, 16,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-190f, 0f), new Vector2(104f, 38f));
            centerBtn.onClick.AddListener(() => { CareerAudio.PlayClick(); SmoothResetView(); });

            Button closeBtn = CreateSfsButton("CloseBtn", headerRt, "Close", new Color(0.34f, 0.16f, 0.20f, 1f), SfsTextPrimary, 16,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-72f, 0f), new Vector2(102f, 38f));
            closeBtn.onClick.AddListener(Close);

            // Blueprint viewport (Left)
            GameObject viewportFrame = CreateRoundedBox("ViewportFrame", bgGo.transform, SfsBorderSubtle, SfsViewportBg, 1.5f, true);
            RectTransform vpFrameRt = viewportFrame.GetComponent<RectTransform>();
            vpFrameRt.anchorMin = new Vector2(0f, 0f);
            vpFrameRt.anchorMax = new Vector2(1f, 1f);
            vpFrameRt.offsetMin = new Vector2(18f, 18f);
            vpFrameRt.offsetMax = new Vector2(-462f, -88f);

            GameObject viewportGo = CreateFlatPanel("Viewport", viewportFrame.transform, new Color(0, 0, 0, 0), true);
            viewportRt = viewportGo.GetComponent<RectTransform>();
            StretchInset(viewportRt, 2f);
            viewportGo.AddComponent<RectMask2D>();
            viewportGo.AddComponent<ViewportPointerHandler>();

            GameObject contentGo = new GameObject("MissionsContent", typeof(RectTransform));
            contentGo.transform.SetParent(viewportRt, false);
            contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0.5f, 0.5f);
            contentRt.anchorMax = new Vector2(0.5f, 0.5f);
            contentRt.pivot = new Vector2(0.5f, 0.5f);
            contentRt.sizeDelta = new Vector2(100f, 100f);
            contentRt.anchoredPosition = Vector2.zero;

            GameObject gridGo = new GameObject("BlueprintGrid", typeof(RectTransform));
            gridGo.transform.SetParent(contentRt, false);
            PopulateBlueprintGrid(gridGo.GetComponent<RectTransform>());

            GameObject linesGo = new GameObject("Lines", typeof(RectTransform));
            linesGo.transform.SetParent(contentRt, false);
            RectTransform linesRt = linesGo.GetComponent<RectTransform>();
            linesRt.sizeDelta = Vector2.zero;

            GameObject nodesGo = new GameObject("Nodes", typeof(RectTransform));
            nodesGo.transform.SetParent(contentRt, false);
            RectTransform nodesRt = nodesGo.GetComponent<RectTransform>();
            nodesRt.sizeDelta = Vector2.zero;

            PopulateMissionsFlowchart(linesRt, nodesRt);

            GameObject vpOverlay = CreateRoundedBox("ViewportLegend", viewportRt, SfsBorderSubtle, new Color(0.086f, 0.118f, 0.176f, 0.90f), 1f, false);
            RectTransform vpLegRt = vpOverlay.GetComponent<RectTransform>();
            vpLegRt.anchorMin = new Vector2(0f, 0f);
            vpLegRt.anchorMax = new Vector2(0f, 0f);
            vpLegRt.pivot = new Vector2(0f, 0f);
            vpLegRt.anchoredPosition = new Vector2(14f, 14f);
            vpLegRt.sizeDelta = new Vector2(730f, 34f);
            CreateLabel("LegendText", vpLegRt,
                "Drag to pan   |   Scroll to zoom   |   Amber: Active   |   Blue: Available   |   Teal: Completed",
                14, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleLeft, Vector2.zero, Vector2.one, new Vector2(14f, 0f), new Vector2(-14f, 0f));

            // Right Inspector Panel (matches ResearchWindow proportions)
            GameObject inspFrame = CreateRoundedBox("InspectorFrame", bgGo.transform, SfsBorderSubtle, SfsPanelSlate, 1.5f, true);
            RectTransform inspRt = inspFrame.GetComponent<RectTransform>();
            inspRt.anchorMin = new Vector2(1f, 0f);
            inspRt.anchorMax = new Vector2(1f, 1f);
            inspRt.offsetMin = new Vector2(-446f, 18f);
            inspRt.offsetMax = new Vector2(-18f, -88f);

            inspTitleText = CreateLabel("InspTitle", inspRt, "Select a Mission", 22, FontStyle.Bold, SfsTextPrimary,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -78f), new Vector2(-24f, -20f));

            inspCategoryText = CreateLabel("InspCategory", inspRt, "", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -104f), new Vector2(-24f, -80f));

            inspStatusText = CreateLabel("InspStatus", inspRt, "", 16, FontStyle.Bold, new Color(0.45f, 0.78f, 0.98f, 1f),
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -132f), new Vector2(-24f, -106f));

            inspRewardText = CreateLabel("InspReward", inspRt, "", 18, FontStyle.Bold, new Color(0.48f, 0.88f, 0.68f, 1f),
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -162f), new Vector2(-24f, -134f));

            CreateHairline(inspRt, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -172f), new Vector2(-24f, -171f), SfsBorderSubtle);

            CreateLabel("InspReqHeader", inspRt, "Prerequisites", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -200f), new Vector2(-24f, -180f));

            inspPrereqText = CreateLabel("InspPrereq", inspRt, "None", 15, FontStyle.Normal, SfsTextPrimary,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -238f), new Vector2(-24f, -202f));

            CreateLabel("InspBriefHeader", inspRt, "Mission Briefing & Objective", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -264f), new Vector2(-24f, -242f));

            inspDescText = CreateLabel("InspDesc", inspRt, "", 15, FontStyle.Normal, SfsTextPrimary,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -386f), new Vector2(-24f, -266f));

            inspProgressText = CreateLabel("InspProgress", inspRt, "", 15, FontStyle.Bold, new Color(0.95f, 0.82f, 0.36f, 1f),
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -430f), new Vector2(-24f, -390f));

            inspPartsHeaderText = CreateLabel("InspPartsHeader", inspRt, "Temporary Loaned Equipment", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -458f), new Vector2(-24f, -436f));

            GameObject partsAreaGo = CreateRoundedBox("InspPartsBox", inspRt, SfsBorderSubtle, new Color(0.102f, 0.145f, 0.216f, 0.90f), 1f, true);
            RectTransform partsAreaRt = partsAreaGo.GetComponent<RectTransform>();
            partsAreaRt.anchorMin = new Vector2(0f, 0f);
            partsAreaRt.anchorMax = new Vector2(1f, 1f);
            partsAreaRt.offsetMin = new Vector2(22f, 84f);
            partsAreaRt.offsetMax = new Vector2(-22f, -464f);

            GameObject scrollVpGo = CreateFlatPanel("PartsViewport", partsAreaRt, new Color(0f, 0f, 0f, 0f), true);
            RectTransform scrollVpRt = scrollVpGo.GetComponent<RectTransform>();
            StretchInset(scrollVpRt, 6f);
            scrollVpGo.AddComponent<RectMask2D>();

            GameObject partsGridGo = new GameObject("PartsGrid", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            partsGridGo.transform.SetParent(scrollVpRt, false);
            inspPartsGridRt = partsGridGo.GetComponent<RectTransform>();
            inspPartsGridRt.anchorMin = new Vector2(0f, 1f);
            inspPartsGridRt.anchorMax = new Vector2(1f, 1f);
            inspPartsGridRt.pivot = new Vector2(0.5f, 1f);
            inspPartsGridRt.anchoredPosition = Vector2.zero;
            inspPartsGridRt.sizeDelta = new Vector2(0f, 0f);

            GridLayoutGroup glg = partsGridGo.GetComponent<GridLayoutGroup>();
            glg.cellSize = new Vector2(174f, 134f);
            glg.spacing = new Vector2(10f, 10f);
            glg.padding = new RectOffset(6, 6, 6, 6);
            glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            glg.constraintCount = 2;
            glg.childAlignment = TextAnchor.UpperLeft;

            ContentSizeFitter csf = partsGridGo.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            inspPartsScroll = scrollVpGo.AddComponent<ScrollRect>();
            inspPartsScroll.viewport = scrollVpRt;
            inspPartsScroll.content = inspPartsGridRt;
            inspPartsScroll.horizontal = false;
            inspPartsScroll.vertical = true;
            inspPartsScroll.movementType = ScrollRect.MovementType.Clamped;
            inspPartsScroll.scrollSensitivity = 28f;

            inspPartsEmptyText = CreateLabel("InspPartsEmpty", scrollVpRt, "Use your unlocked spacecraft parts", 15, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(14f, 6f), new Vector2(-14f, -6f));
            inspPartsEmptyText.gameObject.SetActive(false);

            actionBtn = CreateSfsButton("ActionBtn", inspRt, "Accept Mission", SfsWhiteActive, SfsDarkText, 18,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 44f), new Vector2(380f, 48f));
            actionBtn.onClick.AddListener(OnActionClicked);
            actionBtnBg = actionBtn.transform.Find("Fill").GetComponent<Image>();
            actionBtnText = actionBtn.GetComponentInChildren<Text>();

            animator = canvasGo.AddComponent<UiAnimator>();
            animator.Configure(canvasGroup, backdropRt);
            canvasGo.AddComponent<MissionsEffects>();
            touchBlocker = canvasGo.AddComponent<TouchBlocker>();

            selectedId = CareerMissions.AllMissions.Count > 0 ? CareerMissions.AllMissions[0].Id : null;
            ResetView();
            RefreshAll();
            canvasGo.SetActive(false);
            isOpen = false;
        }

        private static void PopulateBlueprintGrid(RectTransform gridRt)
        {
            gridRt.sizeDelta = Vector2.zero;
            const float minX = -600f, maxX = 2800f, minY = -1600f, maxY = 400f, step = 160f;
            int idx = 0;
            for (float x = minX; x <= maxX; x += step, idx++)
            {
                bool major = (idx % 4) == 0;
                GameObject line = CreateFlatPanel("GridV", gridRt, major ? SfsGridLineMajor : SfsGridLine, false);
                RectTransform rt = line.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(major ? 2.5f : 1.5f, maxY - minY);
                rt.anchoredPosition = new Vector2(x, (minY + maxY) * 0.5f);
            }
            idx = 0;
            for (float y = minY; y <= maxY; y += step, idx++)
            {
                bool major = (idx % 4) == 0;
                GameObject line = CreateFlatPanel("GridH", gridRt, major ? SfsGridLineMajor : SfsGridLine, false);
                RectTransform rt = line.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(maxX - minX, major ? 2.5f : 1.5f);
                rt.anchoredPosition = new Vector2((minX + maxX) * 0.5f, y);
            }
        }

        private static Vector2 GetNodePos(MissionDef m)
        {
            return new Vector2(m.ColumnIndex * ColSpacing + 180f, -m.RowIndex * RowSpacing);
        }

        private static void PopulateMissionsFlowchart(RectTransform linesRt, RectTransform nodesRt)
        {
            nodeViews.Clear();
            connectorViews.Clear();

            // Left-hand Track headers aligned with each horizontal row
            var seenRows = new HashSet<int>();
            foreach (MissionDef m in CareerMissions.AllMissions)
            {
                int rowKey = Mathf.RoundToInt(m.RowIndex);
                if (!seenRows.Add(rowKey)) continue;

                float y = -m.RowIndex * RowSpacing;
                GameObject badgeGo = CreateRoundedBox("Track_" + rowKey, nodesRt, SfsBorderSubtle, new Color(0.105f, 0.155f, 0.235f, 0.94f), 1.2f, false);
                RectTransform brt = badgeGo.GetComponent<RectTransform>();
                brt.sizeDelta = new Vector2(180f, 54f);
                brt.anchoredPosition = new Vector2(-72f, y);

                CreateLabel("TrackName", brt, CareerMissions.GetCategoryLabel(m.Category).ToUpperInvariant(), 14, FontStyle.Bold, SfsTextPrimary,
                    TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, new Vector2(8f, 4f), new Vector2(-8f, -4f));
            }

            // Prerequisite connectors (left-to-right orthogonal segments)
            foreach (MissionDef m in CareerMissions.AllMissions)
            {
                if (string.IsNullOrEmpty(m.PrerequisiteId)) continue;
                MissionDef prereq = CareerMissions.GetById(m.PrerequisiteId);
                if (prereq == null) continue;

                Vector2 start = GetNodePos(prereq) + new Vector2(NodeW * 0.5f, 0f);
                Vector2 end = GetNodePos(m) - new Vector2(NodeW * 0.5f, 0f);

                var cv = new ConnectorView { PrereqId = prereq.Id };
                CreateConnectorLine(linesRt, start, end, new Color(0.35f, 0.65f, 0.88f, 0.58f), 3.0f, cv.Segments);
                connectorViews.Add(cv);
            }

            // Mission tier cards
            foreach (MissionDef m in CareerMissions.AllMissions)
            {
                Vector2 pos = GetNodePos(m);

                GameObject cardGo = new GameObject("Mission_" + m.Id, typeof(RectTransform), typeof(Image), typeof(Button));
                cardGo.transform.SetParent(nodesRt, false);
                RectTransform cardRt = cardGo.GetComponent<RectTransform>();
                cardRt.sizeDelta = new Vector2(NodeW, NodeH);
                cardRt.anchoredPosition = pos;

                Image borderImg = cardGo.GetComponent<Image>();
                borderImg.sprite = roundedSprite;
                borderImg.type = Image.Type.Sliced;
                borderImg.color = SfsBorderSubtle;
                borderImg.raycastTarget = true;

                Button nodeBtn = cardGo.GetComponent<Button>();
                nodeBtn.transition = Selectable.Transition.None;
                string capturedId = m.Id;
                nodeBtn.onClick.AddListener(() =>
                {
                    if (suppressClickAfterDrag)
                    {
                        suppressClickAfterDrag = false;
                        return;
                    }
                    CareerAudio.PlayClick();
                    selectedId = capturedId;
                    RefreshAll();
                });

                var hover = cardGo.AddComponent<NodeHoverHandler>();
                hover.Id = capturedId;

                GameObject innerGo = CreateRoundedPanel("Inner", cardRt, SfsPanelSlate, false);
                RectTransform innerRt = innerGo.GetComponent<RectTransform>();
                StretchInset(innerRt, 2f);
                Image innerImg = innerGo.GetComponent<Image>();

                GameObject accentGo = CreateFlatPanel("Accent", innerRt, SfsBtnBorder, false);
                RectTransform accRt = accentGo.GetComponent<RectTransform>();
                accRt.anchorMin = new Vector2(0f, 0.14f);
                accRt.anchorMax = new Vector2(0f, 0.86f);
                accRt.offsetMin = new Vector2(4f, 0f);
                accRt.offsetMax = new Vector2(8f, 0f);

                Text titleTxt = CreateLabel("Title", innerRt, m.Title, 15, FontStyle.Bold, SfsTextPrimary,
                    TextAnchor.UpperLeft, new Vector2(0f, 0.44f), new Vector2(1f, 1f), new Vector2(15f, 0f), new Vector2(-8f, -7f));

                Text metaTxt = CreateLabel("Meta", innerRt, "", 13, FontStyle.Normal, SfsTextMuted,
                    TextAnchor.LowerLeft, new Vector2(0f, 0f), new Vector2(1f, 0.46f), new Vector2(15f, 7f), new Vector2(-8f, 0f));

                nodeViews[m.Id] = new MissionNodeView
                {
                    Def = m,
                    Rect = cardRt,
                    Border = borderImg,
                    Background = innerImg,
                    Accent = accentGo.GetComponent<Image>(),
                    Title = titleTxt,
                    Meta = metaTxt
                };
            }
        }

        private static void OnActionClicked()
        {
            if (string.IsNullOrEmpty(selectedId))
            {
                CareerAudio.PlayDeny();
                return;
            }
            MissionDef def = CareerMissions.GetById(selectedId);
            if (def == null) return;

            if (CareerMissions.IsCompleted(def.Id))
            {
                CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log("This mission tier is already completed.");
                return;
            }

            string msg;
            if (CareerMissions.IsActive(def.Id))
            {
                if (CareerMissions.CancelMission(def.Id, out msg))
                    CareerAudio.PlayClick();
                else
                    CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                RefreshAll();
                HubButton.Refresh();
                BuildHud.RefreshNow();
                return;
            }

            if (CareerMissions.AcceptMission(def.Id, out msg))
            {
                CareerAudio.PlaySuccess();
                if (animator != null && nodeViews.TryGetValue(def.Id, out MissionNodeView nv))
                    animator.PlayPulse(nv.Rect, 1.10f, 0.24f);
            }
            else
            {
                CareerAudio.PlayDeny();
            }

            if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
            RefreshAll();
            HubButton.Refresh();
            BuildHud.RefreshNow();
        }

        public static void RefreshAll()
        {
            if (headerFundsText != null && CareerState.main != null && CareerState.main.state != null)
                headerFundsText.text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

            if (headerActiveText != null)
                headerActiveText.text = "Active: " + CareerMissions.GetActiveCount() + " / " + CareerMissions.MaxActiveMissions;

            if (headerDoneText != null)
            {
                int rotDone = CareerMissions.GetCompletedRotatingCount();
                headerDoneText.text = rotDone > 0
                    ? string.Format("Done: {0}/{1} (+{2} Rot)", CareerMissions.GetCompletedCount(), CareerMissions.GetStoryMissionCount(), rotDone)
                    : string.Format("Completed: {0} / {1}", CareerMissions.GetCompletedCount(), CareerMissions.GetStoryMissionCount());
            }

            foreach (ConnectorView cv in connectorViews)
            {
                bool prereqDone = CareerMissions.IsCompleted(cv.PrereqId);
                Color c = prereqDone
                    ? new Color(0.36f, 0.84f, 0.68f, 0.72f)
                    : new Color(0.35f, 0.65f, 0.88f, 0.48f);
                foreach (Image seg in cv.Segments)
                    if (seg != null) seg.color = c;
            }

            foreach (var kv in nodeViews)
            {
                MissionNodeView nv = kv.Value;
                MissionDef resolved = CareerMissions.GetById(kv.Key);
                if (resolved != null)
                {
                    nv.Def = resolved;
                    if (nv.Title != null) nv.Title.text = resolved.Title;
                }

                MissionDef m = nv.Def;
                bool done = CareerMissions.IsCompleted(m.Id);
                bool active = !done && CareerMissions.IsActive(m.Id);
                bool available = !done && !active && CareerMissions.ArePrerequisitesMet(m);
                bool selected = m.Id == selectedId;
                bool hovered = m.Id == hoveredId;

                nv.HighlightAvailable = active || available;

                string tag = done ? "DONE" : (active ? "ACTIVE" : (available ? ("+" + CareerEconomy.FormatFunds(m.RewardK)) : "LOCKED"));
                nv.Meta.text = m.IsRotatingSlot
                    ? string.Format("ROTATING   |   {0}", tag)
                    : string.Format("Tier {0}   |   {1}", m.Tier, tag);

                if (done)
                {
                    nv.Background.color = hovered ? new Color(0.165f, 0.335f, 0.325f, 1f) : new Color(0.135f, 0.290f, 0.285f, 1f);
                    nv.Accent.color = new Color(0.38f, 0.84f, 0.68f, 1f);
                    nv.Meta.color = new Color(0.64f, 0.94f, 0.80f, 1f);
                }
                else if (active)
                {
                    nv.Background.color = hovered ? new Color(0.300f, 0.280f, 0.155f, 1f) : new Color(0.245f, 0.228f, 0.132f, 1f);
                    nv.Accent.color = new Color(0.98f, 0.80f, 0.32f, 1f);
                    nv.Meta.color = new Color(1.00f, 0.88f, 0.46f, 1f);
                }
                else if (available)
                {
                    nv.Background.color = hovered ? new Color(0.205f, 0.340f, 0.500f, 1f) : new Color(0.165f, 0.285f, 0.435f, 1f);
                    nv.Accent.color = new Color(0.45f, 0.82f, 1.00f, 1f);
                    nv.Meta.color = new Color(0.75f, 0.92f, 1.00f, 1f);
                }
                else
                {
                    nv.Background.color = hovered ? new Color(0.165f, 0.230f, 0.330f, 1f) : new Color(0.130f, 0.185f, 0.270f, 1f);
                    nv.Accent.color = new Color(0.38f, 0.48f, 0.62f, 1f);
                    nv.Meta.color = SfsTextMuted;
                }

                nv.Border.color = selected
                    ? SfsWhiteActive
                    : (done
                        ? new Color(0.34f, 0.74f, 0.60f, 0.88f)
                        : (active
                            ? new Color(0.98f, 0.80f, 0.32f, 0.95f)
                            : (available ? new Color(0.48f, 0.80f, 1.00f, 0.88f) : SfsBorderSubtle)));
            }

            RefreshInspector();
        }

        private static void RefreshInspector()
        {
            if (inspTitleText == null || string.IsNullOrEmpty(selectedId)) return;
            MissionDef m = CareerMissions.GetById(selectedId);
            if (m == null) return;

            bool done = CareerMissions.IsCompleted(m.Id);
            bool active = !done && CareerMissions.IsActive(m.Id);
            bool available = !done && !active && CareerMissions.ArePrerequisitesMet(m);

            inspTitleText.text = m.Title;
            string modeLabel = m.RequiresReturnToEarth
                ? "Return to Earth Required"
                : (m.IsPartTest ? "Run Part Test In-Flight / Pad" : (m.HoldSeconds > 0 ? string.Format("Hold {0:0}s In-Flight", m.HoldSeconds) : "Verified In-Flight"));
            inspCategoryText.text = m.IsRotatingSlot
                ? string.Format("Repeatable Offer  •  {0}  •  {1}", m.IsPlaceholderHardware ? "Placeholder Spec" : "Commercial", modeLabel)
                : string.Format("Tier {0}  •  {1}  •  {2}", m.Tier, CareerMissions.GetCategoryLabel(m.Category), modeLabel);

            if (done)
            {
                inspStatusText.text = "Status: Completed & Paid";
                inspStatusText.color = new Color(0.42f, 0.84f, 0.68f, 1f);
            }
            else if (active)
            {
                inspStatusText.text = "Status: Active Contract";
                inspStatusText.color = new Color(0.98f, 0.82f, 0.34f, 1f);
            }
            else if (available)
            {
                inspStatusText.text = "Status: Available to Accept";
                inspStatusText.color = new Color(0.48f, 0.80f, 0.98f, 1f);
            }
            else
            {
                inspStatusText.text = "Status: Locked (Complete Previous Tier)";
                inspStatusText.color = SfsTextMuted;
            }

            inspRewardText.text = "Reward: +" + CareerEconomy.FormatFunds(m.RewardK);

            if (m.IsRotatingSlot)
            {
                inspPrereqText.text = "None (Repeatable Commercial Contract Slot)";
            }
            else if (string.IsNullOrEmpty(m.PrerequisiteId))
            {
                inspPrereqText.text = "None (Tier 1 Starting Contract)";
            }
            else
            {
                MissionDef pre = CareerMissions.GetById(m.PrerequisiteId);
                bool preDone = CareerMissions.IsCompleted(m.PrerequisiteId);
                inspPrereqText.text = (preDone ? "[Completed] " : "[Locked] ") + (pre != null ? pre.Title : m.PrerequisiteId);
            }

            inspDescText.text = m.Description;

            if (m.Kind == MissionKind.RoverDrive)
            {
                double meters = done ? m.TargetDriveMeters : CareerMissions.GetProgressMeters(m.Id);
                inspProgressText.text = string.Format("Objective: {0}  ({1:0}/{2:0} m)", m.ObjectiveSummary, meters, m.TargetDriveMeters);
            }
            else if (m.Kind == MissionKind.LandmarkLanding)
            {
                inspProgressText.text = "Objective: " + m.ObjectiveSummary + " (Bearing shown in Career HUD)";
            }
            else
            {
                inspProgressText.text = "Objective: " + m.ObjectiveSummary;
            }

            RefreshInspectorLoanCards(m);

            if (actionBtn != null)
            {
                if (done)
                {
                    actionBtnBg.color = new Color(0.14f, 0.24f, 0.23f, 1f);
                    actionBtnText.color = SfsTextMuted;
                    actionBtnText.text = "Completed";
                }
                else if (active)
                {
                    actionBtnBg.color = new Color(0.36f, 0.17f, 0.20f, 1f);
                    actionBtnText.color = SfsTextPrimary;
                    actionBtnText.text = "Cancel Mission";
                }
                else if (!available)
                {
                    actionBtnBg.color = SfsBtnDark;
                    actionBtnText.color = SfsTextMuted;
                    actionBtnText.text = "Locked (Finish Previous Tier)";
                }
                else if (CareerMissions.GetActiveCount() >= CareerMissions.MaxActiveMissions)
                {
                    actionBtnBg.color = SfsBtnDark;
                    actionBtnText.color = new Color(0.95f, 0.74f, 0.32f, 1f);
                    actionBtnText.text = "Max Active (" + CareerMissions.MaxActiveMissions + "/" + CareerMissions.MaxActiveMissions + ")";
                }
                else
                {
                    actionBtnBg.color = SfsWhiteActive;
                    actionBtnText.color = SfsDarkText;
                    actionBtnText.text = "Accept Mission (+" + CareerEconomy.FormatFunds(m.RewardK) + ")";
                }
            }
        }

        private static void RefreshInspectorLoanCards(MissionDef m)
        {
            if (inspPartsGridRt == null) return;

            for (int i = inspPartsGridRt.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(inspPartsGridRt.GetChild(i).gameObject);

            bool hasLoans = m != null && m.PreviewBuilderPartIds != null && m.PreviewBuilderPartIds.Length > 0;
            if (inspPartsHeaderText != null)
            {
                inspPartsHeaderText.text = hasLoans
                    ? (m.IsPlaceholderHardware
                        ? "Placeholder Satellite Hardware (Loaned While Active)"
                        : "Temporary Loaned Parts (Unlocked While Active)")
                    : "Contract Hardware Notes";
            }

            if (inspPartsEmptyText != null)
            {
                inspPartsEmptyText.gameObject.SetActive(!hasLoans);
                if (!hasLoans)
                {
                    if (m != null && m.IsPlaceholderHardware)
                    {
                        inspPartsEmptyText.text = "Placeholder hardware specification (custom .bp payload support coming soon).";
                    }
                    else if (m != null && m.RequireCrew)
                    {
                        inspPartsEmptyText.text = "Crewed flight required (Capsule / Crew Seat / Lander Can with Astronaut onboard).\nBring crew safely back to Earth for recovery.";
                    }
                    else
                    {
                        inspPartsEmptyText.text = m != null && m.RequiresReturnToEarth
                            ? "No special part loan required.\nMake sure a controlled Capsule or Probe survives recovery back on Earth."
                            : "No special part loan required.\nUse your researched spacecraft parts to complete this contract.";
                    }
                }
            }

            if (!hasLoans) return;

            TreeInjector.EnsureBuilt();
            foreach (string builderId in m.PreviewBuilderPartIds)
            {
                GameObject card = CreateRoundedBox("LoanCard_" + builderId, inspPartsGridRt, SfsBtnBorder, SfsBtnDark, 1.25f, false);
                RectTransform cardRt = card.GetComponent<RectTransform>();

                var vr = TreeInjector.GetPreviewVariant(builderId);
                Texture2D cachedTex = vr != null ? PartIconRenderer.TryGetCached(vr) : null;

                Text fallbackLbl = CreateLabel("NoIcon", cardRt, "PART", 12, FontStyle.Bold, SfsTextMuted,
                    TextAnchor.MiddleCenter, new Vector2(0f, 0.42f), new Vector2(1f, 0.94f), Vector2.zero, Vector2.zero);

                if (vr != null)
                {
                    GameObject imgGo = new GameObject("PartPng", typeof(RectTransform), typeof(RawImage));
                    imgGo.transform.SetParent(cardRt, false);
                    RectTransform imgRt = imgGo.GetComponent<RectTransform>();
                    imgRt.anchorMin = new Vector2(0.5f, 1f);
                    imgRt.anchorMax = new Vector2(0.5f, 1f);
                    imgRt.pivot = new Vector2(0.5f, 1f);
                    imgRt.anchoredPosition = new Vector2(0f, -6f);
                    imgRt.sizeDelta = new Vector2(78f, 78f);

                    RawImage raw = imgGo.GetComponent<RawImage>();
                    raw.color = Color.white;
                    raw.raycastTarget = false;

                    if (cachedTex != null)
                    {
                        raw.texture = cachedTex;
                        raw.enabled = true;
                        fallbackLbl.gameObject.SetActive(false);
                    }
                    else
                    {
                        raw.enabled = false;
                        PartIconRenderer.RequestRender(vr, raw, fallbackLbl.gameObject);
                    }
                }

                CreateLabel("PartName", cardRt, builderId, 12, FontStyle.Bold, SfsTextPrimary,
                    TextAnchor.MiddleCenter, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(6f, 20f), new Vector2(-6f, 44f));

                CreateLabel("PartLoan", cardRt, "LOANED", 11, FontStyle.Bold, new Color(0.98f, 0.82f, 0.36f, 1f),
                    TextAnchor.MiddleCenter, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(6f, 4f), new Vector2(-6f, 20f));
            }

            if (inspPartsScroll != null)
                inspPartsScroll.verticalNormalizedPosition = 1f;
        }

        private static void SetZoomCentered(float next)
        {
            float oldZoom = zoom;
            SetZoom(next);
            if (!Mathf.Approximately(zoom, oldZoom) && contentRt != null)
                contentRt.anchoredPosition *= (zoom / oldZoom);
        }

        private static void SetZoom(float next)
        {
            zoom = Mathf.Clamp(next, MinZoom, MaxZoom);
            if (contentRt != null) contentRt.localScale = Vector3.one * zoom;
            if (zoomText != null) zoomText.text = Mathf.RoundToInt(zoom * 100f) + "%";
        }

        private static void ResetView()
        {
            glidingCamera = false;
            SetZoom(0.82f);
            if (contentRt != null)
                contentRt.anchoredPosition = new Vector2(-410f, 315f);
        }

        private static void SmoothResetView()
        {
            glideTargetZoom = 0.82f;
            glideTargetPos = new Vector2(-410f, 315f);
            glidingCamera = true;
        }

        private static void CycleRotatingOffersClicked()
        {
            string msg;
            if (CareerMissions.CycleRotatingOffers(out msg))
                CareerAudio.PlayClick();
            else
                CareerAudio.PlayDeny();
            if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
            RefreshAll();
            HubButton.Refresh();
            BuildHud.RefreshNow();
        }

        private static void JumpToNextAvailableMission()
        {
            MissionNodeView best = null;
            foreach (MissionDef m in CareerMissions.AllMissions)
            {
                if (CareerMissions.IsCompleted(m.Id) || CareerMissions.IsActive(m.Id)) continue;
                if (!CareerMissions.ArePrerequisitesMet(m)) continue;
                if (nodeViews.TryGetValue(m.Id, out MissionNodeView nv))
                {
                    if (best == null)
                        best = nv;
                    else if (best.Def.IsRotatingSlot && !m.IsRotatingSlot)
                        best = nv;
                    else if (best.Def.IsRotatingSlot == m.IsRotatingSlot && m.Tier < best.Def.Tier)
                        best = nv;
                }
            }

            if (best == null)
            {
                CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log("No locked-prerequisite-free missions remaining!");
                return;
            }

            CareerAudio.PlayClick();
            selectedId = best.Def.Id;
            RefreshAll();
            glideTargetZoom = Mathf.Max(zoom, 0.88f);
            glideTargetPos = -best.Rect.anchoredPosition * glideTargetZoom;
            glidingCamera = true;
        }

        private static void CreateConnectorLine(Transform parent, Vector2 start, Vector2 end, Color color, float thickness, List<Image> outSegments)
        {
            float midX = Mathf.Lerp(start.x, end.x, 0.50f);
            Vector2 e1 = new Vector2(midX, start.y);
            Vector2 e2 = new Vector2(midX, end.y);
            outSegments.Add(CreateOrthogonalSegment(parent, start, e1, color, thickness));
            if (Mathf.Abs(start.y - end.y) >= 1f)
                outSegments.Add(CreateOrthogonalSegment(parent, e1, e2, color, thickness));
            outSegments.Add(CreateOrthogonalSegment(parent, e2, end, color, thickness));
        }

        private static Image CreateOrthogonalSegment(Transform parent, Vector2 a, Vector2 b, Color color, float thickness)
        {
            GameObject go = new GameObject("Seg", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;

            RectTransform rt = go.GetComponent<RectTransform>();
            float dx = Mathf.Abs(b.x - a.x);
            float dy = Mathf.Abs(b.y - a.y);
            rt.anchoredPosition = (a + b) * 0.5f;
            if (dx >= dy)
                rt.sizeDelta = new Vector2(dx + thickness, thickness);
            else
                rt.sizeDelta = new Vector2(thickness, dy + thickness);
            return img;
        }

        private static GameObject CreateFlatPanel(string name, Transform parent, Color color, bool raycast)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = raycast;
            return go;
        }

        private static GameObject CreateRoundedPanel(string name, Transform parent, Color color, bool raycast)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.sprite = roundedSprite;
            img.type = Image.Type.Sliced;
            img.color = color;
            img.raycastTarget = raycast;
            return go;
        }

        private static GameObject CreateRoundedBox(string name, Transform parent, Color borderColor, Color fillColor, float borderPx, bool raycast)
        {
            GameObject frame = CreateRoundedPanel(name, parent, borderColor, raycast);
            GameObject fill = CreateRoundedPanel("Fill", frame.transform, fillColor, false);
            StretchInset(fill.GetComponent<RectTransform>(), borderPx);
            return frame;
        }

        private static void CreateHairline(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, Color color)
        {
            GameObject go = CreateFlatPanel("Hairline", parent, color, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;
        }

        private static Text CreateLabel(string name, Transform parent, string text, int size, FontStyle style, Color color,
            TextAnchor align, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;

            Text t = go.GetComponent<Text>();
            t.font = ResolveFont();
            t.text = text;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = color;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            return t;
        }

        private static Button CreateSfsButton(string name, Transform parent, string label, Color bg, Color fg, int fontSize,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, Vector2 size)
        {
            GameObject frame = CreateRoundedPanel(name, parent, SfsBtnBorder, true);
            RectTransform rt = frame.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            GameObject fill = CreateRoundedPanel("Fill", rt, bg, false);
            RectTransform fillRt = fill.GetComponent<RectTransform>();
            StretchInset(fillRt, 1.5f);

            Button btn = frame.AddComponent<Button>();
            btn.targetGraphic = fill.GetComponent<Image>();
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.12f, 1.15f, 1.20f, 1f);
            cb.pressedColor = new Color(0.84f, 0.87f, 0.92f, 1f);
            btn.colors = cb;

            CreateLabel("Label", fillRt, label, fontSize, FontStyle.Bold, fg, TextAnchor.MiddleCenter,
                Vector2.zero, Vector2.one, new Vector2(8f, 2f), new Vector2(-8f, -2f));
            return btn;
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void StretchInset(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        private class ViewportPointerHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
        {
            private float totalDrag;

            public void OnBeginDrag(PointerEventData eventData)
            {
                glidingCamera = false;
                totalDrag = 0f;
                suppressClickAfterDrag = false;
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (!IsOpen || contentRt == null) return;
                glidingCamera = false;
                totalDrag += eventData.delta.magnitude;
                if (totalDrag > 6f)
                    suppressClickAfterDrag = true;

                float sf = canvas != null && canvas.scaleFactor > 0.01f ? canvas.scaleFactor : 1f;
                contentRt.anchoredPosition += eventData.delta / sf;
            }

            public void OnEndDrag(PointerEventData eventData)
            {
                if (totalDrag <= 6f)
                    suppressClickAfterDrag = false;
            }

            public void OnScroll(PointerEventData eventData)
            {
                if (!IsOpen || contentRt == null || viewportRt == null) return;
                glidingCamera = false;

                float delta = eventData.scrollDelta.y;
                if (Mathf.Abs(delta) < 0.001f) delta = eventData.scrollDelta.x;
                if (Mathf.Abs(delta) < 0.001f) return;

                float oldZoom = zoom;
                float step = delta > 0f ? 1.15f : (1f / 1.15f);
                SetZoom(zoom * step);
                if (Mathf.Approximately(zoom, oldZoom)) return;

                Vector2 localCursor;
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(viewportRt, eventData.position, null, out localCursor))
                {
                    float ratio = zoom / oldZoom;
                    contentRt.anchoredPosition = localCursor - (localCursor - contentRt.anchoredPosition) * ratio;
                }
            }
        }

        private class NodeHoverHandler : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public string Id;

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (!IsOpen) return;
                hoveredId = Id;
                RefreshAll();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                if (hoveredId == Id)
                {
                    hoveredId = null;
                    if (IsOpen) RefreshAll();
                }
            }
        }

        private class MissionsEffects : MonoBehaviour
        {
            private void Update()
            {
                if (!IsOpen) return;

                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

                if (glidingCamera && contentRt != null)
                {
                    float k = 1f - Mathf.Exp(-10f * dt);
                    float nextZ = Mathf.Lerp(zoom, glideTargetZoom, k);
                    SetZoom(nextZ);
                    contentRt.anchoredPosition = Vector2.Lerp(contentRt.anchoredPosition, glideTargetPos, k);

                    if (Vector2.Distance(contentRt.anchoredPosition, glideTargetPos) < 0.75f &&
                        Mathf.Abs(zoom - glideTargetZoom) < 0.005f)
                    {
                        SetZoom(glideTargetZoom);
                        contentRt.anchoredPosition = glideTargetPos;
                        glidingCamera = false;
                    }
                }

                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.0f);
                foreach (var kv in nodeViews)
                {
                    MissionNodeView nv = kv.Value;
                    if (!nv.HighlightAvailable || nv.Def.Id == selectedId || nv.Border == null) continue;
                    bool isActive = CareerMissions.IsActive(nv.Def.Id);
                    nv.Border.color = isActive
                        ? Color.Lerp(new Color(0.88f, 0.70f, 0.24f, 0.78f), new Color(1.00f, 0.90f, 0.48f, 1.00f), pulse)
                        : Color.Lerp(new Color(0.42f, 0.74f, 0.96f, 0.72f), new Color(0.75f, 0.93f, 1.00f, 1.00f), pulse);
                }
            }
        }

        private class TouchBlocker : MonoBehaviour, I_Touchable
        {
            private void OnDisable() { try { TouchElements.RemoveElement(this); } catch { } }
            private void OnDestroy() { try { TouchElements.RemoveElement(this); } catch { } }
            public List<int> GetPriority() => new List<int> { int.MaxValue };
            public bool PointcastElement(TouchPosition position) => IsOpen;
            public void OnInputStart(OnInputStartData data) { }
            public void OnInputStay(OnInputStayData data) { }
            public void OnInputEnd(OnInputEndData data) { }
            public void OnDrag(DragData data) { }
            public void OnZoom(ZoomData data) { }
            public void OnTouchLongClick(OnTouchLongClickData data) { }
            public void OnNotStationary(OnNotStationary data) { }
            public void OnMouseEnter() { }
            public void OnMouseExit() { }
        }
    }
}
