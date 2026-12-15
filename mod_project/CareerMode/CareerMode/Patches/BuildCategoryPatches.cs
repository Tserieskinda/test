using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Builds;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.Translations;
using SFS.UI;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// Ensures the custom "Science" PickCategory created for composite science parts
    /// is visible in SFS's Build PickGridUI and PickCategoriesMenu whenever any
    /// science instrument (including starter Thermometer) is unlocked.
    /// </summary>
    internal static class BuildCategoryPatches
    {
        private const string ScienceCategoryName = "Science";
        private const BindingFlags AnyFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly string[] HiddenRcsPartNames = { "RCS Block", "RCS Block V2" };
        private static readonly string[] ReferenceRcsPartNames = { "RCS", "RCS V2" };
        private static readonly string[] RcsFallbackCategoryNames = { "Other", "Utility", "Control", "Propulsion", "Basics" };

        private static PickCategory cachedScienceCategory;
        private static bool loggedBuildDiag;
        private static bool loggedRcsDiag;
        private static bool loggedVariantSummaryDiag;
        private static bool loggedIconDiag;
        private static bool loggedSchemaDiag;
        private static bool pickGridInitializedOnce;

        public static void ResetDiagFlag()
        {
            loggedBuildDiag = false;
            loggedRcsDiag = false;
            loggedVariantSummaryDiag = false;
            loggedIconDiag = false;
            loggedSchemaDiag = false;
            pickGridInitializedOnce = false;
        }

        public static PickCategory ResolveScienceCategory()
        {
            if (cachedScienceCategory != null)
                return cachedScienceCategory;

            try
            {
                if (Base.partsLoader != null && Base.partsLoader.parts != null)
                {
                    foreach (ScienceInstrumentSpec spec in CompositeScienceParts.All)
                    {
                        Part p;
                        if (!Base.partsLoader.parts.TryGetValue(spec.RuntimePartName, out p) || p == null)
                            continue;

                        if (p.variants != null)
                        {
                            foreach (Variants group in p.variants)
                            {
                                if (group != null && group.tags != null)
                                {
                                    foreach (Variants.PickTag t in group.tags)
                                    {
                                        if (!ReferenceEquals(t, null) && t.tag != null)
                                        {
                                            cachedScienceCategory = t.tag;
                                            return cachedScienceCategory;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                foreach (PickCategory cat in Resources.FindObjectsOfTypeAll<PickCategory>())
                {
                    if (cat == null) continue;
                    string disp = GetCategoryLabel(cat);
                    if (string.Equals(cat.name, ScienceCategoryName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(disp, ScienceCategoryName, StringComparison.OrdinalIgnoreCase))
                    {
                        cachedScienceCategory = cat;
                        return cachedScienceCategory;
                    }
                }
            }
            catch { }

            try
            {
                PickCategory created = ScriptableObject.CreateInstance<PickCategory>();
                created.name = ScienceCategoryName;
                created.hideFlags = HideFlags.HideAndDontSave;
                TranslationVariable tv = new TranslationVariable(Field.Text(ScienceCategoryName));
                tv.plainText = true;
                AccessTools.Field(typeof(TranslationVariable), "TranslatableName")?.SetValue(tv, ScienceCategoryName);
                created.displayName = tv;
                cachedScienceCategory = created;
                return cachedScienceCategory;
            }
            catch (Exception e)
            {
                CareerLog.Warn("Could not create Science PickCategory: " + e.Message);
                return null;
            }
        }

        private static string GetCategoryLabel(PickCategory cat)
        {
            if (cat == null) return "";
            try
            {
                if (cat.displayName != null && cat.displayName.Field != null)
                {
                    string s = (string)cat.displayName.Field;
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch { }
            return cat.name ?? "";
        }

        private static bool IsScienceCategory(PickCategory cat)
        {
            if (cat == null) return false;
            if (cachedScienceCategory != null && ReferenceEquals(cat, cachedScienceCategory)) return true;
            return string.Equals(cat.name, ScienceCategoryName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(GetCategoryLabel(cat), ScienceCategoryName, StringComparison.OrdinalIgnoreCase);
        }

        private static void NormalizeSciencePartTags(PickCategory sciCat)
        {
            if (sciCat == null || Base.partsLoader == null || Base.partsLoader.parts == null) return;

            foreach (ScienceInstrumentSpec spec in CompositeScienceParts.All)
            {
                Part p;
                if (!Base.partsLoader.parts.TryGetValue(spec.RuntimePartName, out p) || p == null)
                    continue;

                if (p.variants == null) continue;
                var pickTag = new Variants.PickTag { tag = sciCat, priority = 0 };
                foreach (Variants group in p.variants)
                {
                    if (group == null) continue;
                    if (group.tags == null || group.tags.Length == 0 ||
                        ReferenceEquals(group.tags[0], null) || !ReferenceEquals(group.tags[0].tag, sciCat))
                        group.tags = new[] { pickTag };

                    if (group.variants != null)
                    {
                        foreach (Variants.Variant v in group.variants)
                        {
                            if (v == null) continue;
                            if (v.tags == null || v.tags.Length == 0 ||
                                ReferenceEquals(v.tags[0], null) || !ReferenceEquals(v.tags[0].tag, sciCat))
                                v.tags = new[] { pickTag };
                        }
                    }
                }
            }
        }

        private static List<VariantRef> GetUnlockedScienceVariants()
        {
            var result = new List<VariantRef>();
            if (Base.partsLoader == null || Base.partsLoader.partVariants == null) return result;

            foreach (ScienceInstrumentSpec spec in CompositeScienceParts.All)
            {
                VariantRef vr = null;
                Base.partsLoader.partVariants.TryGetValue(spec.RuntimePartName + "_0_0", out vr);
                if (vr == null)
                {
                    foreach (var kv in Base.partsLoader.partVariants)
                    {
                        if (kv.Value != null && kv.Value.part != null &&
                            string.Equals(kv.Value.part.name, spec.RuntimePartName, StringComparison.OrdinalIgnoreCase))
                        {
                            vr = kv.Value;
                            break;
                        }
                    }
                }
                if (vr == null) continue;

                bool unlocked = true;
                try
                {
                    if (CareerSafe.IsCareerActive() && CareerState.main != null)
                        unlocked = CareerState.main.HasPart(vr);
                }
                catch { }

                if (unlocked && !result.Contains(vr))
                    result.Add(vr);
            }

            return result;
        }

        private static void EnsureScienceInCategoryOrder(PickGridUI pickGrid, PickCategory sciCat)
        {
            if (pickGrid == null || sciCat == null) return;

            foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
            {
                try
                {
                    if (f.FieldType == typeof(List<PickCategory>))
                    {
                        var list = f.GetValue(pickGrid) as List<PickCategory>;
                        if (list != null && list.Count > 0 && !list.Any(IsScienceCategory))
                        {
                            list.Add(sciCat);
                        }
                    }
                    else if (f.FieldType == typeof(PickCategory[]))
                    {
                        var arr = f.GetValue(pickGrid) as PickCategory[];
                        if (arr != null && arr.Length > 0 && !arr.Any(IsScienceCategory))
                        {
                            var expanded = new PickCategory[arr.Length + 1];
                            Array.Copy(arr, expanded, arr.Length);
                            expanded[arr.Length] = sciCat;
                            f.SetValue(pickGrid, expanded);
                        }
                    }
                }
                catch { }
            }
        }

        public static void PrepareBuildCategoriesBeforeStart()
        {
            try
            {
                CompositeScienceParts.EnsureRegistered();
                PickCategory sciCat = ResolveScienceCategory();
                NormalizeSciencePartTags(sciCat);
                TryInjectScienceIntoResourcesLoaderCache(sciCat);

                if (BuildManager.main != null && BuildManager.main.pickGrid != null)
                {
                    PickGridUI pickGrid = BuildManager.main.pickGrid;
                    EnsureScienceInCategoryOrder(pickGrid, sciCat);

                    if (CareerSafe.IsCareerActive())
                    {
                        HashSet<PickCategory> visibleCats = CollectVisiblePickCategories(pickGrid);
                        PickCategory rcsCat = ResolveRcsCategory(pickGrid, visibleCats);
                        NormalizeRcsBlockTags(rcsCat, visibleCats);
                    }
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("PrepareBuildCategoriesBeforeStart warning: " + e.Message);
            }
        }

        public static void EnsureBuildUiReadyDeferred()
        {
            if (BuildManager.main == null || BuildManager.main.pickGrid == null) return;
            PickGridUI pickGrid = BuildManager.main.pickGrid;

            if (!pickGridInitializedOnce)
            {
                RefreshPickGridIfReady();
                return;
            }

            try
            {
                var unlocked = GetUnlockedScienceVariants();
                if (unlocked.Count > 0)
                {
                    object menuObj = FindCategoriesMenu(pickGrid);
                    if (menuObj != null && FindScienceButtonInMenu(menuObj) == null)
                        VerifyAndFixScienceCategory(pickGrid);
                }

                if (CareerSafe.IsCareerActive())
                    VerifyAndFixRcsCategory(pickGrid);

                EnsureIconWatchdog(pickGrid);
            }
            catch (Exception e)
            {
                CareerLog.Warn("EnsureBuildUiReadyDeferred warning: " + e.Message);
            }
        }

        public static void EnsureScienceTabInBuild()
        {
            if (BuildManager.main == null || BuildManager.main.pickGrid == null) return;
            PickGridUI pickGrid = BuildManager.main.pickGrid;

            if (!pickGridInitializedOnce)
            {
                PrepareBuildCategoriesBeforeStart();
                return;
            }

            var unlocked = GetUnlockedScienceVariants();
            if (unlocked.Count == 0) return;

            if (!HasScienceInPickGridOrMenu(pickGrid))
                VerifyAndFixScienceCategory(pickGrid);
        }

        public static void EnsureRcsBlocksInBuild()
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (BuildManager.main == null || BuildManager.main.pickGrid == null) return;
            PickGridUI pickGrid = BuildManager.main.pickGrid;

            if (!pickGridInitializedOnce)
                return;

            var unlocked = GetRcsBlockVariants(unlockedOnly: true);
            if (unlocked.Count == 0) return;

            if (!AreAllVariantsVisibleInPickGrid(pickGrid, unlocked))
                VerifyAndFixRcsCategory(pickGrid);
        }

        private static bool HasScienceInPickGridOrMenu(PickGridUI pickGrid)
        {
            if (pickGrid == null) return false;
            bool inCategories = false;

            foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
            {
                try
                {
                    object val = f.GetValue(pickGrid);
                    if (val == null) continue;

                    if (val is IDictionary dict)
                    {
                        foreach (DictionaryEntry de in dict)
                        {
                            if (IsScienceCategory(de.Key as PickCategory))
                            {
                                inCategories = true;
                                break;
                            }
                        }
                    }
                    else if (val is IEnumerable seq && !(val is string))
                    {
                        foreach (object item in seq)
                        {
                            if (item == null) continue;
                            if (item is PickCategory pc && IsScienceCategory(pc)) continue;
                            PickCategory itemCat = ExtractPickCategory(item);
                            if (IsScienceCategory(itemCat))
                            {
                                inCategories = true;
                                break;
                            }
                        }
                    }
                }
                catch { }
                if (inCategories) break;
            }

            object menu = FindCategoriesMenu(pickGrid);
            bool hasButton = menu != null && FindScienceButtonInMenu(menu) != null;
            if (hasButton) return true;
            if (!inCategories) return false;
            return menu == null;
        }

        private static PickCategory ExtractPickCategory(object item)
        {
            if (item == null) return null;
            if (item is PickCategory pc) return pc;
            Type t = item.GetType();
            foreach (FieldInfo f in t.GetFields(AnyFlags))
            {
                if (f.FieldType == typeof(PickCategory))
                    return f.GetValue(item) as PickCategory;
            }
            foreach (PropertyInfo p in t.GetProperties(AnyFlags))
            {
                if (p.PropertyType == typeof(PickCategory) && p.CanRead && p.GetIndexParameters().Length == 0)
                    return p.GetValue(item, null) as PickCategory;
            }
            return null;
        }

        private static object FindCategoriesMenu(PickGridUI pickGrid)
        {
            if (pickGrid == null) return null;
            foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
            {
                if (f.FieldType.Name.IndexOf("PickCategories", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    f.FieldType.Name.IndexOf("CategoriesMenu", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    object val = f.GetValue(pickGrid);
                    if (val != null) return val;
                }
            }

            Type menuType = AccessTools.TypeByName("SFS.Builds.PickCategoriesMenu");
            if (menuType != null)
            {
                Component c = pickGrid.GetComponentInChildren(menuType, true);
                if (c != null) return c;
                foreach (UnityEngine.Object obj in Resources.FindObjectsOfTypeAll(menuType))
                {
                    Component mc = obj as Component;
                    if (mc != null && mc.gameObject.scene.IsValid())
                        return mc;
                }
            }
            return null;
        }

        private static GameObject FindScienceButtonInMenu(object menuObj)
        {
            Component menuComp = menuObj as Component;
            if (menuComp == null) return null;

            foreach (GameObject btnGo in EnumerateMenuButtons(menuComp))
            {
                string text = ReadUiText(btnGo);
                if (string.Equals(text?.Trim(), ScienceCategoryName, StringComparison.OrdinalIgnoreCase) &&
                    btnGo.activeSelf)
                {
                    return btnGo;
                }
            }
            return null;
        }

        private static IEnumerable<GameObject> EnumerateMenuButtons(Component menuComp)
        {
            if (menuComp == null) yield break;
            var seen = new HashSet<GameObject>();

            foreach (SFS.UI.Button sb in menuComp.GetComponentsInChildren<SFS.UI.Button>(true))
            {
                if (sb != null && !ReferenceEquals(sb.gameObject, menuComp.gameObject) && seen.Add(sb.gameObject))
                    yield return sb.gameObject;
            }

            foreach (UnityEngine.UI.Button ub in menuComp.GetComponentsInChildren<UnityEngine.UI.Button>(true))
            {
                if (ub != null && !ReferenceEquals(ub.gameObject, menuComp.gameObject) && seen.Add(ub.gameObject))
                    yield return ub.gameObject;
            }
        }

        private static string ReadUiText(GameObject go)
        {
            if (go == null) return "";
            Text uiText = go.GetComponentInChildren<Text>(true);
            if (uiText != null && !string.IsNullOrEmpty(uiText.text))
                return uiText.text;

            foreach (Component c in go.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                Type ct = c.GetType();
                if (ct.Name.IndexOf("Text", StringComparison.OrdinalIgnoreCase) < 0) continue;
                PropertyInfo p = ct.GetProperty("Text", AnyFlags) ?? ct.GetProperty("text", AnyFlags);
                if (p != null && p.PropertyType == typeof(string) && p.CanRead)
                {
                    try
                    {
                        string val = p.GetValue(c, null) as string;
                        if (!string.IsNullOrEmpty(val)) return val;
                    }
                    catch { }
                }
            }
            return "";
        }

        private static void WriteUiText(GameObject go, string label)
        {
            if (go == null) return;
            foreach (Text uiText in go.GetComponentsInChildren<Text>(true))
            {
                if (uiText != null) uiText.text = label;
            }
            foreach (Component c in go.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                Type ct = c.GetType();
                if (ct.Name.IndexOf("Text", StringComparison.OrdinalIgnoreCase) < 0) continue;
                PropertyInfo p = ct.GetProperty("Text", AnyFlags) ?? ct.GetProperty("text", AnyFlags);
                if (p != null && p.PropertyType == typeof(string) && p.CanWrite)
                {
                    try { p.SetValue(c, label, null); }
                    catch { }
                }
            }
        }

        private static void TryInjectScienceIntoResourcesLoaderCache(PickCategory sciCat)
        {
            if (sciCat == null || ResourcesLoader.main == null) return;

            try
            {
                foreach (FieldInfo f in typeof(ResourcesLoader).GetFields(AnyFlags))
                {
                    object val = f.GetValue(ResourcesLoader.main);
                    if (val == null) continue;

                    if (val is Dictionary<string, PickCategory> dict)
                    {
                        if (!dict.ContainsKey(ScienceCategoryName) && !dict.Values.Any(IsScienceCategory))
                            dict[ScienceCategoryName] = sciCat;
                    }
                    else if (val is List<PickCategory> list)
                    {
                        if (!list.Any(IsScienceCategory))
                            list.Add(sciCat);
                    }
                    else if (val is PickCategory[] arr && !arr.Any(IsScienceCategory))
                    {
                        var expanded = new PickCategory[arr.Length + 1];
                        Array.Copy(arr, expanded, arr.Length);
                        expanded[arr.Length] = sciCat;
                        f.SetValue(ResourcesLoader.main, expanded);
                    }
                }
            }
            catch { }
        }

        private static void RemoveScienceVariantsFromOtherCategories(IEnumerable catSeq, object scienceCatPartsObj)
        {
            if (catSeq == null || scienceCatPartsObj == null) return;
            var sciNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ScienceInstrumentSpec spec in CompositeScienceParts.All)
                sciNames.Add(spec.RuntimePartName);

            foreach (object catItem in catSeq)
            {
                if (catItem == null || ReferenceEquals(catItem, scienceCatPartsObj)) continue;
                if (IsScienceCategory(ExtractPickCategory(catItem))) continue;

                try
                {
                    foreach (FieldInfo f in catItem.GetType().GetFields(AnyFlags))
                    {
                        if (f.FieldType == typeof(PickCategory)) continue;
                        object listObj = f.GetValue(catItem);
                        if (listObj is IList list && !(listObj is Array))
                        {
                            for (int i = list.Count - 1; i >= 0; i--)
                            {
                                object entry = list[i];
                                VariantRef vr = entry as VariantRef;
                                if (vr == null && entry is ValueTuple<bool, VariantRef> vt)
                                    vr = vt.Item2;
                                if (vr != null && vr.part != null && sciNames.Contains(vr.part.name))
                                    list.RemoveAt(i);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static bool FindCategoryCollectionField(PickGridUI pickGrid, out FieldInfo catCollectionField, out Type catElementType, out object collectionValue)
        {
            catCollectionField = null;
            catElementType = null;
            collectionValue = null;
            if (pickGrid == null) return false;

            foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
            {
                Type ft = f.FieldType;
                if (ft == typeof(List<PickCategory>) || ft == typeof(PickCategory[])) continue;

                if (ft.IsGenericType && ft.GetGenericTypeDefinition() == typeof(List<>))
                {
                    Type elemType = ft.GetGenericArguments()[0];
                    if (LooksLikeCategoryPartsType(elemType))
                    {
                        catCollectionField = f;
                        catElementType = elemType;
                        collectionValue = f.GetValue(pickGrid);
                        return true;
                    }
                }
                else if (ft.IsArray && LooksLikeCategoryPartsType(ft.GetElementType()))
                {
                    catCollectionField = f;
                    catElementType = ft.GetElementType();
                    collectionValue = f.GetValue(pickGrid);
                    return true;
                }
            }
            return false;
        }

        private static bool IsHiddenOrInvalidCategoryName(PickCategory cat)
        {
            if (cat == null) return true;
            string label = GetCategoryLabel(cat);
            string raw = cat.name ?? "";
            string combined = (label + " " + raw).ToLowerInvariant();
            return combined.Contains("hidden") ||
                   combined.Contains("unused") ||
                   combined.Contains("debug") ||
                   combined.Contains("unlisted");
        }

        private static HashSet<PickCategory> CollectVisiblePickCategories(PickGridUI pickGrid)
        {
            var cats = new HashSet<PickCategory>();
            if (pickGrid == null) return cats;

            foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
            {
                try
                {
                    object val = f.GetValue(pickGrid);
                    if (val == null) continue;

                    if (val is IEnumerable seq && !(val is string))
                    {
                        foreach (object item in seq)
                        {
                            if (item == null) continue;
                            if (item is PickCategory pc)
                            {
                                if (!IsHiddenOrInvalidCategoryName(pc))
                                    cats.Add(pc);
                                continue;
                            }
                            PickCategory itemCat = ExtractPickCategory(item);
                            if (itemCat != null && !IsHiddenOrInvalidCategoryName(itemCat))
                                cats.Add(itemCat);
                        }
                    }
                }
                catch { }
            }

            object menuObj = FindCategoriesMenu(pickGrid);
            if (menuObj != null)
            {
                foreach (FieldInfo f in menuObj.GetType().GetFields(AnyFlags))
                {
                    try
                    {
                        if (f.GetValue(menuObj) is IDictionary dict)
                        {
                            foreach (DictionaryEntry de in dict)
                            {
                                if (de.Key is PickCategory pc && !IsHiddenOrInvalidCategoryName(pc))
                                    cats.Add(pc);
                            }
                        }
                    }
                    catch { }
                }
            }

            return cats;
        }

        private static PickCategory GetFirstValidCategoryFromPart(Part p, HashSet<PickCategory> visibleCats)
        {
            if (p == null || p.variants == null) return null;
            foreach (Variants group in p.variants)
            {
                if (group != null && group.tags != null)
                {
                    foreach (Variants.PickTag t in group.tags)
                    {
                        if (!ReferenceEquals(t, null) && t.tag != null &&
                            !IsScienceCategory(t.tag) && !IsHiddenOrInvalidCategoryName(t.tag) &&
                            (visibleCats == null || visibleCats.Count == 0 || visibleCats.Contains(t.tag)))
                        {
                            return t.tag;
                        }
                    }
                }
                if (group != null && group.variants != null)
                {
                    foreach (Variants.Variant v in group.variants)
                    {
                        if (v == null || v.tags == null) continue;
                        foreach (Variants.PickTag t in v.tags)
                        {
                            if (!ReferenceEquals(t, null) && t.tag != null &&
                                !IsScienceCategory(t.tag) && !IsHiddenOrInvalidCategoryName(t.tag) &&
                                (visibleCats == null || visibleCats.Count == 0 || visibleCats.Contains(t.tag)))
                            {
                                return t.tag;
                            }
                        }
                    }
                }
            }
            return null;
        }

        private static PickCategory ResolveRcsCategory(PickGridUI pickGrid, HashSet<PickCategory> visibleCats)
        {
            try
            {
                if (Base.partsLoader != null && Base.partsLoader.parts != null)
                {
                    foreach (string refName in ReferenceRcsPartNames)
                    {
                        Part p;
                        if (!Base.partsLoader.parts.TryGetValue(refName, out p) || p == null) continue;
                        PickCategory fromVisible = GetFirstValidCategoryFromPart(p, visibleCats);
                        if (fromVisible != null) return fromVisible;
                        if (visibleCats != null && visibleCats.Count > 0)
                        {
                            PickCategory anyValid = GetFirstValidCategoryFromPart(p, null);
                            if (anyValid != null) return anyValid;
                        }
                    }
                }
            }
            catch { }

            IEnumerable<PickCategory> pool = (visibleCats != null && visibleCats.Count > 0)
                ? (IEnumerable<PickCategory>)visibleCats
                : Resources.FindObjectsOfTypeAll<PickCategory>();

            foreach (string targetLabel in RcsFallbackCategoryNames)
            {
                foreach (PickCategory cat in pool)
                {
                    if (cat == null || IsScienceCategory(cat) || IsHiddenOrInvalidCategoryName(cat)) continue;
                    string disp = GetCategoryLabel(cat);
                    if (string.Equals(disp, targetLabel, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cat.name, targetLabel, StringComparison.OrdinalIgnoreCase))
                        return cat;
                }
            }

            if (visibleCats != null)
            {
                foreach (PickCategory cat in visibleCats)
                {
                    if (cat != null && !IsScienceCategory(cat) && !IsHiddenOrInvalidCategoryName(cat))
                        return cat;
                }
            }

            return null;
        }

        private static bool HasValidVisibleTag(Variants.PickTag[] tags, HashSet<PickCategory> visibleCats, PickCategory fallbackExpectedCat)
        {
            if (tags == null || tags.Length == 0) return false;
            foreach (Variants.PickTag t in tags)
            {
                if (ReferenceEquals(t, null) || t.tag == null) continue;
                if (IsHiddenOrInvalidCategoryName(t.tag)) continue;
                if (visibleCats != null && visibleCats.Count > 0)
                {
                    if (!visibleCats.Contains(t.tag)) continue;
                }
                else if (fallbackExpectedCat != null && !ReferenceEquals(t.tag, fallbackExpectedCat))
                {
                    continue;
                }
                return true;
            }
            return false;
        }

        private static void NormalizeRcsBlockTags(PickCategory rcsCat, HashSet<PickCategory> visibleCats)
        {
            if (rcsCat == null || Base.partsLoader == null || Base.partsLoader.parts == null) return;

            var pickTag = new Variants.PickTag { tag = rcsCat, priority = 0 };
            foreach (string partName in HiddenRcsPartNames)
            {
                Part p;
                if (!Base.partsLoader.parts.TryGetValue(partName, out p) || p == null || p.variants == null)
                    continue;

                foreach (Variants group in p.variants)
                {
                    if (group == null) continue;
                    if (!HasValidVisibleTag(group.tags, visibleCats, rcsCat))
                        group.tags = new[] { pickTag };

                    if (group.variants != null)
                    {
                        foreach (Variants.Variant v in group.variants)
                        {
                            if (v == null) continue;
                            if (!HasValidVisibleTag(v.tags, visibleCats, rcsCat))
                                v.tags = new[] { pickTag };
                        }
                    }
                }
            }
        }

        private static List<VariantRef> GetRcsBlockVariants(bool unlockedOnly)
        {
            var result = new List<VariantRef>();
            if (Base.partsLoader == null || Base.partsLoader.partVariants == null) return result;

            foreach (string partName in HiddenRcsPartNames)
            {
                bool foundAnyForPart = false;
                foreach (var kv in Base.partsLoader.partVariants)
                {
                    VariantRef vr = kv.Value;
                    if (vr == null || vr.part == null) continue;
                    if (!string.Equals(vr.part.name, partName, StringComparison.OrdinalIgnoreCase)) continue;
                    foundAnyForPart = true;

                    bool ok = !unlockedOnly;
                    if (unlockedOnly)
                    {
                        try { ok = CareerState.main == null || CareerState.main.HasPart(vr); }
                        catch { ok = false; }
                    }
                    if (ok && !result.Contains(vr))
                        result.Add(vr);
                }

                if (!foundAnyForPart)
                {
                    VariantRef vr;
                    if (Base.partsLoader.partVariants.TryGetValue(partName + "_0_0", out vr) && vr != null)
                    {
                        bool ok = !unlockedOnly || CareerState.main == null || CareerState.main.HasPart(vr);
                        if (ok && !result.Contains(vr))
                            result.Add(vr);
                    }
                }
            }
            return result;
        }

        private static bool CategoryPartsContainsVariant(object catPartsObj, VariantRef target)
        {
            if (catPartsObj == null || target == null) return false;
            string targetId = null;
            try { targetId = target.GetNameID(); } catch { }

            foreach (FieldInfo f in catPartsObj.GetType().GetFields(AnyFlags))
            {
                if (f.FieldType == typeof(PickCategory)) continue;
                object val = f.GetValue(catPartsObj);
                if (!(val is IEnumerable seq) || val is string) continue;

                foreach (object entry in seq)
                {
                    VariantRef vr = entry as VariantRef;
                    if (vr == null && entry is ValueTuple<bool, VariantRef> vt)
                        vr = vt.Item2;
                    if (vr == null) continue;
                    if (ReferenceEquals(vr, target)) return true;
                    if (!string.IsNullOrEmpty(targetId))
                    {
                        try
                        {
                            if (string.Equals(vr.GetNameID(), targetId, StringComparison.Ordinal))
                                return true;
                        }
                        catch { }
                    }
                }
            }
            return false;
        }

        private static bool CategoryPartsContainsAnyPartName(object catPartsObj, string[] partNames)
        {
            if (catPartsObj == null || partNames == null) return false;
            foreach (FieldInfo f in catPartsObj.GetType().GetFields(AnyFlags))
            {
                if (f.FieldType == typeof(PickCategory)) continue;
                object val = f.GetValue(catPartsObj);
                if (!(val is IEnumerable seq) || val is string) continue;

                foreach (object entry in seq)
                {
                    VariantRef vr = entry as VariantRef;
                    if (vr == null && entry is ValueTuple<bool, VariantRef> vt)
                        vr = vt.Item2;
                    if (vr == null || vr.part == null) continue;
                    foreach (string pn in partNames)
                    {
                        if (string.Equals(vr.part.name, pn, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool TryAddVariantToCategoryParts(object catPartsObj, VariantRef target)
        {
            if (catPartsObj == null || target == null) return false;
            foreach (FieldInfo f in catPartsObj.GetType().GetFields(AnyFlags))
            {
                if (f.FieldType == typeof(PickCategory)) continue;
                object val = f.GetValue(catPartsObj);
                if (val is List<VariantRef> vrList)
                {
                    vrList.Add(target);
                    return true;
                }
                if (val is VariantRef[] vrArr)
                {
                    var expanded = new VariantRef[vrArr.Length + 1];
                    Array.Copy(vrArr, expanded, vrArr.Length);
                    expanded[vrArr.Length] = target;
                    f.SetValue(catPartsObj, expanded);
                    return true;
                }
                if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>))
                {
                    Type arg = f.FieldType.GetGenericArguments()[0];
                    if (arg == typeof(ValueTuple<bool, VariantRef>) && val is IList tupleList)
                    {
                        tupleList.Add(new ValueTuple<bool, VariantRef>(false, target));
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool AreAllVariantsVisibleInPickGrid(PickGridUI pickGrid, List<VariantRef> variants)
        {
            if (pickGrid == null || variants == null || variants.Count == 0) return true;
            FieldInfo catField;
            Type catElemType;
            object colVal;
            if (!FindCategoryCollectionField(pickGrid, out catField, out catElemType, out colVal)) return false;
            if (!(colVal is IEnumerable seq)) return false;

            foreach (VariantRef vr in variants)
            {
                bool found = false;
                foreach (object catItem in seq)
                {
                    if (catItem == null) continue;
                    PickCategory cat = ExtractPickCategory(catItem);
                    if (IsHiddenOrInvalidCategoryName(cat)) continue;
                    if (CategoryPartsContainsVariant(catItem, vr))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found) return false;
            }
            return true;
        }

        private static object FindCategoryPartsForRcs(IEnumerable catSeq, PickCategory rcsCat)
        {
            if (catSeq == null) return null;

            // Prefer the category already containing RCS / RCS V2
            foreach (object catItem in catSeq)
            {
                if (catItem == null) continue;
                PickCategory cat = ExtractPickCategory(catItem);
                if (IsScienceCategory(cat) || IsHiddenOrInvalidCategoryName(cat)) continue;
                if (CategoryPartsContainsAnyPartName(catItem, ReferenceRcsPartNames))
                    return catItem;
            }

            if (rcsCat != null)
            {
                foreach (object catItem in catSeq)
                {
                    if (catItem != null && ReferenceEquals(ExtractPickCategory(catItem), rcsCat))
                        return catItem;
                }
            }

            foreach (string targetLabel in RcsFallbackCategoryNames)
            {
                foreach (object catItem in catSeq)
                {
                    if (catItem == null) continue;
                    PickCategory cat = ExtractPickCategory(catItem);
                    if (cat == null || IsScienceCategory(cat) || IsHiddenOrInvalidCategoryName(cat)) continue;
                    if (string.Equals(GetCategoryLabel(cat), targetLabel, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cat.name, targetLabel, StringComparison.OrdinalIgnoreCase))
                        return catItem;
                }
            }

            foreach (object catItem in catSeq)
            {
                if (catItem == null) continue;
                PickCategory cat = ExtractPickCategory(catItem);
                if (!IsScienceCategory(cat) && !IsHiddenOrInvalidCategoryName(cat))
                    return catItem;
            }

            return null;
        }

        private static void VerifyAndFixRcsCategory(PickGridUI pickGrid)
        {
            if (pickGrid == null || !CareerSafe.IsCareerActive()) return;

            List<VariantRef> unlocked = GetRcsBlockVariants(unlockedOnly: true);
            if (unlocked.Count == 0) return;

            HashSet<PickCategory> visibleCats = CollectVisiblePickCategories(pickGrid);
            PickCategory rcsCat = ResolveRcsCategory(pickGrid, visibleCats);
            if (rcsCat != null)
                NormalizeRcsBlockTags(rcsCat, visibleCats);

            FieldInfo catCollectionField;
            Type catElementType;
            object collectionObj;
            if (!FindCategoryCollectionField(pickGrid, out catCollectionField, out catElementType, out collectionObj))
                return;

            if (!(collectionObj is IEnumerable catSeq)) return;

            object targetCatParts = FindCategoryPartsForRcs(catSeq, rcsCat);
            if (targetCatParts == null) return;

            int addedCount = 0;
            foreach (VariantRef vr in unlocked)
            {
                bool presentInVisible = false;
                foreach (object catItem in catSeq)
                {
                    if (catItem == null) continue;
                    PickCategory cat = ExtractPickCategory(catItem);
                    if (IsHiddenOrInvalidCategoryName(cat)) continue;
                    if (CategoryPartsContainsVariant(catItem, vr))
                    {
                        presentInVisible = true;
                        break;
                    }
                }

                if (!presentInVisible && TryAddVariantToCategoryParts(targetCatParts, vr))
                    addedCount++;
            }

            if (addedCount > 0)
            {
                // If targetCatParts is currently active in PickGridUI, refresh its rendered icons immediately
                foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
                {
                    if (f.FieldType == catElementType && ReferenceEquals(f.GetValue(pickGrid), targetCatParts))
                    {
                        MethodInfo selectM = FindCategorySelectMethod(catElementType);
                        if (selectM != null)
                        {
                            try { selectM.Invoke(pickGrid, new[] { targetCatParts }); }
                            catch { }
                        }
                        break;
                    }
                }
            }

            if (!loggedRcsDiag || addedCount > 0)
            {
                loggedRcsDiag = true;
                PickCategory targetCat = ExtractPickCategory(targetCatParts);
                CareerLog.Info(string.Format(
                    "Build RCS Blocks ready: {0} unlocked variant(s), TargetCategory='{1}', Injected={2}",
                    unlocked.Count,
                    GetCategoryLabel(targetCat),
                    addedCount));
            }
        }

        private static void VerifyAndFixScienceCategory(PickGridUI pickGrid)
        {
            if (pickGrid == null) return;

            PickCategory sciCat = ResolveScienceCategory();
            if (sciCat == null) return;
            NormalizeSciencePartTags(sciCat);
            TryInjectScienceIntoResourcesLoaderCache(sciCat);

            List<VariantRef> unlocked = GetUnlockedScienceVariants();
            if (unlocked.Count == 0) return;

            object categoryPartsCollectionOwnerField = null;
            FieldInfo catCollectionField = null;
            Type catElementType = null;
            object scienceCatPartsObj = null;

            FindCategoryCollectionField(pickGrid, out catCollectionField, out catElementType, out categoryPartsCollectionOwnerField);

            bool injectedCategoryParts = false;
            if (catCollectionField != null && catElementType != null && categoryPartsCollectionOwnerField is IEnumerable existingSeq)
            {
                foreach (object item in existingSeq)
                {
                    if (IsScienceCategory(ExtractPickCategory(item)))
                    {
                        scienceCatPartsObj = item;
                        break;
                    }
                }

                if (scienceCatPartsObj == null)
                {
                    scienceCatPartsObj = CreateCategoryPartsObject(catElementType, sciCat, unlocked);
                    if (scienceCatPartsObj != null)
                    {
                        if (categoryPartsCollectionOwnerField is IList list)
                        {
                            list.Add(scienceCatPartsObj);
                            injectedCategoryParts = true;
                        }
                        else if (categoryPartsCollectionOwnerField is Array arr)
                        {
                            Array expanded = Array.CreateInstance(catElementType, arr.Length + 1);
                            Array.Copy(arr, expanded, arr.Length);
                            expanded.SetValue(scienceCatPartsObj, arr.Length);
                            catCollectionField.SetValue(pickGrid, expanded);
                            injectedCategoryParts = true;
                        }
                    }
                }

                if (scienceCatPartsObj != null)
                {
                    RemoveScienceVariantsFromOtherCategories(catCollectionField.GetValue(pickGrid) as IEnumerable, scienceCatPartsObj);
                }
            }

            object menuObj = FindCategoriesMenu(pickGrid);
            bool injectedButton = false;
            if (menuObj != null)
            {
                if (injectedCategoryParts)
                {
                    TryInvokeSetupElements(menuObj, catCollectionField?.GetValue(pickGrid));
                }

                if (FindScienceButtonInMenu(menuObj) == null)
                {
                    injectedButton = TryCloneScienceButton(pickGrid, menuObj, sciCat, scienceCatPartsObj);
                }
            }

            if (!loggedBuildDiag)
            {
                loggedBuildDiag = true;
                CareerLog.Info(string.Format(
                    "Build Science Tab ready: {0} unlocked science part(s), CategoryParts={1}, InjectedParts={2}, ClonedMenuBtn={3}",
                    unlocked.Count,
                    scienceCatPartsObj != null ? "present" : "missing",
                    injectedCategoryParts,
                    injectedButton));
            }
        }

        private static bool LooksLikeCategoryPartsType(Type t)
        {
            if (t == null || t == typeof(PickCategory) || t == typeof(string) || t.IsPrimitive) return false;
            bool hasCategory = false;
            bool hasVariants = false;
            foreach (FieldInfo f in t.GetFields(AnyFlags))
            {
                if (f.FieldType == typeof(PickCategory)) hasCategory = true;
                if (typeof(IEnumerable).IsAssignableFrom(f.FieldType) && f.FieldType != typeof(string)) hasVariants = true;
            }
            foreach (PropertyInfo p in t.GetProperties(AnyFlags))
            {
                if (p.PropertyType == typeof(PickCategory)) hasCategory = true;
                if (typeof(IEnumerable).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(string)) hasVariants = true;
            }
            return hasCategory && hasVariants;
        }

        private static object CreateCategoryPartsObject(Type catElementType, PickCategory sciCat, List<VariantRef> variants)
        {
            try
            {
                object obj = Activator.CreateInstance(catElementType);
                foreach (FieldInfo f in catElementType.GetFields(AnyFlags))
                {
                    if (f.FieldType == typeof(PickCategory))
                    {
                        f.SetValue(obj, sciCat);
                    }
                    else if (f.FieldType == typeof(List<VariantRef>))
                    {
                        f.SetValue(obj, new List<VariantRef>(variants));
                    }
                    else if (f.FieldType == typeof(VariantRef[]))
                    {
                        f.SetValue(obj, variants.ToArray());
                    }
                    else if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>))
                    {
                        Type arg = f.FieldType.GetGenericArguments()[0];
                        if (arg == typeof(ValueTuple<bool, VariantRef>))
                        {
                            var tupleList = Activator.CreateInstance(f.FieldType) as IList;
                            foreach (VariantRef vr in variants)
                                tupleList?.Add(new ValueTuple<bool, VariantRef>(false, vr));
                            f.SetValue(obj, tupleList);
                        }
                    }
                }
                return obj;
            }
            catch (Exception e)
            {
                CareerLog.Warn("CreateCategoryPartsObject failed: " + e.Message);
                return null;
            }
        }

        private static void TryInvokeSetupElements(object menuObj, object catCollection)
        {
            if (menuObj == null || catCollection == null) return;
            foreach (MethodInfo m in menuObj.GetType().GetMethods(AnyFlags))
            {
                if (m.Name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) < 0 &&
                    m.Name.IndexOf("Init", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.IsAssignableFrom(catCollection.GetType()))
                {
                    try
                    {
                        m.Invoke(menuObj, new[] { catCollection });
                        return;
                    }
                    catch { }
                }
            }
        }

        private static bool TryCloneScienceButton(PickGridUI pickGrid, object menuObj, PickCategory sciCat, object scienceCatPartsObj)
        {
            Component menuComp = menuObj as Component;
            if (menuComp == null) return false;

            try
            {
                GameObject templateBtn = null;
                foreach (GameObject btnGo in EnumerateMenuButtons(menuComp))
                {
                    if (!btnGo.activeSelf) continue;
                    string txt = ReadUiText(btnGo);
                    if (string.IsNullOrWhiteSpace(txt)) continue;
                    string trimmed = txt.Trim();

                    if (string.Equals(trimmed, "Other", StringComparison.OrdinalIgnoreCase))
                    {
                        templateBtn = btnGo;
                        break;
                    }
                    if (templateBtn == null)
                        templateBtn = btnGo;
                }

                if (templateBtn == null) return false;

                GameObject cloned = UnityEngine.Object.Instantiate(templateBtn, templateBtn.transform.parent);
                cloned.name = "Science Category Button";
                cloned.SetActive(true);

                // Prevent SFS localization from overwriting the cloned label back
                foreach (TranslationSelector ts in cloned.GetComponentsInChildren<TranslationSelector>(true))
                    UnityEngine.Object.DestroyImmediate(ts);

                WriteUiText(cloned, ScienceCategoryName);

                Action onSelectScience = () => SelectScienceCategory(pickGrid, menuObj, sciCat, scienceCatPartsObj, cloned);

                foreach (UnityEngine.UI.Button uBtn in cloned.GetComponentsInChildren<UnityEngine.UI.Button>(true))
                {
                    if (uBtn == null) continue;
                    uBtn.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    uBtn.onClick.AddListener(new UnityAction(onSelectScience));
                }

                foreach (SFS.UI.Button sb in cloned.GetComponentsInChildren<SFS.UI.Button>(true))
                {
                    if (sb == null) continue;
                    try
                    {
                        FieldInfo onClickField = AccessTools.Field(typeof(SFS.UI.Button), "onClick")
                                              ?? AccessTools.Field(sb.GetType(), "onClick");
                        if (onClickField != null && !onClickField.FieldType.IsAbstract)
                            onClickField.SetValue(sb, Activator.CreateInstance(onClickField.FieldType));
                    }
                    catch { }

                    try
                    {
                        sb.onClick += onSelectScience;
                        sb.SetEnabled(true);
                    }
                    catch { }
                }

                // Register in PickCategoriesMenu dictionary/list/ButtonGroup if present
                foreach (FieldInfo f in menuObj.GetType().GetFields(AnyFlags))
                {
                    object val = f.GetValue(menuObj);
                    if (val is ButtonGroup bg && bg.buttons != null)
                    {
                        SFS.UI.Button sb = cloned.GetComponent<SFS.UI.Button>() ?? cloned.GetComponentInChildren<SFS.UI.Button>(true);
                        if (sb != null && !bg.buttons.Contains(sb))
                            bg.buttons.Add(sb);
                    }
                    else if (val is IDictionary dict && f.FieldType.IsGenericType)
                    {
                        Type[] gargs = f.FieldType.GetGenericArguments();
                        if (gargs.Length == 2 && gargs[0] == typeof(PickCategory))
                        {
                            if (gargs[1] == typeof(GameObject))
                                dict[sciCat] = cloned;
                            else if (typeof(Component).IsAssignableFrom(gargs[1]))
                            {
                                Component comp = cloned.GetComponent(gargs[1]);
                                if (comp != null) dict[sciCat] = comp;
                            }
                        }
                    }
                }

                return true;
            }
            catch (Exception e)
            {
                CareerLog.Warn("TryCloneScienceButton failed: " + e.Message);
                return false;
            }
        }

        private static MethodInfo FindCategorySelectMethod(Type argType)
        {
            MethodInfo fallback = null;
            foreach (MethodInfo m in typeof(PickGridUI).GetMethods(AnyFlags))
            {
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != 1 || !ps[0].ParameterType.IsAssignableFrom(argType)) continue;
                string name = m.Name ?? "";
                if (name.IndexOf("Remove", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Delete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Destroy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Init", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Add", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.StartsWith("Get", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Has", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Is", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.IndexOf("Select", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("SetCategory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Category", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0)
                    return m;

                if (fallback == null) fallback = m;
            }
            return fallback;
        }

        private static void SelectScienceCategory(
            PickGridUI pickGrid,
            object menuObj,
            PickCategory sciCat,
            object scienceCatPartsObj,
            GameObject buttonGo)
        {
            if (pickGrid == null) return;

            try
            {
                if (menuObj is Component menuComp)
                {
                    SFS.UI.Button clickedBtn = buttonGo != null
                        ? (buttonGo.GetComponent<SFS.UI.Button>() ?? buttonGo.GetComponentInChildren<SFS.UI.Button>(true))
                        : null;
                    foreach (SFS.UI.Button b in menuComp.GetComponentsInChildren<SFS.UI.Button>(true))
                    {
                        if (b == null) continue;
                        var m = AccessTools.Method(b.GetType(), "SetSelected", new[] { typeof(bool) })
                             ?? AccessTools.Method(typeof(SFS.UI.Button), "SetSelected", new[] { typeof(bool) });
                        if (m != null)
                        {
                            try { m.Invoke(b, new object[] { ReferenceEquals(b, clickedBtn) }); } catch { }
                        }
                    }
                }

                if (scienceCatPartsObj != null)
                {
                    MethodInfo m = FindCategorySelectMethod(scienceCatPartsObj.GetType());
                    if (m != null)
                    {
                        m.Invoke(pickGrid, new[] { scienceCatPartsObj });
                        return;
                    }
                }

                if (sciCat != null)
                {
                    MethodInfo m = FindCategorySelectMethod(typeof(PickCategory));
                    if (m != null)
                    {
                        m.Invoke(pickGrid, new object[] { sciCat });
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("SelectScienceCategory failed: " + e.Message);
            }
        }

        private static bool isInitializingPickGrid;

        public static void RefreshPickGridIfReady()
        {
            if (isInitializingPickGrid) return;
            if (BuildManager.main == null || BuildManager.main.pickGrid == null) return;
            if (!BuildManager.main.gameObject.activeInHierarchy || !BuildManager.main.pickGrid.gameObject.activeInHierarchy) return;

            try
            {
                MethodInfo init = AccessTools.Method(typeof(PickGridUI), "Initialize");
                if (init != null && init.GetParameters().Length == 0)
                    init.Invoke(BuildManager.main.pickGrid, null);
            }
            catch (Exception e)
            {
                CareerLog.Warn("RefreshPickGridIfReady warning: " + e.Message);
            }
        }

        private static void EnsureIconWatchdog(PickGridUI pickGrid)
        {
            if (pickGrid == null || pickGrid.gameObject == null) return;
            PickGridIconWatchdog wd = pickGrid.GetComponent<PickGridIconWatchdog>();
            if (wd == null)
                wd = pickGrid.gameObject.AddComponent<PickGridIconWatchdog>();
            wd.ScheduleCheck(pickGrid);
        }

        private class PickGridIconWatchdog : MonoBehaviour
        {
            private PickGridUI targetPickGrid;
            private int settleFrames;
            private bool checkPending;
            private float nextPollTime;
            private int lastStructureSignature = -1;
            private readonly Dictionary<int, Texture> verifiedRawTextures = new Dictionary<int, Texture>();

            public void ScheduleCheck(PickGridUI pickGrid)
            {
                targetPickGrid = pickGrid;
                settleFrames = 4;
                checkPending = true;
            }

            private void Update()
            {
                if (targetPickGrid == null) return;

                if (checkPending)
                {
                    if (settleFrames > 0)
                    {
                        settleFrames--;
                        return;
                    }
                    checkPending = false;
                    RunIconAuditAndHeal(targetPickGrid);
                    nextPollTime = Time.unscaledTime + 0.35f;
                    return;
                }

                if (Time.unscaledTime < nextPollTime) return;
                nextPollTime = Time.unscaledTime + 0.35f;

                int sig = ComputeStructureSignature(targetPickGrid);
                if (sig != lastStructureSignature)
                {
                    lastStructureSignature = sig;
                    RunIconAuditAndHeal(targetPickGrid);
                }
            }

            private static int ComputeStructureSignature(PickGridUI pickGrid)
            {
                if (pickGrid == null) return 0;
                RawImage[] raws = pickGrid.GetComponentsInChildren<RawImage>(true);
                int sig = raws.Length * 397;
                for (int i = 0; i < raws.Length; i++)
                {
                    RawImage r = raws[i];
                    if (r == null) continue;
                    if (r.gameObject.activeInHierarchy) sig ^= (i + 1) * 73856093;
                    if (r.texture == null) sig ^= (i + 1) * 19349663;
                }
                return sig;
            }

            private void RunIconAuditAndHeal(PickGridUI pickGrid)
            {
                try
                {
                    if (pickGrid == null) return;

                    var variantBySlotObj = CollectPickGridVariantMap(pickGrid);
                    List<RawImage> allRaws = CollectPickGridRawImages(pickGrid, variantBySlotObj);

                    int totalSlots = 0;
                    int resolvedVariants = 0;
                    int nullTexCount = 0;
                    int uncreatedRtCount = 0;
                    int blankRtCount = 0;
                    int hiddenCount = 0;
                    int zeroSizeCount = 0;
                    int healedCount = 0;
                    var sampleIssues = new List<string>();
                    var sampleSlots = new List<string>();
                    var toHeal = new List<KeyValuePair<RawImage, VariantRef>>();

                    foreach (RawImage raw in allRaws)
                    {
                        if (raw == null) continue;
                        if (IsUnderCategoriesMenu(raw.transform, pickGrid.transform)) continue;

                        VariantRef vr = ResolveVariantForRawImage(raw, variantBySlotObj);
                        if (vr == null)
                        {
                            if (!loggedIconDiag && sampleSlots.Count < 4)
                            {
                                string pName = raw.transform.parent != null ? raw.transform.parent.name : "-";
                                sampleSlots.Add(string.Format("UNRESOLVED_RAW({0}/{1}, tex={2}, active={3}/{4}, comps=[{5}])",
                                    pName,
                                    raw.gameObject.name,
                                    DescribeTexture(raw.texture),
                                    raw.gameObject.activeSelf,
                                    raw.gameObject.activeInHierarchy,
                                    DescribeAncestorComponents(raw.transform, pickGrid.transform)));
                            }
                            continue;
                        }

                        totalSlots++;
                        resolvedVariants++;

                        int id = raw.GetInstanceID();
                        Texture tex = raw.texture;
                        Texture prevTex;
                        bool alreadyVerified = verifiedRawTextures.TryGetValue(id, out prevTex) &&
                                               ReferenceEquals(prevTex, tex) && tex != null;

                        bool needsHeal = false;
                        string issueReason = null;

                        if (tex == null)
                        {
                            nullTexCount++;
                            needsHeal = true;
                            issueReason = "nullTex";
                        }
                        else if (tex is RenderTexture rt)
                        {
                            if (!rt.IsCreated() || rt.width <= 0 || rt.height <= 0)
                            {
                                uncreatedRtCount++;
                                needsHeal = true;
                                issueReason = "uncreatedRt";
                            }
                            else if (!alreadyVerified && IsRenderTextureBlank(rt))
                            {
                                blankRtCount++;
                                needsHeal = true;
                                issueReason = "blankRt";
                            }
                        }

                        if (!loggedIconDiag && sampleSlots.Count < 6)
                        {
                            string slotPartName = DescribeVariant(vr);
                            RectTransform rrt = raw.rectTransform;
                            AspectRatioFitter sarf = raw.GetComponent<AspectRatioFitter>();
                            sampleSlots.Add(string.Format(
                                "{0}[tex={1}, en={2}, a={3:0.##}, act={4}/{5}, rect={6:0}x{7:0}, scale={8:0.##}x{9:0.##}, arf={10}, reason={11}]",
                                slotPartName,
                                DescribeTexture(tex),
                                raw.enabled,
                                raw.color.a,
                                raw.gameObject.activeSelf,
                                raw.gameObject.activeInHierarchy,
                                rrt != null ? rrt.rect.width : -1f,
                                rrt != null ? rrt.rect.height : -1f,
                                rrt != null ? rrt.localScale.x : -1f,
                                rrt != null ? rrt.localScale.y : -1f,
                                sarf != null ? sarf.aspectRatio.ToString("0.##") : "none",
                                issueReason ?? "ok"));
                        }

                        if (!raw.enabled || raw.color.a < 0.05f ||
                            (raw.rectTransform != null && (raw.rectTransform.localScale.x < 0.01f || raw.rectTransform.localScale.y < 0.01f)))
                        {
                            hiddenCount++;
                            raw.enabled = true;
                            raw.color = Color.white;
                            if (raw.rectTransform != null && (raw.rectTransform.localScale.x < 0.01f || raw.rectTransform.localScale.y < 0.01f))
                                raw.rectTransform.localScale = Vector3.one;
                        }

                        AspectRatioFitter arf = raw.GetComponent<AspectRatioFitter>();
                        if (arf != null && (float.IsNaN(arf.aspectRatio) || arf.aspectRatio <= 0.01f))
                        {
                            zeroSizeCount++;
                            arf.aspectRatio = 1f;
                        }

                        if (raw.rectTransform != null && raw.rectTransform.anchorMin == raw.rectTransform.anchorMax &&
                            (raw.rectTransform.sizeDelta.x < 4f || raw.rectTransform.sizeDelta.y < 4f))
                        {
                            zeroSizeCount++;
                            raw.rectTransform.sizeDelta = new Vector2(64f, 64f);
                        }

                        if (needsHeal)
                        {
                            toHeal.Add(new KeyValuePair<RawImage, VariantRef>(raw, vr));
                            if (sampleIssues.Count < 4)
                                sampleIssues.Add(DescribeVariant(vr) + ":" + issueReason);
                        }
                        else if (tex != null)
                        {
                            verifiedRawTextures[id] = tex;
                        }
                    }

                    foreach (var pair in toHeal)
                    {
                        CareerMode.Ui.PartIconRenderer.RequestRender(pair.Value, pair.Key, null);
                        healedCount++;
                    }

                    if (!loggedIconDiag || healedCount > 0)
                    {
                        bool firstAudit = !loggedIconDiag;
                        loggedIconDiag = true;
                        lastStructureSignature = ComputeStructureSignature(pickGrid);
                        CareerLog.Info(string.Format(
                            "Build PickGrid icon audit (frame={0}): slots={1}, rawImages={2}, mappedObjs={3}, nullTex={4}, uncreatedRt={5}, blankRt={6}, hidden={7}, zeroSize={8}, healed={9}{10}",
                            Time.frameCount,
                            totalSlots,
                            allRaws.Count,
                            variantBySlotObj.Count,
                            nullTexCount,
                            uncreatedRtCount,
                            blankRtCount,
                            hiddenCount,
                            zeroSizeCount,
                            healedCount,
                            sampleIssues.Count > 0 ? " [" + string.Join(", ", sampleIssues.ToArray()) + "]" : ""));

                        if (firstAudit && sampleSlots.Count > 0)
                        {
                            CareerLog.Info("Build PickGrid icon samples: " + string.Join(" | ", sampleSlots.ToArray()));
                        }
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("PickGridIconWatchdog audit warning: " + e.Message);
                }
            }

            private static string DescribeVariant(VariantRef vr)
            {
                if (vr == null) return "null";
                try
                {
                    if (vr.part != null && !string.IsNullOrEmpty(vr.part.name))
                        return vr.part.name;
                    string id = vr.GetNameID();
                    if (!string.IsNullOrEmpty(id))
                        return id;
                }
                catch { }
                return "?";
            }

            private static string DescribeTexture(Texture tex)
            {
                if (tex == null) return "null";
                if (tex is RenderTexture rt)
                    return string.Format("RT({0}x{1},created={2})", rt.width, rt.height, rt.IsCreated());
                return string.Format("{0}({1}x{2})", tex.GetType().Name, tex.width, tex.height);
            }

            private static string DescribeAncestorComponents(Transform t, Transform stopAt)
            {
                var names = new List<string>();
                Transform cur = t;
                for (int i = 0; i < 3 && cur != null && cur != stopAt; i++)
                {
                    foreach (Component c in cur.GetComponents<Component>())
                    {
                        if (c == null || c is Transform || c is CanvasRenderer) continue;
                        string n = c.GetType().Name;
                        if (!names.Contains(n)) names.Add(n);
                    }
                    cur = cur.parent;
                }
                return string.Join(",", names.ToArray());
            }

            private static List<RawImage> CollectPickGridRawImages(PickGridUI pickGrid, Dictionary<GameObject, VariantRef> variantBySlotObj)
            {
                var list = new List<RawImage>();
                var seenIds = new HashSet<int>();
                if (pickGrid == null) return list;

                foreach (RawImage r in pickGrid.GetComponentsInChildren<RawImage>(true))
                {
                    if (r != null && seenIds.Add(r.GetInstanceID()))
                        list.Add(r);
                }

                if (variantBySlotObj != null)
                {
                    foreach (var kv in variantBySlotObj)
                    {
                        if (kv.Key == null) continue;
                        foreach (RawImage r in kv.Key.GetComponentsInChildren<RawImage>(true))
                        {
                            if (r != null && seenIds.Add(r.GetInstanceID()))
                                list.Add(r);
                        }
                    }
                }

                foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
                {
                    try
                    {
                        object val = f.GetValue(pickGrid);
                        if (val is Component comp && comp != null)
                        {
                            foreach (RawImage r in comp.GetComponentsInChildren<RawImage>(true))
                                if (r != null && seenIds.Add(r.GetInstanceID())) list.Add(r);
                        }
                        else if (val is GameObject go && go != null)
                        {
                            foreach (RawImage r in go.GetComponentsInChildren<RawImage>(true))
                                if (r != null && seenIds.Add(r.GetInstanceID())) list.Add(r);
                        }
                    }
                    catch { }
                }

                return list;
            }

            private static Dictionary<GameObject, VariantRef> CollectPickGridVariantMap(PickGridUI pickGrid)
            {
                var map = new Dictionary<GameObject, VariantRef>();
                if (pickGrid == null) return map;

                try
                {
                    foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
                    {
                        object val = f.GetValue(pickGrid);
                        ScanObjectForIconVariantLinks(val, map, depth: 0);
                    }
                    foreach (PropertyInfo p in typeof(PickGridUI).GetProperties(AnyFlags))
                    {
                        if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                        if (p.PropertyType == typeof(GameObject) || p.PropertyType == typeof(Transform)) continue;
                        try
                        {
                            object val = p.GetValue(pickGrid, null);
                            ScanObjectForIconVariantLinks(val, map, depth: 0);
                        }
                        catch { }
                    }
                }
                catch { }

                return map;
            }

            private static void ScanObjectForIconVariantLinks(object obj, Dictionary<GameObject, VariantRef> map, int depth)
            {
                if (obj == null || depth > 2) return;

                if (obj is IDictionary dict)
                {
                    foreach (DictionaryEntry de in dict)
                    {
                        VariantRef keyVr = de.Key as VariantRef;
                        VariantRef valVr = de.Value as VariantRef;
                        GameObject go = ExtractGameObjectFromObj(de.Value) ?? ExtractGameObjectFromObj(de.Key);
                        VariantRef vr = keyVr ?? valVr ?? ExtractVariantFromObj(de.Value) ?? ExtractVariantFromObj(de.Key);
                        if (go != null && vr != null && !map.ContainsKey(go))
                            map[go] = vr;
                        else if (depth < 2 && (de.Value is IEnumerable || de.Value != null))
                            ScanObjectForIconVariantLinks(de.Value, map, depth + 1);
                    }
                }
                else if (obj is IEnumerable seq && !(obj is string))
                {
                    foreach (object item in seq)
                    {
                        if (item == null) continue;
                        GameObject go = ExtractGameObjectFromObj(item);
                        VariantRef vr = ExtractVariantFromObj(item);
                        if (go != null && vr != null && !map.ContainsKey(go))
                            map[go] = vr;
                        else if (depth < 2 && !(item is Component) && !(item is UnityEngine.Object))
                            ScanObjectForIconVariantLinks(item, map, depth + 1);
                    }
                }
            }

            private static bool IsUnderCategoriesMenu(Transform t, Transform pickGridRoot)
            {
                Transform cur = t;
                while (cur != null && cur != pickGridRoot)
                {
                    foreach (Component c in cur.GetComponents<Component>())
                    {
                        if (c == null) continue;
                        string tn = c.GetType().Name;
                        if (tn.IndexOf("CategoriesMenu", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    cur = cur.parent;
                }
                return false;
            }

            private static GameObject ExtractGameObjectFromObj(object obj)
            {
                if (obj == null) return null;
                if (obj is GameObject go) return go;
                if (obj is Component comp) return comp.gameObject;
                return null;
            }

            private static VariantRef ResolveVariantForRawImage(RawImage raw, Dictionary<GameObject, VariantRef> map)
            {
                if (raw == null) return null;

                Transform cur = raw.transform;
                for (int hops = 0; hops < 4 && cur != null; hops++)
                {
                    if (cur.GetComponent<PickGridUI>() != null) break;

                    VariantRef mapped;
                    if (map.TryGetValue(cur.gameObject, out mapped) && mapped != null)
                        return mapped;

                    foreach (Component comp in cur.GetComponents<Component>())
                    {
                        if (comp == null || comp is Transform || comp is CanvasRenderer || comp is RawImage || comp is Image)
                            continue;
                        if (comp.GetType().Name.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;

                        VariantRef vr = ExtractVariantFromObj(comp);
                        if (vr != null) return vr;
                    }

                    cur = cur.parent;
                }

                return null;
            }

            private static VariantRef ExtractVariantFromObj(object obj)
            {
                if (obj == null) return null;
                if (obj is VariantRef direct) return direct;

                Type t = obj.GetType();
                if (t.IsPrimitive || t == typeof(string)) return null;

                foreach (FieldInfo f in t.GetFields(AnyFlags))
                {
                    if (typeof(VariantRef).IsAssignableFrom(f.FieldType))
                    {
                        VariantRef vr = f.GetValue(obj) as VariantRef;
                        if (vr != null) return vr;
                    }
                }

                foreach (PropertyInfo p in t.GetProperties(AnyFlags))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                    if (typeof(VariantRef).IsAssignableFrom(p.PropertyType))
                    {
                        try
                        {
                            VariantRef vr = p.GetValue(obj, null) as VariantRef;
                            if (vr != null) return vr;
                        }
                        catch { }
                    }
                }

                return null;
            }

            private static bool IsRenderTextureBlank(RenderTexture rt)
            {
                if (rt == null || !rt.IsCreated() || rt.width <= 0 || rt.height <= 0)
                    return true;

                RenderTexture prevActive = RenderTexture.active;
                RenderTexture probeRt = null;
                Texture2D probeTex = null;
                Texture2D fullTex = null;

                try
                {
                    // Stage 1: ultra-fast 16x16 downsample alpha scan
                    probeRt = RenderTexture.GetTemporary(16, 16, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(rt, probeRt);
                    RenderTexture.active = probeRt;

                    probeTex = new Texture2D(16, 16, TextureFormat.RGBA32, false);
                    probeTex.ReadPixels(new Rect(0, 0, 16, 16), 0, 0, false);
                    Color32[] tiny = probeTex.GetPixels32();
                    for (int i = 0; i < tiny.Length; i++)
                    {
                        if (tiny[i].a > 1)
                            return false;
                    }

                    // Stage 2: confirm at native resolution (only runs if 16x16 saw 0 alpha)
                    if (rt.width <= 512 && rt.height <= 512)
                    {
                        RenderTexture.active = rt;
                        fullTex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
                        fullTex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                        Color32[] full = fullTex.GetPixels32();
                        for (int i = 0; i < full.Length; i++)
                        {
                            if (full[i].a > 2)
                                return false;
                        }
                        return true;
                    }

                    return true;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    RenderTexture.active = prevActive;
                    if (probeRt != null) RenderTexture.ReleaseTemporary(probeRt);
                    if (probeTex != null) UnityEngine.Object.DestroyImmediate(probeTex);
                    if (fullTex != null) UnityEngine.Object.DestroyImmediate(fullTex);
                }
            }
        }

        [HarmonyPatch(typeof(PickGridUI), "Initialize")]
        private static class PickGridUIInitializePatch
        {
            [HarmonyPrefix]
            private static void Prefix(PickGridUI __instance)
            {
                isInitializingPickGrid = true;
                try
                {
                    CompositeScienceParts.EnsureRegistered();
                    if (CareerSafe.IsCareerActive())
                    {
                        TreeInjector.EnsureBuilt();
                        TreeInjector.InstallPacks();
                        HashSet<PickCategory> visibleCats = CollectVisiblePickCategories(__instance);
                        PickCategory rcsCat = ResolveRcsCategory(__instance, visibleCats);
                        NormalizeRcsBlockTags(rcsCat, visibleCats);
                    }
                    PickCategory sciCat = ResolveScienceCategory();
                    NormalizeSciencePartTags(sciCat);
                    TryInjectScienceIntoResourcesLoaderCache(sciCat);
                    EnsureScienceInCategoryOrder(__instance, sciCat);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("PickGridUI Initialize Prefix warning: " + e.Message);
                }
            }

            [HarmonyPostfix]
            private static void Postfix(PickGridUI __instance)
            {
                try
                {
                    pickGridInitializedOnce = true;
                    VerifyAndFixScienceCategory(__instance);
                    if (CareerSafe.IsCareerActive())
                    {
                        VerifyAndFixRcsCategory(__instance);
                        LogBuildVariantSummaryOnce();
                    }
                    LogPickGridSchemaAndCreatorOnce(__instance);
                    EnsureIconWatchdog(__instance);
                }
                catch (Exception e)
                {
                    CareerLog.Warn("PickGridUI Initialize Postfix warning: " + e.Message);
                }
            }

            private static void LogPickGridSchemaAndCreatorOnce(PickGridUI pickGrid)
            {
                if (loggedSchemaDiag || pickGrid == null) return;
                loggedSchemaDiag = true;
                try
                {
                    var fieldDesc = new List<string>();
                    foreach (FieldInfo f in typeof(PickGridUI).GetFields(AnyFlags))
                    {
                        string extra = "";
                        try
                        {
                            object val = f.GetValue(pickGrid);
                            if (val is ICollection col) extra = "(count=" + col.Count + ")";
                            else if (val == null) extra = "(null)";
                        }
                        catch { }
                        fieldDesc.Add(f.Name + ":" + f.FieldType.Name + extra);
                    }
                    CareerLog.Info("PickGridUI Initialize (frame=" + Time.frameCount + ") fields: " + string.Join(", ", fieldDesc.ToArray()));

                    Type picType = AccessTools.TypeByName("SFS.Parts.PartIconCreator");
                    if (picType != null)
                    {
                        object main = AccessTools.Field(picType, "main")?.GetValue(null)
                                   ?? AccessTools.Property(picType, "main")?.GetValue(null, null);
                        if (main == null)
                        {
                            CareerLog.Warn("PartIconCreator.main is NULL at PickGridUI.Initialize (frame=" + Time.frameCount + ")");
                        }
                        else
                        {
                            var picDesc = new List<string>();
                            foreach (FieldInfo f in picType.GetFields(AnyFlags))
                            {
                                if (f.IsStatic) continue;
                                try
                                {
                                    object v = f.GetValue(main);
                                    if (v is Camera cam && cam != null)
                                    {
                                        picDesc.Add(string.Format("{0}:Camera(en={1},mask={2},rt={3},ortho={4:0.##},pos={5})",
                                            f.Name, cam.enabled, cam.cullingMask, cam.targetTexture != null, cam.orthographicSize, cam.transform.position));
                                    }
                                    else
                                    {
                                        picDesc.Add(f.Name + "=" + (v != null ? v.GetType().Name : "null"));
                                    }
                                }
                                catch { }
                            }
                            CareerLog.Info("PartIconCreator.main state (frame=" + Time.frameCount + "): " + string.Join(", ", picDesc.ToArray()));
                        }
                    }
                }
                catch (Exception e)
                {
                    CareerLog.Warn("LogPickGridSchemaAndCreatorOnce warning: " + e.Message);
                }
            }

            private static void LogBuildVariantSummaryOnce()
            {
                if (loggedVariantSummaryDiag) return;
                loggedVariantSummaryDiag = true;
                if (Base.partsLoader == null || Base.partsLoader.partVariants == null || CareerState.main == null) return;

                int total = Base.partsLoader.partVariants.Count;
                int unlocked = 0;
                var unlockedParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Base.partsLoader.partVariants)
                {
                    VariantRef vr = kv.Value;
                    if (vr == null) continue;
                    try
                    {
                        if (CareerState.main.HasPart(vr))
                        {
                            unlocked++;
                            if (vr.part != null && !string.IsNullOrEmpty(vr.part.name))
                                unlockedParts.Add(vr.part.name);
                        }
                    }
                    catch { }
                }

                CareerLog.Info(string.Format(
                    "Build PickGrid unlocked: {0}/{1} variants ({2} distinct parts).",
                    unlocked, total, unlockedParts.Count));
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(Exception __exception)
            {
                isInitializingPickGrid = false;
                return __exception;
            }
        }
    }
}
