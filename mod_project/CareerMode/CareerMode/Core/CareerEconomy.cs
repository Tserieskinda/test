using System;
using System.Collections.Generic;
using System.Globalization;
using CareerMode.Patches;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.World;

namespace CareerMode.Core
{
    /// <summary>
    /// Handles Career Mode currency formatting, starting funds initialization,
    /// per-part / per-rocket launch cost calculation, and Earth recovery refunds.
    /// Funds inside CareerState.main.state.funds are stored in thousands of dollars (k$),
    /// matching SFS's Units.ToFundsString convention.
    /// </summary>
    public static class CareerEconomy
    {
        private const string InitMarker = "__career:init";

        public static double StartingFundsK =>
            CareerMod.Data != null && CareerMod.Data.Economy != null && CareerMod.Data.Economy.StartingFundsK > 0
                ? CareerMod.Data.Economy.StartingFundsK
                : 200.0;

        public static double GetChallengeRewardK(string challengeId)
        {
            if (string.IsNullOrEmpty(challengeId)) return 0;
            var econ = CareerMod.Data != null ? CareerMod.Data.Economy : null;
            if (econ != null && econ.ChallengeRewardsK != null)
            {
                double val;
                if (econ.ChallengeRewardsK.TryGetValue(challengeId, out val) && val > 0)
                    return val;
            }

            // Fallback based on challenge prefix if a planet pack or SFS 1.7 adds new challenges
            if (challengeId.StartsWith("Land_", StringComparison.OrdinalIgnoreCase))
                return 350.0;
            if (challengeId.StartsWith("Reach_", StringComparison.OrdinalIgnoreCase))
                return 60.0;
            if (challengeId.IndexOf("Orbit", StringComparison.OrdinalIgnoreCase) >= 0)
                return 160.0;
            if (challengeId.IndexOf("Return", StringComparison.OrdinalIgnoreCase) >= 0)
                return 320.0;
            return 0;
        }

        public static void EnsureInitialized()
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (CareerState.main == null || CareerState.main.state == null) return;

            var state = CareerState.main.state;
            if (state.unlocked_Upgrades == null)
                state.unlocked_Upgrades = new List<string>();

            if (!state.unlocked_Upgrades.Contains(InitMarker))
            {
                bool hasExistingProgress = (state.unlocked_Parts != null && state.unlocked_Parts.Count > 0) ||
                                           state.unlocked_Upgrades.Count > 0;
                state.unlocked_Upgrades.Add(InitMarker);
                if (!hasExistingProgress)
                {
                    state.funds = StartingFundsK;
                    CareerLog.Info("Initialized new Career save with starting funds: " + FormatFunds(state.funds));
                }
            }
        }

        public static string FormatFunds(double fundsK)
        {
            double dollars = Math.Round(fundsK * 1000.0);
            if (dollars < 0) return "-$" + Math.Abs(dollars).ToString("N0", CultureInfo.InvariantCulture);
            return "$" + dollars.ToString("N0", CultureInfo.InvariantCulture);
        }

        public static double GetPartCostK(Part part)
        {
            if (part == null) return 0;

            TreeInjector.EnsureBuilt();

            string variantId;
            if (TechTreePatches.TryGetVariantId(part, out variantId))
            {
                double costK;
                if (TreeInjector.TryGetVariantCostK(variantId, out costK) && costK >= 0)
                    return costK;
            }

            double fallback;
            if (TreeInjector.TryGetPartCostFallback(part, out fallback) && fallback >= 0)
                return fallback;

            // Mass-based fallback so custom/unpriced parts cannot be launched for $0 free
            double mass = 1.0;
            try
            {
                if (!ReferenceEquals(part.mass, null) && part.mass.Value > 0.01)
                    mass = part.mass.Value;
            }
            catch { }
            return Math.Max(0.8, Math.Round(mass * 2.0, 1));
        }

        public static double GetRocketCostK(IEnumerable<Part> parts)
        {
            if (parts == null) return 0;
            double total = 0;
            foreach (Part p in parts)
                total += GetPartCostK(p);
            return Math.Round(total, 3);
        }

        public static double GetRecoveryRefundRate(Location loc, out bool atSpaceCenter)
        {
            atSpaceCenter = false;
            if (loc == null || loc.planet == null) return 0;

            var sc = Base.planetLoader != null ? Base.planetLoader.spaceCenter : null;
            if (sc == null || sc.Planet == null || loc.planet != sc.Planet)
                return CareerMod.Data != null && CareerMod.Data.Economy != null && CareerMod.Data.Economy.RecoveryRefund != null
                    ? CareerMod.Data.Economy.RecoveryRefund.OtherBody
                    : 0.0;

            double dist = (loc.position - sc.LaunchPadLocation.position).magnitude;
            atSpaceCenter = dist <= 5000.0;

            if (CareerMod.Data != null && CareerMod.Data.Economy != null && CareerMod.Data.Economy.RecoveryRefund != null)
            {
                return atSpaceCenter
                    ? CareerMod.Data.Economy.RecoveryRefund.AtSpaceCenter
                    : CareerMod.Data.Economy.RecoveryRefund.ElsewhereOnEarth;
            }

            return atSpaceCenter ? 0.90 : 0.65;
        }

        public static double GetRocketRecoveryRefundK(Rocket rocket, Location loc, out double rate, out bool atSpaceCenter, out double rawValueK)
        {
            rawValueK = 0;
            rate = GetRecoveryRefundRate(loc, out atSpaceCenter);
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;

            rawValueK = GetRocketCostK(rocket.partHolder.parts);
            return Math.Round(rawValueK * rate, 3);
        }
    }
}
