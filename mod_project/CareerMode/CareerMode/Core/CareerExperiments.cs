using System;
using System.Collections.Generic;
using System.Globalization;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.UI;
using SFS.World;
using SFS.WorldBase;

namespace CareerMode.Core
{
    public enum ExperimentCategory
    {
        EarthObservation,
        GasSampleReturn,
        SurfaceSampleReturn,
        DeepSpaceTelemetry,
        InSituLab,
        AstronautField
    }

    public enum ExperimentSituationReq
    {
        Any,
        LowOrbit,
        HighOrbit,
        LowOrHighOrbit,
        AnyOrbit,
        LowerAtmo,
        UpperAtmo,
        AnyAtmo,
        Flyby,
        OrbitOrFlyby,
        Landed
    }

    public class ExperimentDef
    {
        public string Id;
        public string ChainId;
        public int Tier;
        public string PrerequisiteId;
        public ExperimentCategory Category;
        public string Title;
        public string Description;
        public string ObjectiveSummary;
        public double RewardSci;
        public string TargetBody;
        public string[] AllowedBodies;
        public ExperimentSituationReq SituationReq;
        public double MinApoapsisBonusMeters;
        public double HoldSeconds;
        public bool RequiresReturnToEarth;
        public string[] RequiredPartNames;
        public string[] RequiredPartNamesGroup2;
        public string[] LoanPartNames;
        public string[] PreviewBuilderPartIds;
        public double TargetDriveMeters;
        public float RowIndex;
        public int ColumnIndex;

        // Astronaut EVA / Flag / Rock requirements
        public bool RequireEva;
        public bool RequireNewFlag;
        public bool RequireNewRock;
    }

    /// <summary>
    /// Tiered Science Experiment contracts (paying Science instead of Funds):
    /// - Earth Observation (Low / High Orbit satellite scans taking 10s, no Earth return required)
    /// - Gas &amp; Atmospheric Sample Returns (Scoop lower/upper atmosphere gas, return to Earth)
    /// - Surface Sample Returns (Land on Moon/Mars/Phobos/Mercury/Titan, collect core, return to Earth)
    /// - Deep Space Telemetry (Orbital / flyby 10s scans across the solar system, no return required)
    /// - In-Situ Lab Trials (Atmospheric weather scan, seismic leg station, Mars rover lab, Europa/Callisto sonar)
    /// - Astronaut Field Science (Orbital EVA Suit Telemetry, Lunar Flag/Rock Returns, Martian Flag &amp; Core)
    ///
    /// State persists in CareerState.main.state.unlocked_Upgrades (__expm:act:*, __expm:done:*, __expm:prog:*, __expm:base:*)
    /// and returnable samples live in PodLedger ("expm:<id>") so quicksaves, reverts, and docking stay safe.
    /// </summary>
    public static class CareerExperiments
    {
        public const int MaxActiveExperiments = 4;

        private const string ActivePrefix = "__expm:act:";
        private const string DonePrefix = "__expm:done:";
        private const string ProgPrefix = "__expm:prog:";
        private const string BasePrefix = "__expm:base:";

        private static readonly List<ExperimentDef> allExperiments = new List<ExperimentDef>();
        private static readonly Dictionary<string, ExperimentDef> byId = new Dictionary<string, ExperimentDef>(StringComparer.Ordinal);
        private static readonly Dictionary<string, double> activeHoldTimers = new Dictionary<string, double>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Double2> lastRoverPosByRocketAndExp = new Dictionary<string, Double2>(StringComparer.Ordinal);
        private static readonly Dictionary<string, double> pendingProgressSaveBuffer = new Dictionary<string, double>(StringComparer.Ordinal);

        private static readonly string[] SolarArrayParts = new[] { "Solar Array 2", "Solar Array 3" };
        private static readonly string[] AstronautEvaParts = new[] { "Astronaut", "Crew Seat" };
        private static readonly string[] AstronautFullParts = new[] { "Astronaut", "Crew Seat", "Lander Can" };

        static CareerExperiments()
        {
            BuildCatalog();
        }

        public static IReadOnlyList<ExperimentDef> AllExperiments => allExperiments;

        public static void ClearRuntimeState()
        {
            activeHoldTimers.Clear();
            lastRoverPosByRocketAndExp.Clear();
            pendingProgressSaveBuffer.Clear();
        }

        public static void FlushProgressBuffers()
        {
            if (pendingProgressSaveBuffer.Count == 0) return;
            foreach (var kv in new List<KeyValuePair<string, double>>(pendingProgressSaveBuffer))
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                double stored = GetProgressMeters(kv.Key);
                if (kv.Value > stored)
                    SetProgressMeters(kv.Key, kv.Value);
            }
        }

        public static Dictionary<string, double> ExportHoldTimersSnapshot()
        {
            var copy = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var kv in activeHoldTimers)
            {
                if (kv.Value > 0.05)
                    copy[kv.Key] = Math.Round(kv.Value, 2);
            }
            return copy;
        }

        public static void RestoreHoldTimersSnapshot(Dictionary<string, double> snap)
        {
            activeHoldTimers.Clear();
            if (snap == null) return;
            foreach (var kv in snap)
            {
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value > 0.0)
                    activeHoldTimers[kv.Key] = kv.Value;
            }
        }

        public static string GetCategoryLabel(ExperimentCategory cat)
        {
            switch (cat)
            {
                case ExperimentCategory.EarthObservation: return "Earth Observation";
                case ExperimentCategory.GasSampleReturn: return "Gas Sample Return";
                case ExperimentCategory.SurfaceSampleReturn: return "Surface Sample Return";
                case ExperimentCategory.DeepSpaceTelemetry: return "Deep Space Telemetry";
                case ExperimentCategory.InSituLab: return "In-Situ Lab";
                case ExperimentCategory.AstronautField: return "Astronaut Field";
                default: return cat.ToString();
            }
        }

        private static void Register(ExperimentDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.Id)) return;
            allExperiments.Add(def);
            byId[def.Id] = def;
        }

        private static void BuildCatalog()
        {
            allExperiments.Clear();
            byId.Clear();

            // Row 0: Earth Observation Satellites (10s orbital hold, NO Earth return required)
            Register(new ExperimentDef
            {
                Id = "exp_obs_1",
                ChainId = "obs",
                Tier = 1,
                RowIndex = 0,
                ColumnIndex = 0,
                Category = ExperimentCategory.EarthObservation,
                Title = "Earth Observation I (Low Orbit)",
                Description = "Place a controlled satellite or craft into stable Earth Low Orbit and maintain telemetry lock for 10 seconds. Registers automatically in orbit — no Earth return required.",
                ObjectiveSummary = "Earth Low Orbit (Hold 10s, No Return)",
                RewardSci = 28.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.LowOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_obs_2",
                ChainId = "obs",
                Tier = 2,
                PrerequisiteId = "exp_obs_1",
                RowIndex = 0,
                ColumnIndex = 1,
                Category = ExperimentCategory.EarthObservation,
                Title = "Earth Observation II (High Orbit)",
                Description = "Station a satellite (Probe) in Earth High Orbit and capture wide-field imagery for 10 seconds. Transmits Science directly without returning.",
                ObjectiveSummary = "Earth High Orbit + Probe (10s, No Return)",
                RewardSci = 46.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.HighOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                RequiredPartNames = new[] { "Probe" },
                LoanPartNames = new[] { "Probe" },
                PreviewBuilderPartIds = new[] { "Probe" }
            });
            Register(new ExperimentDef
            {
                Id = "exp_obs_3",
                ChainId = "obs",
                Tier = 3,
                PrerequisiteId = "exp_obs_2",
                RowIndex = 0,
                ColumnIndex = 2,
                Category = ExperimentCategory.EarthObservation,
                Title = "Solar Magnetosphere Scan",
                Description = "Maintain a solar-powered Probe satellite (Solar Array loaned temporarily) in Earth High Orbit for 10 seconds to map magnetospheric flux.",
                ObjectiveSummary = "Earth High Orbit + Probe + Solar (10s, No Return)",
                RewardSci = 70.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.HighOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                LoanPartNames = SolarArrayParts,
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });
            Register(new ExperimentDef
            {
                Id = "exp_obs_4",
                ChainId = "obs",
                Tier = 4,
                PrerequisiteId = "exp_obs_3",
                RowIndex = 0,
                ColumnIndex = 3,
                Category = ExperimentCategory.EarthObservation,
                Title = "Deep Magnetotail Relay",
                Description = "Position a Probe satellite in high elliptical Earth orbit with apoapsis >= 2,000 km for 10 seconds to register outer Van Allen telemetry.",
                ObjectiveSummary = "Earth High Orbit (Apoapsis >= 2,000 km, 10s)",
                RewardSci = 105.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.HighOrbit,
                MinApoapsisBonusMeters = 2000000.0,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                RequiredPartNames = new[] { "Probe" },
                PreviewBuilderPartIds = new[] { "Probe" }
            });
            Register(new ExperimentDef
            {
                Id = "exp_obs_5",
                ChainId = "obs",
                Tier = 5,
                PrerequisiteId = "exp_obs_4",
                RowIndex = 0,
                ColumnIndex = 4,
                Category = ExperimentCategory.EarthObservation,
                Title = "Exosphere Plasma Survey",
                Description = "Station a solar-equipped Probe observatory in ultra-high Earth orbit (apoapsis >= 4,000 km) for 10 seconds to measure outer exosphere plasma.",
                ObjectiveSummary = "Earth High Orbit (Apoapsis >= 4,000 km) + Probe + Solar",
                RewardSci = 135.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.HighOrbit,
                MinApoapsisBonusMeters = 4000000.0,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });

            // Row 1: Gas & Atmospheric Sample Returns (Requires Earth Return!)
            Register(new ExperimentDef
            {
                Id = "exp_gas_1",
                ChainId = "gas",
                Tier = 1,
                RowIndex = 1,
                ColumnIndex = 0,
                Category = ExperimentCategory.GasSampleReturn,
                Title = "Stratospheric Gas Sample",
                Description = "Fly a controlled vessel inside Earth's Upper Atmosphere for 5 seconds to trap high-altitude air samples, then land and recover safely on Earth.",
                ObjectiveSummary = "Earth Upper Atmo (5s) + Return to Earth",
                RewardSci = 35.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.UpperAtmo,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_gas_2",
                ChainId = "gas",
                Tier = 2,
                PrerequisiteId = "exp_gas_1",
                RowIndex = 1,
                ColumnIndex = 1,
                Category = ExperimentCategory.GasSampleReturn,
                Title = "Martian Atmospheric Gas Scoop",
                Description = "Dive into Mars's Lower Atmosphere for 5 seconds to capture thin CO2/argon gas canisters, then return the sealed pod safely to Earth.",
                ObjectiveSummary = "Mars Lower Atmo (5s) + Return to Earth",
                RewardSci = 205.0,
                TargetBody = "Mars",
                SituationReq = ExperimentSituationReq.LowerAtmo,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_gas_3",
                ChainId = "gas",
                Tier = 3,
                PrerequisiteId = "exp_gas_2",
                RowIndex = 1,
                ColumnIndex = 2,
                Category = ExperimentCategory.GasSampleReturn,
                Title = "Venusian Cloud Gas Sample",
                Description = "Skim through Venus's Upper Atmosphere for 5 seconds to bottle sulfuric cloud aerosols, then return safely to Earth for lab analysis.",
                ObjectiveSummary = "Venus Upper Atmo (5s) + Return to Earth",
                RewardSci = 280.0,
                TargetBody = "Venus",
                SituationReq = ExperimentSituationReq.UpperAtmo,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_gas_4",
                ChainId = "gas",
                Tier = 4,
                PrerequisiteId = "exp_gas_3",
                RowIndex = 1,
                ColumnIndex = 3,
                Category = ExperimentCategory.GasSampleReturn,
                Title = "Jovian / Titan Gas Capture",
                Description = "Collect noble-gas samples from Jupiter's or Titan's Upper Atmosphere for 5 seconds and return the canister safely back to Earth.",
                ObjectiveSummary = "Jupiter/Titan Upper Atmo (5s) + Return",
                RewardSci = 480.0,
                TargetBody = "Jupiter",
                AllowedBodies = new[] { "Jupiter", "Titan" },
                SituationReq = ExperimentSituationReq.UpperAtmo,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });

            // Row 2: Surface Sample Returns (Requires Earth Return!)
            Register(new ExperimentDef
            {
                Id = "exp_surf_1",
                ChainId = "surface",
                Tier = 1,
                RowIndex = 2,
                ColumnIndex = 0,
                Category = ExperimentCategory.SurfaceSampleReturn,
                Title = "Lunar Regolith Sample Return",
                Description = "Land on the Moon for 5 seconds to seal basalt core samples, then bring the command pod safely back to Earth for recovery.",
                ObjectiveSummary = "Land on Moon (5s) + Return to Earth",
                RewardSci = 165.0,
                TargetBody = "Moon",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_surf_2",
                ChainId = "surface",
                Tier = 2,
                PrerequisiteId = "exp_surf_1",
                RowIndex = 2,
                ColumnIndex = 1,
                Category = ExperimentCategory.SurfaceSampleReturn,
                Title = "Martian Soil Sample Return",
                Description = "Touch down on Mars for 5 seconds to harvest iron-oxide regolith samples and return them safely to Earth.",
                ObjectiveSummary = "Land on Mars (5s) + Return to Earth",
                RewardSci = 300.0,
                TargetBody = "Mars",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_surf_3",
                ChainId = "surface",
                Tier = 3,
                PrerequisiteId = "exp_surf_2",
                RowIndex = 2,
                ColumnIndex = 2,
                Category = ExperimentCategory.SurfaceSampleReturn,
                Title = "Phobos / Deimos Core Sample",
                Description = "Anchor onto Phobos or Deimos for 5 seconds to extract carbonaceous asteroid rock, then return safely to Earth.",
                ObjectiveSummary = "Land on Phobos/Deimos (5s) + Return",
                RewardSci = 360.0,
                TargetBody = "Phobos",
                AllowedBodies = new[] { "Phobos", "Deimos" },
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_surf_4",
                ChainId = "surface",
                Tier = 4,
                PrerequisiteId = "exp_surf_3",
                RowIndex = 2,
                ColumnIndex = 3,
                Category = ExperimentCategory.SurfaceSampleReturn,
                Title = "Mercurian Crust Sample Return",
                Description = "Land on sun-scorched Mercury for 5 seconds to seal silicate crust samples, then return the capsule safely to Earth.",
                ObjectiveSummary = "Land on Mercury (5s) + Return to Earth",
                RewardSci = 450.0,
                TargetBody = "Mercury",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });
            Register(new ExperimentDef
            {
                Id = "exp_surf_5",
                ChainId = "surface",
                Tier = 5,
                PrerequisiteId = "exp_surf_4",
                RowIndex = 2,
                ColumnIndex = 4,
                Category = ExperimentCategory.SurfaceSampleReturn,
                Title = "Titan Cryo-Ice Sample Return",
                Description = "Land on Titan's frozen crust for 5 seconds to extract cryogenic hydrocarbon ice cores and return them to Earth.",
                ObjectiveSummary = "Land on Titan (5s) + Return to Earth",
                RewardSci = 660.0,
                TargetBody = "Titan",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true
            });

            // Row 3: Deep Space Telemetry (10s orbital/flyby registration, NO Earth return required)
            Register(new ExperimentDef
            {
                Id = "exp_deep_1",
                ChainId = "deepsci",
                Tier = 1,
                RowIndex = 3,
                ColumnIndex = 0,
                Category = ExperimentCategory.DeepSpaceTelemetry,
                Title = "Lunar Gravity Mapping",
                Description = "Maintain a controlled probe or spacecraft in Moon Low Orbit for 10 seconds to complete a mascon gravity scan. Transmits automatically.",
                ObjectiveSummary = "Moon Low Orbit (Hold 10s, No Return)",
                RewardSci = 95.0,
                TargetBody = "Moon",
                SituationReq = ExperimentSituationReq.LowOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_deep_2",
                ChainId = "deepsci",
                Tier = 2,
                PrerequisiteId = "exp_deep_1",
                RowIndex = 3,
                ColumnIndex = 1,
                Category = ExperimentCategory.DeepSpaceTelemetry,
                Title = "Venus Radar Altimetry",
                Description = "Hold stable orbit around Venus (Low or High Orbit) for 10 seconds to map surface topography through cloud cover.",
                ObjectiveSummary = "Venus Orbit (Hold 10s, No Return)",
                RewardSci = 150.0,
                TargetBody = "Venus",
                SituationReq = ExperimentSituationReq.LowOrHighOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_deep_3",
                ChainId = "deepsci",
                Tier = 3,
                PrerequisiteId = "exp_deep_2",
                RowIndex = 3,
                ColumnIndex = 2,
                Category = ExperimentCategory.DeepSpaceTelemetry,
                Title = "Mars Orbital Spectroscopy",
                Description = "Maintain Mars Low Orbit for 10 seconds to scan mineral deposits and polar ice caps. Science registers immediately.",
                ObjectiveSummary = "Mars Low Orbit (Hold 10s, No Return)",
                RewardSci = 185.0,
                TargetBody = "Mars",
                SituationReq = ExperimentSituationReq.LowOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_deep_4",
                ChainId = "deepsci",
                Tier = 4,
                PrerequisiteId = "exp_deep_3",
                RowIndex = 3,
                ColumnIndex = 3,
                Category = ExperimentCategory.DeepSpaceTelemetry,
                Title = "Jovian Radiation Survey",
                Description = "Scan magnetospheric belts during a 10-second orbit or flyby of Jupiter, Io, Europa, Ganymede, or Callisto.",
                ObjectiveSummary = "Jupiter/Galilean Orbit or Flyby (10s, No Return)",
                RewardSci = 330.0,
                TargetBody = "Jupiter",
                AllowedBodies = new[] { "Jupiter", "Io", "Europa", "Ganymede", "Callisto" },
                SituationReq = ExperimentSituationReq.OrbitOrFlyby,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_deep_5",
                ChainId = "deepsci",
                Tier = 5,
                PrerequisiteId = "exp_deep_4",
                RowIndex = 3,
                ColumnIndex = 4,
                Category = ExperimentCategory.DeepSpaceTelemetry,
                Title = "Outer Ice Giants Telemetry",
                Description = "Complete a 10-second orbital spectral survey around Saturn, Uranus, or Neptune and transmit deep-space Science home.",
                ObjectiveSummary = "Saturn/Uranus/Neptune Orbit (10s, No Return)",
                RewardSci = 470.0,
                TargetBody = "Saturn",
                AllowedBodies = new[] { "Saturn", "Uranus", "Neptune" },
                SituationReq = ExperimentSituationReq.AnyOrbit,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });

            // Row 4: In-Situ Lab & Rover Science (No Earth return required)
            Register(new ExperimentDef
            {
                Id = "exp_lab_1",
                ChainId = "lab",
                Tier = 1,
                RowIndex = 4,
                ColumnIndex = 0,
                Category = ExperimentCategory.InSituLab,
                Title = "Lower-Atmo Weather Telemetry",
                Description = "Fly inside Earth's Lower Atmosphere (>= 5 km AGL) for 10 seconds to broadcast pressure and wind telemetry. No recovery needed.",
                ObjectiveSummary = "Earth Lower Atmo (Hold 10s, No Return)",
                RewardSci = 22.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.LowerAtmo,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_lab_2",
                ChainId = "lab",
                Tier = 2,
                PrerequisiteId = "exp_lab_1",
                RowIndex = 4,
                ColumnIndex = 1,
                Category = ExperimentCategory.InSituLab,
                Title = "Lunar Seismic Station",
                Description = "Land on the Moon equipped with a Landing Leg (loaned if locked) and record moonquake data for 10 seconds.",
                ObjectiveSummary = "Moon Surface + Landing Leg (10s, No Return)",
                RewardSci = 115.0,
                TargetBody = "Moon",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                RequiredPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                LoanPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                PreviewBuilderPartIds = new[] { "Landing Leg", "Landing Leg Big" }
            });
            Register(new ExperimentDef
            {
                Id = "exp_lab_3",
                ChainId = "lab",
                Tier = 3,
                PrerequisiteId = "exp_lab_2",
                RowIndex = 4,
                ColumnIndex = 2,
                Category = ExperimentCategory.InSituLab,
                Title = "Martian Rover Geochemistry",
                Description = "Drive a rover with >= 2 Rover Wheels (loaned temporarily!) 250 meters across Mars to transmit automated soil lab telemetry.",
                ObjectiveSummary = "Mars Surface: Drive 250 m (No Return)",
                RewardSci = 265.0,
                TargetBody = "Mars",
                SituationReq = ExperimentSituationReq.Landed,
                TargetDriveMeters = 250.0,
                RequiresReturnToEarth = false,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new ExperimentDef
            {
                Id = "exp_lab_4",
                ChainId = "lab",
                Tier = 4,
                PrerequisiteId = "exp_lab_3",
                RowIndex = 4,
                ColumnIndex = 3,
                Category = ExperimentCategory.InSituLab,
                Title = "Europa Subsurface Ocean Sonar",
                Description = "Land on Europa's ice shell and run deep-penetrating acoustic sonar for 10 seconds to measure subsurface ocean depth.",
                ObjectiveSummary = "Land on Europa (Hold 10s, No Return)",
                RewardSci = 550.0,
                TargetBody = "Europa",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });
            Register(new ExperimentDef
            {
                Id = "exp_lab_5",
                ChainId = "lab",
                Tier = 5,
                PrerequisiteId = "exp_lab_4",
                RowIndex = 4,
                ColumnIndex = 4,
                Category = ExperimentCategory.InSituLab,
                Title = "Callisto Cryo-Mantle Survey",
                Description = "Touch down on Callisto's heavily cratered ancient ice crust and perform a 10-second thermal conductivity survey.",
                ObjectiveSummary = "Land on Callisto (Hold 10s, No Return)",
                RewardSci = 640.0,
                TargetBody = "Callisto",
                SituationReq = ExperimentSituationReq.Landed,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false
            });

            // Row 5: Astronaut Field Science (SFSAstronautMod EVA, Flag & Rock Experiments)
            Register(new ExperimentDef
            {
                Id = "exp_astro_1",
                ChainId = "astroexp",
                Tier = 1,
                RowIndex = 5,
                ColumnIndex = 0,
                Category = ExperimentCategory.AstronautField,
                Title = "EVA Orbital Suit Telemetry",
                Description = "Step outside your crewed vessel on EVA in Earth orbit for 5 seconds (Astronaut & Crew Seat loaned if locked) to test radiation shielding, then board and return safely.",
                ObjectiveSummary = "EVA in Earth Orbit (5s) + Return",
                RewardSci = 45.0,
                TargetBody = "Earth",
                SituationReq = ExperimentSituationReq.AnyOrbit,
                HoldSeconds = 5.0,
                RequiresReturnToEarth = true,
                RequireEva = true,
                LoanPartNames = AstronautEvaParts,
                PreviewBuilderPartIds = AstronautEvaParts
            });
            Register(new ExperimentDef
            {
                Id = "exp_astro_2",
                ChainId = "astroexp",
                Tier = 2,
                PrerequisiteId = "exp_astro_1",
                RowIndex = 5,
                ColumnIndex = 1,
                Category = ExperimentCategory.AstronautField,
                Title = "Lunar Flag & Regolith Survey",
                Description = "Land astronauts on the Moon, exit on EVA to plant a new Flag and log surface compaction data, then bring your crew safely back to Earth.",
                ObjectiveSummary = "Plant New Moon Flag + Return to Earth",
                RewardSci = 175.0,
                TargetBody = "Moon",
                SituationReq = ExperimentSituationReq.Landed,
                RequiresReturnToEarth = true,
                RequireNewFlag = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
            Register(new ExperimentDef
            {
                Id = "exp_astro_3",
                ChainId = "astroexp",
                Tier = 3,
                PrerequisiteId = "exp_astro_2",
                RowIndex = 5,
                ColumnIndex = 2,
                Category = ExperimentCategory.AstronautField,
                Title = "Lunar Rock Specimen Return",
                Description = "On EVA on the Moon's surface, pick up a fresh lunar surface Rock specimen and return it safely to Earth labs.",
                ObjectiveSummary = "Collect New Moon Rock + Return to Earth",
                RewardSci = 210.0,
                TargetBody = "Moon",
                SituationReq = ExperimentSituationReq.Landed,
                RequiresReturnToEarth = true,
                RequireNewRock = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
            Register(new ExperimentDef
            {
                Id = "exp_astro_4",
                ChainId = "astroexp",
                Tier = 4,
                PrerequisiteId = "exp_astro_3",
                RowIndex = 5,
                ColumnIndex = 3,
                Category = ExperimentCategory.AstronautField,
                Title = "Martian Flag & Core Analysis",
                Description = "Land crew on Mars, plant a new Martian Flag AND collect a fresh surface Rock sample on EVA, then return safely to Earth.",
                ObjectiveSummary = "New Mars Flag + Mars Rock + Return",
                RewardSci = 420.0,
                TargetBody = "Mars",
                SituationReq = ExperimentSituationReq.Landed,
                RequiresReturnToEarth = true,
                RequireNewFlag = true,
                RequireNewRock = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
        }

        public static ExperimentDef GetById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            ExperimentDef def;
            return byId.TryGetValue(id, out def) ? def : null;
        }

        private static List<string> GetUpgradesList(bool createIfMissing)
        {
            if (CareerState.main == null || CareerState.main.state == null) return null;
            if (CareerState.main.state.unlocked_Upgrades == null)
            {
                if (!createIfMissing) return null;
                CareerState.main.state.unlocked_Upgrades = new List<string>();
            }
            return CareerState.main.state.unlocked_Upgrades;
        }

        public static bool IsCompleted(string expId)
        {
            var list = GetUpgradesList(false);
            return list != null && !string.IsNullOrEmpty(expId) && list.Contains(DonePrefix + expId);
        }

        public static bool IsActive(string expId)
        {
            var list = GetUpgradesList(false);
            return list != null && !string.IsNullOrEmpty(expId) && list.Contains(ActivePrefix + expId);
        }

        public static bool ArePrerequisitesMet(ExperimentDef def)
        {
            if (def == null) return false;
            return string.IsNullOrEmpty(def.PrerequisiteId) || IsCompleted(def.PrerequisiteId);
        }

        public static List<ExperimentDef> GetActiveExperiments()
        {
            var result = new List<ExperimentDef>();
            var list = GetUpgradesList(false);
            if (list == null) return result;
            foreach (ExperimentDef e in allExperiments)
            {
                if (list.Contains(ActivePrefix + e.Id) && !list.Contains(DonePrefix + e.Id))
                    result.Add(e);
            }
            return result;
        }

        public static int GetActiveCount() => GetActiveExperiments().Count;

        public static int GetCompletedCount()
        {
            var list = GetUpgradesList(false);
            if (list == null) return 0;
            int cnt = 0;
            foreach (ExperimentDef e in allExperiments)
                if (list.Contains(DonePrefix + e.Id)) cnt++;
            return cnt;
        }

        public static double GetProgressMeters(string expId)
        {
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(expId)) return 0.0;
            string prefix = ProgPrefix + expId + ":";
            foreach (string entry in list)
            {
                if (entry != null && entry.StartsWith(prefix, StringComparison.Ordinal))
                {
                    double val;
                    if (double.TryParse(entry.Substring(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        return Math.Max(0.0, val);
                }
            }
            return 0.0;
        }

        private static void SetProgressMeters(string expId, double meters)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(expId)) return;
            string prefix = ProgPrefix + expId + ":";
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(prefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            if (meters > 0.0)
                list.Add(prefix + Math.Round(meters, 1).ToString("0.#", CultureInfo.InvariantCulture));
        }

        private static void RecordBaselineCounts(string expId, string bodyName)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(expId)) return;
            string prefix = BasePrefix + expId + ":";
            list.RemoveAll(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
            int flags = ScienceSystem.GetBodyFlagCount(bodyName);
            int rocks = ScienceSystem.GetBodyRockCount(bodyName);
            list.Add(string.Format(CultureInfo.InvariantCulture, "{0}{1}:{2}", prefix, flags, rocks));
        }

        private static void GetBaselineCounts(string expId, out int baseFlags, out int baseRocks)
        {
            baseFlags = 0;
            baseRocks = 0;
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(expId)) return;
            string prefix = BasePrefix + expId + ":";
            foreach (string s in list)
            {
                if (s != null && s.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string[] parts = s.Substring(prefix.Length).Split(':');
                    if (parts.Length >= 2)
                    {
                        int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out baseFlags);
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out baseRocks);
                    }
                    return;
                }
            }
        }

        public static double GetHoldSecondsElapsed(Rocket rocket, string expId)
        {
            if (rocket == null || string.IsNullOrEmpty(expId)) return 0.0;
            double val;
            return activeHoldTimers.TryGetValue(rocket.GetInstanceID() + "|" + expId, out val) ? val : 0.0;
        }

        public static double GetEvaHoldSecondsElapsed(string expId)
        {
            if (string.IsNullOrEmpty(expId)) return 0.0;
            double val;
            return activeHoldTimers.TryGetValue("eva|" + expId, out val) ? val : 0.0;
        }

        public static bool AcceptExperiment(string expId, out string message)
        {
            ExperimentDef def = GetById(expId);
            if (def == null)
            {
                message = "Unknown experiment.";
                return false;
            }
            if (IsCompleted(expId))
            {
                message = "Experiment already completed.";
                return false;
            }
            if (IsActive(expId))
            {
                message = "Experiment is already active.";
                return false;
            }
            if (!ArePrerequisitesMet(def))
            {
                ExperimentDef prereq = GetById(def.PrerequisiteId);
                message = "Complete Tier " + (prereq != null ? prereq.Tier : def.Tier - 1) +
                          " (" + (prereq != null ? prereq.Title : def.PrerequisiteId) + ") first.";
                return false;
            }
            if (GetActiveCount() >= MaxActiveExperiments)
            {
                message = string.Format("Active experiment limit reached ({0}/{1}). Complete or cancel one first.",
                    MaxActiveExperiments, MaxActiveExperiments);
                return false;
            }

            var list = GetUpgradesList(true);
            if (list == null)
            {
                message = "Career state not ready.";
                return false;
            }

            list.Add(ActivePrefix + expId);
            if (def.RequireNewFlag || def.RequireNewRock)
                RecordBaselineCounts(expId, def.TargetBody);

            SaveHubPersistentSafe();

            message = string.Format("Accepted: {0} (+{1:0} Sci)", def.Title, def.RewardSci);
            if (def.LoanPartNames != null && def.LoanPartNames.Length > 0)
                message += " — Loaned experiment parts unlocked in Build!";
            CareerLog.Info(message);
            return true;
        }

        public static bool CancelExperiment(string expId, out string message)
        {
            ExperimentDef def = GetById(expId);
            if (!IsActive(expId))
            {
                message = "Experiment is not active.";
                return false;
            }

            var list = GetUpgradesList(false);
            if (list != null)
            {
                list.RemoveAll(s => s == ActivePrefix + expId ||
                    (s != null && s.StartsWith(ProgPrefix + expId + ":", StringComparison.Ordinal)) ||
                    (s != null && s.StartsWith(BasePrefix + expId + ":", StringComparison.Ordinal)));
            }
            pendingProgressSaveBuffer.Remove(expId);

            var keysToRemove = new List<string>();
            string suffix = "|" + expId;
            foreach (string k in activeHoldTimers.Keys)
                if (k.EndsWith(suffix, StringComparison.Ordinal)) keysToRemove.Add(k);
            foreach (string k in keysToRemove) activeHoldTimers.Remove(k);

            PodLedger.ClearEvaPendingReturnTokensFor("expm", expId);
            SaveHubPersistentSafe();
            message = "Cancelled experiment: " + (def != null ? def.Title : expId);
            CareerLog.Info(message);
            return true;
        }

        private static void SaveHubPersistentSafe()
        {
            CareerSafe.SaveCareerPersistentState("ExperimentHubChange", recordSnapshot: true, markHubOrBuildAuthoritative: true);
        }

        public static bool IsPartTemporarilyLoaned(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            if (!CareerSafe.IsCareerActive()) return false;
            var list = GetUpgradesList(false);
            if (list == null) return false;

            foreach (ExperimentDef def in allExperiments)
            {
                if (def.LoanPartNames == null || def.LoanPartNames.Length == 0) continue;
                if (!list.Contains(ActivePrefix + def.Id) || list.Contains(DonePrefix + def.Id)) continue;

                foreach (string loanName in def.LoanPartNames)
                {
                    if (string.Equals(loanName, partName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public static bool IsVariantTemporarilyLoaned(string variantId)
        {
            if (string.IsNullOrEmpty(variantId)) return false;
            string partName = TreeInjector.GetPartNameForVariantId(variantId);
            if (!string.IsNullOrEmpty(partName) && IsPartTemporarilyLoaned(partName))
                return true;

            int idx = variantId.IndexOf('_');
            if (idx > 0)
                return IsPartTemporarilyLoaned(variantId.Substring(0, idx));
            return false;
        }

        private static bool RocketMatchesBody(string bodyName, ExperimentDef def)
        {
            if (string.IsNullOrEmpty(bodyName) || def == null) return false;
            if (def.AllowedBodies != null && def.AllowedBodies.Length > 0)
            {
                foreach (string b in def.AllowedBodies)
                    if (string.Equals(b, bodyName, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            return string.Equals(def.TargetBody, bodyName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool RocketHasAnyPart(Rocket rocket, string[] partNames)
        {
            if (partNames == null || partNames.Length == 0) return true;
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return false;

            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null || string.IsNullOrEmpty(p.name)) continue;
                foreach (string req in partNames)
                {
                    if (string.Equals(p.name, req, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static int CountRoverWheels(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;
            int count = 0;
            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null || string.IsNullOrEmpty(p.name)) continue;
                if (p.name.IndexOf("Wheel", StringComparison.OrdinalIgnoreCase) >= 0)
                    count++;
            }
            return count;
        }

        private static string FormatBodies(ExperimentDef def)
        {
            return (def.AllowedBodies != null && def.AllowedBodies.Length > 0)
                ? string.Join("/", def.AllowedBodies)
                : def.TargetBody;
        }

        private static bool CheckFlagAndRockProgress(ExperimentDef def, string body, out string statusText)
        {
            statusText = "";
            int baseFlags, baseRocks;
            GetBaselineCounts(def.Id, out baseFlags, out baseRocks);
            int curFlags = ScienceSystem.GetBodyFlagCount(body);
            int curRocks = ScienceSystem.GetBodyRockCount(body);
            bool newFlag = curFlags > baseFlags;
            bool newRock = curRocks > baseRocks;

            if (def.RequireNewFlag && def.RequireNewRock)
            {
                if (newFlag && newRock)
                {
                    statusText = "Flag & Rock collected! Return to Earth";
                    return true;
                }
                statusText = string.Format("EVA {0}: Flag {1}/1 | Rock {2}/1", body, newFlag ? 1 : 0, newRock ? 1 : 0);
                return false;
            }
            if (def.RequireNewFlag)
            {
                if (newFlag)
                {
                    statusText = "Flag planted! Return to Earth";
                    return true;
                }
                statusText = "EVA on " + body + ": Plant a new Flag";
                return false;
            }
            if (def.RequireNewRock)
            {
                if (newRock)
                {
                    statusText = "Rock specimen collected! Return to Earth";
                    return true;
                }
                statusText = "EVA on " + body + ": Collect a Surface Rock";
                return false;
            }
            return true;
        }

        private static bool IsAstronautExperiment(ExperimentDef def)
        {
            return def != null && (def.RequireEva || def.RequireNewFlag || def.RequireNewRock);
        }

        private static bool CheckEvaCondition(Astronaut_EVA eva, ExperimentDef def, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, out string statusLine)
        {
            statusLine = "";
            if (eva == null || def == null || loc == null || loc.planet == null) return false;
            if (eva.astronaut != null && !eva.astronaut.alive)
            {
                statusLine = "Astronaut incapacitated";
                return false;
            }

            Planet planet = loc.planet;
            string body = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;
            if (!RocketMatchesBody(body, def))
            {
                statusLine = "Go to " + FormatBodies(def);
                return false;
            }

            if (!IsAstronautExperiment(def))
            {
                statusLine = "Board vessel for " + def.Title;
                return false;
            }

            if (def.SituationReq == ExperimentSituationReq.AnyOrbit || def.SituationReq == ExperimentSituationReq.LowOrHighOrbit)
            {
                if (!inOrbit)
                {
                    statusLine = "Enter " + FormatBodies(def) + " Orbit on EVA";
                    return false;
                }
                statusLine = "EVA Telemetry active...";
                return true;
            }

            if (def.RequireNewFlag || def.RequireNewRock)
            {
                if (def.SituationReq == ExperimentSituationReq.Landed && !settledLanded && agl > 30.0)
                {
                    statusLine = "Land on " + FormatBodies(def) + " on EVA";
                    return false;
                }
                return CheckFlagAndRockProgress(def, body, out statusLine);
            }

            return false;
        }

        private static bool CheckSituationCondition(
            Rocket rocket,
            ExperimentDef def,
            Location loc,
            double agl,
            double speed,
            bool inOrbit,
            bool settledLanded,
            out string sitKey,
            out string statusLine)
        {
            sitKey = "suborbital";
            statusLine = "";
            if (rocket == null || def == null || loc == null || loc.planet == null) return false;

            Planet planet = loc.planet;
            string body = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;
            string dummyBody, dummyDisp, dummyLabel;
            ScienceSystem.DetectSituation(rocket, out dummyBody, out dummyDisp, out sitKey, out dummyLabel);

            if (!RocketMatchesBody(body, def))
            {
                statusLine = "Go to " + FormatBodies(def);
                return false;
            }

            if (IsAstronautExperiment(def))
            {
                if (def.RequireNewFlag || def.RequireNewRock)
                {
                    if (!ScienceSystem.IsCrewedRocket(rocket))
                    {
                        statusLine = "Step outside on EVA with an Astronaut";
                        return false;
                    }
                    return CheckFlagAndRockProgress(def, body, out statusLine);
                }
                statusLine = "Exit pod on EVA in " + FormatBodies(def) + " Orbit";
                return false;
            }

            if (def.RequiredPartNames != null && def.RequiredPartNames.Length > 0 && !RocketHasAnyPart(rocket, def.RequiredPartNames))
            {
                statusLine = "Requires " + string.Join(" / ", def.RequiredPartNames);
                return false;
            }
            if (def.RequiredPartNamesGroup2 != null && def.RequiredPartNamesGroup2.Length > 0 && !RocketHasAnyPart(rocket, def.RequiredPartNamesGroup2))
            {
                statusLine = "Requires Solar Panel";
                return false;
            }

            if (def.TargetDriveMeters > 0)
            {
                if (CountRoverWheels(rocket) < 2)
                {
                    statusLine = "Needs >= 2 Rover Wheels";
                    return false;
                }
                double done = Math.Max(GetProgressMeters(def.Id),
                    pendingProgressSaveBuffer.TryGetValue(def.Id, out double buf) ? buf : 0.0);
                if (done >= def.TargetDriveMeters)
                {
                    statusLine = "Lab Analysis Complete!";
                    return true;
                }
                statusLine = string.Format(CultureInfo.InvariantCulture, "Drive {0:0}/{1:0} m on {2}",
                    done, def.TargetDriveMeters, FormatBodies(def));
                return false;
            }

            bool sitOk = false;
            switch (def.SituationReq)
            {
                case ExperimentSituationReq.LowOrbit:
                    sitOk = inOrbit && sitKey == "low_orbit";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Low Orbit";
                    break;
                case ExperimentSituationReq.HighOrbit:
                    sitOk = inOrbit && sitKey == "high_orbit";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " High Orbit";
                    break;
                case ExperimentSituationReq.LowOrHighOrbit:
                case ExperimentSituationReq.AnyOrbit:
                    sitOk = inOrbit && (sitKey == "low_orbit" || sitKey == "high_orbit");
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Orbit";
                    break;
                case ExperimentSituationReq.LowerAtmo:
                    sitOk = sitKey == "lower_atmo";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Lower Atmo (>= 5 km)";
                    break;
                case ExperimentSituationReq.UpperAtmo:
                    sitOk = sitKey == "upper_atmo";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Upper Atmo";
                    break;
                case ExperimentSituationReq.AnyAtmo:
                    sitOk = sitKey == "lower_atmo" || sitKey == "upper_atmo";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Atmosphere";
                    break;
                case ExperimentSituationReq.Flyby:
                    sitOk = sitKey == "flyby";
                    if (!sitOk) statusLine = "Enter " + FormatBodies(def) + " Flyby";
                    break;
                case ExperimentSituationReq.OrbitOrFlyby:
                    sitOk = inOrbit || sitKey == "flyby";
                    if (!sitOk) statusLine = "Orbit or Flyby " + FormatBodies(def);
                    break;
                case ExperimentSituationReq.Landed:
                    sitOk = settledLanded;
                    if (!sitOk) statusLine = "Land on " + FormatBodies(def);
                    break;
                default:
                    sitOk = true;
                    break;
            }

            if (!sitOk) return false;

            if (def.MinApoapsisBonusMeters > 0)
            {
                bool ok;
                Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
                double reqApo = planet.Radius + def.MinApoapsisBonusMeters;
                if (!ok || orbit == null || orbit.apoapsis < reqApo)
                {
                    double curKm = ok && orbit != null ? (orbit.apoapsis - planet.Radius) / 1000.0 : 0.0;
                    statusLine = string.Format(CultureInfo.InvariantCulture, "Apoapsis {0:0}/{1:0} km",
                        curKm, def.MinApoapsisBonusMeters / 1000.0);
                    return false;
                }
            }

            statusLine = def.RequiresReturnToEarth ? "Collecting sample..." : "Observing...";
            return true;
        }

        public static void TickEva(Astronaut_EVA eva, string body, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, float dt)
        {
            if (eva == null || loc == null || loc.planet == null || string.IsNullOrEmpty(body)) return;
            var activeExps = GetActiveExperiments();
            if (activeExps.Count == 0) return;

            foreach (ExperimentDef def in activeExps)
            {
                if (!IsAstronautExperiment(def)) continue;
                if (def.RequiresReturnToEarth && PodLedger.HasEvaPendingReturnToken("expm", def.Id))
                    continue;

                string statusLine;
                bool condOk = CheckEvaCondition(eva, def, loc, agl, speed, inOrbit, settledLanded, out statusLine);
                string eKey = "eva|" + def.Id;
                if (!condOk)
                {
                    activeHoldTimers[eKey] = 0.0;
                    continue;
                }

                if (def.HoldSeconds > 0)
                {
                    double prev = 0.0;
                    activeHoldTimers.TryGetValue(eKey, out prev);
                    double next = prev + Math.Max(0.1, dt);
                    activeHoldTimers[eKey] = next;

                    if (prev <= 0.05 && MsgDrawer.main != null)
                        MsgDrawer.main.Log(string.Format("Started EVA Telemetry: {0} ({1:0}s)...", def.Title, def.HoldSeconds));

                    if (next + 0.01 < def.HoldSeconds)
                        continue;
                }

                activeHoldTimers.Remove(eKey);

                if (def.RequiresReturnToEarth)
                {
                    PodLedger.AddEvaPendingReturnToken(body, "expm", def.Id);
                    if (MsgDrawer.main != null)
                    {
                        CareerAudio.PlaySuccess();
                        MsgDrawer.main.Log("EVA Sample Logged (" + def.Title + ") — Board pod & return to Earth for +" + def.RewardSci.ToString("0") + " Sci!");
                    }
                }
                else
                {
                    CompleteExperimentAndPay(def, null, notify: true);
                }
            }
        }

        public static void TickRocket(Rocket rocket, List<Part> pods, string body, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, bool isActive, float dt)
        {
            if (rocket == null || pods == null || pods.Count == 0 || loc == null || loc.planet == null) return;
            var activeExps = GetActiveExperiments();
            if (activeExps.Count == 0) return;

            bool isEarth = string.Equals(body, "Earth", StringComparison.OrdinalIgnoreCase);

            foreach (ExperimentDef def in activeExps)
            {
                if (def.RequiresReturnToEarth && PodLedger.RocketHasToken(rocket, "expm:" + def.Id))
                {
                    if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
                        CompleteExperimentAndPay(def, rocket, isActive);
                    continue;
                }

                if (def.TargetDriveMeters > 0 && RocketMatchesBody(body, def))
                {
                    UpdateRoverOdometer(rocket, def, loc, agl, speed);
                }

                string sitKey, statusLine;
                bool condOk = CheckSituationCondition(rocket, def, loc, agl, speed, inOrbit, settledLanded, out sitKey, out statusLine);
                string rKey = rocket.GetInstanceID() + "|" + def.Id;

                if (!condOk)
                {
                    activeHoldTimers[rKey] = 0.0;
                    continue;
                }

                if (def.HoldSeconds > 0 && def.TargetDriveMeters <= 0 && !IsAstronautExperiment(def))
                {
                    double prev = 0.0;
                    activeHoldTimers.TryGetValue(rKey, out prev);
                    double next = prev + Math.Max(0.1, dt);
                    activeHoldTimers[rKey] = next;

                    if (prev <= 0.05 && isActive && MsgDrawer.main != null)
                    {
                        MsgDrawer.main.Log(string.Format("Started {0} ({1:0}s observation)...", def.Title, def.HoldSeconds));
                    }

                    if (next + 0.01 < def.HoldSeconds)
                        continue;
                }

                activeHoldTimers.Remove(rKey);

                if (def.RequiresReturnToEarth)
                {
                    string token = "expm:" + def.Id;
                    if (!PodLedger.RocketHasToken(rocket, token))
                    {
                        PodLedger.GrantTokenToPodsPublic(pods, token);
                        if (isActive && MsgDrawer.main != null)
                        {
                            CareerAudio.PlaySuccess();
                            MsgDrawer.main.Log("Sample Collected (" + def.Title + ") — Return safely to Earth for +" + def.RewardSci.ToString("0") + " Sci!");
                        }
                    }

                    if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
                        CompleteExperimentAndPay(def, rocket, isActive);
                }
                else
                {
                    CompleteExperimentAndPay(def, rocket, isActive);
                }
            }

            if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
            {
                AwardReturnedExperimentTokens(rocket, isActive);
            }
        }

        private static void UpdateRoverOdometer(Rocket rocket, ExperimentDef def, Location loc, double agl, double speed)
        {
            if (CountRoverWheels(rocket) < 2) return;
            if (agl > 12.0 || speed > 45.0) return;

            string key = rocket.GetInstanceID() + "|" + def.Id;
            Double2 curPos = loc.position;
            Double2 prevPos;
            if (!lastRoverPosByRocketAndExp.TryGetValue(key, out prevPos))
            {
                lastRoverPosByRocketAndExp[key] = curPos;
                return;
            }

            double stepDist = (curPos - prevPos).magnitude;
            lastRoverPosByRocketAndExp[key] = curPos;
            if (stepDist < 0.35 || stepDist > 120.0) return;

            double curStored = GetProgressMeters(def.Id);
            double buffered;
            pendingProgressSaveBuffer.TryGetValue(def.Id, out buffered);
            double nextTotal = Math.Min(def.TargetDriveMeters, Math.Max(curStored, buffered) + stepDist);
            pendingProgressSaveBuffer[def.Id] = nextTotal;

            if (nextTotal >= def.TargetDriveMeters || nextTotal - curStored >= 15.0)
                SetProgressMeters(def.Id, nextTotal);
        }

        public static double PreviewReturnedExperimentSci(Rocket rocket, out int count, List<string> lines, bool requireActiveControl = true)
        {
            count = 0;
            double totalSci = 0.0;
            bool hasControlOrPod = requireActiveControl
                ? ScienceSystem.HasValidControl(rocket)
                : ScienceSystem.HasRecoverableCommandPod(rocket);
            if (rocket == null || !hasControlOrPod) return 0.0;

            foreach (ExperimentDef def in GetActiveExperiments())
            {
                if (!def.RequiresReturnToEarth) continue;
                if (PodLedger.RocketHasToken(rocket, "expm:" + def.Id))
                {
                    totalSci += def.RewardSci;
                    count++;
                    if (lines != null)
                        lines.Add(string.Format("Experiment Sample: {0} -> +{1:0} Sci", def.Title, def.RewardSci));
                }
            }
            return totalSci;
        }

        public static double AwardReturnedExperimentTokens(Rocket rocket, bool notify, bool requireActiveControl = true)
        {
            bool hasControlOrPod = requireActiveControl
                ? ScienceSystem.HasValidControl(rocket)
                : ScienceSystem.HasRecoverableCommandPod(rocket);
            if (rocket == null || !hasControlOrPod) return 0.0;
            double awarded = 0.0;
            foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "expm:"))
            {
                ExperimentDef def = GetById(id);
                if (def != null && IsActive(def.Id) && !IsCompleted(def.Id))
                {
                    awarded += def.RewardSci;
                    CompleteExperimentAndPay(def, rocket, notify);
                }
            }
            return awarded;
        }

        public static double AwardReturnedExperimentIds(IEnumerable<string> expIds, bool notify)
        {
            if (expIds == null) return 0.0;
            double awarded = 0.0;
            foreach (string id in expIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                ExperimentDef def = GetById(id);
                if (def != null && IsActive(def.Id) && !IsCompleted(def.Id))
                {
                    awarded += def.RewardSci;
                    CompleteExperimentAndPay(def, null, notify);
                }
            }
            return awarded;
        }

        private static void CompleteExperimentAndPay(ExperimentDef def, Rocket rocket, bool notify)
        {
            if (def == null) return;
            var list = GetUpgradesList(true);
            if (list == null) return;
            if (list.Contains(DonePrefix + def.Id)) return;

            list.RemoveAll(s => s == ActivePrefix + def.Id ||
                (s != null && s.StartsWith(ProgPrefix + def.Id + ":", StringComparison.Ordinal)) ||
                (s != null && s.StartsWith(BasePrefix + def.Id + ":", StringComparison.Ordinal)));
            list.Add(DonePrefix + def.Id);
            pendingProgressSaveBuffer.Remove(def.Id);
            PodLedger.ClearEvaPendingReturnTokensFor("expm", def.Id);
            if (rocket != null)
                PodLedger.ConsumeTokensWithPrefix(rocket, "expm:" + def.Id);

            if (def.RewardSci > 0)
                ScienceSystem.AddScience(def.RewardSci);

            string msg = string.Format("Experiment Registered: {0} (+{1:0} Science)", def.Title, def.RewardSci);
            CareerLog.Info(msg);
            if (notify && MsgDrawer.main != null)
            {
                CareerAudio.PlaySuccess();
                MsgDrawer.main.Log(msg);
            }
        }

        public static string GetHudStatusText(Rocket rocket, out bool highlightReady)
        {
            highlightReady = false;
            var active = GetActiveExperiments();
            if (active.Count == 0)
                return "Experiments: None active (Open Hub -> Experiments)";

            ExperimentDef first = active[0];
            if (rocket == null)
            {
                Astronaut_EVA eva = ScienceSystem.GetActiveEva();
                if (eva == null || eva.location == null || eva.location.Value == null || eva.location.Value.planet == null)
                    return string.Format("Exp ({0}/{1}): {2}", active.Count, MaxActiveExperiments, first.Title);

                Location evaLoc = eva.location.Value;
                double evaAgl = ScienceSystem.GetAgl(evaLoc);
                double evaSpeed = evaLoc.velocity.magnitude;
                bool evaSettled = ScienceSystem.IsGrounded(evaAgl, evaSpeed);
                string b, bd, sk, sl;
                ScienceSystem.DetectLocationSituation(evaLoc, out b, out bd, out sk, out sl);
                bool evaOrbit = sk == "low_orbit" || sk == "high_orbit";

                ExperimentDef chosenEva = first;
                string chosenEvaStatus = "";
                bool chosenCollectingEva = false;

                foreach (ExperimentDef e in active)
                {
                    if (e.RequiresReturnToEarth && PodLedger.HasEvaPendingReturnToken("expm", e.Id))
                    {
                        chosenEva = e;
                        highlightReady = true;
                        return string.Format("{0}: EVA Sample Ready — Board & Return!", e.Title);
                    }
                    string est;
                    if (CheckEvaCondition(eva, e, evaLoc, evaAgl, evaSpeed, evaOrbit, evaSettled, out est))
                    {
                        chosenEva = e;
                        chosenCollectingEva = true;
                        chosenEvaStatus = est;
                        break;
                    }
                    if (IsAstronautExperiment(e) && RocketMatchesBody(b, e))
                    {
                        chosenEva = e;
                        chosenEvaStatus = est;
                    }
                }

                if (string.IsNullOrEmpty(chosenEvaStatus))
                    chosenCollectingEva = CheckEvaCondition(eva, chosenEva, evaLoc, evaAgl, evaSpeed, evaOrbit, evaSettled, out chosenEvaStatus);

                if (chosenCollectingEva && chosenEva.HoldSeconds > 0)
                {
                    highlightReady = true;
                    double elapsed = GetEvaHoldSecondsElapsed(chosenEva.Id);
                    chosenEvaStatus = string.Format(CultureInfo.InvariantCulture, "EVA Telemetry {0:0}/{1:0}s",
                        Math.Min(chosenEva.HoldSeconds, elapsed), chosenEva.HoldSeconds);
                }

                return string.Format("{0}: {1}", chosenEva.Title, string.IsNullOrEmpty(chosenEvaStatus) ? chosenEva.ObjectiveSummary : chosenEvaStatus);
            }

            if (rocket.location == null || rocket.location.Value == null || rocket.location.Value.planet == null)
                return string.Format("Exp ({0}/{1}): {2}", active.Count, MaxActiveExperiments, first.Title);

            Location loc = rocket.location.Value;
            double agl = ScienceSystem.GetAgl(loc);
            double speed = loc.velocity.magnitude;
            bool settled = ScienceSystem.IsGrounded(agl, speed);
            bool inOrbit = false;
            bool ok;
            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
            if (ok && orbit != null && orbit.pathType != PathType.Escape && orbit.pathType != PathType.Encounter)
            {
                double safeRadius = loc.planet.Radius + (loc.planet.HasAtmospherePhysics ? loc.planet.AtmosphereHeightPhysics : 0.0);
                if (orbit.periapsis >= safeRadius) inOrbit = true;
            }

            string body = string.IsNullOrEmpty(loc.planet.codeName) ? loc.planet.DisplayName : loc.planet.codeName;
            ExperimentDef chosen = first;
            string chosenStatus = "";
            bool chosenCollecting = false;
            bool chosenReturnReady = false;

            foreach (ExperimentDef e in active)
            {
                if (e.RequiresReturnToEarth &&
                    (PodLedger.RocketHasToken(rocket, "expm:" + e.Id) || PodLedger.HasEvaPendingReturnToken("expm", e.Id)))
                {
                    chosen = e;
                    chosenReturnReady = true;
                    chosenStatus = "Sample Ready — Return to Earth!";
                    break;
                }

                string sk, st;
                bool cond = CheckSituationCondition(rocket, e, loc, agl, speed, inOrbit, settled, out sk, out st);
                if (cond)
                {
                    chosen = e;
                    chosenCollecting = true;
                    chosenStatus = st;
                    break;
                }

                if (RocketMatchesBody(body, e))
                {
                    chosen = e;
                    chosenStatus = st;
                }
            }

            if (chosenReturnReady)
            {
                highlightReady = true;
                return string.Format("{0}: {1}", chosen.Title, chosenStatus);
            }

            if (string.IsNullOrEmpty(chosenStatus))
            {
                string sk;
                chosenCollecting = CheckSituationCondition(rocket, chosen, loc, agl, speed, inOrbit, settled, out sk, out chosenStatus);
            }

            if (chosenCollecting && chosen.HoldSeconds > 0 && chosen.TargetDriveMeters <= 0 && !IsAstronautExperiment(chosen))
            {
                highlightReady = true;
                double elapsed = GetHoldSecondsElapsed(rocket, chosen.Id);
                string verb = chosen.RequiresReturnToEarth ? "Sampling" : "Observing";
                chosenStatus = string.Format(CultureInfo.InvariantCulture, "{0} {1:0}/{2:0}s",
                    verb, Math.Min(chosen.HoldSeconds, elapsed), chosen.HoldSeconds);
            }

            return string.Format("{0}: {1}", chosen.Title, string.IsNullOrEmpty(chosenStatus) ? chosen.ObjectiveSummary : chosenStatus);
        }
    }
}
