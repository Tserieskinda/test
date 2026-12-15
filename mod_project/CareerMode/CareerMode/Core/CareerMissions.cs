using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace CareerMode.Core
{
    public enum MissionCategory
    {
        SpeedFlight,
        PartTests,
        Orbital,
        Rovers,
        Landmarks,
        DeepSpace,
        AstronautOps,
        Rotating
    }

    public enum MissionAtmoRequirement
    {
        None,
        Lower,
        Upper,
        AnyAtmo
    }

    public enum MissionKind
    {
        SpeedReturn,
        PartTest,
        AltitudeOrOrbit,
        RoverDrive,
        LandmarkLanding,
        SampleOrSurveyReturn,
        AstronautActivity,
        TimedContract
    }

    public class MissionDef
    {
        public string Id;
        public string ChainId;
        public int Tier;
        public string PrerequisiteId;
        public MissionCategory Category;
        public MissionKind Kind;
        public string Title;
        public string Description;
        public string ObjectiveSummary;
        public double RewardK;
        public string TargetBody;
        public string[] AllowedBodies;
        public bool RequiresReturnToEarth;
        public bool IsPartTest;
        public string[] RequiredPartNames;
        public string[] RequiredPartNamesGroup2;
        public string[] RequiredPartNamesGroup3;
        public string[] LoanPartNames;
        public string[] PreviewBuilderPartIds;
        public double MinSpeed;
        public MissionAtmoRequirement AtmoReq;
        public double MinAglMeters;
        public double MinApoapsisBonusMeters;
        public bool RequireOrbit;
        public bool RequireOrbitOrFlyby;
        public bool RequireLanded;
        public double TargetDriveMeters;
        public string[] LandmarkHints;
        public string LandmarkDisplayName;
        public double FallbackLandmarkAngleDeg;
        public float RowIndex;
        public int ColumnIndex;

        // Astronaut & Rotating contract extensions
        public bool RequireCrew;
        public bool RequireEva;
        public bool RequireNewFlag;
        public bool RequireNewRock;
        public bool RequireNewFlagOrRock;
        public double HoldSeconds;
        public bool IsRotatingSlot;
        public int RotatingSlotIndex;
        public string ActiveOfferId;
        public bool IsPlaceholderHardware;
    }

    /// <summary>
    /// KSP-style tiered contracts, Astronaut EVA/Flag/Rock expeditions, &amp; repeatable rotating contracts:
    /// - Tiered Speed Flight &amp; Return contracts
    /// - Non-OP Part Testing contracts with temporary part loans
    /// - Altitude &amp; Orbital Infrastructure contracts
    /// - Planetary Rover Expeditions with temporary Rover Wheel loans
    /// - Planetary Landmark Landings with live surface bearing guidance
    /// - Deep-Space Sample Return contracts
    /// - Astronaut Ops (EVA, Moon/Mars Flag planting &amp; Surface Rock collection)
    /// - Repeatable Rotating Contracts (Customer Satellites [placeholder specs pending .bp] &amp; Space Tourism)
    ///   with low-funds (&lt; $60k) anti-softlock Earth offer protection.
    ///
    /// State persists atomically inside CareerState.main.state.unlocked_Upgrades (__mis:act:*, __mis:done:*, __mis:prog:*,
    /// __mis:base:*, __mis:rot:*, __mis:offer:*, __mis:rotseed:*, __mis:rotdone:*)
    /// and per-pod return tokens live in PodLedger ("mis:<id>" or "mis:<slotId>|<offerId>").
    /// </summary>
    public static class CareerMissions
    {
        public const int MaxActiveMissions = 4;
        public const int RotatingSlotCount = 3;
        public const double LowFundsAntiSoftlockThresholdK = 60.0;

        private const string ActivePrefix = "__mis:act:";
        private const string DonePrefix = "__mis:done:";
        private const string ProgPrefix = "__mis:prog:";
        private const string BasePrefix = "__mis:base:";
        private const string RotOfferPrefix = "__mis:rot:";
        private const string LockedOfferPrefix = "__mis:offer:";
        private const string RotSeedPrefix = "__mis:rotseed:";
        private const string RotDonePrefix = "__mis:rotdone:";
        private const BindingFlags AnyFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly List<MissionDef> allMissions = new List<MissionDef>();
        private static readonly Dictionary<string, MissionDef> byId = new Dictionary<string, MissionDef>(StringComparer.Ordinal);
        private static readonly List<MissionDef> rotatingPool = new List<MissionDef>();
        private static readonly Dictionary<string, MissionDef> rotatingByOfferId = new Dictionary<string, MissionDef>(StringComparer.Ordinal);

        private static readonly Dictionary<string, Double2> lastRoverPosByRocketAndMission = new Dictionary<string, Double2>(StringComparer.Ordinal);
        private static readonly Dictionary<string, double> pendingProgressSaveBuffer = new Dictionary<string, double>(StringComparer.Ordinal);
        private static readonly Dictionary<string, double> activeHoldTimers = new Dictionary<string, double>(StringComparer.Ordinal);
        private static readonly HashSet<string> loggedLandmarksForPlanet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> notifiedReadyTestKeys = new HashSet<string>(StringComparer.Ordinal);

        private static readonly string[] ConeOrFairingParts = new[]
        {
            "Cone Small", "Cone Small Side", "Cone Side", "Cone", "Cone Round",
            "Fairing Cone", "Fairing Cone Round", "Fairing", "Fairing Base"
        };

        private static readonly string[] SolarArrayParts = new[] { "Solar Array 2", "Solar Array 3" };
        private static readonly string[] AstronautFullParts = new[] { "Astronaut", "Crew Seat", "Lander Can" };
        private static readonly string[] AstronautEvaParts = new[] { "Astronaut", "Crew Seat" };

        static CareerMissions()
        {
            BuildCatalog();
        }

        public static IReadOnlyList<MissionDef> AllMissions => allMissions;

        public static void ClearRuntimeState()
        {
            lastRoverPosByRocketAndMission.Clear();
            pendingProgressSaveBuffer.Clear();
            activeHoldTimers.Clear();
            notifiedReadyTestKeys.Clear();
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

        public static string GetCategoryLabel(MissionCategory cat)
        {
            switch (cat)
            {
                case MissionCategory.SpeedFlight: return "Speed Flight";
                case MissionCategory.PartTests: return "Part Tests";
                case MissionCategory.Orbital: return "Orbital";
                case MissionCategory.Rovers: return "Rovers";
                case MissionCategory.Landmarks: return "Landmarks";
                case MissionCategory.DeepSpace: return "Deep Space";
                case MissionCategory.AstronautOps: return "Astronaut Ops";
                case MissionCategory.Rotating: return "Rotating Contracts";
                default: return cat.ToString();
            }
        }

        private static void Register(MissionDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.Id)) return;
            allMissions.Add(def);
            byId[def.Id] = def;
        }

        private static void RegisterRotatingOffer(MissionDef offer)
        {
            if (offer == null || string.IsNullOrEmpty(offer.ActiveOfferId)) return;
            rotatingPool.Add(offer);
            rotatingByOfferId[offer.ActiveOfferId] = offer;
        }

        private static void BuildCatalog()
        {
            allMissions.Clear();
            byId.Clear();
            rotatingPool.Clear();
            rotatingByOfferId.Clear();

            // Row 0: Speed Flight & Atmospheric Trials
            Register(new MissionDef
            {
                Id = "mis_speed_1",
                ChainId = "speed",
                Tier = 1,
                RowIndex = 0,
                ColumnIndex = 0,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight I",
                Description = "Fly a controlled craft through Earth's lower atmosphere (>= 5 km AGL) at 260 m/s or faster, then land and recover safely on Earth.",
                ObjectiveSummary = "Earth Lower Atmo >= 260 m/s + Return",
                RewardK = 28.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 260.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_2",
                ChainId = "speed",
                Tier = 2,
                PrerequisiteId = "mis_speed_1",
                RowIndex = 0,
                ColumnIndex = 1,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight II",
                Description = "Push into supersonic flight inside Earth's lower atmosphere (>= 600 m/s) and bring the capsule or probe back safely.",
                ObjectiveSummary = "Earth Lower Atmo >= 600 m/s + Return",
                RewardK = 55.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 600.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_3",
                ChainId = "speed",
                Tier = 3,
                PrerequisiteId = "mis_speed_2",
                RowIndex = 0,
                ColumnIndex = 2,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight III",
                Description = "Reach hypersonic speed (>= 1,400 m/s) inside Earth's upper atmosphere and return safely for recovery.",
                ObjectiveSummary = "Earth Upper Atmo >= 1,400 m/s + Return",
                RewardK = 95.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                MinSpeed = 1400.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_4",
                ChainId = "speed",
                Tier = 4,
                PrerequisiteId = "mis_speed_3",
                RowIndex = 0,
                ColumnIndex = 3,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Martian Mach Pass",
                Description = "Enter Mars's atmosphere at >= 900 m/s with an active pod and return telemetry safely to Earth.",
                ObjectiveSummary = "Mars Atmo >= 900 m/s + Return",
                RewardK = 380.0,
                TargetBody = "Mars",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.AnyAtmo,
                MinSpeed = 900.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_5",
                ChainId = "speed",
                Tier = 5,
                PrerequisiteId = "mis_speed_4",
                RowIndex = 0,
                ColumnIndex = 4,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Cytherean Aeropass",
                Description = "Skim through Venus's upper atmosphere at >= 1,600 m/s and return the data capsule safely to Earth.",
                ObjectiveSummary = "Venus Upper Atmo >= 1,600 m/s + Return",
                RewardK = 540.0,
                TargetBody = "Venus",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                MinSpeed = 1600.0
            });

            // Row 1: Part Testing Contracts (non-OP parts only, temporary loan granted while active)
            Register(new MissionDef
            {
                Id = "mis_test_1",
                ChainId = "parts",
                Tier = 1,
                RowIndex = 1,
                ColumnIndex = 0,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Pad Test: Structural Strut",
                Description = "Attach a Structural Part (Strut, loaned temporarily for this contract) onto a rocket at the Earth launchpad and click Run Test in the Career HUD.",
                ObjectiveSummary = "Earth Landed + Strut mounted",
                RewardK = 18.0,
                TargetBody = "Earth",
                IsPartTest = true,
                RequireLanded = true,
                RequiredPartNames = new[] { "Strut", "Strut 2" },
                LoanPartNames = new[] { "Strut", "Strut 2" },
                PreviewBuilderPartIds = new[] { "Strut", "Strut 2" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_2",
                ChainId = "parts",
                Tier = 2,
                PrerequisiteId = "mis_test_1",
                RowIndex = 1,
                ColumnIndex = 1,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Flight Test: Side Parachute",
                Description = "Carry a Side Parachute (loaned temporarily) through Earth's lower atmosphere at >= 110 m/s and trigger the part test in the Career HUD.",
                ObjectiveSummary = "Earth Lower Atmo >= 110 m/s + Side Parachute",
                RewardK = 34.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 110.0,
                RequiredPartNames = new[] { "Parachute Side" },
                LoanPartNames = new[] { "Parachute Side" },
                PreviewBuilderPartIds = new[] { "Parachute Side" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_3",
                ChainId = "parts",
                Tier = 3,
                PrerequisiteId = "mis_test_2",
                RowIndex = 1,
                ColumnIndex = 2,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Upper-Atmo Test: Side Separator",
                Description = "Bring a Side Separator (loaned temporarily) into Earth's upper atmosphere and execute the separation telemetry test in the Career HUD.",
                ObjectiveSummary = "Earth Upper Atmo + Side Separator",
                RewardK = 58.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                RequiredPartNames = new[] { "Side Separator" },
                LoanPartNames = new[] { "Side Separator" },
                PreviewBuilderPartIds = new[] { "Side Separator" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_4",
                ChainId = "parts",
                Tier = 4,
                PrerequisiteId = "mis_test_3",
                RowIndex = 1,
                ColumnIndex = 3,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Thermal Test: Heat Shield",
                Description = "Test a Heat Shield (loaned temporarily) at >= 950 m/s inside Earth's atmosphere and run the thermal test in the Career HUD.",
                ObjectiveSummary = "Earth Atmo >= 950 m/s + Heat Shield",
                RewardK = 90.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.AnyAtmo,
                MinSpeed = 950.0,
                RequiredPartNames = new[] { "Heat Shield", "Heat Shield Hollow" },
                LoanPartNames = new[] { "Heat Shield", "Heat Shield Hollow" },
                PreviewBuilderPartIds = new[] { "Heat Shield@2", "Heat Shield@3" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_5",
                ChainId = "parts",
                Tier = 5,
                PrerequisiteId = "mis_test_4",
                RowIndex = 1,
                ColumnIndex = 4,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Vacuum Test: Landing Leg",
                Description = "Carry a Landing Leg (loaned temporarily) out of Earth's atmosphere into space and click Run Test in the Career HUD.",
                ObjectiveSummary = "Space above Earth + Landing Leg",
                RewardK = 135.0,
                TargetBody = "Earth",
                IsPartTest = true,
                MinAglMeters = 35000.0,
                RequiredPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                LoanPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                PreviewBuilderPartIds = new[] { "Landing Leg", "Landing Leg Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_6",
                ChainId = "parts",
                Tier = 6,
                PrerequisiteId = "mis_test_5",
                RowIndex = 1,
                ColumnIndex = 5,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Orbital Test: RCS Thruster",
                Description = "Achieve a stable Earth orbit with an RCS Thruster or Block (loaned temporarily) and trigger orbital attitude calibration.",
                ObjectiveSummary = "Earth Orbit + RCS Thruster",
                RewardK = 195.0,
                TargetBody = "Earth",
                IsPartTest = true,
                RequireOrbit = true,
                RequiredPartNames = new[] { "RCS", "RCS V2", "RCS Block", "RCS Block V2" },
                LoanPartNames = new[] { "RCS", "RCS V2", "RCS Block", "RCS Block V2" },
                PreviewBuilderPartIds = new[] { "RCS", "RCS Block" }
            });

            // Row 2: Altitude & Orbital Contracts
            Register(new MissionDef
            {
                Id = "mis_alt_1",
                ChainId = "orbital",
                Tier = 1,
                RowIndex = 2,
                ColumnIndex = 0,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Sounding Rocket 15 km",
                Description = "Launch a controlled sounding rocket above 15 km AGL over Earth and return safely for recovery.",
                ObjectiveSummary = "Earth >= 15 km AGL + Return",
                RewardK = 24.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                MinAglMeters = 15000.0
            });
            Register(new MissionDef
            {
                Id = "mis_alt_2",
                ChainId = "orbital",
                Tier = 2,
                PrerequisiteId = "mis_alt_1",
                RowIndex = 2,
                ColumnIndex = 1,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Karman Boundary Hop",
                Description = "Exit Earth's atmosphere completely into space and recover your capsule or probe safely on Earth.",
                ObjectiveSummary = "Exit Earth Atmosphere + Return",
                RewardK = 48.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                MinAglMeters = 62000.0
            });
            Register(new MissionDef
            {
                Id = "mis_orb_1",
                ChainId = "orbital",
                Tier = 3,
                PrerequisiteId = "mis_alt_2",
                RowIndex = 2,
                ColumnIndex = 2,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "High-Altitude Earth Relay",
                Description = "Place a controlled craft into a stable Earth orbit with apoapsis at least 300 km above Earth's surface.",
                ObjectiveSummary = "Earth Orbit (Apoapsis >= 300 km)",
                RewardK = 115.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                MinApoapsisBonusMeters = 300000.0
            });
            Register(new MissionDef
            {
                Id = "mis_orb_2",
                ChainId = "orbital",
                Tier = 4,
                PrerequisiteId = "mis_orb_1",
                RowIndex = 2,
                ColumnIndex = 3,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Lunar Solar Survey Orbit",
                Description = "Place a controlled craft equipped with a Solar Panel (loaned if locked) into stable lunar orbit.",
                ObjectiveSummary = "Moon Orbit + Solar Panel",
                RewardK = 210.0,
                TargetBody = "Moon",
                RequireOrbit = true,
                RequiredPartNames = SolarArrayParts,
                LoanPartNames = SolarArrayParts,
                PreviewBuilderPartIds = SolarArrayParts
            });
            Register(new MissionDef
            {
                Id = "mis_orb_3",
                ChainId = "orbital",
                Tier = 5,
                PrerequisiteId = "mis_orb_2",
                RowIndex = 2,
                ColumnIndex = 4,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Jovian System Explorer",
                Description = "Achieve a stable orbit around Jupiter or any Galilean moon (Io, Europa, Ganymede, or Callisto).",
                ObjectiveSummary = "Orbit Jupiter or Galilean Moon",
                RewardK = 680.0,
                TargetBody = "Jupiter",
                AllowedBodies = new[] { "Jupiter", "Io", "Europa", "Ganymede", "Callisto" },
                RequireOrbit = true
            });

            // Row 3: Planetary Rover Expeditions (wheels temporarily loaned!)
            Register(new MissionDef
            {
                Id = "mis_rov_1",
                ChainId = "rovers",
                Tier = 1,
                RowIndex = 3,
                ColumnIndex = 0,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Proving Grounds Rover",
                Description = "Build a rover using Rover Wheels (loaned temporarily!) and drive 200 meters across Earth's surface.",
                ObjectiveSummary = "Earth Surface: Drive 200 m (>= 2 Wheels)",
                RewardK = 42.0,
                TargetBody = "Earth",
                TargetDriveMeters = 200.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_2",
                ChainId = "rovers",
                Tier = 2,
                PrerequisiteId = "mis_rov_1",
                RowIndex = 3,
                ColumnIndex = 1,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Lunar Regolith Rover",
                Description = "Land a wheeled rover on the Moon (Rover Wheels loaned temporarily!) and drive 300 meters across the surface.",
                ObjectiveSummary = "Moon Surface: Drive 300 m (>= 2 Wheels)",
                RewardK = 240.0,
                TargetBody = "Moon",
                TargetDriveMeters = 300.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_3",
                ChainId = "rovers",
                Tier = 3,
                PrerequisiteId = "mis_rov_2",
                RowIndex = 3,
                ColumnIndex = 2,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Martian Pathfinder Rover",
                Description = "Deploy a rover on Mars (Rover Wheels loaned temporarily!) and drive 500 meters across Martian terrain.",
                ObjectiveSummary = "Mars Surface: Drive 500 m (>= 2 Wheels)",
                RewardK = 480.0,
                TargetBody = "Mars",
                TargetDriveMeters = 500.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_4",
                ChainId = "rovers",
                Tier = 4,
                PrerequisiteId = "mis_rov_3",
                RowIndex = 3,
                ColumnIndex = 3,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Mercurian Solar Rover",
                Description = "Touch down on Mercury with a wheeled rover (Wheels loaned!) and traverse 450 meters across the cratered crust.",
                ObjectiveSummary = "Mercury Surface: Drive 450 m (>= 2 Wheels)",
                RewardK = 760.0,
                TargetBody = "Mercury",
                TargetDriveMeters = 450.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_5",
                ChainId = "rovers",
                Tier = 5,
                PrerequisiteId = "mis_rov_4",
                RowIndex = 3,
                ColumnIndex = 4,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Titan Cryo-Rover",
                Description = "Land a rover on Titan (Wheels loaned!) and drive 600 meters through the frozen hydrocarbon plains.",
                ObjectiveSummary = "Titan Surface: Drive 600 m (>= 2 Wheels)",
                RewardK = 1250.0,
                TargetBody = "Titan",
                TargetDriveMeters = 600.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });

            // Row 4: Planetary Landmark Landings
            Register(new MissionDef
            {
                Id = "mis_lm_1",
                ChainId = "landmarks",
                Tier = 1,
                RowIndex = 4,
                ColumnIndex = 0,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Tycho Crater",
                Description = "Land a controlled craft inside the Moon's Tycho Crater landmark zone. Live bearing and angle guidance displays in Career HUD.",
                ObjectiveSummary = "Land at Moon -> Tycho Crater",
                RewardK = 260.0,
                TargetBody = "Moon",
                LandmarkDisplayName = "Tycho Crater",
                LandmarkHints = new[] { "Tycho" },
                FallbackLandmarkAngleDeg = 225.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_2",
                ChainId = "landmarks",
                Tier = 2,
                PrerequisiteId = "mis_lm_1",
                RowIndex = 4,
                ColumnIndex = 1,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Sea of Tranquility",
                Description = "Land at the Moon's Sea of Tranquility landmark and return the command pod safely to Earth.",
                ObjectiveSummary = "Moon Sea of Tranquility + Return",
                RewardK = 360.0,
                TargetBody = "Moon",
                RequiresReturnToEarth = true,
                LandmarkDisplayName = "Sea of Tranquility",
                LandmarkHints = new[] { "Tranquility", "Mare Tranquillitatis" },
                FallbackLandmarkAngleDeg = 60.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_3",
                ChainId = "landmarks",
                Tier = 3,
                PrerequisiteId = "mis_lm_2",
                RowIndex = 4,
                ColumnIndex = 2,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Olympus Mons",
                Description = "Navigate Martian entry and land a controlled craft on Mars's Olympus Mons landmark.",
                ObjectiveSummary = "Land at Mars -> Olympus Mons",
                RewardK = 560.0,
                TargetBody = "Mars",
                LandmarkDisplayName = "Olympus Mons",
                LandmarkHints = new[] { "Olympus" },
                FallbackLandmarkAngleDeg = 135.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_4",
                ChainId = "landmarks",
                Tier = 4,
                PrerequisiteId = "mis_lm_3",
                RowIndex = 4,
                ColumnIndex = 3,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Valles Marineris",
                Description = "Touch down inside Mars's Valles Marineris canyon landmark and return samples safely to Earth.",
                ObjectiveSummary = "Mars Valles Marineris + Return",
                RewardK = 820.0,
                TargetBody = "Mars",
                RequiresReturnToEarth = true,
                LandmarkDisplayName = "Valles Marineris",
                LandmarkHints = new[] { "Valles", "Marineris" },
                FallbackLandmarkAngleDeg = 310.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_5",
                ChainId = "landmarks",
                Tier = 5,
                PrerequisiteId = "mis_lm_4",
                RowIndex = 4,
                ColumnIndex = 4,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Caloris Basin",
                Description = "Complete a precision landing inside Mercury's Caloris Basin landmark zone.",
                ObjectiveSummary = "Land at Mercury -> Caloris Basin",
                RewardK = 980.0,
                TargetBody = "Mercury",
                LandmarkDisplayName = "Caloris Basin",
                LandmarkHints = new[] { "Caloris" },
                FallbackLandmarkAngleDeg = 45.0
            });

            // Row 5: Deep-Space Sample Returns
            Register(new MissionDef
            {
                Id = "mis_ds_1",
                ChainId = "deepspace",
                Tier = 1,
                RowIndex = 5,
                ColumnIndex = 0,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Phobos / Deimos Sample Return",
                Description = "Land on Phobos or Deimos with a controlled pod and return regolith samples safely to Earth.",
                ObjectiveSummary = "Land on Phobos or Deimos + Return",
                RewardK = 590.0,
                TargetBody = "Phobos",
                AllowedBodies = new[] { "Phobos", "Deimos" },
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_2",
                ChainId = "deepspace",
                Tier = 2,
                PrerequisiteId = "mis_ds_1",
                RowIndex = 5,
                ColumnIndex = 1,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Ceres Asteroid Prospecting",
                Description = "Land on dwarf planet Ceres and return mineral core samples safely to Earth.",
                ObjectiveSummary = "Land on Ceres + Return",
                RewardK = 740.0,
                TargetBody = "Ceres",
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_3",
                ChainId = "deepspace",
                Tier = 3,
                PrerequisiteId = "mis_ds_2",
                RowIndex = 5,
                ColumnIndex = 2,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Europa Subsurface Ice Core",
                Description = "Land on Europa's icy crust and return cryogenic core samples safely back to Earth.",
                ObjectiveSummary = "Land on Europa + Return",
                RewardK = 1150.0,
                TargetBody = "Europa",
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_4",
                ChainId = "deepspace",
                Tier = 4,
                PrerequisiteId = "mis_ds_3",
                RowIndex = 5,
                ColumnIndex = 3,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Outer Giants Telemetry Return",
                Description = "Enter orbit around Saturn, Uranus, or Neptune and bring the telemetry pod safely back to Earth.",
                ObjectiveSummary = "Orbit Saturn/Uranus/Neptune + Return",
                RewardK = 1550.0,
                TargetBody = "Saturn",
                AllowedBodies = new[] { "Saturn", "Uranus", "Neptune" },
                RequireOrbit = true,
                RequiresReturnToEarth = true
            });

            // Row 6: Astronaut Ops (SFSAstronautMod EVA, Flag planting & Surface Rock collection)
            Register(new MissionDef
            {
                Id = "mis_astro_1",
                ChainId = "astronaut",
                Tier = 1,
                RowIndex = 6,
                ColumnIndex = 0,
                Category = MissionCategory.AstronautOps,
                Kind = MissionKind.AstronautActivity,
                Title = "First Orbital EVA",
                Description = "Launch a crewed vessel with an Astronaut (Astronaut & Crew Seat loaned if locked), step outside on EVA in Earth orbit, then board and return safely to Earth.",
                ObjectiveSummary = "EVA in Earth Orbit + Return to Earth",
                RewardK = 65.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                RequireEva = true,
                RequiresReturnToEarth = true,
                LoanPartNames = AstronautEvaParts,
                PreviewBuilderPartIds = AstronautEvaParts
            });
            Register(new MissionDef
            {
                Id = "mis_astro_2",
                ChainId = "astronaut",
                Tier = 2,
                PrerequisiteId = "mis_astro_1",
                RowIndex = 6,
                ColumnIndex = 1,
                Category = MissionCategory.AstronautOps,
                Kind = MissionKind.AstronautActivity,
                Title = "Lunar Surface EVA & Flag",
                Description = "Land astronauts on the Moon, exit onto the lunar regolith on EVA to plant a new Flag, then bring your crew safely home to Earth.",
                ObjectiveSummary = "Plant New Moon Flag + Return to Earth",
                RewardK = 310.0,
                TargetBody = "Moon",
                RequireLanded = true,
                RequireNewFlag = true,
                RequiresReturnToEarth = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
            Register(new MissionDef
            {
                Id = "mis_astro_3",
                ChainId = "astronaut",
                Tier = 3,
                PrerequisiteId = "mis_astro_2",
                RowIndex = 6,
                ColumnIndex = 2,
                Category = MissionCategory.AstronautOps,
                Kind = MissionKind.AstronautActivity,
                Title = "Apollo Rock & Flag Expedition",
                Description = "Land on the Moon, plant a new Flag AND collect a lunar surface Rock on EVA, then return your crew safely to Earth.",
                ObjectiveSummary = "New Moon Flag + Moon Rock + Return",
                RewardK = 420.0,
                TargetBody = "Moon",
                RequireLanded = true,
                RequireNewFlag = true,
                RequireNewRock = true,
                RequiresReturnToEarth = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
            Register(new MissionDef
            {
                Id = "mis_astro_4",
                ChainId = "astronaut",
                Tier = 4,
                PrerequisiteId = "mis_astro_3",
                RowIndex = 6,
                ColumnIndex = 3,
                Category = MissionCategory.AstronautOps,
                Kind = MissionKind.AstronautActivity,
                Title = "Martian Pioneer Flag & Rock",
                Description = "Land astronauts on Mars, plant a new Martian Flag and gather a surface Rock specimen on EVA, then return safely to Earth.",
                ObjectiveSummary = "New Mars Flag + Mars Rock + Return",
                RewardK = 720.0,
                TargetBody = "Mars",
                RequireLanded = true,
                RequireNewFlag = true,
                RequireNewRock = true,
                RequiresReturnToEarth = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });

            // Row 7: 3 Repeatable Rotating Contract Slots
            for (int i = 0; i < RotatingSlotCount; i++)
            {
                Register(new MissionDef
                {
                    Id = "mis_rot_slot_" + i,
                    ChainId = "rotating",
                    Tier = 0,
                    RowIndex = 7,
                    ColumnIndex = i,
                    Category = MissionCategory.Rotating,
                    Kind = MissionKind.TimedContract,
                    Title = "Rotating Contract #" + (i + 1),
                    Description = "Repeatable commercial contract slot. Offers cycle automatically after completion or via Cycle Offers.",
                    ObjectiveSummary = "Commercial Contract",
                    RewardK = 48.0,
                    TargetBody = "Earth",
                    IsRotatingSlot = true,
                    RotatingSlotIndex = i
                });
            }

            // 10-Offer Rotating Pool ($36k-$245k payouts, realistic stable orbits, customer satellites use placeholder specs)
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_sat_weather",
                ChainId = "rotating",
                Tier = 0,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Customer MicroSat: Weather-1",
                Description = "Place a commercial weather satellite (Probe + Solar Panel — placeholder hardware spec, custom .bp payload support coming soon) into stable Earth Low Orbit for 10 seconds.",
                ObjectiveSummary = "Earth Low Orbit + Probe + Solar (10s)",
                RewardK = 48.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                IsPlaceholderHardware = true,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                LoanPartNames = new[] { "Probe", "Solar Array 2", "Solar Array 3" },
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_sat_imaging",
                ChainId = "rotating",
                Tier = 0,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Customer SmallSat: GeoEye-Lite",
                Description = "Deploy an Earth observation customer bus (Probe + Solar Panel + Nose Cone/Fairing — placeholder hardware spec, custom .bp support coming soon) in stable Earth Low Orbit for 10 seconds.",
                ObjectiveSummary = "Earth Low Orbit + Probe + Solar + Cone (10s)",
                RewardK = 58.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                IsPlaceholderHardware = true,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                RequiredPartNamesGroup3 = ConeOrFairingParts,
                LoanPartNames = new[] { "Probe", "Solar Array 2", "Solar Array 3", "Cone Small" },
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Cone Small" }
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_sat_nav",
                ChainId = "rotating",
                Tier = 1,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Customer ComSat: Nav Relay",
                Description = "Station a commercial navigation relay (Probe + Solar Panel — placeholder hardware spec) in stable high Earth orbit (apoapsis >= 350 km) for 10 seconds.",
                ObjectiveSummary = "Earth Orbit (Apo >= 350 km) + Probe + Solar (10s)",
                RewardK = 94.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                MinApoapsisBonusMeters = 350000.0,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                IsPlaceholderHardware = true,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                LoanPartNames = SolarArrayParts,
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_sat_lunar",
                ChainId = "rotating",
                Tier = 2,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Customer Lunar Telecom Orbiter",
                Description = "Deliver a lunar relay satellite (Probe + Solar Panel — placeholder hardware spec) into stable Moon orbit and hold station for 10 seconds.",
                ObjectiveSummary = "Moon Orbit + Probe + Solar (10s)",
                RewardK = 175.0,
                TargetBody = "Moon",
                RequireOrbit = true,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                IsPlaceholderHardware = true,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                LoanPartNames = SolarArrayParts,
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_sat_mars",
                ChainId = "rotating",
                Tier = 3,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Customer Mars Survey Relay",
                Description = "Place a commercial mapping orbiter (Probe + Solar Panel — placeholder hardware spec) into stable Mars orbit for 10 seconds.",
                ObjectiveSummary = "Mars Orbit + Probe + Solar (10s)",
                RewardK = 245.0,
                TargetBody = "Mars",
                RequireOrbit = true,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = false,
                IsPlaceholderHardware = true,
                RequiredPartNames = new[] { "Probe" },
                RequiredPartNamesGroup2 = SolarArrayParts,
                LoanPartNames = SolarArrayParts,
                PreviewBuilderPartIds = new[] { "Probe", "Solar Array 2", "Solar Array 3" }
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_tour_suborb",
                ChainId = "rotating",
                Tier = 0,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Space Tourism: Karman Hop",
                Description = "Carry paying tourists in a crewed capsule or seat above Earth's atmosphere (>= 62 km AGL) and land safely back on Earth.",
                ObjectiveSummary = "Crewed Earth >= 62 km AGL + Return",
                RewardK = 36.0,
                TargetBody = "Earth",
                RequireCrew = true,
                MinAglMeters = 62000.0,
                RequiresReturnToEarth = true
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_tour_leo",
                ChainId = "rotating",
                Tier = 0,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Space Tourism: Orbital Dawn",
                Description = "Launch a crewed spacecraft into stable Earth Low Orbit for 10 seconds to give passengers an orbital sunrise, then return safely to Earth.",
                ObjectiveSummary = "Crewed Earth Low Orbit (10s) + Return",
                RewardK = 68.0,
                TargetBody = "Earth",
                RequireCrew = true,
                RequireOrbit = true,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = true
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_tour_heo",
                ChainId = "rotating",
                Tier = 1,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Space Tourism: Apogee Excursion",
                Description = "Take tourists into an elliptical high Earth orbit (apoapsis >= 300 km) for 10 seconds for panoramic views of Earth, then return safely.",
                ObjectiveSummary = "Crewed Earth Orbit (Apo >= 300 km, 10s) + Return",
                RewardK = 110.0,
                TargetBody = "Earth",
                RequireCrew = true,
                RequireOrbit = true,
                MinApoapsisBonusMeters = 300000.0,
                HoldSeconds = 10.0,
                RequiresReturnToEarth = true
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_tour_moon",
                ChainId = "rotating",
                Tier = 2,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.TimedContract,
                Title = "Space Tourism: Lunar Flyby Loop",
                Description = "Fly paying passengers around the Moon (Moon Orbit or Flyby) and bring the crew capsule safely back to Earth.",
                ObjectiveSummary = "Crewed Moon Orbit or Flyby + Return",
                RewardK = 210.0,
                TargetBody = "Moon",
                RequireCrew = true,
                RequireOrbitOrFlyby = true,
                RequiresReturnToEarth = true
            });
            RegisterRotatingOffer(new MissionDef
            {
                ActiveOfferId = "rot_astro_survey",
                ChainId = "rotating",
                Tier = 2,
                Category = MissionCategory.Rotating,
                Kind = MissionKind.AstronautActivity,
                Title = "Astronaut Lunar Flag & Rock Survey",
                Description = "Land astronauts on the Moon, plant a new Flag OR collect a new Moon Rock on EVA, and return safely to Earth.",
                ObjectiveSummary = "New Moon Flag or Rock + Return",
                RewardK = 195.0,
                TargetBody = "Moon",
                RequireLanded = true,
                RequireNewFlagOrRock = true,
                RequiresReturnToEarth = true,
                LoanPartNames = AstronautFullParts,
                PreviewBuilderPartIds = AstronautFullParts
            });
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

        private static int GetIntSetting(string prefix, int fallback = 0)
        {
            var list = GetUpgradesList(false);
            if (list == null) return fallback;
            foreach (string s in list)
            {
                if (s != null && s.StartsWith(prefix, StringComparison.Ordinal))
                {
                    int val;
                    if (int.TryParse(s.Substring(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out val))
                        return val;
                }
            }
            return fallback;
        }

        private static void SetIntSetting(string prefix, int val)
        {
            var list = GetUpgradesList(true);
            if (list == null) return;
            list.RemoveAll(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
            list.Add(prefix + val.ToString(CultureInfo.InvariantCulture));
        }

        private static string GetAssignedOfferIdRaw(int slotIdx)
        {
            var list = GetUpgradesList(false);
            if (list == null) return null;
            string slotPrefix = RotOfferPrefix + slotIdx + ":";
            foreach (string s in list)
            {
                if (s != null && s.StartsWith(slotPrefix, StringComparison.Ordinal))
                    return s.Substring(slotPrefix.Length);
            }
            return null;
        }

        private static void SetAssignedOfferIdRaw(int slotIdx, string offerId)
        {
            var list = GetUpgradesList(true);
            if (list == null) return;
            string slotPrefix = RotOfferPrefix + slotIdx + ":";
            list.RemoveAll(s => s != null && s.StartsWith(slotPrefix, StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(offerId))
                list.Add(slotPrefix + offerId);
        }

        private static string GetLockedOfferIdRaw(string slotId)
        {
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(slotId)) return null;
            string prefix = LockedOfferPrefix + slotId + ":";
            foreach (string s in list)
            {
                if (s != null && s.StartsWith(prefix, StringComparison.Ordinal))
                    return s.Substring(prefix.Length);
            }
            return null;
        }

        private static void SetLockedOfferIdRaw(string slotId, string offerId)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(slotId)) return;
            string prefix = LockedOfferPrefix + slotId + ":";
            list.RemoveAll(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(offerId))
                list.Add(prefix + offerId);
        }

        private static bool IsLowFundsAntiSoftlock()
        {
            return CareerState.main != null && CareerState.main.state != null &&
                   CareerState.main.state.funds < LowFundsAntiSoftlockThresholdK;
        }

        private static bool IsAffordableEarthOffer(MissionDef offer)
        {
            if (offer == null) return false;
            return string.Equals(offer.TargetBody, "Earth", StringComparison.OrdinalIgnoreCase) && offer.Tier <= 0;
        }

        private static bool IsOfferEligible(MissionDef offer)
        {
            if (offer == null) return false;
            if (string.Equals(offer.TargetBody, "Earth", StringComparison.OrdinalIgnoreCase))
            {
                if (offer.Tier <= 0) return true;
                return IsCompleted("mis_alt_2") || IsCompleted("mis_orb_1") ||
                       ScienceSystem.IsFirstTimeRecovered("Earth|low_orbit") ||
                       GetCompletedRotatingCount() >= 1;
            }
            if (string.Equals(offer.TargetBody, "Moon", StringComparison.OrdinalIgnoreCase))
            {
                return IsCompleted("mis_orb_1") || IsCompleted("mis_alt_2") ||
                       ScienceSystem.IsFirstTimeRecovered("Moon|low_orbit") ||
                       ScienceSystem.IsFirstTimeRecovered("Moon|landed") ||
                       GetCompletedRotatingCount() >= 2;
            }
            if (string.Equals(offer.TargetBody, "Mars", StringComparison.OrdinalIgnoreCase))
            {
                return IsCompleted("mis_orb_2") ||
                       ScienceSystem.IsFirstTimeRecovered("Mars|low_orbit") ||
                       ScienceSystem.IsFirstTimeRecovered("Mars|landed") ||
                       ScienceSystem.IsFirstTimeRecovered("Moon|landed") ||
                       GetCompletedRotatingCount() >= 4;
            }
            return true;
        }

        private static MissionDef ResolveSlotWithOffer(MissionDef slotBase, string offerId)
        {
            if (slotBase == null) return null;
            MissionDef tpl;
            if (string.IsNullOrEmpty(offerId) || !rotatingByOfferId.TryGetValue(offerId, out tpl) || tpl == null)
                tpl = rotatingPool[Math.Abs(slotBase.RotatingSlotIndex) % rotatingPool.Count];

            return new MissionDef
            {
                Id = slotBase.Id,
                ChainId = slotBase.ChainId,
                Tier = tpl.Tier,
                PrerequisiteId = null,
                Category = MissionCategory.Rotating,
                Kind = tpl.Kind,
                Title = tpl.Title,
                Description = tpl.Description,
                ObjectiveSummary = tpl.ObjectiveSummary,
                RewardK = tpl.RewardK,
                TargetBody = tpl.TargetBody,
                AllowedBodies = tpl.AllowedBodies,
                RequiresReturnToEarth = tpl.RequiresReturnToEarth,
                IsPartTest = tpl.IsPartTest,
                RequiredPartNames = tpl.RequiredPartNames,
                RequiredPartNamesGroup2 = tpl.RequiredPartNamesGroup2,
                RequiredPartNamesGroup3 = tpl.RequiredPartNamesGroup3,
                LoanPartNames = tpl.LoanPartNames,
                PreviewBuilderPartIds = tpl.PreviewBuilderPartIds,
                MinSpeed = tpl.MinSpeed,
                AtmoReq = tpl.AtmoReq,
                MinAglMeters = tpl.MinAglMeters,
                MinApoapsisBonusMeters = tpl.MinApoapsisBonusMeters,
                RequireOrbit = tpl.RequireOrbit,
                RequireOrbitOrFlyby = tpl.RequireOrbitOrFlyby,
                RequireLanded = tpl.RequireLanded,
                TargetDriveMeters = tpl.TargetDriveMeters,
                LandmarkHints = tpl.LandmarkHints,
                LandmarkDisplayName = tpl.LandmarkDisplayName,
                FallbackLandmarkAngleDeg = tpl.FallbackLandmarkAngleDeg,
                RowIndex = slotBase.RowIndex,
                ColumnIndex = slotBase.ColumnIndex,
                RequireCrew = tpl.RequireCrew,
                RequireEva = tpl.RequireEva,
                RequireNewFlag = tpl.RequireNewFlag,
                RequireNewRock = tpl.RequireNewRock,
                RequireNewFlagOrRock = tpl.RequireNewFlagOrRock,
                HoldSeconds = tpl.HoldSeconds,
                IsRotatingSlot = true,
                RotatingSlotIndex = slotBase.RotatingSlotIndex,
                ActiveOfferId = tpl.ActiveOfferId,
                IsPlaceholderHardware = tpl.IsPlaceholderHardware
            };
        }

        private static string PickNextOfferId(int slotIdx, int seed, HashSet<string> usedOfferIds, bool requireAffordableEarth, string avoidOfferId)
        {
            var candidates = new List<MissionDef>();
            foreach (MissionDef o in rotatingPool)
            {
                if (requireAffordableEarth)
                {
                    if (IsAffordableEarthOffer(o)) candidates.Add(o);
                }
                else if (IsOfferEligible(o))
                {
                    candidates.Add(o);
                }
            }
            if (candidates.Count == 0)
                candidates.AddRange(rotatingPool);

            // Prefer offers not currently displayed in other slots and different from previous offer
            var preferred = new List<MissionDef>();
            foreach (MissionDef o in candidates)
            {
                if (usedOfferIds.Contains(o.ActiveOfferId)) continue;
                if (!string.IsNullOrEmpty(avoidOfferId) && string.Equals(o.ActiveOfferId, avoidOfferId, StringComparison.Ordinal)) continue;
                preferred.Add(o);
            }
            if (preferred.Count == 0)
            {
                foreach (MissionDef o in candidates)
                {
                    if (!usedOfferIds.Contains(o.ActiveOfferId))
                        preferred.Add(o);
                }
            }
            if (preferred.Count == 0)
                preferred = candidates;

            int idx = Math.Abs((seed * 31 + slotIdx * 17 + 7)) % preferred.Count;
            return preferred[idx].ActiveOfferId;
        }

        public static void EnsureRotatingOffers()
        {
            if (CareerState.main == null || CareerState.main.state == null || rotatingPool.Count == 0)
                return;

            var list = GetUpgradesList(false);
            if (list == null) return;

            int seed = GetIntSetting(RotSeedPrefix, 1);
            var assigned = new string[RotatingSlotCount];
            var used = new HashSet<string>(StringComparer.Ordinal);
            bool changed = false;

            for (int i = 0; i < RotatingSlotCount; i++)
            {
                string slotId = "mis_rot_slot_" + i;
                string offerId = IsActive(slotId) ? (GetLockedOfferIdRaw(slotId) ?? GetAssignedOfferIdRaw(i)) : GetAssignedOfferIdRaw(i);
                if (!string.IsNullOrEmpty(offerId) && rotatingByOfferId.ContainsKey(offerId))
                {
                    assigned[i] = offerId;
                    used.Add(offerId);
                }
            }

            for (int i = 0; i < RotatingSlotCount; i++)
            {
                if (string.IsNullOrEmpty(assigned[i]))
                {
                    string picked = PickNextOfferId(i, seed + i, used, false, null);
                    assigned[i] = picked;
                    used.Add(picked);
                    SetAssignedOfferIdRaw(i, picked);
                    changed = true;
                }
            }

            // Anti-softlock: if funds < $60k, ensure at least 2 slots hold affordable Earth contracts
            if (IsLowFundsAntiSoftlock())
            {
                int earthOkCount = 0;
                for (int i = 0; i < RotatingSlotCount; i++)
                {
                    MissionDef def;
                    if (!string.IsNullOrEmpty(assigned[i]) && rotatingByOfferId.TryGetValue(assigned[i], out def) && IsAffordableEarthOffer(def))
                        earthOkCount++;
                }

                for (int i = 0; i < RotatingSlotCount && earthOkCount < 2; i++)
                {
                    string slotId = "mis_rot_slot_" + i;
                    if (IsActive(slotId)) continue;
                    MissionDef curDef;
                    if (!string.IsNullOrEmpty(assigned[i]) && rotatingByOfferId.TryGetValue(assigned[i], out curDef) && IsAffordableEarthOffer(curDef))
                        continue;

                    string picked = PickNextOfferId(i, seed + i + 3, used, true, assigned[i]);
                    assigned[i] = picked;
                    used.Add(picked);
                    SetAssignedOfferIdRaw(i, picked);
                    earthOkCount++;
                    changed = true;
                }
            }

            if (changed)
                SetIntSetting(RotSeedPrefix, seed + 1);
        }

        private static void AdvanceSingleRotatingSlot(int slotIdx, string completedOfferId)
        {
            if (slotIdx < 0 || slotIdx >= RotatingSlotCount) return;
            int seed = GetIntSetting(RotSeedPrefix, 1) + 1;
            SetIntSetting(RotSeedPrefix, seed);

            var used = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < RotatingSlotCount; i++)
            {
                if (i == slotIdx) continue;
                string other = GetAssignedOfferIdRaw(i);
                if (!string.IsNullOrEmpty(other)) used.Add(other);
            }

            bool needEarth = IsLowFundsAntiSoftlock();
            string nextOffer = PickNextOfferId(slotIdx, seed, used, needEarth, completedOfferId);
            SetAssignedOfferIdRaw(slotIdx, nextOffer);
        }

        public static bool CycleRotatingOffers(out string message)
        {
            if (CareerState.main == null || CareerState.main.state == null)
            {
                message = "Career state not ready.";
                return false;
            }

            EnsureRotatingOffers();
            int seed = GetIntSetting(RotSeedPrefix, 1) + 3;
            SetIntSetting(RotSeedPrefix, seed);

            var used = new HashSet<string>(StringComparer.Ordinal);
            var previous = new string[RotatingSlotCount];
            int inactiveCount = 0;

            for (int i = 0; i < RotatingSlotCount; i++)
            {
                string slotId = "mis_rot_slot_" + i;
                previous[i] = GetAssignedOfferIdRaw(i);
                if (IsActive(slotId))
                {
                    string locked = GetLockedOfferIdRaw(slotId) ?? previous[i];
                    if (!string.IsNullOrEmpty(locked)) used.Add(locked);
                }
                else
                {
                    inactiveCount++;
                }
            }

            if (inactiveCount == 0)
            {
                message = "All 3 rotating slots are currently active — finish or cancel one to cycle new offers.";
                return false;
            }

            bool lowFunds = IsLowFundsAntiSoftlock();
            int earthGuaranteed = 0;
            for (int i = 0; i < RotatingSlotCount; i++)
            {
                string slotId = "mis_rot_slot_" + i;
                if (!IsActive(slotId)) continue;
                string locked = GetLockedOfferIdRaw(slotId) ?? previous[i];
                MissionDef d;
                if (!string.IsNullOrEmpty(locked) && rotatingByOfferId.TryGetValue(locked, out d) && IsAffordableEarthOffer(d))
                    earthGuaranteed++;
            }

            int cycled = 0;
            for (int i = 0; i < RotatingSlotCount; i++)
            {
                string slotId = "mis_rot_slot_" + i;
                if (IsActive(slotId)) continue;

                bool forceEarth = lowFunds && earthGuaranteed < 2;
                string nextOffer = PickNextOfferId(i, seed + i * 5, used, forceEarth, previous[i]);
                used.Add(nextOffer);
                SetAssignedOfferIdRaw(i, nextOffer);
                MissionDef nd;
                if (rotatingByOfferId.TryGetValue(nextOffer, out nd) && IsAffordableEarthOffer(nd))
                    earthGuaranteed++;
                cycled++;
            }

            SaveHubPersistentSafe();
            message = string.Format("Cycled {0} rotating commercial contract{1}.", cycled, cycled == 1 ? "" : "s");
            CareerLog.Info(message);
            return true;
        }

        public static MissionDef GetById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string baseId = id;
            string explicitOfferId = null;
            int pipeIdx = id.IndexOf('|');
            if (pipeIdx > 0)
            {
                baseId = id.Substring(0, pipeIdx);
                explicitOfferId = id.Substring(pipeIdx + 1);
            }

            MissionDef def;
            if (!byId.TryGetValue(baseId, out def) || def == null)
                return null;

            if (!def.IsRotatingSlot)
                return def;

            if (CareerState.main != null && CareerState.main.state != null)
                EnsureRotatingOffers();

            string offerId = explicitOfferId;
            if (string.IsNullOrEmpty(offerId) && IsActive(def.Id))
                offerId = GetLockedOfferIdRaw(def.Id);
            if (string.IsNullOrEmpty(offerId))
                offerId = GetAssignedOfferIdRaw(def.RotatingSlotIndex);

            return ResolveSlotWithOffer(def, offerId);
        }

        public static string GetDisplayTitleByIdOrToken(string idOrToken)
        {
            if (string.IsNullOrEmpty(idOrToken)) return "";
            int pipeIdx = idOrToken.IndexOf('|');
            if (pipeIdx > 0)
            {
                string offerId = idOrToken.Substring(pipeIdx + 1);
                MissionDef tpl;
                if (rotatingByOfferId.TryGetValue(offerId, out tpl) && tpl != null)
                    return tpl.Title;
            }
            MissionDef def = GetById(idOrToken);
            return def != null ? def.Title : idOrToken;
        }

        private static string GetReturnTokenPayloadForDef(MissionDef def)
        {
            if (def == null) return "";
            if (def.IsRotatingSlot && !string.IsNullOrEmpty(def.ActiveOfferId))
                return def.Id + "|" + def.ActiveOfferId;
            return def.Id;
        }

        public static bool IsCompleted(string missionId)
        {
            if (string.IsNullOrEmpty(missionId)) return false;
            MissionDef raw;
            if (byId.TryGetValue(missionId, out raw) && raw != null && raw.IsRotatingSlot)
                return false;
            var list = GetUpgradesList(false);
            return list != null && list.Contains(DonePrefix + missionId);
        }

        public static bool IsActive(string missionId)
        {
            var list = GetUpgradesList(false);
            return list != null && !string.IsNullOrEmpty(missionId) && list.Contains(ActivePrefix + missionId);
        }

        public static bool ArePrerequisitesMet(MissionDef def)
        {
            if (def == null) return false;
            return string.IsNullOrEmpty(def.PrerequisiteId) || IsCompleted(def.PrerequisiteId);
        }

        public static List<MissionDef> GetActiveMissions()
        {
            var result = new List<MissionDef>();
            var list = GetUpgradesList(false);
            if (list == null) return result;
            foreach (MissionDef m in allMissions)
            {
                if (list.Contains(ActivePrefix + m.Id) && (m.IsRotatingSlot || !list.Contains(DonePrefix + m.Id)))
                {
                    MissionDef resolved = GetById(m.Id);
                    if (resolved != null) result.Add(resolved);
                }
            }
            return result;
        }

        public static int GetActiveCount() => GetActiveMissions().Count;

        public static int GetStoryMissionCount()
        {
            int cnt = 0;
            foreach (MissionDef m in allMissions)
                if (!m.IsRotatingSlot) cnt++;
            return cnt;
        }

        public static int GetCompletedCount()
        {
            var list = GetUpgradesList(false);
            if (list == null) return 0;
            int cnt = 0;
            foreach (MissionDef m in allMissions)
                if (!m.IsRotatingSlot && list.Contains(DonePrefix + m.Id)) cnt++;
            return cnt;
        }

        public static int GetCompletedRotatingCount()
        {
            return GetIntSetting(RotDonePrefix, 0);
        }

        public static double GetProgressMeters(string missionId)
        {
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(missionId)) return 0.0;
            string prefix = ProgPrefix + missionId + ":";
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

        private static void SetProgressMeters(string missionId, double meters)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(missionId)) return;
            string prefix = ProgPrefix + missionId + ":";
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(prefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            if (meters > 0.0)
                list.Add(prefix + Math.Round(meters, 1).ToString("0.#", CultureInfo.InvariantCulture));
        }

        private static void RecordBaselineCounts(string missionId, string bodyName)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(missionId)) return;
            string prefix = BasePrefix + missionId + ":";
            list.RemoveAll(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
            int flags = ScienceSystem.GetBodyFlagCount(bodyName);
            int rocks = ScienceSystem.GetBodyRockCount(bodyName);
            list.Add(string.Format(CultureInfo.InvariantCulture, "{0}{1}:{2}", prefix, flags, rocks));
        }

        private static void ClearBaselineCounts(string missionId)
        {
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(missionId)) return;
            string prefix = BasePrefix + missionId + ":";
            list.RemoveAll(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
        }

        private static void GetBaselineCounts(string missionId, out int baseFlags, out int baseRocks)
        {
            baseFlags = 0;
            baseRocks = 0;
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(missionId)) return;
            string prefix = BasePrefix + missionId + ":";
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

        public static double GetHoldSecondsElapsed(string keyOrId)
        {
            if (string.IsNullOrEmpty(keyOrId)) return 0.0;
            double val;
            return activeHoldTimers.TryGetValue(keyOrId, out val) ? val : 0.0;
        }

        public static bool AcceptMission(string missionId, out string message)
        {
            MissionDef def = GetById(missionId);
            if (def == null)
            {
                message = "Unknown mission.";
                return false;
            }
            if (IsCompleted(missionId))
            {
                message = "Mission already completed.";
                return false;
            }
            if (IsActive(missionId))
            {
                message = "Mission is already active.";
                return false;
            }
            if (!ArePrerequisitesMet(def))
            {
                MissionDef prereq = GetById(def.PrerequisiteId);
                message = "Complete Tier " + (prereq != null ? prereq.Tier : def.Tier - 1) +
                          " (" + (prereq != null ? prereq.Title : def.PrerequisiteId) + ") first.";
                return false;
            }
            if (GetActiveCount() >= MaxActiveMissions)
            {
                message = string.Format("Active mission limit reached ({0}/{1}). Complete or cancel one first.", MaxActiveMissions, MaxActiveMissions);
                return false;
            }

            var list = GetUpgradesList(true);
            if (list == null)
            {
                message = "Career state not ready.";
                return false;
            }

            list.Add(ActivePrefix + def.Id);
            if (def.IsRotatingSlot && !string.IsNullOrEmpty(def.ActiveOfferId))
                SetLockedOfferIdRaw(def.Id, def.ActiveOfferId);
            if (def.RequireNewFlag || def.RequireNewRock || def.RequireNewFlagOrRock)
                RecordBaselineCounts(def.Id, def.TargetBody);

            notifiedReadyTestKeys.RemoveWhere(k => k.EndsWith("|" + def.Id, StringComparison.Ordinal));
            SaveHubPersistentSafe();

            message = "Accepted: " + def.Title + " (+" + CareerEconomy.FormatFunds(def.RewardK) + ")";
            if (def.LoanPartNames != null && def.LoanPartNames.Length > 0)
                message += " — Loaned test parts unlocked in Build!";
            CareerLog.Info(message);
            return true;
        }

        public static bool CancelMission(string missionId, out string message)
        {
            MissionDef def = GetById(missionId);
            if (!IsActive(missionId))
            {
                message = "Mission is not active.";
                return false;
            }

            var list = GetUpgradesList(false);
            if (list != null)
            {
                list.RemoveAll(s => s == ActivePrefix + missionId ||
                                    (s != null && s.StartsWith(ProgPrefix + missionId + ":", StringComparison.Ordinal)) ||
                                    (s != null && s.StartsWith(BasePrefix + missionId + ":", StringComparison.Ordinal)) ||
                                    (s != null && s.StartsWith(LockedOfferPrefix + missionId + ":", StringComparison.Ordinal)));
            }
            pendingProgressSaveBuffer.Remove(missionId);
            notifiedReadyTestKeys.RemoveWhere(k => k.EndsWith("|" + missionId, StringComparison.Ordinal));
            ClearHoldTimersForMission(missionId);
            PodLedger.ClearEvaPendingReturnTokensFor("mis", GetReturnTokenPayloadForDef(def));
            SaveHubPersistentSafe();

            message = "Cancelled mission: " + (def != null ? def.Title : missionId);
            CareerLog.Info(message);
            return true;
        }

        private static void ClearHoldTimersForMission(string missionId)
        {
            if (string.IsNullOrEmpty(missionId)) return;
            var toRemove = new List<string>();
            string suffix = "|" + missionId;
            foreach (string k in activeHoldTimers.Keys)
                if (k.EndsWith(suffix, StringComparison.Ordinal)) toRemove.Add(k);
            foreach (string k in toRemove) activeHoldTimers.Remove(k);
        }

        private static void SaveHubPersistentSafe()
        {
            CareerSafe.SaveCareerPersistentState("MissionHubChange", recordSnapshot: true, markHubOrBuildAuthoritative: true);
        }

        /// <summary>
        /// Returns true if a part name is temporarily loaned by an active mission (Part Test, Rover, Astronaut Ops, or Rotating).
        /// </summary>
        public static bool IsPartTemporarilyLoaned(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            if (!CareerSafe.IsCareerActive()) return false;

            foreach (MissionDef def in GetActiveMissions())
            {
                if (def.LoanPartNames == null || def.LoanPartNames.Length == 0) continue;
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

        private static bool RocketMatchesBody(string bodyName, MissionDef def)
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

        private static bool RocketMeetsHardwareGroups(Rocket rocket, MissionDef def, out string missingLabel)
        {
            missingLabel = "";
            if (!RocketHasAnyPart(rocket, def.RequiredPartNames))
            {
                missingLabel = "Mount " + string.Join(" / ", def.RequiredPartNames);
                return false;
            }
            if (!RocketHasAnyPart(rocket, def.RequiredPartNamesGroup2))
            {
                missingLabel = "Mount Solar Panel";
                return false;
            }
            if (!RocketHasAnyPart(rocket, def.RequiredPartNamesGroup3))
            {
                missingLabel = "Mount Nose Cone / Fairing";
                return false;
            }
            return true;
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

        private static bool CheckAtmoRequirement(Planet planet, Location loc, double agl, double speed, MissionAtmoRequirement req)
        {
            if (req == MissionAtmoRequirement.None) return true;
            if (planet == null || loc == null || !planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(loc.position))
                return false;
            if (ScienceSystem.IsGrounded(agl, speed)) return false;

            double minAgl = ScienceSystem.GetMinAtmoAltitude(planet);
            if (agl < minAgl) return false;
            if (req == MissionAtmoRequirement.AnyAtmo) return true;

            double upperSplit = ScienceSystem.GetUpperAtmoAltitude(planet);
            return req == MissionAtmoRequirement.Upper ? agl >= upperSplit : agl < upperSplit;
        }

        public static bool TryResolvePlanetLandmark(Planet planet, MissionDef def, out string resolvedName, out double angleDeg, out double toleranceDeg)
        {
            resolvedName = def != null && !string.IsNullOrEmpty(def.LandmarkDisplayName) ? def.LandmarkDisplayName : "Target Zone";
            angleDeg = def != null ? def.FallbackLandmarkAngleDeg : 0.0;
            toleranceDeg = 8.0;

            if (planet == null || def == null) return false;

            var discoveredNames = new List<string>();
            bool foundMatch = false;

            try
            {
                var candidates = new List<object>();

                foreach (Component comp in planet.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    string tn = comp.GetType().Name;
                    if (tn.IndexOf("Landmark", StringComparison.OrdinalIgnoreCase) >= 0)
                        candidates.Add(comp);
                }

                object lmSeq = planet.GetType().GetField("landmarks", AnyFlags)?.GetValue(planet)
                            ?? planet.GetType().GetProperty("landmarks", AnyFlags)?.GetValue(planet, null);
                if (lmSeq is IEnumerable seq1)
                {
                    foreach (object item in seq1)
                        if (item != null && !candidates.Contains(item)) candidates.Add(item);
                }

                if (planet.data != null)
                {
                    object dataSeq = planet.data.GetType().GetField("landmarks", AnyFlags)?.GetValue(planet.data)
                                  ?? planet.data.GetType().GetProperty("landmarks", AnyFlags)?.GetValue(planet.data, null);
                    if (dataSeq is IEnumerable seq2)
                    {
                        foreach (object item in seq2)
                            if (item != null && !candidates.Contains(item)) candidates.Add(item);
                    }
                }

                foreach (object item in candidates)
                {
                    string lmName = ExtractLandmarkName(item);
                    if (!string.IsNullOrEmpty(lmName) && !discoveredNames.Contains(lmName))
                        discoveredNames.Add(lmName);

                    if (foundMatch || string.IsNullOrEmpty(lmName) || def.LandmarkHints == null)
                        continue;

                    foreach (string hint in def.LandmarkHints)
                    {
                        if (!string.IsNullOrEmpty(hint) && lmName.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            double lmAngle, lmTol;
                            if (TryExtractLandmarkAngle(item, out lmAngle, out lmTol))
                            {
                                resolvedName = lmName;
                                angleDeg = lmAngle;
                                toleranceDeg = lmTol;
                                foundMatch = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("Landmark reflection warning on " + planet.codeName + ": " + e.Message);
            }

            if (discoveredNames.Count > 0 && !string.IsNullOrEmpty(planet.codeName) && loggedLandmarksForPlanet.Add(planet.codeName))
                CareerLog.Info("Landmarks on " + planet.codeName + ": " + string.Join(", ", discoveredNames.ToArray()));

            return foundMatch;
        }

        private static string ExtractLandmarkName(object obj)
        {
            if (obj == null) return null;
            string s = TryGetStringMember(obj, "DisplayName")
                    ?? TryGetStringMember(obj, "displayName")
                    ?? TryGetStringMember(obj, "name")
                    ?? TryGetStringMember(obj, "title");
            if (!string.IsNullOrEmpty(s)) return s;

            object dataObj = obj.GetType().GetField("data", AnyFlags)?.GetValue(obj)
                          ?? obj.GetType().GetProperty("data", AnyFlags)?.GetValue(obj, null);
            if (dataObj != null)
            {
                return TryGetStringMember(dataObj, "DisplayName")
                    ?? TryGetStringMember(dataObj, "displayName")
                    ?? TryGetStringMember(dataObj, "name")
                    ?? TryGetStringMember(dataObj, "title");
            }
            return null;
        }

        private static string TryGetStringMember(object obj, string name)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, AnyFlags);
            object val = f != null ? f.GetValue(obj) : t.GetProperty(name, AnyFlags)?.GetValue(obj, null);
            if (val == null) return null;
            if (val is string str) return str;
            string txt = val.ToString();
            return !string.IsNullOrEmpty(txt) && txt != val.GetType().FullName ? txt : null;
        }

        private static bool TryExtractLandmarkAngle(object obj, out double angleDeg, out double toleranceDeg)
        {
            angleDeg = 0;
            toleranceDeg = 8.0;
            if (obj == null) return false;

            if (obj is Component comp && comp.transform != null)
            {
                Vector3 lp = comp.transform.localPosition;
                if (lp.sqrMagnitude > 0.01f)
                {
                    angleDeg = Math.Atan2(lp.y, lp.x) * (180.0 / Math.PI);
                    return true;
                }
            }

            object target = obj.GetType().GetField("data", AnyFlags)?.GetValue(obj)
                         ?? obj.GetType().GetProperty("data", AnyFlags)?.GetValue(obj, null)
                         ?? obj;

            double startA, endA;
            if (TryGetNumericMember(target, "startAngle", out startA) &&
                TryGetNumericMember(target, "endAngle", out endA))
            {
                angleDeg = (startA + endA) * 0.5;
                double span = Math.Abs(endA - startA);
                if (span > 1.0)
                    toleranceDeg = Math.Max(6.0, Math.Min(16.0, span * 0.65));
                return true;
            }

            double center;
            if (TryGetNumericMember(target, "Center", out center) ||
                TryGetNumericMember(target, "center", out center) ||
                TryGetNumericMember(target, "angle", out center))
            {
                angleDeg = center;
                return true;
            }

            return false;
        }

        private static bool TryGetNumericMember(object obj, string name, out double value)
        {
            value = 0;
            if (obj == null) return false;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, AnyFlags);
            object raw = f != null ? f.GetValue(obj) : t.GetProperty(name, AnyFlags)?.GetValue(obj, null);
            if (raw == null) return false;
            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        private static double NormalizeSignedAngleDeg(double deg)
        {
            double a = ((deg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            return a;
        }

        private static bool CheckFlagAndRockProgress(MissionDef def, string body, out string statusText)
        {
            statusText = "";
            int baseFlags, baseRocks;
            GetBaselineCounts(def.Id, out baseFlags, out baseRocks);
            int curFlags = ScienceSystem.GetBodyFlagCount(body);
            int curRocks = ScienceSystem.GetBodyRockCount(body);
            bool newFlag = curFlags > baseFlags;
            bool newRock = curRocks > baseRocks;

            if (def.RequireNewFlagOrRock)
            {
                if (newFlag || newRock)
                {
                    statusText = "Survey done! Return to Earth";
                    return true;
                }
                statusText = "EVA on " + body + ": Plant Flag or Collect Rock";
                return false;
            }

            if (def.RequireNewFlag && def.RequireNewRock)
            {
                if (newFlag && newRock)
                {
                    statusText = "Flag & Rock complete! Return to Earth";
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
                    statusText = "Rock collected! Return to Earth";
                    return true;
                }
                statusText = "EVA on " + body + ": Collect a Surface Rock";
                return false;
            }
            return true;
        }

        public static bool IsEvaConditionSatisfied(Astronaut_EVA eva, MissionDef def, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, out string statusLine)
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
                statusLine = "Go to " + def.TargetBody;
                return false;
            }

            if (def.Kind != MissionKind.AstronautActivity)
            {
                statusLine = "Board vessel for " + def.Title;
                return false;
            }

            if (def.RequireOrbit && !inOrbit)
            {
                statusLine = "Enter " + def.TargetBody + " Orbit for EVA";
                return false;
            }

            if (def.RequireNewFlag || def.RequireNewRock || def.RequireNewFlagOrRock)
            {
                if (def.RequireLanded && !settledLanded && agl > 30.0)
                {
                    statusLine = "Land on " + def.TargetBody + " on EVA";
                    return false;
                }
                return CheckFlagAndRockProgress(def, body, out statusLine);
            }

            if (def.RequireEva)
            {
                statusLine = def.RequiresReturnToEarth ? "EVA complete! Board & return" : "EVA complete!";
                return true;
            }

            return false;
        }

        public static bool IsConditionSatisfied(Rocket rocket, MissionDef def, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, out string statusLine)
        {
            statusLine = "";
            if (rocket == null || def == null || loc == null || loc.planet == null) return false;

            Planet planet = loc.planet;
            string body = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;

            if (!RocketMatchesBody(body, def))
            {
                statusLine = "Go to " + def.TargetBody;
                return false;
            }

            if (def.RequireCrew && !ScienceSystem.IsCrewedRocket(rocket))
            {
                statusLine = "Requires Astronaut / Crew onboard";
                return false;
            }

            string hwMissing;
            if (!RocketMeetsHardwareGroups(rocket, def, out hwMissing))
            {
                statusLine = hwMissing;
                return false;
            }

            switch (def.Kind)
            {
                case MissionKind.SpeedReturn:
                {
                    bool atmoOk = CheckAtmoRequirement(planet, loc, agl, speed, def.AtmoReq);
                    bool spdOk = speed >= def.MinSpeed;
                    if (atmoOk && spdOk)
                    {
                        statusLine = "Speed reached! Return to Earth";
                        return true;
                    }
                    string zone = def.AtmoReq == MissionAtmoRequirement.Upper ? "Upper Atmo"
                                : (def.AtmoReq == MissionAtmoRequirement.Lower ? "Lower Atmo" : "Atmosphere");
                    statusLine = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0}/{2:0} m/s",
                        atmoOk ? zone : ("Enter " + zone), speed, def.MinSpeed);
                    return false;
                }

                case MissionKind.PartTest:
                {
                    if (def.RequireLanded)
                    {
                        if (ScienceSystem.IsGrounded(agl, speed))
                        {
                            statusLine = "Ready! Click Run Test";
                            return true;
                        }
                        statusLine = "Land on " + def.TargetBody;
                        return false;
                    }
                    if (def.RequireOrbit)
                    {
                        if (inOrbit)
                        {
                            statusLine = "In Orbit! Click Run Test";
                            return true;
                        }
                        statusLine = "Achieve " + def.TargetBody + " Orbit";
                        return false;
                    }
                    if (def.AtmoReq != MissionAtmoRequirement.None)
                    {
                        bool atmoOk = CheckAtmoRequirement(planet, loc, agl, speed, def.AtmoReq);
                        bool spdOk = def.MinSpeed <= 0 || speed >= def.MinSpeed;
                        if (atmoOk && spdOk)
                        {
                            statusLine = "Test Ready! Click Run Test";
                            return true;
                        }
                        if (!atmoOk)
                            statusLine = def.AtmoReq == MissionAtmoRequirement.Upper ? "Enter Upper Atmosphere" : "Enter Lower Atmosphere (>= 5 km)";
                        else
                            statusLine = string.Format(CultureInfo.InvariantCulture, "Speed {0:0}/{1:0} m/s", speed, def.MinSpeed);
                        return false;
                    }
                    if (def.MinAglMeters > 0)
                    {
                        if (agl >= def.MinAglMeters && (!planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(loc.position)))
                        {
                            statusLine = "In Space! Click Run Test";
                            return true;
                        }
                        statusLine = string.Format(CultureInfo.InvariantCulture, "Alt {0:0.#}/{1:0.#} km", agl / 1000.0, def.MinAglMeters / 1000.0);
                        return false;
                    }
                    return false;
                }

                case MissionKind.AltitudeOrOrbit:
                case MissionKind.TimedContract:
                {
                    if (def.RequireOrbitOrFlyby)
                    {
                        string b, bd, sitKey, sl;
                        ScienceSystem.DetectLocationSituation(loc, out b, out bd, out sitKey, out sl);
                        if (inOrbit || sitKey == "flyby")
                        {
                            statusLine = def.RequiresReturnToEarth ? "Flyby/Orbit done! Return to Earth" : "Orbit/Flyby achieved!";
                            return true;
                        }
                        statusLine = "Enter " + def.TargetBody + " Orbit or Flyby";
                        return false;
                    }
                    if (def.RequireOrbit)
                    {
                        if (!inOrbit)
                        {
                            statusLine = "Enter stable " + def.TargetBody + " orbit";
                            return false;
                        }
                        string b, bd, sitKey, sl;
                        ScienceSystem.DetectLocationSituation(loc, out b, out bd, out sitKey, out sl);
                        if (def.MinApoapsisBonusMeters <= 0 &&
                            def.ObjectiveSummary != null &&
                            def.ObjectiveSummary.IndexOf("Low Orbit", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            sitKey != "low_orbit")
                        {
                            statusLine = "Enter " + def.TargetBody + " Low Orbit";
                            return false;
                        }
                        if (def.MinApoapsisBonusMeters > 0)
                        {
                            bool ok;
                            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
                            double reqApo = planet.Radius + def.MinApoapsisBonusMeters;
                            if (!ok || orbit == null || orbit.apoapsis < reqApo)
                            {
                                double curApoKm = ok && orbit != null ? (orbit.apoapsis - planet.Radius) / 1000.0 : 0.0;
                                statusLine = string.Format(CultureInfo.InvariantCulture, "Apoapsis {0:0}/{1:0} km", curApoKm, def.MinApoapsisBonusMeters / 1000.0);
                                return false;
                            }
                        }
                        statusLine = def.HoldSeconds > 0 ? "Holding station..." : "Orbit achieved!";
                        return true;
                    }
                    if (def.MinAglMeters > 0)
                    {
                        if (agl >= def.MinAglMeters)
                        {
                            statusLine = "Altitude reached!";
                            return true;
                        }
                        statusLine = string.Format(CultureInfo.InvariantCulture, "Alt {0:0.#}/{1:0.#} km", agl / 1000.0, def.MinAglMeters / 1000.0);
                        return false;
                    }
                    return false;
                }

                case MissionKind.RoverDrive:
                {
                    int wheels = CountRoverWheels(rocket);
                    if (wheels < 2)
                    {
                        statusLine = "Needs >= 2 Rover Wheels";
                        return false;
                    }
                    double done = GetProgressMeters(def.Id);
                    if (done >= def.TargetDriveMeters)
                    {
                        statusLine = "Drive Complete!";
                        return true;
                    }
                    statusLine = string.Format(CultureInfo.InvariantCulture, "Driven {0:0}/{1:0} m", done, def.TargetDriveMeters);
                    return false;
                }

                case MissionKind.LandmarkLanding:
                {
                    string lmName;
                    double targetAngleDeg, tolDeg;
                    TryResolvePlanetLandmark(planet, def, out lmName, out targetAngleDeg, out tolDeg);

                    double curAngleDeg = Math.Atan2(loc.position.y, loc.position.x) * (180.0 / Math.PI);
                    double diff = NormalizeSignedAngleDeg(targetAngleDeg - curAngleDeg);
                    double absDiff = Math.Abs(diff);

                    if (settledLanded && absDiff <= tolDeg)
                    {
                        statusLine = "Landed at " + lmName + "!";
                        return true;
                    }

                    if (absDiff <= tolDeg)
                        statusLine = "Over " + lmName + " — Land safely!";
                    else
                        statusLine = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.#}° {2}",
                            lmName, absDiff, diff > 0 ? "CCW" : "CW");
                    return false;
                }

                case MissionKind.SampleOrSurveyReturn:
                {
                    if (def.RequireLanded)
                    {
                        if (settledLanded)
                        {
                            statusLine = "Sample collected! Return to Earth";
                            return true;
                        }
                        statusLine = "Land on " + (def.AllowedBodies != null ? string.Join("/", def.AllowedBodies) : def.TargetBody);
                        return false;
                    }
                    if (def.RequireOrbit)
                    {
                        if (inOrbit)
                        {
                            statusLine = "Telemetry recorded! Return to Earth";
                            return true;
                        }
                        statusLine = "Orbit " + (def.AllowedBodies != null ? string.Join("/", def.AllowedBodies) : def.TargetBody);
                        return false;
                    }
                    return false;
                }

                case MissionKind.AstronautActivity:
                {
                    if (def.RequireNewFlag || def.RequireNewRock || def.RequireNewFlagOrRock)
                    {
                        if (!ScienceSystem.IsCrewedRocket(rocket))
                        {
                            statusLine = "Step outside on EVA with an Astronaut";
                            return false;
                        }
                        return CheckFlagAndRockProgress(def, body, out statusLine);
                    }
                    if (def.RequireEva)
                    {
                        statusLine = "Exit pod on EVA in " + def.TargetBody + " Orbit";
                        return false;
                    }
                    return false;
                }
            }
            return false;
        }

        public static void TickEva(Astronaut_EVA eva, string body, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, float dt)
        {
            if (eva == null || loc == null || loc.planet == null || string.IsNullOrEmpty(body)) return;
            var activeMissions = GetActiveMissions();
            if (activeMissions.Count == 0) return;

            foreach (MissionDef def in activeMissions)
            {
                if (def.Kind != MissionKind.AstronautActivity) continue;
                string tokenPayload = GetReturnTokenPayloadForDef(def);
                if (def.RequiresReturnToEarth && PodLedger.HasEvaPendingReturnToken("mis", tokenPayload))
                    continue;

                string st;
                if (!IsEvaConditionSatisfied(eva, def, loc, agl, speed, inOrbit, settledLanded, out st))
                    continue;

                if (def.RequiresReturnToEarth)
                {
                    PodLedger.AddEvaPendingReturnToken(body, "mis", tokenPayload);
                    if (MsgDrawer.main != null)
                    {
                        CareerAudio.PlaySuccess();
                        MsgDrawer.main.Log("EVA Objective Complete: " + def.Title + " — Board crew pod & return to Earth!");
                    }
                }
                else
                {
                    CompleteMissionAndPay(def, null, notify: true);
                }
            }
        }

        public static void TickRocket(Rocket rocket, List<Part> pods, string body, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, bool isActive, float dt)
        {
            if (rocket == null || pods == null || pods.Count == 0 || loc == null || loc.planet == null) return;
            var activeMissions = GetActiveMissions();
            if (activeMissions.Count == 0) return;

            bool isEarth = string.Equals(body, "Earth", StringComparison.OrdinalIgnoreCase);

            foreach (MissionDef def in activeMissions)
            {
                string tokenPayload = GetReturnTokenPayloadForDef(def);
                string token = "mis:" + tokenPayload;

                if (def.RequiresReturnToEarth && PodLedger.RocketHasToken(rocket, token))
                {
                    if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
                        CompleteMissionAndPay(def, rocket, isActive);
                    continue;
                }

                if (def.Kind == MissionKind.RoverDrive && RocketMatchesBody(body, def))
                {
                    UpdateRoverOdometer(rocket, def, loc, agl, speed);
                }

                string statusLine;
                bool ok = IsConditionSatisfied(rocket, def, loc, agl, speed, inOrbit, settledLanded, out statusLine);
                string timerKey = rocket.GetInstanceID() + "|" + def.Id;
                if (!ok)
                {
                    if (def.HoldSeconds > 0) activeHoldTimers[timerKey] = 0.0;
                    continue;
                }

                if (def.IsPartTest)
                {
                    string rKey = rocket.GetInstanceID() + "|" + def.Id;
                    if (isActive && notifiedReadyTestKeys.Add(rKey) && MsgDrawer.main != null)
                    {
                        CareerAudio.PlaySuccess();
                        MsgDrawer.main.Log("Part Test Ready (" + def.Title + ")! Click 'Run Test' in Career HUD.");
                    }
                    continue;
                }

                if (def.HoldSeconds > 0)
                {
                    double prev = 0.0;
                    activeHoldTimers.TryGetValue(timerKey, out prev);
                    double next = prev + Math.Max(0.1, dt);
                    activeHoldTimers[timerKey] = next;

                    if (prev <= 0.05 && isActive && MsgDrawer.main != null)
                        MsgDrawer.main.Log(string.Format("Holding {0} ({1:0}s)...", def.Title, def.HoldSeconds));

                    if (next + 0.01 < def.HoldSeconds)
                        continue;
                }

                activeHoldTimers.Remove(timerKey);

                if (def.RequiresReturnToEarth)
                {
                    if (!PodLedger.RocketHasToken(rocket, token))
                    {
                        PodLedger.GrantTokenToPodsPublic(pods, token);
                        if (isActive && MsgDrawer.main != null)
                        {
                            CareerAudio.PlaySuccess();
                            MsgDrawer.main.Log("Mission Objective Complete: " + def.Title + " — Return safely to Earth!");
                        }
                    }

                    if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
                    {
                        CompleteMissionAndPay(def, rocket, isActive);
                    }
                }
                else
                {
                    CompleteMissionAndPay(def, rocket, isActive);
                }
            }

            if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
            {
                AwardReturnedMissionTokens(rocket, isActive);
            }
        }

        private static void UpdateRoverOdometer(Rocket rocket, MissionDef def, Location loc, double agl, double speed)
        {
            if (CountRoverWheels(rocket) < 2) return;
            if (agl > 12.0 || speed > 45.0) return;

            string key = rocket.GetInstanceID() + "|" + def.Id;
            Double2 curPos = loc.position;
            Double2 prevPos;
            if (!lastRoverPosByRocketAndMission.TryGetValue(key, out prevPos))
            {
                lastRoverPosByRocketAndMission[key] = curPos;
                return;
            }

            double stepDist = (curPos - prevPos).magnitude;
            lastRoverPosByRocketAndMission[key] = curPos;

            if (stepDist < 0.35 || stepDist > 120.0) return;

            double curStored = GetProgressMeters(def.Id);
            double buffered;
            pendingProgressSaveBuffer.TryGetValue(def.Id, out buffered);
            double nextTotal = Math.Min(def.TargetDriveMeters, Math.Max(curStored, buffered) + stepDist);
            pendingProgressSaveBuffer[def.Id] = nextTotal;

            if (nextTotal >= def.TargetDriveMeters || nextTotal - curStored >= 15.0)
            {
                SetProgressMeters(def.Id, nextTotal);
            }
        }

        public static bool TryGetReadyPartTest(Rocket rocket, out MissionDef readyMission)
        {
            readyMission = null;
            if (rocket == null || !ScienceSystem.HasValidControl(rocket) || rocket.location == null) return false;
            Location loc = rocket.location.Value;
            if (loc == null || loc.planet == null) return false;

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

            foreach (MissionDef def in GetActiveMissions())
            {
                if (!def.IsPartTest) continue;
                string dummy;
                if (IsConditionSatisfied(rocket, def, loc, agl, speed, inOrbit, settled, out dummy))
                {
                    readyMission = def;
                    return true;
                }
            }
            return false;
        }

        public static bool TryRunActivePartTest(Rocket rocket, out string message)
        {
            MissionDef ready;
            if (!TryGetReadyPartTest(rocket, out ready) || ready == null)
            {
                message = "No active part test ready on this vessel.";
                return false;
            }

            CompleteMissionAndPay(ready, rocket, notify: false);
            message = string.Format("Part Test Complete: {0} (+{1})", ready.Title, CareerEconomy.FormatFunds(ready.RewardK));
            return true;
        }

        private static bool DoesTokenMatchActiveDef(string tokenSuffix, MissionDef activeDef)
        {
            if (string.IsNullOrEmpty(tokenSuffix) || activeDef == null) return false;
            if (activeDef.IsRotatingSlot)
                return string.Equals(tokenSuffix, GetReturnTokenPayloadForDef(activeDef), StringComparison.Ordinal);
            return string.Equals(tokenSuffix, activeDef.Id, StringComparison.Ordinal);
        }

        public static void AwardReturnedMissionTokens(Rocket rocket, bool notify, bool requireActiveControl = true)
        {
            bool hasControlOrPod = requireActiveControl
                ? ScienceSystem.HasValidControl(rocket)
                : ScienceSystem.HasRecoverableCommandPod(rocket);
            if (rocket == null || !hasControlOrPod) return;
            foreach (string tokenSuffix in PodLedger.ConsumeTokensWithPrefix(rocket, "mis:"))
            {
                MissionDef def = GetById(tokenSuffix);
                if (def != null && IsActive(def.Id) && !IsCompleted(def.Id) && DoesTokenMatchActiveDef(tokenSuffix, def))
                    CompleteMissionAndPay(def, rocket, notify);
            }
        }

        public static void AwardReturnedMissionIds(IEnumerable<string> missionIds, bool notify, out double paidFundsK, out int paidCount)
        {
            paidFundsK = 0.0;
            paidCount = 0;
            if (missionIds == null) return;
            foreach (string tokenSuffix in missionIds)
            {
                if (string.IsNullOrEmpty(tokenSuffix)) continue;
                MissionDef def = GetById(tokenSuffix);
                if (def != null && IsActive(def.Id) && !IsCompleted(def.Id) && DoesTokenMatchActiveDef(tokenSuffix, def))
                {
                    paidFundsK += def.RewardK;
                    paidCount++;
                    CompleteMissionAndPay(def, null, notify);
                }
            }
        }

        public static double PreviewReturnedMissionFundsK(Rocket rocket, out int count, List<string> lines, bool requireActiveControl = true)
        {
            count = 0;
            double totalK = 0;
            bool hasControlOrPod = requireActiveControl
                ? ScienceSystem.HasValidControl(rocket)
                : ScienceSystem.HasRecoverableCommandPod(rocket);
            if (rocket == null || !hasControlOrPod) return 0;

            foreach (MissionDef def in GetActiveMissions())
            {
                if (!def.RequiresReturnToEarth) continue;
                if (PodLedger.RocketHasToken(rocket, "mis:" + GetReturnTokenPayloadForDef(def)))
                {
                    totalK += def.RewardK;
                    count++;
                    if (lines != null)
                        lines.Add(string.Format("Contract Complete: {0} -> +{1}", def.Title, CareerEconomy.FormatFunds(def.RewardK)));
                }
            }
            return totalK;
        }

        private static void CompleteMissionAndPay(MissionDef def, Rocket rocket, bool notify)
        {
            if (def == null) return;
            var list = GetUpgradesList(true);
            if (list == null) return;
            if (!def.IsRotatingSlot && list.Contains(DonePrefix + def.Id)) return;

            list.RemoveAll(s => s == ActivePrefix + def.Id ||
                                (s != null && s.StartsWith(ProgPrefix + def.Id + ":", StringComparison.Ordinal)) ||
                                (s != null && s.StartsWith(BasePrefix + def.Id + ":", StringComparison.Ordinal)) ||
                                (s != null && s.StartsWith(LockedOfferPrefix + def.Id + ":", StringComparison.Ordinal)));

            if (def.IsRotatingSlot)
            {
                int doneRot = GetIntSetting(RotDonePrefix, 0) + 1;
                SetIntSetting(RotDonePrefix, doneRot);
                AdvanceSingleRotatingSlot(def.RotatingSlotIndex, def.ActiveOfferId);
            }
            else
            {
                list.Add(DonePrefix + def.Id);
            }

            pendingProgressSaveBuffer.Remove(def.Id);
            ClearHoldTimersForMission(def.Id);
            notifiedReadyTestKeys.RemoveWhere(k => k.EndsWith("|" + def.Id, StringComparison.Ordinal));
            PodLedger.ClearEvaPendingReturnTokensFor("mis", GetReturnTokenPayloadForDef(def));
            if (rocket != null)
                PodLedger.ConsumeTokensWithPrefix(rocket, "mis:" + def.Id);

            if (def.RewardK > 0 && CareerState.main != null)
                CareerState.main.RewardFunds(def.RewardK);

            string msg = string.Format("Mission Complete: {0} (+{1})", def.Title, CareerEconomy.FormatFunds(def.RewardK));
            CareerLog.Info(msg);
            if (notify && MsgDrawer.main != null)
            {
                CareerAudio.PlaySuccess();
                MsgDrawer.main.Log(msg);
            }
        }

        public static string GetHudStatusText(Rocket rocket)
        {
            var active = GetActiveMissions();
            if (active.Count == 0)
                return "Missions: None active (Open Hub -> Missions)";

            MissionDef first = active[0];
            if (rocket == null)
            {
                Astronaut_EVA eva = ScienceSystem.GetActiveEva();
                if (eva == null || eva.location == null || eva.location.Value == null || eva.location.Value.planet == null)
                    return string.Format("Mission ({0}/{1}): {2}", active.Count, MaxActiveMissions, first.Title);

                Location evaLoc = eva.location.Value;
                double evaAgl = ScienceSystem.GetAgl(evaLoc);
                double evaSpeed = evaLoc.velocity.magnitude;
                bool evaSettled = ScienceSystem.IsGrounded(evaAgl, evaSpeed);
                string b, bd, sk, sl;
                ScienceSystem.DetectLocationSituation(evaLoc, out b, out bd, out sk, out sl);
                bool evaOrbit = sk == "low_orbit" || sk == "high_orbit";

                MissionDef chosenEva = first;
                string chosenEvaStatus = "";
                foreach (MissionDef m in active)
                {
                    if (m.RequiresReturnToEarth && PodLedger.HasEvaPendingReturnToken("mis", GetReturnTokenPayloadForDef(m)))
                    {
                        chosenEva = m;
                        chosenEvaStatus = "EVA Done — Board Pod & Return!";
                        break;
                    }
                    string est;
                    if (IsEvaConditionSatisfied(eva, m, evaLoc, evaAgl, evaSpeed, evaOrbit, evaSettled, out est) ||
                        (m.Kind == MissionKind.AstronautActivity && RocketMatchesBody(b, m)))
                    {
                        chosenEva = m;
                        chosenEvaStatus = est;
                        if (m.Kind == MissionKind.AstronautActivity) break;
                    }
                }
                if (string.IsNullOrEmpty(chosenEvaStatus))
                    IsEvaConditionSatisfied(eva, chosenEva, evaLoc, evaAgl, evaSpeed, evaOrbit, evaSettled, out chosenEvaStatus);

                return string.Format("{0}: {1}", chosenEva.Title, string.IsNullOrEmpty(chosenEvaStatus) ? chosenEva.ObjectiveSummary : chosenEvaStatus);
            }

            if (rocket.location == null || rocket.location.Value == null || rocket.location.Value.planet == null)
                return string.Format("Mission ({0}/{1}): {2}", active.Count, MaxActiveMissions, first.Title);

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

            MissionDef chosen = first;
            string chosenStatus = "";
            bool chosenSatisfied = false;
            string body = string.IsNullOrEmpty(loc.planet.codeName) ? loc.planet.DisplayName : loc.planet.codeName;
            foreach (MissionDef m in active)
            {
                string st;
                bool cond = IsConditionSatisfied(rocket, m, loc, agl, speed, inOrbit, settled, out st);
                if (m.IsPartTest && cond)
                {
                    chosen = m;
                    chosenStatus = st;
                    chosenSatisfied = true;
                    break;
                }
                if (cond || RocketMatchesBody(body, m))
                {
                    chosen = m;
                    chosenStatus = st;
                    chosenSatisfied = cond;
                    if (cond) break;
                }
            }

            if (string.IsNullOrEmpty(chosenStatus))
                chosenSatisfied = IsConditionSatisfied(rocket, chosen, loc, agl, speed, inOrbit, settled, out chosenStatus);

            if (chosen.RequiresReturnToEarth &&
                (PodLedger.RocketHasToken(rocket, "mis:" + GetReturnTokenPayloadForDef(chosen)) ||
                 PodLedger.HasEvaPendingReturnToken("mis", GetReturnTokenPayloadForDef(chosen))))
            {
                chosenStatus = "Objective Done — Return to Earth!";
            }
            else if (chosenSatisfied && chosen.HoldSeconds > 0)
            {
                double elapsed = GetHoldSecondsElapsed(rocket.GetInstanceID() + "|" + chosen.Id);
                chosenStatus = string.Format(CultureInfo.InvariantCulture, "Holding {0:0}/{1:0}s",
                    Math.Min(chosen.HoldSeconds, elapsed), chosen.HoldSeconds);
            }
            else if (chosen.Kind == MissionKind.RoverDrive)
            {
                double curM = Math.Max(GetProgressMeters(chosen.Id),
                    pendingProgressSaveBuffer.TryGetValue(chosen.Id, out double buf) ? buf : 0.0);
                if (CountRoverWheels(rocket) >= 2 && RocketMatchesBody(body, chosen))
                    chosenStatus = string.Format(CultureInfo.InvariantCulture, "Driven {0:0}/{1:0} m", curM, chosen.TargetDriveMeters);
            }

            return string.Format("{0}: {1}", chosen.Title, string.IsNullOrEmpty(chosenStatus) ? chosen.ObjectiveSummary : chosenStatus);
        }
    }
}
