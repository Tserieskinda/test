using System;
using System.Collections.Generic;
using System.Linq;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Input;
using SFS.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Button = UnityEngine.UI.Button;

namespace CareerMode.Ui
{
    /// <summary>
    /// Full-screen Research & Development tech tree styled to match SFS 1.7's dark slate-navy
    /// frosted UI, rounded capsule buttons, subtle steel-blue borders, and VAB blueprint grid.
    /// </summary>
    public static class ResearchWindow
    {
        private const float NodeW = 200f;
        private const float NodeH = 68f;
        private const float FlowScaleX = 2.0f;
        private const float FlowScaleY = 0.56f;
        private const float MinZoom = 0.25f;
        private const float MaxZoom = 1.75f;

        // Lighter SFS 1.7 aesthetic blueprint & frosted slate palette
        private static readonly Color SfsBgNavy = new Color(0.118f, 0.165f, 0.239f, 0.98f);        // #1E2A3D
        private static readonly Color SfsPanelSlate = new Color(0.153f, 0.216f, 0.306f, 0.98f);    // #27374E
        private static readonly Color SfsViewportBg = new Color(0.145f, 0.228f, 0.353f, 1.00f);    // #253A5A (crisp SFS blueprint)
        private static readonly Color SfsGridLine = new Color(0.420f, 0.600f, 0.840f, 0.14f);      // minor grid
        private static readonly Color SfsGridLineMajor = new Color(0.550f, 0.720f, 0.940f, 0.24f); // major grid every 4 steps
        private static readonly Color SfsBorderSubtle = new Color(0.520f, 0.650f, 0.820f, 0.40f);  // #85A6D1 @ 40%
        private static readonly Color SfsBtnDark = new Color(0.122f, 0.180f, 0.271f, 1.00f);       // #1F2E45
        private static readonly Color SfsBtnBorder = new Color(0.450f, 0.580f, 0.760f, 0.58f);
        private static readonly Color SfsWhiteActive = new Color(0.945f, 0.961f, 0.984f, 1.00f);   // #F1F5FB (SFS active pill)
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

        private static Text headerScienceText;
        private static Text headerFundsText;
        private static Text headerProgressText;
        private static Text zoomText;

        private static Text inspTitleText;
        private static Text inspStatusText;
        private static Text inspCostText;
        private static Text inspPrereqText;
        private static RectTransform inspPartsGridRt;
        private static ScrollRect inspPartsScroll;
        private static Text inspPartsEmptyText;

        private static Button unlockBtn;
        private static Image unlockBtnBg;
        private static Text unlockBtnText;

        private class NodeView
        {
            public string Code;
            public TreeElement Element;
            public RectTransform Rect;
            public Image Background;
            public Image Border;
            public Image Accent;
            public Text Title;
            public Text Meta;
            public bool AffordableReady;
        }

        private static readonly Dictionary<string, NodeView> nodeViews = new Dictionary<string, NodeView>();
        private static string selectedCode;
        private static string hoveredCode;
        private static float zoom = 0.68f;
        private static Vector2 rootCanvasPos;
        private static bool isOpen;
        private static bool suppressNodeClickAfterDrag;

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
            unlockBtn = null;
            nodeViews.Clear();
            selectedCode = null;
            hoveredCode = null;
            isOpen = false;
            glidingCamera = false;
            suppressNodeClickAfterDrag = false;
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

            foreach (Font f in Resources.FindObjectsOfTypeAll<Font>())
            {
                if (f != null)
                {
                    uiFont = f;
                    return uiFont;
                }
            }

            uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (uiFont == null)
                uiFont = Font.CreateDynamicFontFromOSFont("Arial", 16);
            return uiFont;
        }

        private static void EnsureEventSystemExists()
        {
            if (EventSystem.current != null || UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None).Length > 0)
                return;
            GameObject esGo = new GameObject("CareerMode_EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Scene hub = SceneManager.GetSceneByName("Hub_PC");
            if (hub.IsValid() && hub.isLoaded)
                SceneManager.MoveGameObjectToScene(esGo, hub);
        }

        private static void Build()
        {
            if (!TreeInjector.EnsureBuilt())
            {
                MsgDrawer.main.Log("Tech tree data could not be loaded.");
                return;
            }

            ResolveFont();
            GetRoundedSprite();
            EnsureEventSystemExists();

            canvasGo = new GameObject(
                "CareerMode_ResearchOverlay",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster),
                typeof(CanvasGroup));

            Scene targetScene = SceneManager.GetSceneByName("Hub_PC");
            if (!targetScene.IsValid() || !targetScene.isLoaded)
                targetScene = SceneManager.GetActiveScene();
            if (targetScene.IsValid() && targetScene.isLoaded)
                SceneManager.MoveGameObjectToScene(canvasGo, targetScene);

            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            canvas.overrideSorting = true;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGroup = canvasGo.GetComponent<CanvasGroup>();

            // Fullscreen lighter SFS slate-navy backdrop
            GameObject bgGo = CreateFlatPanel("Backdrop", canvasGo.transform, SfsBgNavy, true);
            backdropRt = bgGo.GetComponent<RectTransform>();
            StretchFull(backdropRt);

            // Top Header Bar (height 72, SFS frosted slate panel)
            GameObject headerGo = CreateFlatPanel("Header", bgGo.transform, SfsPanelSlate, true);
            RectTransform headerRt = headerGo.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.offsetMin = new Vector2(0f, -72f);
            headerRt.offsetMax = new Vector2(0f, 0f);

            CreateHairline(headerRt, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(0f, 1.5f), SfsBorderSubtle);

            CreateLabel("Title", headerRt, "Research & Development", 24, FontStyle.Bold, SfsTextPrimary,
                TextAnchor.MiddleLeft, new Vector2(0f, 0f), new Vector2(0.24f, 1f), new Vector2(28f, 0f), new Vector2(0f, 0f));

            headerScienceText = CreateLabel("HeaderScience", headerRt, "Science: 0", 19, FontStyle.Bold, new Color(0.56f, 0.84f, 1f, 1f),
                TextAnchor.MiddleLeft, new Vector2(0.24f, 0f), new Vector2(0.39f, 1f), Vector2.zero, Vector2.zero);

            headerFundsText = CreateLabel("HeaderFunds", headerRt, "Funds: $0", 19, FontStyle.Bold, new Color(0.48f, 0.88f, 0.68f, 1f),
                TextAnchor.MiddleLeft, new Vector2(0.39f, 0f), new Vector2(0.53f, 1f), Vector2.zero, Vector2.zero);

            headerProgressText = CreateLabel("HeaderProgress", headerRt, "Unlocked: 0 / 0", 18, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleLeft, new Vector2(0.53f, 0f), new Vector2(0.65f, 1f), Vector2.zero, Vector2.zero);

            // SFS Pill Buttons in Header Right
            Button nextReadyBtn = CreateSfsButton("NextReadyBtn", headerRt, "Next Ready", new Color(0.16f, 0.30f, 0.45f, 1f), SfsTextPrimary, 15,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-530f, 0f), new Vector2(116f, 38f));
            nextReadyBtn.onClick.AddListener(JumpToNextReadyNode);

            Button zoomOutBtn = CreateSfsButton("ZoomOutBtn", headerRt, "-", SfsBtnDark, SfsTextPrimary, 20,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-416f, 0f), new Vector2(44f, 38f));
            zoomOutBtn.onClick.AddListener(() => { CareerAudio.PlayClick(); glidingCamera = false; SetZoomCentered(zoom * 0.85f); });

            zoomText = CreateLabel("ZoomText", headerRt, "68%", 16, FontStyle.Bold, SfsTextPrimary,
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

            // Main Split: Rounded Blueprint Viewport (Left) + Rounded SFS Inspector (Right)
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

            GameObject contentGo = new GameObject("TreeContent", typeof(RectTransform));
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

            PopulateTree(linesRt, nodesRt);

            // Viewport bottom floating SFS pill legend
            GameObject vpOverlay = CreateRoundedBox("ViewportLegend", viewportRt, SfsBorderSubtle, new Color(0.086f, 0.118f, 0.176f, 0.90f), 1f, false);
            RectTransform vpLegRt = vpOverlay.GetComponent<RectTransform>();
            vpLegRt.anchorMin = new Vector2(0f, 0f);
            vpLegRt.anchorMax = new Vector2(0f, 0f);
            vpLegRt.pivot = new Vector2(0f, 0f);
            vpLegRt.anchoredPosition = new Vector2(14f, 14f);
            vpLegRt.sizeDelta = new Vector2(690f, 34f);
            CreateLabel("LegendText", vpLegRt,
                "Drag to pan   |   Scroll wheel to zoom   |   Blue: Parent   |   Amber: Additional Req",
                14, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleLeft, Vector2.zero, Vector2.one, new Vector2(14f, 0f), new Vector2(-14f, 0f));

            // Right Inspector Panel (SFS frosted dark rounded panel)
            GameObject inspFrame = CreateRoundedBox("InspectorFrame", bgGo.transform, SfsBorderSubtle, SfsPanelSlate, 1.5f, true);
            RectTransform inspRt = inspFrame.GetComponent<RectTransform>();
            inspRt.anchorMin = new Vector2(1f, 0f);
            inspRt.anchorMax = new Vector2(1f, 1f);
            inspRt.offsetMin = new Vector2(-446f, 18f);
            inspRt.offsetMax = new Vector2(-18f, -88f);

            inspTitleText = CreateLabel("InspTitle", inspRt, "Select a tech tile", 24, FontStyle.Bold, SfsTextPrimary,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -84f), new Vector2(-24f, -22f));

            inspStatusText = CreateLabel("InspStatus", inspRt, "", 16, FontStyle.Bold, new Color(0.45f, 0.78f, 0.98f, 1f),
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -118f), new Vector2(-24f, -88f));

            inspCostText = CreateLabel("InspCost", inspRt, "", 17, FontStyle.Bold, new Color(0.95f, 0.82f, 0.36f, 1f),
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -152f), new Vector2(-24f, -122f));

            CreateHairline(inspRt, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -166f), new Vector2(-24f, -165f), SfsBorderSubtle);

            CreateLabel("InspReqHeader", inspRt, "Prerequisites", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -196f), new Vector2(-24f, -174f));

            inspPrereqText = CreateLabel("InspPrereq", inspRt, "None", 15, FontStyle.Normal, SfsTextPrimary,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -258f), new Vector2(-24f, -198f));

            CreateLabel("InspPartsHeader", inspRt, "Unlocked Parts & Launch Cost", 14, FontStyle.Bold, SfsTextMuted,
                TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -286f), new Vector2(-24f, -264f));

            GameObject partsAreaGo = CreateRoundedBox("InspPartsBox", inspRt, SfsBorderSubtle, new Color(0.102f, 0.145f, 0.216f, 0.90f), 1f, true);
            RectTransform partsAreaRt = partsAreaGo.GetComponent<RectTransform>();
            partsAreaRt.anchorMin = new Vector2(0f, 0f);
            partsAreaRt.anchorMax = new Vector2(1f, 1f);
            partsAreaRt.offsetMin = new Vector2(22f, 84f);
            partsAreaRt.offsetMax = new Vector2(-22f, -292f);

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
            glg.cellSize = new Vector2(174f, 146f);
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

            inspPartsEmptyText = CreateLabel("InspPartsEmpty", scrollVpRt, "No parts in this tile", 15, FontStyle.Normal, SfsTextMuted,
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            inspPartsEmptyText.gameObject.SetActive(false);

            unlockBtn = CreateSfsButton("UnlockBtn", inspRt, "Research", SfsWhiteActive, SfsDarkText, 18,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 44f), new Vector2(380f, 48f));
            unlockBtn.onClick.AddListener(OnUnlockClicked);
            // Inner background image is first child ("Fill")
            unlockBtnBg = unlockBtn.transform.Find("Fill").GetComponent<Image>();
            unlockBtnText = unlockBtn.GetComponentInChildren<Text>();

            animator = canvasGo.AddComponent<UiAnimator>();
            animator.Configure(canvasGroup, backdropRt);
            canvasGo.AddComponent<ResearchEffects>();
            touchBlocker = canvasGo.AddComponent<TouchBlocker>();

            selectedCode = TreeInjector.RootCode;
            ResetView();
            RefreshAll();
            canvasGo.SetActive(false);
            isOpen = false;
        }

        private static void PopulateBlueprintGrid(RectTransform gridRt)
        {
            gridRt.sizeDelta = Vector2.zero;
            const float minX = -1600f, maxX = 5200f, minY = -3200f, maxY = 1600f, step = 180f;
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

        private static void PopulateTree(RectTransform linesRt, RectTransform nodesRt)
        {
            nodeViews.Clear();

            var positions = new Dictionary<string, Vector2>();
            TreeElement rootEl = null;
            TreeInjector.ElementByCode.TryGetValue(TreeInjector.RootCode, out rootEl);
            float rx = rootEl != null && rootEl.Anchor != null ? rootEl.Anchor.X : 0f;
            float ry = rootEl != null && rootEl.Anchor != null ? rootEl.Anchor.Y : 0f;

            // Left-to-right flowchart: progression tier advances rightward (+X), branches fan downward (-Y).
            foreach (var kv in TreeInjector.ElementByCode)
            {
                TreeElement el = kv.Value;
                float flowX = el.Anchor != null ? (ry - el.Anchor.Y) : 0f;
                float flowY = el.Anchor != null ? -(el.Anchor.X - rx) : 0f;
                Vector2 pos = new Vector2(flowX * FlowScaleX, flowY * FlowScaleY);
                positions[kv.Key] = pos;
                if (kv.Key == TreeInjector.RootCode) rootCanvasPos = pos;
            }

            foreach (var kv in TreeInjector.ElementByCode)
            {
                string code = kv.Key;
                TreeElement el = kv.Value;
                Vector2 childPos = positions[code];
                Vector2 childIn = new Vector2(childPos.x - NodeW * 0.5f, childPos.y);

                if (!string.IsNullOrEmpty(el.ParentNameId))
                {
                    Vector2 parentPos;
                    if (positions.TryGetValue(TreeInjector.CodeOf(el.ParentNameId), out parentPos))
                    {
                        Vector2 parentOut = new Vector2(parentPos.x + NodeW * 0.5f, parentPos.y);
                        CreateFlowchartConnector(linesRt, parentOut, childIn, new Color(0.35f, 0.65f, 0.88f, 0.58f), 2.5f, 0.50f);
                    }
                }

                if (el.AlsoRequires != null)
                {
                    foreach (string req in el.AlsoRequires)
                    {
                        Vector2 reqPos;
                        if (positions.TryGetValue(TreeInjector.CodeOf(req), out reqPos))
                        {
                            Vector2 reqOut = new Vector2(reqPos.x + NodeW * 0.5f, reqPos.y);
                            CreateFlowchartConnector(linesRt, reqOut, childIn, new Color(0.90f, 0.65f, 0.22f, 0.66f), 2.5f, 0.34f);
                        }
                    }
                }
            }

            foreach (var kv in TreeInjector.ElementByCode)
            {
                string code = kv.Key;
                TreeElement el = kv.Value;
                Vector2 pos = positions[code];

                GameObject cardGo = new GameObject("Node_" + code, typeof(RectTransform), typeof(Image), typeof(Button));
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
                string capturedCode = code;
                nodeBtn.onClick.AddListener(() =>
                {
                    if (suppressNodeClickAfterDrag)
                    {
                        suppressNodeClickAfterDrag = false;
                        return;
                    }
                    CareerAudio.PlayClick();
                    selectedCode = capturedCode;
                    RefreshAll();
                });

                var hover = cardGo.AddComponent<NodeHoverHandler>();
                hover.Code = capturedCode;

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

                Text titleTxt = CreateLabel("Title", innerRt, el.NameId, 16, FontStyle.Bold, SfsTextPrimary,
                    TextAnchor.UpperLeft, new Vector2(0f, 0.44f), new Vector2(1f, 1f), new Vector2(15f, 0f), new Vector2(-8f, -7f));

                int partCount = el.Parts != null ? el.Parts.Count : 0;
                string costStr = code == TreeInjector.RootCode ? "Free" : (el.ScienceCost.ToString("0") + " Sci");
                Text metaTxt = CreateLabel("Meta", innerRt, partCount + " parts   |   " + costStr, 13, FontStyle.Normal, SfsTextMuted,
                    TextAnchor.LowerLeft, new Vector2(0f, 0f), new Vector2(1f, 0.46f), new Vector2(15f, 7f), new Vector2(-8f, 0f));

                nodeViews[code] = new NodeView
                {
                    Code = code,
                    Element = el,
                    Rect = cardRt,
                    Border = borderImg,
                    Background = innerImg,
                    Accent = accentGo.GetComponent<Image>(),
                    Title = titleTxt,
                    Meta = metaTxt,
                };
            }
        }

        private static bool ArePrerequisitesMet(TreeElement el)
        {
            if (el == null) return false;
            if (!string.IsNullOrEmpty(el.ParentNameId))
            {
                if (!TreeInjector.IsPackUnlocked(TreeInjector.CodeOf(el.ParentNameId)))
                    return false;
            }
            if (el.AlsoRequires != null)
            {
                foreach (string req in el.AlsoRequires)
                {
                    if (!TreeInjector.IsPackUnlocked(TreeInjector.CodeOf(req)))
                        return false;
                }
            }
            return true;
        }

        private static void OnUnlockClicked()
        {
            if (string.IsNullOrEmpty(selectedCode))
            {
                CareerAudio.PlayDeny();
                return;
            }
            TreeElement el;
            if (!TreeInjector.ElementByCode.TryGetValue(selectedCode, out el)) return;

            if (TreeInjector.IsPackUnlocked(selectedCode))
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log("Already unlocked.");
                return;
            }
            if (!ArePrerequisitesMet(el))
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log("Unlock prerequisites first.");
                return;
            }

            double cost = el.ScienceCost;
            if (CareerState.main == null) return;

            if (cost <= 0)
            {
                UnlockAndSave(selectedCode, el.NameId);
            }
            else if (!ScienceSystem.TrySpendScience(cost, () => UnlockAndSave(selectedCode, el.NameId)))
            {
                CareerAudio.PlayDeny();
                double have = ScienceSystem.GetScience();
                MsgDrawer.main.Log("Need " + (cost - have).ToString("0") + " more Science! Return experiments to Earth.");
            }
        }

        private static void UnlockAndSave(string code, string displayName)
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();

            try { CareerState.main.UnlockUpgrade(code); } catch { }
            if (!CareerState.main.state.unlocked_Upgrades.Contains(code))
                CareerState.main.state.unlocked_Upgrades.Add(code);

            TreeInjector.EnsureBuilt();
            TreeInjector.InstallPacks();
            CareerSafe.SaveCareerPersistentState("TechUnlock:" + code, recordSnapshot: true, markHubOrBuildAuthoritative: true);

            if (HubManager.main != null)
            {
                try { HubManager.main.UpdateCareerProgressText(); } catch { }
            }

            CareerAudio.PlaySuccess();
            MsgDrawer.main.Log("Researched: " + displayName);
            RefreshAll();
            HubButton.Refresh();

            NodeView nv;
            if (animator != null && nodeViews.TryGetValue(code, out nv))
                animator.PlayPulse(nv.Rect, 1.12f, 0.26f);
        }

        public static void RefreshAll()
        {
            if (headerScienceText != null)
                headerScienceText.text = "Science: " + ScienceSystem.GetScience().ToString("0");

            if (headerFundsText != null && CareerState.main != null && CareerState.main.state != null)
                headerFundsText.text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

            if (headerProgressText != null)
            {
                int unlocked = TreeInjector.ElementByCode.Keys.Count(TreeInjector.IsPackUnlocked);
                headerProgressText.text = "Unlocked: " + unlocked + " / " + TreeInjector.ElementByCode.Count;
            }

            double sciHave = ScienceSystem.GetScience();
            foreach (var kv in nodeViews)
            {
                NodeView nv = kv.Value;
                bool owned = TreeInjector.IsPackUnlocked(nv.Code);
                bool ready = !owned && ArePrerequisitesMet(nv.Element);
                bool affordableReady = ready && sciHave + 0.001 >= nv.Element.ScienceCost;
                bool selected = nv.Code == selectedCode;
                bool hovered = nv.Code == hoveredCode;
                nv.AffordableReady = affordableReady;

                if (owned)
                {
                    nv.Background.color = hovered ? new Color(0.165f, 0.335f, 0.325f, 1f) : new Color(0.135f, 0.290f, 0.285f, 1f);
                    nv.Accent.color = new Color(0.38f, 0.84f, 0.68f, 1f);
                }
                else if (affordableReady)
                {
                    nv.Background.color = hovered ? new Color(0.205f, 0.340f, 0.500f, 1f) : new Color(0.165f, 0.285f, 0.435f, 1f);
                    nv.Accent.color = new Color(0.45f, 0.82f, 1.00f, 1f);
                }
                else if (ready)
                {
                    nv.Background.color = hovered ? new Color(0.190f, 0.290f, 0.430f, 1f) : new Color(0.155f, 0.245f, 0.370f, 1f);
                    nv.Accent.color = new Color(0.95f, 0.76f, 0.38f, 1f);
                }
                else
                {
                    nv.Background.color = hovered ? new Color(0.165f, 0.230f, 0.330f, 1f) : new Color(0.130f, 0.185f, 0.270f, 1f);
                    nv.Accent.color = new Color(0.38f, 0.48f, 0.62f, 1f);
                }

                nv.Border.color = selected
                    ? SfsWhiteActive
                    : (owned
                        ? new Color(0.34f, 0.74f, 0.60f, 0.88f)
                        : (affordableReady
                            ? new Color(0.48f, 0.80f, 1.00f, 0.90f)
                            : (ready ? new Color(0.86f, 0.68f, 0.34f, 0.72f) : SfsBorderSubtle)));
            }

            RefreshInspector();
        }

        private static void RefreshInspector()
        {
            if (inspTitleText == null || string.IsNullOrEmpty(selectedCode)) return;
            TreeElement el;
            if (!TreeInjector.ElementByCode.TryGetValue(selectedCode, out el)) return;

            bool owned = TreeInjector.IsPackUnlocked(selectedCode);
            bool ready = !owned && ArePrerequisitesMet(el);
            double sciHave = ScienceSystem.GetScience();
            bool canAfford = owned || sciHave + 0.001 >= el.ScienceCost;

            inspTitleText.text = el.NameId;
            if (owned)
            {
                inspStatusText.text = "Unlocked";
                inspStatusText.color = new Color(0.42f, 0.82f, 0.66f, 1f);
            }
            else if (ready)
            {
                inspStatusText.text = canAfford ? "Ready to Research" : "Insufficient Science";
                inspStatusText.color = canAfford ? new Color(0.48f, 0.78f, 0.98f, 1f) : new Color(0.95f, 0.74f, 0.32f, 1f);
            }
            else
            {
                inspStatusText.text = "Locked (Missing Prerequisites)";
                inspStatusText.color = SfsTextMuted;
            }

            inspCostText.text = selectedCode == TreeInjector.RootCode
                ? "Cost: Free"
                : ("Science Cost: " + el.ScienceCost.ToString("0") + " Sci");

            var reqs = new List<string>();
            if (!string.IsNullOrEmpty(el.ParentNameId))
            {
                bool ok = TreeInjector.IsPackUnlocked(TreeInjector.CodeOf(el.ParentNameId));
                reqs.Add((ok ? "[Unlocked] " : "[Locked] ") + el.ParentNameId);
            }
            if (el.AlsoRequires != null)
            {
                foreach (string r in el.AlsoRequires)
                {
                    bool ok = TreeInjector.IsPackUnlocked(TreeInjector.CodeOf(r));
                    reqs.Add((ok ? "[Unlocked] " : "[Locked] ") + r);
                }
            }
            inspPrereqText.text = reqs.Count > 0 ? string.Join("\n", reqs) : "None (Starting Node)";

            RefreshInspectorPartCards(el);

            if (unlockBtn != null)
            {
                if (owned)
                {
                    unlockBtnBg.color = new Color(0.14f, 0.24f, 0.23f, 1f);
                    unlockBtnText.color = SfsTextMuted;
                    unlockBtnText.text = "Already Unlocked";
                }
                else if (ready && canAfford)
                {
                    unlockBtnBg.color = SfsWhiteActive;
                    unlockBtnText.color = SfsDarkText;
                    unlockBtnText.text = "Research (" + el.ScienceCost.ToString("0") + " Sci)";
                }
                else if (ready)
                {
                    unlockBtnBg.color = SfsBtnDark;
                    unlockBtnText.color = new Color(0.95f, 0.74f, 0.32f, 1f);
                    unlockBtnText.text = "Need " + (el.ScienceCost - sciHave).ToString("0") + " More Sci";
                }
                else
                {
                    unlockBtnBg.color = SfsBtnDark;
                    unlockBtnText.color = SfsTextMuted;
                    unlockBtnText.text = "Prerequisites Locked";
                }
            }
        }

        private static void RefreshInspectorPartCards(TreeElement el)
        {
            if (inspPartsGridRt == null) return;

            for (int i = inspPartsGridRt.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(inspPartsGridRt.GetChild(i).gameObject);

            bool hasParts = el != null && el.Parts != null && el.Parts.Count > 0;
            if (inspPartsEmptyText != null)
                inspPartsEmptyText.gameObject.SetActive(!hasParts);

            if (!hasParts) return;

            foreach (TreePart p in el.Parts)
            {
                GameObject card = CreateRoundedBox("PartCard_" + (p.Id ?? ""), inspPartsGridRt, SfsBtnBorder, SfsBtnDark, 1.25f, false);
                RectTransform cardRt = card.GetComponent<RectTransform>();

                // Part preview PNG thumbnail in upper area
                var vr = TreeInjector.GetPreviewVariant(p.Id);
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
                    imgRt.sizeDelta = new Vector2(84f, 84f);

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

                string displayName = string.IsNullOrEmpty(p.Name) ? p.Id : p.Name;
                CreateLabel("PartName", cardRt, displayName, 12, FontStyle.Bold, SfsTextPrimary,
                    TextAnchor.MiddleCenter, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(6f, 22f), new Vector2(-6f, 52f));

                string priceStr = p.CostK > 0 ? CareerEconomy.FormatFunds(p.CostK) : "Free";
                CreateLabel("PartCost", cardRt, priceStr, 12, FontStyle.Bold, new Color(0.48f, 0.88f, 0.68f, 1f),
                    TextAnchor.MiddleCenter, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(6f, 4f), new Vector2(-6f, 22f));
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
            SetZoom(0.68f);
            if (contentRt != null)
                contentRt.anchoredPosition = new Vector2(-rootCanvasPos.x * zoom - 480f, -rootCanvasPos.y * zoom + 240f);
        }

        private static void SmoothResetView()
        {
            glideTargetZoom = 0.68f;
            glideTargetPos = new Vector2(-rootCanvasPos.x * glideTargetZoom - 480f, -rootCanvasPos.y * glideTargetZoom + 240f);
            glidingCamera = true;
        }

        private static void JumpToNextReadyNode()
        {
            double sciHave = ScienceSystem.GetScience();
            NodeView bestAffordable = null;
            NodeView bestReady = null;

            foreach (var kv in nodeViews)
            {
                NodeView nv = kv.Value;
                if (TreeInjector.IsPackUnlocked(nv.Code)) continue;
                if (!ArePrerequisitesMet(nv.Element)) continue;

                if (bestReady == null || nv.Element.ScienceCost < bestReady.Element.ScienceCost)
                    bestReady = nv;

                if (sciHave + 0.001 >= nv.Element.ScienceCost)
                {
                    if (bestAffordable == null || nv.Element.ScienceCost < bestAffordable.Element.ScienceCost)
                        bestAffordable = nv;
                }
            }

            NodeView target = bestAffordable ?? bestReady;
            if (target == null)
            {
                CareerAudio.PlayDeny();
                MsgDrawer.main.Log("All tech tree tiles are unlocked!");
                return;
            }

            CareerAudio.PlayClick();
            selectedCode = target.Code;
            RefreshAll();

            glideTargetZoom = Mathf.Max(zoom, 0.82f);
            glideTargetPos = -target.Rect.anchoredPosition * glideTargetZoom;
            glidingCamera = true;
        }

        private static void CreateFlowchartConnector(Transform parent, Vector2 start, Vector2 end, Color color, float thickness, float trunkRatio)
        {
            if (end.x <= start.x + 12f)
            {
                CreateLine(parent, start, end, color, thickness);
                return;
            }

            if (Mathf.Abs(start.y - end.y) < 1f)
            {
                CreateOrthogonalSegment(parent, start, end, color, thickness);
            }
            else
            {
                float midX = Mathf.Lerp(start.x, end.x, trunkRatio);
                Vector2 elbow1 = new Vector2(midX, start.y);
                Vector2 elbow2 = new Vector2(midX, end.y);
                CreateOrthogonalSegment(parent, start, elbow1, color, thickness);
                CreateOrthogonalSegment(parent, elbow1, elbow2, color, thickness);
                CreateOrthogonalSegment(parent, elbow2, end, color, thickness);
            }

            // Crisp terminal tick/node marker where the connector enters the child's left edge
            GameObject cap = new GameObject("ConnectorCap", typeof(RectTransform), typeof(Image));
            cap.transform.SetParent(parent, false);
            Image capImg = cap.GetComponent<Image>();
            capImg.color = new Color(color.r, color.g, color.b, Mathf.Clamp01(color.a + 0.28f));
            capImg.raycastTarget = false;
            RectTransform capRt = cap.GetComponent<RectTransform>();
            capRt.sizeDelta = new Vector2(6f, 8f);
            capRt.anchoredPosition = new Vector2(end.x - 3f, end.y);
        }

        private static void CreateOrthogonalSegment(Transform parent, Vector2 a, Vector2 b, Color color, float thickness)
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
        }

        private static void CreateLine(Transform parent, Vector2 a, Vector2 b, Color color, float thickness)
        {
            GameObject go = new GameObject("Line", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;

            RectTransform rt = go.GetComponent<RectTransform>();
            Vector2 dir = b - a;
            rt.sizeDelta = new Vector2(dir.magnitude, thickness);
            rt.anchoredPosition = (a + b) * 0.5f;
            rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg);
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
                suppressNodeClickAfterDrag = false;
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (!IsOpen || contentRt == null) return;
                glidingCamera = false;
                totalDrag += eventData.delta.magnitude;
                if (totalDrag > 6f)
                    suppressNodeClickAfterDrag = true;

                float sf = canvas != null && canvas.scaleFactor > 0.01f ? canvas.scaleFactor : 1f;
                contentRt.anchoredPosition += eventData.delta / sf;
            }

            public void OnEndDrag(PointerEventData eventData)
            {
                if (totalDrag <= 6f)
                    suppressNodeClickAfterDrag = false;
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
            public string Code;

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (!IsOpen) return;
                hoveredCode = Code;
                RefreshAll();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                if (hoveredCode == Code)
                {
                    hoveredCode = null;
                    if (IsOpen) RefreshAll();
                }
            }
        }

        private class ResearchEffects : MonoBehaviour
        {
            private void Update()
            {
                if (!IsOpen) return;

                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

                // Smooth camera glide for Center / Next Ready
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

                // Gentle breathing glow on unselected affordable-ready research nodes
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.2f);
                foreach (var kv in nodeViews)
                {
                    NodeView nv = kv.Value;
                    if (!nv.AffordableReady || nv.Code == selectedCode || nv.Border == null) continue;
                    nv.Border.color = Color.Lerp(
                        new Color(0.42f, 0.74f, 0.96f, 0.75f),
                        new Color(0.75f, 0.93f, 1.00f, 1.00f),
                        pulse);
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
