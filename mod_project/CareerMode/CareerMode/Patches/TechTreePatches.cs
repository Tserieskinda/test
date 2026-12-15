using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// Makes the game's tech tree data come from career_tech_tree.json and enforces
    /// per-variant (per-width) part unlocking instead of vanilla's part.name-only check.
    /// </summary>
    internal static class TechTreePatches
    {
        private static readonly ConditionalWeakTable<Part, string> PartVariantIds = new ConditionalWeakTable<Part, string>();

        public static bool TryGetVariantId(Part part, out string variantId)
        {
            variantId = null;
            return part != null && PartVariantIds.TryGetValue(part, out variantId) && !string.IsNullOrEmpty(variantId);
        }

        [HarmonyPatch(typeof(ResourcesLoader), "Awake")]
        private static class ResourcesLoaderAwake
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    if (CareerSafe.IsCareerActive())
                        TreeInjector.InstallPacks();
                    else
                        TreeInjector.RestoreVanillaPacks();
                }
                catch (Exception e)
                {
                    CareerLog.Warn("ResourcesLoaderAwake guard caught exception: " + e.Message);
                }
            }
        }

        // Tag each Part spawned from any PartsLoader.CreatePart overload taking a VariantRef.
        [HarmonyPatch]
        private static class TagCreatedPartVariant
        {
            [HarmonyTargetMethods]
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
                foreach (var m in typeof(PartsLoader).GetMethods(flags))
                {
                    if (m.Name != nameof(PartsLoader.CreatePart) || m.ReturnType != typeof(Part)) continue;
                    var ps = m.GetParameters();
                    if (ps.Length > 0 && ps[0].ParameterType == typeof(VariantRef))
                        yield return m;
                }
            }

            [HarmonyPostfix]
            private static void Postfix(object[] __args, Part __result)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (__result == null || __args == null || __args.Length == 0) return;
                VariantRef variant = __args[0] as VariantRef;
                if (variant == null) return;
                try
                {
                    string id = variant.GetNameID();
                    if (!string.IsNullOrEmpty(id))
                    {
                        PartVariantIds.Remove(__result);
                        PartVariantIds.Add(__result, id);
                    }
                }
                catch { }
            }
        }

        // Enforce per-variant unlocking across all CareerState.HasPart overloads (Part, VariantRef, or string).
        [HarmonyPatch]
        private static class HasPartPerVariant
        {
            [HarmonyTargetMethods]
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
                foreach (var m in typeof(CareerState).GetMethods(flags))
                {
                    if (m.Name != nameof(CareerState.HasPart) || m.ReturnType != typeof(bool)) continue;
                    if (m.GetParameters().Length == 1)
                        yield return m;
                }
            }

            [HarmonyPrefix]
            private static bool Prefix(object[] __args, ref bool __result)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return true;
                    if (!TreeInjector.EnsureBuilt()) return true;
                    if (__args == null || __args.Length == 0 || __args[0] == null) { __result = false; return false; }

                    object arg = __args[0];

                    VariantRef vr = arg as VariantRef;
                    if (vr != null)
                    {
                        string vid = null;
                        try { vid = vr.GetNameID(); } catch { }
                        __result = (!string.IsNullOrEmpty(vid) && TreeInjector.IsVariantUnlocked(vid)) ||
                                   (vr.part != null && (TreeInjector.IsAlwaysUnlockedBasePart(vr.part.name) || CareerMissions.IsPartTemporarilyLoaned(vr.part.name) || CareerExperiments.IsPartTemporarilyLoaned(vr.part.name))) ||
                                   (vr.part != null && CareerState.main != null && CareerState.main.state != null &&
                                    CareerState.main.state.unlocked_Parts != null &&
                                    CareerState.main.state.unlocked_Parts.Contains(vr.part.name));
                        return false;
                    }

                    string str = arg as string;
                    if (str != null)
                    {
                        __result = TreeInjector.IsVariantUnlocked(str) ||
                                   TreeInjector.IsPartNameUnlocked(str) ||
                                   CareerMissions.IsPartTemporarilyLoaned(str) ||
                                   CareerMissions.IsVariantTemporarilyLoaned(str) ||
                                   CareerExperiments.IsPartTemporarilyLoaned(str) ||
                                   CareerExperiments.IsVariantTemporarilyLoaned(str);
                        return false;
                    }

                    Part part = arg as Part;
                    if (part == null) { __result = false; return false; }

                    if (TreeInjector.IsAlwaysUnlockedBasePart(part.name) ||
                        CareerMissions.IsPartTemporarilyLoaned(part.name) ||
                        CareerExperiments.IsPartTemporarilyLoaned(part.name) ||
                        (CareerState.main != null && CareerState.main.state != null &&
                         CareerState.main.state.unlocked_Parts != null &&
                         CareerState.main.state.unlocked_Parts.Contains(part.name)))
                    {
                        __result = true;
                        return false;
                    }

                    string variantId;
                    if (PartVariantIds.TryGetValue(part, out variantId) && !string.IsNullOrEmpty(variantId))
                    {
                        __result = TreeInjector.IsVariantUnlocked(variantId);
                        return false;
                    }

                    // Blueprint / PartSave / prefab path: fall back to part.name + width variable check
                    __result = TreeInjector.IsPartUnlockedFallback(part);
                    return false;
                }
                catch (Exception e)
                {
                    CareerLog.Warn("HasPartPerVariant guard caught exception: " + e.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(TT_Builder), "GetAssets")]
        private static class GetAssetsReplace
        {
            [HarmonyPostfix]
            private static void Postfix(ref I_TechTreeData[] __result)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    if (!TreeInjector.EnsureBuilt()) return;
                    __result = TreeInjector.Packs.Values.Cast<I_TechTreeData>().ToArray();
                }
                catch (Exception e) { CareerLog.Warn("GetAssetsReplace warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(TT_Builder), nameof(TT_Builder.SetupRuntimeDictionary))]
        private static class SetupElementsReplace
        {
            [HarmonyPrefix]
            private static void Prefix(TT_Builder __instance)
            {
                try
                {
                    if (__instance == null || !CareerSafe.IsCareerActive()) return;
                    if (TreeInjector.EnsureBuilt()) __instance.elements = TreeInjector.Elements;
                }
                catch (Exception e) { CareerLog.Warn("SetupElementsReplace warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(TT_Creator), nameof(TT_Creator.CreateTrees))]
        private static class CreateTreesRoots
        {
            [HarmonyPrefix]
            private static void Prefix(TreeComponent[] trees)
            {
                try
                {
                    if (!CareerSafe.IsCareerActive()) return;
                    if (trees == null || !TreeInjector.EnsureBuilt()) return;
                    foreach (TreeComponent tree in trees)
                    {
                        if (tree == null) continue;
                        TreeComponent.Root[] old = tree.roots ?? new TreeComponent.Root[0];
                        TreeComponent.Root first = old.Length > 0 ? old[0] : new TreeComponent.Root();
                        tree.roots = new[] { new TreeComponent.Root { codeName = TreeInjector.RootCode, position = first.position } };
                    }
                }
                catch (Exception e) { CareerLog.Warn("CreateTreesRoots warning: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(TechTreeData_Static), nameof(TechTreeData_Static.IsUnlocked))]
        private static class ExtraParents
        {
            [HarmonyPostfix]
            private static void Postfix(I_TechTreeData a, ref bool __result)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (!__result || !TreeInjector.Built || a == null) return;
                try
                {
                    TreeElement el;
                    if (!TreeInjector.ElementByCode.TryGetValue(a.Name_ID, out el) || el.AlsoRequires == null) return;
                    foreach (string req in el.AlsoRequires)
                    {
                        TT_Builder.TT_Element other;
                        if (TT_Builder.main != null && TT_Builder.main.elements_Dictionary != null &&
                            TT_Builder.main.elements_Dictionary.TryGetValue(TreeInjector.CodeOf(req), out other) && !other.asset.IsComplete)
                        {
                            __result = false;
                            return;
                        }
                    }
                }
                catch (Exception e) { CareerLog.Warn("Extra-parent check failed: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(CareerState), nameof(CareerState.HasFeature))]
        private static class KeepLegacyFeatures
        {
            private static HashSet<string> legacy;
            private static HashSet<string> Legacy()
            {
                if (legacy != null) return legacy;
                legacy = new HashSet<string>();
                foreach (string field in new[] { "throttleFeature", "heatShieldFeature" })
                {
                    try
                    {
                        System.Reflection.FieldInfo f = AccessTools.Field(typeof(WorldSave.CareerState), field);
                        if (f == null) { CareerLog.Warn("Game has no CareerState." + field + "; skipping that feature override."); continue; }
                        object v = f.GetValue(null);
                        if (v is ValueTuple<WorldSave.CareerState.UnlockType, string>)
                            legacy.Add(((ValueTuple<WorldSave.CareerState.UnlockType, string>)v).Item2);
                    }
                    catch (Exception e) { CareerLog.Warn("Feature lookup '" + field + "' failed: " + e.Message); }
                }
                return legacy;
            }

            [HarmonyPostfix]
            private static void Postfix(ValueTuple<WorldSave.CareerState.UnlockType, string> a, ref bool __result)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (__result || !TreeInjector.Built) return;
                try { if (Legacy().Contains(a.Item2)) __result = true; }
                catch (Exception) { }
            }
        }
    }
}
