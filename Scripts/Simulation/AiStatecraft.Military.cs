using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using RBush;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // ------------------------------------------------------------- war and peace -------

    /// <summary>
    /// Whether to start a war, and whether to end one. Both questions are asked of the
    /// same country on the same day, because a country that is already fighting should not
    /// be shopping for a second front.
    /// </summary>
    private static void Warmaking(Campaign campaign, Nation nation)
    {
        foreach (var _ in WarmakingStages(campaign, nation)) { }
    }

    private static IEnumerable<int> WarmakingStages(Campaign campaign, Nation nation, DueSlot slot = null,
        HashSet<int> mutatedNations = null, HashSet<long> mutatedPairs = null, bool worldInvalidated = false)
    {
        // Every war it is in, not just the first one in the world's list. A country fighting three
        // wars asked about whichever war the enumeration happened to reach first and never spoke
        // about the other two: the bench found them at minus twenty with LastNegotiation empty and
        // no offer ever made, for years, while the same country's first war was negotiated normally.
        // A snapshot, because a settlement can end a war and a list being read must not change.
        var live = Warfare.LiveWars(campaign);
        var negotiating = false;
        for (var index = 0; index < live.Count; index++)
        {
            if (live[index].Involves(nation.Id)) { negotiating = true; break; }
        }
        if (negotiating)
        {
            var open = TablesOf(campaign).WarmakingOpenScratch;
            open.Clear();
            for (var index = 0; index < live.Count; index++) open.Add(live[index]);
            for (var oi = 0; oi < open.Count; oi++)
            {
                if (oi > 0 && Campaign.StageOverdue()) yield return 0;
                var existing = open[oi];
                if (existing.Ended || !existing.Involves(nation.Id)) continue;
                // In trouble, ask somebody in before deciding whether to ask the enemy for terms.
                // Either can be a long piece for a country in a big war (StageCosts): announced,
                // it starts a frame instead of finishing one.
                if (StageCosts.Heavy("war:rescue", nation.Id)) { Campaign.HeavyNext(); yield return 0; }
                var rescueStarted = StageCosts.Start();
                using (SimProfiler.Measure("    war:rescue")) SeekRescue(campaign, nation, existing);
                StageCosts.Stop("war:rescue", nation.Id, rescueStarted);
                if (Campaign.StageOverdue()) yield return 0;
                if (!existing.Ended && existing.Involves(nation.Id))
                {
                    using var negotiateSteps = NegotiateStages(campaign, nation, existing).GetEnumerator();
                    while (true)
                    {
                        if (StageCosts.Heavy("war:negotiate", nation.Id)) { Campaign.HeavyNext(); yield return 0; }
                        var negotiateStarted = StageCosts.Start();
                        bool more;
                        using (SimProfiler.Measure("    war:negotiate")) more = negotiateSteps.MoveNext();
                        StageCosts.Stop("war:negotiate", nation.Id, negotiateStarted);
                        if (!more) break;
                        yield return 0;
                    }
                }
                if (Campaign.StageOverdue()) yield return 0;
            }
            mutatedNations?.Add(nation.Id);
            yield break;
        }
        if (!campaign.Defines.AiMayDeclareWar) yield break;
        var defines = campaign.Defines;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor);
        if (!fiscal.CanSpend)
        {
            if (fiscal.Reason != AiFiscalReason.ShortRunway || nation.PaymentArrears > 0 || nation.Treasury < nation.Gdp * defines.AiTreasuryFloor * 0.25f)
            {
                Count(FiscalReasonKey(fiscal.Reason));
                yield break;
            }
        }

        // A partition agreed with allies is this week's business when it happens: the same
        // government cannot go shopping for a private war on top of carving up a neighbour.
        bool partitioned;
        using (SimProfiler.Measure("    war:partition")) partitioned = TryCoordinatePartition(campaign, nation);
        if (partitioned) { mutatedNations?.Add(nation.Id); yield break; }
        if (Campaign.StageOverdue()) yield return 0;

        // First, whatever we already decided to do about somebody. A country with a plan
        // spends its week on the plan rather than on shopping for a different war.
        var treasuryBeforePlan = nation.Treasury;
        var planBefore = nation.WarPlanTargetId;
        using (SimProfiler.Measure("    war:plan")) PursueWarPlan(campaign, nation);
        if (nation.Treasury != treasuryBeforePlan || nation.WarPlanTargetId != planBefore)
            mutatedNations?.Add(nation.Id);

        if (nation.WarSupport < defines.AiWarSupportFloor) yield break;
        if (nation.Stability < defines.AiWarStabilityFloor) yield break;

        Nation target = null;
        var bestJudgement = float.MinValue;
        var useSlot = !worldInvalidated && slot is not null && slot.HasWarmaking &&
                      (mutatedNations is null || !mutatedNations.Contains(nation.Id));
        if (useSlot)
        {
            var targets = slot.ReachableTargets;
            var judgements = slot.Judgements;
            var reachableCount = targets.Count;
            for (var ri = 0; ri < reachableCount; ri++)
            {
                if (ri > 0 && Campaign.StageOverdue()) yield return 0;
                var other = ByMapIndex(campaign, targets[ri]);
                if (other is null || other.Id == nation.Id) continue;
                Count("considered");
                if (campaign.IsHumanControlled(other) && !defines.AiMayAttackPlayer) continue;

                float judgement;
                var cachedJudgement = judgements[ri];
                if ((mutatedNations is not null && mutatedNations.Contains(other.Id)) ||
                    (mutatedPairs is not null && mutatedPairs.Contains(WeeklyPairKey(nation.Id, other.Id))))
                {
                    var allied = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id) is { Stance: DiplomaticStance.Allied };
                    if (!allied && !CampaignDiplomacy.CanDeclareWarQuiet(campaign, nation.Id, other.Id))
                    { Count("blocked"); continue; }
                    using (SimProfiler.Measure("    war:judge")) judgement = WarJudgement(campaign, nation, other);
                    var appetite = AnnexationAmbition.Appetite(campaign, nation, other);
                    if (appetite > 0f) judgement += defines.AiAnnexationTargetBonus * appetite;
                    if (allied && judgement <= 0f) { Count("blocked"); continue; }
                    if (!CampaignDiplomacy.SharesLandBorder(campaign, nation.MapIndex, other.MapIndex))
                        judgement -= defines.AiOverseasCaution;
                }
                else
                {
                    if (float.IsNaN(cachedJudgement)) continue;
                    if (float.IsNegativeInfinity(cachedJudgement)) { Count("blocked"); continue; }
                    judgement = cachedJudgement;
                }
                if (judgement > 0f) Count("wanted");
                if (!TerritorialClaims.PreferTarget(campaign, nation, other, judgement, target, bestJudgement)) continue;
                bool stageable;
                using (SimProfiler.Measure("    war:stageable")) stageable = judgement <= 0f || CanStageWar(campaign, nation, other);
                if (!stageable) { Count("unreachable_or_unready"); continue; }
                bestJudgement = judgement;
                target = other;
            }
        }
        else
        {
            IReadOnlyList<int> reachableList;
            using (SimProfiler.Measure("    war:reach")) reachableList = Reachable(campaign, nation);
            var reachableCount = reachableList.Count;
            if (reachableCount > 0)
            {
                var rentedTargets = System.Buffers.ArrayPool<int>.Shared.Rent(reachableCount);
                for (var ri = 0; ri < reachableCount; ri++) rentedTargets[ri] = reachableList[ri];
                try
                {
                    for (var ri = 0; ri < reachableCount; ri++)
                    {
                        if (ri > 0 && (ri % 6 == 0 || Campaign.StageOverdue())) yield return 0;
                        var mapIndex = rentedTargets[ri];
                        var other = ByMapIndex(campaign, mapIndex);
                        if (other is null || other.Id == nation.Id) continue;
                        Count("considered");
                        if (campaign.IsHumanControlled(other) && !defines.AiMayAttackPlayer) continue;

                        var allied = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id) is { Stance: DiplomaticStance.Allied };
                        if (!allied && !CampaignDiplomacy.CanDeclareWarQuiet(campaign, nation.Id, other.Id))
                        { Count("blocked"); continue; }

                        float judgement;
                        using (SimProfiler.Measure("    war:judge")) judgement = WarJudgement(campaign, nation, other);
                        var appetite = AnnexationAmbition.Appetite(campaign, nation, other);
                        if (appetite > 0f) judgement += defines.AiAnnexationTargetBonus * appetite;
                        if (allied && judgement <= 0f) { Count("blocked"); continue; }
                        if (!CampaignDiplomacy.SharesLandBorder(campaign, nation.MapIndex, other.MapIndex))
                            judgement -= defines.AiOverseasCaution;
                        if (judgement > 0f) Count("wanted");
                        if (!TerritorialClaims.PreferTarget(campaign, nation, other, judgement, target, bestJudgement)) continue;
                        bool stageable;
                        using (SimProfiler.Measure("    war:stageable")) stageable = judgement <= 0f || CanStageWar(campaign, nation, other);
                        if (!stageable) { Count("unreachable_or_unready"); continue; }
                        bestJudgement = judgement;
                        target = other;
                    }
                }
                finally
                {
                    System.Buffers.ArrayPool<int>.Shared.Return(rentedTargets);
                }
            }
        }
        if (target is null || bestJudgement <= 0f)
        {
            // Counted, because this is where the pair-level `wanted` becomes a nation-level
            // nothing: a country can judge several neighbours worth fighting and still leave the
            // loop with no target it would rather have than its current one. Without this line
            // the per-pair and per-nation counts cannot be reconciled at all, and "the AI wants
            // 104 wars and declares 2" reads as cowardice when part of it is arithmetic.
            Count("no_target");
            ClearWarPlan(nation);
            yield break;
        }

        // A country that can swallow this neighbour outright does not ask for one region
        // first. The aim is the whole state, and the peace writer is told so by the same
        // word the declaration carries.
        if (Campaign.StageOverdue()) yield return 0;
        var annexation = AnnexationAmbition.Aim(campaign, nation, target);

        // Worth having, but not yet worth having now. A government that reaches this point
        // does not forget the idea - it keeps the target, builds, and starts prising the
        // target's friends away. That is the whole of the difference between an AI that is
        // less aggressive and one that is simply slower.
        //
        // The threshold is not a fixed number, because a government is not a thermostat. It is
        // drawn from the country and the week, so it holds steady inside a week and is identical
        // on every machine playing this seed, and it is swung by that country's volatility: a
        // staid government's threshold barely moves, an ordinary one's moves by a quarter of the
        // swing, and a mercurial one's by nearly all of it. The swing is symmetric, so it does
        // not make the world more warlike - it makes it less schedulable, which is the thing a
        // player actually notices.
        var mercurial = 1f + (Roll(campaign.Seed, nation.Id, campaign.ElapsedDays / 7) - 0.5f) * 2f *
                        defines.AiVolatilitySwing * M.Clamp01(AiTemperament.Of(campaign, nation).Volatility);
        if (bestJudgement < defines.AiWarDesireThreshold * mercurial)
        {
            if (nation.WarPlanTargetId == target.Id) yield break;
            nation.WarPlanTargetId = target.Id;
            nation.WarPlanSinceDay = campaign.ElapsedDays;
            Count("planned");
            yield break;
        }
        Count("targeted");
        if (Campaign.StageOverdue()) yield return 0;
        bool prepared;
        using (SimProfiler.Measure("    war:prepared")) prepared = PreparationComplete(campaign, nation, target);
        if (!prepared) { Count("preparing"); yield break; }
        if (Campaign.StageOverdue()) yield return 0;

        // Even a country that wants a war does not start one on a particular Tuesday.
        // The die keeps the map from lurching every time a balance of power tips.
        //
        // It is drawn from the country and the date rather than from the campaign's shared
        // stream on purpose. Sharing it meant that adding or removing one AI decision
        // reshuffled every later roll in the world - so a change to how countries build
        // roads moved the Russo-Ukrainian front by twenty provinces, and no measurement of
        // one system could be trusted after a change to any other.
        var roll = Roll(campaign.Seed, nation.Id, campaign.ElapsedDays);
        // How readily this country actually moves, as opposed to how good its case is: the
        // doctrine's aggression multiplies the chance, so a cautious state waits for a better
        // hand and a reckless one acts on a worse one. Everything else - the cause, the
        // readiness, the reach and the ultimatum - still has to be in place before this line.
        //
        // Counted, because it was the one gate in the funnel with no tally, and the gap it
        // leaves is not small: a year reports wanted=104 against declared=2, and without this
        // line the difference cannot be attributed between the die, PreparationComplete and
        // the plan book - which is precisely the question AI-05 asks first.
        var prepDays = nation.WarPlanSinceDay >= 0 ? campaign.ElapsedDays - nation.WarPlanSinceDay : 0;
        var prepBonus = Math.Min(1.0f, Math.Max(0, prepDays - defines.AiWarPreparationDays) / 60f);
        var warChance = defines.AiWarChance * bestJudgement * AiStrategyCatalog.Of(campaign, nation).Aggression * (1.25f + prepBonus);
        if (roll > warChance)
        { Count("rolled_down"); yield break; }

        // An ultimatum threatens the same war, so it needs the same considered appetite,
        // preparation and seeded commitment. Previously this ran before all three gates:
        // every fresh world handed over the same weak neighbours on their first AI day,
        // even when the government would never have committed to the threatened war.
        // A player's own papers and the recipient's assessment are unchanged.
        // Roll passed: anything past this point (ultimatum, alliance break, war declaration)
        // can alter territories, cooldowns, relations, or wars, so mark both parties dirty.
        if (annexation is null)
        {
            bool asked;
            using (SimProfiler.Measure("    war:ultimatum")) asked = TryUltimatumFirst(campaign, nation, target);
            mutatedNations?.Add(nation.Id);
            mutatedNations?.Add(target.Id);
            // A subject demanded of the target is a third country whose master may have changed (AiDealTerms).
            if (TakeUltimatumSubject() is var demandedSubject and >= 0) mutatedNations?.Add(demandedSubject);
            if (Campaign.StageOverdue()) yield return 0;
            if (asked)
            {
                Count("asked_before_war");
                yield break;
            }
        }
        else
        {
            if (Campaign.StageOverdue()) yield return 0;
        }

        // A legitimate territorial demand may supply a cause if refused, but merely
        // preparing to threaten somebody still does not permit an unjustified declaration.
        if (Campaign.StageOverdue()) yield return 0;
        var casusBelli = Statecraft.CasusBelli(campaign, nation, target);
        var rumpTarget = AnnexationAmbition.IsConqueredRump(campaign, nation, target);
        var targetRel = CampaignDiplomacy.Peek(campaign, nation.Id, target.Id);
        var unfinishedClaim = targetRel is not null && OpinionSystem.Has(targetRel, "unfinished_war_claim");
        if (annexation is null && defines.AiNeedsCauseForWar &&
            string.IsNullOrEmpty(casusBelli) && !rumpTarget && !unfinishedClaim)
        {
            Count("no_cause");
            yield break;
        }

        // A country that has been preparing for this one goes sooner; the preparation is the
        // point of having made the plan.
        if (nation.WarPlanTargetId == target.Id) ClearWarPlan(nation);

        // Turning on an ally is done openly and in two acts: the promise ends, then the war
        // begins. Folding the break into the declaration would let a country attack a friend
        // while still shown as its friend, and would rob the second act of the thing that makes
        // it mean anything. Everybody watching learns what this signature is worth, and pays
        // attention to the next one this country signs.
        if (CampaignDiplomacy.Peek(campaign, nation.Id, target.Id) is { Stance: DiplomaticStance.Allied })
        {
            // Ending a friendship is not a thing to do and then discover was pointless. Breaking
            // the alliance clears the alliance and nothing else: a shared collective-defence
            // organisation still forbids the war whatever the two countries signed, and a
            // government that breaks first and finds that out afterwards has spent everybody's
            // opinion of it on a war it cannot start. Ask that one question before the act that
            // cannot be taken back.
            if (InternationalOrganizations.HasDefencePartner(campaign, nation.Id, target.Id))
            { Count("blocked"); yield break; }
            new BreakAllianceCommand { IssuerId = nation.Id, TargetId = target.Id }.Apply(campaign);
            mutatedNations?.Add(nation.Id);
            mutatedNations?.Add(target.Id);
            nation.Notoriety += defines.AiBetrayalNotoriety;
            Count("betrayed");
            // And whatever is left - a truce nobody remembered, a subject that answers to the
            // target - is still refused here rather than declared through.
            if (!CampaignDiplomacy.CanDeclareWar(campaign, nation.Id, target.Id, out _)) { Count("blocked"); yield break; }
        }

        if (Campaign.StageOverdue()) yield return 0;
        var recovery = TerritorialClaims.RecoveryGoal(campaign, nation, target);
        var cause = !string.IsNullOrEmpty(annexation?.Cause)
            ? annexation.Value.Cause
            : (recovery is not null ? "reconquest"
                : (!string.IsNullOrEmpty(casusBelli) ? casusBelli
                    : (rumpTarget ? "hegemony" : (unfinishedClaim ? "unfinished_war_claim" : null))));
        var claimed = recovery?.MapIndex ?? annexation?.ClaimedState ?? -1;
        if (claimed <= 0 && (rumpTarget || unfinishedClaim))
            claimed = AnnexationAmbition.ClaimedState(campaign, target);
        // A union is about the whole state, so its capital is the objective even when an
        // older recovery claim names one region. A border reconquest keeps its own goal.
        if (annexation is { Reunification: true } union) claimed = union.ClaimedState;
        if (CampaignDiplomacy.DeclareWar(campaign, nation.Id, target.Id, claimed, cause) is not null)
        {
            mutatedNations?.Add(nation.Id);
            mutatedNations?.Add(target.Id);
            Count(annexation is null ? "declared" : "annexation_declared");
        }
    }

    /// <summary>
    /// The demand before the war: one region of the target's on our border - our own people's
    /// if there is one, else its most populous - once a year at most for each target, and only
    /// to a government nobody plays and when we have no reason of our own already.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _ultimatumLostScratch;

    private static readonly string[] UltimatumKeys = BuildPrefixedIdKeys("ultimatum/", 384);

    internal static string UltimatumKey(int targetId) =>
        (uint)targetId < (uint)UltimatumKeys.Length ? UltimatumKeys[targetId] : "ultimatum/" + targetId;

    internal static bool TryUltimatumFirst(Campaign campaign, Nation nation, Nation target)
    {
        var defines = campaign.Defines;
        if (!defines.AiUltimatumsBeforeWar) return false;
        if (Ultimatum.PendingBetween(campaign, nation.Id, target.Id)) return true;
        var cause = Statecraft.CasusBelli(campaign, nation, target);
        // A territorial claim is still negotiable. Only an already refused demand (or
        // another non-territorial cause) skips this last chance to settle without war.
        if (!string.IsNullOrEmpty(cause) && cause is not ("irredentism" or "reconquest")) return false;
        var key = UltimatumKey(target.Id);
        if (nation.DecisionAvailableDay.Count > 0 &&
            nation.DecisionAvailableDay.GetValueOrDefault(key) > campaign.ElapsedDays) return false;
        if (campaign.ProvinceMap is null) return false;

        // Only for ground there is a case for: ours once, or our own people's. China asking
        // Mongolia for Dornod because Mongolia could not say no is not a demand anybody makes.
        var lost = _ultimatumLostScratch ??= new HashSet<int>();
        LostLands.FillOfHolder(campaign, nation, target, lost);

        ScenarioState best = null;
        var bestScore = 0f;
        foreach (var state in campaign.StatesOf(target))
        {
            if (state.Population <= 0) continue;
            if (!Ultimatum.CanDemand(campaign, target, state.MapIndex)) continue;
            // Adjacency is a region-graph question, not a walk of all thirty-five thousand
            // provinces for every region of every neighbour, once a week for every country.
            if (!TerritorialCoherence.TouchesOwnedGround(campaign, nation, state.MapIndex)) continue;
            long ours = 0;
            foreach (var group in state.PopulationGroups)
                if (DemographyCatalog.IsPrimary(nation.Tag, group.Culture)) ours += group.Size;
            var kin = ours / (float)Math.Max(1, state.Population);
            if (kin < 0.5f && !lost.Contains(state.MapIndex)) continue;
            var score = state.Population * (1f + 4f * kin) * (lost.Contains(state.MapIndex) ? 2f : 1f);
            if (score <= bestScore) continue;
            bestScore = score;
            best = state;
        }
        if (best is null)
        {
            Count("ultimatum_no_region");
            // A subject of ours held by them before the whole country (AiDealTerms).
            return TrySubjectUltimatum(campaign, nation, target, key) || TryAnnexUltimatum(campaign, nation, target, key);
        }

        var demand = new Ultimatum.Demand { Regions = new[] { best.MapIndex } };
        if (campaign.IsHumanControlled(target))
        {
            if (!Ultimatum.ValidateTerms(campaign, nation, target, demand, out var humanReason))
            {
                Count("ultimatum_invalid");
                if (DiagnosticLogs.Enabled)
                    DiagnosticLogs.Write("ai", $"AI_ULTIMATUM_INVALID {nation.Tag}->{target.Tag} region={best.Id} reason={humanReason}");
                return false;
            }
            nation.DecisionAvailableDay[key] = campaign.ElapsedDays + Math.Max(30, defines.AiUltimatumIntervalDays);
            var delivered = Ultimatum.Deliver(campaign, nation, target, demand);
            if (!delivered.Accepted) return false;
            Count("ultimatum_delivered");
            return true;
        }
        var assessment = Ultimatum.Assess(campaign, nation, target, demand);
        if (!assessment.Valid)
        {
            Count("ultimatum_invalid");
            if (DiagnosticLogs.Enabled)
                DiagnosticLogs.Write("ai", $"AI_ULTIMATUM_INVALID {nation.Tag}->{target.Tag} region={best.Id} reason={assessment.Reason}");
            return false;
        }
        nation.DecisionAvailableDay[key] = campaign.ElapsedDays + Math.Max(30, defines.AiUltimatumIntervalDays);
        Ultimatum.Resolve(campaign, nation, target, demand, assessment.Response);
        Count(assessment.Response == Ultimatum.Answer.Yield ? "ultimatum_yielded" : "ultimatum_refused");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("ai", $"AI_ULTIMATUM {nation.Tag}->{target.Tag} region={best.Id} answer={assessment.Response}");
        return true;
    }

    /// <summary>
    /// One annexation, and only when the same assessment that answers a region would yield. A person's
    /// country is asked the same, on the same odds (about thirteen times its strength), and answers for
    /// itself from its desk: a player could demand a whole country of the computer and the computer
    /// never of a player.
    /// </summary>
    static bool TryAnnexUltimatum(Campaign campaign, Nation nation, Nation target, string key)
    {
        var demand = new Ultimatum.Demand { Annex = true };
        var person = campaign.IsHumanControlled(target);
        var assessment = Ultimatum.Assess(campaign, nation, target, demand, asIfComputer: person);
        if (!assessment.Valid || assessment.Response != Ultimatum.Answer.Yield) return false;
        nation.DecisionAvailableDay[key] = campaign.ElapsedDays + Math.Max(30, campaign.Defines.AiUltimatumIntervalDays);
        if (person)
        {
            var delivered = Ultimatum.Deliver(campaign, nation, target, demand);
            if (!delivered.Accepted) return false;
            Count("ultimatum_delivered");
            if (DiagnosticLogs.Enabled)
                DiagnosticLogs.Write("ai", $"AI_ULTIMATUM {nation.Tag}->{target.Tag} annex delivered");
            return true;
        }
        Ultimatum.Resolve(campaign, nation, target, demand, Ultimatum.Answer.Yield);
        Count("ultimatum_yielded");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("ai", $"AI_ULTIMATUM {nation.Tag}->{target.Tag} annex answer=Yield");
        return true;
    }

    /// <summary>
    /// How much fight the other side of this war still has, as far as its own score lets us measure.
    ///
    /// The simulation does not read an opponent's internal morale on purpose, but the score is the
    /// measure of exactly that: a side a hundred points down has nothing left to hold out with. The
    /// constant that used to stand here (0,5, "their morale is not ours to read") was above every
    /// capitulation threshold, so the indemnity branch that tested it could never fire at any score.
    /// </summary>
    internal static float OpponentMoraleEstimate(StrategicWar war, int ourId)
    {
        if (war is null) return 1f;
        var lead = MathF.Max(0f, war.IsAttacking(ourId) ? war.WarScore : -war.WarScore);
        return M.Clamp01(1f - lead / 100f);
    }

    /// <summary>
    /// Whether this country has lost the war on points, whatever its untouched home front still
    /// says. Waiting for the home front to agree is how a defender at -100 sat out nine hundred
    /// days with the fighting long decided.
    /// </summary>
    internal static bool DecisivelyBeaten(Campaign campaign, StrategicWar war, int nationId)
    {
        if (campaign?.Defines is null || war is null || war.Ended) return false;
        var score = war.IsAttacking(nationId) ? war.WarScore : -war.WarScore;
        return score <= -campaign.Defines.AiDecisiveWarScore;
    }

    /// <summary>
    /// Whether a civil war that has stood still may be offered the status quo now.
    ///
    /// Civil wars wait longer than other wars before a deadlock is called: seven hundred and
    /// thirty days on top of the ordinary stalemate, and a government does not hand its own
    /// country back because the score says so. That is what kept a moving reconquest alive.
    /// Signing those on points cost the bench eleven of fifteen recoveries. The same wait left
    /// a war on the map whose status quo the signature would already accept, and nobody asked.
    ///
    /// Once the front has not moved and that acceptance already clears, the extra wait has
    /// nothing left to protect. A front that is still moving is not this, whatever the score.
    /// </summary>
    internal static bool CivilFrozenOfferReady(Campaign campaign, StrategicWar war, int nationId)
    {
        if (campaign?.Defines is null || war is null || war.Ended || !war.CivilConflict || !war.Stalled)
            return false;
        if (!war.Involves(nationId)) return false;
        if (campaign.ElapsedDays - war.StartedDay < campaign.Defines.AiStalemateDays) return false;
        return PeaceNegotiation.BlockReason(campaign, war, nationId, PeaceTerms.StatusQuo).Length == 0;
    }

    /// <summary>
    /// A country at war asks, periodically, whether it is done. Winning it writes a peace
    /// out of the ground it actually holds - through the same conference a player uses -
    /// and losing it offers to stop.
    /// </summary>
    internal static void Negotiate(Campaign campaign, Nation nation, StrategicWar war)
    {
        foreach (var _ in NegotiateStages(campaign, nation, war)) { }
    }

    // A decisive score permits a demand. Only an overrun side with no remaining
    // army, ally or underground that can fight on may lose the decision.
    private static void OfferDefeat(Campaign campaign, StrategicWar war, Nation beaten, Nation victor)
    {
        if (campaign.IsHumanControlled(beaten) && CanStillDecide(campaign, war, beaten))
        {
            PeaceOffers.Put(campaign, war, victor, beaten, PeaceTerms.EnforceDemands);
            return;
        }
        PeaceOffers.Put(campaign, war, beaten, victor, PeaceTerms.Capitulate);
    }

    private static bool CanStillDecide(Campaign campaign, StrategicWar war, Nation leader)
    {
        if (leader.Movement is not null && !campaign.Fallen.Contains(leader.Id)) return true;
        bool attacking = war.IsAttacking(leader.Id);
        if (!SideOverrun(campaign, war, attacking)) return true;
        // Match MovementFall.EndLostWarsStages when an ally can still raise a force.
        foreach (var id in war.Side(attacking))
            if (id != leader.Id && campaign.StatesOf(campaign.NationById(id)).Length != 0) return true;
        return false;
    }

    private static IEnumerable<int> NegotiateStages(Campaign campaign, Nation nation, StrategicWar war)
    {
        bool leader = nation.Id == war.AttackerId || nation.Id == war.DefenderId;
        if (campaign.IsHumanControlled(nation) || !leader && WarWeariness.PlayedByAnyone(campaign, war)) yield break;
        var defines = campaign.Defines;
        // Overrun: one side's leader has lost all its ground in this war and nobody on that side
        // has a formation left. There is nothing to fight with or bargain with, so it is decided,
        // lock or no lock, and it is settled from whichever side sits down first - the beaten
        // country may have no people left in its hands, and a country with none never
        // negotiates. Such wars used to go on for years with the winner's army standing about on
        // a front that no longer existed: India held the whole of Siachen for two years with a
        // hundred and twenty divisions assigned to it, Germany all of Liechtenstein, Italy San
        // Marino. One province was not war score enough to write a treaty with, and the white
        // peace the beaten side could offer would have handed it back.
        if (campaign.Defines is { ForcePeaceOnTotalOccupationOrFullScore: true } && war.PendingOfferFromId < 0)
        {
            var attLeader = campaign.NationById(war.AttackerId);
            var defLeader = campaign.NationById(war.DefenderId);
            var attOcc = attLeader is not null && PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, attLeader);
            if (Campaign.StageOverdue()) yield return 0;
            var defOcc = defLeader is not null && PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, defLeader);
            if (Campaign.StageOverdue()) yield return 0;
            // A moving civil front needs evidence of near-total occupation. Time alone
            // cannot turn the points of a still-contested war into capitulation.
            var occupied = war.WarScore > 0 ? war.DefenderOccupiedValue : war.AttackerOccupiedValue;
            var civilDecided = !war.CivilConflict || war.Stalled ||
                               (campaign.ProvinceMap is not null && occupied >= defines.WarScoreCollapseOccupation &&
                                campaign.ElapsedDays - war.StartedDay >= defines.AiMinimumWarDays);
            var fullScoreAttacker = war.WarScore >= 99.5f && civilDecided;
            var fullScoreDefender = war.WarScore <= -99.5f && civilDecided;

            if (attOcc || defOcc || fullScoreAttacker || fullScoreDefender)
            {
                var victor = (fullScoreAttacker || defOcc) ? attLeader : defLeader;
                var beaten = (victor == attLeader) ? defLeader : attLeader;

                if (victor is not null && beaten is not null)
                {
                    if (campaign.IsHumanControlled(victor))
                    {
                        OfferDefeat(campaign, war, beaten, victor);
                        yield break;
                    }

                    var victorLedger = new PeaceLedger(campaign, war, victor.Id);
                    if (Campaign.StageOverdue()) yield return 0;
                    var decisiveDemand = new PeaceDemand { WarId = war.Id, ProposerId = victor.Id, Unconditional = true };
                    var hasDecisive = WriteDecisiveSettlement(campaign, victor, war, victorLedger, decisiveDemand);
                    if (Campaign.StageOverdue()) yield return 0;

                    if (hasDecisive && PeaceConference.BlockReason(campaign, war, decisiveDemand).Length == 0)
                    {
                        PeaceOffers.Put(campaign, war, victor, beaten, decisiveDemand);
                    }
                    else
                    {
                        OfferDefeat(campaign, war, beaten, victor);
                    }
                    yield break;
                }
            }
        }

        if (war.PendingOfferFromId < 0 &&
            campaign.ElapsedDays - war.LastPeaceProposalDay >= defines.AiPeaceProposalInterval)
            for (var si = 0; si < 2; si++)
            {
                var attackers = si == 0;
                var overrun = SideOverrun(campaign, war, attackers);
                if (overrun)
                {
                    var beaten = campaign.NationById(attackers ? war.AttackerId : war.DefenderId);
                    var victor = campaign.NationById(attackers ? war.DefenderId : war.AttackerId);
                    if (beaten is null || victor is null) break;
                    OfferDefeat(campaign, war, beaten, victor);
                    yield break;
                }
                if (Campaign.StageOverdue()) yield return 0;
            }
        // A breakaway beaten in the field gives itself up, lock or no lock: most of its ground
        // held by the state it left, or nobody left in it who believes in the war (Reintegration).
        if (war.PendingOfferFromId < 0 && Reintegration.ShouldSurrender(campaign, war, nation) &&
            campaign.NationById(war.EnemyLeaderOf(nation.Id)) is { } government)
        {
            PeaceOffers.Put(campaign, war, nation, government, PeaceTerms.Capitulate);
            yield break;
        }
        if (Campaign.StageOverdue()) yield return 0;
        // A decided war is negotiated whatever the scenario's opening lock says: the lock keeps the
        // wars on the map from ending in their first weeks, not a beaten country from surrendering.
        if (OfferFieldVictory(campaign, nation, war)) yield break;
        if (CivilWarPersistence.NegotiationLocked(campaign, war)) yield break;
        if (campaign.ElapsedDays - war.StartedDay < defines.AiMinimumWarDays) yield break;
        if (campaign.ElapsedDays - war.LastPeaceProposalDay < defines.AiPeaceProposalInterval) yield break;

        // Only the two war leaders negotiate the peace of the whole war; junior coalition members
        // leave via SeparatePeace and must never spend the war leader's score or sign away its conquests.
        if (!leader) yield break;

        var opponentId = war.EnemyLeaderOf(nation.Id);
        var opponent = campaign.NationById(opponentId);
        if (opponent is null) yield break;

        // A settlement already on their table is a settlement being thought about. Asking
        // again over the top of it is how a foreign ministry loses an argument it was
        // winning, and it is also how a player gets three modal dialogs in a row.
        if (war.PendingOfferFromId >= 0) yield break;

        // A side with a member of the war of the weak that would keep nothing by the line and
        // still fights on has no peace to put forward: every one it would write is the line as the
        // border, which leaves that member nothing (Factions.SideKeepsNothingByTheLine). Its war is
        // ended in the field, or by a white peace somebody else offers it.
        if (Factions.SideKeepsNothingByTheLine(campaign, war, war.IsAttacking(nation.Id))) yield break;
        if (Campaign.StageOverdue()) yield return 0;

        // Asked before the reclaiming return below. That return keeps a government fighting
        // for the rest of its own country, and it is also how a stalled civil war never put
        // a paper down: the side that was ahead left, and the side that was behind was still
        // inside the extra civil delay. The status quo is the term the acceptance already
        // priced. It is not a white peace, and it is not a surrender on points.
        if (CivilFrozenOfferReady(campaign, war, nation.Id))
        {
            PeaceOffers.Put(campaign, war, nation, opponent, PeaceTerms.StatusQuo);
            yield break;
        }
        if (Campaign.StageOverdue()) yield return 0;

        var budget = PeaceConference.Budget(campaign, war, nation.Id);
        if (budget < WarAims.PeaceFloor(campaign, nation))
        {
            // A state that is ahead against its own breakaway does not offer to stop: the
            // ground is its own, and a white peace would hand back what it has retaken.
            // Unless the war has dragged into an intractable multi-year stalemate, in which case
            // both parties realistically accept freezing the line of contact (frozen conflict / status-quo).
            var ownScore = war.IsAttacking(nation.Id) ? war.WarScore : -war.WarScore;
            var reclaiming = Reintegration.Reclaiming(campaign, war, nation.Id);
            var duration = campaign.ElapsedDays - war.StartedDay;
            var staleReclaim = reclaiming && (WarWeariness.TimeToStop(campaign, war, winning: false) ||
                                              (war.Stalled && duration >= defines.AiStalemateDays) ||
                                              (duration >= defines.AiWearyDays));
            if (ownScore > 0f && reclaiming && !staleReclaim) yield break;
            // Beaten on points, not merely tired. A government that is eighty points down has lost
            // the war by every measure its own army has, whatever its untouched home front still
            // says; waiting for its morale to fall is how a defender at -100 sat out nine hundred
            // days with the fighting long decided (WarWeariness.AiDecisiveWarScore).
            //
            // Not for a civil war: a state does not concede its own ground by points, and the
            // breakaway rules (Reintegration, CivilWarPersistence) already carry that case with
            // their own resolve. Ending those here cost the bench eleven of fifteen recoveries.
            if (!war.CivilConflict && DecisivelyBeaten(campaign, war, nation.Id) &&
                duration > defines.AiMinimumWarDays)
            {
                PeaceOffers.Put(campaign, war, nation, opponent, WarWeariness.StalemateTerms(campaign, war));
                yield break;
            }
            // Not winning - which is not the same as wanting to stop. A country only walks
            // away from a war it started or is defending when the country itself has had
            // enough, and that takes years rather than a bad season. Otherwise the map
            // settles every border it has within a year of the campaign opening.
            // Or when the war has stood still long enough, or simply gone on too long: then the
            // peace of a deadlock - the line as the border where anyone holds anything, a white
            // peace where nobody does (WarWeariness).
            if (nation.WarSupport < defines.AiCapitulationWarSupport &&
                campaign.ElapsedDays - war.StartedDay > defines.AiMinimumWarDays * 3)
                // A government tired of its civil war cannot ask the side that is winning it to
                // hand the ground back: it concedes the line, and the line is the de facto border.
                PeaceOffers.Put(campaign, war, nation, opponent,
                    // Any tired government, not only a civil war's: the line is the border. A white
                    // peace handed back everything the war had changed - Russia, worn down after three
                    // years, gave Ukraine back the Donbas it had held since 2014.
                    WarWeariness.StalemateTerms(campaign, war));
            else if (WarWeariness.TimeToStop(campaign, war, winning: false) || staleReclaim ||
                (nation.Parliament is { PeaceMandateActive: true } && campaign.ElapsedDays - war.StartedDay > defines.AiMinimumWarDays))
                PeaceOffers.Put(campaign, war, nation, opponent, WarWeariness.StalemateTerms(campaign, war));
            yield break;
        }

        // Winning. Write the peace a country would actually write.
        var ledger = new PeaceLedger(campaign, war, nation.Id);
        if (Campaign.StageOverdue()) yield return 0;
        var demand = new PeaceDemand { WarId = war.Id, ProposerId = nation.Id };
        var decisive = WriteDecisiveSettlement(campaign, nation, war, ledger, demand);
        if (Campaign.StageOverdue()) yield return 0;
        // A state winning against its own breakaway is not selling it anything - an indemnity, a
        // client government - for the ground. It writes all of it back once the war is decided,
        // and until then it fights for the rest (Reintegration).
        if (!decisive && Reintegration.Reclaiming(campaign, war, nation.Id)) yield break;
        if (!decisive)
        {
            var treatyBudget = PeaceDraftBudget(campaign, war, ledger);
            foreach (var _ in WriteDemandStages(campaign, nation, war, ledger, demand, treatyBudget))
                yield return 0;
            if (Campaign.StageOverdue()) yield return 0;
            if (demand.BeneficiaryId == -1 && !war.Limited && !war.Stalled)
                ConsiderSubjugation(campaign, nation, war, ledger, demand, treatyBudget);
            if (Campaign.StageOverdue()) yield return 0;
        }

        if (demand.IsEmpty)
        {
            // Ahead on points and holding none of their ground. A country in that position
            // does not stop - it pushes, because stopping converts a war it is winning into
            // nothing at all. Only a genuinely broken opponent is worth an indemnity - and
            // "genuinely broken" is not unknowable: the score is the measure of it. The constant
            // that stood here (0,5, "their morale is not ours to read") was above every
            // capitulation threshold, so the branch could never fire: a war won on points and
            // holding no ground could not be cashed in at all, it ran to nine hundred days.
            var opponentSupport = OpponentMoraleEstimate(war, nation.Id);
            if (ledger.Budget >= defines.AiPeaceIndemnityBudget &&
                opponentSupport <= defines.AiCapitulationWarSupport)
                PeaceOffers.Put(campaign, war, nation, opponent, PeaceTerms.WarReparations);
            // Ahead on points for years and holding nothing: it is over, and it is time to say so.
            else if (WarWeariness.TimeToStop(campaign, war, winning: true))
                PeaceOffers.Put(campaign, war, nation, opponent, WarWeariness.StalemateTerms(campaign, war));
            // Nothing to take and nothing moving. A front that has stood still for a year and a
            // half is the border whatever the escalation ladder thinks about giving up: waiting
            // for the weariness date is how a war ahead on points and holding nothing stayed on
            // the map for two years with no offer ever made.
            else if (war.Stalled && campaign.ElapsedDays - war.StartedDay >= defines.AiStalemateDays)
                PeaceOffers.Put(campaign, war, nation, opponent, WarWeariness.StalemateTerms(campaign, war));
            yield break;
        }

        // Pressing a war needs a front that can move. A demand that has stood unchanged on a front
        // that has not moved for a year and a half is not a plan, it is a war nobody is fighting:
        // the line is the answer, whatever the local balance says.
        var frozenFront = war.Stalled && campaign.ElapsedDays - war.StartedDay >= defines.AiStalemateDays;
        if (!decisive && !frozenFront)
        {
            if (Campaign.StageOverdue()) yield return 0;
            if (ShouldPressWarAim(campaign, nation, war, demand)) yield break;
        }
        if (Campaign.StageOverdue()) yield return 0;
        PeaceOffers.Put(campaign, war, nation, opponent, demand);
    }

}
