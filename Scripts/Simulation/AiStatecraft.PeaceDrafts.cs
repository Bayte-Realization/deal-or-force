using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // Alternative to a settlement along the occupied front: a concrete border
    // objective of ours or of one co-belligerent. One treaty has one recipient.
    private readonly record struct PeaceObjective(Nation Recipient, int State, float Priority);

    private static bool WantsShortSettlement(Campaign c, Nation proposer, StrategicWar war) =>
        war.Limited || war.Stalled || proposer.WarSupport < c.Defines.AiWarSupportFloor ||
        c.ElapsedDays - war.StartedDay >= c.Defines.AiWearyDays;

    private static void NegotiateBorders(Campaign c, Nation proposer, StrategicWar war, PeaceLedger ledger,
        PeaceDemand demand, float budget)
    {
        if (!c.Defines.PeaceWholeRegions || demand.Unconditional || demand.IsSeparate ||
            demand.ReleaseRegions || demand.BeneficiaryId != -1) return;
        var map = c.ProvinceMap;
        var control = c.ProvinceController;
        var limited = WantsShortSettlement(c, proposer, war);
        var recipients = new Dictionary<int, Nation>();
        foreach (var nation in PeaceConference.Beneficiaries(c, war, proposer.Id))
            if (!nation.IsHuman && !MilitaryAccess.Hostile(c, proposer.Id, nation.Id))
                recipients[nation.MapIndex] = nation;
        if (!recipients.ContainsKey(proposer.MapIndex)) return;

        // Only examine regions on an actual border, with a claim, a stated war
        // goal or an allied occupation. Neutral access does not confer any rights.
        var candidates = new List<PeaceObjective>();
        var neighbours = new HashSet<int>();
        foreach (var enemyId in war.EnemiesOf(proposer.Id))
        {
            if (c.NationById(enemyId) is not { } enemy) continue;
            foreach (var state in c.StatesOf(enemy))
            {
                if (state.Unclaimed || state.Population <= 0) continue;
                var provinces = map.ProvincesOfState(state.MapIndex);
                neighbours.Clear();
                foreach (var p in provinces)
                {
                    if (map.ProvinceToNation[p] != enemy.MapIndex || map.IsWater(p)) continue;
                    foreach (var adj in map.Neighbors[p])
                    {
                        var owner = map.ProvinceToNation[adj];
                        if (recipients.ContainsKey(owner)) neighbours.Add(owner);
                    }
                }
                foreach (var owner in neighbours)
                {
                    var recipient = recipients[owner];
                    var priority = ObjectiveValue(recipient, state);
                    var held = false;
                    foreach (var p in provinces)
                        if (control[p] == owner && map.ProvinceToNation[p] == enemy.MapIndex) { held = true; break; }
                    if (!held && !c.Defines.PeaceShapeReachUnheld) continue;
                    if (priority == 0 && (!held || recipient == proposer)) continue;
                    candidates.Add(new(recipient, state.MapIndex, (priority + (held ? 1f : 0f)) / MathF.Sqrt(provinces.Length)));
                }
            }
        }
        if (candidates.Count == 0) return;
        candidates.Sort(static (a, b) =>
        {
            var order = b.Priority.CompareTo(a.Priority);
            if (order == 0) order = a.Recipient.Id.CompareTo(b.Recipient.Id);
            return order != 0 ? order : a.State.CompareTo(b.State);
        });

        var baseline = PeaceConference.Round(c, war, demand);
        var best = baseline;
        var value = Value(baseline, proposer);
        // A broad occupation can cost more than this round of talks allows. Adding
        // each smaller objective back to the same rejected bill can never rescue it.
        // Instead combine affordable pieces of that front, still for one recipient.
        var rebuild = !limited && baseline.Provinces.Count > 0 && value < 0f;
        var own = rebuild ? null : baseline;
        var ownValue = 0f;
        // Keep the expensive treaty rounding and pricing bounded even in a world war.
        for (var i = 0; i < Math.Min(3, candidates.Count); i++)
        {
            var objective = candidates[i];
            var proposal = new PeaceDemand { WarId = war.Id, ProposerId = proposer.Id,
                BeneficiaryId = objective.Recipient == proposer ? -1 : objective.Recipient.Id };
            foreach (var p in map.ProvincesOfState(objective.State))
                if (c.NationByMapIndex(map.ProvinceToNation[p]) is { } owner && war.Opposes(proposer.Id, owner.Id))
                    proposal.Provinces.Add(p);
            if (proposal.Provinces.Count == 0) continue;
            var previous = own;
            Consider(proposal, objective.Recipient);
            if (objective.Recipient != proposer || limited || previous is null || previous.Provinces.Count == 0 ||
                proposal.Provinces.IsSubsetOf(previous.Provinces) ||
                (rebuild && !proposal.Provinces.IsSubsetOf(baseline.Provinces))) continue;
            proposal.Provinces.UnionWith(previous.Provinces);
            Consider(proposal, proposer);
        }
        demand.Provinces.Clear();
        if (value <= 0) return;
        demand.Provinces.UnionWith(best.Provinces);
        demand.BeneficiaryId = best.BeneficiaryId;

        void Consider(PeaceDemand proposal, Nation recipient)
        {
            var rounded = PeaceConference.Round(c, war, proposal);
            var utility = Value(rounded, recipient);
            if (rebuild && recipient == proposer && utility > ownValue && rounded.Provinces.IsSubsetOf(baseline.Provinces))
            {
                own = rounded;
                ownValue = utility;
            }
            if (utility <= value) return;
            best = rounded;
            value = utility;
        }

        float ObjectiveValue(Nation recipient, ScenarioState state)
        {
            if (recipient == proposer && war.IsAttacking(proposer.Id) && state.MapIndex == war.ClaimedStateMapIndex)
                return 5f;
            return TerritorialClaims.TitleOf(c, recipient, state) switch
            {
                TerritorialTitle.Homeland => 4f,
                TerritorialTitle.Claim => 2f,
                _ => 0f
            };
        }

        float Value(PeaceDemand proposal, Nation recipient)
        {
            if (proposal.Provinces.Count == 0) return 0f;
            // This is the same rounded, recipient-specific bill the player sees.
            var price = ledger.Cost(proposal);
            if (!float.IsFinite(price) || price > budget) return -1f;
            var value = 0f;
            var regions = new HashSet<int>();
            foreach (var p in proposal.Provinces)
            {
                var region = map.ProvinceToState[p];
                if (!regions.Add(region) || c.StateByMapIndex(region) is not { } state) continue;
                var goal = ObjectiveValue(recipient, state);
                // Limited or weary countries avoid unrelated acquisitions.
                value += goal > 0 ? goal : limited ? -.5f : 1f;
            }
            return value - price / budget * (limited ? 2f : .65f);
        }
    }

    private static void WriteNegotiatedTerms(Campaign c, Nation proposer, StrategicWar war, PeaceLedger ledger,
        PeaceDemand demand, float budget)
    {
        var beneficiary = PeaceConference.Beneficiary(c, demand);
        var enemy = c.NationById(war.EnemyLeaderOf(proposer.Id));
        if (beneficiary is null || enemy is null) return;
        var d = c.Defines;
        var left = budget - ledger.Cost(demand);
        var weary = WantsShortSettlement(c, proposer, war);
        var tradeFirst = beneficiary.TradeDependenceOn(enemy.Id) > .1f && beneficiary.Treasury > 0;
        var slots = weary ? 1 : 2;
        void Ask(ref bool term, float cost)
        {
            if (term || slots == 0 || !float.IsFinite(cost) || cost < 0 || cost > left) return;
            term = true;
            left -= cost;
            slots--;
        }
        if (weary) Ask(ref demand.LongTruce, d.PeaceCostLongTruce);
        if (tradeFirst) Ask(ref demand.TradeConcessions, d.PeaceCostTradeConcessions);
        if (enemy.Treasury > 0) Ask(ref demand.Reparations, d.PeaceCostReparations);
        if (demand.Provinces.Count > 0 && WantsLongTruce(c, proposer, war, demand))
            Ask(ref demand.LongTruce, d.PeaceCostLongTruce);
        Ask(ref demand.TradeConcessions, d.PeaceCostTradeConcessions);
        if (!war.Limited) Ask(ref demand.Demilitarise, d.PeaceCostDemilitarise);
    }
}
