using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using RBush;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // --------------------------------------------------------------- diplomacy ---------

    // Optional split of existing profiler buckets, without extra timers per pair.
    private static readonly bool ProfileDiplomacyBoundary =
        string.Equals(Environment.GetEnvironmentVariable("DOF_PROFILE_DIPLOMACY_BOUNDARY"), "1", StringComparison.Ordinal);


    private static bool RivalTrigger(Campaign campaign, Nation nation, Nation rival,
        DiplomaticRelation relation, float opinion) =>
        rival is not null &&
        (opinion <= campaign.Defines.AiRivalryThreshold ||
         (relation is not { Stance: DiplomaticStance.Allied } &&
          (LostLands.HasClaimedLand(campaign, nation, rival, includeEmptyHomeland: true) ||
           BorderShape.Grievance(campaign, nation, rival) > 0.25f)));

    private static IEnumerable<int> DiplomacyStages(Campaign campaign, Nation nation, DueSlot slot = null,
        HashSet<int> mutatedNations = null, HashSet<long> mutatedPairs = null, bool worldInvalidated = false,
        bool? nationInWar = null, bool? intelligenceEnabled = null, int standingMultiMask = -1)
    {
        var defines = campaign.Defines;
        Nation bestFriend = null;
        Nation worstRival = null;
        DiplomaticRelation bestFriendRelation = null;
        DiplomaticRelation worstRivalRelation = null;
        var bestOpinion = float.MinValue;
        var worstOpinion = float.MaxValue;
        var canUseSlot = !worldInvalidated && slot is not null && (mutatedNations is null || !mutatedNations.Contains(nation.Id));
        var neighbours = NeighboursOf(campaign, nation.MapIndex);
        var myStrength = M.Max(0.01f, Strength(campaign, nation));
        var identityOn = campaign.FeatureEnabled("state_identity");
        var intelligenceOn = intelligenceEnabled ?? campaign.FeatureEnabled("intelligence");
        var inWar = nationInWar ?? InAnyWar(campaign, nation.Id);
        var scanMemory = WeeklyScanOf(campaign);
        List<Nation> circle;

        using (SimProfiler.Measure("  ai:diplomacy"))
        {
            using (SimProfiler.Measure("    dip:circle"))
            {
                if (canUseSlot)
                {
                    circle = slot.Circle;
                }
                else
                {
                    BuildCircle(campaign, nation, campaign.NationById(nation.WarPlanTargetId));
                    circle = Circle;
                }
            }
            if (circle.Count == 0)
            {
                if (TryOfferCrisisGrant(campaign, nation)) { mutatedNations?.Add(nation.Id); yield break; }
                if (TryHedgeSupply(campaign, nation)) mutatedNations?.Add(nation.Id);
                yield break;
            }
        }

        var circleCount = circle.Count;
        var slots = System.Buffers.ArrayPool<WeeklyPairPrecheck>.Shared.Rent(circleCount);
        var usePrechecks = canUseSlot && slot.Prechecks.Count == circleCount;
        try
        {
            using (SimProfiler.Measure("  ai:diplomacy"))
            using (SimProfiler.Measure(ProfileDiplomacyBoundary ? "    dip:precheck-batch" : "    dip:opinions"))
            {
                if (usePrechecks)
                {
                    var borderSet = neighbours as HashSet<int>;
                    for (var i = 0; i < circleCount; i++)
                    {
                        var partner = circle[i];
                        if (partner is null || partner.Id == nation.Id ||
                            ((mutatedNations is null || !mutatedNations.Contains(partner.Id)) &&
                             (mutatedPairs is null || !mutatedPairs.Contains(WeeklyPairKey(nation.Id, partner.Id)))))
                        {
                            slots[i] = slot.Prechecks[i];
                            continue;
                        }
                        var borders = borderSet is not null
                            ? borderSet.Contains(partner.MapIndex)
                            : neighbours.Contains(partner.MapIndex);
                        slots[i] = PrecheckWeeklyPair(campaign, scanMemory, nation, partner, borders, myStrength,
                            identityOn, intelligenceOn, standingMultiMask);
                    }
                }
                else
                {
                    nation.CachedSocialKey();
                    for (var ci = 0; ci < circleCount; ci++) circle[ci]?.CachedSocialKey();
                    var borderSet = neighbours as HashSet<int>;
                    if (circleCount >= 96 && DeterministicParallel.Enabled(campaign))
                    {
                        DeterministicParallel.ForRange(campaign, 0, circleCount, (from, to) =>
                        {
                            for (var i = from; i < to; i++)
                            {
                                var partner = circle[i];
                                if (partner is null || partner.Id == nation.Id)
                                {
                                    slots[i] = new WeeklyPairPrecheck { Unchanged = true };
                                    continue;
                                }
                                var borders = borderSet is not null
                                    ? borderSet.Contains(partner.MapIndex)
                                    : neighbours.Contains(partner.MapIndex);
                                slots[i] = PrecheckWeeklyPair(campaign, scanMemory, nation, partner, borders, myStrength,
                                    identityOn, intelligenceOn, standingMultiMask);
                            }
                        }, minItems: 48);
                    }
                    else
                    {
                        for (var i = 0; i < circleCount; i++)
                        {
                            var partner = circle[i];
                            if (partner is null || partner.Id == nation.Id)
                            {
                                slots[i] = new WeeklyPairPrecheck { Unchanged = true };
                                continue;
                            }
                            var borders = borderSet is not null
                                ? borderSet.Contains(partner.MapIndex)
                                : neighbours.Contains(partner.MapIndex);
                            slots[i] = PrecheckWeeklyPair(campaign, scanMemory, nation, partner, borders, myStrength,
                                identityOn, intelligenceOn, standingMultiMask);
                        }
                    }
                }
            }

            for (var ci = 0; ci < circleCount; ci++)
            {
                var other = circle[ci];
                if (other is null || other.Id == nation.Id) continue;
                var pre = slots[ci];
                DiplomaticRelation relation;
                if (pre.Unchanged)
                {
                    relation = pre.Peeked;
                }
                else
                {
                    // Only when the frame's slice is spent; the forced yield every eight written
                    // pairs was a trip through every enclosing stage and its profiler scopes.
                    if (Campaign.StageOverdue()) yield return 0;
                    using (SimProfiler.Measure("  ai:diplomacy"))
                    using (SimProfiler.Measure(ProfileDiplomacyBoundary ? "    dip:commit-opinion" : "    dip:opinions"))
                    {
                        var assessedDayBefore = other.AssessedDay;
                        var assessedStrengthBefore = other.AssessedStrength;
                        if (CommitWeeklyPair(campaign, scanMemory, nation, other, myStrength, identityOn, pre, out relation))
                        {
                            mutatedPairs?.Add(WeeklyPairKey(nation.Id, other.Id));
                            if (other.AssessedDay != assessedDayBefore || other.AssessedStrength != assessedStrengthBefore)
                                mutatedNations?.Add(other.Id);
                        }
                    }
                    slots[ci].Peeked = relation;
                }
                if (relation is null || relation.Stance == DiplomaticStance.AtWar) continue;
                if (relation.Opinion > bestOpinion) { bestOpinion = relation.Opinion; bestFriend = other; bestFriendRelation = relation; }
                if (relation.Opinion < worstOpinion) { worstOpinion = relation.Opinion; worstRival = other; worstRivalRelation = relation; }
            }

        using (SimProfiler.Measure("  ai:diplomacy"))
        {

        if (bestFriend is not null && bestOpinion >= defines.AiFriendshipThreshold &&
            MathF.Abs(bestOpinion) >= MathF.Abs(worstOpinion))
        {
            using var friendlySample = SimProfiler.Measure("    dip:friendly");
            DiplomaticOutreach.WarmCensus(campaign);
            var pairs = _friendlyTriplesScratch ??= new List<(Nation Friend, float Opinion, int CircleIdx)>(16);
            pairs.Clear();
            for (var ci = 0; ci < circleCount; ci++)
            {
                var other = circle[ci];
                if (other is null || other.Id == nation.Id) continue;
                var bond = slots[ci].Peeked;
                if (bond is null) continue;
                if (bond.Stance != DiplomaticStance.AtWar &&
                    bond.Opinion >= defines.AiFriendshipThreshold)
                    pairs.Add((other, bond.Opinion, ci));
            }
            if (pairs.Count > 1)
                pairs.Sort(static (left, right) =>
                {
                    var byOpinion = right.Opinion.CompareTo(left.Opinion);
                    return byOpinion != 0 ? byOpinion : left.Friend.Id.CompareTo(right.Friend.Id);
                });
            var canConfrontRival = RivalTrigger(campaign, nation, worstRival, worstRivalRelation, worstOpinion);
            var didFriendlyMove = false;
            var tables = TablesOf(campaign);
            var missionScan = tables.MissionScan;
            missionScan.Reset(campaign, nation.Id);
            var allianceScan = AllianceScanFor(campaign);
            var friendBorders = neighbours as HashSet<int>;
            var limit = Math.Min(8, pairs.Count);
            for (var fi = 0; fi < limit; fi++)
            {
                var (friend, _, ci) = pairs[fi];
                var friendMutated = (mutatedNations is not null && mutatedNations.Contains(friend.Id)) ||
                                    (mutatedPairs is not null && mutatedPairs.Contains(WeeklyPairKey(nation.Id, friend.Id)));
                if (usePrechecks && slots[ci].Unchanged && !friendMutated)
                {
                    if (slots[ci].SkipFriendly) continue;
                }
                else
                {
                    var bordersFriend = friendBorders is not null
                        ? friendBorders.Contains(friend.MapIndex)
                        : neighbours.Contains(friend.MapIndex);
                    if (SkipUnchangedFriendly(campaign, nation, friend, bordersFriend)) continue;
                }
                if (TryFriendlyMove(campaign, nation, friend, missionScan, allianceScan, inWar))
                {
                    mutatedNations?.Add(nation.Id);
                    mutatedNations?.Add(friend.Id);
                    if (!canConfrontRival) yield break;
                    didFriendlyMove = true;
                    break;
                }
            }
            if (didFriendlyMove)
            {
                var relation = worstRivalRelation ?? CampaignDiplomacy.Get(campaign, nation.Id, worstRival.Id);
                CampaignDiplomacy.RefreshExpiredTruce(campaign, relation);
                if (relation.Stance is DiplomaticStance.Neutral or DiplomaticStance.Friendly)
                {
                    var lastAction = relation.LastActionDay;
                    new DenounceCommand { IssuerId = nation.Id, TargetId = worstRival.Id }.Apply(campaign);
                    if (relation.LastActionDay != lastAction)
                    {
                        Count("denounced");
                        mutatedNations?.Add(nation.Id);
                        mutatedNations?.Add(worstRival.Id);
                    }
                }
                else if (relation.Stance != DiplomaticStance.Truce && ActShortOfWar(campaign, nation, worstRival))
                {
                    mutatedNations?.Add(nation.Id);
                    mutatedNations?.Add(worstRival.Id);
                }
                yield break;
            }
        }
        }
        }
        finally
        {
            System.Buffers.ArrayPool<WeeklyPairPrecheck>.Shared.Return(slots, clearArray: true);
        }
        using (SimProfiler.Measure("  ai:diplomacy"))
        {

        // Frightened, and somebody large enough to be worth asking: ask for a guarantee.
        //
        // Not courtship. Courting a distant great power costs a week now and pays in five
        // months for a pact and two years for an alliance, which is past the end of most
        // campaigns - two versions of that were measured and both cost seventeen pacts and
        // bought nothing. A guarantee is the instrument that fits: it commits nothing until
        // somebody attacks, it is decided in one week rather than two years, and it makes
        // the country asking measurably less worth invading, because the war judgement
        // counts a guarantor exactly as it counts an ally.
        float? worstRivalStrength = null;
        float GetWorstRivalStrength() => worstRivalStrength ??= CampaignIntel.EstimatedStrength(campaign, nation.Id, worstRival);

        using (SimProfiler.Measure("    dip:shelter"))
        if (worstRival is not null && worstOpinion <= defines.AiRivalryThreshold &&
            GetWorstRivalStrength() >
            Strength(campaign, nation) * defines.AiCounterweightFear &&
            AskForShelter(campaign, nation, worstRival))
        {
            mutatedNations?.Add(nation.Id);
            yield break;
        }

        // Nobody shelters us for free: offer the most willing power money for a guarantee (AiDealTerms).
        using (SimProfiler.Measure("    dip:buy_shelter"))
        if (worstRival is not null && worstOpinion <= defines.AiRivalryThreshold &&
            GetWorstRivalStrength() > Strength(campaign, nation) * defines.AiCounterweightFear &&
            TryBuyShelter(campaign, nation, worstRival, out var shelterPatronId))
        {
            mutatedNations?.Add(nation.Id);
            if (shelterPatronId >= 0) mutatedNations?.Add(shelterPatronId);
            yield break;
        }

        // Still frightened, and no patron came: buy the bully's peace outright. A weak
        // country cannot out-build the gap, but it can pay for a pact with the neighbour
        // it fears - the deal table's own rule that the strong side does not sell what it
        // could take, so the cheque only ever lands where the fear was real.
        // And only from somebody who could actually come - a neighbour, or a power that can put
        // an army ashore - and is a real danger rather than merely disliked. Canada was paying
        // Germany eight billion for a pact across the Atlantic.
        // Check the cheap refusal gates first. Naval feasibility performs real route
        // searches; an existing pact or an insufficient threat makes that work pointless.
        // The weekly opinion pass has already refreshed this rival's intelligence estimate.
        using (SimProfiler.Measure("    dip:buy_peace"))
        if (worstRival is not null && worstOpinion <= defines.AiRivalryThreshold &&
            nation.Treasury > 0.01f &&
            worstRivalRelation is { NonAggressionPact: false, Stance: not DiplomaticStance.AtWar } &&
            Strength(campaign, nation) < GetWorstRivalStrength() &&
            ThreatPosture.ThreatOf(campaign, nation, worstRival) >= defines.AiBuyPeaceThreat &&
            (neighbours.Contains(worstRival.MapIndex) || CanStageWar(campaign, worstRival, nation)) &&
            BuyPeace(campaign, nation, worstRival))
        {
            mutatedNations?.Add(nation.Id);
            mutatedNations?.Add(worstRival.Id);
            yield break;
        }

        // A stronger rival claims our land: offer money for the claim, before it becomes a war (AiDealTerms).
        using (SimProfiler.Measure("    dip:recognise_border"))
        if (worstRival is not null && worstRivalRelation is not { Stance: DiplomaticStance.AtWar } &&
            TryRecogniseBorder(campaign, nation, worstRival))
        {
            mutatedNations?.Add(nation.Id);
            mutatedNations?.Add(worstRival.Id);
            yield break;
        }

        // A week spent on our own people across the fence, before a week spent on being liked.
        // The cheque is the deal table's. A player on the other side of it still has to sign.
        using (SimProfiler.Measure("    dip:kindred"))
        if (TryBuyKindredLand(campaign, nation, out var kindredSellerId))
        {
            mutatedNations?.Add(nation.Id);
            if (kindredSellerId >= 0) mutatedNations?.Add(kindredSellerId);
            yield break;
        }

        // A subject that wants out bargains for its freedom; our own people held as somebody else's
        // subject are bargained for like our own people's land (AiDealTerms).
        using (SimProfiler.Measure("    dip:subject_deals"))
        if (TryBuyFreedom(campaign, nation, out var freedomOverlordId))
        {
            mutatedNations?.Add(nation.Id);
            if (freedomOverlordId >= 0) mutatedNations?.Add(freedomOverlordId);
            yield break;
        }
        using (SimProfiler.Measure("    dip:subject_deals"))
        if (TryKindredSubject(campaign, nation, out var subjectHolderId, out var bargainedSubjectId))
        {
            mutatedNations?.Add(nation.Id);
            if (subjectHolderId >= 0) mutatedNations?.Add(subjectHolderId);
            if (bargainedSubjectId >= 0) mutatedNations?.Add(bargainedSubjectId);
            yield break;
        }

        // A client whose institutions are failing, after our own fear and our own people.
        // The cheque is the ordinary deal table. A player still has to sign.
        using (SimProfiler.Measure("    dip:crisis_grant"))
        if (TryOfferCrisisGrant(campaign, nation, out var grantClientId))
        {
            mutatedNations?.Add(nation.Id);
            if (grantClientId >= 0) mutatedNations?.Add(grantClientId);
            yield break;
        }

        // A scarce good that arrives from one partner, before a week spent only on being liked.
        // The paper is a trade agreement. A player who is asked still has to sign. No land moves.
        using (SimProfiler.Measure("    dip:supply_hedge"))
        if (TryHedgeSupply(campaign, nation, out var hedgedPartnerId))
        {
            mutatedNations?.Add(nation.Id);
            if (hedgedPartnerId >= 0) mutatedNations?.Add(hedgedPartnerId);
            yield break;
        }

        // Nothing has crossed a threshold yet, which is where every relationship starts:
        // neighbours dislike each other by default, so warmth has to be worked at. A
        // country spends the week courting whichever neighbour it is least unhappy with.
        // Left to drift alone, no two countries in the world would ever sign anything.
        using (SimProfiler.Measure("    dip:courting"))
        {
        var rivalTrigger = RivalTrigger(campaign, nation, worstRival, worstRivalRelation, worstOpinion);
        if (rivalTrigger)
        {
            var relation = worstRivalRelation ?? CampaignDiplomacy.Get(campaign, nation.Id, worstRival.Id);
            CampaignDiplomacy.RefreshExpiredTruce(campaign, relation);
            if (relation.Stance is DiplomaticStance.Neutral or DiplomaticStance.Friendly)
            {
                // A denunciation is a visible, remembered diplomatic action, not an
                // unexplained stance switch. It observes the same mission cooldown.
                var lastAction = relation.LastActionDay;
                new DenounceCommand { IssuerId = nation.Id, TargetId = worstRival.Id }.Apply(campaign);
                if (relation.LastActionDay != lastAction)
                {
                    Count("denounced");
                    mutatedNations?.Add(nation.Id);
                    mutatedNations?.Add(worstRival.Id);
                    yield break;
                }
            }

            if (relation.Stance != DiplomaticStance.Truce && ActShortOfWar(campaign, nation, worstRival))
            {
                mutatedNations?.Add(nation.Id);
                mutatedNations?.Add(worstRival.Id);
                yield break;
            }
        }

        if (bestFriend is not null && (worstRival is null || bestOpinion > defines.AiRivalryThreshold))
        {
            var relation = bestFriendRelation ?? CampaignDiplomacy.Get(campaign, nation.Id, bestFriend.Id);
            CampaignDiplomacy.RefreshExpiredTruce(campaign, relation);
            if (relation.Stance is DiplomaticStance.Neutral or DiplomaticStance.Friendly)
            {
                // Through the opinion system, not around it. This used to write the number
                // directly, and the weekly settle - which computes an opinion as the sum of
                // its named reasons - erased it every seven days. A country could court a
                // neighbour for a decade and end exactly where it started, which is why in
                // two years of a world running itself not one alliance was ever signed.
                new ImproveRelationsCommand { IssuerId = nation.Id, TargetId = bestFriend.Id }.Apply(campaign);
                mutatedNations?.Add(nation.Id);
                mutatedNations?.Add(bestFriend.Id);
                yield break;
            }
        }
        }
        }
    }

    /// <summary>
    /// Offer one cash grant to the ally or guarantor-client whose institutions are furthest
    /// gone. No land is on the table. An AI client answers by the deal table; a player
    /// gets the paper and nothing moves until they sign.
    /// </summary>
    internal static bool TryOfferCrisisGrant(Campaign campaign, Nation nation) =>
        TryOfferCrisisGrant(campaign, nation, out _);

    internal static bool TryOfferCrisisGrant(Campaign campaign, Nation nation, out int clientId)
    {
        clientId = -1;
        var defines = campaign?.Defines;
        if (defines is null || nation is null || campaign.IsHumanControlled(nation) || nation.Movement is not null) return false;
        if (!defines.AiCrisisGrants || !campaign.FeatureEnabled("deals")) return false;
        if (!float.IsFinite(nation.Stability) || nation.Stability < defines.CivilWarStabilityThreshold) return false;

        // Whether a client is failing is a fact about the client, and almost no country is.
        // It is asked first, and of a table of who is in a civil war: the pass used to look
        // every country in the world up among sixty-four thousand relations before asking it,
        // and then walk every live war for each - 0.12 ms a call, 62 ms over fourteen late
        // days, for a grant that is offered a few times a year. Both questions only read, so
        // their order is not part of the answer.
        var civilWars = _civilWarScratch ??= new List<StrategicWar>();
        civilWars.Clear();
        var nationCount = campaign.Nations.Count;
        if (_civilWarPartyScratch is null || _civilWarPartyScratch.Length < nationCount)
            _civilWarPartyScratch = new bool[nationCount + 64];
        var inCivilWar = _civilWarPartyScratch;
        Array.Clear(inCivilWar, 0, inCivilWar.Length);
        var liveWars = Warfare.LiveWars(campaign);
        for (var index = 0; index < liveWars.Count; index++)
        {
            var war = liveWars[index];
            if (war.Ended || !war.CivilConflict) continue;
            civilWars.Add(war);
            // Everybody StrategicWar.Involves answers yes for, marked once, so the walk below
            // asks an array instead of every civil war for every country.
            MarkCivilWarParty(inCivilWar, war.AttackerId);
            MarkCivilWarParty(inCivilWar, war.DefenderId);
            foreach (var ally in war.AttackerAllies) MarkCivilWarParty(inCivilWar, ally);
            foreach (var ally in war.DefenderAllies) MarkCivilWarParty(inCivilWar, ally);
        }

        var nationAtWar = TryGetAtWarFast(campaign, nation.Id, out var nWar);
        Nation client = null;
        var worst = float.MaxValue;
        foreach (var other in campaign.Nations)
        {
            if (other.Id == nation.Id || other.Movement is not null || other.Population <= 0 || other.IsSubject) continue;
            if (!InstitutionsFailing(campaign, other, civilWars, inCivilWar) || !StandsBehind(campaign, nation, other)) continue;
            if ((!nationAtWar || nWar) &&
                (!TryGetAtWarFast(campaign, other.Id, out var oWar) || oWar) &&
                CampaignDiplomacy.AtWar(campaign, nation.Id, other.Id)) continue;
            if (nation.DecisionAvailableDay.Count > 0 &&
                nation.DecisionAvailableDay.GetValueOrDefault(CrisisGrantKey(other.Id)) > campaign.ElapsedDays) continue;
            if (other.Stability < worst || (other.Stability == worst && client is not null && other.Id < client.Id))
            {
                worst = other.Stability;
                client = other;
            }
        }
        if (client is null) return false;
        if (!Ultimatum.CanNegotiateDeal(campaign, nation, client, out _)) return false;
        var package = AgreementSystem.AidAmount(campaign, nation, client, out _);
        if (!float.IsFinite(package) || package < 0.01f) return false;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor);
        if (!fiscal.CanSpend) return false;
        package = MathF.Min(package, fiscal.DiscretionaryCash);
        if (package < 0.01f) return false;

        var deal = new Ultimatum.Deal(new Ultimatum.Side { Cash = package }, new Ultimatum.Side());
        var outcome = DealNegotiations.Submit(campaign, nation, client, deal);
        var pending = false;
        for (var i = 0; i < campaign.DealOffers.Count; i++)
        {
            var offer = campaign.DealOffers[i];
            if (offer.Pending && offer.FromId == nation.Id && offer.ToId == client.Id) { pending = true; break; }
        }
        // Answered at once by the client player's standing rule: the grant was offered, so the
        // patron waits as it would after any answer instead of offering it again every week.
        if (!outcome.Accepted && !pending && !DealNegotiations.AnsweredByRuleToday(campaign, nation.Id, client.Id))
            return false;
        clientId = client.Id;
        nation.DecisionAvailableDay[CrisisGrantKey(client.Id)] =
            campaign.ElapsedDays + Math.Max(30, defines.AiCrisisGrantRetryDays);
        Count("crisis_grant");
        return true;
    }

    private static readonly string[] CrisisGrantKeys = BuildPrefixedIdKeys("crisis_grant/", 384);

    internal static string CrisisGrantKey(int clientId) =>
        (uint)clientId < (uint)CrisisGrantKeys.Length ? CrisisGrantKeys[clientId] : "crisis_grant/" + clientId;

    /// <summary>The live civil wars, gathered once for a pass that asks every country about them.</summary>
    [ThreadStatic] private static List<StrategicWar> _civilWarScratch;

    /// <summary>The same wars as a yes or no for each country id, for the same pass.</summary>
    [ThreadStatic] private static bool[] _civilWarPartyScratch;

    private static void MarkCivilWarParty(bool[] parties, int nationId)
    {
        if ((uint)nationId < (uint)parties.Length) parties[nationId] = true;
    }

    private static bool StandsBehind(Campaign campaign, Nation patron, Nation client)
    {
        var relation = CampaignDiplomacy.Peek(campaign, patron.Id, client.Id);
        if (relation is null || relation.Stance == DiplomaticStance.AtWar) return false;
        return relation.Stance == DiplomaticStance.Allied || relation.GuaranteedBy(patron.Id);
    }

    /// <summary>
    /// The same strain a civil war reads, including in a player's country when random
    /// outbreaks are switched off. A subject is somebody else's crisis.
    /// </summary>
    private static bool InstitutionsFailing(Campaign campaign, Nation client, List<StrategicWar> civilWars,
        bool[] inCivilWar)
    {
        if (client.IsSubject || campaign.Fallen.Contains(client.Id) || client.Population <= 0) return false;
        if ((uint)client.Id < (uint)inCivilWar.Length)
        {
            if (inCivilWar[client.Id]) return true;
        }
        else
        {
            // An id the array has no place for is asked the long way.
            for (var index = 0; index < civilWars.Count; index++)
                if (civilWars[index].Involves(client.Id)) return true;
        }
        var defines = campaign.Defines;
        if (!float.IsFinite(client.Stability) || client.Stability >= defines.CivilWarStabilityThreshold) return false;
        if (client.Population < defines.CivilWarMinimumPopulation) return false;
        var regions = 0;
        foreach (var state in campaign.StatesOf(client))
            if (state.Population > 0) regions++;
        return regions >= defines.CivilWarMinimumRegions;
    }

    // ---------------------------------------------------------------- economy ----------

    /// <summary>
    /// A month of governing. Nothing clever - a treasury that is emptying gets taxed, a
    /// country at war spends on its army, an angry country spends on its people, and
    /// whatever is left over is built with. It is the difference between a country that
    /// develops and one that is a fixed set of numbers with an army standing on it.
    /// </summary>
    private static void Economy(Campaign campaign, Nation nation, bool? nationInWar = null)
    {
        GovernTheBudget(campaign, nation);
        using (SimProfiler.Measure("    eco:cabinet")) Cabinet(campaign, nation, nationInWar);
    }

    /// <summary>
    /// One decision a month, if the country wants one enough.
    ///
    /// Decisions existed and no AI had ever taken one: two hundred and sixty governments
    /// sat on the same five levers for the whole campaign while the player pulled them.
    /// How much a country wants a decision is a scripted score - `ai_will_do` in the
    /// decision, resolved out of `common/scripted_modifiers` - so tuning an AI that
    /// mobilises too eagerly is a line in a file rather than a rebuild, and a mod's own
    /// decisions are weighed by the same rule as the shipped ones.
    ///
    /// A decision with no score declared is never taken. That is deliberate: an AI that
    /// takes anything a modder forgot to weigh is worse than one that waits to be told.
    ///
    /// This is the cabinet's monthly sitting, including for a player who handed it over
    /// (Delegation).
    /// </summary>
    public static void RunTheCabinet(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return;
        Cabinet(campaign, nation);
    }

    private static void Cabinet(Campaign campaign, Nation nation, bool? nationInWar = null)
    {
        if (!campaign.FeatureEnabled("decisions")) return;
        var bestScore = campaign.Defines.AiDecisionThreshold;
        var best = "";
        var decisions = DecisionCatalog.All;
        var hasCooldowns = nation.DecisionAvailableDay.Count > 0;
        var today = campaign.ElapsedDays;
        for (var di = 0; di < decisions.Count; di++)
        {
            var definition = decisions[di];
            if (string.IsNullOrEmpty(definition.AiWillDo)) continue;
            if (hasCooldowns && nation.DecisionAvailableDay.GetValueOrDefault(definition.Id) > today) continue;
            if (nation.Treasury < DecisionCatalog.Cost(nation, definition)) continue;
            if (!DecisionResources.CanAfford(nation, definition, keepAiReserve: true)) continue;
            if (DecisionCatalog.IsBlockedAfterCost(campaign, nation, definition, nationInWar)) continue;
            var score = ScriptLibrary.Score(campaign, nation, definition.AiWillDo);
            if (score <= bestScore) continue;
            bestScore = score;
            best = definition.Id;
        }
        if (best.Length == 0) return;
        new TakeDecisionCommand { IssuerId = nation.Id, DecisionId = best }.Apply(campaign);
    }

}
