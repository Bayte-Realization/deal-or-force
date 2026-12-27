// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class PeaceNegotiation
{
    public static void Resolve(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms) =>
        Resolve(campaign, war, proposerId, terms, requireAcceptance: true);

    internal static void Resolve(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms,
        bool requireAcceptance)
    {
        if (campaign is null || war is null) return;
        var block = requireAcceptance
            ? BlockReason(campaign, war, proposerId, terms)
            : HardBlockReason(campaign, war, proposerId, terms);
        war.LastNegotiation = block.Length == 0 ? "Agreement reached" : block;
        war.LastPeaceProposalDay = campaign.ElapsedDays;
        if (block.Length > 0) return;

        RestoreControl(campaign, war, terms);
        ApplyConcessions(campaign, war, proposerId, terms);
        var indemnity = EnforceBorder(campaign, war, proposerId, terms);
        var lineWinner = terms == PeaceTerms.StatusQuo ? new StatusQuoSettlement(campaign, war).Sign() : -1;

        war.Ended = true;
        campaign.MarkWarsChanged();
        war.EndedDay = campaign.ElapsedDays;
        war.PeaceProposerId = proposerId;
        war.WinnerId = SignatoryWinner(war, proposerId, terms, lineWinner);

        Factions.SettleCivilWarSurvivors(campaign, war, preserveRemnant: terms == PeaceTerms.FieldVictory);
        war.PeaceSummary = Summary(campaign, war, proposerId, indemnity ? PeaceTerms.WarReparations : terms);
        war.AttackerFront.Clear();
        war.DefenderFront.Clear();
        war.UnopposedProgress.Clear();
        Escalation.Settle(campaign, war);
        SignCoalitionTruce(campaign, war, terms);
        StandDown(campaign, war);
        campaign.MarkMapChanged();
    }

    internal static int SignatoryWinner(StrategicWar war, int proposerId, PeaceTerms terms, int lineWinner) =>
        terms switch
        {
            PeaceTerms.Capitulate => war.EnemyLeaderOf(proposerId),
            PeaceTerms.WhitePeace or PeaceTerms.Ceasefire => -1,
            PeaceTerms.StatusQuo => lineWinner,
            PeaceTerms.FieldVictory => proposerId,
            _ => (war.IsAttacking(proposerId) ? war.WarScore : -war.WarScore) > 0f ? proposerId : -1
        };

    private static void RestoreControl(Campaign campaign, StrategicWar war, PeaceTerms terms)
    {
        if (campaign.ProvinceController is null || !PeaceOutcome.RestoresControl(terms)) return;
        var frozen = terms == PeaceTerms.Ceasefire && campaign.FeatureEnabled("land_arrangements")
            ? LandArrangementSystem.FreezeLine(campaign, war) : null;
        foreach (var (province, before) in war.OriginalController)
        {
            if (!PeaceOccupation.MaySettle(campaign, war, province)) continue;
            if (frozen?.Contains(campaign.ProvinceMap.ProvinceToState[province]) == true) continue;
            campaign.SetProvinceController(province, before);
        }
    }

    private static void ApplyConcessions(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms)
    {
        if (terms is PeaceTerms.WarReparations or PeaceTerms.TradeConcessions)
        {
            var payer = campaign.NationById(war.EnemyLeaderOf(proposerId));
            var receiver = campaign.NationById(proposerId);
            PayIndemnity(campaign, war, payer, receiver, terms == PeaceTerms.TradeConcessions ? 0.015f : 0.03f);
        }

        if (terms == PeaceTerms.TradeConcessions)
        {
            var tradeRelation = CampaignDiplomacy.Get(campaign, proposerId, war.EnemyLeaderOf(proposerId));
            // The unequal treaty, as at a conference: the loser opens its market to the winner.
            var winner = campaign.NationById(proposerId);
            var beaten = campaign.NationById(war.EnemyLeaderOf(proposerId));
            AgreementSystem.Sign(campaign, tradeRelation, AgreementKind.TradeAgreement,
                TradeTermsCatalog.Concession(campaign, winner, beaten, 10));
            DealTally.Count("trade_agreement.source.peace_offer");
        }

        if (terms == PeaceTerms.DemilitarizedSettlement)
        {
            var winnerId = proposerId;
            var loserId = war.EnemyLeaderOf(proposerId);
            foreach (var division in campaign.Armies.Where(division => division.NationId == loserId))
            {
                division.Equipment = MathF.Min(division.Equipment, 0.45f);
                division.Cohesion = MathF.Min(division.Cohesion, 0.55f);
                division.Strength = MathF.Min(division.Strength, 0.72f);
            }
            var winner = campaign.NationById(winnerId);
            if (winner is not null) winner.WarSupport = MathF.Min(1f, winner.WarSupport + 0.04f);
        }
    }

    private static bool EnforceBorder(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms)
    {
        if (!PeaceOutcome.SettlesTerritory(terms) ||
            campaign.ProvinceController is null || campaign.ProvinceOccupation is null) return false;
        var line = new EnforcedSettlement(campaign, war, proposerId, terms);
        line.Sign();
        if (!line.Indemnity) return false;
        var winner = campaign.NationByMapIndex(line.WinnerIndex);
        PayIndemnity(campaign, war, campaign.NationById(war.EnemyLeaderOf(winner.Id)), winner, 0.03f);
        return true;
    }

    private static void PayIndemnity(Campaign campaign, StrategicWar war, Nation payer, Nation receiver, float share)
    {
        if (payer is null || receiver is null) return;
        var payment = PeaceAnnexation.Indemnity(campaign, war, payer, share);
        var payerBefore = payer.Treasury;
        payer.Treasury -= payment;
        MoneyLedger.Book(payer, MoneyFlow.Reparations, payer.Treasury - payerBefore);
        var receiverBefore = receiver.Treasury;
        receiver.Treasury += payment;
        MoneyLedger.Book(receiver, MoneyFlow.Reparations, receiver.Treasury - receiverBefore);
        war.Reparations = payment;
    }

    private static string Summary(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms) =>
        terms switch
        {
            PeaceTerms.Ceasefire => Loc.Get(campaign.FeatureEnabled("land_arrangements") ? "peace.outcome.freeze" : "peace.outcome.ceasefire_return"),
            PeaceTerms.WhitePeace => "White peace restored the pre-war control map.",
            PeaceTerms.WarReparations => $"Pre-war borders were restored and ${war.Reparations:0.00}B in reparations changed hands.",
            PeaceTerms.TradeConcessions => $"Pre-war borders were restored; a trade agreement and ${war.Reparations:0.00}B concession were imposed.",
            PeaceTerms.DemilitarizedSettlement => "Pre-war borders were restored and the defeated armed forces were partially demobilised.",
            PeaceTerms.EnforceWarGoal or PeaceTerms.EnforceDemands => war.AnnexedProvinces > 0
                ? Loc.Format("peace.review.signed", campaign.NationById(proposerId)?.DisplayName, war.AnnexedProvinces)
                : Loc.Get("peace.review.unchanged"),
            PeaceTerms.StatusQuo => StatusQuoSettlement.Summary(campaign, war),
            PeaceTerms.FieldVictory => Loc.Format("field_victory.signed", campaign.NationById(proposerId)?.DisplayName ?? ""),
            _ => $"{campaign.NationById(proposerId)?.Name ?? "A belligerent"} capitulated."
        };

    private static void SignCoalitionTruce(Campaign campaign, StrategicWar war, PeaceTerms terms)
    {
        var truceUntil = campaign.ElapsedDays + (terms == PeaceTerms.Ceasefire ? 365 : PeaceConference.StandardTruceDays);
        foreach (var attackingId in war.Side(true))
            foreach (var defendingId in war.Side(false))
            {
                if (attackingId == defendingId) continue;
                var relation = CampaignDiplomacy.Get(campaign, attackingId, defendingId);
                if (relation.Stance == DiplomaticStance.Allied) campaign.NoteAllianceChange();
                relation.Stance = DiplomaticStance.Truce;
                relation.TruceUntil = truceUntil;
                relation.LastActionDay = campaign.ElapsedDays;
                relation.Opinion = Math.Min(relation.Opinion, -35f);
            }
    }

    private static void StandDown(Campaign campaign, StrategicWar war)
    {
        var released = new List<Army>();
        for (var i = 0; i < campaign.Armies.Count; i++)
        {
            var army = campaign.Armies[i];
            if (army.AssignedWarId != war.Id) continue;
            released.Add(army);
            PostwarArmyOrders.Release(army);
        }
        for (var i = 0; i < campaign.Battles.Count; i++)
        {
            var battle = campaign.Battles[i];
            if (battle.WarId == war.Id && !battle.Ended)
                Warfare.EndBattleWithoutVictory(campaign, battle, "Peace agreement");
        }
        // A division on the whole front goes back to holding it if another war still has one.
        BorderFronts.ReturnToWholeFronts(campaign, released);
        war.PendingOfferFromId = -1;
        PostwarArmyOrders.AfterPeace(campaign, war.Side(true).Concat(war.Side(false)));
    }
}
