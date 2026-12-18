using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class WarBillTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("war bills: " + detail);
        Console.WriteLine("PASS war bills: " + detail);
    }

    static Campaign World(out Nation defender, float cash, bool human = false)
    {
        var c = WarEmergencyTests.Fixture(out defender, out _);
        if (human)
        {
            c.ConfigureSinglePlayer(defender.Id);
            defender.Delegated.Add(Delegation.Command);
            defender.ArmyByHand = false;
        }
        defender.Treasury = cash;
        defender.Gdp = 500f; // 0.75 weekly credit, enough for one 0.60 division
        defender.FoundingDivisions = defender.EstablishedDivisions = 2f;
        c.Defines.ArmyRebuildIntervalDays = 1;
        c.Defines.WarEmergencyRaisesMilitia = false;
        return c;
    }

    static void NoOrder(Campaign c, Nation n, float cash, float hands, string detail)
    {
        Check(n.Treasury == cash && n.PublicDebt == 0f && n.DebtIssuedWeekly == 0f &&
            n.ManpowerReserve == hands && c.Recruitment.All(o => o.NationId != n.Id), detail);
    }

    [TestSuite("--war-bills-only", IncludeInDefaultRun = true,
        Description = "Staff authority, loans, refusal atomicity and real emergency defence")]
    public static void Run()
    {
        var human = World(out var player, .12f, human: true);
        var hands = player.ManpowerReserve;
        Attrition.Tick(human);
        NoOrder(human, player, .12f, hands, "staff do not take out a player loan");
        var idle = WarEmergencyTests.Unit(human, player.Id, 1);
        WarEmergency.Tick(human);
        NoOrder(human, player, .12f, hands, "delegated command cannot take out a player loan");
        Check(idle.AssignedWarId == human.Wars[0].Id && idle.OrderProvinceId > 0,
            "an idle unit can still cover an open post without credit");

        var funded = World(out var rich, 1f, human: true);
        Attrition.Tick(funded);
        Check(funded.Recruitment.Any(o => o.NationId == rich.Id && o.PaidCost > 0) &&
            rich.Treasury < 1f && rich.Treasury >= 0f && rich.PublicDebt == 0f,
            "the player's staff can still buy a formation with cash");

        var manual = World(out var byHand, 1f, human: true);
        byHand.ArmyByHand = true;
        WarEmergency.Tick(manual);
        NoOrder(manual, byHand, 1f, byHand.ManpowerReserve, "delegated command respects manual recruitment");

        var ai = World(out var nation, .1f);
        var allowance = SovereignFinance.AvailableCredit(ai, nation);
        var planned = QuickAmountRules.PlanEverywhereRecruitment(ai, nation, ai.States, "line_infantry",
            MobilisationMode.Standard, 1, false, true);
        Check(planned.Items.Count == 1 && nation.PublicDebt == 0 && nation.Treasury == .1f,
            "multi-region preview shares the allowance without borrowing");
        WarEmergency.Tick(ai);
        var paid = ai.Recruitment.Single(o => o.NationId == nation.Id).PaidCost;
        var loan = paid - .1f;
        Check(loan > 0f && loan <= allowance && nation.Treasury == 0f &&
            nation.DebtIssuedWeekly == loan && nation.PublicDebt == loan && nation.ManpowerReserve < hands,
            "emergency AI spends cash first, borrows the exact shortfall and uses personnel");
        var after = CampaignFingerprint.Of(ai);
        var next = new RaiseArmyCommand { IssuerId = nation.Id, StateMapIndex = 1002, AllowDeficit = true };
        next.Apply(ai);
        Check(next.FailureReason.Length > 0 && CampaignFingerprint.Of(ai) == after,
            "a second order cannot reuse the weekly allowance");

        foreach (var reason in new[] { "cash", "default", "disabled", "manpower", "overdraft", "placement" })
        {
            var c = World(out var n, .03f);
            if (reason == "cash") n.Gdp = 3.012f;
            if (reason == "default") n.DebtCondition = DebtCondition.Default;
            if (reason == "disabled") c.SetFeature("public_debt", false);
            if (reason == "manpower") n.ManpowerReserve = 0;
            if (reason == "overdraft") n.Treasury = -.1f;
            var order = new RaiseArmyCommand
            {
                IssuerId = n.Id, StateMapIndex = reason == "placement" ? 1004 : 1001, AllowDeficit = true
            };
            var before = CampaignFingerprint.Of(c);
            var prior = n.ManpowerReserve;
            var cash = n.Treasury;
            order.Apply(c);
            Check(order.FailureReason.Length > 0 && before == CampaignFingerprint.Of(c), reason + " refusal is atomic");
            NoOrder(c, n, cash, prior, reason + " refusal moves no cash, credit or personnel");
        }
    }
}
