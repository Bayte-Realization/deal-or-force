// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.IO;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class EarlyHealthResponsesTests
{
    private const HealthResponseAction Care = HealthResponseAction.MassVaccinationAndMedicalDrive;
    private const string Modern = "health_disaster.health_action.mass_vaccination";
    private const string Early = "health_disaster.historical.care";

    [TestSuite("--early-health-only", IncludeInDefaultRun = false,
        Description = "Historical health relief, treasury limits, professional care and modern continuity")]
    public static void Run()
    {
        try
        {
            foreach (var id in new[] { "1619", "1854", "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(id), 42);
                var nation = world.Player ?? throw new Exception(id);
                Fixture(nation);
                if (id is "1619" or "1854") Historical(world, nation);
                else Legacy(world, nation);
                Console.WriteLine("PASS health " + id);
            }
            TranslationKeys();
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Fixture(Nation n)
    {
        n.ActiveHealthCrises = new List<HealthCrisisInstance>
        {
            new() { Id = 1, NationId = n.Id, Severity = 50f }
        };
        n.Market[Commodity.Pharmaceuticals] = new MarketQuote { Commodity = Commodity.Pharmaceuticals };
        n.Gdp = .04f;
        n.PoliticalPoints = 100f;
        n.Treasury = .0002f;
    }

    private static void Historical(Campaign c, Nation n)
    {
        Check(Key(c, n) == Early, "early label");
        Equal(Price(c, n, HealthResponseAction.TargetedQuarantine), .04f * .0008f);
        Equal(Price(c, n, HealthResponseAction.EmergencyHealthSubsidies), .04f * .0018f);
        Equal(Price(c, n, HealthResponseAction.InternationalMedicalCooperation), .04f * .0006f);
        var full = Price(c, n, Care);
        Equal(full, .04f * .003f);
        Equal(new HealthResponsePolicy(c, n).TreasuryShare(full), full / n.Treasury);
        n.Gdp = .00001f;
        Equal(Price(c, n, Care), .000001f);
        n.Gdp = .04f;
        DiseasesAndDisasters.DisasterActionCost(c, n, -1, DisasterReliefAction.InfrastructureReconstruction, out var cash, out _);
        Equal(cash, .25f);
        n.ActiveHealthCrises[0].Severity = 100f;
        Equal(Price(c, n, Care), full * 1.25f);
        n.ActiveHealthCrises[0].Severity = 50f;
        Discount(c, n, full);
        Mod(c, n);
        Payment(c, n, full);
        Transition(c, n);
    }

    private static void Discount(Campaign c, Nation n, float full)
    {
        var quote = n.Market[Commodity.Pharmaceuticals];
        quote.Satisfaction = .85f;
        quote.Demand = 1f;
        Equal(Price(c, n, Care), c.ScenarioId == "1854" ? full * .75f : full);
        quote.Satisfaction = .849f;
        Equal(Price(c, n, Care), full);
        quote.Satisfaction = 1f;
        quote.Demand = 0f;
        Equal(Price(c, n, Care), full);
    }

    private static void Mod(Campaign c, Nation n)
    {
        string original = c.ScenarioId;
        c.ScenarioId = "another_history";
        Legacy(c, n);
        c.ScenarioId = original;
        c.ScenarioMeta.TotalConversion = true;
        Legacy(c, n);
        c.ScenarioMeta.TotalConversion = false;
    }

    private static void Legacy(Campaign c, Nation n)
    {
        Check(Key(c, n) == Modern, "modern label");
        Equal(Price(c, n, Care), .25f);
        var policy = new HealthResponsePolicy(c, n);
        Check(!policy.ShortOfFunds(n.Treasury + .0004f), "legacy tolerance");
        Equal(Price(c, n, HealthResponseAction.TargetedQuarantine), .05f);
        Equal(Price(c, n, HealthResponseAction.EmergencyHealthSubsidies), .12f);
        Equal(Price(c, n, HealthResponseAction.InternationalMedicalCooperation), .04f);
        n.Gdp = 1000f;
        Equal(Price(c, n, Care), 1000f * .003f * .75f);
        n.Gdp = .04f;
        DiseasesAndDisasters.DisasterActionCost(c, n, -1, DisasterReliefAction.InfrastructureReconstruction, out var cash, out _);
        Equal(cash, .25f);
    }

    private static void Payment(Campaign c, Nation n, float full)
    {
        n.Treasury = full - .000001f;
        Check(!DiseasesAndDisasters.CanRespondHealth(c, n, 1, Care, out var why) && why.Length > 0, "cash guard");
        Check(why.Contains(Fmt.ContractMoney(full), StringComparison.Ordinal), "price in refusal");
        Check(!DiseasesAndDisasters.RespondHealth(c, n, 1, Care), "unfunded order");
        Equal(n.Treasury, full - .000001f);
        n.Treasury = full;
        n.PoliticalPoints = 9f;
        Check(!DiseasesAndDisasters.CanRespondHealth(c, n, 1, Care, out _), "political cost");
        n.PoliticalPoints = 10f;
        var command = new HealthResponseCommand { IssuerId = n.Id, CrisisId = 1, Action = Care };
        c.Commands.Enqueue(command);
        c.Commands.ApplyAll(c);
        Check(command.Changed, "funded command");
        Equal(n.Treasury, 0f);
        Equal(n.PoliticalPoints, 0f);
        var active = n.ActiveHealthCrises[0];
        Equal(active.TotalCostBillions, full);
        Check(active.ResponseCooldownUntilDay > c.ElapsedDays, "cooldown");
        var brief = DiseasesAndDisasters.DescribeHealthCrisis(c, n, active);
        Check(brief.ActiveResponseLabel == Loc.Get(Early), "active label");
    }

    private static void Transition(Campaign c, Nation n)
    {
        var current = Price(c, n, Care);
        n.Technologies.Add("smallpox_vaccination");
        Check(Key(c, n) == Early, "earlier research keeps general care");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 0, 0, 0, 0));
        Check(Key(c, n) == Early, "prior stage");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(6, 0, 0, 0, 0));
        Check(Key(c, n) == Early, "country has no modern programme");
        n.Technologies.Add("vaccine_eradication_drives");
        Check(Key(c, n) == Modern, "stage and research");
        Equal(Price(c, n, Care), current);
    }

    private static void TranslationKeys()
    {
        var root = Path.Combine(GameDataLoader.DataFolder(), "localization");
        foreach (var language in new[] { "english", "russian", "french", "spanish", "portuguese", "italian",
            "german", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
        {
            var path = Path.Combine(root, language, "99_wave6_diseases_disasters.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path), GameDataLoader.ForgivingJson);
            foreach (var id in new[] { "care", "family_relief", "quarantine", "foreign_doctors" })
                Check(!string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("health_disaster.historical." + id).GetString()), language);
        }
    }

    private static string Key(Campaign c, Nation n) => DiseasesAndDisasters.ActionLocalizationKey(c, n, Care);

    private static float Price(Campaign c, Nation n, HealthResponseAction action)
    {
        DiseasesAndDisasters.HealthActionCost(c, n, 1, action, out var price, out _);
        return price;
    }

    private static void Equal(float actual, float expected) =>
        Check(float.IsFinite(actual) && Math.Abs(actual - expected) < 1e-10f, $"price {actual:R} expected {expected:R}");

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Health response " + label);
    }
}
