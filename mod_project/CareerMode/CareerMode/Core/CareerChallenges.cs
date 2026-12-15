using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Logs;
using SFS.Stats;
using SFS.UI;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Career Missions registry (upgraded from Hub Challenges):
    /// - Full solar-system one-time milestone missions.
    /// - Repeatable return contracts with scaled diminishing rewards stored in CareerState.
    /// - Fixed Moon Tour & Mars Grand Tour steps backed by PodLedger.
    /// - Anti-docking-loophole Step_PodToken requiring an intact pod or manual in-flight transfer.
    /// </summary>
    public static class CareerChallenges
    {
        private const string PaidPrefix = "__ch:";
        private const string RepMissionPrefix = "__mrep:";
        private static readonly HashSet<Challenge> decorated = new HashSet<Challenge>();

        private static readonly Dictionary<string, RepeatableMissionConfig> DefaultRepeatables =
            new Dictionary<string, RepeatableMissionConfig>(StringComparer.Ordinal)
        {
            {
                "Career_Rep_Lunar_Orbit", new RepeatableMissionConfig
                {
                    Title = "Lunar Telemetry Return",
                    Description = "Orbit the Moon with an active pod and return safely to Earth.",
                    Planet = "Moon", Situation = "orbit", RewardK = 140.0, MaxRepeats = 6, Decay = 0.75
                }
            },
            {
                "Career_Rep_Lunar_Sample", new RepeatableMissionConfig
                {
                    Title = "Lunar Core Sample Contract",
                    Description = "Land on the Moon and return physical samples safely to Earth.",
                    Planet = "Moon", Situation = "landed", RewardK = 220.0, MaxRepeats = 6, Decay = 0.78
                }
            },
            {
                "Career_Rep_Mars_Orbit", new RepeatableMissionConfig
                {
                    Title = "Mars Orbital Survey Return",
                    Description = "Orbit Mars and return telemetry data safely to Earth.",
                    Planet = "Mars", Situation = "orbit", RewardK = 360.0, MaxRepeats = 5, Decay = 0.78
                }
            },
            {
                "Career_Rep_Mars_Sample", new RepeatableMissionConfig
                {
                    Title = "Mars Sample Return Contract",
                    Description = "Land on Mars and return Martian surface samples safely to Earth.",
                    Planet = "Mars", Situation = "landed", RewardK = 580.0, MaxRepeats = 5, Decay = 0.80
                }
            },
            {
                "Career_Rep_Venus_Atmo", new RepeatableMissionConfig
                {
                    Title = "Venus Aeroprobe Return",
                    Description = "Orbit Venus and return atmospheric data safely to Earth.",
                    Planet = "Venus", Situation = "orbit", RewardK = 340.0, MaxRepeats = 4, Decay = 0.78
                }
            },
            {
                "Career_Rep_Ceres_Sample", new RepeatableMissionConfig
                {
                    Title = "Ceres Regolith Return",
                    Description = "Land on Ceres and return dwarf-planet samples safely to Earth.",
                    Planet = "Ceres", Situation = "landed", RewardK = 640.0, MaxRepeats = 4, Decay = 0.80
                }
            },
            {
                "Career_Rep_Europa_Survey", new RepeatableMissionConfig
                {
                    Title = "Europa Ice Survey Return",
                    Description = "Orbit Europa and return telemetry safely to Earth.",
                    Planet = "Europa", Situation = "orbit", RewardK = 760.0, MaxRepeats = 4, Decay = 0.82
                }
            },
            {
                "Career_Rep_Titan_Sample", new RepeatableMissionConfig
                {
                    Title = "Titan Hydrocarbon Return",
                    Description = "Land on Titan and return cryogenic samples safely to Earth.",
                    Planet = "Titan", Situation = "landed", RewardK = 1050.0, MaxRepeats = 4, Decay = 0.82
                }
            },
        };

        public static Dictionary<string, RepeatableMissionConfig> GetRepeatableConfigs()
        {
            if (CareerMod.Data != null && CareerMod.Data.Economy != null &&
                CareerMod.Data.Economy.RepeatableMissions != null &&
                CareerMod.Data.Economy.RepeatableMissions.Count > 0)
            {
                return CareerMod.Data.Economy.RepeatableMissions;
            }
            return DefaultRepeatables;
        }

        public static bool IsRepeatableMission(string id)
        {
            return !string.IsNullOrEmpty(id) && GetRepeatableConfigs().ContainsKey(id);
        }

        public static int GetMissionRepeatCount(string id)
        {
            if (string.IsNullOrEmpty(id) || CareerState.main == null ||
                CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return 0;

            string prefix = RepMissionPrefix + id + ":";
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

        public static void IncrementMissionRepeatCount(string id)
        {
            if (string.IsNullOrEmpty(id) || CareerState.main == null || CareerState.main.state == null)
                return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();

            var list = CareerState.main.state.unlocked_Upgrades;
            int next = GetMissionRepeatCount(id) + 1;
            string prefix = RepMissionPrefix + id + ":";
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(prefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            list.Add(prefix + next.ToString(CultureInfo.InvariantCulture));
        }

        public static double GetRepeatableNextRewardK(string id)
        {
            RepeatableMissionConfig cfg;
            if (!GetRepeatableConfigs().TryGetValue(id, out cfg) || cfg == null)
                return 0;

            int done = GetMissionRepeatCount(id);
            if (cfg.MaxRepeats > 0 && done >= cfg.MaxRepeats)
                return 0;

            double decay = cfg.Decay > 0.05 && cfg.Decay <= 1.0 ? cfg.Decay : 0.78;
            return Math.Max(10.0, Math.Round(cfg.RewardK * Math.Pow(decay, done), 1));
        }

        public class Step_VisitSOI : ChallengeStep
        {
            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                return a != null && a.planet == planet;
            }
        }

        public class Step_AnyOrbit : ChallengeStep
        {
            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                if (a == null || a.planet != planet || recorder == null || recorder.tracker == null)
                    return false;
                var st = recorder.tracker.state_Orbit;
                return st == StatsRecorder.Tracker.State_Orbit.Low ||
                       st == StatsRecorder.Tracker.State_Orbit.High ||
                       st == StatsRecorder.Tracker.State_Orbit.Trans;
            }
        }

        public class Step_AtmoEntry : ChallengeStep
        {
            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                return a != null && a.planet == planet && planet != null &&
                       planet.HasAtmospherePhysics && planet.IsInsideAtmosphere(a.position);
            }
        }

        public class Step_AtmoZone : ChallengeStep
        {
            public bool Upper;

            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                if (a == null || a.planet != planet || planet == null ||
                    !planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(a.position))
                    return false;

                double agl = ScienceSystem.GetAgl(a);
                double speed = a.velocity.magnitude;
                if (ScienceSystem.IsGrounded(agl, speed)) return false;

                double minAgl = ScienceSystem.GetMinAtmoAltitude(planet);
                if (agl < minAgl) return false;

                double split = ScienceSystem.GetUpperAtmoAltitude(planet);
                return Upper ? agl >= split : agl < split;
            }
        }

        public class Step_PodToken : ChallengeStep
        {
            public string RequiredToken;

            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                if (recorder == null || string.IsNullOrEmpty(RequiredToken)) return false;
                Rocket rocket = recorder.GetComponent<Rocket>() ?? recorder.GetComponentInParent<Rocket>();
                return rocket != null && ScienceSystem.HasValidControl(rocket) && PodLedger.RocketHasToken(rocket, RequiredToken);
            }
        }

        public class Step_MoonTourFixed : ChallengeStep
        {
            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                if (recorder == null) return false;
                Rocket rocket = recorder.GetComponent<Rocket>() ?? recorder.GetComponentInParent<Rocket>();
                if (rocket == null || !ScienceSystem.HasValidControl(rocket)) return false;
                int sites = PodLedger.GetRocketMaxMoonTourSites(rocket);
                progressData = sites + "/3 sites";
                return sites >= 3;
            }
        }

        public class Step_MarsTourFixed : ChallengeStep
        {
            public override bool IsCompleted(Location a, StatsRecorder recorder, ref string progressData)
            {
                if (recorder == null) return false;
                Rocket rocket = recorder.GetComponent<Rocket>() ?? recorder.GetComponentInParent<Rocket>();
                if (rocket == null || !ScienceSystem.HasValidControl(rocket)) return false;
                int count = PodLedger.GetRocketBestMarsGrandTourCount(rocket);
                progressData = count + "/3 Mars-system bodies";
                return count >= 3;
            }
        }

        private static Planet FindPlanet(string codeName)
        {
            if (Base.planetLoader == null || Base.planetLoader.planets == null) return null;
            Planet p;
            if (Base.planetLoader.planets.TryGetValue(codeName, out p)) return p;
            foreach (var kv in Base.planetLoader.planets)
            {
                if (string.Equals(kv.Key, codeName, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
                if (kv.Value != null && string.Equals(kv.Value.codeName, codeName, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }

        private static Sprite PickIcon(Func<ResourcesLoader.ChallengeIcons, Sprite> getter)
        {
            if (ResourcesLoader.main == null || ResourcesLoader.main.challengeIcons == null) return null;
            var icons = ResourcesLoader.main.challengeIcons;
            try
            {
                return getter(icons) ?? icons.icon_Reach_Orbit ?? icons.icon_Capture ?? icons.icon_Orbit_High;
            }
            catch
            {
                return icons.icon_Reach_Orbit ?? icons.icon_Capture ?? icons.icon_Orbit_High;
            }
        }

        private static void AddCustom(
            List<Challenge> list,
            HashSet<string> existingIds,
            int priority,
            string id,
            string planetName,
            Func<ResourcesLoader.ChallengeIcons, Sprite> iconGetter,
            string title,
            Func<string> descGetter,
            SFS.Logs.Difficulty difficulty,
            bool returnSafely,
            Func<Planet, ChallengeStep> stepFactory)
        {
            if (existingIds.Contains(id)) return;
            Planet owner = FindPlanet(planetName);
            if (owner == null) return;

            ChallengeStep step = stepFactory(owner);
            if (step == null) return;

            var c = new Challenge(
                priority,
                id,
                owner,
                PickIcon(iconGetter),
                () => title,
                descGetter,
                difficulty,
                returnSafely,
                new List<ChallengeStep> { step });

            list.Add(c);
            existingIds.Add(id);
        }

        private static void SetChallengeSteps(Challenge c, List<ChallengeStep> steps)
        {
            var sf = AccessTools.Field(typeof(Challenge), "steps");
            if (sf != null) { sf.SetValue(c, steps); return; }
            var sp = AccessTools.Property(typeof(Challenge), "steps");
            if (sp != null && sp.CanWrite) sp.SetValue(c, steps, null);
        }

        private static void PatchBrokenTourChallenges(List<Challenge> list)
        {
            Planet moon = FindPlanet("Moon");
            Planet mars = FindPlanet("Mars");

            foreach (Challenge c in list)
            {
                if (c == null) continue;
                try
                {
                    if (c.id == "Moon_Tour" && moon != null)
                        SetChallengeSteps(c, new List<ChallengeStep> { new Step_MoonTourFixed { planet = moon } });
                    else if (c.id == "Mars_Tour" && mars != null)
                        SetChallengeSteps(c, new List<ChallengeStep> { new Step_MarsTourFixed { planet = mars } });
                }
                catch (Exception e)
                {
                    CareerLog.Warn("Could not override steps for " + c.id + ": " + e.Message);
                }
            }
        }

        public static void ClearSessionState()
        {
            decorated.Clear();
        }

        public static void AppendCustomChallenges(List<Challenge> list)
        {
            if (list == null) return;
            if (!CareerSafe.IsCareerActive()) return;

            PatchBrokenTourChallenges(list);

            var existingIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (Challenge c in list)
            {
                if (c != null && !string.IsNullOrEmpty(c.id))
                    existingIds.Add(c.id);
            }

            // Early Earth Atmospheric Milestones (Lower & Upper Atmosphere)
            AddCustom(list, existingIds, 35, "Career_Earth_Lower_Atmo", "Earth", i => i.icon_Capture,
                "Earth Lower Atmosphere Flight", () => "Fly through Earth's lower atmosphere above 5 km AGL.",
                SFS.Logs.Difficulty.Easy, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 38, "Career_Earth_Upper_Atmo", "Earth", i => i.icon_Reach_Orbit,
                "Earth Upper Atmosphere Flight", () => "Climb into Earth's upper atmosphere.",
                SFS.Logs.Difficulty.Easy, false, p => new Step_AtmoZone { planet = p, Upper = true });

            // One-time milestone missions across the solar system (return missions backed by per-pod PodLedger tokens)
            AddCustom(list, existingIds, 110, "Career_Moon_Flyby", "Moon", i => i.icon_Capture,
                "Lunar Flyby", () => "Enter the Moon's sphere of influence.",
                SFS.Logs.Difficulty.Easy, false, p => new Step_VisitSOI { planet = p });

            AddCustom(list, existingIds, 115, "Career_Moon_Return", "Moon", i => i.icon_MannedLanding,
                "Lunar Sample Return", () => "Land a controlled pod on the Moon and return it (or transferred sample) safely to Earth.",
                SFS.Logs.Difficulty.Medium, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Moon_Return" });

            AddCustom(list, existingIds, 130, "Career_Mars_Flyby", "Mars", i => i.icon_Capture,
                "Mars Reconnaissance", () => "Enter Mars's sphere of influence.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_VisitSOI { planet = p });

            AddCustom(list, existingIds, 132, "Career_Mars_Upper_Atmo", "Mars", i => i.icon_Capture,
                "Mars Upper Atmosphere Aerobrake", () => "Enter Mars's upper atmosphere.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 133, "Career_Mars_Lower_Atmo", "Mars", i => i.icon_Capture,
                "Mars Lower Atmosphere Entry", () => "Descend into Mars's lower atmosphere.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 135, "Career_Mars_Orbit_Return", "Mars", i => i.icon_Reach_Orbit,
                "Mars Orbit & Return", () => "Achieve orbit around Mars and return safely to Earth.",
                SFS.Logs.Difficulty.Hard, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Mars_Orbit_Return" });

            AddCustom(list, existingIds, 138, "Career_Mars_Sample_Return", "Mars", i => i.icon_MannedLanding,
                "Mars Sample Return", () => "Land on Mars and return Martian surface samples safely to Earth.",
                SFS.Logs.Difficulty.Hard, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Mars_Sample_Return" });

            AddCustom(list, existingIds, 139, "Career_Venus_Atmo", "Venus", i => i.icon_Capture,
                "Venus Upper Atmosphere Probe", () => "Dive into Venus's dense upper atmosphere.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 139, "Career_Venus_Lower_Atmo", "Venus", i => i.icon_Capture,
                "Venus Lower Atmosphere Dive", () => "Descend deep into Venus's lower atmosphere.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 140, "Career_Venus_Orbit", "Venus", i => i.icon_Reach_Orbit,
                "Venus Orbiter", () => "Enter a stable orbit around Venus.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 145, "Career_Mercury_Orbit", "Mercury", i => i.icon_Reach_Orbit,
                "Mercury Messenger", () => "Enter a stable orbit around Mercury.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 150, "Career_Ceres_Orbit", "Ceres", i => i.icon_Reach_Orbit,
                "Dawn at Ceres", () => "Enter orbit around dwarf planet Ceres.",
                SFS.Logs.Difficulty.Medium, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 155, "Career_Ceres_Return", "Ceres", i => i.icon_MannedLanding,
                "Ceres Sample Return", () => "Land on Ceres and return safely to Earth.",
                SFS.Logs.Difficulty.Hard, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Ceres_Return" });

            AddCustom(list, existingIds, 158, "Career_Jupiter_Flyby", "Jupiter", i => i.icon_Capture,
                "Jupiter Pioneer Flyby", () => "Enter Jupiter's sphere of influence.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_VisitSOI { planet = p });

            AddCustom(list, existingIds, 159, "Career_Jupiter_Upper_Atmo", "Jupiter", i => i.icon_Capture,
                "Jupiter Upper Atmosphere Skim", () => "Sample Jupiter's upper atmosphere.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 159, "Career_Jupiter_Lower_Atmo", "Jupiter", i => i.icon_Capture,
                "Jupiter Lower Atmosphere Dive", () => "Plunge into Jupiter's deep lower atmosphere.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 160, "Career_Jupiter_Orbit", "Jupiter", i => i.icon_Orbit_High,
                "Juno at Jupiter", () => "Enter a stable orbit around Jupiter.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 165, "Career_Jovian_Moon_Orbit", "Europa", i => i.icon_Capture,
                "Europa Ocean Surveyor", () => "Enter a stable orbit around Europa.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 170, "Career_Saturn_Orbit", "Saturn", i => i.icon_Orbit_High,
                "Cassini at Saturn", () => "Enter a stable orbit around Saturn.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 171, "Career_Saturn_Upper_Atmo", "Saturn", i => i.icon_Capture,
                "Saturn Upper Atmosphere Skim", () => "Sample Saturn's upper atmosphere.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 172, "Career_Saturn_Lower_Atmo", "Saturn", i => i.icon_Capture,
                "Saturn Lower Atmosphere Dive", () => "Plunge into Saturn's deep lower atmosphere.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 175, "Career_Titan_Orbit", "Titan", i => i.icon_Reach_Orbit,
                "Titan Atmospheric Orbiter", () => "Enter orbit around Titan.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 177, "Career_Titan_Upper_Atmo", "Titan", i => i.icon_Capture,
                "Titan Upper Haze Probe", () => "Enter Titan's upper nitrogen-methane atmosphere.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 178, "Career_Titan_Lower_Atmo", "Titan", i => i.icon_Capture,
                "Titan Lower Atmosphere Descent", () => "Descend through Titan's dense lower atmosphere.",
                SFS.Logs.Difficulty.Hard, false, p => new Step_AtmoZone { planet = p, Upper = false });

            AddCustom(list, existingIds, 180, "Career_Titan_Return", "Titan", i => i.icon_MannedLanding,
                "Titan Expedition Return", () => "Land on Titan and return safely to Earth.",
                SFS.Logs.Difficulty.Extreme, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Titan_Return" });

            AddCustom(list, existingIds, 185, "Career_Uranus_Orbit", "Uranus", i => i.icon_Orbit_High,
                "Ice Giant Explorer: Uranus", () => "Enter a stable orbit around Uranus.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 186, "Career_Uranus_Upper_Atmo", "Uranus", i => i.icon_Capture,
                "Uranus Upper Atmosphere Skim", () => "Sample Uranus's upper atmosphere.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 190, "Career_Neptune_Orbit", "Neptune", i => i.icon_Orbit_High,
                "Ice Giant Explorer: Neptune", () => "Enter a stable orbit around Neptune.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 191, "Career_Neptune_Upper_Atmo", "Neptune", i => i.icon_Capture,
                "Neptune Upper Atmosphere Skim", () => "Sample Neptune's upper atmosphere.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AtmoZone { planet = p, Upper = true });

            AddCustom(list, existingIds, 195, "Career_Pluto_Orbit", "Pluto", i => i.icon_Reach_Orbit,
                "New Horizons at Pluto", () => "Enter a stable orbit around Pluto.",
                SFS.Logs.Difficulty.Extreme, false, p => new Step_AnyOrbit { planet = p });

            AddCustom(list, existingIds, 200, "Career_Pluto_Return", "Pluto", i => i.icon_MannedLanding,
                "Pluto Sample Return", () => "Land on Pluto and return safely to Earth.",
                SFS.Logs.Difficulty.Extreme, true, p => new Step_PodToken { planet = p, RequiredToken = "ret:Career_Pluto_Return" });

            // Repeatable return contracts (tracked per-pod, atomic transfer on dock, scaled payout per recovery)
            int repPriority = 300;
            foreach (var kv in GetRepeatableConfigs())
            {
                string repId = kv.Key;
                RepeatableMissionConfig cfg = kv.Value;
                if (cfg == null) continue;
                string capturedId = repId;
                RepeatableMissionConfig capturedCfg = cfg;
                Func<ResourcesLoader.ChallengeIcons, Sprite> icon = cfg.Situation == "landed"
                    ? (Func<ResourcesLoader.ChallengeIcons, Sprite>)(i => i.icon_MannedLanding)
                    : (i => i.icon_Reach_Orbit);

                AddCustom(
                    list,
                    existingIds,
                    repPriority++,
                    repId,
                    cfg.Planet,
                    icon,
                    "[Repeatable] " + cfg.Title,
                    () =>
                    {
                        int done = GetMissionRepeatCount(capturedId);
                        double nextK = GetRepeatableNextRewardK(capturedId);
                        string status = (capturedCfg.MaxRepeats > 0 && done >= capturedCfg.MaxRepeats)
                            ? string.Format(" [Completed {0}/{1} • Maxed]", done, capturedCfg.MaxRepeats)
                            : string.Format(" [Repeatable {0}/{1} • Next: +{2}]", done, capturedCfg.MaxRepeats, CareerEconomy.FormatFunds(nextK));
                        return (capturedCfg.Description ?? "") + status;
                    },
                    SFS.Logs.Difficulty.Medium,
                    true,
                    p => new Step_PodToken { planet = p, RequiredToken = "rep:" + capturedId });
            }

            DecorateDescriptions(list);
            list.Sort((a, b) => a.displayPriority.CompareTo(b.displayPriority));
        }

        public static void DecorateDescriptions(List<Challenge> list)
        {
            if (list == null) return;
            foreach (Challenge c in list)
            {
                if (c == null || decorated.Contains(c)) continue;
                decorated.Add(c);
                if (IsRepeatableMission(c.id)) continue;

                double rewardK = CareerEconomy.GetChallengeRewardK(c.id);
                if (rewardK <= 0 || c.description == null) continue;

                Func<string> orig = c.description;
                string tag = " [+" + CareerEconomy.FormatFunds(rewardK) + "]";
                c.description = () =>
                {
                    string text = orig != null ? orig() : "";
                    if (text != null && text.Contains(tag)) return text;
                    return (text ?? "") + tag;
                };
            }
        }

        public static void SyncRepeatableCompletionFlags()
        {
            if (LogManager.main == null || LogManager.main.completeChallenges == null) return;
            foreach (var kv in GetRepeatableConfigs())
            {
                int done = GetMissionRepeatCount(kv.Key);
                int max = kv.Value != null ? kv.Value.MaxRepeats : 5;
                if (max <= 0 || done < max)
                    LogManager.main.completeChallenges.Remove(kv.Key);
                else if (!LogManager.main.completeChallenges.Contains(kv.Key))
                    LogManager.main.completeChallenges.Add(kv.Key);
            }
        }

        public static void AwardNewlyCompletedChallenges()
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (LogManager.main == null || LogManager.main.completeChallenges == null) return;
            if (CareerState.main == null || CareerState.main.state == null) return;

            var upgrades = CareerState.main.state.unlocked_Upgrades;
            if (upgrades == null)
            {
                upgrades = new List<string>();
                CareerState.main.state.unlocked_Upgrades = upgrades;
            }

            // Copy list to safely strip un-maxed repeatable IDs from completeChallenges
            var completedSnapshot = new List<string>(LogManager.main.completeChallenges);
            foreach (string id in completedSnapshot)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (IsRepeatableMission(id)) continue; // Repeatable missions pay per recovered pod token in RecoveryPatches

                string marker = PaidPrefix + id;
                if (upgrades.Contains(marker)) continue;

                upgrades.Add(marker);
                double rewardK = CareerEconomy.GetChallengeRewardK(id);
                if (rewardK > 0)
                {
                    CareerState.main.RewardFunds(rewardK);
                    string title = id;
                    if (Base.worldBase.challenges != null && Base.worldBase.challenges.ContainsKey(id))
                    {
                        var ch = Base.worldBase.challenges[id];
                        if (ch != null && ch.title != null) title = ch.title();
                    }

                    string msg = "Mission Complete: " + title + " (+" + CareerEconomy.FormatFunds(rewardK) + ")";
                    CareerLog.Info(msg);
                    if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                }
            }

            SyncRepeatableCompletionFlags();
        }
    }
}
