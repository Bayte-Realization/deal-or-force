// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class LocalIndustryTests
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Local industry: " + message);
        Console.WriteLine("PASS " + message);
    }

    private static bool Close(float a, float b) => MathF.Abs(a - b) < .00001f;

    public static void Run()
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), 42);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "neutral world loads " + error);
        var country = world.NationByTag("PSE");
        world.ConfigureSinglePlayer(country.Id);
        var region = world.StatesOf(country).OrderByDescending(s => s.Population).First();
        var price = CheckEligibility(world, country, region);
        PreviewFirstContracts(world, country, region, price);
        Staff(world, country);
        Demolish(world, country, region, price);
        TwoRegions(world, world.NationByTag("ALB"));
        SmallPlant(world);
        WorkforceCurve();
        Ownership();
        SettleWorkshopBills();
    }

    private static ConstructionCost.SitePrice CheckEligibility(Campaign world, Nation country, ScenarioState region)
    {
        var price = ConstructionCost.Quote(world, country, region, Plant);
        Check(price.LocalContribution > 0 && price.Cost >= price.Standard * world.Defines.DemolitionRefund,
            "a small economy can share the first contract, without salvage arbitrage");
        Check(ConstructionCost.Quote(world, country, region, BuildingKind.ElectronicsPlant).LocalContribution == 0,
            "an ordinary project keeps its regional price");
        var foreign = world.StatesOf(world.NationByTag("ALB")).First();
        Check(ConstructionCost.Quote(world, country, foreign, Plant).LocalContribution == 0,
            "a site in a foreign region cannot use the national contribution");
        var share = world.Defines.FirstIndustryGdpShare;
        world.Defines.FirstIndustryGdpShare = 0f;
        Check(ConstructionCost.Of(world, country, region, Plant) == price.Standard, "scenario can switch the contribution off");
        world.Defines.FirstIndustryGdpShare = share;
        return price;
    }

    private static void PreviewFirstContracts(Campaign world, Nation country, ScenarioState region, ConstructionCost.SitePrice price)
    {
        var priceBefore = CampaignFingerprint.Of(world);
        var preview = QuickAmountRules.PlanEverywhereConstruction(world, country, new[] { region }, Plant, 3);
        Check(priceBefore == CampaignFingerprint.Of(world) && preview.TotalBuildings == 3 &&
              Close(preview.TotalCost, price.Cost + 2 * price.Standard), "first contract only, also in a three-site preview");
        var actual = BatchActionUndo.ExecuteEverywhereConstruction(world, country, new[] { region }, Plant, 3);
        var contracts = world.Construction.Where(p => p.NationId == country.Id).ToArray();
        Check(contracts.Length == 3 && contracts[0].Cost == price.Cost && contracts.Skip(1).All(p => p.Cost == price.Standard) &&
              Close(contracts.Sum(p => p.Cost), actual.TotalCost), "preview, committed batch and actual site bills agree");
        Check(BatchActionUndo.TryUndo(world, country.Id, out _) && ConstructionCost.Of(world, country, region, Plant) == price.Cost,
            "undo releases the contribution for the next order");
    }

    private static void Staff(Campaign world, Nation country)
    {
        var weeks = world.Defines.ArmyStaffExpansionWeeks;
        var cost = Attrition.StaffDivisionCost(world, country);
        Check(weeks > 0 && !Attrition.CanExpand(world, country, cost), "the opening deficit protects peacetime savings");
        country.IsHuman = false;
        Check(!Attrition.CanExpand(world, country, cost), "the same protection applies to the computer");
        country.IsHuman = true;
        world.Defines.ArmyStaffExpansionWeeks = 0;
        Check(Attrition.CanExpand(world, country, cost), "scenario can switch peacetime protection off");
        world.Defines.ArmyStaffExpansionWeeks = weeks;
        var order = new RaiseArmyCommand { IssuerId = country.Id, StateMapIndex = country.CapitalStateMapIndex };
        order.Apply(world);
        Check(order.FailureReason.Length == 0 && RecruitmentSystem.InTraining(world, country.Id).Divisions == 1,
            "manual orders remain possible and the staff counts the paid division immediately");
    }

    private static void Demolish(Campaign world, Nation country, ScenarioState region, ConstructionCost.SitePrice price)
    {
        region.Buildings[Plant] = 1;
        Check(ConstructionCost.Quote(world, country, region, Plant).LocalContribution == 0,
            "an existing plant blocks a second contribution");
        var proceeds = ConstructionCost.DemolitionProceeds(world, country, region, Plant);
        new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
        Check(world.Construction.Any(site => site.NationId == country.Id) && proceeds <= price.Cost &&
              ConstructionCost.DemolitionProceeds(world, country, region, Plant) == proceeds,
            "a second order cannot inflate the last plant's demolition quote");
        var before = country.Treasury;
        new DemolishBuildingCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
        Check(Close(country.Treasury - before, proceeds) && region.Buildings.GetValueOrDefault(Plant) == 0,
            "the demolition command pays exactly the quoted proceeds");
    }

    private static void TwoRegions(Campaign world, Nation country)
    {
        world.ConfigureSinglePlayer(country.Id);
        country.Treasury = 2f;
        var regions = world.StatesOf(country).Where(s => s.Population > 0).ToArray();
        foreach (var region in world.StatesOf(country)) region.Buildings.Remove(Plant);
        Check(regions.Length >= 2 && QuickAmountRules.PlanEverywhereConstruction(world, country,
            Array.Empty<ScenarioState>(), Plant, 1).Items.Count == 0, "an empty selection never expands to the entire country");
        var plan = QuickAmountRules.PlanEverywhereConstruction(world, country, regions, Plant, 1);
        Check(plan.Items.Count >= 2, "two different regions are eligible");
        var first = ConstructionCost.Quote(world, country, plan.Items[0].Region, Plant);
        Check(first.LocalContribution > 0 && plan.Items[0].Cost == first.Cost &&
              plan.Items.Skip(1).All(item => item.Cost == ConstructionCost.Quote(world, country, item.Region, Plant).Standard),
            "one national contribution across regions, with separate regional prices");
        BatchActionUndo.ExecuteEverywhereConstruction(world, country, regions, Plant, 1);
        Check(Close(world.Construction.Where(p => p.NationId == country.Id).Sum(p => p.Cost), plan.TotalCost),
            "a group order charges exactly the previewed total");
    }

    private readonly record struct WorkshopSite(Campaign World, Nation Owner, ScenarioState Region);

    private static void SmallPlant(Campaign world)
    {
        var country = world.NationByTag("SMR");
        world.ConfigureSinglePlayer(country.Id);
        var region = world.StatesOf(country).MaxBy(s => s.Population);
        var location = new WorkshopSite(world, country, region);
        long population = country.Population;
        var (price, jobs) = OpeningQuote(location);
        var cash = country.Treasury;
        var capacity = country.ConstructionCapacity;
        var order = new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant };
        order.Apply(world);
        var site = world.Construction.Single(x => x.NationId == country.Id);
        Check(site.Size == price.LevelSize && site.Cost == price.Cost && ConstructionCost.Of(world, country, region, Plant) == price.Standard,
            "a contract fixes its physical size and reserves local co-financing only once");

        CompleteDuringWorkforceChange(location, price, population, site);
        float units = EconomyValueAdded.EffectiveBuildingUnits(region, Plant);
        Check(!world.Construction.Contains(site) && Close(units, price.LevelSize) && Close(cash - country.Treasury, price.Cost) &&
              BuildingEraPresentation.InstalledJobs(world, country, region, Plant) == jobs,
            "payment and actual jobs follow the quote even after population changes");
        Check(Close(country.ConstructionCapacity - capacity, units * BuildingCatalog.Get(Plant).CapacityGain) &&
              ConstructionCost.WorkingSites(world, country) == (int)world.Defines.ConstructionSitesBase,
            "a small workshop adds only its own share of construction capacity");

        order.Apply(world);
        CheckWorkshopSnapshot(location, price, units);
        RemoveWorkshop(location, price, capacity);
    }

    private static (ConstructionCost.SitePrice Price, long Jobs) OpeningQuote(WorkshopSite location)
    {
        var (world, country, region) = location;
        var before = CampaignFingerprint.Of(world);
        var price = ConstructionCost.Quote(world, country, region, Plant);
        var jobs = BuildingEraPresentation.Jobs(world, country, region, Plant);
        Check(price.LevelSize is > 0f and < 1f && price.Cost <= country.Treasury && jobs > 0 && jobs <= HouseholdEconomy.Labour(region) * 200_000d + 1 &&
              CampaignFingerprint.Of(world) == before, "a local workshop fits the opening treasury and labour pool");
        world.Defines.AdaptiveBuildingScaleEnabled = false;
        Check(ConstructionCost.Quote(world, country, region, Plant).LevelSize == 1f,
            "a scenario can keep full-size projects");
        world.Defines.AdaptiveBuildingScaleEnabled = true;
        return (price, jobs);
    }

    private static void CompleteDuringWorkforceChange(WorkshopSite location, ConstructionCost.SitePrice price,
        long population, ConstructionProject site)
    {
        var (world, country, region) = location;
        world.Defines.BuildingDepreciationPerYear = 0f;
        country.Population = 1_000_000;
        float old = region.OldShare;
        region.OldShare += .15f;
        Check(ConstructionCost.Quote(world, country, region, Plant).LevelSize < price.LevelSize &&
              site.Size == price.LevelSize, "changes in the labour pool affect future orders alone");
        for (int day = 0; day < 365 && world.Construction.Contains(site); day++) ConstructionSystem.Tick(world);
        country.Population = population;
        region.OldShare = old;
    }

    private static void CheckWorkshopSnapshot(WorkshopSite location, ConstructionCost.SitePrice price, float units)
    {
        var (world, country, region) = location;
        var signed = CampaignFingerprint.ForNetwork(world);
        var second = world.Construction.Single(x => x.NationId == country.Id);
        second.CivilianLevelSize *= .5f;
        Check(CampaignFingerprint.ForNetwork(world) != signed, "a peer detects a changed contract size");
        second.CivilianLevelSize = price.LevelSize;
        float unit = region.CivilianLevelSize;
        region.CivilianLevelSize *= .5f;
        Check(CampaignFingerprint.ForNetwork(world) != signed, "a peer detects a changed installed footprint");
        region.CivilianLevelSize = unit;
        var saved = SaveSystem.ExportNetworkSnapshot(world, "");
        var restored = SaveSystem.ImportNetworkSnapshot(saved, "").Campaign;
        var built = restored?.StateByMapIndex(region.MapIndex);
        Check(built is not null && Close(EconomyValueAdded.EffectiveBuildingUnits(built, Plant), units) &&
              restored.Construction.Single(x => x.NationId == country.Id).Size == price.LevelSize,
            "installed and contracted sizes survive a save round-trip");
    }

    private static void RemoveWorkshop(WorkshopSite location, ConstructionCost.SitePrice price, float capacity)
    {
        var (world, country, region) = location;
        var refund = ConstructionCost.DemolitionProceeds(world, country, region, Plant);
        var beforeRefund = country.Treasury;
        new DemolishBuildingCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
        Check(Close(country.Treasury - beforeRefund, refund) && refund < price.Cost && Close(capacity, country.ConstructionCapacity) &&
              EconomyValueAdded.EffectiveBuildingUnits(region, Plant) == 0f,
            "demolition returns a fraction of the small bill and exactly reverses capacity");
    }

    private static void WorkforceCurve()
    {
        var world = new Campaign(5, new Defines { StartYear = 2024 });
        var buyer = world.AddNation(new Nation { Id = 1, MapIndex = 1, Tag = "TST", Name = "Test", Gdp = 1f });
        var region = new ScenarioState { Id = "test", MapIndex = 1, NationMapIndex = 1, Urbanization = .5f };
        world.States.Add(region);
        world.InvalidateStateIndex();
        float previous = 0f, jump = 0f;
        bool ordered = true;
        for (int people = 1_000; people <= 1_000_000; people += 1_000)
        {
            buyer.Population = region.Population = people;
            var quote = ConstructionCost.Quote(world, buyer, region, Plant);
            ordered &= quote.LevelSize > 0f && quote.LevelSize >= previous && quote.Cost > 0f;
            jump = Math.Max(jump, quote.LevelSize - previous);
            previous = quote.LevelSize;
        }
        Check(ordered && previous == 1f && jump < .003f, "a thousand population steps cross into a full plant without a price cliff");

        var island = new ScenarioState { Id = "small", MapIndex = 2, NationMapIndex = 1, Population = 50 };
        world.States.Add(island);
        world.InvalidateStateIndex();
        Check(ConstructionCost.Quote(world, buyer, island, Plant).LevelSize == 1f,
            "a tiny dependency cannot turn a large country's order into a free workshop");
        MixedCapacityAfterDemolition(region);
    }

    private static void MixedCapacityAfterDemolition(ScenarioState region)
    {
        region.Buildings[Plant] = 1;
        CivilianSites.Include(region, Plant, .125f);
        region.Buildings[Plant]++;
        float combined = EconomyValueAdded.EffectiveBuildingUnits(region, Plant);
        float removed = CivilianSites.Remove(region, Plant, 2);
        Check(combined == 1.125f && removed + EconomyValueAdded.EffectiveBuildingUnits(region, Plant) == combined,
            "mixed historical and new capacity survives partial demolition without creating output");
    }

    private static void Ownership()
    {
        var human = RunOrders(true);
        var computer = RunOrders(false);
        Check(human == computer, "instructions from the staff and the player have identical physical and financial outcomes");
    }

    private static (float Cost, float Payment, float Size, float Capacity, float Salvage) RunOrders(bool human)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 7);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "workshop territory fixture " + error);
        var country = world.NationByTag("SMR");
        world.ConfigureSinglePlayer(human ? country.Id : world.NationByTag("POL").Id);
        Check(country.IsHuman == human, "workshop issuer is " + (human ? "human" : "computer"));
        var region = world.StatesOf(country).Single();
        world.Defines.BuildingDepreciationPerYear = 0f;
        var price = ConstructionCost.Quote(world, country, region, Plant);
        var cash = country.Treasury;
        var capacity = country.ConstructionCapacity;
        var location = new WorkshopSite(world, country, region);
        PreviewAndUndoBatch(location, price);

        var build = new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant };
        build.Apply(world);
        build.Apply(world);
        var (recipient, openingCapacity) = CaptureUnfinishedWorkshop(world);
        var paid = cash - country.Treasury;
        var stock = EconomyValueAdded.EffectiveBuildingUnits(region, Plant);
        var gain = country.ConstructionCapacity - capacity;
        Check(region.Buildings.GetValueOrDefault(Plant) == 2 && Close(stock, price.LevelSize * 2f) &&
              Close(paid, price.Cost + price.Standard) && country.FirstWorkshopCompleted,
            "two workshops actually finish on opening cash without two grants");
        Transfer(world, region, recipient);
        Check(Close(EconomyValueAdded.EffectiveBuildingUnits(region, Plant), stock) &&
              Close(country.ConstructionCapacity, capacity) && Close(recipient.ConstructionCapacity - openingCapacity, gain),
            "conquest transfers only the existing share of construction capacity");

        var captured = new WorkshopSite(world, recipient, region);
        var refund = DemolishCapturedWorkshops(captured, price, paid, openingCapacity);
        CheckIndependentGrant(world);
        return (price.Cost, paid, stock, gain, refund);
    }

    private static void PreviewAndUndoBatch(WorkshopSite location, ConstructionCost.SitePrice price)
    {
        var (world, country, region) = location;
        var trial = QuickAmountRules.PlanEverywhereConstruction(world, country, new[] { region }, Plant, 5);
        var actual = BatchActionUndo.ExecuteEverywhereConstruction(world, country, new[] { region }, Plant, 5);
        var batch = world.Construction.Where(x => x.NationId == country.Id).ToArray();
        Check(batch.Length == 5 && actual.TotalBuildings == 5 && Close(trial.TotalCost, price.Cost + 4f * price.Standard) &&
              Close(actual.TotalCost, trial.TotalCost) && batch[0].Cost == price.Cost &&
              batch.Skip(1).All(p => p.Cost == price.Standard && p.Size == price.LevelSize),
            "five small sites share one grant and the orders match the batch preview");
        Check(BatchActionUndo.TryUndo(world, country.Id, out _) &&
              ConstructionCost.Quote(world, country, region, Plant).Cost == price.Cost,
            "undoing an unstarted workshop batch releases the grant");
    }

    private static (Nation Recipient, float Capacity) CaptureUnfinishedWorkshop(Campaign world)
    {
        var prior = world.NationByTag("AND");
        var waiting = world.StatesOf(prior).MaxBy(s => s.Population);
        new QueueConstructionCommand { IssuerId = prior.Id, StateMapIndex = waiting.MapIndex, Building = Plant }.Apply(world);
        ConstructionSystem.Tick(world);
        var spentSoFar = prior.Treasury;
        var recipient = world.NationByTag("USA");
        var openingCapacity = recipient.ConstructionCapacity;
        Transfer(world, waiting, recipient);
        for (int day = 1; day < 365; day++) ConstructionSystem.Tick(world);
        Check(!world.Construction.Any(p => p.NationId == prior.Id) && prior.Treasury == spentSoFar &&
              waiting.Buildings.GetValueOrDefault(Plant) == 0 && !prior.FirstWorkshopCompleted,
            "a captured site stops taking cash and cannot finish under a former owner's discount");
        return (recipient, openingCapacity);
    }

    private static float DemolishCapturedWorkshops(WorkshopSite captured, ConstructionCost.SitePrice price,
        float paid, float openingCapacity)
    {
        var (world, recipient, region) = captured;
        var refund = ConstructionCost.DemolitionProceeds(world, recipient, region, Plant);
        float treasury = recipient.Treasury;
        var remove = new DemolishBuildingCommand { IssuerId = recipient.Id, StateMapIndex = region.MapIndex, Building = Plant };
        remove.Apply(world);
        Check(recipient.Treasury - treasury == refund,
            "a large treasury credits exactly the small workshop refund it displayed");
        remove.Apply(world);
        Check(2f * refund <= (price.Cost + price.Standard) * world.Defines.DemolitionRefund + .000001f &&
              recipient.Treasury - treasury < paid && Close(recipient.ConstructionCapacity, openingCapacity) &&
              region.Buildings.GetValueOrDefault(Plant) == 0,
            "a richer conqueror cannot cash a workshop in above its actual founding bill");
        return refund;
    }

    private static void CheckIndependentGrant(Campaign world)
    {
        var country = world.NationByTag("GRL");
        var areas = world.StatesOf(country).OrderByDescending(s => s.Population).ToArray();
        var site = areas[0];
        var price = ConstructionCost.Quote(world, country, site, Plant);
        new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = site.MapIndex, Building = Plant }.Apply(world);
        for (int day = 0; day < 365; day++) ConstructionSystem.Tick(world);
        Check(price.LocalContribution > 0 && site.Buildings.GetValueOrDefault(Plant) == 1, "an independently funded workshop completes");
        Transfer(world, site, world.NationByTag("USA"));
        var remaining = world.StatesOf(country).First(r => r.Population > 0);
        Check(ConstructionCost.CivilianIndustry(world, country) == 0 &&
              ConstructionCost.Quote(world, country, remaining, Plant).LocalContribution == 0,
            "handing away an industrial region cannot renew the national founding grant");
    }

    private static void Transfer(Campaign world, ScenarioState region, Nation receiver)
    {
        var map = world.ProvinceMap;
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(i => map.ProvinceToState[i] == region.MapIndex).ToArray();
        StatePartition.Annex(world, provinces, receiver);
        Check(provinces.Length > 0 && region.NationMapIndex == receiver.MapIndex,
            "the province map and region changed hands together");
    }


    private static void SettleWorkshopBills()
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 7);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "workshop payment fixture " + error);
        world.ConfigureSinglePlayer(world.NationByTag("SMR").Id);
        world.Defines.BuildingDepreciationPerYear = 0f;
        world.Defines.ConstructionBudgetShare = 0f;
        var tags = new[] { "PCN", "VAT", "TUV", "SMR", "MCO", "AND", "MLT", "LUX" };
        foreach (var tag in tags) QueueOnExactCash(world, tag);
        Check(world.Construction.Count >= tags.Length, "a treasury exactly equal to a quoted bill can start the workshop");
        for (int day = 0; day < 123; day++) ConstructionSystem.Tick(world);
        var restored = ReloadBills(world);
        for (int day = 123; day < 365; day++)
        {
            ConstructionSystem.Tick(world);
            ConstructionSystem.Tick(restored);
        }
        foreach (var tag in tags) CheckSettledBill(world, restored, tag);
    }

    private static void QueueOnExactCash(Campaign world, string tag)
    {
        var country = world.NationByTag(tag);
        var region = world.StatesOf(country).MaxBy(s => s.Population);
        var price = ConstructionCost.Quote(world, country, region, Plant);
        country.Treasury = price.Cost;
        new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
    }

    private static Campaign ReloadBills(Campaign world)
    {
        var saved = SaveSystem.ExportNetworkSnapshot(world, "");
        var restored = SaveSystem.ImportNetworkSnapshot(saved, "").Campaign;
        Check(restored is not null && world.Construction.All(site => restored.Construction.Any(other =>
                  other.Id == site.Id && other.Paid == site.Paid && other.WorkshopPaymentRemainder == site.WorkshopPaymentRemainder)),
            "settlement and the remaining debit precision survive mid-construction saves");
        return restored;
    }

    private static void CheckSettledBill(Campaign world, Campaign restored, string tag)
    {
        var country = world.NationByTag(tag);
        var copy = restored.NationByTag(tag);
        var region = world.StatesOf(country).MaxBy(s => s.Population);
        Check(region.Buildings.GetValueOrDefault(Plant) == 1 && country.Treasury >= 0f &&
              country.Treasury < .0000001f && copy.Treasury == country.Treasury &&
              copy.FirstWorkshopCompleted == country.FirstWorkshopCompleted && !world.Construction.Any(p => p.NationId == country.Id),
            tag + " settles the whole bill on either side of a save without stalling on rounding");
    }
}
