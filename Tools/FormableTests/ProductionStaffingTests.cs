using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class ProductionStaffingTests
{
    [TestSuite("--production-staffing-only", Order = 2926, IncludeInDefaultRun = true,
        Description = "Household employment, public services and plant utilization share one workforce.")]
    public static void Run()
    {
        var c = Campaign.CreateBootstrap(1130310635);
        var usa = c.NationByTag("USA")!;
        PreviewIndustrialShifts(c, usa);
        StaffingSwitch(c);
        OpeningStaffing(c);
        HouseholdServices(c, usa);
        MarketStaffing(c, usa);
        StaffingSaves(c);
        OpeningMethodChanges();
        OpeningConstruction();
        LegacyEmployment();
        if (Environment.GetEnvironmentVariable("DOF_PRODUCTION_STAFFING_SAVE") is { Length: > 0 } path)
            AuditStaffing(Path.GetFullPath(path));
    }

    private static void PreviewIndustrialShifts(Campaign c, Nation usa)
    {
        var plant = BuildingKind.ElectronicsPlant;
        var district = new ScenarioState { Name = "Industrial district", Population = 650_000,
            NationMapIndex = usa.MapIndex, Urbanization = .72f, NonBuildingJobs = .19f };
        var firstCrew = BuildingEraPresentation.Jobs(c, usa, district, plant);
        Check(firstCrew is > 20_000 and < 40_000 &&
            BuildingEraPresentation.Jobs(c, usa, district, BuildingKind.CivilianIndustry) is > 50_000 and < 100_000,
            "one modern plant hires tens of thousands rather than a city");
        district.Buildings[plant] = 50;
        var nextCrew = BuildingEraPresentation.Jobs(c, usa, district, plant);
        var existingDemand = MarketSystem.RegionalJobDemand(c, usa, district);
        district.Buildings[plant]++;
        float revised = MarketSystem.RegionalJobDemand(c, usa, district);
        Check(nextCrew > 0 && nextCrew < firstCrew &&
            MathF.Abs((revised - existingDemand) * 1_000_000f - nextCrew) < 1f &&
            Math.Abs(BuildingEraPresentation.InstalledJobs(c, usa, district, plant) - revised * 1_000_000f) <= 1f,
            "a saturated district previews only its additional shifts and reports the total after building");
    }

    private static void StaffingSwitch(Campaign c)
    {
        Check(c.HouseholdStaffingEnabled, "new campaigns use the household model from the opening market");
        var openingStamp = CampaignFingerprint.Of(c);
        c.HouseholdStaffingEnabled = false;
        Check(CampaignFingerprint.Of(c) != openingStamp, "the two models have distinct fingerprints");
        c.HouseholdStaffingEnabled = true;
        Check(CampaignFingerprint.Of(c) == openingStamp, "switching back restores the original fingerprint");
    }

    private static void OpeningStaffing(Campaign c)
    {
        // A tiny starting economy has only a few thousand shifts for catalogue levels
        // normally expressed in thousands. Calibrate prices with real staffing.
        var small = c.NationByTag("GIB")!;
        var home = c.StatesOf(small);
        var opening = small.EmployedShare;
        Check(home.Length > 0 && opening > 0f && opening < .25f && small.OutputScale > 0f &&
            Near(EconomySystem.AnnualisedOutput(c, small), small.Gdp),
            "Gibraltar starts with authored GDP and a physically staffed plant");
        var startup = home.Select(s => MarketSystem.StaffRegion(c, s)).ToArray();
        for (int i = 0; i < home.Length; i++)
            home[i].NonBuildingJobs = startup[i].OutsideJobs;
        MarketSystem.Prime(c);
        Check(Near(opening, small.EmployedShare), "recording outside jobs leaves the opening staffing estimate intact");
    }

    private static void HouseholdServices(Campaign c, Nation usa)
    {
        var state = new ScenarioState
        {
            Id = "staff", MapIndex = 9901, NationMapIndex = usa.MapIndex, Population = 10_000_000,
            YoungShare = .25f, OldShare = .15f, NonBuildingJobs = 1f,
            Urbanization = .80f, StandardOfLiving = .70f, Literacy = .95f
        };
        var households = new PopulationGroup
        {
            Class = SocialClass.Middle, Sector = Sector.Services, Size = state.Population, Employment = .8f
        };
        state.PopulationGroups.Add(households);
        state.Buildings[BuildingKind.University] = 2;
        state.Buildings[BuildingKind.Hospital] = 1;
        state.Buildings[BuildingKind.Agriculture] = 40;
        Check(Near(MarketSystem.StaffRegion(c, state).PlantCoverage, 1f),
            "forty regional farms fit the workforce after resizing the standard employer");
        ExcessVacancies(c, usa, state, households);
        PublicServices(c, usa, state);
        WorkingAge(c, usa, state, households);
        LegacyServices(c, usa, state);
    }

    private static float Services(Campaign c, Nation usa, ScenarioState state) =>
        EconomyValueAdded.RegionServicesValueAdded(c, usa, state);

    private static MarketSystem.RegionStaffing FarmDemand(Campaign c, ScenarioState state)
    {
        state.Buildings[BuildingKind.Agriculture] = 400;
        var first = MarketSystem.StaffRegion(c, state);
        Check(Near(first.Labour, 6f) && Near(first.Employed, 4.8f) && Near(first.Employment, .8f),
            "working-age population and employment determine available workers");
        Check(first.PlantCoverage < 1f && first.ServiceCoverage > first.PlantCoverage,
            "excess farm vacancies cannot all claim employed workers");
        return first;
    }

    private static void ExcessVacancies(Campaign c, Nation usa, ScenarioState state, PopulationGroup households)
    {
        var first = FarmDemand(c, state);
        usa.EmployedShare = first.PlantCoverage;
        var before = Services(c, usa, state);
        var upkeep = EconomyValueAdded.RegionWeeklyBuildingUpkeep(c, usa, state);
        state.Buildings[BuildingKind.Agriculture] = 4_000;
        var excess = MarketSystem.StaffRegion(c, state);
        usa.EmployedShare = excess.PlantCoverage;
        Check(excess.PlantCoverage < first.PlantCoverage && excess.PlantCoverage < .25f &&
            Near(excess.ServiceWorkers, first.ServiceWorkers) && Near(Services(c, usa, state), before),
            "idle farms lower utilization without laying off teachers or erasing urban commerce");
        Check(EconomyValueAdded.RegionWeeklyBuildingUpkeep(c, usa, state) > upkeep,
            "installed but unstaffed buildings still cost upkeep");
        Check(Near(excess.PlantJobs * excess.PlantCoverage + excess.ServiceWorkers, excess.Employed) &&
            excess.Employed <= excess.Labour && households.Size == state.Population,
            "all staffed shifts and protected positions fit the same finite workforce");
    }

    private static void PublicServices(Campaign c, Nation usa, ScenarioState state)
    {
        var added = EconomyValueAdded.RegionServicesValueAdded(c, usa, state, BuildingKind.University);
        Check(state.Buildings[BuildingKind.University] == 2, "staffing preview leaves installed levels untouched");
        state.Buildings[BuildingKind.University]++;
        Check(Near(added, Services(c, usa, state)), "preview and completed public service use identical staffing");
        state.NonBuildingJobs = 1_000f;
        var crowded = MarketSystem.StaffRegion(c, state);
        Check(crowded.PlantWorkers > 0 && crowded.ServiceWorkers > 0 &&
            Near(crowded.PlantWorkers + crowded.ServiceWorkers, crowded.Employed),
            "excess outside positions leave a viable route back to production");
    }

    private static void WorkingAge(Campaign c, Nation usa, ScenarioState state, PopulationGroup households)
    {
        households.Employment = 0f;
        Check(MarketSystem.WorkersAvailable(state) == 0f && Services(c, usa, state) == 0f,
            "no employment produces no labour-dependent services");
        households.Employment = .8f;
        state.OldShare = .35f;
        Check(Near(MarketSystem.WorkersAvailable(state), 3.2f), "older population supplies fewer working shifts");
        state.NonBuildingJobs = -1;
        Check(MarketSystem.HasHouseholdJobs(c, state) && Services(c, usa, state) > 0f && state.NonBuildingJobs == -1,
            "the first price calculation reads the household estimate without writing it");
        state.Buildings.Clear();
        var estimate = MarketSystem.StaffRegion(c, state);
        Check(Near(estimate.OutsideJobs, estimate.Employed) && state.NonBuildingJobs == -1,
            "employed residents without building jobs supply the opening outside-work estimate");
    }

    private static void LegacyServices(Campaign c, Nation usa, ScenarioState state)
    {
        state.NonBuildingJobs = 1f;
        c.HouseholdStaffingEnabled = false;
        usa.EmployedShare = 1f;
        var legacyFull = Services(c, usa, state);
        usa.EmployedShare = .25f;
        Check(!MarketSystem.HasHouseholdJobs(c, state) && Near(MarketSystem.LegacyWorkersAvailable(state), 4.96f) &&
            Near(Services(c, usa, state), legacyFull * .25f), "older campaigns retain their working-age and service valuation rules");
        c.HouseholdStaffingEnabled = true;
    }

    private static void MarketStaffing(Campaign c, Nation usa)
    {
        // Exercise the real market, including the native batch when present, on the same initial world.
        var regions = c.StatesOf(usa);
        foreach (var region in regions)
        {
            region.Buildings.Clear();
            region.Buildings[BuildingKind.Agriculture] = 5_000;
            region.NonBuildingJobs = MarketSystem.WorkersAvailable(region) * .2f;
        }
        var workers = regions.Sum(s => MarketSystem.StaffRegion(c, s).PlantWorkers);
        var demand = regions.Sum(s => MarketSystem.StaffRegion(c, s).PlantJobs);
        var people = usa.Population;
        MarketSystem.Prime(c);
        Check(usa.EmployedShare > 0f && usa.EmployedShare < .25f &&
            Near(usa.EmployedShare, workers / demand) && usa.Population == people,
            "the market uses actual plant shifts without creating population");
        Check(usa.Market[Commodity.Food].Production > 0f,
            "the oversupplied country still produces food");
        var stamp = CampaignFingerprint.Of(c);
        var va = EconomyValueAdded.ComputeNationWeeklyValueAdded(c, usa, out _, out var urban, out _, false);
        var again = EconomyValueAdded.ComputeNationWeeklyValueAdded(c, usa, out _, out _, out _, false);
        Check(urban > 0f && va == again && CampaignFingerprint.Of(c) == stamp,
            "value-added previews are deterministic and read-only");
    }

    private static void StaffingSaves(Campaign c)
    {
        var modern = Reload(c);
        Check(modern.HouseholdStaffingEnabled, "new staffing survives BDF3");
        var old = Reload(c, omitMarker: true);
        Check(!old.HouseholdStaffingEnabled, "BDF3 without the marker retains the previous economy");
        var legacy = Reload(old);
        Check(!legacy.HouseholdStaffingEnabled, "resaving a legacy economy cannot opt it into new prices");
        MarketSystem.Prime(legacy);
        Check(legacy.NationByTag("USA")!.EmployedShare == .25f,
            "the original market still applies its recorded vacancy convention to old campaigns");
    }

    private static (Campaign World, Nation Owner, ScenarioState Site) OpeningDistrict()
    {
        var world = new Campaign(470);
        var owner = world.AddNation(new Nation { Tag = "TST", MapIndex = 1, Population = 1_000_000,
            Literacy = .90f, Gdp = 10f, Treasury = 5f }, player: true);
        var site = new ScenarioState { Id = "opening", MapIndex = 1, NationMapIndex = owner.MapIndex,
            Population = owner.Population, Urbanization = .75f };
        site.PopulationGroups.Add(new PopulationGroup { Size = site.Population, Employment = .8f });
        site.Buildings[BuildingKind.Agriculture] = 1;
        site.Buildings[BuildingKind.Infrastructure] = 3;
        world.States.Add(site);
        world.InvalidateStateIndex();
        return (world, owner, site);
    }

    private static (float Outside, float Shifts) OpeningDemolition(bool demolishFirst)
    {
        var (world, owner, site) = OpeningDistrict();
        var before = MarketSystem.StaffRegion(world, site);
        var remove = new DemolishBuildingCommand { IssuerId = owner.Id, StateMapIndex = site.MapIndex,
            Building = BuildingKind.Infrastructure };
        var method = new SetProductionMethodCommand { IssuerId = owner.Id,
            BuildingId = "Agriculture", MethodId = "pm_agri_precision" };
        if (demolishFirst) remove.Apply(world);
        method.Apply(world);
        if (!demolishFirst) remove.Apply(world);

        var after = MarketSystem.StaffRegion(world, site);
        Check(site.Buildings[BuildingKind.Infrastructure] == 2 &&
            ProductionMethods.ActiveFor(owner, BuildingKind.Agriculture)?.Id == method.MethodId,
            "both opening orders took effect");
        Check(before.OutsideJobs > 0f && site.NonBuildingJobs == before.OutsideJobs &&
            after.PlantJobs < before.PlantJobs && after.Employed == before.Employed,
            "demolition cannot turn lost shifts into outside jobs before the first review");
        return (after.OutsideJobs, after.PlantJobs);
    }

    private static void OpeningConstruction()
    {
        Check(OpeningDemolition(true) == OpeningDemolition(false),
            "demolition and a method change preserve the same opening workforce in either order");
        var (world, owner, site) = OpeningDistrict();
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        new DemolishBuildingCommand { IssuerId = owner.Id, StateMapIndex = site.MapIndex, Building = kind }.Apply(world);
        var before = MarketSystem.StaffRegion(world, site);
        var preview = BuildingEraPresentation.PreviewJobs(world, owner, site, kind);
        new QueueConstructionCommand { IssuerId = owner.Id, StateMapIndex = site.MapIndex, Building = kind }.Apply(world);
        Check(site.NonBuildingJobs < 0f && world.Construction.Count == 1,
            "a rejected demolition and an unstarted site leave household accounts untouched");
        owner.InstantConstruction = true;
        ConstructionSystem.Tick(world);
        var after = MarketSystem.StaffRegion(world, site);
        long jobs = BuildingEraPresentation.InstalledJobs(world, owner, site, kind);
        Check(jobs > 0 && jobs == preview.Added && after.OutsideJobs == before.OutsideJobs &&
            preview.Filled == (long)Math.Round(jobs * (double)after.PlantCoverage),
            "opening a workplace before the first review keeps outside jobs and the advertised crew");
    }

    private static void OpeningMethodChanges()
    {
        var player = OpeningShifts(player: true);
        var computer = OpeningShifts(player: false);
        Check(player == computer, "the minister and the player retain the same opening workforce");
    }

    private static (float Outside, float Required, float Employed) OpeningShifts(bool player)
    {
        var c = new Campaign(470);
        var n = c.AddNation(new Nation { Tag = "TST", MapIndex = 1, Population = 3_010_000,
            Literacy = .70f, Productivity = .8f, EmployedShare = .8f, Gdp = 10f }, player);
        foreach (var good in CommodityCatalog.All)
            n.Market[good] = new MarketQuote { Commodity = good, Price = CommodityCatalog.Get(good).BasePrice, Satisfaction = 1f };
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        ScenarioState District(int index, int population, int levels)
        {
            var s = new ScenarioState { Id = "opening" + index, MapIndex = index, NationMapIndex = n.MapIndex,
                Population = population, YoungShare = .25f, OldShare = .15f };
            s.PopulationGroups.Add(new PopulationGroup { Class = SocialClass.Middle, Sector = Sector.Services,
                Size = population, Employment = .8f });
            if (levels > 0) s.Buildings[kind] = levels;
            c.States.Add(s);
            return s;
        }

        var full = District(1, 1_000_000, 1);
        var scarce = District(2, 10_000, 5);
        var reviewed = District(3, 1_000_000, 1);
        reviewed.NonBuildingJobs = .1f;
        var empty = District(4, 1_000_000, 0);
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 28);
        void Select(string id) => new SetProductionMethodCommand
            { IssuerId = n.Id, BuildingId = BuildingCatalog.IdOf(kind), MethodId = id }.Apply(c);
        Select("pm_civilian_automated");
        Check(full.NonBuildingJobs < 0 && scarce.NonBuildingJobs < 0, "a refused order leaves opening jobs unmeasured");

        var before = MarketSystem.StaffRegion(c, full);
        var limited = MarketSystem.StaffRegion(c, scarce);
        if (player) Select("pm_civilian_mechanized");
        else ProductionMethods.EvaluateAi(c, n);
        var after = MarketSystem.StaffRegion(c, full);
        var now = MarketSystem.StaffRegion(c, scarce);
        CheckOpeningChange(n, full, before, after);
        Check(limited.PlantJobs > now.PlantJobs && now.PlantJobs > now.Employed && now.OutsideJobs == 0f &&
            now.PlantWorkers == limited.PlantWorkers, "losing vacancies alone does not dismiss workers");
        Check(empty.NonBuildingJobs < 0 && reviewed.NonBuildingJobs == .1f,
            "other regions and established household accounts are untouched");
        Select("pm_civilian_baseline");
        Check(full.NonBuildingJobs == before.OutsideJobs, "a second order cannot recalculate outside work");
        c.HouseholdStaffingEnabled = false;
        empty.Buildings[kind] = 1;
        Select("pm_civilian_mechanized");
        Check(empty.NonBuildingJobs < 0, "legacy households keep their original staffing rules");
        return (after.OutsideJobs, after.PlantJobs, after.Employed);
    }

    private static void CheckOpeningChange(Nation n, ScenarioState full,
        MarketSystem.RegionStaffing before, MarketSystem.RegionStaffing after)
    {
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        Check(ProductionMethods.ActiveFor(n, kind)?.Id == "pm_civilian_mechanized" &&
            before.OutsideJobs > 0f && full.NonBuildingJobs == before.OutsideJobs && after.PlantJobs < before.PlantJobs &&
            after.Employed == before.Employed, "the method changes posts before residents change jobs");
        Check(float.IsNaN(PoliticalMandates.MeasuredUnemployment(new[] { full })),
            "the opening count is not a household survey, even in a one-region country");
    }

    private static void LegacyEmployment()
    {
        var old = Campaign.CreateBootstrap(1130310635);
        var owner = old.NationByTag("USA");
        var home = old.StatesOf(owner).OrderByDescending(r => r.Population).First();
        home.Buildings.Clear();
        home.Buildings[BuildingKind.ElectronicsPlant] = 1;
        home.NonBuildingJobs = 0f;
        var residents = home.Population;
        var employees = MarketSystem.WorkersAvailable(home);
        var current = Reload(old);
        var migrated = Reload(old, legacyJobs: true);
        var nation = migrated.NationByTag("USA");
        var state = migrated.States.Find(s => s.MapIndex == home.MapIndex);
        Check(current.States.Find(s => s.MapIndex == home.MapIndex).NonBuildingJobs == 0f &&
            !current.NationByTag("USA").RepriceAfterJobChange, "current employment accounts are never recalibrated");
        Check(state.Population == residents && employees > 1f && nation.RepriceAfterJobChange &&
            Near(state.NonBuildingJobs + MarketSystem.RegionalJobDemand(migrated, nation, state), employees),
            "a legacy region keeps its working residents after the shift counts change");
        state.NonBuildingJobs *= .5f;
        var next = Reload(migrated);
        var same = next.NationByTag("USA");
        Check(same.RepriceAfterJobChange && next.States.Find(s => s.MapIndex == home.MapIndex).NonBuildingJobs == state.NonBuildingJobs,
            "resaving before the next market week keeps the one-time pending price adjustment");
        DomesticCrisesTests.Day(next, 400);
        float gdp = same.Gdp;
        EconomySystem.ApplyWeeklyGdp(next, same, next.StatesOf(same), gdp / 104f);
        Check(!same.RepriceAfterJobChange && Math.Abs(gdp - same.Gdp) < gdp * .00001f,
            "first normal market week preserves national GDP across the unit conversion");
    }

    private static Campaign Reload(Campaign campaign, bool omitMarker = false, bool legacyJobs = false)
    {
        var payload = SaveSystem.CampaignSave.Capture(campaign, "");
        if (omitMarker) payload.HouseholdStaffingEnabled = false;
        if (legacyJobs) payload.RegionalJobsSaved = false;
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, payload, null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        return SaveSystem.ReadBinary(buffer).Restore();
    }

    // Optional real-save audit. It reads cohorts and stored quotes without advancing, saving or recalibrating.
    private static void AuditStaffing(string path)
    {
        var load = SaveSystem.Load(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), "");
        if (!load.Success || load.Campaign is null) throw new Exception("Cannot load staffing sample " + load.Warning);
        var c = load.Campaign;
        var stamp = CampaignFingerprint.Of(c);
        foreach (var tag in new[] { "USA", "ITA", "FRA", "GBR", "DEU", "CHN", "IND", "JPN" })
            AuditCountry(c, tag);
        Check(stamp == CampaignFingerprint.Of(c), "reading the staffing sample leaves the save state unchanged");
    }

    private static void AuditCountry(Campaign c, string tag)
    {
        var n = c.NationByTag(tag);
        if (n is null || n.Population <= 0) return;
        var shifts = c.StatesOf(n).Where(s => s.NonBuildingJobs >= 0f || s.PopulationGroupCount > 0)
            .Select(s => MarketSystem.StaffRegion(c, s)).ToArray();
        if (shifts.Length == 0) return;
        PrintStaffing(c, n, tag, shifts);
        Check(shifts.All(s => s.ServiceWorkers + s.PlantWorkers <= s.Employed + .0001f &&
            s.Employed <= s.Labour && s.PlantWorkers >= 0f), $"conserved workforce {tag}");
    }

    private static void PrintStaffing(Campaign c, Nation n, string tag, MarketSystem.RegionStaffing[] shifts)
    {
        var labour = shifts.Sum(s => s.Labour);
        var employed = shifts.Sum(s => s.Employed);
        var services = shifts.Sum(s => s.ServiceWorkers);
        var jobs = shifts.Sum(s => s.PlantJobs);
        var available = shifts.Sum(s => s.PlantWorkers);
        var fill = jobs > 0 ? Math.Min(1, available / jobs) : 1;
        var food = n.Market.GetValueOrDefault(Commodity.Food);
        var energy = n.Market.GetValueOrDefault(Commodity.Energy);
        Console.WriteLine(FormattableString.Invariant(
            $"STAFFING_SAMPLE year={c.Date.Year} tag={tag} labour_m={labour:F2} employed_m={employed:F2} outside_and_public_m={services:F2} plant_m={available:F2} jobs_m={jobs:F2} old_fill={n.EmployedShare:F3} household_model={c.HouseholdStaffingEnabled} hypothetical_fill={fill:F3} saved_food={food?.Satisfaction:F3} saved_energy={energy?.Satisfaction:F3}"));
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-5f * MathF.Max(1f, MathF.Abs(b));

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("production staffing " + description);
        Console.WriteLine("PASS production staffing " + description);
    }
}
