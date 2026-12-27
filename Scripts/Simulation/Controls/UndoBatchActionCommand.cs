// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation.Controls;

/// <summary>A player names a receipt. The simulation owns the bill and refund amounts.</summary>
public sealed class UndoBatchActionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public BatchActionKind Kind { get; init; }
    public long Serial { get; init; }
    public bool Dismiss { get; init; }

    [JsonIgnore] public int UndoneCount { get; private set; }
    [JsonIgnore] public float RefundedCash { get; private set; }
    [JsonIgnore] public int RefundedManpower { get; private set; }
    internal bool AwaitingHost { get; private set; } = true;

    internal static ConstructionProject UnstartedSite(Campaign c, int issuer, int id) =>
        c.Construction.Find(site => site.Id == id && site.NationId == issuer && site.Paid == 0f && site.Progress == 0f);

    internal static RecruitmentOrder UnstartedOrder(Campaign c, int issuer, int id) =>
        c.Recruitment.Find(order => order.Id == id && order.NationId == issuer && order.TrainedDays == 0);

    public void Apply(Campaign campaign)
    {
        AwaitingHost = false;
        UndoneCount = 0;
        RefundedCash = 0;
        RefundedManpower = 0;
        if (!MechanicFeatures.Allows(campaign, this) || campaign.NationById(IssuerId) is not { } nation) return;
        var rec = BatchActionUndo.Peek(campaign, IssuerId);
        if (rec is null || rec.Serial != Serial || rec.Kind != Kind) return;
        if (!Dismiss) Reverse(campaign, nation, rec);
        BatchActionUndo.Forget(campaign, IssuerId);
    }

    private void Reverse(Campaign c, Nation n, BatchUndoRecord rec)
    {
        foreach (var id in rec.ConstructionIds)
            if (UnstartedSite(c, IssuerId, id) is { } site && c.Construction.Remove(site)) UndoneCount++;

        // Reverse the order of debits. A seeded depot can be shared by multiple regions.
        for (var i = rec.RecruitmentItems.Count - 1; i >= 0; i--)
            RestoreOrder(c, n, rec.RecruitmentItems[i]);

        foreach (var rate in rec.PolicyRates)
        {
            var line = BudgetCore.Find(rate.LineId);
            if (line is null) continue;
            if (rate.WasImplicit && line.Store == BudgetStore.Policy) n.PolicyRates.Remove(line.Id);
            else BudgetCore.SetRate(n, line, rate.PreviousRate);
            UndoneCount++;
        }
        if (UndoneCount > 0) c.MarkStrategicChange();
    }

    private void RestoreOrder(Campaign c, Nation n, RecruitmentUndoItem item)
    {
        var order = UnstartedOrder(c, n.Id, item.OrderId);
        if (order is null || order.StateMapIndex != item.StateMapIndex) return;
        c.Recruitment.Remove(order);
        var before = n.Treasury;
        n.Treasury += order.PaidCost;
        MoneyLedger.Book(n, MoneyFlow.Military, n.Treasury - before);
        RefundedCash += order.PaidCost;
        var manpower = order.PersonnelPerDivision * order.Count;
        n.ManpowerReserve += manpower;
        RefundedManpower += manpower;
        RestoreDepot(c, n, item);
        n.Stability = M.Clamp01(n.Stability + item.StabilityDelta);
        if (c.StateByMapIndex(item.StateMapIndex) is { } region)
        {
            region.Radicalism = M.Clamp01(region.Radicalism + item.RadicalismDelta);
            region.StandardOfLiving = M.Clamp01(region.StandardOfLiving + item.LivingDelta);
        }
        UndoneCount++;
    }

    private static void RestoreDepot(Campaign c, Nation n, RecruitmentUndoItem item)
    {
        foreach (var (good, amount) in item.StockpileRefunds)
            n.Stockpiles[good] = MathF.Max(0f, n.Stockpiles.GetValueOrDefault(good) + amount);
        if (item.WasStockpilesSeeded || c.ElapsedDays != item.CreatedDay || c.Recruitment.Any(o => o.NationId == n.Id)) return;
        n.Stockpiles.Clear();
        n.StockpilesSeeded = false;
    }
}
