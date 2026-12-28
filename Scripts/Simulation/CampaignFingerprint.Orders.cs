// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation.Controls;

namespace DealOrForce.Simulation;

public static partial class CampaignFingerprint
{
    // In a paused game an unstarted site need not have moved any money. A queue
    // order and the right to undo it still determine the next player command.
    // These checks extend the simulation baselines only for live peers.
    public static ulong ForNetwork(Campaign campaign)
    {
        if (campaign is null) return 0;
        var hash = WorldHash(campaign, longCampaignClock: true, parties: true, liveOrders: true);
        MixSites(campaign, ref hash);
        MixTraining(campaign, ref hash);
        MixWarCalls(campaign, ref hash);
        MixTradeInstructions(campaign, ref hash);
        var journal = campaign.Batches;
        Mix(ref hash, journal.Serial);
        Mix(ref hash, journal.ByIssuer.Count);
        if (journal.ByIssuer.Count == 0) return hash;
        foreach (var receipt in journal.ByIssuer.Values.OrderBy(r => r.IssuerId))
            MixReceipt(receipt, ref hash);
        return hash;
    }

    // Instructions can differ long before either nation has a shortfall or a route.
    // Key insertion order is local to the desk, especially after withdrawing a row.
    private static void MixTradeInstructions(Campaign c, ref ulong hash)
    {
        foreach (var nation in c.Nations)
        {
            var settings = nation.TradeSettings;
            if (settings.Count == 0) continue;
            MixText(ref hash, "trade_desk");
            Mix(ref hash, nation.Id);
            Mix(ref hash, settings.Count);
            foreach (var (key, value) in settings.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                MixText(ref hash, key);
                MixFloat(ref hash, value);
            }
        }
    }

    private static void MixSites(Campaign c, ref ulong hash)
    {
        Mix(ref hash, c.Construction.Count);
        // National funding is allocated in queue order. Sorting by ID would hide reordering.
        foreach (var site in c.Construction)
        {
            Mix(ref hash, site.Id);
            Mix(ref hash, site.NationId);
            Mix(ref hash, site.StateMapIndex);
            Mix(ref hash, (int)site.Building);
            MixFloat(ref hash, site.Cost);
            MixFloat(ref hash, site.Paid);
            if (site.CivilianLevelSize != 0f) MixFloat(ref hash, site.CivilianLevelSize);
            if (site.WorkshopPaymentRemainder != 0f) MixFloat(ref hash, site.WorkshopPaymentRemainder);
            Mix(ref hash, site.DurationDays);
            MixFloat(ref hash, site.ProgressDays);
            Mix(ref hash, site.StalledSinceDay);
        }
    }

    private static void MixTraining(Campaign c, ref ulong hash)
    {
        Mix(ref hash, c.NextRecruitmentId);
        Mix(ref hash, c.Recruitment.Count);
        foreach (var order in c.Recruitment)
        {
            Mix(ref hash, order.Id);
            Mix(ref hash, order.NationId);
            Mix(ref hash, order.StateMapIndex);
            MixText(ref hash, order.TemplateId);
            Mix(ref hash, order.Count);
            Mix(ref hash, order.PersonnelPerDivision);
            MixFloat(ref hash, order.PaidCost);
            Mix(ref hash, order.DurationDays);
            Mix(ref hash, order.TrainedDays);
            Mix(ref hash, order.LastProcessedDay);
            Mix(ref hash, (int)order.Mode);
        }
    }

    private static void MixReceipt(BatchUndoRecord receipt, ref ulong hash)
    {
        Mix(ref hash, receipt.IssuerId);
        Mix(ref hash, receipt.Serial);
        Mix(ref hash, (int)receipt.Kind);
        foreach (var id in receipt.ConstructionIds) Mix(ref hash, id);
        foreach (var rate in receipt.PolicyRates)
        {
            MixText(ref hash, rate.LineId);
            MixFloat(ref hash, rate.PreviousRate);
            Mix(ref hash, rate.WasImplicit ? 1 : 0);
        }
        foreach (var item in receipt.RecruitmentItems)
        {
            Mix(ref hash, item.OrderId);
            Mix(ref hash, item.StateMapIndex);
            Mix(ref hash, item.CreatedDay);
            Mix(ref hash, item.WasStockpilesSeeded ? 1 : 0);
            MixFloat(ref hash, item.StabilityDelta);
            MixFloat(ref hash, item.RadicalismDelta);
            MixFloat(ref hash, item.LivingDelta);
            foreach (var refund in item.StockpileRefunds.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                MixText(ref hash, refund.Key);
                MixFloat(ref hash, refund.Value);
            }
        }
    }
}
