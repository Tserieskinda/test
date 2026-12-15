using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace CareerMode.Core
{
    /// <summary>Runtime view of the exported tech tree + economy, with lookup indexes.</summary>
    public class CareerData
    {
        public const string FileName = "career_tech_tree.json";

        public TechTreeFile File;
        public readonly Dictionary<string, TreeElement> ByName = new Dictionary<string, TreeElement>();
        /// <summary>Builder part id -> tile that unlocks it.</summary>
        public readonly Dictionary<string, TreeElement> TileByPartId = new Dictionary<string, TreeElement>();
        /// <summary>Builder part id -> per-launch price in k$.</summary>
        public readonly Dictionary<string, double> PartCostK = new Dictionary<string, double>();

        public EconomyData Economy { get { return File.Economy; } }

        public static CareerData Load(string modFolder)
        {
            string path = Path.Combine(Path.Combine(modFolder ?? "", "Data"), FileName);
            try
            {
                string json;
                if (System.IO.File.Exists(path))
                    json = System.IO.File.ReadAllText(path);
                else
                {
                    json = ReadEmbedded();
                    if (json == null)
                    {
                        CareerLog.Error("Missing " + path + " (export it from the tech tree builder).");
                        return null;
                    }
                    CareerLog.Warn("Missing " + path + "; using the built-in default tree. Copy the Data folder next to the DLL to customise it.");
                }

                TechTreeFile file = JsonConvert.DeserializeObject<TechTreeFile>(json);
                if (file == null || file.Elements == null || file.Elements.Count == 0)
                {
                    CareerLog.Error(FileName + " contains no elements.");
                    return null;
                }

                CareerData data = new CareerData { File = file };
                data.BuildIndexes();
                data.Validate();
                CareerLog.Info("Loaded " + data.ByName.Count + " tree elements, " +
                               data.PartCostK.Count + " priced parts, economy=" +
                               (file.Economy != null ? file.Economy.Difficulty : "none"));
                return data;
            }
            catch (Exception e)
            {
                CareerLog.Error("Failed to load " + path + ": " + e);
                return null;
            }
        }

        private static string ReadEmbedded()
        {
            using (System.IO.Stream st = typeof(CareerData).Assembly.GetManifestResourceStream(FileName))
            {
                if (st == null) return null;
                using (System.IO.StreamReader r = new System.IO.StreamReader(st)) return r.ReadToEnd();
            }
        }

        private void BuildIndexes()
        {
            foreach (TreeElement el in File.Elements)
            {
                ByName[el.NameId] = el;
                foreach (TreePart p in el.Parts)
                {
                    TileByPartId[p.Id] = el;
                    PartCostK[p.Id] = p.CostK;
                }
                if (!string.IsNullOrEmpty(el.PartId)) TileByPartId[el.PartId] = el;
            }
        }

        /// <summary>Logs (does not throw on) structural problems so bad exports are easy to spot.</summary>
        private void Validate()
        {
            foreach (TreeElement el in File.Elements)
            {
                if (!string.IsNullOrEmpty(el.ParentNameId) && !ByName.ContainsKey(el.ParentNameId))
                    CareerLog.Warn("'" + el.NameId + "' has unknown parent '" + el.ParentNameId + "'");
                if (el.AlsoRequires != null)
                    foreach (string r in el.AlsoRequires)
                        if (!ByName.ContainsKey(r))
                            CareerLog.Warn("'" + el.NameId + "' has unknown also_requires '" + r + "'");
            }
        }

        public double GetPartCostK(string partId)
        {
            double c;
            return PartCostK.TryGetValue(partId, out c) ? c : 0;
        }
    }
}
