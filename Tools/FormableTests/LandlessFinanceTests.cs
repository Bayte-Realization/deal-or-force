using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class LandlessFinanceTests
{
    [TestSuite("--landless-finance-only", Order = 1612, IncludeInDefaultRun = true,
        Description = "A government losing its last province closes only its own liabilities.")]
    public static void Run()
    {
        foreach (var route in new[] { "exile", "underground", "movement", "retired" }) Exercise(route);
    }

    private static void Exercise(string route)
    {
        var c = new Campaign(20261227, new Defines()) { ScenarioId = "landless_finance" };
        var host = c.AddNation(new Nation { Tag = "HST", MapIndex = 501, Population = 1_000_000, Gdp = 100, Treasury = 10 });
        var former = c.AddNation(new Nation { Tag = "FMR", MapIndex = 502, Population = 10_000, Gdp = 5, Treasury = 1 });
        var other = c.AddNation(new Nation { Tag = "OTH", MapIndex = 503, Population = 1_000_000, Gdp = 100, Treasury = 2 });
        var refuge = new ScenarioState { Id = "seat", MapIndex = 3001, NationId = host.Tag,
            NationMapIndex = host.MapIndex, Name = "Seat", Population = host.Population };
        c.States.Add(refuge);
        var cells = Enumerable.Repeat((ushort)3001, 128).ToArray();
        var owners = Enumerable.Repeat((ushort)host.MapIndex, 128).ToArray();
        var map = ProvinceTopology.Build(cells, owners, 16, 8, _ => false);
        c.AttachProvinceTopology(map);
        c.ConfigureSinglePlayer(host.Id);
        c.SetFeature("public_debt", true);
        c.Homelands[former.Id] = new() { refuge.MapIndex };
        SovereignFinance.NormalizeAccounts(c);
        host.Movement = new MovementState { Landless = true };
        host.PublicDebt = 1.25f;
        SovereignFinance.NormalizeAccounts(c, host);
        Check(c.HasOwnedLand(host) && host.DebtMechanicActive && SovereignFinance.Outstanding(host) == 1.25f,
            "a stale movement flag does not discharge a territorial state");
        host.PublicDebt = 0;
        host.Movement = null;
        former.PublicDebt = 12.79f;
        former.DebtArrears = .08f;
        former.PaymentArrears = .04f;
        former.DebtCondition = DebtCondition.Restructuring;
        former.DebtInterestWeekly = .03f;
        former.DebtIssuedWeekly = .05f;
        former.DebtSpreadAnnual = .08f;
        former.DebtMissedWeeks = former.DebtCrisisWeeks = 8;
        former.DebtRestructuringProgress = 12;
        var loan = CampaignDiplomacy.Get(c, host.Id, former.Id);
        loan.LoanLender = host.Id;
        loan.LoanOutstanding = .2f;
        loan.LoanWeekly = .01f;
        loan.LoanMissedWeeks = 2;
        var asset = CampaignDiplomacy.Get(c, former.Id, other.Id);
        asset.LoanLender = former.Id;
        asset.LoanOutstanding = .3f;
        asset.LoanWeekly = .02f;
        var fund = new InternationalOrganization { Id = 1, Budget = 3, Loans = new()
        {
            new() { MotionId = 1, BorrowerId = former.Id, Principal = .2f, Total = .21f, Remaining = .1f },
            new() { MotionId = 2, BorrowerId = other.Id, Principal = .1f, Total = .105f, Remaining = .1f }
        }};
        c.Organizations.Add(fund);
        if (route == "retired")
        {
            // End the state without rolling an exile or creating an insurgent government.
            c.Homelands.Remove(former.Id);
            other.Population = 0;
            SovereignFinance.NormalizeAccounts(c, former);
            Check(former.PublicDebt == 12.79f && !c.HasOwnedLand(former),
                "unsettled transfer is not a write-off");
            MovementFall.Decide(c);
            Check(c.Fallen.Contains(former.Id) && former.Movement is null, "state retired without a movement");
        }
        else if (route == "exile") MovementFall.GoIntoExile(c, former, refuge);
        else if (route == "underground") MovementFall.GoUnderground(c, former);
        else
        {
            former.Movement = new MovementState { Landless = false, Id = "already_organized" };
            MovementRules.SynchroniseTerritory(c, former);
        }
        Check((route == "retired" || former.Landless) && former.PublicDebt == 0 && former.PaymentArrears == 0 && former.DebtArrears == 0 &&
            former.DebtCondition == DebtCondition.Current && former.DebtMissedWeeks == 0 && former.DebtCrisisWeeks == 0 &&
            former.DebtRestructuringProgress == 0 && former.DebtSpreadAnnual == 0 && former.DebtIssuedWeekly == 0 &&
            former.DebtInterestWeekly == 0, route + " closes principal, unpaid bills, interest and workout");
        Check(loan.LoanLender < 0 && loan.LoanOutstanding == 0 && loan.LoanMissedWeeks == 0 && loan.LoanWeekly == 0 &&
            fund.Loans[0].Remaining == 0 && fund.Loans[0].WrittenOff == .1f && fund.Budget == 3 && host.Treasury == 10,
            route + " writes off without phantom repayments");
        Check(asset.LoanOutstanding == .3f && fund.Loans[1].Remaining == .1f && former.Treasury > 0,
            route + " keeps assets and unrelated borrowers intact");
        former.Gdp = .0278f;
        former.Treasury = -.04f;
        for (int i = 0; i < 53; ++i)
        {
            SovereignFinance.Prepare(c, former);
            SovereignFinance.Settle(c, former, -.0797f, .01f);
            SovereignFinance.ManageLiquidity(c, former);
        }
        Check(former.Treasury == 0 && former.PublicDebt == 0 && former.DebtArrears == 0 && former.PaymentArrears == 0 &&
            former.DebtCondition == DebtCondition.Current && SovereignFinance.Outstanding(former) == 0 &&
            SovereignFinance.AvailableCredit(c, former) == 0 && SovereignFinance.Borrow(c, former, .001f) == 0,
            route + " no renewal from negative cash, recurring deficits or AI loans");
        SovereignFinance.Settle(c, former, .02f, 0);
        Check(former.Treasury == .02f, route + " donations remain spendable");
        former.Movement = null;
        c.Fallen.Remove(former.Id);
        former.Gdp = 5f;
        SovereignFinance.Prepare(c, former);
        Check(SovereignFinance.Borrow(c, former, .001f) == .001f && former.PublicDebt == .001f,
            route + " restored state borrows on fresh terms");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("FAIL landless accounts " + description);
        Console.WriteLine("PASS landless accounts " + description);
    }
}
