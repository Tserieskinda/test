using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using CareerMode.Ui;
using CompositeParts.API;
using SFS;
using SFS.Parts;
using SFS.UI;
using SFS.World;

namespace CareerMode.Core
{
    public sealed class ScienceInstrumentSpec
    {
        public string PartId;
        public string RuntimePartName;
        public string DisplayName;
        public string ShortLabel;
        public string Description;
        public string BlueprintFile;
        public float MassOverride;
        public double BaseMultiplier;
        public double SpecialtyMultiplier;
        public string[] SpecialtySituations;
        public string SpecialtySummary;

        public double GetMultiplierForSituation(string situationKey)
        {
            if (!string.IsNullOrEmpty(situationKey) && SpecialtySituations != null)
            {
                for (int i = 0; i < SpecialtySituations.Length; i++)
                {
                    if (string.Equals(SpecialtySituations[i], situationKey, StringComparison.OrdinalIgnoreCase))
                        return SpecialtyMultiplier;
                }
            }
            return BaseMultiplier;
        }

        public string FormatBonusSummary()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:0.##}x base ({1:0.##}x {2})",
                BaseMultiplier,
                SpecialtyMultiplier,
                SpecialtySummary);
        }
    }

    /// <summary>
    /// Registers Career Mode's KSP-style composite science instruments with CompositeParts,
    /// handles click/staging activation events in-flight, and exposes multiplier metadata.
    /// </summary>
    public static class CompositeScienceParts
    {
        private static readonly ScienceInstrumentSpec[] Specs =
        {
            new ScienceInstrumentSpec
            {
                PartId = "sci_thermometer",
                RuntimePartName = "cp_sci_thermometer",
                DisplayName = "Thermometer",
                ShortLabel = "Thermometer",
                Description = "Lightweight starter thermal sensor unlocked free from the beginning. Click or stage in flight to record atmospheric and surface temperature data.",
                BlueprintFile = "sci_thermometer.bp",
                MassOverride = 0.08f,
                BaseMultiplier = 1.10,
                SpecialtyMultiplier = 1.40,
                SpecialtySituations = new[] { "lower_atmo", "upper_atmo", "landed" },
                SpecialtySummary = "Atmo & Landed"
            },
            new ScienceInstrumentSpec
            {
                PartId = "sci_barometer_pod",
                RuntimePartName = "cp_sci_barometer_pod",
                DisplayName = "Barometric & Weather Sensor",
                ShortLabel = "Barometer",
                Description = "Compact composite atmospheric probe. Click or stage in flight to record high-yield atmospheric & surface pressure readings.",
                BlueprintFile = "sci_barometer_pod.bp",
                MassOverride = 0.15f,
                BaseMultiplier = 1.25,
                SpecialtyMultiplier = 1.80,
                SpecialtySituations = new[] { "lower_atmo", "upper_atmo", "landed" },
                SpecialtySummary = "Atmo & Landed"
            },
            new ScienceInstrumentSpec
            {
                PartId = "sci_magnetometer",
                RuntimePartName = "cp_sci_magnetometer",
                DisplayName = "Orbital Magnetometer Boom",
                ShortLabel = "Magnetometer",
                Description = "Solar-winged structural magnetometer mast. Excels at Low Orbit, High Orbit, and planetary Flyby magnetic surveys.",
                BlueprintFile = "sci_magnetometer.bp",
                MassOverride = 0.35f,
                BaseMultiplier = 1.50,
                SpecialtyMultiplier = 2.10,
                SpecialtySituations = new[] { "low_orbit", "high_orbit", "flyby" },
                SpecialtySummary = "Orbit & Flyby"
            },
            new ScienceInstrumentSpec
            {
                PartId = "sci_surface_drill",
                RuntimePartName = "cp_sci_surface_drill",
                DisplayName = "Planetary Core Sampler",
                ShortLabel = "Core Drill",
                Description = "Tripod-stabilized rotary core drill with twin sample canisters. Delivers massive bonus science when landed off-world.",
                BlueprintFile = "sci_surface_drill.bp",
                MassOverride = 0.85f,
                BaseMultiplier = 1.35,
                SpecialtyMultiplier = 2.50,
                SpecialtySituations = new[] { "landed" },
                SpecialtySummary = "Landed"
            },
            new ScienceInstrumentSpec
            {
                PartId = "sci_materials_bay",
                RuntimePartName = "cp_sci_materials_bay",
                DisplayName = "Microgravity Materials Lab",
                ShortLabel = "Materials Lab",
                Description = "Pressurized glass specimen chamber with dual experiment racks. Provides major orbital and suborbital exposure yields.",
                BlueprintFile = "sci_materials_bay.bp",
                MassOverride = 1.20f,
                BaseMultiplier = 1.90,
                SpecialtyMultiplier = 2.75,
                SpecialtySituations = new[] { "low_orbit", "high_orbit", "suborbital" },
                SpecialtySummary = "Space & Suborbital"
            },
            new ScienceInstrumentSpec
            {
                PartId = "sci_deep_scanner",
                RuntimePartName = "cp_sci_deep_scanner",
                DisplayName = "Deep-Space Spectrometer Array",
                ShortLabel = "Spectrometer",
                Description = "Cryo-cooled parabolic dish & prism spectrometer. Unlocks top-tier planetary flyby, high orbit, and gas-giant atmo yields.",
                BlueprintFile = "sci_deep_scanner.bp",
                MassOverride = 1.65f,
                BaseMultiplier = 2.40,
                SpecialtyMultiplier = 3.25,
                SpecialtySituations = new[] { "high_orbit", "flyby", "lower_atmo", "upper_atmo" },
                SpecialtySummary = "Deep Space & Atmo"
            }
        };

        private static readonly Dictionary<string, ScienceInstrumentSpec> ByPartId =
            new Dictionary<string, ScienceInstrumentSpec>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, ScienceInstrumentSpec> ByRuntimeName =
            new Dictionary<string, ScienceInstrumentSpec>(StringComparer.OrdinalIgnoreCase);

        private static bool registered;
        private static bool subscribed;
        private static string cachedModFolder = "";

        static CompositeScienceParts()
        {
            foreach (ScienceInstrumentSpec spec in Specs)
            {
                ByPartId[spec.PartId] = spec;
                ByRuntimeName[spec.RuntimePartName] = spec;
            }
        }

        public static IReadOnlyList<ScienceInstrumentSpec> All => Specs;

        public static bool TryGetById(string partIdOrRuntimeName, out ScienceInstrumentSpec spec)
        {
            spec = null;
            if (string.IsNullOrEmpty(partIdOrRuntimeName)) return false;
            return ByPartId.TryGetValue(partIdOrRuntimeName, out spec) ||
                   ByRuntimeName.TryGetValue(partIdOrRuntimeName, out spec);
        }

        public static double GetMultiplier(string instrumentId, string situationKey)
        {
            if (string.IsNullOrEmpty(instrumentId)) return 1.0;
            ScienceInstrumentSpec spec;
            return TryGetById(instrumentId, out spec) ? spec.GetMultiplierForSituation(situationKey) : 1.0;
        }

        public static string GetDisplayLabel(string instrumentId)
        {
            ScienceInstrumentSpec spec;
            if (TryGetById(instrumentId, out spec))
                return spec.ShortLabel;
            return instrumentId ?? "Instrument";
        }

        public static void RegisterAll(string modFolder)
        {
            if (!string.IsNullOrEmpty(modFolder))
                cachedModFolder = modFolder;

            if (registered) return;
            registered = true;

            int okCount = 0;
            foreach (ScienceInstrumentSpec spec in Specs)
            {
                try
                {
                    string json = LoadBlueprintJson(cachedModFolder, spec.BlueprintFile);
                    if (string.IsNullOrEmpty(json))
                    {
                        CareerLog.Warn("Missing composite blueprint '" + spec.BlueprintFile + "'.");
                        continue;
                    }

                    var options = new CompositePartOptions
                    {
                        DisplayName = spec.DisplayName,
                        Description = spec.Description + "\nScience Yield: " + spec.FormatBonusSummary(),
                        Category = "Science",
                        AnchorMode = CompositeAnchorMode.BottomCenter,
                        RequireSingleConnectedComponent = true,
                        ForwardSubPartUseEvents = true,
                        Stageable = true,
                        AllowOverlapWithoutClippingCheat = true,
                        ConnectSurfacesOnOverlap = true,
                        MassOverride = spec.MassOverride,
                        IsUnlockedPredicate = def =>
                            !CareerSafe.IsCareerActive() ||
                            string.Equals(def.PartId, "sci_thermometer", StringComparison.OrdinalIgnoreCase) ||
                            TreeInjector.IsPartNameUnlocked(def.RuntimePartName),
                        CustomMetadata = new Dictionary<string, string>
                        {
                            { "science_base_mult", spec.BaseMultiplier.ToString("0.##", CultureInfo.InvariantCulture) },
                            { "science_spec_mult", spec.SpecialtyMultiplier.ToString("0.##", CultureInfo.InvariantCulture) },
                            { "science_specialty", spec.SpecialtySummary }
                        }
                    };

                    CompositePartsAPI.RegisterFromBlueprintJson("CareerMode", spec.PartId, json, options);
                    okCount++;
                }
                catch (Exception e)
                {
                    CareerLog.Error("Failed registering composite science part '" + spec.PartId + "': " + e);
                }
            }

            if (!subscribed)
            {
                subscribed = true;
                foreach (ScienceInstrumentSpec spec in Specs)
                    CompositePartsAPI.SubscribeActivation(spec.PartId, OnInstrumentActivated);
            }

            CareerLog.Info("Registered " + okCount + "/" + Specs.Length + " composite science instruments via CompositePartsAPI.");
        }

        public static void EnsureRegistered()
        {
            if (!registered)
                RegisterAll(cachedModFolder);
        }

        public static List<ScienceInstrumentSpec> GetAttachedInstruments(Rocket rocket)
        {
            var found = new List<ScienceInstrumentSpec>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return found;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null) continue;
                ScienceInstrumentSpec spec;
                if (TryGetById(p.name, out spec) && seenIds.Add(spec.PartId))
                    found.Add(spec);
            }
            return found;
        }

        private static void OnInstrumentActivated(CompositePartContext context)
        {
            try
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (context == null || context.Definition == null) return;

                Rocket rocket = context.Rocket;
                if (rocket == null && context.RootPart != null)
                    rocket = context.RootPart.GetComponentInParent<Rocket>();
                if (rocket == null && PlayerController.main != null)
                    rocket = PlayerController.main.player.Value as Rocket;

                string msg;
                if (ScienceSystem.ConductInstrumentExperiment(rocket, context.Definition.PartId, out msg))
                    CareerAudio.PlaySuccess();
                else
                    CareerAudio.PlayDeny();

                if (MsgDrawer.main != null && !string.IsNullOrEmpty(msg))
                    MsgDrawer.main.Log(msg);

                PendingScienceWindow.RefreshNow();
            }
            catch (Exception e)
            {
                CareerLog.Error("OnInstrumentActivated error: " + e);
            }
        }

        private static string LoadBlueprintJson(string modFolder, string fileName)
        {
            if (!string.IsNullOrEmpty(modFolder))
            {
                string diskPath = Path.Combine(Path.Combine(modFolder, "Blueprints"), fileName);
                if (File.Exists(diskPath))
                {
                    try { return File.ReadAllText(diskPath); }
                    catch (Exception e) { CareerLog.Warn("Failed reading blueprint '" + diskPath + "': " + e.Message); }
                }
            }

            using (Stream st = typeof(CompositeScienceParts).Assembly.GetManifestResourceStream(fileName))
            {
                if (st == null) return null;
                using (StreamReader r = new StreamReader(st))
                    return r.ReadToEnd();
            }
        }
    }
}
