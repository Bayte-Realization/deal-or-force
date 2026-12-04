using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// A portfolio handed over is run (1 December 2026). A country given whole to its staff was run
/// beside the same country under the computer for two years, and whatever moved only in the second
/// was a lever nobody held: production methods, national projects, ambitions, laws and agendas,
/// networks, the taxes while there were still reserves.
/// </summary>
static class DelegationStaffTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("staff: " + label);
        Console.WriteLine("PASS staff: " + label);
    }

    private static string Source(params string[] parts)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
    }

    public static void Run()
    {
        var computer = new Nation { Id = 1, Tag = "AI" };
        var player = new Nation { Id = 2, Tag = "PLY", IsHuman = true };
        foreach (var portfolio in Delegation.Portfolios)
            Check(Delegation.ComputerRuns(computer, portfolio), $"the computer runs {portfolio} for a country nobody plays");
        foreach (var portfolio in new[] { Delegation.Industry, Delegation.Intelligence, Delegation.Cabinet, Delegation.Command, Delegation.Navy, Delegation.Diplomacy, Delegation.Budget })
        {
            Check(!Delegation.ComputerRuns(player, portfolio), $"{portfolio} is the player's until it is handed over");
            Delegation.Set(player, portfolio, true);
            Check(Delegation.ComputerRuns(player, portfolio), $"{portfolio} handed over is run");
            Delegation.Set(player, portfolio, false);
            Check(!Delegation.ComputerRuns(player, portfolio), $"{portfolio} taken back is the player's again");
        }

        var panel = Source("Scripts", "ui", "StaffDelegationUI.cs");
        foreach (var portfolio in Delegation.Portfolios)
            Check(panel.Contains("(Delegation." + char.ToUpperInvariant(portfolio[0]) + portfolio[1..] + ",", StringComparison.Ordinal),
                $"the staff panel has a switch for {portfolio}");
        foreach (var (file, gate) in new[]
                 {
                     ("ProductionMethods.cs", "Delegation.Industry"), ("GrandProjects.cs", "Delegation.Industry"),
                     ("NationalAmbitions.cs", "Delegation.Cabinet"), ("PoliticalPolicies.cs", "Delegation.Cabinet"),
                     ("DomesticCrises.cs", "Delegation.Cabinet"), ("AddressToNation.cs", "Delegation.Cabinet"),
                     ("IntelNetworks.cs", "Delegation.Intelligence"), ("CovertOperations.cs", "Delegation.Intelligence"),
                     ("Shipbuilding.cs", "Delegation.Navy"), ("Generals.cs", "Delegation.Command"), ("SupportCore.cs", "Delegation.Command"),
                     ("WarDamage.cs", "Delegation.Construction"), ("InternationalOrganizations.cs", "Delegation.Diplomacy")
                 })
            Check(Source("Scripts", "Simulation", file).Contains("Delegation.ComputerRuns(", StringComparison.Ordinal) &&
                  Source("Scripts", "Simulation", file).Contains(gate, StringComparison.Ordinal),
                $"{file} asks who runs {gate["Delegation.".Length..].ToLowerInvariant()} instead of skipping every player");

        var plain = new PendingCampaignEvent { Options = new[] { new CampaignEventOption { Title = "Yes" }, new CampaignEventOption { Title = "No" } } };
        Check(EventSystem.IsCabinetBusiness(plain), "an ordinary event is the cabinet's business");
        foreach (var (option, what) in new[]
                 {
                     (new CampaignEventOption { DeclareWarOn = 7 }, "a war"), (new CampaignEventOption { DeclareWarOnTag = "RUS" }, "a war named by tag"),
                     (new CampaignEventOption { SeparatePeaceWarId = 3 }, "a peace"), (new CampaignEventOption { SecessionTargetId = 3 }, "a region leaving"),
                     (new CampaignEventOption { UnionFormableId = "union" }, "a union"), (new CampaignEventOption { RenouncesClaimOn = 4 }, "a claim given up")
                 })
            Check(!EventSystem.IsCabinetBusiness(new PendingCampaignEvent { Options = new[] { new CampaignEventOption(), option } }),
                $"{what} stays on the player's desk");

        var c = Campaign.CreateBootstrap(20261201);
        var n = c.NationByTag("DEU");
        c.ConfigureSinglePlayer(n.Id);
        n.Delegated.Clear();
        // Every tax a government sets: the treasury may raise the payroll levy before the tax on firms.
        float Burden() => BudgetCore.FiscalLines.Where(l => l.Side == BudgetSide.Revenue).Sum(l => BudgetCore.RateOf(n, l));
        var fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        Check(fiscal.WeeklyBalance < 0f, "the fixture starts with a deficit");
        // Two years of reserves: far from short, and not enough to carry the deficit for ever.
        n.Treasury = MathF.Max(fiscal.Reserve * 1.5f, -fiscal.WeeklyBalance * 110f);
        n.Stability = 0.8f;
        var before = Burden();
        Delegation.Tick(c, n);
        Check(MathF.Abs(Burden() - before) < 0.0001f, "a treasury nobody handed over keeps its rates");
        Delegation.Set(n, Delegation.Budget, true);
        Delegation.Set(n, Delegation.Construction, false);
        Delegation.Tick(c, n);
        Check(Burden() > before + 0.0001f, "a delegated treasury closes a lasting deficit while there are still reserves");
        n.Stability = 0.3f;
        var unsettled = Burden();
        Delegation.Tick(c, n);
        Check(Burden() <= unsettled + 0.0001f, "and does not raise taxes on an unsettled country that can still pay its way");

        KeyRate(c, n);
        Treasury(c, n);
        Industry(c, n);
    }

    /// <summary>The key rate is the bank's: not a spending slider, and not set through the budget while the bank is independent.</summary>
    private static void KeyRate(Campaign c, Nation n)
    {
        var line = BudgetCore.Find(InflationCore.PolicyLineId);
        Check(BudgetCore.PlayerLines.Contains(line) && !BudgetCore.FiscalLines.Contains(line),
            "the key rate is a line a government sets, but not among the taxes and the spending");
        n.GovernmentSetsKeyRate = false;
        var rate = BudgetCore.RateOf(n, line);
        c.SetPolicyRate(n.Id, line.Id, rate + 0.3f);
        Check(MathF.Abs(BudgetCore.RateOf(n, line) - rate) < 0.00001f, "the budget cannot move the rate of an independent bank");
        n.GovernmentSetsKeyRate = true;
        c.SetPolicyRate(n.Id, line.Id, rate + 0.3f);
        Check(MathF.Abs(BudgetCore.RateOf(n, line) - (rate + 0.3f)) < 0.00001f, "a government that took the bank can");
        BudgetCore.SetRate(n, line, rate);
        n.GovernmentSetsKeyRate = false;
    }

    /// <summary>The delegated treasury runs every line (4 December 2026: it used to move almost none).</summary>
    private static void Treasury(Campaign c, Nation n)
    {
        var d = c.Defines;
        var keyRate = BudgetCore.Find(InflationCore.PolicyLineId);
        Delegation.Set(n, Delegation.Budget, true);
        Delegation.Set(n, Delegation.Construction, false);
        n.Stability = 0.8f;

        // Rich, at peace, taxing far more than it spends: it spends towards its norms and gives the rest back.
        foreach (var id in new[] { "health_care", "infrastructure", "research" }) BudgetCore.SetRate(n, BudgetCore.Find(id), 0f);
        BudgetCore.SetRate(n, BudgetCore.Find("corporate_tax"), 0.30f);
        BudgetCore.SetRate(n, BudgetCore.Find("payroll_levy"), 0.20f);
        n.MilitarySpending = 0.20f;
        n.Treasury = n.Gdp * 0.6f;
        var keyBefore = BudgetCore.RateOf(n, keyRate);
        var rates = BudgetCore.FiscalLines.ToDictionary(l => l.Id, l => BudgetCore.RateOf(n, l));
        Delegation.Tick(c, n);
        Check(n.TreasuryMonthDay == c.ElapsedDays && n.TreasuryMoves.Count > 0, "a delegated treasury writes down the lines it moved");
        Check(n.TreasuryAim == "spend_down", "and says it is spending down reserves past comfort");
        Check(new[] { "health_care", "infrastructure", "research" }.Any(id => BudgetCore.RateOf(n, BudgetCore.Find(id)) > 0.0001f),
            "it spends on health, roads or research, which the computer's own month never did");
        Check(BudgetCore.RateOf(n, BudgetCore.Find("corporate_tax")) < 0.30f - 0.0001f || BudgetCore.RateOf(n, BudgetCore.Find("payroll_levy")) < 0.20f - 0.0001f,
            "and gives a surplus back through the most damaging tax first");
        Check(n.MilitarySpending < 0.20f - 0.0001f, "an army budget past what peace needs comes down");
        Check(MathF.Abs(BudgetCore.RateOf(n, keyRate) - keyBefore) < 0.00001f, "the treasury never touches the key rate");
        var limit = d.StaffRateStep * d.StaffMovesPerLine + 0.0001f;
        Check(BudgetCore.FiscalLines.Where(l => l.Id != "armed_forces").All(l => MathF.Abs(BudgetCore.RateOf(n, l) - rates[l.Id]) <= limit),
            "no line moves more than its monthly allowance");

        // Short of money: taxes up, cheapest first, and a note saying why.
        foreach (var id in new[] { "corporate_tax", "payroll_levy", "value_added_tax" }) BudgetCore.SetRate(n, BudgetCore.Find(id), 0f);
        n.TaxRate = 0.10f;
        n.Treasury = 0f;
        var vat = BudgetCore.RateOf(n, BudgetCore.Find("value_added_tax"));
        Delegation.Tick(c, n);
        Check(n.TreasuryAim is "short" or "rebuild", "an empty treasury aims for a surplus");
        Check(BudgetCore.RateOf(n, BudgetCore.Find("value_added_tax")) > vat + 0.0001f,
            "and raises the consumption tax, the one that costs growth least, first");

        // Handed over is answered at once, not up to a month later.
        Delegation.Set(n, Delegation.Budget, false);
        n.TreasuryMonthDay = -1;
        new SetDelegationCommand { IssuerId = n.Id, Portfolio = Delegation.Budget, Delegated = true }.Apply(c);
        Check(n.TreasuryMonthDay == c.ElapsedDays, "a treasury handed over runs its first month the moment it is handed over");
        Delegation.Set(n, Delegation.Budget, false);
    }

    /// <summary>The delegated industry ministry runs the production screen: conversion and at most one line a pool.</summary>
    private static void Industry(Campaign c, Nation n)
    {
        Delegation.Set(n, Delegation.Industry, true);
        var civilian = ProductionProgramme.Lineable.Where(g => ProductionProgramme.PoolOf(g) == ProductionPool.Civilian).ToArray();
        var military = ProductionProgramme.Lineable.Where(g => ProductionProgramme.PoolOf(g) == ProductionPool.Military).ToArray();
        Check(civilian.Length >= 3, "the civilian pool has goods to choose between");
        void Quote(Commodity good, float made, float wanted, float supplied) =>
            n.Market[good] = new MarketQuote { Commodity = good, Production = made, Demand = wanted, Satisfaction = supplied, Price = 1f };
        foreach (var good in military) Quote(good, 10f, 10f, 1f);
        foreach (var good in civilian) Quote(good, 100f, 20f, 1f);
        var shortGood = civilian[1];
        Quote(shortGood, 50f, 100f, 0.6f);
        n.ProductionLines.Clear();
        var start = ProductionProgramme.Allocate(c, n);
        Check(start.RawCivilian > 0, "the fixture country has civilian industry");
        n.ConvertedCivilianUnits = start.RawCivilian / 2;

        AiStatecraft.RunTheIndustry(c, n);
        var after = ProductionProgramme.Allocate(c, n);
        var lines = n.ProductionLines.Where(l => ProductionProgramme.PoolOf(l.Good) == ProductionPool.Civilian).ToArray();
        Check(lines.Length == 1 && lines[0].Good == shortGood, "the ministry puts the one civilian good the country is short of first");
        Check(lines[0].Units >= 1 && lines[0].Units <= (int)MathF.Floor(after.Capacity(ProductionPool.Civilian) * 0.6f),
            "with the units the other goods can spare and never more than three fifths of the pool");
        Check(n.IndustryCivilianNote == "line" && n.IndustryMilitaryNote == "no_shortage", "and writes down what it found in each pool");
        Check(after.Converted < start.RawCivilian / 2, "at peace it turns converted arms plants back towards civilian work");

        // A second good short at full strength: any line would lower it, so there is none. (Short
        // only under the ministry's own line, it is read at full strength and may still have room.)
        Quote(civilian[2], 50f, 100f, 0.6f);
        n.ProductionLines.Clear();
        AiStatecraft.RunTheIndustry(c, n);
        Check(n.ProductionLines.All(l => ProductionProgramme.PoolOf(l.Good) != ProductionPool.Civilian) && n.IndustryCivilianNote == "no_room",
            "when two goods of a pool are short it opens no line, because a line would cut the other");

        // Nothing short: no line, every free unit works for every good.
        foreach (var good in civilian) Quote(good, 100f, 20f, 1f);
        AiStatecraft.RunTheIndustry(c, n);
        Check(n.ProductionLines.Count == 0 && n.IndustryCivilianNote == "no_shortage", "with nothing short it leaves every unit free");
        Delegation.Set(n, Delegation.Industry, false);
    }
}
