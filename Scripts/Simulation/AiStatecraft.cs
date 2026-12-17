using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using RBush;

namespace DealOrForce.Simulation;

/// <summary>
/// What a country does when nobody is playing it.
///
/// Until now: nothing. The operational AI moved divisions once a war existed, but no war
/// ever started - `ai_war_chance` was declared in the defines and read by nothing at all,
/// so two hundred and sixty countries sat at peace forever, never raised a tax, never
/// built anything, never improved or soured a relationship, and never signed a peace they
/// were winning. The scenario's one war was the only thing that ever happened.
///
/// This is the other half of an AI: the half that decides. Every country forms opinions of
/// its neighbours and acts on them; keeps its budget solvent; builds what it is short of;
/// and, when a neighbour is weak, hostile and worth taking, declares war on it and later
/// writes a peace out of what it won.
///
/// It is deliberately cheap. Countries are staggered across the week and the month so no
/// single day pays for all of them, and the border graph every decision leans on is built
/// once per change to the map rather than once per question.
/// </summary>
public static partial class AiStatecraft
{
    /// <summary>
    /// A running count of what the AI decided and why it stopped deciding. Not campaign
    /// state and not saved: it exists so "the AI never does anything" can be answered with
    /// the step it actually fails at rather than with a shrug.
    /// </summary>
    public static readonly Dictionary<string, int> Tally = new(StringComparer.Ordinal);

    private static void Count(string what) => Tally[what] = Tally.GetValueOrDefault(what) + 1;

    private static string FiscalReasonKey(AiFiscalReason reason) => reason switch
    {
        AiFiscalReason.Ready => "war_fiscal_Ready",
        AiFiscalReason.InvalidAccounts => "war_fiscal_InvalidAccounts",
        AiFiscalReason.OverdueBills => "war_fiscal_OverdueBills",
        AiFiscalReason.DebtWorkout => "war_fiscal_DebtWorkout",
        AiFiscalReason.ShortRunway => "war_fiscal_ShortRunway",
        _ => "war_fiscal_" + reason
    };

    internal sealed class NationSpatialEntry : ISpatialData
    {
        public readonly Nation Nation;
        private readonly Envelope _envelope;

        public NationSpatialEntry(Nation nation, float normalizedLon, float lat)
        {
            Nation = nation;
            _envelope = new Envelope(normalizedLon, lat, normalizedLon, lat);
        }

        public ref readonly Envelope Envelope => ref _envelope;
    }

    private static float WrapLongitudeDegrees(float lon)
    {
        if (!float.IsFinite(lon)) return 0f;
        var wrapped = lon;
        while (wrapped > 180f) wrapped -= 360f;
        while (wrapped < -180f) wrapped += 360f;
        return wrapped;
    }

    internal static RBush<NationSpatialEntry> EnsureNationSpatialTree(DailyTables dailyTables,
        IReadOnlyList<Nation> active, int elapsedDays)
    {
        var count = active.Count;
        var tree = System.Threading.Volatile.Read(ref dailyTables.NationSpatialTree);
        if (tree is not null && dailyTables.NationSpatialDay == elapsedDays && dailyTables.NationSpatialCount == count)
            return tree;
        lock (dailyTables.SpatialGate)
        {
            tree = dailyTables.NationSpatialTree;
            if (tree is not null && dailyTables.NationSpatialDay == elapsedDays && dailyTables.NationSpatialCount == count)
                return tree;
            var inputs = dailyTables.NationSpatialScratch;
            inputs.Clear();
            for (var i = 0; i < count; i++)
            {
                var n = active[i];
                if (n is null || n.Population <= 0 || !float.IsFinite(n.CapitalLatitude) || !float.IsFinite(n.CapitalLongitude))
                    continue;
                inputs.Add((n, WrapLongitudeDegrees(n.CapitalLongitude), n.CapitalLatitude));
            }
            if (tree is not null && SameSpatialInputs(inputs, dailyTables.NationSpatialInputs))
            {
                dailyTables.NationSpatialCount = count;
                dailyTables.NationSpatialDay = elapsedDays;
                return tree;
            }
            var entries = new List<NationSpatialEntry>(inputs.Count);
            for (var i = 0; i < inputs.Count; i++)
                entries.Add(new NationSpatialEntry(inputs[i].Nation, inputs[i].Longitude, inputs[i].Latitude));
            dailyTables.NationSpatialInputs.Clear();
            dailyTables.NationSpatialInputs.AddRange(inputs);
            var built = new RBush<NationSpatialEntry>();
            if (entries.Count > 0) built.BulkLoad(entries);
            dailyTables.NationSpatialCount = count;
            dailyTables.NationSpatialDay = elapsedDays;
            System.Threading.Volatile.Write(ref dailyTables.NationSpatialTree, built);
            return built;
        }
    }

    private static bool SameSpatialInputs(List<(Nation Nation, float Longitude, float Latitude)> now,
        List<(Nation Nation, float Longitude, float Latitude)> then)
    {
        if (now.Count != then.Count) return false;
        for (var i = 0; i < now.Count; i++)
        {
            var (nation, longitude, latitude) = now[i];
            var was = then[i];
            if (!ReferenceEquals(nation, was.Nation) ||
                BitConverter.SingleToInt32Bits(longitude) != BitConverter.SingleToInt32Bits(was.Longitude) ||
                BitConverter.SingleToInt32Bits(latitude) != BitConverter.SingleToInt32Bits(was.Latitude))
                return false;
        }
        return true;
    }

    internal static void CollectOverseasCandidatesRBush(RBush<NationSpatialEntry> tree, int selfId,
        float fromLat, float fromLon, float reach, List<int> targets, Dictionary<int, float> distByMapIndex)
    {
        if (tree is null || tree.Count == 0 || !float.IsFinite(fromLat) || !float.IsFinite(fromLon) || reach < 0f)
            return;

        var clampedLat = Math.Clamp(fromLat, -90f, 90f);
        var normLon = WrapLongitudeDegrees(fromLon);
        var minLat = (double)clampedLat - reach - 0.05;
        var maxLat = (double)clampedLat + reach + 0.05;
        var maxAbsMidLat = Math.Min(89.9, Math.Abs((double)clampedLat) + reach * 0.5 + 0.05);
        var cosMin = Math.Cos(maxAbsMidLat * Math.PI / 180.0);
        var lonSpan = cosMin > 1e-4 ? (reach / cosMin) + 0.05 : 181.0;

        if (lonSpan >= 180.0)
        {
            ScanSpatialEnvelope(tree, new Envelope(-180.1, minLat, 180.1, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
            return;
        }

        var lo = (double)normLon - lonSpan;
        var hi = (double)normLon + lonSpan;
        if (lo < -180.0)
        {
            // Antimeridian split boxes are strictly disjoint because lonSpan < 180.
            ScanSpatialEnvelope(tree, new Envelope(lo + 360.0, minLat, 180.1, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
            ScanSpatialEnvelope(tree, new Envelope(-180.1, minLat, hi, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
        }
        else if (hi > 180.0)
        {
            ScanSpatialEnvelope(tree, new Envelope(lo, minLat, 180.1, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
            ScanSpatialEnvelope(tree, new Envelope(-180.1, minLat, hi - 360.0, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
        }
        else
        {
            ScanSpatialEnvelope(tree, new Envelope(lo, minLat, hi, maxLat),
                selfId, fromLat, fromLon, reach, targets, distByMapIndex);
        }
    }

    private static void ScanSpatialEnvelope(RBush<NationSpatialEntry> tree, in Envelope env, int selfId,
        float fromLat, float fromLon, float reach, List<int> targets, Dictionary<int, float> distByMapIndex)
    {
        var hits = tree.Search(env);
        for (var i = 0; i < hits.Count; i++)
        {
            var other = hits[i].Nation;
            if (other.Id == selfId || other.Population <= 0) continue;
            var distance = NavalOperations.Distance(fromLat, fromLon, other.CapitalLatitude, other.CapitalLongitude);
            if (distance > reach) continue;
            if (distByMapIndex.TryAdd(other.MapIndex, distance))
                targets.Add(other.MapIndex);
        }
    }

    /// <summary>
    /// The countries this one has an opinion about this week.
    ///
    /// Four reasons, in the order a foreign ministry would give them: we share a border, we
    /// have already signed something, they are large enough that everybody has a view, and
    /// they are fighting the country we like least. A country with none of the four - and
    /// there are a few, mostly islands - has no foreign policy this week, which is honest.
    /// </summary>
    [ThreadStatic] private static List<Nation> _circleScratch;
    [ThreadStatic] private static HashSet<int> _circleSeenScratch;
    private static List<Nation> Circle => _circleScratch ??= new();
    private static HashSet<int> CircleSeen => _circleSeenScratch ??= new();

    private static void ConsiderCircle(List<Nation> circle, HashSet<int> seen, Nation other)
    {
        if (other is null || other.Population <= 0 || !seen.Add(other.Id)) return;
        circle.Add(other);
    }

    [ThreadStatic] private static List<InternationalOrganization> _circleOrgsScratch;

    private static void BuildCircle(Campaign campaign, Nation nation, Nation worstRival)
    {
        EnsureDailyTables(campaign);
        BuildCircleInto(campaign, TablesOf(campaign), nation, worstRival,
            Circle, CircleSeen, _circleOrgsScratch ??= new List<InternationalOrganization>(8));
    }

    private static void BuildCircleInto(Campaign campaign, DailyTables tables, Nation nation, Nation worstRival,
        List<Nation> circle, HashSet<int> seen, List<InternationalOrganization> orgs)
    {
        circle.Clear();
        seen.Clear();
        seen.Add(nation.Id);
        // The shared neighbour index is a HashSet: walked as one, its enumerator stays on the
        // stack instead of being boxed through the interface for every country every week. Same
        // set, same order.
        var neighbours = NeighboursOf(campaign, nation.MapIndex);
        if (neighbours is HashSet<int> neighbourSet)
            foreach (var mapIndex in neighbourSet) ConsiderCircle(circle, seen, ByMapIndex(campaign, mapIndex));
        else
            foreach (var mapIndex in neighbours) ConsiderCircle(circle, seen, ByMapIndex(campaign, mapIndex));
        InternationalOrganizations.FillMemberships(campaign, nation.Id, orgs);
        for (var oi = 0; oi < orgs.Count; oi++)
        {
            var members = orgs[oi].Members;
            for (var mi = 0; mi < members.Count; mi++)
                ConsiderCircle(circle, seen, campaign.NationById(members[mi]));
        }
        var partners = tables.GetSignedWith(nation.Id);
        if (partners is not null)
            for (var pi = 0; pi < partners.Count; pi++) ConsiderCircle(circle, seen, campaign.NationById(partners[pi]));
        var greatPowers = tables.GreatPowers;
        for (var gpi = 0; gpi < greatPowers.Count; gpi++) ConsiderCircle(circle, seen, greatPowers[gpi]);
        if (worstRival is not null)
        {
            var live = Warfare.LiveWars(campaign);
            for (var index = 0; index < live.Count; index++)
            {
                var war = live[index];
                if (war.Ended || !war.Involves(worstRival.Id)) continue;
                ConsiderCircle(circle, seen, campaign.NationById(war.AttackerId == worstRival.Id ? war.DefenderId : war.AttackerId));
            }
        }
    }

    /// <summary>How much ground a country holds, from the day's table.</summary>
    internal static int RegionsHeldBy(Campaign campaign, int mapIndex)
    {
        if (campaign is null) return 0;
        EnsureDailyTables(campaign);
        return TablesOf(campaign).GetRegionCount(mapIndex);
    }

    private readonly struct DueEntry
    {
        public readonly Nation Nation;
        public readonly bool IsHuman;
        public readonly bool DiplomacyDue;
        public readonly bool EconomyDue;
        public readonly bool WarmakingDue;

        public DueEntry(Nation nation, bool isHuman, bool diplomacyDue, bool economyDue, bool warmakingDue)
        {
            Nation = nation;
            IsHuman = isHuman;
            DiplomacyDue = diplomacyDue;
            EconomyDue = economyDue;
            WarmakingDue = warmakingDue;
        }
    }

    private sealed class DueSlot
    {
        public int NationId = -1;
        public readonly List<Nation> Circle = new();
        public readonly HashSet<int> CircleSeen = new();
        public readonly List<InternationalOrganization> CircleOrgs = new(8);
        public readonly List<WeeklyPairPrecheck> Prechecks = new();

        public bool HasWarmaking;
        public readonly List<int> ReachableTargets = new();
        public readonly HashSet<int> ReachableSeen = new();
        public readonly Dictionary<int, float> OverseasDistance = new();
        public bool ComputedNewOverseas;
        public int NewHulls;
        public List<int> NewOverseasTargets;
        public readonly List<float> Judgements = new();

        public void Reset(int nationId)
        {
            NationId = nationId;
            Circle.Clear();
            CircleSeen.Clear();
            CircleOrgs.Clear();
            Prechecks.Clear();
            HasWarmaking = false;
            ReachableTargets.Clear();
            ReachableSeen.Clear();
            OverseasDistance.Clear();
            ComputedNewOverseas = false;
            NewHulls = 0;
            NewOverseasTargets = null;
            Judgements.Clear();
        }
    }

    [ThreadStatic] private static List<DueEntry> _dueEntriesScratch;
    [ThreadStatic] private static List<DueSlot> _dueSlotsScratch;
    [ThreadStatic] private static HashSet<int> _mutatedNationsScratch;
    [ThreadStatic] private static HashSet<long> _mutatedPairsScratch;
    [ThreadStatic] private static List<(Nation Friend, float Opinion, int CircleIdx)> _friendlyTriplesScratch;

    private static IEnumerable<int> ThinkAboutTheNeighbours(Campaign campaign)
    {
        var tables = TablesOf(campaign);
        tables.InStatecraftTick = true;
        tables.InStatecraftParallel = false;
        try
        {
            var active = campaign.ActiveNations;
            var due = _dueEntriesScratch ??= new List<DueEntry>(64);
            due.Clear();
            var elapsed = campaign.ElapsedDays;
            var checkCalm = campaign.Defines.AiCalmCadenceDays > 1;
            var nations = campaign.Nations;
            var maxNationId = nations.Count;
            for (var i = 0; i < nations.Count; i++)
                if (nations[i].Id >= maxNationId) maxNationId = nations[i].Id + 1;

            tables.EnsureWarSummary(campaign);
            if (checkCalm) tables.EnsurePendingUltimatums(campaign, maxNationId);

            for (var index = 0; index < active.Count; index++)
            {
                var nation = active[index];
                if (nation.Population <= 0) continue;
                var day = elapsed + nation.Id;
                var isHuman = campaign.IsHumanControlled(nation);
                if (isHuman)
                {
                    var eco = day % 30 == 0;
                    var dip = day % 7 == 0 && Delegation.Holds(nation, Delegation.Diplomacy);
                    if (eco || dip) due.Add(new DueEntry(nation, true, dip, eco, false));
                    continue;
                }

                int diplomacyDays, warmakingDays;
                var inWar = tables.IsAtWarFast(nation.Id);
                if (checkCalm && IsCalmAiTableFast(tables, nation, inWar))
                {
                    CalmCadences(campaign, nation, out diplomacyDays, out warmakingDays);
                }
                else
                {
                    diplomacyDays = 7;
                    warmakingDays = 11;
                }
                var dipDue = day % diplomacyDays == 0;
                var ecoDue = day % 30 == 0;
                var warDue = day % warmakingDays == 0;
                if (dipDue || ecoDue || warDue)
                    due.Add(new DueEntry(nation, false, dipDue, ecoDue, warDue));
            }

            var dueCount = due.Count;
            if (dueCount == 0) yield break;
            if (dueCount > 1)
                due.Sort(static (left, right) => left.Nation.Id.CompareTo(right.Nation.Id));

            // Phase 1: warm shared caches once, then pre-evaluate read-only checks across all due nations
            // using DeterministicParallel.ForRange (MT == ST identical slot outputs).
            EnsureDailyTables(campaign);
            if (tables.FriendsDay != elapsed)
            {
                tables.FriendsDay = elapsed;
                campaign.Caches.Protectors.CopyProtectorIdsInto(campaign, tables.FriendsOf);
            }
            InternationalOrganizations.WarmDefencePartners(campaign);
            DiplomaticOutreach.WarmCensus(campaign);
            EnsureGeography(campaign);
            _ = campaign.Caches.Protectors.AlliesOf(campaign, 0);
            if (tables.OverseasNationCount != active.Count)
            {
                tables.Overseas.Clear();
                tables.OverseasNationCount = active.Count;
            }
            for (var i = 0; i < active.Count; i++) active[i].CachedSocialKey();

            tables.EnsureFleetHulls(campaign, maxNationId);
            tables.EnsureLandLeases(campaign, maxNationId);
            tables.EnsureConstructionIndex(campaign, maxNationId);
            tables.EnsureWarSummary(campaign);

            var anyWarmaking = false;
            var anyDiplomacy = false;
            var checkFormables = campaign.FeatureEnabled("formable_nations");
            for (var i = 0; i < dueCount; i++)
            {
                var e = due[i];
                anyDiplomacy |= e.DiplomacyDue;
                _ = NeighboursOf(campaign, e.Nation.MapIndex);
                if (e.WarmakingDue && !e.IsHuman)
                {
                    anyWarmaking = true;
                    if (checkFormables && !string.IsNullOrEmpty(e.Nation.ConsolidationProject))
                        _ = Consolidation.WarValue(campaign, e.Nation, e.Nation);
                }
            }
            if (anyWarmaking)
            {
                foreach (var _ in BorderShape.EnsureStages(campaign)) { }
                NuclearPosture.WarmUmbrellaCache(campaign);
            }
            campaign.Caches.TerritorialDisputes.WarmForTick(campaign);

            var slots = _dueSlotsScratch ??= new List<DueSlot>(64);
            while (slots.Count < dueCount) slots.Add(new DueSlot());
            for (var i = 0; i < dueCount; i++) slots[i].Reset(due[i].Nation.Id);

            var defines = campaign.Defines;
            var identityOn = campaign.FeatureEnabled("state_identity");
            var intelligenceOn = campaign.FeatureEnabled("intelligence");
            var standingMultiMask = ComputeStandingMultiMask();
            var scanMemory = WeeklyScanOf(campaign);
            // Until this parallel batch joins, all actors see the same borders,
            // wars and organisations. The serial commit may change them again.
            var lod = anyDiplomacy && NormalizeDiplomaticLodMode(defines.AiDiplomacyLodMode) != "full"
                ? GetLodSnapshot(campaign, fastInTick: true) : null;
            var minHulls = defines.AiInvasionMinimumHulls;
            var reach = defines.AiInvasionSearchDegrees;
            var wantedOverseas = Math.Max(1, defines.AiOverseasTargetsConsidered);
            var canDeclareWar = defines.AiMayDeclareWar;
            var warSupportFloor = defines.AiWarSupportFloor;
            var stabilityFloor = defines.AiWarStabilityFloor;
            var treasuryFloor = defines.AiTreasuryFloor;

            tables.InStatecraftParallel = true;
            try
            {
                DeterministicParallel.ForRange(campaign, 0, dueCount, (from, to) =>
                {
                    for (var i = from; i < to; i++)
                    {
                        var e = due[i];
                        var slot = slots[i];
                        var nation = e.Nation;
                        if (e.DiplomacyDue)
                        {
                            BuildCircleInto(campaign, tables, nation, campaign.NationById(nation.WarPlanTargetId),
                                slot.Circle, slot.CircleSeen, slot.CircleOrgs);
                            var circleCount = slot.Circle.Count;
                            if (circleCount > 0)
                            {
                                var neighbours = NeighboursOf(campaign, nation.MapIndex);
                                var borderSet = neighbours as HashSet<int>;
                                var myStrength = M.Max(0.01f, Strength(campaign, nation));
                                using var batchProbe = ProfileDiplomacyBoundary
                                    ? SimProfiler.Measure("    dip:precheck-worker") : default;
                                var cadenceWeeks = lod is null ? 1 : BackgroundCadenceWeeks(campaign, nation, lod);
                                for (var ci = 0; ci < circleCount; ci++)
                                {
                                    var partner = slot.Circle[ci];
                                    if (partner is null || partner.Id == nation.Id)
                                    {
                                        slot.Prechecks.Add(new WeeklyPairPrecheck { Unchanged = true });
                                        continue;
                                    }
                                    var borders = borderSet is not null
                                        ? borderSet.Contains(partner.MapIndex)
                                        : neighbours.Contains(partner.MapIndex);
                                    var pre = PrecheckWeeklyPair(campaign, scanMemory, nation, partner, borders, myStrength,
                                        identityOn, intelligenceOn, standingMultiMask, lod, cadenceWeeks);
                                    slot.Prechecks.Add(pre);
                                }
                            }
                        }

                        if (e.WarmakingDue && !e.IsHuman && canDeclareWar &&
                            !tables.IsAtWarFast(nation.Id) &&
                            nation.WarSupport >= warSupportFloor &&
                            nation.Stability >= stabilityFloor &&
                            AiFiscalPolicy.Assess(campaign, nation, treasuryFloor).CanSpend)
                        {
                            slot.HasWarmaking = true;
                            var targets = slot.ReachableTargets;
                            var seenT = slot.ReachableSeen;
                            var landNeighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex);
                            if (landNeighbours is HashSet<int> landSet)
                            {
                                foreach (var mapIndex in landSet)
                                    if (seenT.Add(mapIndex)) targets.Add(mapIndex);
                            }
                            else
                            {
                                foreach (var mapIndex in landNeighbours)
                                    if (seenT.Add(mapIndex)) targets.Add(mapIndex);
                            }
                            var landCount = targets.Count;

                            var navHulls = tables.GetFleetHulls(nation.Id, out var navLat, out var navLon);
                            if (navHulls >= minHulls)
                            {
                                if (tables.Overseas.TryGetValue(nation.Id, out var cachedOv) && cachedOv.Hulls == navHulls)
                                {
                                    var ovTargets = cachedOv.Targets;
                                    for (var oi = 0; oi < ovTargets.Count; oi++)
                                        if (seenT.Add(ovTargets[oi])) targets.Add(ovTargets[oi]);
                                }
                                else
                                {
                                    var ov = cachedOv.Targets is not null ? new List<int>(cachedOv.Targets.Count) : new List<int>();
                                    var dist = slot.OverseasDistance;
                                    var tree = tables.NationSpatialTree ?? EnsureNationSpatialTree(tables, active, elapsed);
                                    CollectOverseasCandidatesRBush(tree, nation.Id, navLat, navLon, reach, ov, dist);
                                    ov.Sort((left, right) =>
                                    {
                                        var order = dist.GetValueOrDefault(left, float.MaxValue)
                                            .CompareTo(dist.GetValueOrDefault(right, float.MaxValue));
                                        return order != 0 ? order : left.CompareTo(right);
                                    });
                                    if (ov.Count > wantedOverseas) ov.RemoveRange(wantedOverseas, ov.Count - wantedOverseas);
                                    dist.Clear();
                                    slot.ComputedNewOverseas = true;
                                    slot.NewHulls = navHulls;
                                    slot.NewOverseasTargets = ov;
                                    for (var oi = 0; oi < ov.Count; oi++)
                                        if (seenT.Add(ov[oi])) targets.Add(ov[oi]);
                                }
                            }

                            var tCount = targets.Count;
                            if (tCount > 0)
                            {
                                var warCtx = BuildWarNationContext(campaign, nation);
                                var hasNavalHulls = navHulls > 0;
                                for (var ri = 0; ri < tCount; ri++)
                                {
                                    var other = campaign.NationByMapIndex(targets[ri]);
                                    if (other is null || other.Id == nation.Id ||
                                        (campaign.IsHumanControlled(other) && !defines.AiMayAttackPlayer))
                                    {
                                        slot.Judgements.Add(float.NaN);
                                        continue;
                                    }
                                    var sharesLandBorder = ri < landCount && other.MapIndex == targets[ri];
                                    var allied = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id) is { Stance: DiplomaticStance.Allied };
                                    if (!allied && !CampaignDiplomacy.CanDeclareWarQuietFast(campaign, nation.Id, other.Id,
                                            checkAtWar: false, knownSharesLandBorder: sharesLandBorder, attackerHasFleets: hasNavalHulls))
                                    {
                                        slot.Judgements.Add(float.NegativeInfinity);
                                        continue;
                                    }
                                    var judgement = JudgeWarForReadOnly(campaign, nation, other, in warCtx);
                                    var appetite = AnnexationAmbition.Appetite(campaign, nation, other);
                                    if (appetite > 0f) judgement += defines.AiAnnexationTargetBonus * appetite;
                                    if (allied && judgement <= 0f)
                                    {
                                        slot.Judgements.Add(float.NegativeInfinity);
                                        continue;
                                    }
                                    if (!sharesLandBorder)
                                        judgement -= defines.AiOverseasCaution;
                                    slot.Judgements.Add(judgement);
                                }
                            }
                        }
                    }
                }, minItems: 8);
            }
            finally
            {
                tables.InStatecraftParallel = false;
            }

            // Commit any newly built Overseas target caches deterministically in ascending order.
            for (var i = 0; i < dueCount; i++)
            {
                var slot = slots[i];
                if (slot.ComputedNewOverseas)
                    tables.Overseas[slot.NationId] = (slot.NewHulls, slot.NewOverseasTargets);
            }

            // Phase 2: apply actions sequentially in strictly ascending Nation.Id order.
            var mutatedNations = _mutatedNationsScratch ??= new HashSet<int>();
            mutatedNations.Clear();
            var mutatedPairs = _mutatedPairsScratch ??= new HashSet<long>(PairKeyComparer.Instance);
            mutatedPairs.Clear();
            var worldInvalidated = false;

            for (var index = 0; index < dueCount; index++)
            {
                var entry = due[index];
                var slot = worldInvalidated ? null : slots[index];
                var warRev = campaign.WarRevision;
                var allianceRev = DiplomaticRelation.AllianceStanceVersion;
                var protectorRev = DiplomaticRelation.ProtectorMutationVersion;
                var ownershipRev = campaign.OwnershipRevision;
                tables.EnsureWarSummary(campaign);
                var nationInWar = tables.IsAtWarFast(entry.Nation.Id);
                using var steps = ThinkTodayStages(campaign, entry, slot, mutatedNations, mutatedPairs,
                    worldInvalidated, nationInWar, intelligenceOn, standingMultiMask).GetEnumerator();
                while (true)
                {
                    bool more;
                    using (SimProfiler.Measure("statecraft")) more = steps.MoveNext();
                    if (!more) break;
                    yield return 0;
                }
                if (warRev != campaign.WarRevision ||
                    allianceRev != DiplomaticRelation.AllianceStanceVersion ||
                    protectorRev != DiplomaticRelation.ProtectorMutationVersion ||
                    ownershipRev != campaign.OwnershipRevision)
                    worldInvalidated = true;
                // Between countries only when the frame's slice is spent: a yield is not part of
                // the world, and an unconditional one was a trip through every enclosing stage for
                // each of the day's due countries.
                if (Campaign.StageOverdue()) yield return 0;
            }
            mutatedNations.Clear();
            mutatedPairs.Clear();
            for (var i = 0; i < dueCount; i++) slots[i].Reset(-1);
            due.Clear();
        }
        finally
        {
            tables.InStatecraftParallel = false;
            tables.InStatecraftTick = false;
            campaign.Caches.TerritorialDisputes.EndTick();
        }
    }

    internal static bool InAnyWar(Campaign campaign, int nationId)
    {
        var liveWars = Warfare.LiveWars(campaign);
        for (var i = 0; i < liveWars.Count; i++)
        {
            var w = liveWars[i];
            if (!w.Ended && w.Involves(nationId)) return true;
        }
        return false;
    }

    internal static bool HasPendingPeaceOffer(Campaign campaign, int nationId)
    {
        var liveWars = Warfare.LiveWars(campaign);
        for (var i = 0; i < liveWars.Count; i++)
        {
            var w = liveWars[i];
            if (!w.Ended && w.Involves(nationId) && w.PendingOfferFromId >= 0) return true;
        }
        return false;
    }

    internal static bool HasPendingUltimatum(Campaign campaign, int nationId)
    {
        if (campaign.UltimatumPapers.Count == 0) return false;
        for (var i = 0; i < campaign.UltimatumPapers.Count; i++)
        {
            var paper = campaign.UltimatumPapers[i];
            if (paper.Pending && (paper.FromId == nationId || paper.ToId == nationId)) return true;
        }
        return false;
    }

    internal static bool IsCalmAi(Campaign campaign, Nation nation) =>
        !campaign.IsHumanControlled(nation) && IsCalmAiFast(campaign, nation, InAnyWar(campaign, nation.Id));

    private static bool IsCalmAiTableFast(DailyTables tables, Nation nation, bool inWar)
    {
        if (inWar) return false;
        if (nation.WarPlanTargetId > 0) return false;
        if (nation.DomesticCrisis is { } crisis && (crisis.CoupPressure > 0.35f || crisis.DaysAboveThreshold > 0)) return false;
        if (tables.HasPendingPeaceFast(nation.Id)) return false;
        if (tables.HasPendingUltimatumFast(nation.Id)) return false;
        return true;
    }

    private static bool IsCalmAiFast(Campaign campaign, Nation nation, bool inWar)
    {
        if (inWar) return false;
        if (nation.WarPlanTargetId > 0) return false;
        if (nation.DomesticCrisis is { } crisis && (crisis.CoupPressure > 0.35f || crisis.DaysAboveThreshold > 0)) return false;
        if (HasPendingPeaceOffer(campaign, nation.Id)) return false;
        if (HasPendingUltimatum(campaign, nation.Id)) return false;
        return true;
    }

    private static void CalmCadences(Campaign campaign, Nation nation, out int diplomacyDays, out int warmakingDays)
    {
        var cadence = Math.Max(2, campaign.Defines.AiCalmCadenceDays);
        var regionsHeld = campaign.StatesOf(nation).Length;
        var isMajor = nation.Population >= 25_000_000 || nation.Gdp >= 400f || regionsHeld >= 12;
        var isMicro = !isMajor && regionsHeld <= 2 && nation.Population < 5_000_000;
        diplomacyDays = isMajor ? Math.Max(7, cadence) : Math.Max(14, cadence * 2);
        warmakingDays = isMajor ? Math.Max(14, cadence * 2)
            : isMicro ? Math.Max(28, cadence * 4)
            : Math.Max(21, cadence * 3);
    }

    private static IEnumerable<int> ThinkTodayStages(Campaign campaign, DueEntry entry, DueSlot slot,
        HashSet<int> mutatedNations, HashSet<long> mutatedPairs, bool worldInvalidated,
        bool nationInWar, bool intelligenceOn, int standingMultiMask)
    {
        var nation = entry.Nation;
        // A player's country is governed by its player - except for the portfolios that
        // player has handed to its own civil service, which are run here on the same
        // monthly beat as everybody else's. See `Delegation`.
        if (entry.IsHuman)
        {
            if (entry.EconomyDue)
                using (SimProfiler.Measure("  ai:delegated")) Delegation.Tick(campaign, nation, scheduled: true);
            // The foreign ministry keeps the same weekly round as everybody else's.
            if (entry.DiplomacyDue)
                using (SimProfiler.Measure("  ai:delegated"))
                    foreach (var _ in DiplomacyStages(campaign, nation, slot, mutatedNations, mutatedPairs,
                        worldInvalidated, nationInWar, intelligenceOn, standingMultiMask)) { }
            yield break;
        }

        if (entry.DiplomacyDue)
        {
            foreach (var _ in DiplomacyStages(campaign, nation, slot, mutatedNations, mutatedPairs,
                worldInvalidated, nationInWar, intelligenceOn, standingMultiMask)) yield return 0;
            if (Campaign.StageOverdue()) yield return 0;
        }
        if (entry.EconomyDue)
        {
            if (Campaign.StageOverdue()) yield return 0;
            using (SimProfiler.Measure("  ai:economy")) Economy(campaign, nation, nationInWar);
            mutatedNations.Add(nation.Id);
            campaign.Caches.TerritorialDisputes.Invalidate();
            if (Campaign.StageOverdue()) yield return 0;
        }
        if (entry.WarmakingDue)
        {
            using var warSteps = WarmakingStages(campaign, nation, slot, mutatedNations, mutatedPairs, worldInvalidated).GetEnumerator();
            while (true)
            {
                bool more;
                using (SimProfiler.Measure("  ai:warmaking")) more = warSteps.MoveNext();
                if (!more) break;
                yield return 0;
            }
            mutatedNations.Add(nation.Id);
            campaign.Caches.TerritorialDisputes.Invalidate();
        }
    }

    /// <summary>Countries this one can walk to. One shared index, built once per map change.</summary>
    public static IReadOnlyCollection<int> NeighboursOf(Campaign campaign, int nationMapIndex) =>
        CampaignDiplomacy.Neighbours(campaign, nationMapIndex);

    [ThreadStatic] private static List<int> _reachableTargetsScratch;
    [ThreadStatic] private static HashSet<int> _reachableSeenScratch;
    [ThreadStatic] private static Dictionary<int, float> _overseasDistanceScratch;
    private static List<int> ReachableTargets => _reachableTargetsScratch ??= new();
    private static HashSet<int> ReachableSeen => _reachableSeenScratch ??= new();
    private static Dictionary<int, float> OverseasDistance => _overseasDistanceScratch ??= new();

    private static IReadOnlyList<int> Reachable(Campaign campaign, Nation nation)
    {
        var tables = TablesOf(campaign);
        var active = campaign.ActiveNations;
        if (tables.OverseasNationCount != active.Count)
        {
            tables.Overseas.Clear();
            tables.OverseasNationCount = active.Count;
        }
        ReachableTargets.Clear();
        ReachableSeen.Clear();
        var landNeighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex);
        if (landNeighbours is HashSet<int> landSet)
        {
            foreach (var mapIndex in landSet)
                if (ReachableSeen.Add(mapIndex)) ReachableTargets.Add(mapIndex);
        }
        else
        {
            foreach (var mapIndex in landNeighbours)
                if (ReachableSeen.Add(mapIndex)) ReachableTargets.Add(mapIndex);
        }

        var hulls = 0;
        var fromLatitude = 0f;
        var fromLongitude = 0f;
        foreach (var fleet in campaign.Fleets)
        {
            if (fleet.NationId != nation.Id || fleet.Hulls <= 0) continue;
            if (hulls == 0) { fromLatitude = fleet.HomeLatitude; fromLongitude = fleet.HomeLongitude; }
            hulls += fleet.Hulls;
        }
        if (hulls < campaign.Defines.AiInvasionMinimumHulls) return ReachableTargets;

        if (!tables.Overseas.TryGetValue(nation.Id, out var cached) || cached.Hulls != hulls)
        {
            var targets = cached.Targets ?? new List<int>();
            targets.Clear();
            var reach = campaign.Defines.AiInvasionSearchDegrees;
            var wanted = Math.Max(1, campaign.Defines.AiOverseasTargetsConsidered);
            var tree = tables.NationSpatialTree ?? EnsureNationSpatialTree(tables, active, campaign.ElapsedDays);
            CollectOverseasCandidatesRBush(tree, nation.Id, fromLatitude, fromLongitude, reach, targets, OverseasDistance);
            targets.Sort((left, right) =>
            {
                var order = OverseasDistance.GetValueOrDefault(left, float.MaxValue)
                    .CompareTo(OverseasDistance.GetValueOrDefault(right, float.MaxValue));
                return order != 0 ? order : left.CompareTo(right);
            });
            if (targets.Count > wanted) targets.RemoveRange(wanted, targets.Count - wanted);
            OverseasDistance.Clear();
            cached = (hulls, targets);
            tables.Overseas[nation.Id] = cached;
        }

        foreach (var mapIndex in cached.Targets)
            if (ReachableSeen.Add(mapIndex)) ReachableTargets.Add(mapIndex);
        return ReachableTargets;
    }

}
