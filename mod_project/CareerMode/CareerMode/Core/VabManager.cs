using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using SFS;
using SFS.Builds;
using SFS.Career;

namespace CareerMode.Core
{
    /// <summary>
    /// Manages the 5-tier VAB rocket part-count upgrade path (10 -> 20 -> 35 -> 60 -> Unlimited)
    /// stored inside CareerState.unlocked_Upgrades ("__vab:tier:X") so it saves/reverts atomically.
    /// </summary>
    public static class VabManager
    {
        private const string TierPrefix = "__vab:tier:";

        private static readonly List<VabLevel> DefaultLevels = new List<VabLevel>
        {
            new VabLevel { Level = 1, Name = "Starter Assembly Pad", MaxParts = 10, UpgradeCostK = 0 },
            new VabLevel { Level = 2, Name = "Small Assembly Hangar", MaxParts = 20, UpgradeCostK = 250 },
            new VabLevel { Level = 3, Name = "Orbital Integration Bay", MaxParts = 35, UpgradeCostK = 750 },
            new VabLevel { Level = 4, Name = "Heavy Launch Complex", MaxParts = 60, UpgradeCostK = 2200 },
            new VabLevel { Level = 5, Name = "Deep-Space Mega-VAB", MaxParts = -1, UpgradeCostK = 6000 },
        };

        public static List<VabLevel> GetLevels()
        {
            if (CareerMod.Data != null && CareerMod.Data.Economy != null &&
                CareerMod.Data.Economy.VabLevels != null && CareerMod.Data.Economy.VabLevels.Count > 0)
            {
                var copy = new List<VabLevel>(CareerMod.Data.Economy.VabLevels);
                copy.Sort((a, b) => a.Level.CompareTo(b.Level));
                return copy;
            }
            return DefaultLevels;
        }

        public static int GetCurrentLevel()
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return 1;

            int best = 1;
            foreach (string entry in CareerState.main.state.unlocked_Upgrades)
            {
                if (entry != null && entry.StartsWith(TierPrefix, StringComparison.Ordinal))
                {
                    int lvl;
                    if (int.TryParse(entry.Substring(TierPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out lvl))
                    {
                        if (lvl > best) best = lvl;
                    }
                }
            }

            List<VabLevel> levels = GetLevels();
            int maxLvl = levels.Count > 0 ? levels[levels.Count - 1].Level : 5;
            if (best < 1) best = 1;
            if (best > maxLvl) best = maxLvl;
            return best;
        }

        public static VabLevel GetLevelInfo(int level)
        {
            List<VabLevel> levels = GetLevels();
            foreach (VabLevel v in levels)
                if (v != null && v.Level == level) return v;
            return levels.Count > 0 ? levels[0] : DefaultLevels[0];
        }

        public static VabLevel GetCurrentLevelInfo()
        {
            return GetLevelInfo(GetCurrentLevel());
        }

        public static VabLevel GetNextLevelInfo()
        {
            int cur = GetCurrentLevel();
            foreach (VabLevel v in GetLevels())
            {
                if (v != null && v.Level > cur)
                    return v;
            }
            return null;
        }

        public static int GetMaxParts()
        {
            VabLevel info = GetCurrentLevelInfo();
            if (info == null || info.MaxParts <= 0) return int.MaxValue;
            return info.MaxParts;
        }

        public static bool IsPartCountAllowed(int partCount, out int maxParts)
        {
            maxParts = GetMaxParts();
            return partCount <= maxParts;
        }

        public static string FormatMaxParts(int maxParts)
        {
            return (maxParts <= 0 || maxParts >= int.MaxValue / 2) ? "Unlimited" : (maxParts + " parts");
        }

        public static string FormatCapShort(int maxParts)
        {
            return (maxParts <= 0 || maxParts >= int.MaxValue / 2) ? "Unlimited" : maxParts.ToString(CultureInfo.InvariantCulture);
        }

        public static void SetLevel(int level)
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();

            var list = CareerState.main.state.unlocked_Upgrades;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(TierPrefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            list.Add(TierPrefix + Math.Max(1, level).ToString(CultureInfo.InvariantCulture));
        }

        public static bool TryUpgradeNext(out string message)
        {
            if (!CareerSafe.IsCareerActive())
            {
                message = "Available in Career Mode only.";
                return false;
            }

            CareerEconomy.EnsureInitialized();
            if (CareerState.main == null || CareerState.main.state == null)
            {
                message = "Career state not ready.";
                return false;
            }

            VabLevel next = GetNextLevelInfo();
            if (next == null)
            {
                message = "VAB is already at maximum tier!";
                return false;
            }

            double have = CareerState.main.state.funds;
            if (have + 0.001 < next.UpgradeCostK)
            {
                message = "Need " + CareerEconomy.FormatFunds(next.UpgradeCostK - have) + " more to upgrade VAB.";
                return false;
            }

            CareerState.main.TryBuy(next.UpgradeCostK, null);
            SetLevel(next.Level);
            PersistIfPossible();

            string name = string.IsNullOrEmpty(next.Name) ? ("Tier " + next.Level) : next.Name;
            message = string.Format("VAB Upgraded to Tier {0} ({1}): {2}!",
                next.Level, name, FormatMaxParts(next.MaxParts));
            CareerLog.Info(message);
            return true;
        }

        public static void PersistIfPossible()
        {
            CareerSafe.SaveCareerPersistentState("VabUpgrade", recordSnapshot: true, markHubOrBuildAuthoritative: true);
        }
    }
}
