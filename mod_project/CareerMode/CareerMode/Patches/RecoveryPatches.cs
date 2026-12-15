using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Logs;
using SFS.Parts;
using SFS.Stats;
using SFS.Translations;
using SFS.UI;
using SFS.World;
using UnityEngine;
using UnityEngine.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// Handles Earth recovery payouts & UI summaries in Career Mode:
    /// - Shows Total Funds Acquired (hardware refund + missions/challenges + repeatables) AND
    ///   Total Science Acquired directly on the "Completed Challenges:" screen AND inside "Mission Log".
    /// - Credits hardware refunds, banks pending science on recovered command pods (plus eligible Earth Return landing science),
    ///   verifies Moon Tour / Mars Grand Tour, and pays repeatable contracts once per recovered craft.
    /// - Captures a pre-teardown snapshot when EndMissionMenu opens and executes payout in SaveLogsAndRewardFunds.Prefix
    ///   (with Postfix/Complete fallbacks) so SFS part destruction or repeated recoveries in World_PC never drop science.
    /// </summary>
    internal static class RecoveryPatches
    {
        private const BindingFlags AllFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private sealed class RecoverySession
        {
            public int SessionId;
            public EndMissionMenu Menu;
            public Rocket Rocket;
            public int RocketInstanceId;
            public bool Recovered;
            public bool Paid;
            public bool HasCommandPod;
            public double RefundK;
            public double Rate;
            public bool AtSpaceCenter;
            public bool EarthReturnEligible;
            public List<ScienceSystem.PendingExperimentSnapshot> PendingEntries = new List<ScienceSystem.PendingExperimentSnapshot>();
            public PodLedger.RocketLedgerSnapshot LedgerSnap;
            public readonly HashSet<int> ProtectedPartIds = new HashSet<int>();
        }

        private static RecoverySession activeSession;
        private static int nextSessionId;
        private static bool isCompletingRecovery;
        private static float recentRecoveryProtectUntilRealtime = -100f;

        public static void ResetForScene()
        {
            activeSession = null;
            isCompletingRecovery = false;
            recentRecoveryProtectUntilRealtime = -100f;
        }

        public static bool IsUnpaidRecoveryMenuOpen()
        {
            return activeSession != null &&
                   activeSession.Recovered &&
                   !activeSession.Paid &&
                   activeSession.Menu != null &&
                   activeSession.Menu.gameObject != null &&
                   activeSession.Menu.gameObject.activeInHierarchy;
        }

        public static void FlushUnpaidConsumedRecoveryBeforeSceneExit()
        {
            if (!CareerSafe.IsCareerActive()) return;
            if (activeSession == null || !activeSession.Recovered || activeSession.Paid) return;

            Rocket r = activeSession.Rocket;
            bool rocketConsumed = r == null ||
                                  r.partHolder == null ||
                                  r.partHolder.parts == null ||
                                  r.partHolder.parts.Count == 0 ||
                                  (r.gameObject != null && !r.gameObject.activeInHierarchy);
            if (rocketConsumed)
                ExecuteRecoveryPayout(activeSession);
        }

        public static bool IsProtectedRecoveryPart(Part part)
        {
            if (part == null || activeSession == null || !activeSession.Recovered)
                return false;

            bool inActionWindow = isCompletingRecovery || Time.unscaledTime <= recentRecoveryProtectUntilRealtime;
            bool menuOpen = activeSession.Menu != null &&
                            activeSession.Menu.gameObject != null &&
                            activeSession.Menu.gameObject.activeInHierarchy;
            if (!inActionWindow && !menuOpen)
                return false;

            return activeSession.ProtectedPartIds.Contains(part.GetInstanceID());
        }

        private static bool TryGetMenuRecovered(EndMissionMenu menu)
        {
            if (menu == null) return false;
            try
            {
                FieldInfo f = AccessTools.Field(typeof(EndMissionMenu), "recovered");
                if (f != null)
                {
                    object v = f.GetValue(menu);
                    if (v is bool b) return b;
                }

                PropertyInfo p = AccessTools.Property(typeof(EndMissionMenu), "recovered");
                if (p != null && p.CanRead)
                {
                    object v = p.GetValue(menu, null);
                    if (v is bool b) return b;
                }
            }
            catch { }
            return false;
        }

        private static Rocket TryGetMenuRecoveryTarget(EndMissionMenu menu)
        {
            if (menu == null) return null;
            try
            {
                FieldInfo f = AccessTools.Field(typeof(EndMissionMenu), "recoveryTarget");
                if (f != null)
                {
                    Rocket r = f.GetValue(menu) as Rocket;
                    if (r != null) return r;
                }

                PropertyInfo p = AccessTools.Property(typeof(EndMissionMenu), "recoveryTarget");
                if (p != null && p.CanRead)
                {
                    Rocket r = p.GetValue(menu, null) as Rocket;
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        private static Rocket FindRocketArg(object[] args)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is Rocket r && r != null)
                    return r;
            }
            return null;
        }

        private static RecoverySession CaptureOrRefreshSession(EndMissionMenu menu, Rocket fallbackRocket, bool forceNew)
        {
            if (menu == null) return activeSession;

            bool recovered = TryGetMenuRecovered(menu);
            Rocket liveRocket = TryGetMenuRecoveryTarget(menu) ?? fallbackRocket;

            if (forceNew)
                activeSession = null;

            if (!recovered)
            {
                if (!forceNew &&
                    activeSession != null &&
                    ReferenceEquals(activeSession.Menu, menu) &&
                    activeSession.Recovered)
                {
                    return activeSession;
                }
                if (forceNew) activeSession = null;
                return null;
            }

            if (liveRocket == null)
            {
                if (activeSession != null && ReferenceEquals(activeSession.Menu, menu) && activeSession.Recovered)
                    return activeSession;
                return null;
            }

            int rocketId = liveRocket.GetInstanceID();
            bool hasLiveParts = liveRocket.partHolder != null &&
                                liveRocket.partHolder.parts != null &&
                                liveRocket.partHolder.parts.Count > 0;

            bool reuseExisting = !forceNew &&
                                 activeSession != null &&
                                 ReferenceEquals(activeSession.Menu, menu) &&
                                 activeSession.RocketInstanceId == rocketId;

            if (reuseExisting && !hasLiveParts)
                return activeSession;

            RecoverySession session = reuseExisting
                ? activeSession
                : new RecoverySession
                {
                    SessionId = ++nextSessionId,
                    Menu = menu,
                    Rocket = liveRocket,
                    RocketInstanceId = rocketId,
                    Recovered = true
                };

            session.Menu = menu;
            session.Rocket = liveRocket;
            session.Recovered = true;

            if (hasLiveParts)
            {
                foreach (Part p in liveRocket.partHolder.parts)
                {
                    if (p != null)
                        session.ProtectedPartIds.Add(p.GetInstanceID());
                }

                bool hasPodNow = ScienceSystem.HasRecoverableCommandPod(liveRocket);
                if (hasPodNow || !reuseExisting)
                    session.HasCommandPod = hasPodNow;

                Location location = liveRocket.location != null ? liveRocket.location.Value : null;
                double rate;
                bool atSc;
                double rawValueK;
                double refundK = CareerEconomy.GetRocketRecoveryRefundK(liveRocket, location, out rate, out atSc, out rawValueK);
                if (refundK > 0 || !reuseExisting || session.RefundK <= 0)
                {
                    session.RefundK = refundK;
                    session.Rate = rate;
                    session.AtSpaceCenter = atSc;
                }

                if (ScienceSystem.CanCollectEarthReturnScience(liveRocket, requireActiveControl: false))
                    session.EarthReturnEligible = true;

                List<ScienceSystem.PendingExperimentSnapshot> livePending = ScienceSystem.SnapshotRocketPendingEntries(liveRocket);
                if (livePending.Count > 0 || !reuseExisting)
                    session.PendingEntries = livePending;

                PodLedger.RocketLedgerSnapshot liveLedger = PodLedger.SnapshotRocketLedger(liveRocket);
                if (liveLedger.HasAnyTokens || !reuseExisting || !session.LedgerSnap.HasAnyTokens)
                    session.LedgerSnap = liveLedger;
            }

            activeSession = session;
            return session;
        }

        private struct RecoveryPreviewData
        {
            public double RefundK;
            public double Rate;
            public bool AtSpaceCenter;
            public double ChallengeFundsK;
            public int ChallengeCount;
            public double TourFundsK;
            public double RepeatableFundsK;
            public int RepeatableCount;
            public double TotalFundsK;
            public double PendingSci;
            public int SciCount;
            public bool HasControl;
            public bool MoonTourVerified;
            public bool MarsTourVerified;
            public List<string> RepeatableLines;
        }

        private static RecoveryPreviewData ComputePreviewData(EndMissionMenu menu, Rocket rocket)
        {
            var data = new RecoveryPreviewData
            {
                RepeatableLines = new List<string>()
            };

            Location location = rocket.location != null ? rocket.location.Value : null;
            double rawValueK;
            data.RefundK = CareerEconomy.GetRocketRecoveryRefundK(rocket, location, out data.Rate, out data.AtSpaceCenter, out rawValueK);
            data.HasControl = ScienceSystem.HasRecoverableCommandPod(rocket);

            data.PendingSci = data.HasControl
                ? ScienceSystem.GetRocketPendingScience(rocket, out data.SciCount)
                : 0;

            // Include auto Earth-Return landing science if rocket returned from flight before 1.2s settle completed
            if (data.HasControl && ScienceSystem.CanCollectEarthReturnScience(rocket, requireActiveControl: false))
            {
                double earthLandedSci = ScienceSystem.GetBaseScience("Earth", "landed");
                if (earthLandedSci > 0)
                {
                    data.PendingSci += earthLandedSci;
                    data.SciCount++;
                }
            }

            // Collect pending one-time challenge payouts shown on EndMissionMenu
            var countedIds = new HashSet<string>(StringComparer.Ordinal);
            var paidSet = CareerState.main != null && CareerState.main.state != null && CareerState.main.state.unlocked_Upgrades != null
                ? CareerState.main.state.unlocked_Upgrades
                : null;

            List<string> menuChallengeIds = ExtractMenuChallengeIds(menu);
            foreach (string cid in menuChallengeIds)
            {
                if (string.IsNullOrEmpty(cid) || countedIds.Contains(cid)) continue;
                countedIds.Add(cid);

                if (CareerChallenges.IsRepeatableMission(cid)) continue;
                if (paidSet != null && paidSet.Contains("__ch:" + cid)) continue;

                double rk = CareerEconomy.GetChallengeRewardK(cid);
                if (rk > 0)
                {
                    data.ChallengeFundsK += rk;
                    data.ChallengeCount++;
                }
            }

            // UI fallback: if EndMissionMenu keeps completed challenges in a closure/local rather than a field,
            // read the visible [+$XX,XXX] tags rendered on the Completed Challenges cards.
            if (menuChallengeIds.Count == 0)
            {
                double uiChallengesK;
                int uiChallengeCount;
                ExtractChallengeRewardsFromUi(menu, out uiChallengesK, out uiChallengeCount);
                if (uiChallengesK > 0)
                {
                    data.ChallengeFundsK += uiChallengesK;
                    data.ChallengeCount += uiChallengeCount;
                }
            }

            if (data.HasControl)
            {
                if (!countedIds.Contains("Moon_Tour") &&
                    PodLedger.GetRocketMaxMoonTourSites(rocket) >= 3 &&
                    (LogManager.main == null || LogManager.main.completeChallenges == null || !LogManager.main.completeChallenges.Contains("Moon_Tour")) &&
                    (paidSet == null || !paidSet.Contains("__ch:Moon_Tour")))
                {
                    double mk = CareerEconomy.GetChallengeRewardK("Moon_Tour");
                    if (mk > 0)
                    {
                        data.TourFundsK += mk;
                        data.MoonTourVerified = true;
                    }
                }

                if (!countedIds.Contains("Mars_Tour") &&
                    PodLedger.GetRocketBestMarsGrandTourCount(rocket) >= 3 &&
                    (LogManager.main == null || LogManager.main.completeChallenges == null || !LogManager.main.completeChallenges.Contains("Mars_Tour")) &&
                    (paidSet == null || !paidSet.Contains("__ch:Mars_Tour")))
                {
                    double mk = CareerEconomy.GetChallengeRewardK("Mars_Tour");
                    if (mk > 0)
                    {
                        data.TourFundsK += mk;
                        data.MarsTourVerified = true;
                    }
                }

                var seenRep = new HashSet<string>(StringComparer.Ordinal);
                foreach (var kv in CareerChallenges.GetRepeatableConfigs())
                {
                    if (!seenRep.Contains(kv.Key) && PodLedger.RocketHasToken(rocket, "rep:" + kv.Key))
                    {
                        seenRep.Add(kv.Key);
                        double repK = CareerChallenges.GetRepeatableNextRewardK(kv.Key);
                        if (repK > 0)
                        {
                            data.RepeatableFundsK += repK;
                            data.RepeatableCount++;
                            data.RepeatableLines.Add(string.Format("Contract Complete: {0} -> +{1}", kv.Value.Title, CareerEconomy.FormatFunds(repK)));
                        }
                    }
                }

                int misCnt;
                double misK = CareerMissions.PreviewReturnedMissionFundsK(rocket, out misCnt, data.RepeatableLines, requireActiveControl: false);
                if (misK > 0)
                {
                    data.RepeatableFundsK += misK;
                    data.RepeatableCount += misCnt;
                }

                int expMisCnt;
                double expMisSci = CareerExperiments.PreviewReturnedExperimentSci(rocket, out expMisCnt, data.RepeatableLines, requireActiveControl: false);
                if (expMisSci > 0)
                {
                    data.PendingSci += expMisSci;
                    data.SciCount += expMisCnt;
                }
            }

            data.TotalFundsK = Math.Round(data.RefundK + data.ChallengeFundsK + data.TourFundsK + data.RepeatableFundsK, 3);
            return data;
        }

        private static List<string> ExtractMenuChallengeIds(EndMissionMenu menu)
        {
            var ids = new List<string>();
            if (menu == null) return ids;

            try
            {
                foreach (FieldInfo f in typeof(EndMissionMenu).GetFields(AllFlags))
                {
                    if (f.FieldType == typeof(string) || f.FieldType.IsPrimitive) continue;
                    object val = f.GetValue(menu);
                    CollectIdsFromEnumerable(val as IEnumerable, ids);
                }

                foreach (PropertyInfo p in typeof(EndMissionMenu).GetProperties(AllFlags))
                {
                    if (p.GetIndexParameters().Length > 0 || p.PropertyType == typeof(string) || p.PropertyType.IsPrimitive) continue;
                    try
                    {
                        object val = p.GetValue(menu, null);
                        CollectIdsFromEnumerable(val as IEnumerable, ids);
                    }
                    catch { }
                }
            }
            catch { }

            return ids;
        }

        private static void CollectIdsFromEnumerable(IEnumerable seq, List<string> ids)
        {
            if (seq == null) return;
            foreach (object item in seq)
            {
                if (item is Challenge ch && !string.IsNullOrEmpty(ch.id))
                {
                    if (!ids.Contains(ch.id))
                        ids.Add(ch.id);
                }
            }
        }

        private static readonly Regex RewardTagRegex = new Regex(@"\[\+\$([0-9,]+(?:\.[0-9]+)?)\]", RegexOptions.Compiled);

        private static void ExtractChallengeRewardsFromUi(EndMissionMenu menu, out double totalK, out int count)
        {
            totalK = 0;
            count = 0;
            if (menu == null) return;

            var seenStrings = new HashSet<string>(StringComparer.Ordinal);
            foreach (TextAdapter ta in menu.GetComponentsInChildren<TextAdapter>(true))
            {
                if (ta == null || ReferenceEquals(ta, menu.logText) || string.IsNullOrEmpty(ta.Text))
                    continue;
                if (ta.transform.parent != null && ta.transform.parent.name == "CareerRecoverySummaryBanner")
                    continue;
                if (ta.Text.Contains("[Repeatable")) continue;

                string txt = ta.Text.Trim();
                if (!seenStrings.Add(txt)) continue;

                MatchCollection matches = RewardTagRegex.Matches(txt);
                foreach (Match m in matches)
                {
                    if (!m.Success || m.Groups.Count < 2) continue;
                    string numStr = m.Groups[1].Value.Replace(",", "");
                    double dollars;
                    if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out dollars) && dollars > 0)
                    {
                        totalK += dollars / 1000.0;
                        count++;
                    }
                }
            }
        }

        private static void InjectCompletedChallengesBanner(EndMissionMenu menu, RecoveryPreviewData d)
        {
            try
            {
                TextAdapter titleTa = null;
                foreach (TextAdapter ta in menu.GetComponentsInChildren<TextAdapter>(true))
                {
                    if (ta == null || ReferenceEquals(ta, menu.logText) || string.IsNullOrEmpty(ta.Text))
                        continue;
                    if (ta.Text.IndexOf("Completed Challenges", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        titleTa = ta;
                        break;
                    }
                }

                if (titleTa == null) return;

                // Walk upward to find the Completed Challenges window container (rect height >= 280)
                RectTransform containerRt = null;
                Transform cur = titleTa.transform.parent;
                while (cur != null && cur != menu.transform.parent)
                {
                    RectTransform rt = cur as RectTransform;
                    if (rt != null && rt.GetComponent<Image>() != null && rt.rect.height >= 280f && rt.rect.width >= 360f)
                    {
                        containerRt = rt;
                        break;
                    }
                    cur = cur.parent;
                }
                if (containerRt == null)
                    containerRt = titleTa.transform.parent as RectTransform;
                if (containerRt == null) return;

                Transform existing = containerRt.Find("CareerRecoverySummaryBanner");
                if (existing != null)
                    UnityEngine.Object.Destroy(existing.gameObject);

                Image containerImg = containerRt.GetComponent<Image>();
                Sprite cardSprite = containerImg != null ? containerImg.sprite : null;

                GameObject banner = new GameObject("CareerRecoverySummaryBanner", typeof(RectTransform), typeof(Image));
                banner.transform.SetParent(containerRt, false);

                RectTransform bRt = banner.GetComponent<RectTransform>();
                bRt.anchorMin = new Vector2(0f, 0f);
                bRt.anchorMax = new Vector2(1f, 0f);
                bRt.pivot = new Vector2(0.5f, 0f);
                bRt.offsetMin = new Vector2(24f, 74f);
                bRt.offsetMax = new Vector2(-24f, 158f);

                Image bImg = banner.GetComponent<Image>();
                if (cardSprite != null)
                {
                    bImg.sprite = cardSprite;
                    bImg.type = Image.Type.Sliced;
                }
                bImg.color = new Color(0.05f, 0.08f, 0.14f, 0.65f);
                bImg.raycastTarget = false;

                double curFundsK = CareerState.main != null && CareerState.main.state != null ? CareerState.main.state.funds : 0;
                double curSci = ScienceSystem.GetScience();
                string missionPart = (d.ChallengeFundsK + d.TourFundsK + d.RepeatableFundsK) > 0
                    ? ("   |   Missions: +" + CareerEconomy.FormatFunds(d.ChallengeFundsK + d.TourFundsK + d.RepeatableFundsK))
                    : "";

                string summaryText = string.Format(
                    "Total Funds Acquired: +{0}   |   Total Science Acquired: +{1:0} Sci\n" +
                    "Hardware Refund ({2:0}%): +{3}{4}   •   After Recovery: {5}  |  {6:0} Sci",
                    CareerEconomy.FormatFunds(d.TotalFundsK),
                    d.PendingSci,
                    d.Rate * 100.0,
                    CareerEconomy.FormatFunds(d.RefundK),
                    missionPart,
                    CareerEconomy.FormatFunds(curFundsK + d.TotalFundsK),
                    curSci + d.PendingSci);

                // Clone titleTa so we preserve SFS's exact TextAdapter font & renderer automatically
                GameObject textGo = UnityEngine.Object.Instantiate(titleTa.gameObject, banner.transform, false);
                textGo.name = "SummaryText";
                foreach (TranslationSelector ts in textGo.GetComponentsInChildren<TranslationSelector>(true))
                    UnityEngine.Object.DestroyImmediate(ts);
                foreach (Graphic g in textGo.GetComponentsInChildren<Graphic>(true))
                    g.raycastTarget = false;

                RectTransform tRt = textGo.GetComponent<RectTransform>();
                tRt.anchorMin = Vector2.zero;
                tRt.anchorMax = Vector2.one;
                tRt.offsetMin = new Vector2(14f, 6f);
                tRt.offsetMax = new Vector2(-14f, -6f);

                Text t = textGo.GetComponentInChildren<Text>(true);
                if (t != null)
                {
                    t.fontSize = 19;
                    t.fontStyle = FontStyle.Normal;
                    t.alignment = TextAnchor.MiddleCenter;
                    t.color = new Color(0.92f, 0.96f, 1.00f, 1.00f);
                }

                TextAdapter clonedTa = textGo.GetComponent<TextAdapter>();
                if (clonedTa != null)
                    clonedTa.Text = summaryText;
            }
            catch (Exception e)
            {
                CareerLog.Warn("InjectCompletedChallengesBanner warning: " + e.Message);
            }
        }

        private static bool ContainsExperimentKey(List<ScienceSystem.PendingExperimentSnapshot> entries, string expKey)
        {
            if (entries == null || string.IsNullOrEmpty(expKey)) return false;
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].ExperimentKey, expKey, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static void ExecuteRecoveryPayout(RecoverySession session)
        {
            if (session == null || !session.Recovered || session.Paid)
                return;

            session.Paid = true;

            Rocket rocket = session.Rocket;
            bool livePartsIntact = rocket != null &&
                                   rocket.partHolder != null &&
                                   rocket.partHolder.parts != null &&
                                   rocket.partHolder.parts.Count > 0;

            double rate = session.Rate;
            bool atSc = session.AtSpaceCenter;
            double refundK = session.RefundK;

            if (livePartsIntact)
            {
                Location location = rocket.location != null ? rocket.location.Value : null;
                double rawValueK;
                double liveRefund = CareerEconomy.GetRocketRecoveryRefundK(rocket, location, out rate, out atSc, out rawValueK);
                if (liveRefund > 0 || refundK <= 0)
                    refundK = liveRefund;
            }

            if (refundK > 0 && CareerState.main != null)
                CareerState.main.RewardFunds(refundK);

            bool hasCommandPod = session.HasCommandPod || (livePartsIntact && ScienceSystem.HasRecoverableCommandPod(rocket));

            double bankedSci = 0;
            int bankedCount = 0;

            if (hasCommandPod)
            {
                List<ScienceSystem.PendingExperimentSnapshot> livePending = livePartsIntact
                    ? ScienceSystem.SnapshotRocketPendingEntries(rocket)
                    : new List<ScienceSystem.PendingExperimentSnapshot>();

                int capturedCount = session.PendingEntries != null ? session.PendingEntries.Count : 0;
                bool useLivePending = livePartsIntact && livePending.Count > 0 && livePending.Count >= capturedCount;

                if (useLivePending)
                {
                    if (ScienceSystem.CanCollectEarthReturnScience(rocket, requireActiveControl: false))
                    {
                        double earthSci;
                        bool earthRep;
                        ScienceSystem.TryAutoConductSituation(rocket, "Earth", "landed", out earthSci, out earthRep, requireActiveControl: false);
                    }
                    bankedSci = ScienceSystem.BankRecoveredRocketScience(rocket, out bankedCount, requireActiveControl: false);
                }
                else
                {
                    var captured = session.PendingEntries != null
                        ? new List<ScienceSystem.PendingExperimentSnapshot>(session.PendingEntries)
                        : new List<ScienceSystem.PendingExperimentSnapshot>();

                    // Merge any live pending entries not already present in the pre-teardown snapshot
                    for (int i = 0; i < livePending.Count; i++)
                    {
                        if (!ContainsExperimentKey(captured, livePending[i].ExperimentKey))
                            captured.Add(livePending[i]);
                    }

                    bool earthReturnNow = session.EarthReturnEligible ||
                        (livePartsIntact && ScienceSystem.CanCollectEarthReturnScience(rocket, requireActiveControl: false));

                    if (earthReturnNow && !ContainsExperimentKey(captured, "Earth|landed"))
                    {
                        captured.Add(new ScienceSystem.PendingExperimentSnapshot
                        {
                            BodyName = "Earth",
                            SituationKey = "landed",
                            InstrumentId = "",
                            ExperimentKey = "Earth|landed",
                            Yield = ScienceSystem.GetBaseScience("Earth", "landed"),
                            IsRepeat = false
                        });
                    }

                    if (captured.Count > 0)
                        bankedSci = ScienceSystem.BankCapturedPendingEntries(captured, out bankedCount);

                    if (livePartsIntact)
                    {
                        int dummy;
                        ScienceSystem.ClearPendingScienceOnRocket(rocket, out dummy);
                    }
                }
            }
            else if (livePartsIntact)
            {
                int dummy;
                ScienceSystem.ClearPendingScienceOnRocket(rocket, out dummy);
            }

            double missionFundsK = 0;
            int missionCount = 0;

            if (hasCommandPod)
            {
                PodLedger.RocketLedgerSnapshot liveLedger = livePartsIntact
                    ? PodLedger.SnapshotRocketLedger(rocket)
                    : default(PodLedger.RocketLedgerSnapshot);

                int moonSites = Math.Max(liveLedger.MaxMoonTourSites, session.LedgerSnap.MaxMoonTourSites);
                int marsCount = Math.Max(liveLedger.MarsGrandTourCount, session.LedgerSnap.MarsGrandTourCount);

                var retIds = new List<string>();
                if (livePartsIntact)
                {
                    foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "ret:"))
                    {
                        if (!string.IsNullOrEmpty(id) && !retIds.Contains(id))
                            retIds.Add(id);
                    }
                }
                if (session.LedgerSnap.RetIds != null)
                {
                    foreach (string id in session.LedgerSnap.RetIds)
                    {
                        if (!string.IsNullOrEmpty(id) && !retIds.Contains(id))
                            retIds.Add(id);
                    }
                }

                var repIds = new List<string>();
                if (livePartsIntact)
                {
                    foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "rep:"))
                    {
                        if (!string.IsNullOrEmpty(id) && !repIds.Contains(id))
                            repIds.Add(id);
                    }
                }
                if (session.LedgerSnap.RepIds != null)
                {
                    foreach (string id in session.LedgerSnap.RepIds)
                    {
                        if (!string.IsNullOrEmpty(id) && !repIds.Contains(id))
                            repIds.Add(id);
                    }
                }

                if (LogManager.main != null && LogManager.main.completeChallenges != null)
                {
                    if (moonSites >= 3 && !LogManager.main.completeChallenges.Contains("Moon_Tour"))
                        LogManager.main.completeChallenges.Add("Moon_Tour");

                    if (marsCount >= 3 && !LogManager.main.completeChallenges.Contains("Mars_Tour"))
                        LogManager.main.completeChallenges.Add("Mars_Tour");

                    foreach (string retId in retIds)
                    {
                        if (!string.IsNullOrEmpty(retId) && !LogManager.main.completeChallenges.Contains(retId))
                            LogManager.main.completeChallenges.Add(retId);
                    }
                }

                foreach (string repId in repIds)
                {
                    double repK = CareerChallenges.GetRepeatableNextRewardK(repId);
                    if (repK > 0 && CareerState.main != null)
                    {
                        CareerState.main.RewardFunds(repK);
                        CareerChallenges.IncrementMissionRepeatCount(repId);
                        missionFundsK += repK;
                        missionCount++;
                    }
                }

                var misIds = new List<string>();
                if (livePartsIntact)
                {
                    foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "mis:"))
                    {
                        if (!string.IsNullOrEmpty(id) && !misIds.Contains(id))
                            misIds.Add(id);
                    }
                }
                if (session.LedgerSnap.MisIds != null)
                {
                    foreach (string id in session.LedgerSnap.MisIds)
                    {
                        if (!string.IsNullOrEmpty(id) && !misIds.Contains(id))
                            misIds.Add(id);
                    }
                }
                if (misIds.Count > 0)
                {
                    double misK;
                    int misCnt;
                    CareerMissions.AwardReturnedMissionIds(misIds, notify: false, out misK, out misCnt);
                    missionFundsK += misK;
                    missionCount += misCnt;
                }

                var expmIds = new List<string>();
                if (livePartsIntact)
                {
                    foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "expm:"))
                    {
                        if (!string.IsNullOrEmpty(id) && !expmIds.Contains(id))
                            expmIds.Add(id);
                    }
                }
                if (session.LedgerSnap.ExpmIds != null)
                {
                    foreach (string id in session.LedgerSnap.ExpmIds)
                    {
                        if (!string.IsNullOrEmpty(id) && !expmIds.Contains(id))
                            expmIds.Add(id);
                    }
                }
                if (expmIds.Count > 0)
                {
                    double expMisSci = CareerExperiments.AwardReturnedExperimentIds(expmIds, notify: false);
                    if (expMisSci > 0)
                        bankedSci += expMisSci;
                }

                if (livePartsIntact)
                {
                    PodLedger.ConsumeTokensWithPrefix(rocket, "land:Earth_return");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "vis:");
                }

                CareerChallenges.AwardNewlyCompletedChallenges();
            }
            else if (livePartsIntact)
            {
                PodLedger.ConsumeTokensWithPrefix(rocket, "ret:");
                PodLedger.ConsumeTokensWithPrefix(rocket, "rep:");
                PodLedger.ConsumeTokensWithPrefix(rocket, "mis:");
                PodLedger.ConsumeTokensWithPrefix(rocket, "expm:");
                PodLedger.ConsumeTokensWithPrefix(rocket, "land:Earth_return");
                PodLedger.ConsumeTokensWithPrefix(rocket, "vis:");
            }

            string msg = string.Format(
                "Recovered ({0:0}% {1}): +{2}",
                rate * 100.0,
                atSc ? "Space Center" : "Earth",
                CareerEconomy.FormatFunds(refundK + missionFundsK));

            if (bankedSci > 0)
                msg += string.Format("  |  +{0:0} Science banked!", bankedSci);
            if (missionCount > 0)
                msg += string.Format("  |  {0} Contract(s) paid", missionCount);

            CareerSafe.SaveCareerPersistentState("EarthRecovery", recordSnapshot: true, markHubOrBuildAuthoritative: true);
            CareerSnapshotManager.RecordTimelineIfNeeded(force: true);
            PendingScienceWindow.RefreshNow();
            CareerLog.Info(msg);
            if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
        }

        [HarmonyPatch]
        private static class CaptureOnOpenEndMissionMenu
        {
            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                {
                    if (m != null && !m.IsAbstract && !m.IsGenericMethod && m.Name == nameof(EndMissionMenu.OpenEndMissionMenu))
                        yield return m;
                }
            }

            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!CareerSafe.IsCareerActive()) return;
                ResetForScene();
            }

            [HarmonyPostfix]
            private static void Postfix(EndMissionMenu __instance, object[] __args)
            {
                if (!CareerSafe.IsCareerActive() || __instance == null) return;
                Rocket argRocket = FindRocketArg(__args);
                CaptureOrRefreshSession(__instance, argRocket, forceNew: false);
            }
        }

        [HarmonyPatch]
        private static class PreviewRecoveryRewards
        {
            [HarmonyTargetMethod]
            private static MethodBase TargetMethod()
            {
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                    if (m.Name.StartsWith("<OpenEndMissionMenu>g__OpenMenu", StringComparison.Ordinal))
                        return m;
                foreach (Type nested in typeof(EndMissionMenu).GetNestedTypes(AllFlags))
                    foreach (MethodInfo m in nested.GetMethods(AllFlags))
                        if (m.Name.StartsWith("<OpenEndMissionMenu>g__OpenMenu", StringComparison.Ordinal))
                            return m;
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                    if (m.Name.Contains("OpenMenu"))
                        return m;
                return AccessTools.Method(typeof(EndMissionMenu), nameof(EndMissionMenu.OpenEndMissionMenu), new[] { typeof(Rocket) });
            }

            [HarmonyPostfix]
            private static void Postfix(EndMissionMenu __instance)
            {
                if (!CareerSafe.IsCareerActive()) return;
                if (__instance == null) return;

                RecoverySession session = CaptureOrRefreshSession(__instance, null, forceNew: false);
                if (session == null || !session.Recovered || session.Rocket == null) return;
                if (__instance.logText == null) return;

                Rocket rocket = session.Rocket;
                RecoveryPreviewData d = ComputePreviewData(__instance, rocket);

                // Show summary directly on the Completed Challenges screen
                InjectCompletedChallengesBanner(__instance, d);

                // Also show full breakdown inside Mission Log
                var sb = new StringBuilder();
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("<b>Career Recovery Summary</b>");
                sb.AppendLine(string.Format("Total Funds Acquired: +{0}", CareerEconomy.FormatFunds(d.TotalFundsK)));
                sb.AppendLine(string.Format("  • Hardware Refund ({0:0}% {1}): +{2}",
                    d.Rate * 100.0,
                    d.AtSpaceCenter ? "Space Center" : "Earth",
                    CareerEconomy.FormatFunds(d.RefundK)));

                if (d.ChallengeFundsK > 0)
                    sb.AppendLine(string.Format("  • Completed Challenges/Missions ({0}): +{1}", d.ChallengeCount, CareerEconomy.FormatFunds(d.ChallengeFundsK)));
                if (d.MoonTourVerified)
                    sb.AppendLine("  • Tour Verified: Moon Tour (3/3 sites) -> +" + CareerEconomy.FormatFunds(CareerEconomy.GetChallengeRewardK("Moon_Tour")));
                if (d.MarsTourVerified)
                    sb.AppendLine("  • Tour Verified: Mars Grand Tour (3/3) -> +" + CareerEconomy.FormatFunds(CareerEconomy.GetChallengeRewardK("Mars_Tour")));
                foreach (string repLine in d.RepeatableLines)
                    sb.AppendLine("  • " + repLine);

                if (d.PendingSci > 0)
                    sb.AppendLine(string.Format("Total Science Acquired ({0} exp): +{1:0} Sci", d.SciCount, d.PendingSci));
                else if (!d.HasControl)
                    sb.AppendLine("Total Science Acquired: +0 Sci (no probe/capsule onboard)");
                else
                    sb.AppendLine("Total Science Acquired: +0 Sci");

                __instance.logText.Text = (__instance.logText.Text ?? "") + sb.ToString().TrimEnd();
            }
        }

        [HarmonyPatch]
        private static class ProtectDuringEndMissionComplete
        {
            [HarmonyPrepare]
            private static bool Prepare()
            {
                foreach (MethodBase _ in TargetMethods())
                    return true;
                return false;
            }

            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var seen = new HashSet<MethodBase>();
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                {
                    if (m == null || m.IsAbstract || m.IsGenericMethod || m.IsSpecialName) continue;
                    if (m.Name == "Complete" || m.Name == "OnComplete" ||
                        m.Name == "CompleteMission" ||
                        m.Name.StartsWith("<OpenEndMissionMenu>g__Complete", StringComparison.Ordinal))
                    {
                        if (seen.Add(m)) yield return m;
                    }
                }
                foreach (Type nested in typeof(EndMissionMenu).GetNestedTypes(AllFlags))
                {
                    foreach (MethodInfo m in nested.GetMethods(AllFlags))
                    {
                        if (m == null || m.IsAbstract || m.IsGenericMethod || m.IsSpecialName) continue;
                        if (m.Name == "Complete" || m.Name == "OnComplete" ||
                            m.Name == "CompleteMission" ||
                            m.Name.StartsWith("<OpenEndMissionMenu>g__Complete", StringComparison.Ordinal))
                        {
                            if (seen.Add(m)) yield return m;
                        }
                    }
                }
            }

            [HarmonyPrefix]
            private static void Prefix(EndMissionMenu __instance)
            {
                if (!CareerSafe.IsCareerActive() || __instance == null) return;
                RecoverySession session = CaptureOrRefreshSession(__instance, null, forceNew: false);
                if (session != null && session.Recovered && !session.Paid)
                {
                    isCompletingRecovery = true;
                    recentRecoveryProtectUntilRealtime = Time.unscaledTime + 1.5f;
                }
            }

            [HarmonyFinalizer]
            private static Exception Finalizer(EndMissionMenu __instance, Exception __exception)
            {
                isCompletingRecovery = false;
                if (__exception == null && CareerSafe.IsCareerActive() &&
                    activeSession != null && ReferenceEquals(activeSession.Menu, __instance) &&
                    activeSession.Recovered && !activeSession.Paid)
                {
                    Rocket r = activeSession.Rocket;
                    bool rocketConsumed = r == null ||
                                          r.partHolder == null ||
                                          r.partHolder.parts == null ||
                                          r.partHolder.parts.Count == 0 ||
                                          (r.gameObject != null && !r.gameObject.activeInHierarchy);
                    if (rocketConsumed)
                    {
                        ExecuteRecoveryPayout(activeSession);
                        recentRecoveryProtectUntilRealtime = Time.unscaledTime + 1.0f;
                    }
                }
                return null;
            }
        }

        [HarmonyPatch(typeof(EndMissionMenu), "SaveLogsAndRewardFunds")]
        private static class CreditRecoveryRefundAndScience
        {
            [HarmonyPrefix]
            private static void Prefix(EndMissionMenu __instance)
            {
                if (!CareerSafe.IsCareerActive() || __instance == null) return;

                isCompletingRecovery = true;
                recentRecoveryProtectUntilRealtime = Time.unscaledTime + 1.5f;

                RecoverySession session = CaptureOrRefreshSession(__instance, null, forceNew: false);
                if (session != null && session.Recovered && !session.Paid)
                    ExecuteRecoveryPayout(session);
            }

            [HarmonyPostfix]
            private static void Postfix(EndMissionMenu __instance)
            {
                if (!CareerSafe.IsCareerActive() || __instance == null) return;

                if (activeSession != null && ReferenceEquals(activeSession.Menu, __instance) && activeSession.Recovered)
                {
                    if (!activeSession.Paid)
                        ExecuteRecoveryPayout(activeSession);

                    CareerChallenges.AwardNewlyCompletedChallenges();
                    CareerSafe.SaveCareerPersistentState("EarthRecovery", recordSnapshot: true, markHubOrBuildAuthoritative: true);
                    CareerSnapshotManager.RecordTimelineIfNeeded(force: true);
                    PendingScienceWindow.RefreshNow();
                }
            }

            [HarmonyFinalizer]
            private static Exception Finalizer()
            {
                isCompletingRecovery = false;
                recentRecoveryProtectUntilRealtime = Time.unscaledTime + 1.0f;
                return null;
            }
        }
    }
}
