using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS.Translations;
using SFS.UI;
using SFS.WorldBase;
using UnityEngine;
using UnityEngine.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// Adds a visible "Career" option to Create World ("mode": {"mode": 1, "allowQuicksaves": true}),
    /// locks difficulty to Realistic, disables Custom Solar Systems (greying out the Solar System button
    /// and forcing Default Solar System), turns cheats off, and keeps quicksaves and reverts enabled.
    /// </summary>
    internal static class WorldCreationPatches
    {
        private const BindingFlags AllFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const string CareerButtonName = "Career Mode Button";

        private static bool careerSelectedOverride;
        private static bool laidOut;
        private static bool defaultSolarCaptured;
        private static string defaultSolarFieldValue = "";
        private static string defaultSolarButtonText = "Solar System (Default)";

        private static int FindRealisticIndex()
        {
            var diffs = (List<Difficulty>)AccessTools.Field(typeof(CreateWorldMenu), "DifficultyIndices").GetValue(null);
            if (diffs == null) return 2;
            for (int i = 0; i < diffs.Count; i++)
            {
                if (diffs[i] != null && diffs[i].difficulty == Difficulty.DifficultyType.Realistic)
                    return i;
            }
            return diffs.Count > 0 ? diffs.Count - 1 : 0;
        }

        private static bool IsCareerSelected(CreateWorldMenu menu)
        {
            if (careerSelectedOverride) return true;
            if (menu == null || menu.modeGroup == null) return false;
            var modes = (List<WorldMode.Mode>)AccessTools.Field(typeof(CreateWorldMenu), "ModeIndices").GetValue(null);
            int idx = menu.modeGroup.SelectedIndex;
            return modes != null && idx >= 0 && idx < modes.Count && modes[idx] == WorldMode.Mode.Career;
        }

        private static SFS.UI.Button FindSolarSystemButton(CreateWorldMenu menu)
        {
            if (menu == null) return null;

            foreach (FieldInfo f in typeof(CreateWorldMenu).GetFields(AllFlags))
            {
                if (!typeof(SFS.UI.Button).IsAssignableFrom(f.FieldType)) continue;
                if (f.Name.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    f.Name.IndexOf("system", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    f.Name.IndexOf("planet", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    SFS.UI.Button btn = f.GetValue(menu) as SFS.UI.Button;
                    if (btn != null) return btn;
                }
            }

            foreach (PropertyInfo p in typeof(CreateWorldMenu).GetProperties(AllFlags))
            {
                if (!typeof(SFS.UI.Button).IsAssignableFrom(p.PropertyType)) continue;
                if (p.Name.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.Name.IndexOf("system", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.Name.IndexOf("planet", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try
                    {
                        SFS.UI.Button btn = p.GetValue(menu, null) as SFS.UI.Button;
                        if (btn != null) return btn;
                    }
                    catch { }
                }
            }

            var excluded = new HashSet<SFS.UI.Button>();
            if (menu.modeGroup != null && menu.modeGroup.buttons != null)
                foreach (var b in menu.modeGroup.buttons) if (b != null) excluded.Add(b);
            if (menu.difficultyGroup != null && menu.difficultyGroup.buttons != null)
                foreach (var b in menu.difficultyGroup.buttons) if (b != null) excluded.Add(b);

            foreach (SFS.UI.Button btn in menu.GetComponentsInChildren<SFS.UI.Button>(true))
            {
                if (btn == null || excluded.Contains(btn)) continue;

                string bName = btn.gameObject.name ?? "";
                if (bName.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    bName.IndexOf("system", StringComparison.OrdinalIgnoreCase) >= 0)
                    return btn;

                foreach (TextAdapter ta in btn.GetComponentsInChildren<TextAdapter>(true))
                {
                    if (ta != null && !string.IsNullOrEmpty(ta.Text) &&
                        ta.Text.IndexOf("Solar System", StringComparison.OrdinalIgnoreCase) >= 0)
                        return btn;
                }

                if (btn.transform.parent != null)
                {
                    foreach (TextAdapter ta in btn.transform.parent.GetComponentsInChildren<TextAdapter>(true))
                    {
                        if (ta != null && !string.IsNullOrEmpty(ta.Text) &&
                            ta.Text.IndexOf("Solar System", StringComparison.OrdinalIgnoreCase) >= 0)
                            return btn;
                    }
                }
            }

            return null;
        }

        private static bool IsSolarSystemStringMember(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.IndexOf("world", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return name.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("system", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("planetPack", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void CaptureDefaultSolarState(CreateWorldMenu menu)
        {
            if (menu == null) return;

            SFS.UI.Button solarBtn = FindSolarSystemButton(menu);
            string currentBtnText = null;
            if (solarBtn != null)
            {
                TextAdapter ta = solarBtn.GetComponentInChildren<TextAdapter>(true);
                if (ta != null && !string.IsNullOrEmpty(ta.Text))
                    currentBtnText = ta.Text;
            }

            bool looksDefault = string.IsNullOrEmpty(currentBtnText) ||
                                currentBtnText.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0;

            if (!defaultSolarCaptured || looksDefault)
            {
                if (!string.IsNullOrEmpty(currentBtnText) && looksDefault)
                    defaultSolarButtonText = currentBtnText;

                foreach (FieldInfo f in typeof(CreateWorldMenu).GetFields(AllFlags))
                {
                    if (f.FieldType == typeof(string) && IsSolarSystemStringMember(f.Name))
                    {
                        string val = f.GetValue(menu) as string;
                        if (!defaultSolarCaptured || looksDefault)
                            defaultSolarFieldValue = val ?? "";
                        break;
                    }
                }
                defaultSolarCaptured = true;
            }
        }

        private static void ResetSolarSystemToDefault(CreateWorldMenu menu)
        {
            if (menu == null) return;

            foreach (FieldInfo f in typeof(CreateWorldMenu).GetFields(AllFlags))
            {
                if (f.FieldType == typeof(string) && IsSolarSystemStringMember(f.Name))
                {
                    try { f.SetValue(menu, defaultSolarFieldValue); }
                    catch { }
                }
            }

            foreach (PropertyInfo p in typeof(CreateWorldMenu).GetProperties(AllFlags))
            {
                if (p.PropertyType == typeof(string) && p.CanWrite && IsSolarSystemStringMember(p.Name))
                {
                    try { p.SetValue(menu, defaultSolarFieldValue, null); }
                    catch { }
                }
            }

            SFS.UI.Button solarBtn = FindSolarSystemButton(menu);
            if (solarBtn != null)
            {
                foreach (TextAdapter ta in solarBtn.GetComponentsInChildren<TextAdapter>(true))
                {
                    if (ta != null)
                        ta.Text = defaultSolarButtonText ?? "Solar System (Default)";
                }
            }
        }

        private static void ApplySolarSystemLock(CreateWorldMenu menu, bool careerSelected)
        {
            if (menu == null) return;
            CaptureDefaultSolarState(menu);

            SFS.UI.Button solarBtn = FindSolarSystemButton(menu);
            if (careerSelected)
            {
                ResetSolarSystemToDefault(menu);
                if (solarBtn != null)
                    solarBtn.SetEnabled(false);
            }
            else
            {
                if (solarBtn != null)
                    solarBtn.SetEnabled(true);
            }
        }

        private static void ApplyDifficultyLock(CreateWorldMenu menu, bool careerSelected)
        {
            if (menu == null) return;

            ApplySolarSystemLock(menu, careerSelected);

            if (menu.difficultyGroup == null || menu.difficultyGroup.buttons == null) return;
            int realisticIdx = FindRealisticIndex();

            if (careerSelected)
            {
                if (menu.difficultyGroup.SelectedIndex != realisticIdx)
                    menu.difficultyGroup.SetSelectedIndex(realisticIdx);

                for (int i = 0; i < menu.difficultyGroup.buttons.Count; i++)
                {
                    SFS.UI.Button btn = menu.difficultyGroup.buttons[i];
                    if (btn != null) btn.SetEnabled(i == realisticIdx);
                }

                // Quicksaves & reverts always stay enabled in Career; hide Challenge's optional toggle.
                if (menu.togglesHolder != null) menu.togglesHolder.SetActive(false);
                menu.OnDifficultyCycle();
            }
            else
            {
                for (int i = 0; i < menu.difficultyGroup.buttons.Count; i++)
                {
                    SFS.UI.Button btn = menu.difficultyGroup.buttons[i];
                    if (btn != null) btn.SetEnabled(true);
                }
            }
        }

        private static void TrySetButtonSelected(SFS.UI.Button btn, bool selected)
        {
            if (btn == null) return;
            try
            {
                var m = AccessTools.Method(btn.GetType(), "SetSelected", new[] { typeof(bool) })
                     ?? AccessTools.Method(typeof(SFS.UI.Button), "SetSelected", new[] { typeof(bool) });
                if (m != null)
                {
                    m.Invoke(btn, new object[] { selected });
                    return;
                }
                var p = AccessTools.Property(btn.GetType(), "Selected") ?? AccessTools.Property(typeof(SFS.UI.Button), "Selected");
                if (p != null && p.CanWrite)
                    p.SetValue(btn, selected, null);
            }
            catch { }
        }

        private static void ForceSelectIndex(ButtonGroup group, int index)
        {
            if (group == null || group.buttons == null || index < 0 || index >= group.buttons.Count) return;
            group.SetSelectedIndex(index);

            if (group.SelectedIndex != index)
            {
                try
                {
                    var prop = AccessTools.Property(typeof(ButtonGroup), "SelectedIndex");
                    if (prop != null && prop.CanWrite) prop.SetValue(group, index, null);
                    var fld = AccessTools.Field(typeof(ButtonGroup), "selectedIndex")
                           ?? AccessTools.Field(typeof(ButtonGroup), "<SelectedIndex>k__BackingField");
                    if (fld != null) fld.SetValue(group, index);
                }
                catch { }
            }

            for (int i = 0; i < group.buttons.Count; i++)
                TrySetButtonSelected(group.buttons[i], i == index);
        }

        private static void EnsureCareerButton(CreateWorldMenu menu)
        {
            ButtonGroup group = menu.modeGroup;
            if (group == null || group.buttons == null || group.buttons.Count < 2) return;

            List<WorldMode.Mode> modes = (List<WorldMode.Mode>)AccessTools.Field(typeof(CreateWorldMenu), "ModeIndices").GetValue(null);

            SFS.UI.Button existing = null;
            foreach (SFS.UI.Button b in group.buttons)
            {
                if (b != null && b.gameObject.name == CareerButtonName)
                {
                    existing = b;
                    break;
                }
            }

            if (existing == null)
            {
                SFS.UI.Button template = group.buttons[group.buttons.Count - 1];
                existing = UnityEngine.Object.Instantiate(template, template.transform.parent);
                existing.gameObject.name = CareerButtonName;

                foreach (TranslationSelector ts in existing.GetComponentsInChildren<TranslationSelector>(true))
                    UnityEngine.Object.DestroyImmediate(ts);

                for (int bi = 0; bi < group.buttons.Count; bi++)
                {
                    SFS.UI.Button nonCareer = group.buttons[bi];
                    int nonCareerIdx = bi;
                    if (nonCareer != null)
                    {
                        nonCareer.onClick += (Action)delegate
                        {
                            careerSelectedOverride = false;
                            ForceSelectIndex(group, nonCareerIdx);
                            menu.OnModeCycle();
                            ApplyDifficultyLock(menu, false);
                        };
                    }
                }

                existing.gameObject.SetActive(true);
                existing.SetEnabled(true);
                group.buttons.Add(existing);
                int index = group.buttons.Count - 1;

                if (modes != null)
                {
                    while (modes.Count <= index)
                        modes.Add(WorldMode.Mode.Career);
                    modes[index] = WorldMode.Mode.Career;
                }

                existing.onClick += (Action)delegate
                {
                    careerSelectedOverride = true;
                    ForceSelectIndex(group, index);
                    menu.OnModeCycle();
                    careerSelectedOverride = true;
                    ForceSelectIndex(group, index);
                    ApplyDifficultyLock(menu, true);
                    CareerLog.Info("Selected Career Mode in CreateWorldMenu (index=" + index + ").");
                };
                CareerLog.Info("Added Career button to Create World menu (index " + index + ").");
            }
            else if (modes != null)
            {
                int index = group.buttons.IndexOf(existing);
                if (index >= 0)
                {
                    while (modes.Count <= index)
                        modes.Add(WorldMode.Mode.Career);
                    modes[index] = WorldMode.Mode.Career;
                }
            }

            existing.gameObject.SetActive(true);
            existing.SetEnabled(true);
            foreach (TextAdapter ta in existing.GetComponentsInChildren<TextAdapter>(true))
                ta.Text = "Career";
        }

        private static void ReflowModeButtons(CreateWorldMenu menu)
        {
            ButtonGroup group = menu.modeGroup;
            if (group == null || group.buttons == null || group.buttons.Count < 3) return;

            RectTransform parentRt = group.buttons[0].transform.parent as RectTransform;
            if (parentRt == null) return;

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);

            RectTransform rt0 = group.buttons[0].transform as RectTransform;
            RectTransform rt1 = group.buttons[1].transform as RectTransform;
            RectTransform rt2 = group.buttons[2].transform as RectTransform;
            if (rt0 == null || rt1 == null || rt2 == null) return;

            HorizontalLayoutGroup hlg = parentRt.GetComponent<HorizontalLayoutGroup>();
            GridLayoutGroup glg = parentRt.GetComponent<GridLayoutGroup>();

            if (hlg != null)
            {
                float avail = parentRt.rect.width - hlg.padding.left - hlg.padding.right - hlg.spacing * 2f;
                if (avail > 60f && !hlg.childControlWidth)
                {
                    float targetW = Mathf.Floor(avail / 3f);
                    foreach (SFS.UI.Button b in group.buttons)
                    {
                        RectTransform brt = b.transform as RectTransform;
                        if (brt != null && brt.rect.width > targetW)
                            brt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, targetW);
                    }
                }
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            }
            else if (glg != null)
            {
                if (glg.constraint == GridLayoutGroup.Constraint.FixedColumnCount && glg.constraintCount < 3)
                    glg.constraintCount = 3;
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            }
            else if (!laidOut)
            {
                laidOut = true;
                float w0 = rt0.rect.width > 1f ? rt0.rect.width : rt0.sizeDelta.x;
                float w1 = rt1.rect.width > 1f ? rt1.rect.width : rt1.sizeDelta.x;

                bool sameRow = Mathf.Abs(rt0.anchoredPosition.y - rt1.anchoredPosition.y) < 10f;
                if (sameRow && w0 > 1f && w1 > 1f)
                {
                    float minX = Mathf.Min(rt0.anchoredPosition.x - w0 * 0.5f, rt1.anchoredPosition.x - w1 * 0.5f);
                    float maxX = Mathf.Max(rt0.anchoredPosition.x + w0 * 0.5f, rt1.anchoredPosition.x + w1 * 0.5f);
                    float span = Mathf.Max(maxX - minX, parentRt.rect.width > 10f ? parentRt.rect.width : 300f);
                    float gap = 10f;
                    float btnW = Mathf.Floor((span - gap * 2f) / 3f);
                    float y = rt0.anchoredPosition.y;

                    RectTransform[] rts = { rt0, rt1, rt2 };
                    for (int i = 0; i < 3; i++)
                    {
                        rts[i].localScale = Vector3.one;
                        rts[i].SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, btnW);
                        rts[i].anchoredPosition = new Vector2(minX + btnW * 0.5f + i * (btnW + gap), y);
                    }
                }
                else
                {
                    float h = rt0.rect.height > 1f ? rt0.rect.height : Mathf.Max(40f, rt0.sizeDelta.y);
                    float dy = rt1.anchoredPosition.y - rt0.anchoredPosition.y;
                    if (Mathf.Abs(dy) < 1f) dy = -(h + 8f);
                    rt2.localScale = Vector3.one;
                    rt2.sizeDelta = rt1.sizeDelta;
                    rt2.anchoredPosition = rt1.anchoredPosition + new Vector2(0f, dy);
                }
            }
        }

        [HarmonyPatch(typeof(CreateWorldMenu), "Start")]
        private static class AddCareerModeButton
        {
            [HarmonyPrefix]
            private static void Prefix(CreateWorldMenu __instance)
            {
                try
                {
                    if (__instance == null || __instance.modeGroup == null || __instance.modeGroup.buttons == null) return;
                    var modes = AccessTools.Field(typeof(CreateWorldMenu), "ModeIndices")?.GetValue(null) as List<WorldMode.Mode>;
                    if (modes == null) return;

                    // ModeIndices is static: when Home_PC reloads after exiting Build/World/Hub,
                    // the fresh CreateWorldMenu only has its vanilla buttons until our Postfix clones Career again.
                    int vanillaCount = __instance.modeGroup.buttons.Count;
                    while (modes.Count > vanillaCount && modes[modes.Count - 1] == WorldMode.Mode.Career)
                        modes.RemoveAt(modes.Count - 1);
                }
                catch (Exception e) { CareerLog.Warn("CreateWorldMenu.Start prefix warning: " + e.Message); }
            }

            [HarmonyPostfix]
            private static void Postfix(CreateWorldMenu __instance)
            {
                try
                {
                    laidOut = false;
                    careerSelectedOverride = false;
                    CaptureDefaultSolarState(__instance);
                    EnsureCareerButton(__instance);
                }
                catch (Exception e) { CareerLog.Error("Could not add Career button in Start: " + e); }
            }
        }

        [HarmonyPatch(typeof(CreateWorldMenu), "Open")]
        private static class ReflowOnOpen
        {
            [HarmonyPostfix]
            private static void Postfix(CreateWorldMenu __instance)
            {
                try
                {
                    careerSelectedOverride = false;
                    CaptureDefaultSolarState(__instance);
                    EnsureCareerButton(__instance);
                    ReflowModeButtons(__instance);
                    ApplyDifficultyLock(__instance, IsCareerSelected(__instance));
                }
                catch (Exception e) { CareerLog.Error("CreateWorldMenu.Open Career patch failed: " + e); }
            }
        }

        [HarmonyPatch(typeof(CreateWorldMenu), "OnModeCycle")]
        private static class LockCareerToRealistic
        {
            [HarmonyPostfix]
            private static void Postfix(CreateWorldMenu __instance)
            {
                try
                {
                    if (__instance != null && __instance.modeGroup != null)
                    {
                        var modes = (List<WorldMode.Mode>)AccessTools.Field(typeof(CreateWorldMenu), "ModeIndices").GetValue(null);
                        int idx = __instance.modeGroup.SelectedIndex;
                        if (modes != null && idx >= 0 && idx < modes.Count && modes[idx] == WorldMode.Mode.Career)
                            careerSelectedOverride = true;
                    }
                    ApplyDifficultyLock(__instance, IsCareerSelected(__instance));
                }
                catch (Exception e) { CareerLog.Warn("OnModeCycle patch warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(CreateWorldMenu), "OnDifficultyCycle")]
        private static class KeepRealisticWhileCareer
        {
            [HarmonyPrefix]
            private static void Prefix(CreateWorldMenu __instance)
            {
                try
                {
                    if (!IsCareerSelected(__instance)) return;
                    int realisticIdx = FindRealisticIndex();
                    if (__instance.difficultyGroup != null && __instance.difficultyGroup.SelectedIndex != realisticIdx)
                        __instance.difficultyGroup.SetSelectedIndex(realisticIdx);
                }
                catch (Exception e) { CareerLog.Warn("OnDifficultyCycle patch warning: " + e.Message); }
            }
        }

        [HarmonyPatch]
        private static class BlockCustomSolarSystemInCareer
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(CreateWorldMenu)))
                {
                    if (m.Name != nameof(CreateWorldMenu.CreateWorld) &&
                        (m.Name.IndexOf("Solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         m.Name.IndexOf("System", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        yield return m;
                    }
                }
            }

            [HarmonyPrefix]
            private static bool Prefix(CreateWorldMenu __instance)
            {
                try
                {
                    if (!IsCareerSelected(__instance)) return true;
                    CareerAudio.PlayDeny();
                    if (MsgDrawer.main != null)
                        MsgDrawer.main.Log("Career Mode only supports the Default Solar System.");
                    ApplySolarSystemLock(__instance, true);
                    return false;
                }
                catch (Exception e)
                {
                    CareerLog.Warn("BlockCustomSolarSystemInCareer warning: " + e.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch]
        private static class EnforceCareerWorldSettings
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var m in AccessTools.GetDeclaredMethods(typeof(CreateWorldMenu)))
                {
                    if (m.Name == nameof(CreateWorldMenu.CreateWorld))
                        yield return m;
                }
            }

            [HarmonyPrefix]
            private static void Prefix(CreateWorldMenu __instance, System.Reflection.MethodBase __originalMethod, object[] __args)
            {
                try
                {
                    bool career = careerSelectedOverride || IsCareerSelected(__instance);

                    if (__args != null && __args.Length > 0)
                    {
                        var ps = __originalMethod.GetParameters();
                        for (int i = 0; i < __args.Length; i++)
                        {
                            if (__args[i] is WorldMode wm)
                            {
                                if (career) wm.mode = WorldMode.Mode.Career;
                                if (wm.mode == WorldMode.Mode.Career)
                                {
                                    career = true;
                                    wm.allowQuicksaves = true;
                                }
                            }
                        }

                        if (!career) return;

                        ResetSolarSystemToDefault(__instance);

                        for (int i = 0; i < __args.Length; i++)
                        {
                            if (__args[i] is Difficulty)
                                __args[i] = Difficulty.Realistic;
                            else if (i < ps.Length && ps[i].Name.IndexOf("quicksave", StringComparison.OrdinalIgnoreCase) >= 0 && __args[i] is bool)
                                __args[i] = true;
                            else if (i < ps.Length && IsSolarSystemStringMember(ps[i].Name) && __args[i] is string)
                                __args[i] = defaultSolarFieldValue;
                        }
                        CareerLog.Info("Creating Career world: difficulty=Realistic, solarSystem=Default, allowQuicksaves=true, cheats=off.");
                    }
                    else if (career && __instance != null)
                    {
                        ResetSolarSystemToDefault(__instance);

                        if (__instance.modeGroup != null && __instance.modeGroup.buttons != null)
                        {
                            for (int i = 0; i < __instance.modeGroup.buttons.Count; i++)
                            {
                                if (__instance.modeGroup.buttons[i] != null && __instance.modeGroup.buttons[i].gameObject.name == CareerButtonName)
                                {
                                    ForceSelectIndex(__instance.modeGroup, i);
                                    break;
                                }
                            }
                        }
                        int realisticIdx = FindRealisticIndex();
                        if (__instance.difficultyGroup != null)
                            ForceSelectIndex(__instance.difficultyGroup, realisticIdx);
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("EnforceCareerWorldSettings warning: " + e.Message);
                }
            }
        }

        [HarmonyPatch(typeof(WorldMode), nameof(WorldMode.AllowsCheats), MethodType.Getter)]
        private static class DisableCheatsInCareer
        {
            [HarmonyPostfix]
            private static void Postfix(WorldMode __instance, ref bool __result)
            {
                if (__instance != null && __instance.mode == WorldMode.Mode.Career)
                    __result = false;
            }
        }
    }
}
