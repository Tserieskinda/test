using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SFS;
using SFS.Parts.Modules;

namespace CareerMode.Core
{
    /// <summary>Writes game part variants (and variant width variables) to Data/part_catalog.txt.</summary>
    public static class PartCatalogDump
    {
        public static void Write(string modFolder)
        {
            try
            {
                var variants = Base.partsLoader.partVariants;
                var sb = new StringBuilder();
                sb.AppendLine("# variantNameId | part.name | displayName | cost | vars");
                int count = 0;
                foreach (var kv in variants.OrderBy(k => k.Key))
                {
                    string display;
                    try { display = kv.Value.part.GetDisplayName(); } catch { display = "?"; }
                    double cost;
                    string vars = "";
                    try
                    {
                        Variants.Variant variant = kv.Value.GetVariant();
                        cost = variant.cost;
                        if (variant.changes != null && variant.changes.Length > 0)
                        {
                            var list = new List<string>();
                            foreach (var ch in variant.changes)
                                list.Add(ch.name + "=" + ch.numberValue.ToString("0.###"));
                            vars = string.Join(", ", list);
                        }
                    }
                    catch { cost = -1; }

                    sb.AppendLine(kv.Key + " | " + (kv.Value.part != null ? kv.Value.part.name : "?") + " | " + display + " | " + cost + " | " + vars);
                    count++;
                }

                string dir = Path.Combine(modFolder ?? "", "Data");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "part_catalog.txt");
                File.WriteAllText(path, sb.ToString());
                CareerLog.Info("Wrote " + count + " part variants to " + path);
            }
            catch (System.Exception e) { CareerLog.Warn("Part catalog dump failed: " + e.Message); }
        }
    }
}
