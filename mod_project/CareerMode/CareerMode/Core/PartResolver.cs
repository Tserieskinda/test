using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SFS;
using SFS.Parts.Modules;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Maps builder part ids (e.g. "Fuel Tank@4", "Fairing@3") to one or more game VariantRefs.
    /// Reads Data/part_aliases.json (or embedded fallback), supports single strings, arrays,
    /// "__ignore" for non-1.7 parts, and "@width:PartName:TargetWidth" dynamic matching.
    /// </summary>
    public static class PartResolver
    {
        private const string AliasesFileName = "part_aliases.json";
        private static Dictionary<string, string[]> aliases = new Dictionary<string, string[]>();
        public static readonly HashSet<string> Unresolved = new HashSet<string>();
        public static readonly HashSet<string> Ignored = new HashSet<string>();

        public static void LoadAliases(string modFolder)
        {
            aliases = new Dictionary<string, string[]>();
            string path = Path.Combine(Path.Combine(modFolder ?? "", "Data"), AliasesFileName);
            string json = null;

            if (File.Exists(path))
            {
                try { json = File.ReadAllText(path); }
                catch (Exception e) { CareerLog.Error("Failed reading " + path + ": " + e.Message); }
            }
            else
            {
                json = ReadEmbedded();
                if (!string.IsNullOrEmpty(json))
                    CareerLog.Info("Using built-in part_aliases.json (copy Data/part_aliases.json next to DLL to customise).");
            }

            if (string.IsNullOrEmpty(json)) return;

            try
            {
                JObject obj = JObject.Parse(json);
                foreach (JProperty prop in obj.Properties())
                {
                    if (prop.Value.Type == JTokenType.String)
                    {
                        aliases[prop.Name] = new[] { prop.Value.Value<string>() };
                    }
                    else if (prop.Value.Type == JTokenType.Array)
                    {
                        var list = new List<string>();
                        foreach (JToken tok in (JArray)prop.Value)
                        {
                            string s = tok.Value<string>();
                            if (!string.IsNullOrEmpty(s)) list.Add(s);
                        }
                        aliases[prop.Name] = list.ToArray();
                    }
                }
                CareerLog.Info("Loaded " + aliases.Count + " part alias rules.");
            }
            catch (Exception e) { CareerLog.Error("Bad part_aliases.json: " + e.Message); }
        }

        private static string ReadEmbedded()
        {
            using (Stream st = typeof(PartResolver).Assembly.GetManifestResourceStream(AliasesFileName))
            {
                if (st == null) return null;
                using (StreamReader r = new StreamReader(st)) return r.ReadToEnd();
            }
        }

        public static List<VariantRef> ResolveAll(string builderId)
        {
            var results = new List<VariantRef>();
            if (string.IsNullOrEmpty(builderId)) return results;

            Dictionary<string, VariantRef> variants = Base.partsLoader.partVariants;
            string[] mapped;
            if (aliases != null && aliases.TryGetValue(builderId, out mapped) && mapped != null)
            {
                bool isOptional = false;
                foreach (string entry in mapped)
                {
                    if (entry == "__ignore")
                    {
                        Ignored.Add(builderId);
                        return results;
                    }

                    if (entry == "__optional")
                    {
                        isOptional = true;
                        continue;
                    }

                    if (entry.StartsWith("@width:", StringComparison.Ordinal))
                    {
                        AddWidthMatched(entry, variants, results);
                        continue;
                    }

                    if (entry.StartsWith("@group:", StringComparison.Ordinal))
                    {
                        AddGroupMatched(entry, variants, results);
                        continue;
                    }

                    VariantRef aliased;
                    if (variants.TryGetValue(entry, out aliased))
                    {
                        if (!results.Contains(aliased)) results.Add(aliased);
                        continue;
                    }

                    // Match all variants by part.name (or displayName fallback) for multi-variant / mod parts
                    AddAllByPartNameOrDisplay(variants, entry, results);
                }

                if (results.Count > 0) return results;
                if (isOptional)
                {
                    Ignored.Add(builderId);
                    return results;
                }
            }

            // Fallback: exact part.name (or displayName) match across ALL variants of the part
            AddAllByPartNameOrDisplay(variants, builderId, results);
            if (results.Count > 0) return results;

            Unresolved.Add(builderId);
            return results;
        }

        private static int CompareVariantOrder(VariantRef a, VariantRef b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int cmp = a.variantIndex_A.CompareTo(b.variantIndex_A);
            if (cmp != 0) return cmp;
            cmp = a.variantIndex_B.CompareTo(b.variantIndex_B);
            if (cmp != 0) return cmp;
            try
            {
                return string.CompareOrdinal(a.GetNameID(), b.GetNameID());
            }
            catch
            {
                return 0;
            }
        }

        private static void AddAllByPartNameOrDisplay(Dictionary<string, VariantRef> variants, string name, List<VariantRef> results)
        {
            if (variants == null || string.IsNullOrEmpty(name)) return;

            var byName = new List<VariantRef>();
            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v == null || v.part == null) continue;
                if (string.Equals(v.part.name, name, StringComparison.OrdinalIgnoreCase))
                    byName.Add(v);
            }

            if (byName.Count > 0)
            {
                byName.Sort(CompareVariantOrder);
                foreach (VariantRef v in byName)
                {
                    if (!results.Contains(v)) results.Add(v);
                }
                return;
            }

            var byDisplay = new List<VariantRef>();
            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v == null || v.part == null) continue;
                try
                {
                    string disp = v.part.GetDisplayName();
                    if (!string.IsNullOrEmpty(disp) && string.Equals(disp, name, StringComparison.OrdinalIgnoreCase))
                        byDisplay.Add(v);
                }
                catch { }
            }

            if (byDisplay.Count > 0)
            {
                byDisplay.Sort(CompareVariantOrder);
                foreach (VariantRef v in byDisplay)
                {
                    if (!results.Contains(v)) results.Add(v);
                }
            }
        }

        private static void AddGroupMatched(string rule, Dictionary<string, VariantRef> variants, List<VariantRef> results)
        {
            // Format: "@group:<partName>:<variantIndex_A>"
            string[] parts = rule.Split(':');
            if (parts.Length != 3 || variants == null) return;
            string partName = parts[1];
            int groupA;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out groupA)) return;

            var matches = new List<VariantRef>();
            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v == null || v.part == null) continue;
                if (string.Equals(v.part.name, partName, StringComparison.OrdinalIgnoreCase) && v.variantIndex_A == groupA)
                    matches.Add(v);
            }

            matches.Sort(CompareVariantOrder);
            foreach (VariantRef v in matches)
            {
                if (!results.Contains(v)) results.Add(v);
            }
        }

        private static void AddWidthMatched(string rule, Dictionary<string, VariantRef> variants, List<VariantRef> results)
        {
            // Format: "@width:<partName>:<widthNumber>"
            string[] parts = rule.Split(':');
            if (parts.Length != 3 || variants == null) return;
            string partName = parts[1];
            float targetWidth;
            if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out targetWidth)) return;

            bool matchedThisRule = false;
            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v == null || v.part == null || !string.Equals(v.part.name, partName, StringComparison.OrdinalIgnoreCase)) continue;
                float w;
                if (TryGetVariantWidth(v, out w) && Mathf.Abs(w - targetWidth) <= 0.35f)
                {
                    matchedThisRule = true;
                    if (!results.Contains(v)) results.Add(v);
                }
            }

            // If a part variant uses meter-scaled width (e.g. 2*targetWidth) or no direct match:
            if (!matchedThisRule)
            {
                foreach (KeyValuePair<string, VariantRef> kv in variants)
                {
                    VariantRef v = kv.Value;
                    if (v == null || v.part == null || !string.Equals(v.part.name, partName, StringComparison.OrdinalIgnoreCase)) continue;
                    float w;
                    if (TryGetVariantWidth(v, out w) && Mathf.Abs(w - targetWidth * 2f) <= 0.45f)
                    {
                        matchedThisRule = true;
                        if (!results.Contains(v)) results.Add(v);
                    }
                }
            }

            // Final fallback for multi-variant Fairings when variants don't expose width variables
            if (!matchedThisRule && string.Equals(partName, "Fairing", StringComparison.OrdinalIgnoreCase))
            {
                int tier = Mathf.Clamp(Mathf.RoundToInt(targetWidth) - 2, 0, 5);
                var group0 = new List<VariantRef>();
                var group1 = new List<VariantRef>();
                foreach (KeyValuePair<string, VariantRef> kv in variants)
                {
                    VariantRef v = kv.Value;
                    if (v == null || v.part == null || !string.Equals(v.part.name, "Fairing", StringComparison.OrdinalIgnoreCase)) continue;
                    if (v.variantIndex_A == 0) group0.Add(v);
                    else group1.Add(v);
                }
                group0.Sort((a, b) => a.variantIndex_B.CompareTo(b.variantIndex_B));
                group1.Sort((a, b) => a.variantIndex_B.CompareTo(b.variantIndex_B));

                if (group0.Count > 0)
                {
                    int idx0 = Mathf.Clamp(tier, 0, group0.Count - 1);
                    if (!results.Contains(group0[idx0])) results.Add(group0[idx0]);
                }
                if (group1.Count > 0)
                {
                    int start = Mathf.Clamp(tier * 2, 0, group1.Count - 1);
                    int end = tier == 5 ? group1.Count - 1 : Mathf.Min(group1.Count - 1, start + 1);
                    for (int i = start; i <= end; i++)
                    {
                        if (!results.Contains(group1[i])) results.Add(group1[i]);
                    }
                }
            }
        }

        private static readonly string[] PrimaryWidthVars =
            { "width_original", "width", "size", "base_width" };

        private static bool TryGetPartDouble(SFS.Parts.Part part, string key, out float value)
        {
            value = 0f;
            if (part != null && part.variablesModule != null && part.variablesModule.doubleVariables != null &&
                part.variablesModule.doubleVariables.Has(key))
            {
                value = (float)part.variablesModule.doubleVariables.GetValue(key);
                return true;
            }
            return false;
        }

        public static bool TryGetVariantWidth(VariantRef v, out float width)
        {
            width = 0f;
            if (v == null) return false;
            try
            {
                Variants.Variant variant = v.GetVariant();

                if (variant != null && variant.changes != null)
                {
                    foreach (string key in PrimaryWidthVars)
                    {
                        foreach (var ch in variant.changes)
                        {
                            if (ch.name == key)
                            {
                                width = (float)ch.numberValue;
                                return true;
                            }
                        }
                    }

                    // Cones / adapters often change width_a and width_b; take max so tip=0 doesn't shadow base=4
                    bool foundEndpoint = false;
                    float maxEndpoint = 0f;
                    foreach (var ch in variant.changes)
                    {
                        if (ch.name == "width_a" || ch.name == "width_b")
                        {
                            float num = (float)ch.numberValue;
                            if (!foundEndpoint || num > maxEndpoint)
                            {
                                maxEndpoint = num;
                                foundEndpoint = true;
                            }
                        }
                    }
                    if (foundEndpoint)
                    {
                        width = maxEndpoint;
                        return true;
                    }
                }

                if (v.part != null && v.part.variablesModule != null && v.part.variablesModule.doubleVariables != null)
                {
                    foreach (string key in PrimaryWidthVars)
                    {
                        if (TryGetPartDouble(v.part, key, out width))
                            return true;
                    }

                    bool hasA = TryGetPartDouble(v.part, "width_a", out float wa);
                    bool hasB = TryGetPartDouble(v.part, "width_b", out float wb);
                    if (hasA || hasB)
                    {
                        width = hasA && hasB ? Mathf.Max(wa, wb) : (hasA ? wa : wb);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
