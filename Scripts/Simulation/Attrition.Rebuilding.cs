// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // In a deficit, peacetime expansion must fit this many weeks of current revenue.
    // Zero disables the revenue limit. Manual orders and wartime call-ups are separate.
    public int ArmyStaffExpansionWeeks { get; set; }
}

public static partial class Attrition
{
    private readonly record struct Rebuild(float Gap, bool Overrun, bool ShortFront)
    {
        public bool Urgent => Overrun || ShortFront;

        public int Batch(Defines d)
        {
            if (Overrun) return Math.Clamp((int)MathF.Ceiling(Gap / 3), 1, Math.Max(1, d.ArmyEmergencyRaises));
            if (ShortFront) return Math.Clamp((int)MathF.Ceiling(Gap), 1, Math.Max(1, d.ArmyWartimeRaiseBatch));
            return 1;
        }
    }

    private static void ReviewStrength(Campaign c, Nation n, float strength)
    {
        var d = c.Defines;
        var overrun = WarWeariness.Overrun(c, n);
        var need = WarNeed(c, n);
        var interval = d.ArmyRebuildIntervalDays / (overrun ? 3 : need > strength ? 2 : 1);
        if ((c.ElapsedDays + n.Id) % Math.Max(1, interval) != 0) return;

        var recruit = Delegation.ComputerRuns(n, Delegation.Army);
        var reduce = Delegation.ComputerRuns(n, Delegation.Demobilisation);
        if (!recruit && !reduce) return;
        n.EstablishedDivisions = M.Lerp(n.EstablishedDivisions, Establishment(c, n), d.ArmyEstablishmentDrift);
        bool fighting = RecruitmentSystem.Fighting(c, n.Id);
        if (reduce && !fighting && ExcessCost(c, n, strength)) { StandDown(c, n); return; }
        if (!recruit) return;
        if (fighting && strength > n.EstablishedDivisions * d.ArmyDisbandMargin && strength >= need) return;

        var gap = StaffTarget(d, n.EstablishedDivisions, need, overrun) - strength;
        if (gap <= 0f) return;
        if (!fighting && RecruitmentSystem.InTraining(c, n.Id).Divisions >= gap) return;
        var price = StaffDivisionCost(c, n);
        if (!fighting && strength >= n.FoundingDivisions && !CanExpand(c, n, price)) return;
        RecruitToTarget(c, n, new Rebuild(gap, overrun, need > strength), price);
    }

    private static bool ExcessCost(Campaign c, Nation n, float strength)
    {
        if (strength <= n.EstablishedDivisions * c.Defines.ArmyPeaceDisbandMargin) return false;
        if (n.WarPlanTargetId >= 0 || AiStatecraft.Threatened(c, n)) return false;
        var surplus = MathF.Max(1f, strength - n.EstablishedDivisions);
        return n.Treasury < 0f || (n.Treasury < c.Defines.ArmyRebuildCost * surplus &&
            n.Gdp > 0 && n.Treasury / n.Gdp < 0.005f);
    }

    private static float StaffTarget(Defines d, float establishment, float need, bool overrun)
    {
        var target = establishment * d.ArmyRebuildCeiling;
        if (need <= target) return target;
        var budget = establishment * (overrun ? d.ArmyWarCeilingOverrun : d.ArmyWarCeiling);
        return MathF.Max(budget, overrun ? need : need * .75f);
    }

    // The staff need not buy a second division while the first is still
    // training. When the books are in deficit, leave cash for the projected
    // shortfall and for the builders. The defence of a front never waits here.
    internal static bool CanExpand(Campaign c, Nation n, float price)
    {
        var weeks = Math.Clamp(c.Defines.ArmyStaffExpansionWeeks, 0, 104);
        if (weeks == 0) return true;
        var balance = BudgetReading.Of(n, n.Gdp / 52f, false).Balance;
        if (balance >= 0) return true;
        if (price > ConstructionQueue.WeeklyIncome(c, n) * weeks) return false;
        var reserved = ConstructionQueue.Bill(c, n, c.Defines.ArmyStaffConstructionReserveWeeks);
        return n.Treasury - price - reserved >= -balance * weeks;
    }

    private static void RecruitToTarget(Campaign c, Nation n, Rebuild request, float price)
    {
        var model = HistoricalInfantry.Current(c);
        if (!RecruitmentSystem.IsTemplateAvailable(c, n, model.Id)) return;
        var mayBorrow = request.Urgent && !n.IsHuman;
        var reserve = request.Urgent ? 0f : ConstructionQueue.Bill(c, n, c.Defines.ArmyStaffConstructionReserveWeeks);
        var minimum = c.Defines.ArmyRebuildCost * RecruitmentSystem.TreasuryScale(c, n);
        var cashNeeded = MathF.Max(minimum, price + reserve);
        if (!mayBorrow && n.Treasury < cashNeeded) return;
        var home = HomeState(c, n);
        if (home < 0) return;
        int batch = request.Batch(c.Defines);
        for (int i = 0; i < batch; i++)
        {
            if (n.ManpowerReserve < model.RecruitmentPersonnel || !WarWeariness.MayRaise(c, n)) break;
            if (!mayBorrow && n.Treasury < cashNeeded) break;
            var order = new RaiseArmyCommand
            {
                IssuerId = n.Id, StateMapIndex = home, TemplateId = model.Id, Divisions = 1f, AllowDeficit = mayBorrow
            };
            var before = n.Treasury;
            var queued = c.Recruitment.Count;
            order.Apply(c);
            if (c.Recruitment.Count == queued) break;
            if (n.IsHuman && order.FailureReason.Length == 0)
                c.Chronicle.Record(c, "army_raised_by_staff", n.Id, subject: Fmt.Money(MathF.Max(0f, before - n.Treasury)),
                    place: c.StateByMapIndex(home)?.Name ?? "", isPublic: false);
        }
    }
}
