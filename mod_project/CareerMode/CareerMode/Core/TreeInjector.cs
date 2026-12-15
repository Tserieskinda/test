using System;
using System.Collections.Generic;
using System.Linq;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Replaces the vanilla career tech tree with career_tech_tree.json:
    /// one runtime TT_PartPackData per tile, one TT_Element per tile, packs registered in ResourcesLoader.
    /// Also tracks variant-to-pack ownership so unlocking 4m tanks does not unlock 6m/8m/10m/12m tanks.
    /// </summary>
    public static class TreeInjector
    {
        /// <summary>Vanilla treats the pack named "Basics" as always owned, so our root tile takes that name.</summary>
        public const string RootCode = "Basics";

        /// <summary>Builder x offsets are multiplied by this to get tree-UI units.</summary>
        public static float AnchorScaleX = 1.0f;

        public static bool Built;
        private static float retryAfterRealtime;
        private static GameObject holder;

        public static readonly Dictionary<string, TT_PartPackData> Packs = new Dictionary<string, TT_PartPackData>();
        public static readonly Dictionary<string, TreeElement> ElementByCode = new Dictionary<string, TreeElement>();
        private static readonly Dictionary<string, string> codeByName = new Dictionary<string, string>();
        private static readonly Dictionary<string, List<string>> variantToPacks = new Dictionary<string, List<string>>();
        private static readonly Dictionary<string, string> variantIdToPartName = new Dictionary<string, string>();
        private static readonly Dictionary<string, List<VariantRef>> partNameToVariants = new Dictionary<string, List<VariantRef>>();
        private static readonly Dictionary<string, double> variantToCostK = new Dictionary<string, double>();
        private static readonly Dictionary<string, VariantRef> previewVariantByBuilderId = new Dictionary<string, VariantRef>();

        public static List<TT_Builder.TT_Element> Elements = new List<TT_Builder.TT_Element>();

        public static string CodeOf(string nameId)
        {
            string c;
            return codeByName.TryGetValue(nameId, out c) ? c : nameId;
        }

        public static string GetPartNameForVariantId(string variantId)
        {
            if (string.IsNullOrEmpty(variantId)) return null;
            string p;
            return variantIdToPartName.TryGetValue(variantId, out p) ? p : null;
        }

        public static bool IsPackUnlocked(string packCode)
        {
            if (string.IsNullOrEmpty(packCode)) return false;
            if (packCode == RootCode) return true;
            if (CareerState.main == null) return false;
            if (CareerState.main.HasUpgrade(packCode)) return true;
            return CareerState.main.state != null &&
                   CareerState.main.state.unlocked_Upgrades != null &&
                   CareerState.main.state.unlocked_Upgrades.Contains(packCode);
        }

        public static bool IsAlwaysUnlockedBasePart(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            return string.Equals(partName, "CapsuleNew", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(partName, "Capsule", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(partName, "Crew_New", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(partName, "Parachute", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(partName, "Python Booster", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(partName, "cp_sci_thermometer", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsVariantUnlocked(string variantId)
        {
            if (string.IsNullOrEmpty(variantId)) return false;
            if (CareerMissions.IsVariantTemporarilyLoaned(variantId) || CareerExperiments.IsVariantTemporarilyLoaned(variantId)) return true;
            List<string> packCodes;
            if (!variantToPacks.TryGetValue(variantId, out packCodes)) return false;
            foreach (string code in packCodes)
                if (IsPackUnlocked(code)) return true;
            return false;
        }

        public static bool IsPartPermanentlyUnlocked(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            if (IsAlwaysUnlockedBasePart(partName)) return true;
            if (CareerState.main != null && CareerState.main.state != null &&
                CareerState.main.state.unlocked_Parts != null &&
                CareerState.main.state.unlocked_Parts.Contains(partName))
                return true;

            List<VariantRef> known;
            if (!partNameToVariants.TryGetValue(partName, out known) || known.Count == 0)
                return false;

            foreach (VariantRef v in known)
            {
                List<string> packCodes;
                if (variantToPacks.TryGetValue(v.GetNameID(), out packCodes))
                {
                    foreach (string code in packCodes)
                        if (IsPackUnlocked(code)) return true;
                }
            }
            return false;
        }

        public static bool IsPartNameUnlocked(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            if (CareerMissions.IsPartTemporarilyLoaned(partName) || CareerExperiments.IsPartTemporarilyLoaned(partName)) return true;
            return IsPartPermanentlyUnlocked(partName);
        }

        public static VariantRef GetPreviewVariant(string builderPartId)
        {
            if (string.IsNullOrEmpty(builderPartId)) return null;
            VariantRef v;
            if (previewVariantByBuilderId.TryGetValue(builderPartId, out v) && v != null)
                return v;
            List<VariantRef> matches = PartResolver.ResolveAll(builderPartId);
            if (matches.Count > 0)
            {
                previewVariantByBuilderId[builderPartId] = matches[0];
                return matches[0];
            }
            return null;
        }

        public static bool TryGetVariantCostK(string variantId, out double costK)
        {
            costK = 0;
            return !string.IsNullOrEmpty(variantId) && variantToCostK.TryGetValue(variantId, out costK);
        }

        public static bool TryGetPartCostFallback(Part part, out double costK)
        {
            costK = 0;
            if (part == null) return false;

            List<VariantRef> known;
            if (!partNameToVariants.TryGetValue(part.name, out known) || known.Count == 0)
            {
                if (CareerMod.Data != null && CareerMod.Data.PartCostK.TryGetValue(part.name, out costK) && costK >= 0)
                    return true;
                costK = 0;
                return false;
            }

            double partWidth = GetPartWidthOrNaN(part);

            foreach (VariantRef v in known)
            {
                double vc;
                if (!TryGetVariantCostK(v.GetNameID(), out vc) || vc < 0) continue;
                if (double.IsNaN(partWidth)) { costK = vc; return true; }

                float vw;
                if (!PartResolver.TryGetVariantWidth(v, out vw)) { costK = vc; return true; }
                if (Math.Abs(vw - partWidth) <= 0.35 || Math.Abs(vw - partWidth * 2.0) <= 0.45 || Math.Abs(vw * 2.0 - partWidth) <= 0.45)
                {
                    costK = vc;
                    return true;
                }
            }

            double first;
            if (TryGetVariantCostK(known[0].GetNameID(), out first) && first >= 0)
            {
                costK = first;
                return true;
            }
            costK = 0;
            return false;
        }

        private static double GetPartWidthOrNaN(Part part)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.doubleVariables == null)
                return double.NaN;
            var dv = part.variablesModule.doubleVariables;
            if (dv.Has("width_original")) return dv.GetValue("width_original");
            if (dv.Has("width")) return dv.GetValue("width");
            if (dv.Has("size")) return dv.GetValue("size");
            if (dv.Has("base_width")) return dv.GetValue("base_width");
            bool hasA = dv.Has("width_a");
            bool hasB = dv.Has("width_b");
            if (hasA || hasB)
            {
                double wa = hasA ? dv.GetValue("width_a") : 0.0;
                double wb = hasB ? dv.GetValue("width_b") : 0.0;
                return hasA && hasB ? Math.Max(wa, wb) : (hasA ? wa : wb);
            }
            return double.NaN;
        }

        public static double GetPartCostFallback(Part part)
        {
            double c;
            return TryGetPartCostFallback(part, out c) ? c : 0;
        }

        /// <summary>Blueprint / un-tagged Part fallback check when a Part wasn't spawned through PickGridUI.</summary>
        public static bool IsPartUnlockedFallback(Part part)
        {
            if (part == null) return false;

            if (IsAlwaysUnlockedBasePart(part.name) ||
                CareerMissions.IsPartTemporarilyLoaned(part.name) || CareerExperiments.IsPartTemporarilyLoaned(part.name))
                return true;

            // Check legacy single-part unlocks if present in CareerState
            if (CareerState.main != null && CareerState.main.state != null &&
                CareerState.main.state.unlocked_Parts != null &&
                CareerState.main.state.unlocked_Parts.Contains(part.name))
                return true;

            List<VariantRef> known;
            if (!partNameToVariants.TryGetValue(part.name, out known) || known.Count == 0)
                return false;

            // If a UI/filter query passes the raw Part prefab asset (not instantiated into any scene),
            // unlock the part family whenever any of its variants is unlocked; per-variant checks filter variants individually.
            if (part.gameObject == null || !part.gameObject.scene.IsValid())
            {
                foreach (VariantRef v in known)
                    if (IsVariantUnlocked(v.GetNameID())) return true;
                return false;
            }

            // If all variants of this part live in unlocked packs, or if it only has one width, allow any unlocked variant
            double partWidth = GetPartWidthOrNaN(part);

            foreach (VariantRef v in known)
            {
                if (!IsVariantUnlocked(v.GetNameID())) continue;
                if (double.IsNaN(partWidth)) return true;

                float vw;
                if (!PartResolver.TryGetVariantWidth(v, out vw)) return true;
                if (Math.Abs(vw - partWidth) <= 0.35 || Math.Abs(vw - partWidth * 2.0) <= 0.45 || Math.Abs(vw * 2.0 - partWidth) <= 0.45)
                    return true;
            }

            return false;
        }

        private static bool AllPacksAlive()
        {
            if (holder == null || Packs.Count == 0) return false;
            foreach (var kv in Packs)
            {
                if (kv.Value == null) return false;
            }
            return true;
        }

        public static bool EnsureBuilt()
        {
            if (Built && AllPacksAlive()) return true;
            if (Built && !AllPacksAlive())
            {
                CareerLog.Warn("TreeInjector detected destroyed tech tree holder/packs — rebuilding.");
                Built = false;
            }

            if (Time.unscaledTime < retryAfterRealtime) return false;

            CareerData data = CareerMod.Data;
            if (data == null)
            {
                retryAfterRealtime = Time.unscaledTime + 3.0f;
                CareerLog.Error("No tree data loaded; vanilla tree left in place.");
                return false;
            }

            if (Base.partsLoader == null || Base.partsLoader.partVariants == null) return false;

            try
            {
                CompositeScienceParts.EnsureRegistered();
                Build(data);
                Built = true;
                retryAfterRealtime = 0f;
                InstallPacks();
                MigrateLegacyScienceTileUpgrades();
                return true;
            }
            catch (Exception e)
            {
                Built = false;
                retryAfterRealtime = Time.unscaledTime + 2.0f;
                CareerLog.Error("Tree build failed, vanilla tree left in place: " + e);
                return false;
            }
        }

        private static Dictionary<string, TT_PartPackData> vanillaPartPacks;

        public static void InstallPacks()
        {
            try
            {
                if (ResourcesLoader.main == null) return;
                if (vanillaPartPacks == null && ResourcesLoader.main.partPacks != null)
                    vanillaPartPacks = new Dictionary<string, TT_PartPackData>(ResourcesLoader.main.partPacks);

                if (!Built || !AllPacksAlive()) return;
                ResourcesLoader.main.partPacks = new Dictionary<string, TT_PartPackData>(Packs);
            }
            catch (Exception e)
            {
                CareerLog.Warn("InstallPacks warning: " + e.Message);
            }
        }

        public static void RestoreVanillaPacks()
        {
            try
            {
                if (ResourcesLoader.main == null || vanillaPartPacks == null) return;
                ResourcesLoader.main.partPacks = new Dictionary<string, TT_PartPackData>(vanillaPartPacks);
            }
            catch (Exception e)
            {
                CareerLog.Warn("RestoreVanillaPacks warning: " + e.Message);
            }
        }

        private static void MergeVanillaBasics(List<VariantRef> refs)
        {
            TT_PartPackData vanilla;
            if (ResourcesLoader.main == null || ResourcesLoader.main.partPacks == null ||
                !ResourcesLoader.main.partPacks.TryGetValue(RootCode, out vanilla) || vanilla == null || vanilla.parts == null)
                return;

            int added = 0;
            foreach (VariantRef v in vanilla.parts)
            {
                if (v == null || v.part == null) continue;
                if (refs.Any(r => r.GetNameID() == v.GetNameID())) continue;
                refs.Add(v);
                added++;
            }

            if (added > 0) CareerLog.Warn("Added " + added + " vanilla Basics part(s) to the starting tile.");
        }

        private static void Build(CareerData data)
        {
            List<TreeElement> tiles = data.File.Elements.Where(e => e.Kind == "tile").ToList();
            Dictionary<string, TreeElement> tileByName = tiles.ToDictionary(t => t.NameId, t => t);
            TreeElement root = tiles.FirstOrDefault(t => string.IsNullOrEmpty(t.ParentNameId) || !tileByName.ContainsKey(t.ParentNameId));
            if (root == null) throw new InvalidOperationException("Tree has no root tile.");

            int roots = tiles.Count(t => string.IsNullOrEmpty(t.ParentNameId) || !tileByName.ContainsKey(t.ParentNameId));
            if (roots > 1) CareerLog.Warn(roots + " root tiles found; only '" + root.NameId + "' is attached.");

            holder = new GameObject("CareerMode_TechTree");
            holder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            holder.hideFlags = HideFlags.HideAndDontSave;

            Packs.Clear();
            ElementByCode.Clear();
            codeByName.Clear();
            variantToPacks.Clear();
            variantIdToPartName.Clear();
            partNameToVariants.Clear();
            variantToCostK.Clear();
            previewVariantByBuilderId.Clear();
            Elements = new List<TT_Builder.TT_Element>();
            PartResolver.Unresolved.Clear();
            PartResolver.Ignored.Clear();

            foreach (TreeElement t in tiles)
                codeByName[t.NameId] = ReferenceEquals(t, root) ? RootCode : t.NameId;

            int resolvedParts = 0, totalParts = 0, totalVariants = 0;
            foreach (TreeElement t in tiles)
            {
                string code = codeByName[t.NameId];
                GameObject go = new GameObject(code);
                go.transform.SetParent(holder.transform, false);

                TT_PartPackData pack = go.AddComponent<TT_PartPackData>();
                pack.displayName = t.NameId;
                pack.center = false;
                pack.cost = ReferenceEquals(t, root) ? 0 : t.ScienceCost;

                var refs = new List<VariantRef>();
                foreach (TreePart p in t.Parts)
                {
                    totalParts++;
                    List<VariantRef> matches = PartResolver.ResolveAll(p.Id);
                    if (matches.Count > 0)
                    {
                        resolvedParts++;
                        if (!previewVariantByBuilderId.ContainsKey(p.Id))
                            previewVariantByBuilderId[p.Id] = matches[0];
                        foreach (VariantRef v in matches)
                        {
                            if (!refs.Contains(v)) refs.Add(v);
                            if (p.CostK >= 0)
                                variantToCostK[v.GetNameID()] = p.CostK;
                        }
                    }
                }

                if (ReferenceEquals(t, root) && refs.Count == 0)
                    MergeVanillaBasics(refs);

                foreach (VariantRef v in refs)
                {
                    string vid = v.GetNameID();
                    List<string> codes;
                    if (!variantToPacks.TryGetValue(vid, out codes))
                    {
                        codes = new List<string>();
                        variantToPacks[vid] = codes;
                    }
                    if (!codes.Contains(code)) codes.Add(code);

                    if (v.part != null)
                    {
                        variantIdToPartName[vid] = v.part.name;
                        List<VariantRef> pvs;
                        if (!partNameToVariants.TryGetValue(v.part.name, out pvs))
                        {
                            pvs = new List<VariantRef>();
                            partNameToVariants[v.part.name] = pvs;
                        }
                        if (!pvs.Contains(v)) pvs.Add(v);
                    }
                    totalVariants++;
                }

                pack.parts = refs.ToArray();
                Packs[code] = pack;
                ElementByCode[code] = t;
            }

            foreach (TreeElement t in tiles)
            {
                string code = codeByName[t.NameId];
                string parentCode = "";
                float dx = 0f;
                if (!ReferenceEquals(t, root) && tileByName.ContainsKey(t.ParentNameId ?? ""))
                {
                    TreeElement p = tileByName[t.ParentNameId];
                    parentCode = codeByName[p.NameId];
                    dx = (t.Anchor.X - p.Anchor.X) * AnchorScaleX;
                }

                float ax = Mathf.Approximately(dx, -1f) ? -1.001f : dx;
                Elements.Add(new TT_Builder.TT_Element(code, parentCode, new Vector2(ax, -1f)));
            }

            CareerLog.Info("Tree built: " + tiles.Count + " tiles, " + resolvedParts + "/" + totalParts + " builder parts resolved (" + totalVariants + " variants mapped out of " + Base.partsLoader.partVariants.Count + " loaded, " + PartResolver.Ignored.Count + " optional/ignored).");
            if (PartResolver.Unresolved.Count > 0)
                CareerLog.Warn("Unresolved builder part ids (add to Data/part_aliases.json): " + string.Join(", ", PartResolver.Unresolved.OrderBy(s => s).ToArray()));

            var unmappedParts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (VariantRef v in Base.partsLoader.partVariants.Values)
            {
                if (v == null || v.part == null || string.IsNullOrEmpty(v.part.name)) continue;
                if (!partNameToVariants.ContainsKey(v.part.name))
                    unmappedParts.Add(v.part.name);
            }
            if (unmappedParts.Count > 0)
            {
                string[] sample = unmappedParts.Take(25).ToArray();
                CareerLog.Info("Loaded parts outside career tech tree (" + unmappedParts.Count + " part names): " + string.Join(", ", sample) + (unmappedParts.Count > 25 ? ", ..." : ""));
            }
        }

        private static readonly KeyValuePair<string, string>[] LegacyScienceTileRenames =
        {
            new KeyValuePair<string, string>("Science Instrumentation I", "Atmospheric Telemetry"),
            new KeyValuePair<string, string>("Science Instrumentation II", "Orbital Magnetometry"),
            new KeyValuePair<string, string>("Science Instrumentation III", "Planetary Core Drilling"),
            new KeyValuePair<string, string>("Science Instrumentation IV", "Microgravity Laboratories"),
            new KeyValuePair<string, string>("Science Instrumentation V", "Deep-Space Spectrometry")
        };

        public static void MigrateLegacyScienceTileUpgrades()
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return;

            var list = CareerState.main.state.unlocked_Upgrades;
            foreach (var pair in LegacyScienceTileRenames)
            {
                if (list.Contains(pair.Key) && !list.Contains(pair.Value))
                    list.Add(pair.Value);
            }
        }
    }
}
