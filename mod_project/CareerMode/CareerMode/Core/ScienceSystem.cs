using System;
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

namespace CareerMode.Core
{
    /// <summary>
    /// Career Science system:
    /// - Evaluates body + situation (landed, low_climb, lower_atmo, upper_atmo, suborbital, flyby, low_orbit, high_orbit).
    /// - Keeps tall rockets on the launchpad in "landed" and requires >= 5 km AGL for Lower Atmosphere science.
    /// - Auto-triggers Landing Science (offworld landings & Earth Return landings) via PodLedger.
    /// - Stores unrecovered experiments on the active command part's stringVariables ("__career_pending_sci"),
    ///   so pending science survives quicksaves, reverts, and docking, and is only banked upon Earth recovery.
    /// </summary>
    public static class ScienceSystem
    {
        private const string SciPrefix = "__sci:";
        private const string ExpPrefix = "__exp:";
        private const string RepPrefix = "__rep:";
        private const string PendingVarKey = "__career_pending_sci";

        public struct ExperimentPreview
        {
            public bool Valid;
            public bool HasControl;
            public bool AlreadyPendingOnVessel;
            public string BodyName;
            public string BodyDisplay;
            public string SituationKey;
            public string SituationLabel;
            public string ExperimentKey;
            public double Yield;
            public bool IsRepeat;
            public int RepeatIndex;
            public int MaxRepeats;
            public string StatusText;
        }

        public struct PendingExperimentRecord
        {
            public string BodyName;
            public string BodyDisplay;
            public string SituationKey;
            public string SituationLabel;
            public double Yield;
            public bool IsRepeat;
            public string PartName;
            public string InstrumentId;
            public string InstrumentTitle;
        }

        public struct PendingExperimentSnapshot
        {
            public string BodyName;
            public string SituationKey;
            public string InstrumentId;
            public string ExperimentKey;
            public double Yield;
            public bool IsRepeat;
        }

        public struct AttachedInstrumentsPreview
        {
            public int AttachedCount;
            public int ReadyCount;
            public double ReadyYield;
            public bool HasControl;
            public string NextInstrumentLabel;
            public string StatusText;
        }

        public static double GetScience()
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return 0;

            foreach (string entry in CareerState.main.state.unlocked_Upgrades)
            {
                if (entry != null && entry.StartsWith(SciPrefix, StringComparison.Ordinal))
                {
                    double val;
                    if (double.TryParse(entry.Substring(SciPrefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        return val;
                }
            }
            return 0;
        }

        public static void SetScience(double value)
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();

            var list = CareerState.main.state.unlocked_Upgrades;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(SciPrefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }

            double clamped = Math.Max(0, Math.Round(value, 1));
            list.Add(SciPrefix + clamped.ToString("0.#", CultureInfo.InvariantCulture));
        }

        public static void AddScience(double delta)
        {
            SetScience(GetScience() + delta);
        }

        public static bool TrySpendScience(double cost, Action onSuccess)
        {
            double cur = GetScience();
            if (cur + 0.001 < cost) return false;
            SetScience(cur - cost);
            if (onSuccess != null) onSuccess();
            return true;
        }

        public static bool IsFirstTimeRecovered(string expKey)
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return false;
            return CareerState.main.state.unlocked_Upgrades.Contains(ExpPrefix + expKey);
        }

        public static int GetRepeatCount(string expKey)
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return 0;

            string prefix = RepPrefix + expKey + ":";
            foreach (string entry in CareerState.main.state.unlocked_Upgrades)
            {
                if (entry != null && entry.StartsWith(prefix, StringComparison.Ordinal))
                {
                    int n;
                    if (int.TryParse(entry.Substring(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                        return n;
                }
            }
            return 0;
        }

        private static void MarkExperimentRecovered(string expKey)
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();

            var list = CareerState.main.state.unlocked_Upgrades;
            string expEntry = ExpPrefix + expKey;
            if (!list.Contains(expEntry))
            {
                list.Add(expEntry);
                return;
            }

            int nextRep = GetRepeatCount(expKey) + 1;
            string repPrefix = RepPrefix + expKey + ":";
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(repPrefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            list.Add(repPrefix + nextRep.ToString(CultureInfo.InvariantCulture));
        }

        public static Part FindCommandPart(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return null;

            foreach (Part p in rocket.partHolder.parts)
            {
                if (p != null && p.HasModule<ControlModule>())
                    return p;
            }
            return null;
        }

        public static bool HasValidControl(Rocket rocket)
        {
            if (rocket == null) return false;
            Part cmd = FindCommandPart(rocket);
            if (cmd == null) return false;
            return ReferenceEquals(rocket.hasControl, null) || rocket.hasControl.Value;
        }

        public static bool HasRecoverableCommandPod(Rocket rocket)
        {
            return FindCommandPart(rocket) != null;
        }

        public static Astronaut_EVA GetActiveEva()
        {
            if (PlayerController.main == null || ReferenceEquals(PlayerController.main.player, null)) return null;
            Astronaut_EVA eva = PlayerController.main.player.Value as Astronaut_EVA;
            return eva != null ? eva : null;
        }

        public static int GetCrewCount(Rocket rocket, out bool hasCrewModules)
        {
            hasCrewModules = false;
            if (rocket == null || rocket.partHolder == null) return 0;

            int crewCount = 0;
            try
            {
                CrewModule[] modules = rocket.partHolder.GetModules<CrewModule>();
                if (modules != null && modules.Length > 0)
                {
                    hasCrewModules = true;
                    foreach (CrewModule cm in modules)
                    {
                        if (cm == null || cm.seats == null) continue;
                        foreach (var seat in cm.seats)
                        {
                            if (seat != null && seat.HasAstronaut)
                                crewCount++;
                        }
                    }
                    return crewCount;
                }
            }
            catch { }

            // Fallback when CrewModule isn't attached (e.g., running without SFSAstronautMod)
            if (rocket.partHolder.parts != null)
            {
                foreach (Part p in rocket.partHolder.parts)
                {
                    if (p == null || string.IsNullOrEmpty(p.name)) continue;
                    string n = p.name;
                    if (string.Equals(n, "Capsule", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "CapsuleNew", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "RA Capsule", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "Crew_New", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "Crew Seat", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "Lander Can", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "Test", StringComparison.OrdinalIgnoreCase))
                    {
                        crewCount++;
                    }
                }
            }
            return crewCount;
        }

        public static bool IsCrewedRocket(Rocket rocket)
        {
            bool hasCrewModules;
            return GetCrewCount(rocket, out hasCrewModules) > 0;
        }

        public static int GetBodyFlagCount(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return 0;
            int stateCount = 0;
            try
            {
                var flags = AstronautState.main != null && AstronautState.main.state != null
                    ? AstronautState.main.state.flags
                    : null;
                if (flags != null)
                {
                    const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                    foreach (object flag in flags)
                    {
                        if (flag == null) continue;
                        object locObj = flag.GetType().GetField("location", bf)?.GetValue(flag)
                                     ?? flag.GetType().GetProperty("location", bf)?.GetValue(flag, null);
                        if (locObj == null) continue;

                        string addr = locObj.GetType().GetField("address", bf)?.GetValue(locObj) as string
                                   ?? locObj.GetType().GetProperty("address", bf)?.GetValue(locObj, null) as string;
                        if (!string.IsNullOrEmpty(addr))
                        {
                            if (string.Equals(addr, bodyName, StringComparison.OrdinalIgnoreCase))
                                stateCount++;
                            continue;
                        }

                        Planet pl = locObj.GetType().GetField("planet", bf)?.GetValue(locObj) as Planet
                                 ?? locObj.GetType().GetProperty("planet", bf)?.GetValue(locObj, null) as Planet;
                        if (pl != null && (string.Equals(pl.codeName, bodyName, StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(pl.DisplayName, bodyName, StringComparison.OrdinalIgnoreCase)))
                        {
                            stateCount++;
                        }
                    }
                }
            }
            catch { }

            int sceneCount = 0;
            try
            {
                foreach (Flag f in UnityEngine.Object.FindObjectsByType<Flag>(UnityEngine.FindObjectsSortMode.None))
                {
                    if (f == null || f.location == null || ReferenceEquals(f.location.planet, null)) continue;
                    Planet pl = f.location.planet.Value;
                    if (pl != null && (string.Equals(pl.codeName, bodyName, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(pl.DisplayName, bodyName, StringComparison.OrdinalIgnoreCase)))
                    {
                        sceneCount++;
                    }
                }
            }
            catch { }

            return Math.Max(stateCount, sceneCount);
        }

        public static int GetBodyRockCount(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return 0;
            int total = 0;
            try
            {
                var rocks = AstronautState.main != null && AstronautState.main.state != null
                    ? AstronautState.main.state.collectedRocks
                    : null;
                if (rocks != null)
                {
                    foreach (var kv in rocks)
                    {
                        if (kv.Value != null && string.Equals(kv.Key, bodyName, StringComparison.OrdinalIgnoreCase))
                            total += kv.Value.Count;
                    }
                }
            }
            catch { }
            return total;
        }

        public static string FormatSituationLabel(string situationKey)
        {
            switch (situationKey)
            {
                case "landed": return "Landed";
                case "low_climb": return "Low Altitude";
                case "lower_atmo": return "Lower Atmosphere";
                case "upper_atmo": return "Upper Atmosphere";
                case "atmo": return "Atmospheric Flight";
                case "suborbital": return "Suborbital";
                case "flyby": return "Flyby";
                case "low_orbit": return "Low Orbit";
                case "high_orbit": return "High Orbit";
                default: return situationKey ?? "-";
            }
        }

        public static string FormatBodyDisplay(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return "Unknown";
            if (Base.planetLoader != null && Base.planetLoader.planets != null)
            {
                Planet p;
                if (Base.planetLoader.planets.TryGetValue(bodyName, out p) && p != null && !string.IsNullOrEmpty(p.DisplayName))
                    return p.DisplayName;
                foreach (var kv in Base.planetLoader.planets)
                {
                    if (kv.Value != null && string.Equals(kv.Value.codeName, bodyName, StringComparison.OrdinalIgnoreCase))
                        return string.IsNullOrEmpty(kv.Value.DisplayName) ? bodyName : kv.Value.DisplayName;
                }
            }
            return bodyName.Replace("_", " ");
        }

        public static double GetMinAtmoAltitude(Planet planet)
        {
            if (planet == null || !planet.HasAtmospherePhysics) return 5000.0;
            return Math.Min(5000.0, Math.Max(1200.0, planet.AtmosphereHeightPhysics * 0.20));
        }

        public static double GetUpperAtmoAltitude(Planet planet)
        {
            if (planet == null || !planet.HasAtmospherePhysics) return 15000.0;

            double minAgl = GetMinAtmoAltitude(planet);
            double height = planet.AtmosphereHeightPhysics;
            double ratio = 0.45;

            try
            {
                if (planet.data != null && planet.data.atmospherePhysics != null)
                {
                    var ap = planet.data.atmospherePhysics;
                    var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var f = ap.GetType().GetField("upperAtmosphere", flags);
                    if (f != null)
                    {
                        double v = Convert.ToDouble(f.GetValue(ap), CultureInfo.InvariantCulture);
                        if (v >= 0.25 && v <= 0.75) ratio = v;
                    }
                }
            }
            catch { }

            double split = height * ratio;
            if (split < minAgl + 1500.0)
                split = Math.Min(height * 0.75, minAgl + 1500.0);
            return split;
        }

        /// <summary>
        /// In SFS, Location.GetTerrainHeight(bool) already returns height above terrain/sea (AGL).
        /// Falls back to loc.Height only if GetTerrainHeight returns NaN/Infinity.
        /// </summary>
        public static double GetAgl(Location loc)
        {
            if (loc == null || loc.planet == null) return 0.0;
            double agl = loc.GetTerrainHeight(true);
            if (double.IsNaN(agl) || double.IsInfinity(agl))
                return loc.Height;
            return agl;
        }

        public static bool IsGrounded(double agl, double speed)
        {
            // Tall rockets resting on the launchpad or surface can have CoM 15-45m above terrain;
            // driving rovers stay close to the surface (<= 12m AGL) at moderate surface speeds.
            return (agl <= 45.0 && speed < 4.5) || (agl <= 12.0 && speed < 35.0);
        }

        public static void DetectSituation(Rocket rocket, out string bodyName, out string bodyDisplay, out string situationKey, out string situationLabel)
        {
            Location loc = rocket != null && rocket.location != null ? rocket.location.Value : null;
            DetectLocationSituation(loc, out bodyName, out bodyDisplay, out situationKey, out situationLabel);
        }

        public static void DetectLocationSituation(Location loc, out string bodyName, out string bodyDisplay, out string situationKey, out string situationLabel)
        {
            bodyName = "Earth";
            bodyDisplay = "Earth";
            situationKey = "landed";
            situationLabel = "Landed";

            if (loc == null || loc.planet == null) return;

            Planet planet = loc.planet;
            bodyName = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;
            bodyDisplay = string.IsNullOrEmpty(planet.DisplayName) ? bodyName : planet.DisplayName;

            double agl = GetAgl(loc);
            double speed = loc.velocity.magnitude;

            if (IsGrounded(agl, speed))
            {
                situationKey = "landed";
                situationLabel = "Landed";
                return;
            }

            if (planet.HasAtmospherePhysics && planet.IsInsideAtmosphere(loc.position))
            {
                double minAtmoAgl = GetMinAtmoAltitude(planet);
                if (agl < minAtmoAgl)
                {
                    situationKey = "low_climb";
                    situationLabel = string.Format(CultureInfo.InvariantCulture, "Low Altitude (< {0:0.#} km AGL)", minAtmoAgl / 1000.0);
                    return;
                }
                double upperAtmoAgl = GetUpperAtmoAltitude(planet);
                if (agl < upperAtmoAgl)
                {
                    situationKey = "lower_atmo";
                    situationLabel = "Lower Atmosphere";
                    return;
                }
                situationKey = "upper_atmo";
                situationLabel = "Upper Atmosphere";
                return;
            }

            bool ok;
            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
            if (ok && orbit != null)
            {
                if (orbit.pathType == PathType.Escape || orbit.pathType == PathType.Encounter)
                {
                    situationKey = "flyby";
                    situationLabel = "Flyby";
                    return;
                }

                double safeRadius = planet.Radius + (planet.HasAtmospherePhysics ? planet.AtmosphereHeightPhysics : 0.0);
                if (orbit.periapsis < safeRadius)
                {
                    situationKey = "suborbital";
                    situationLabel = "Suborbital";
                    return;
                }

                double lowOrbitCap = planet.Radius + Math.Max(planet.AtmosphereHeightPhysics * 2.5, planet.Radius * 0.45);
                if (orbit.apoapsis <= lowOrbitCap)
                {
                    situationKey = "low_orbit";
                    situationLabel = "Low Orbit";
                    return;
                }

                situationKey = "high_orbit";
                situationLabel = "High Orbit";
                return;
            }

            situationKey = "suborbital";
            situationLabel = "Suborbital";
        }

        private static BodyEconomy FindBodyEconomy(string bodyName)
        {
            var econ = CareerMod.Data != null ? CareerMod.Data.Economy : null;
            if (econ == null || econ.Bodies == null || string.IsNullOrEmpty(bodyName)) return null;

            BodyEconomy bodyEcon;
            if (econ.Bodies.TryGetValue(bodyName, out bodyEcon) && bodyEcon != null)
                return bodyEcon;

            string norm = bodyName.Replace(" ", "_");
            if (econ.Bodies.TryGetValue(norm, out bodyEcon) && bodyEcon != null)
                return bodyEcon;

            foreach (var kv in econ.Bodies)
            {
                if (string.Equals(kv.Key, bodyName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, norm, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }

        public static double GetBaseScience(string bodyName, string situationKey)
        {
            BodyEconomy bodyEcon = FindBodyEconomy(bodyName);
            if (bodyEcon != null && bodyEcon.Sci != null)
            {
                double val;
                if (bodyEcon.Sci.TryGetValue(situationKey, out val) && val > 0)
                    return val;

                if ((situationKey == "lower_atmo" || situationKey == "upper_atmo") &&
                    bodyEcon.Sci.TryGetValue("atmo", out val) && val > 0)
                {
                    return Math.Round(val * (situationKey == "upper_atmo" ? 1.15 : 0.90));
                }
            }

            switch (situationKey)
            {
                case "landed": return 350;
                case "lower_atmo": return 165;
                case "upper_atmo": return 195;
                case "atmo": return 180;
                case "suborbital": return 140;
                case "flyby": return 120;
                case "low_orbit": return 220;
                case "high_orbit": return 175;
                default: return 60;
            }
        }

        private static int GetMaxRepeats(string bodyName, string situationKey)
        {
            if (string.Equals(bodyName, "Earth", StringComparison.OrdinalIgnoreCase) && situationKey == "landed") return 0;
            var econ = CareerMod.Data != null ? CareerMod.Data.Economy : null;
            return econ != null && econ.MaxRepeats >= 0 ? econ.MaxRepeats : 4;
        }

        private static double GetRepeatFraction()
        {
            var econ = CareerMod.Data != null ? CareerMod.Data.Economy : null;
            return econ != null && econ.RepeatFraction > 0 ? econ.RepeatFraction : 0.40;
        }

        private static double CalculateYield(string expKey, string bodyName, string situationKey, string instrumentId, int extraPendingSame, out bool isRepeat, out int repeatIdx, out int maxRepeats)
        {
            double baseSci = GetBaseScience(bodyName, situationKey) * CompositeScienceParts.GetMultiplier(instrumentId, situationKey);
            bool firstDone = IsFirstTimeRecovered(expKey);
            int recoveredRepeats = GetRepeatCount(expKey);
            maxRepeats = GetMaxRepeats(bodyName, situationKey);

            if (!firstDone && extraPendingSame == 0)
            {
                isRepeat = false;
                repeatIdx = 0;
                return Math.Round(baseSci);
            }

            int effectiveRepeatIdx = firstDone ? (recoveredRepeats + extraPendingSame) : (extraPendingSame - 1);
            isRepeat = true;
            repeatIdx = effectiveRepeatIdx + 1;
            if (effectiveRepeatIdx >= maxRepeats) return 0;

            double frac = GetRepeatFraction();
            double yield = Math.Max(1.0, Math.Round(baseSci * frac / (effectiveRepeatIdx + 1)));
            return yield;
        }

        private static string BuildExperimentKey(string bodyName, string situationKey, string instrumentId)
        {
            if (string.IsNullOrEmpty(instrumentId))
                return bodyName + "|" + situationKey;
            return instrumentId + "|" + bodyName + "|" + situationKey;
        }

        private static bool TryParsePendingEntry(
            string entry,
            out string bodyName,
            out string situationKey,
            out double yield,
            out bool isRepeat,
            out string instrumentId,
            out string expKey)
        {
            bodyName = "";
            situationKey = "";
            yield = 0;
            isRepeat = false;
            instrumentId = "";
            expKey = "";
            if (string.IsNullOrEmpty(entry)) return false;

            string[] cols = entry.Split('|');
            if (cols.Length < 3) return false;
            if (!double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out yield))
                return false;

            bodyName = cols[0];
            situationKey = cols[1];
            isRepeat = cols.Length >= 4 && cols[3] == "1";
            instrumentId = cols.Length >= 5 ? cols[4] : "";
            expKey = BuildExperimentKey(bodyName, situationKey, instrumentId);
            return true;
        }

        private static List<string> ParsePendingEntries(Part part)
        {
            var list = new List<string>();
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return list;
            if (!part.variablesModule.stringVariables.Has(PendingVarKey)) return list;
            string raw = part.variablesModule.stringVariables.GetValue(PendingVarKey);
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string item in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                list.Add(item);
            return list;
        }

        public static List<PendingExperimentRecord> GetPartPendingDetails(Part part)
        {
            var records = new List<PendingExperimentRecord>();
            if (part == null) return records;

            string partTitle = part.name;
            try { partTitle = part.GetDisplayName(); } catch { }

            foreach (string entry in ParsePendingEntries(part))
            {
                string bodyName, sitKey, instId, expKey;
                double amt;
                bool isRep;
                if (!TryParsePendingEntry(entry, out bodyName, out sitKey, out amt, out isRep, out instId, out expKey))
                    continue;

                records.Add(new PendingExperimentRecord
                {
                    BodyName = bodyName,
                    BodyDisplay = FormatBodyDisplay(bodyName),
                    SituationKey = sitKey,
                    SituationLabel = FormatSituationLabel(sitKey),
                    Yield = amt,
                    IsRepeat = isRep,
                    PartName = partTitle,
                    InstrumentId = instId,
                    InstrumentTitle = string.IsNullOrEmpty(instId) ? "" : CompositeScienceParts.GetDisplayLabel(instId)
                });
            }
            return records;
        }

        public static List<PendingExperimentRecord> GetRocketPendingDetails(Rocket rocket)
        {
            var records = new List<PendingExperimentRecord>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return records;

            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null) continue;
                records.AddRange(GetPartPendingDetails(p));
            }
            return records;
        }

        public static double GetPartPendingScience(Part part, out int experimentCount)
        {
            experimentCount = 0;
            if (part == null) return 0;
            double total = 0;
            foreach (string entry in ParsePendingEntries(part))
            {
                string b, s, i, k;
                double amt;
                bool r;
                if (TryParsePendingEntry(entry, out b, out s, out amt, out r, out i, out k))
                {
                    total += amt;
                    experimentCount++;
                }
            }
            return total;
        }

        public static double TransferPendingScience(Part sourcePart, Part targetPart, out int movedCount)
        {
            movedCount = 0;
            if (sourcePart == null || targetPart == null || ReferenceEquals(sourcePart, targetPart))
                return 0;
            if (targetPart.variablesModule == null || targetPart.variablesModule.stringVariables == null)
                return 0;

            var srcEntries = ParsePendingEntries(sourcePart);
            if (srcEntries.Count == 0) return 0;

            var dstEntries = ParsePendingEntries(targetPart);
            var existingKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string e in dstEntries)
            {
                string b, s, i, k;
                double a;
                bool r;
                if (TryParsePendingEntry(e, out b, out s, out a, out r, out i, out k))
                    existingKeys.Add(k);
            }

            double movedTotal = 0;
            var remainingSrc = new List<string>();
            foreach (string entry in srcEntries)
            {
                string b, s, i, expKey;
                double amt;
                bool r;
                if (!TryParsePendingEntry(entry, out b, out s, out amt, out r, out i, out expKey))
                    continue;

                if (existingKeys.Contains(expKey))
                {
                    remainingSrc.Add(entry);
                    continue;
                }

                movedTotal += amt;
                dstEntries.Add(entry);
                existingKeys.Add(expKey);
                movedCount++;
            }

            if (movedCount > 0)
            {
                string remVal = remainingSrc.Count > 0 ? string.Join(";", remainingSrc.ToArray()) : "";
                if (sourcePart.variablesModule != null && sourcePart.variablesModule.stringVariables != null)
                    sourcePart.variablesModule.stringVariables.SetValue(PendingVarKey, remVal, (true, true));
                targetPart.variablesModule.stringVariables.SetValue(PendingVarKey, string.Join(";", dstEntries.ToArray()), (true, true));
            }
            return Math.Round(movedTotal, 1);
        }

        public static double GetRocketPendingScience(Rocket rocket, out int experimentCount)
        {
            experimentCount = 0;
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;

            double total = 0;
            foreach (Part p in rocket.partHolder.parts)
            {
                int cnt;
                total += GetPartPendingScience(p, out cnt);
                experimentCount += cnt;
            }
            return total;
        }

        public static bool RocketHasAnyPendingScience(Rocket rocket)
        {
            int count;
            return GetRocketPendingScience(rocket, out count) > 0 || count > 0;
        }

        public static List<PendingExperimentSnapshot> SnapshotRocketPendingEntries(Rocket rocket)
        {
            var list = new List<PendingExperimentSnapshot>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return list;

            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null) continue;
                foreach (string entry in ParsePendingEntries(p))
                {
                    string body, sit, instId, expKey;
                    double yield;
                    bool isRep;
                    if (!TryParsePendingEntry(entry, out body, out sit, out yield, out isRep, out instId, out expKey))
                        continue;

                    list.Add(new PendingExperimentSnapshot
                    {
                        BodyName = body,
                        SituationKey = sit,
                        InstrumentId = instId,
                        ExperimentKey = expKey,
                        Yield = yield,
                        IsRepeat = isRep
                    });
                }
            }
            return list;
        }

        public static double ClearPendingScienceOnRocket(Rocket rocket, out int clearedCount)
        {
            clearedCount = 0;
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;

            double cleared = 0;
            foreach (Part p in rocket.partHolder.parts)
            {
                var entries = ParsePendingEntries(p);
                if (entries.Count == 0) continue;

                foreach (string entry in entries)
                {
                    string b, s, i, k;
                    double amt;
                    bool r;
                    if (TryParsePendingEntry(entry, out b, out s, out amt, out r, out i, out k))
                    {
                        cleared += amt;
                        clearedCount++;
                    }
                }

                StripPendingScience(p);
            }
            return Math.Round(cleared, 1);
        }

        public static void StripPendingScience(Part part)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return;
            if (part.variablesModule.stringVariables.Has(PendingVarKey))
                part.variablesModule.stringVariables.SetValue(PendingVarKey, "", (true, true));
        }

        public static string GetRawPendingScience(Part part)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return "";
            if (!part.variablesModule.stringVariables.Has(PendingVarKey))
                return "";
            return part.variablesModule.stringVariables.GetValue(PendingVarKey) ?? "";
        }

        public static void SetRawPendingScience(Part part, string raw)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return;
            string val = raw ?? "";
            if (string.IsNullOrEmpty(val) && !part.variablesModule.stringVariables.Has(PendingVarKey))
                return;
            part.variablesModule.stringVariables.SetValue(PendingVarKey, val, (true, true));
        }

        public static void EnsurePartPendingSciencePersisted(Part part)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return;
            var sv = part.variablesModule.stringVariables;
            if (!sv.Has(PendingVarKey)) return;
            string raw = sv.GetValue(PendingVarKey);
            if (!string.IsNullOrEmpty(raw))
                sv.SetValue(PendingVarKey, raw, (true, true));
        }

        public static void EnsureAllPendingSciencePersisted()
        {
            if (!CareerSafe.IsCareerActive()) return;
            foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(UnityEngine.FindObjectsSortMode.None))
            {
                if (r == null || r.partHolder == null || r.partHolder.parts == null) continue;
                foreach (Part p in r.partHolder.parts)
                    EnsurePartPendingSciencePersisted(p);
            }
        }

        public static int CountWorldPendingExperiments(string expKey)
        {
            if (string.IsNullOrEmpty(expKey)) return 0;
            int count = 0;
            foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(UnityEngine.FindObjectsSortMode.None))
            {
                if (r == null || r.partHolder == null || r.partHolder.parts == null) continue;
                foreach (Part p in r.partHolder.parts)
                {
                    foreach (string entry in ParsePendingEntries(p))
                    {
                        string b, s, i, k;
                        double a;
                        bool rep;
                        if (TryParsePendingEntry(entry, out b, out s, out a, out rep, out i, out k) && k == expKey)
                            count++;
                    }
                }
            }
            return count;
        }

        public static bool ValidateControlOrDestroyPendingScience(Rocket rocket, out double lostSci, out int lostCount)
        {
            lostSci = 0;
            lostCount = 0;
            if (rocket == null) return true;
            if (CareerSnapshotManager.IsRevertOrLoadInProgress ||
                CareerSnapshotManager.IsApplyingSnapshot ||
                CareerSnapshotManager.IsInPostRevertGracePeriod())
                return true;

            // Keep stored pod data safe whenever an intact Capsule/Probe exists on the rocket
            // so transient frame-0 hasControl flickers on spawn/revert/dock never wipe science.
            if (FindCommandPart(rocket) != null)
                return HasValidControl(rocket);

            PodLedger.ConsumeTokensWithPrefix(rocket, "ret:");
            PodLedger.ConsumeTokensWithPrefix(rocket, "rep:");
            PodLedger.ConsumeTokensWithPrefix(rocket, "mis:");
            PodLedger.ConsumeTokensWithPrefix(rocket, "expm:");

            int count;
            double pending = GetRocketPendingScience(rocket, out count);
            if (count <= 0 && pending <= 0) return false;

            lostSci = ClearPendingScienceOnRocket(rocket, out lostCount);
            if (lostSci > 0 || lostCount > 0)
                CareerLog.Info("Destroyed " + lostSci + " pending Science (" + lostCount + " exp) on uncontrolled craft.");
            return false;
        }

        public static void ValidateAllRocketsControl()
        {
            if (!CareerSafe.IsCareerActive()) return;
            Rocket active = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(UnityEngine.FindObjectsSortMode.None))
            {
                double lost;
                int lostCount;
                ValidateControlOrDestroyPendingScience(r, out lost, out lostCount);
                if (lost > 0 && ReferenceEquals(r, active) && MsgDrawer.main != null)
                {
                    MsgDrawer.main.Log(string.Format("No probe/capsule control — {0:0} pending Science destroyed!", lost));
                }
            }
        }

        public static void OnPartDestroying(Part part)
        {
            if (!CareerSafe.IsCareerActive() || part == null) return;
            if (CareerSnapshotManager.IsRevertOrLoadInProgress ||
                CareerSnapshotManager.IsApplyingSnapshot ||
                CareerSnapshotManager.IsInPostRevertGracePeriod())
                return;

            var entries = ParsePendingEntries(part);
            double lostHere = 0;
            foreach (string entry in entries)
            {
                string[] cols = entry.Split('|');
                if (cols.Length >= 3)
                {
                    double amt;
                    if (double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out amt))
                        lostHere += amt;
                }
            }

            if (lostHere > 0)
            {
                if (part.variablesModule != null && part.variablesModule.stringVariables != null)
                    part.variablesModule.stringVariables.SetValue(PendingVarKey, "", (true, true));

                string msg = string.Format("Command module destroyed — {0:0} pending Science lost!", lostHere);
                CareerLog.Info(msg);
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
            }
        }

        public static bool IsExperimentPendingOnRocket(Rocket rocket, string expKey)
        {
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return false;
            foreach (Part p in rocket.partHolder.parts)
            {
                foreach (string entry in ParsePendingEntries(p))
                {
                    string b, s, i, k;
                    double a;
                    bool r;
                    if (TryParsePendingEntry(entry, out b, out s, out a, out r, out i, out k) && k == expKey)
                        return true;
                }
            }
            return false;
        }

        public static bool CanCollectEarthReturnScience(Rocket rocket, bool requireActiveControl = true)
        {
            bool hasControlOrPod = requireActiveControl ? HasValidControl(rocket) : HasRecoverableCommandPod(rocket);
            if (rocket == null || !hasControlOrPod) return false;
            if (!PodLedger.HasDepartedLaunchpad(rocket)) return false;
            string expKey = "Earth|landed";
            if (IsExperimentPendingOnRocket(rocket, expKey)) return false;
            int repeats;
            bool isRep;
            int repIdx;
            double yield = CalculateYield(expKey, "Earth", "landed", null, CountWorldPendingExperiments(expKey), out isRep, out repIdx, out repeats);
            return yield > 0;
        }

        public static ExperimentPreview EvaluateCurrent(Rocket rocket)
        {
            return EvaluateInstrument(rocket, null);
        }

        public static ExperimentPreview EvaluateInstrument(Rocket rocket, string instrumentId)
        {
            var preview = new ExperimentPreview();
            if (rocket == null) return preview;

            preview.HasControl = HasValidControl(rocket);

            DetectSituation(rocket, out preview.BodyName, out preview.BodyDisplay, out preview.SituationKey, out preview.SituationLabel);
            preview.ExperimentKey = BuildExperimentKey(preview.BodyName, preview.SituationKey, instrumentId);

            if (preview.SituationKey == "low_climb")
            {
                Planet p = rocket.location != null && rocket.location.Value != null ? rocket.location.Value.planet : null;
                double km = GetMinAtmoAltitude(p) / 1000.0;
                preview.Yield = 0;
                preview.Valid = false;
                preview.StatusText = string.Format(CultureInfo.InvariantCulture, "Climb above {0:0.#} km AGL for Lower Atmosphere science", km);
                return preview;
            }

            // Prevent pre-launch launchpad farming: Earth-Landed science is for Earth Return landings.
            if (string.Equals(preview.BodyName, "Earth", StringComparison.OrdinalIgnoreCase) &&
                preview.SituationKey == "landed" &&
                !PodLedger.HasDepartedLaunchpad(rocket))
            {
                Planet p = rocket.location != null && rocket.location.Value != null ? rocket.location.Value.planet : null;
                double km = GetMinAtmoAltitude(p) / 1000.0;
                preview.Yield = 0;
                preview.Valid = false;
                preview.StatusText = string.Format(CultureInfo.InvariantCulture, "Launch above {0:0.#} km AGL — landing science triggers on return", km);
                return preview;
            }

            preview.AlreadyPendingOnVessel = IsExperimentPendingOnRocket(rocket, preview.ExperimentKey);

            int worldPendingSame = CountWorldPendingExperiments(preview.ExperimentKey);
            preview.Yield = CalculateYield(
                preview.ExperimentKey,
                preview.BodyName,
                preview.SituationKey,
                instrumentId,
                worldPendingSame,
                out preview.IsRepeat,
                out preview.RepeatIndex,
                out preview.MaxRepeats);

            preview.Valid = preview.HasControl && !preview.AlreadyPendingOnVessel && preview.Yield > 0;

            string instPrefix = string.IsNullOrEmpty(instrumentId) ? "" : (CompositeScienceParts.GetDisplayLabel(instrumentId) + " ");

            if (!preview.HasControl)
                preview.StatusText = "Needs Probe or Capsule with control";
            else if (preview.AlreadyPendingOnVessel)
                preview.StatusText = instPrefix + "data onboard — recover on Earth to bank";
            else if (preview.Yield <= 0)
                preview.StatusText = worldPendingSame > 0
                    ? "Survey cap reached (" + worldPendingSame + " pending on other craft)"
                    : "Survey complete (" + preview.BodyDisplay + " " + preview.SituationLabel + ")";
            else if (!preview.IsRepeat)
                preview.StatusText = "First-time " + instPrefix + "survey: +" + preview.Yield.ToString("0") + " Sci (return to Earth)";
            else
                preview.StatusText = instPrefix + "repeat " + preview.RepeatIndex + "/" + preview.MaxRepeats + ": +" + preview.Yield.ToString("0") + " Sci";

            return preview;
        }

        public static AttachedInstrumentsPreview EvaluateAttachedInstruments(Rocket rocket)
        {
            var summary = new AttachedInstrumentsPreview();
            if (rocket == null) return summary;

            summary.HasControl = HasValidControl(rocket);
            List<ScienceInstrumentSpec> attached = CompositeScienceParts.GetAttachedInstruments(rocket);
            summary.AttachedCount = attached.Count;
            if (attached.Count == 0)
            {
                summary.StatusText = "No Science Instruments mounted";
                return summary;
            }

            foreach (ScienceInstrumentSpec spec in attached)
            {
                ExperimentPreview prev = EvaluateInstrument(rocket, spec.PartId);
                if (prev.Valid)
                {
                    summary.ReadyCount++;
                    summary.ReadyYield += prev.Yield;
                    if (string.IsNullOrEmpty(summary.NextInstrumentLabel))
                        summary.NextInstrumentLabel = spec.ShortLabel;
                }
            }

            if (!summary.HasControl)
                summary.StatusText = "Instruments need active Capsule/Probe";
            else if (summary.ReadyCount > 0)
                summary.StatusText = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} instrument(s) ready (+{1:0} Sci)",
                    summary.ReadyCount,
                    summary.ReadyYield);
            else
                summary.StatusText = "All mounted instrument data onboard/maxed";

            return summary;
        }

        /// <summary>
        /// Automatically records pending science on landing (used by PodLedger for offworld landings & Earth Return landings).
        /// </summary>
        public static bool TryAutoConductSituation(Rocket rocket, string bodyName, string situationKey, out double yield, out bool isRepeat, bool requireActiveControl = true)
        {
            yield = 0;
            isRepeat = false;
            if (rocket == null || string.IsNullOrEmpty(bodyName) || string.IsNullOrEmpty(situationKey))
                return false;

            try { CareerSnapshotManager.TryStabilizePostRevertPodsIfNeeded(); } catch { }

            Part cmd = FindCommandPart(rocket);
            if (cmd == null || (requireActiveControl && !HasValidControl(rocket)) || cmd.variablesModule == null || cmd.variablesModule.stringVariables == null)
                return false;

            string expKey = bodyName + "|" + situationKey;
            if (IsExperimentPendingOnRocket(rocket, expKey))
                return false;

            int repIdx, maxRep;
            int worldPendingSame = CountWorldPendingExperiments(expKey);
            double computed = CalculateYield(expKey, bodyName, situationKey, null, worldPendingSame, out isRepeat, out repIdx, out maxRep);
            if (computed <= 0)
                return false;

            var entries = ParsePendingEntries(cmd);
            entries.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}",
                bodyName,
                situationKey,
                computed,
                isRepeat ? 1 : 0));

            cmd.variablesModule.stringVariables.SetValue(PendingVarKey, string.Join(";", entries.ToArray()), (true, true));
            yield = computed;
            CareerLog.Info("Auto-recorded landing science on part '" + cmd.name + "': " + expKey + " yield=" + computed);
            try
            {
                CareerSnapshotManager.NotifyPodStateMutatedByGameplay();
                CareerSnapshotManager.RecordTimelineIfNeeded(force: true);
            }
            catch { }
            return true;
        }

        public static bool ConductExperiment(Rocket rocket, out string message)
        {
            return ConductInstrumentExperiment(rocket, null, out message);
        }

        public static bool ConductInstrumentExperiment(Rocket rocket, string instrumentId, out string message)
        {
            if (rocket == null)
            {
                message = "No active rocket.";
                return false;
            }

            try { CareerSnapshotManager.TryStabilizePostRevertPodsIfNeeded(); } catch { }

            Part cmd = FindCommandPart(rocket);
            if (cmd == null || cmd.variablesModule == null || cmd.variablesModule.stringVariables == null)
            {
                message = "Requires an active Capsule or Probe.";
                return false;
            }

            ExperimentPreview prev = EvaluateInstrument(rocket, instrumentId);
            if (!prev.HasControl)
            {
                message = "No vessel control.";
                return false;
            }
            if (prev.SituationKey == "low_climb")
            {
                Planet p = rocket.location != null && rocket.location.Value != null ? rocket.location.Value.planet : null;
                double km = GetMinAtmoAltitude(p) / 1000.0;
                message = string.Format(CultureInfo.InvariantCulture, "Climb above {0:0.#} km AGL to conduct Lower Atmosphere science!", km);
                return false;
            }
            if (string.Equals(prev.BodyName, "Earth", StringComparison.OrdinalIgnoreCase) &&
                prev.SituationKey == "landed" &&
                !PodLedger.HasDepartedLaunchpad(rocket))
            {
                message = "Launch first! Landing science triggers automatically upon return or off-world touchdown.";
                return false;
            }

            string instLabel = string.IsNullOrEmpty(instrumentId) ? "" : ("[" + CompositeScienceParts.GetDisplayLabel(instrumentId) + "] ");
            if (prev.AlreadyPendingOnVessel)
            {
                message = instLabel + "Already recorded " + prev.BodyDisplay + " (" + prev.SituationLabel + ") onboard. Recover on Earth first!";
                return false;
            }
            if (prev.Yield <= 0)
            {
                message = instLabel + "All surveys completed for " + prev.BodyDisplay + " (" + prev.SituationLabel + ").";
                return false;
            }

            var entries = ParsePendingEntries(cmd);
            string serialized = string.IsNullOrEmpty(instrumentId)
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1}|{2}|{3}",
                    prev.BodyName,
                    prev.SituationKey,
                    prev.Yield,
                    prev.IsRepeat ? 1 : 0)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}|{1}|{2}|{3}|{4}",
                    prev.BodyName,
                    prev.SituationKey,
                    prev.Yield,
                    prev.IsRepeat ? 1 : 0,
                    instrumentId);

            entries.Add(serialized);
            cmd.variablesModule.stringVariables.SetValue(PendingVarKey, string.Join(";", entries.ToArray()), (true, true));

            message = string.Format(
                "{0}Recorded {1} {2} (+{3:0} pending Sci). Recover capsule/probe on Earth!",
                instLabel,
                prev.BodyDisplay,
                prev.SituationLabel,
                prev.Yield);
            CareerLog.Info("Science recorded on part '" + cmd.name + "': " + prev.ExperimentKey + " yield=" + prev.Yield);
            try
            {
                CareerSnapshotManager.NotifyPodStateMutatedByGameplay();
                CareerSnapshotManager.RecordTimelineIfNeeded(force: true);
            }
            catch { }
            return true;
        }

        public static bool ConductAllAttachedInstruments(Rocket rocket, out int conductedCount, out double totalYield, out string message)
        {
            conductedCount = 0;
            totalYield = 0;
            if (rocket == null)
            {
                message = "No active rocket.";
                return false;
            }

            List<ScienceInstrumentSpec> attached = CompositeScienceParts.GetAttachedInstruments(rocket);
            if (attached.Count == 0)
            {
                message = "No Composite Science Instruments attached to this rocket.";
                return false;
            }

            string lastFailure = "";
            foreach (ScienceInstrumentSpec spec in attached)
            {
                ExperimentPreview prev = EvaluateInstrument(rocket, spec.PartId);
                string singleMsg;
                if (ConductInstrumentExperiment(rocket, spec.PartId, out singleMsg))
                {
                    conductedCount++;
                    totalYield += prev.Yield;
                }
                else
                {
                    lastFailure = singleMsg;
                }
            }

            if (conductedCount > 0)
            {
                message = string.Format(
                    CultureInfo.InvariantCulture,
                    "Ran {0} Science Instrument(s): +{1:0} pending Sci recorded! Recover on Earth to bank.",
                    conductedCount,
                    totalYield);
                return true;
            }

            message = string.IsNullOrEmpty(lastFailure)
                ? "No attached instruments have uncollected experiments in this situation."
                : lastFailure;
            return false;
        }

        public static double BankRecoveredRocketScience(Rocket rocket, out int bankedCount, bool requireActiveControl = false)
        {
            bankedCount = 0;
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;

            try { CareerSnapshotManager.TryStabilizePostRevertPodsIfNeeded(); } catch { }

            bool hasControlOrPod = requireActiveControl ? HasValidControl(rocket) : HasRecoverableCommandPod(rocket);
            if (!hasControlOrPod)
            {
                int wiped;
                ClearPendingScienceOnRocket(rocket, out wiped);
                return 0;
            }

            double totalBanked = 0;
            foreach (Part p in rocket.partHolder.parts)
            {
                var entries = ParsePendingEntries(p);
                if (entries.Count == 0) continue;

                foreach (string entry in entries)
                {
                    string body, sit, instId, expKey;
                    double storedAmt;
                    bool storedRep;
                    if (!TryParsePendingEntry(entry, out body, out sit, out storedAmt, out storedRep, out instId, out expKey))
                        continue;

                    bool dummyRep;
                    int dummyIdx, dummyMax;
                    double actualYield = CalculateYield(expKey, body, sit, instId, 0, out dummyRep, out dummyIdx, out dummyMax);
                    if (actualYield > 0)
                    {
                        AddScience(actualYield);
                        MarkExperimentRecovered(expKey);
                        totalBanked += actualYield;
                        bankedCount++;
                    }
                }

                StripPendingScience(p);
            }

            try { CareerSnapshotManager.NotifyPodStateMutatedByGameplay(); } catch { }
            return Math.Round(totalBanked, 1);
        }

        public static double BankCapturedPendingEntries(IEnumerable<PendingExperimentSnapshot> entries, out int bankedCount)
        {
            bankedCount = 0;
            if (entries == null) return 0;

            double totalBanked = 0;
            foreach (PendingExperimentSnapshot item in entries)
            {
                if (string.IsNullOrEmpty(item.ExperimentKey) || string.IsNullOrEmpty(item.BodyName) || string.IsNullOrEmpty(item.SituationKey))
                    continue;

                bool dummyRep;
                int dummyIdx, dummyMax;
                double actualYield = CalculateYield(item.ExperimentKey, item.BodyName, item.SituationKey, item.InstrumentId, 0, out dummyRep, out dummyIdx, out dummyMax);
                if (actualYield > 0)
                {
                    AddScience(actualYield);
                    MarkExperimentRecovered(item.ExperimentKey);
                    totalBanked += actualYield;
                    bankedCount++;
                }
            }

            try { CareerSnapshotManager.NotifyPodStateMutatedByGameplay(); } catch { }
            return Math.Round(totalBanked, 1);
        }
    }
}
