using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class OpeningReceiptsTests
{
    private static readonly string[] Lines =
        { "corporate_tax", "value_added_tax", "payroll_levy", "resource_royalties", "state_enterprise" };

    [TestSuite("--opening-receipts-only", IncludeInDefaultRun = false,
        Description = "Historical treasuries collect authored rates, retain player changes and accept overrides")]
    public static void Run()
    {
        try
        {
            foreach (var date in new[] { "1619", "1854" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(date), 42);
                CheckAccounts(world);
                var player = world.NationByTag(date == "1619" ? "SCO" : "PRU");
                CheckSupply(world, player);
                CheckPlayerRate(world, player);
                CheckRelief(world, world.NationByTag("RUS"));
            }
            Console.WriteLine("PASS opening revenue, accounts and changes");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ScenarioContent.Clear();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
        }
    }

    private static void Require(bool actual, string label)
    {
        if (!actual) throw new InvalidDataException(label);
    }

    private static void CheckAccounts(Campaign c)
    {
        var seen = new HashSet<string>();
        var styles = new HashSet<string>();
        foreach (var document in ScenarioHistory.Documents("countries"))
        {
            using (document)
                foreach (var row in document.RootElement.EnumerateObject())
                {
                    if (!row.Value.TryGetProperty("policy_rates", out var rates)) continue;
                    var nation = c.NationByTag(row.Name) ?? throw new InvalidDataException(row.Name);
                    ValidateAccount(nation, rates);
                    seen.Add(row.Name);
                    styles.Add(string.Join(",", Lines.Select(id => rates.GetProperty(id).GetSingle())));
                }
        }
        var expected = c.Date.Year == 1619 ? 309 : 230;
        Require(seen.Count == expected, "Missing treasuries");
        Require(styles.Count == (c.Date.Year == 1619 ? 5 : 6), "Unexpected number of profiles");
        Console.WriteLine($"REVENUE {c.Date.Year} countries={seen.Count} profiles={styles.Count}");
    }

    private static void ValidateAccount(Nation nation, JsonElement rates)
    {
        foreach (var id in Lines)
        {
            var line = BudgetCore.Find(id);
            var value = rates.GetProperty(id).GetSingle();
            Require(value > 0f && value <= line.Maximum, "Rate outside bounds " + id);
            Require(BudgetCore.RateOf(nation, line) == value, nation.Tag + " ignored " + id);
        }
    }

    private static void CheckRelief(Campaign c, Nation n)
    {
        var d = c.Defines;
        var rates = Lines.Select(id => n.PolicyRates[id]).ToArray();
        n.TaxRate = d.AiMaximumTaxRate;
        n.Treasury = n.Gdp * .1f;
        n.PublicDebt = n.DebtArrears = n.PaymentArrears = n.DebtIssuedWeekly = 0f;
        n.DebtCondition = DebtCondition.Current;
        n.WeeklyTradeBalance = n.WeeklyTariffIncome = 0f;
        var assessment = AiFiscalPolicy.Assess(c, n, d.AiTreasuryFloor);
        AiStatecraft.ReviewHistoricalTaxes(c, n, assessment, false, false, false);
        var after = BudgetCore.Evaluate(n, n.Gdp / 52f, false);
        Require(n.TaxRate == d.AiMaximumTaxRate - d.AiTaxStep, "Funded relief was blocked");
        Require(after.Balance > Math.Max(.005f * (n.Gdp / 52f), after.Expenses * .08f),
            "Relief consumed the operating margin");
        Require(rates.SequenceEqual(Lines.Select(id => n.PolicyRates[id])), "Other receipts changed");
    }

    private static void CheckSupply(Campaign c, Nation n)
    {
        if (!ScenarioWorldCheck.AttachMap(c, out string error)) throw new InvalidDataException(error);
        c.ConfigureSinglePlayer(n.Id);
        var plan = BudgetReading.Of(n, n.Gdp / 52f, false);
        var offer = FleetQuote.For(c, n, new CommissionNewFleetCommand
            { IssuerId = n.Id, ProvinceId = -1, Hulls = 5, Mode = MobilisationMode.Standard });
        Require(plan.PlannedBalance > 0f, n.Tag + " unfunded starting budget");
        Require(offer.Refusal(n).Length == 0, n.Tag + " rejected the squadron");
        Require(offer.Total <= n.Treasury, n.Tag + " cannot cover the full bill");
        Console.WriteLine(FormattableString.Invariant(
            $"REVENUE {n.Tag} week={plan.PlannedBalance:R} treasury={n.Treasury:R} five={offer.Total:R}"));
    }

    private static void CheckPlayerRate(Campaign c, Nation n)
    {
        var tax = BudgetCore.Find("corporate_tax");
        var receipts = BudgetCore.Find("state_enterprise");
        var current = BudgetCore.RateOf(n, receipts);
        var change = new Dictionary<string, object> { [n.Tag] = new { policy_rates = new { corporate_tax = .03f } } };
        var errors = new List<string>();
        HistoryDataLoader.ApplyCountries(c, JsonSerializer.Serialize(change), errors);
        Require(errors.Count == 0, "Invalid overlay");
        Require(BudgetCore.RateOf(n, tax) == .03f, "Ignored override");
        Require(BudgetCore.RateOf(n, receipts) == current, "Overlay changed untouched receipts");
        new SetPolicyRateCommand { IssuerId = n.Id, LineId = tax.Id, Value = .02f }.Apply(c);
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        if (!saved.Success || BudgetCore.RateOf(saved.Campaign.NationByTag(n.Tag), tax) != .02f)
            throw new InvalidDataException(n.Tag + " lost a voted rate on load");
    }
}
