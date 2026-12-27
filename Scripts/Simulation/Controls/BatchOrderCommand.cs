// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation.Controls;

/// <summary>One request goes through the host. Each simulation prices the same set of
/// regions at the order boundary and records only orders that actually succeeded.</summary>
public sealed class BatchOrderCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public BatchActionKind Kind { get; init; }
    public int[] Regions { get; init; }
    public int Count { get; init; }
    public BuildingKind Building { get; init; }
    public string TemplateId { get; init; }
    public MobilisationMode Mode { get; init; }
    public bool IsQuarter { get; init; }
    public bool AllowDeficit { get; init; }
    public bool AdjustTaxes { get; init; }

    private EverywhereBuildPlan? _build;
    private EverywhereRecruitPlan? _recruits;
    private ZeroBudgetPlan? _budget;
    private bool _processed;
    private string Status => Loc.Get(_processed ? "batch.refused" : "batch.sent");
    internal EverywhereBuildPlan Build => _build ?? new(Array.Empty<EverywhereBuildItem>(), 0, 0, Status);
    internal EverywhereRecruitPlan Recruits => _recruits ?? new(Array.Empty<EverywhereRecruitItem>(), 0, 0, 0, Status);
    internal ZeroBudgetPlan Budget => _budget ?? new(Array.Empty<PolicyRateChange>(), 0, 0, AdjustTaxes, Status);

    public void Apply(Campaign campaign)
    {
        _processed = true;
        if (!MechanicFeatures.Allows(campaign, this) || campaign.NationById(IssuerId) is not { } nation) return;
        if (Kind == BatchActionKind.Budget)
        {
            Balance(campaign, nation);
            return;
        }
        if (Count < 1 || Regions?.Length > campaign.States.Count) return;
        // A missing list means the whole country. An empty or expired selection orders nothing.
        var states = Regions?.Select(id => campaign.StateByMapIndex(id)).Where(s => s is not null).ToArray();
        if (Kind == BatchActionKind.Construction)
            Construct(campaign, nation, states);
        if (Kind == BatchActionKind.Recruitment && Enum.IsDefined(Mode))
            Recruit(campaign, nation, states);
    }

    private void Construct(Campaign c, Nation n, ScenarioState[] states)
    {
        var plan = QuickAmountRules.PlanEverywhereConstruction(c, n, states, Building, Count);
        _build = plan;
        if (plan.Items.Count == 0) return;
        var ids = new List<int>();
        var placed = new List<EverywhereBuildItem>();
        foreach (var item in plan.Items)
        {
            var site = Place(c, item, ids);
            if (site.Count > 0) placed.Add(site);
        }
        _build = new(placed, ids.Count, placed.Sum(p => p.Cost), ids.Count > 0 ? "" : Status);
        if (ids.Count == 0) return;
        BatchActionUndo.Record(c, new BatchUndoRecord
        {
            IssuerId = IssuerId, Kind = Kind, RegionCount = placed.Count, ItemCount = ids.Count,
            TotalCost = Build.TotalCost, LabelKey = BuildingCatalog.Get(Building).Name, ConstructionIds = ids
        });
    }

    private EverywhereBuildItem Place(Campaign c, EverywhereBuildItem item, List<int> ids)
    {
        var initial = ids.Count;
        var cost = 0f;
        var order = new QueueConstructionCommand
        {
            IssuerId = IssuerId, StateMapIndex = item.Region.MapIndex, Building = Building
        };
        for (int i = 0; i < item.Count; i++)
        {
            var count = c.Construction.Count;
            order.Apply(c);
            if (c.Construction.Count == count) break;
            var project = c.Construction[^1];
            ids.Add(project.Id);
            cost += project.Cost;
        }
        return new(item.Region, ids.Count - initial, cost);
    }

    private void Recruit(Campaign c, Nation n, ScenarioState[] states)
    {
        var plan = QuickAmountRules.PlanEverywhereRecruitment(c, n, states, TemplateId, Mode, Count, IsQuarter, AllowDeficit);
        _recruits = plan;
        if (plan.Items.Count == 0) return;
        var refunds = new List<RecruitmentUndoItem>();
        var trained = new List<EverywhereRecruitItem>();
        foreach (var item in plan.Items)
        {
            var admission = Raise(c, n, item, refunds);
            if (admission.Divisions > 0) trained.Add(admission);
        }
        _recruits = new(trained, trained.Sum(t => t.Divisions), trained.Sum(t => t.Cost), trained.Sum(t => t.Manpower),
            trained.Count > 0 ? "" : Status);
        if (trained.Count == 0) return;
        BatchActionUndo.Record(c, new BatchUndoRecord
        {
            IssuerId = IssuerId, Kind = Kind, RegionCount = trained.Count, ItemCount = Recruits.TotalDivisions,
            TotalCost = Recruits.TotalCost, LabelKey = UnitTypeCatalog.Get(TemplateId).Name, RecruitmentItems = refunds
        });
    }

    private EverywhereRecruitItem Raise(Campaign c, Nation n, EverywhereRecruitItem item, List<RecruitmentUndoItem> receipts)
    {
        var region = item.Region;
        var before = c.Recruitment.Count;
        var seeded = n.StockpilesSeeded;
        var stock = seeded ? new Dictionary<string, float>(n.Stockpiles, StringComparer.OrdinalIgnoreCase) : null;
        var (stability, radicalism, living) = (n.Stability, region.Radicalism, region.StandardOfLiving);
        new RaiseArmyCommand
        {
            IssuerId = IssuerId, StateMapIndex = region.MapIndex, TemplateId = TemplateId,
            Divisions = item.Divisions, Mode = Mode, AllowDeficit = AllowDeficit
        }.Apply(c);
        if (c.Recruitment.Count == before) return default;
        var order = c.Recruitment[^1];
        var refund = new RecruitmentUndoItem
        {
            OrderId = order.Id, StateMapIndex = region.MapIndex, CreatedDay = c.ElapsedDays,
            WasStockpilesSeeded = seeded, StabilityDelta = stability - n.Stability,
            RadicalismDelta = radicalism - region.Radicalism, LivingDelta = living - region.StandardOfLiving
        };
        if (seeded)
            foreach (var (good, amount) in stock)
            {
                var spent = amount - n.Stockpiles.GetValueOrDefault(good);
                if (spent != 0f) refund.StockpileRefunds[good] = spent;
            }
        receipts.Add(refund);
        return new(region, order.Count, order.PaidCost, order.PersonnelPerDivision * order.Count);
    }

    private void Balance(Campaign c, Nation n)
    {
        if (!MechanicFeatures.Allows(c, new SetPolicyRateCommand { IssuerId = n.Id })) return;
        var plan = QuickAmountRules.PlanBalanceToZero(c, n, AdjustTaxes);
        _budget = plan;
        if (plan.Changes.Count == 0) return;
        var rates = new List<PolicyRateUndoItem>();
        foreach (var change in plan.Changes)
        {
            rates.Add(new PolicyRateUndoItem
            {
                LineId = change.LineId, PreviousRate = change.OldRate,
                WasImplicit = BudgetCore.Find(change.LineId)?.Store == BudgetStore.Policy && !n.PolicyRates.ContainsKey(change.LineId)
            });
            new SetPolicyRateCommand { IssuerId = n.Id, LineId = change.LineId, Value = change.NewRate }.Apply(c);
        }
        BatchActionUndo.Record(c, new BatchUndoRecord
        {
            IssuerId = IssuerId, Kind = Kind, ItemCount = rates.Count, LabelKey = "Balance to zero", PolicyRates = rates
        });
    }
}
