using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Army
{
    // A paid job belongs to this formation, not its index in the army list.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InfantryRefit Refit;
}

public sealed class InfantryRefit
{
    public string From;
    public string Target;
    public int Days;
    public int Worked;
    public int LastProcessedDay;
    public float Paid;
}

/// <summary>One infantry model per rung. The era opens new orders, never a free field upgrade.</summary>
public static class HistoricalInfantry
{
    public const string Regular = "line_infantry";

    public static UnitTypeDefinition Current(Campaign c)
    {
        var regular = UnitTypeCatalog.Get(Regular);
        if (!RecruitmentSystem.UsesHistoricalPrices(c) || regular.InfantryEra.Length == 0) return regular;
        var now = Availability.WorldEra(c, out var ladder);
        var end = EraSets.IndexOf(ladder, regular.InfantryEra);
        if (end < 0 || now >= end) return regular;
        var selected = regular;
        var latest = -1;
        foreach (var t in UnitTypeCatalog.AllModels)
        {
            if (!t.HistoricalInfantry) continue;
            var stage = EraSets.IndexOf(ladder, t.InfantryEra);
            // A mod can supply a replacement on the same rung. A missing or
            // unknown era cannot displace the ordinary template.
            if (stage < 0 || stage > now || stage < latest) continue;
            selected = t;
            latest = stage;
        }
        return selected;
    }

    internal static bool Offered(Campaign c, string id)
    {
        if (id == Regular) return !RecruitmentSystem.UsesHistoricalPrices(c) || Current(c).Id == id;
        var template = UnitTypeCatalog.Get(id);
        return !template.HistoricalInfantry ||
               (RecruitmentSystem.UsesHistoricalPrices(c) && Current(c).Id == id);
    }

    // Only the old regular order is an alias. An explicit mod prohibition on
    // either end must still reject it. Existing queues keep their saved ID.
    internal static string OrderId(Campaign c, Nation n, string id) =>
        id == Regular && n is not null && RecruitmentSystem.UsesHistoricalPrices(c) &&
        Availability.Allowed(c, n, Availability.Units, Regular) ? Current(c).Id : id;

    internal static float Weight(UnitTypeDefinition t, int people) =>
        t.HistoricalInfantry ? people / MilitaryBootstrap.DivisionSize : 1f;

    internal static void AdjustBill(Campaign c, UnitTypeDefinition t, Dictionary<string, float> bill)
    {
        if (t.HistoricalInfantry)
            Scale(bill, Weight(t, t.RecruitmentPersonnel));
        SubstituteEarlySteel(c, bill);
    }

    internal static void SubstituteEarlySteel(Campaign c, Dictionary<string, float> bill)
    {
        if (c.HistoricalEra.Id is "confessional" or "absolutism" or "revolutions" &&
            bill.Remove("Steel", out var metal))
            bill["Arms"] = bill.GetValueOrDefault("Arms") + metal;
    }

    private static void Scale(Dictionary<string, float> bill, float factor)
    {
        foreach (var key in bill.Keys)
            bill[key] = StableMath.Round(bill[key] * factor, 3);
    }

    public static bool CanWork(Army a) =>
        !a.InBattle && !a.IsMoving && a.EmbarkedFleetId < 0 && !a.CutOff && a.SupplyLevel >= .22f;

    public static bool Eligible(Campaign c, Nation n, Army a, UnitTypeDefinition target)
    {
        if (n is null || a is null || a.NationId != n.Id || a.Refit is not null ||
            a.ContractUntilDay >= 0 || a.LentById >= 0 || a.Personnel <= 0 || a.MaxPersonnel <= 0 ||
            a.TemplateId == target.Id || !RecruitmentSystem.UsesHistoricalPrices(c)) return false;
        var old = UnitTypeCatalog.Get(a.TemplateId);
        if (!old.HistoricalInfantry || old.Id != a.TemplateId) return false;
        Availability.WorldEra(c, out var ladder);
        var from = EraSets.IndexOf(ladder, old.InfantryEra);
        return from >= 0 && from < EraSets.IndexOf(ladder, target.InfantryEra) &&
               RecruitmentSystem.IsTemplateAvailable(c, n, target.Id) && RecruitmentSystem.Enabled(c) &&
               MechanicFeatures.SystemEnabled(c, nameof(RecruitmentSystem));
    }

    // A full establishment needs weapons even for vacancies. It never needs new
    // people here. Reprice the scaled bill against the actual depot, not a
    // multiple of the shortage on a hypothetical full new regiment.
    public static float Quote(Campaign c, Nation n, Army a, UnitTypeDefinition target,
        out Dictionary<string, float> bill)
    {
        var factor = target.RefitShare * a.MaxPersonnel / target.RecruitmentPersonnel;
        bill = RecruitmentSystem.MaterialBill(c, target, 1, MobilisationMode.Standard);
        Scale(bill, factor);
        var extra = StrategicStockpiles.SurchargeForMissingStockpile(c, n, bill, out _);
        return (RecruitmentSystem.CostOf(n, target) * factor + extra) * RecruitmentSystem.TreasuryScale(c, n);
    }

    internal static void Tick(Campaign c)
    {
        if (!RecruitmentSystem.UsesHistoricalPrices(c)) return;
        var target = Current(c);
        HashSet<int> reviewed = null;
        foreach (var a in c.Armies)
        {
            if (a.Refit is { } job)
            {
                if (job.LastProcessedDay >= c.ElapsedDays) continue;
                job.LastProcessedDay = c.ElapsedDays;
                if (!CanWork(a) || a.TemplateId != job.From || UnitTypeCatalog.Get(job.Target).Id != job.Target)
                    continue;
                if (++job.Worked < job.Days) continue;
                a.TemplateId = job.Target;
                a.Refit = null;
                c.MarkStrategicChange();
                continue;
            }
            // Stagger the staff review, one affordable job per country per
            // month. No random draws, debt or spending on behalf of a human.
            if (a.TemplateId == target.Id || (c.ElapsedDays + a.NationId) % 30 != 0 || !CanWork(a)) continue;
            var n = c.NationById(a.NationId);
            if (n is null || n.IsHuman || n.Movement is not null || !Delegation.ComputerRuns(n, Delegation.Army) ||
                n.WeeklyBalance < 0f || !Eligible(c, n, a, target) ||
                !(reviewed ??= new HashSet<int>()).Add(n.Id)) continue;
            var quote = Quote(c, n, a, target, out _);
            if (n.Treasury < 2f * quote + ConstructionQueue.Bill(c, n, c.Defines.ArmyStaffConstructionReserveWeeks))
                continue;
            new ReequipInfantryCommand
            {
                IssuerId = n.Id, ArmyId = a.Id, ExpectedTemplateId = a.TemplateId,
                TargetTemplateId = target.Id, ExpectedCost = quote, ExpectedDays = target.RefitDays
            }.Apply(c);
        }
    }
}

public sealed class ReequipInfantryCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int ArmyId { get; init; }
    public string ExpectedTemplateId { get; init; }
    public string TargetTemplateId { get; init; }
    public float ExpectedCost { get; init; }
    public int ExpectedDays { get; init; }
    public string FailureReason { get; private set; } = "";

    public void Apply(Campaign c)
    {
        FailureReason = Loc.Get("era_army.stale");
        if (!MechanicFeatures.Allows(c, this)) return;
        var n = c.NationById(IssuerId);
        var a = c.Armies.Find(candidate => candidate.Id == ArmyId);
        var target = HistoricalInfantry.Current(c);
        if (a is null || a.TemplateId != ExpectedTemplateId || target.Id != TargetTemplateId ||
            target.RefitDays != ExpectedDays || !HistoricalInfantry.Eligible(c, n, a, target)) return;
        if (!HistoricalInfantry.CanWork(a)) { FailureReason = Loc.Get("era_army.wait"); return; }
        var cost = HistoricalInfantry.Quote(c, n, a, target, out var bill);
        if (!float.IsFinite(cost) || cost <= 0f || ExpectedCost != cost) return;
        if (!float.IsFinite(n.Treasury) || n.Treasury < cost) { FailureReason = Loc.Get("era_army.need"); return; }
        var before = n.Treasury;
        n.Treasury -= cost;
        MoneyLedger.Book(n, MoneyFlow.Military, n.Treasury - before);
        StrategicStockpiles.ConsumeBill(c, n, bill);
        a.Refit = new InfantryRefit
        {
            From = a.TemplateId, Target = target.Id, Days = target.RefitDays,
            LastProcessedDay = c.ElapsedDays, Paid = cost
        };
        FailureReason = "";
        c.MarkStrategicChange();
    }
}
