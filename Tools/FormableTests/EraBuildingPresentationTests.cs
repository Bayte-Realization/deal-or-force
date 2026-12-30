using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static partial class EraBuildingPresentationTests
{
    private const BuildingKind Works = BuildingKind.CivilianIndustry;

    [TestSuite("--era-buildings-only", Order = 3268, IncludeInDefaultRun = false,
        Description = "Regional labour, historical marginal production, market opening and demolition.")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
                Opening(year);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    private static void Opening(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        var n = c.NationByTag(year == "1619" ? "PRT" : "FRA");
        c.SetPlayer(n.Id);
        CheckInitialMarket(c, n, year);
        var region = c.StatesOf(n).Where(s => s.Population > 0 && !LakeRegions.IsWaterState(s))
            .OrderByDescending(s => s.MapIndex == n.CapitalStateMapIndex).First();
        var original = BuildingCatalog.Get(Works);
        var expected = year switch
        {
            "1619" => "works.hand.CivilianIndustry.name",
            "1854" => "works.steam.CivilianIndustry.name",
            _ => original.Name
        };
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var def = BuildingEraPresentation.Definition(c, Works);
        Check(def.Name == expected && def.Jobs == original.Jobs && def.Cost == original.Cost &&
              BuildingEraPresentation.Transition(c, Works) == "", year + " opening identity " + def.Name);

        var makes = new List<(Commodity Good, float Amount)>();
        var uses = new List<(Commodity Good, float Amount)>();
        var needs = new List<Commodity>();
        var factor = MarketSystem.RegionOutputFactor(c, n, region);
        var raw = ProductionChains.Marginal(n, region, Works, factor, makes, uses, needs);
        var gross = BuildingEraPresentation.Marginal(c, n, region, Works, factor, makes, uses, needs);
        if (year is "1619" or "1854")
        {
            var goods = makes.Concat(uses).Select(e => e.Good).Concat(needs).ToHashSet();
            Check(!goods.Contains(Commodity.Electronics) && !goods.Contains(Commodity.NaturalGas)
                && !goods.Contains(Commodity.RareEarths), year + " unopened goods excluded");
            Check(makes.Count > 0 && gross >= 0f && gross <= raw + 0.00001f, year + " current basket");
        }
        else Check(gross == raw && def == original, year + " original basket and definitions");

        // Cost is calculated after the era's substitutions, before the UI's
        // quantity threshold. The original public preview keeps the same rows.
        ProductionChains.Marginal(n, region, Works, factor, makes, uses, needs,
            unfiltered: true, secondary: ProductionChains.Secondary(c));
        if (c.HistoricalEra is { Continuous: true } era)
            HistoricalMarkets.Project(era, n, 0f, makes, uses, needs, unfiltered: true);
        float expectedBill = 0f;
        foreach (var (good, amount) in uses)
            if (amount > 0f && n.Market.TryGetValue(good, out var quote))
                expectedBill += amount * MathF.Max(0f, quote.Price);
        var card = BuildingEraPresentation.Marginal(c, n, region, Works, factor, makes, uses, needs, out var bill);
        Check(card == gross && bill == expectedBill && uses.All(x => x.Amount > 0.005f),
            year + " prices the full current basket before filtering");
        if (year == "2024")
        {
            Check(CommodityCatalog.TryParse("Diamonds", out var diamonds), "diamond feed is defined");
            var buyer = new Nation();
            buyer.Market[diamonds] = new MarketQuote { Commodity = diamonds, Price = 10000f };
            var mine = new ScenarioState { Population = 1_000_000 };
            BuildingEraPresentation.Marginal(c, buyer, mine, BuildingKind.ExtractionIndustry, 1f,
                makes, uses, needs, out var mineBill);
            var charged = ProductionChains.MarginalIntermediateBurn(buyer, mine, BuildingKind.ExtractionIndustry,
                1f, ProductionChains.Secondary(c));
            Check(charged > 0f && MathF.Abs(mineBill - charged) < 0.00001f && uses.Count == 0,
                "an order too small to list still costs its full price");
        }

        var roi = ConstructionRoiEstimate.Evaluate(c, n, region, Works);
        var jobs = BuildingEraPresentation.Jobs(c, n, region, Works);
        Check(roi.JobsCreatedPeople == jobs && jobs > 0, year + " same regional labour " + jobs);
        Check(roi.ConstructionCost == ConstructionCost.Of(c, n, region, Works), year + " regional price");
        if (year == "1986")
        {
            var india = c.NationByTag("IND");
            var district = c.StatesOf(india).First(s => s.Id == "in_mh");
            var next = BuildingEraPresentation.PreviewJobs(c, india, district, Works);
            Check(next.Installed == BuildingEraPresentation.InstalledJobs(c, india, district, Works) &&
                  next.Installed > next.Added && next.Added == ConstructionRoiEstimate.Evaluate(c, india, district, Works).JobsCreatedPeople,
                $"Maharashtra {district.Buildings[Works]} levels, {next.Installed} jobs total, one level adds {next.Added}");
        }
        if (year == "2024") WorkshopStaff(c);
        Check(CampaignFingerprint.Of(c) == before && c.Random.State == random, year + " read only");
        if (year != "1619") return;

        Check(jobs != (long)MathF.Round(original.Jobs * 1_000_000f), "Lisbon uses adaptive staffing");
        try
        {
            Check(BuildingCatalog.Override(Works, "mod.weavers", null, null, null, "mod.weavers.description"),
                "mod override");
            Check(BuildingEraPresentation.Definition(c, Works) == BuildingCatalog.Get(Works), "preserve mod text");
        }
        finally { BuildingCatalog.Override(Works, original.Name, null, null, null, original.Description); }

        n.Treasury = 5f;
        var projects = c.Construction.Count;
        new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = region.MapIndex, Building = Works }.Apply(c);
        Check(c.Construction.Count == projects + 1 && c.Construction.Last().Cost == roi.ConstructionCost,
            "actual contract uses previewed price");
        var count = (int)MathF.Ceiling(EconomyValueAdded.RegionBuildingSoftCap(region, Works)) + 2;
        region.Buildings[Works] = count;
        var refund = ConstructionCost.DemolitionProceeds(c, n, region, Works);
        var treasury = n.Treasury;
        new DemolishBuildingCommand { IssuerId = n.Id, StateMapIndex = region.MapIndex, Building = Works }.Apply(c);
        Check(region.Buildings[Works] == count - 1 && refund > 0f && n.Treasury == treasury + refund,
            "demolition above regional soft cap");
        Transition(c, n);
    }

    private static void Transition(Campaign c, Nation n)
    {
        foreach (var day in new[] { 0, 546, 1092 })
        {
            c.RestoreRuntimeState(c.Date, day, true, c.Random.State, n.Id, null, 0, 1, 0, true,
                null, null, null, null);
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(6, 0, day, 0, 0));
            MineralOpening(c.HistoricalEra, "Cobalt", .05f);
            MineralOpening(c.HistoricalEra, "Silica", 0f);
            var modern = Commodity.Electronics;
            var earlier = Commodity.ConsumerGoods;
            var test = new Nation();
            test.Market[modern] = new MarketQuote { Commodity = modern, Production = 20f, Demand = 8f, Price = 1f };
            test.Market[earlier] = new MarketQuote { Commodity = earlier, Demand = 2f, Price = 1f };
            var makes = new List<(Commodity Good, float Amount)> { (modern, 20f) };
            var uses = new List<(Commodity Good, float Amount)> { (earlier, 2f), (modern, 8f) };
            var needs = new List<Commodity> { modern };
            var gross = HistoricalMarkets.Project(c.HistoricalEra, test, 20f, makes, uses, needs);
            HistoricalMarkets.Apply(c.HistoricalEra, new[] { test }, 0, 1, CommodityCatalog.Snapshot);
            Check(gross == test.Market[modern].Production && gross == 20f * day / 1092f &&
                !makes.Any(e => e.Good == earlier) && needs.Count == 0 &&
                uses.Single(e => e.Good == earlier).Amount == test.Market[earlier].Demand &&
                uses.Where(e => e.Good == modern).Sum(e => e.Amount) == test.Market[modern].Demand,
                "same as market on transition day " + day);
            Check((BuildingEraPresentation.Transition(c, Works).Length > 0) == (day < 1092),
                "transition label day " + day);
        }
    }

    private static void WorkshopStaff(Campaign c)
    {
        var owner = c.NationByTag("SMR");
        var state = c.StatesOf(owner).MaxBy(s => s.Population);
        foreach (var kind in new[] { Works, BuildingKind.Hospital })
        {
            var next = BuildingEraPresentation.PreviewJobs(c, owner, state, kind);
            var staff = MarketSystem.StaffRegion(c, state, kind, owner);
            var coverage = kind == Works ? staff.PlantCoverage : staff.ServiceCoverage;
            Check(next.Added == BuildingEraPresentation.Jobs(c, owner, state, kind) &&
                  next.Filled == (long)Math.Round(next.Added * (double)coverage) &&
                  next.Unemployed == (long)MathF.Round((staff.Labour - staff.Employed) * 1_000_000f),
                $"San Marino {kind} +{next.Added}, about {next.Filled} filled, {next.Unemployed} unemployed");
            if (kind == Works)
                Check(ConstructionCost.Quote(c, owner, state, kind).LevelSize is > 0f and < 1f &&
                      next.Filled < next.Added && string.IsNullOrEmpty(ConstructionAdmission.Refusal(c, owner, state, kind)),
                    "a small workshop remains selectable when short of staff");
        }
        var unknown = BuildingEraPresentation.PreviewJobs(c, owner, new ScenarioState(), Works);
        Check(unknown.Filled is null && unknown.Unemployed is null, "no local workforce estimate without households");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Era buildings " + label);
        Console.WriteLine("PASS era buildings " + label);
    }
}
