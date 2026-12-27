using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// Verifies PortAlpha 0.11.0.0 economy rebalance:
/// - non-zero skilled jobs on civic/knowledge buildings
/// - organic net commodity value-added + explicit Services/Infrastructure/Knowledge sector GDP
/// - adaptive era &amp; regional building scale + diminishing marginal returns on over-stacking
/// - read-only ConstructionRoiEstimate.Evaluate
/// - BudgetReading.BreakdownOf reconciliation to WeeklyBalance
/// - SaveSystem roundtrip &amp; CampaignFingerprint parity.
/// </summary>
static class EconomyRebalanceTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("economy rebalance: " + label);
        Console.WriteLine("PASS economy rebalance: " + label);
    }

    [TestSuite("--economy-rebalance-only", Order = 2925, IncludeInDefaultRun = true,
        Description = "Skilled civic building jobs, organic value-added GDP + Services sector, adaptive scaling, ROI estimator, BudgetBreakdown & save parity.")]
    public static void Run()
    {
        SkilledCivicBuildingsHaveNonZeroJobs();
        OrganicValueAddedAndServicesSector();
        AdaptiveEraAndRegionalScaling();
        BuildingUpkeepIsIndependentOfInsertionOrder();
        LocalServiceStaffing();
        DiminishingMarginalReturnsAndRoiEstimate();
        CurrentDemandForNewOutput();
        AuthoritativeBudgetBreakdownReconciles();
        SaveRoundtripAndFingerprintParity();
    }

    static void CurrentDemandForNewOutput()
    {
        var seller = new Nation();
        var good = Commodity.Electronics;
        var quote = new MarketQuote { Commodity = good, Demand = 6, Production = 5, Drawn = 1, Exports = 1, Imports = 2 };
        seller.Market[good] = quote;
        var basket = new System.Collections.Generic.List<(Commodity Good, float Amount)> { (good, 2), (good, 4) };
        Check(ConstructionRoiEstimate.ExistingDemand(seller, basket) == .5f,
            "imports and a stock draw can be replaced once even with two recipes for the same good");
        quote.Production = 9;
        Check(ConstructionRoiEstimate.ExistingDemand(seller, basket) == 0f,
            "unsold goods do not promise a payback without buyers");
        basket.Clear();
        Check(ConstructionRoiEstimate.ExistingDemand(seller, basket) is null,
            "civic works do not require a commodity market");
    }

    static void SkilledCivicBuildingsHaveNonZeroJobs()
    {
        BuildingCatalog.ResetCatalog();
        BuildingKind[] skilled =
        {
            BuildingKind.University,
            BuildingKind.Hospital,
            BuildingKind.ResearchLab,
            BuildingKind.Port,
            BuildingKind.RailNetwork
        };
        foreach (var kind in skilled)
        {
            var jobs = BuildingCatalog.Get(kind).Jobs;
            Check(jobs > 0f, $"{kind} has non-zero skilled jobs ({jobs:F2}M)");
        }
        Check(BuildingCatalog.Get(BuildingKind.Barracks).Jobs == 0f, "Barracks remains military-staffed (jobs=0)");
    }

    static void OrganicValueAddedAndServicesSector()
    {
        var c = Campaign.CreateBootstrap(11001);
        c.IsPaused = false;
        c.Defines.HoursPerTick = 24;
        for (var d = 0; d < 14; d++) c.TickDay();
        var usa = c.NationByTag("USA") ?? c.Nations.First(n => n.Population > 10_000_000);
        var va = EconomyValueAdded.ComputeNationWeeklyValueAdded(
            c, usa, out var netCommodity, out var services, out var burn, updateRegionalStamp: false);

        Check(usa.GrossOutput > 0f && netCommodity > 0f && netCommodity <= usa.GrossOutput,
            $"USA commodity VA ({netCommodity:F2}) <= GrossOutput ({usa.GrossOutput:F2}) and positive");
        Check(services > 0f, $"USA explicit Services/Infra/Knowledge VA is positive ({services:F2})");
        Check(burn > 0f, $"USA intermediate input burn is positive ({burn:F2})");
        Check(va > 0f && usa.WeeklyServicesValueAdded > 0f && usa.WeeklyCommodityValueAdded > 0f,
            "weekly pass records CommodityVA and ServicesVA on Nation");

        // Smooth floor check: severe burn does not collapse commodity VA below zero or sharply kink.
        var severe = EconomyValueAdded.SmoothNetCommodityValueAdded(100f, 500f, c.Defines);
        var moderate = EconomyValueAdded.SmoothNetCommodityValueAdded(100f, 40f, c.Defines);
        Check(severe > 0f && severe >= 100f * c.Defines.CommodityValueAddedFloorShare && moderate > severe,
            $"smooth VA floor holds under extreme intermediate burn ({moderate:F2} -> {severe:F2})");

        // Compare knowledge/civic region vs rural bare region in identical nation.
        var states = c.StatesOf(usa);
        var civic = new ScenarioState
        {
            Id = "civic_test", Name = "CivicHub", MapIndex = 9901, NationMapIndex = usa.MapIndex,
            Population = 8_000_000, Urbanization = 0.85f, StandardOfLiving = 0.80f, Literacy = 0.96f
        };
        civic.Buildings[BuildingKind.University] = 2;
        civic.Buildings[BuildingKind.Hospital] = 2;
        civic.Buildings[BuildingKind.ResearchLab] = 2;
        civic.Buildings[BuildingKind.Infrastructure] = 3;
        civic.Buildings[BuildingKind.RailNetwork] = 2;

        var rural = new ScenarioState
        {
            Id = "rural_test", Name = "RuralOutpost", MapIndex = 9902, NationMapIndex = usa.MapIndex,
            Population = 8_000_000, Urbanization = 0.15f, StandardOfLiving = 0.35f, Literacy = 0.45f
        };

        var civicVa = EconomyValueAdded.RegionServicesValueAdded(c, usa, civic);
        var ruralVa = EconomyValueAdded.RegionServicesValueAdded(c, usa, rural);
        Check(civicVa > ruralVa * 3f,
            $"staffed University/Hospital/ResearchLab/Rail + urban workforce far exceed rural baseline ({civicVa:F2} vs {ruralVa:F2})");
    }

    static void AdaptiveEraAndRegionalScaling()
    {
        float EraProd(int year)
        {
            var c = new Campaign(11002 + year, new Defines { StartYear = year });
            return EconomyValueAdded.EraProductivityScale(c);
        }
        float EraCost(int year)
        {
            var c = new Campaign(11102 + year, new Defines { StartYear = year });
            return EconomyValueAdded.EraCostScale(c);
        }

        var p1619 = EraProd(1619);
        var p1854 = EraProd(1854);
        var p1986 = EraProd(1986);
        var p2024 = EraProd(2024);
        Check(p1619 < p1854 && p1854 < p1986 && p1986 < p2024 && MathF.Abs(p2024 - 1.0f) < 1e-5f,
            $"era productivity scales monotonically ({p1619:F2} < {p1854:F2} < {p1986:F2} < {p2024:F2})");

        var c1619 = EraCost(1619);
        var c1854 = EraCost(1854);
        var c1986 = EraCost(1986);
        var c2024 = EraCost(2024);
        Check(c1619 < c1854 && c1854 < c1986 && c1986 < c2024 && MathF.Abs(c2024 - 1.0f) < 1e-5f,
            $"era cost scale scales monotonically ({c1619:F2} < {c1854:F2} < {c1986:F2} < {c2024:F2})");

        var world = new Campaign(11200, new Defines { StartYear = 2024 });
        var nat = world.AddNation(new Nation { Id = 1, MapIndex = 1, Tag = "TST", Name = "Test", Gdp = 100f });
        var metro = new ScenarioState
        {
            Id = "metro", Name = "Metro", MapIndex = 1, NationMapIndex = 1,
            Population = 10_000_000, Urbanization = 0.90f, StandardOfLiving = 0.85f, Literacy = 0.95f
        };
        var frontier = new ScenarioState
        {
            Id = "frontier", Name = "Frontier", MapIndex = 2, NationMapIndex = 1,
            Population = 2_000_000, Urbanization = 0.15f, StandardOfLiving = 0.25f, Literacy = 0.40f
        };
        world.States.Add(metro);
        world.States.Add(frontier);
        world.InvalidateStateIndex();

        var metroCost = ConstructionCost.Of(world, nat, metro, BuildingKind.CivilianIndustry);
        var frontierCost = ConstructionCost.Of(world, nat, frontier, BuildingKind.CivilianIndustry);
        Check(metroCost > frontierCost,
            $"high-wage urbanized region has higher construction cost than frontier ({metroCost:F2} vs {frontierCost:F2})");

        var jobsMetro = EconomyValueAdded.AdaptiveStaffingJobs(world, nat, metro, 0.85f);
        var jobsFrontier = EconomyValueAdded.AdaptiveStaffingJobs(world, nat, frontier, 0.85f);
        Check(jobsMetro > jobsFrontier && jobsFrontier > 0f,
            $"adaptive staffing batch size scales with regional modernization ({jobsMetro:F3} vs {jobsFrontier:F3})");

        metro.Buildings[BuildingKind.CivilianIndustry] = 2;
        frontier.Buildings[BuildingKind.CivilianIndustry] = 2;
        var upkeepMetro = EconomyValueAdded.RegionWeeklyBuildingUpkeep(world, nat, metro);
        var upkeepFrontier = EconomyValueAdded.RegionWeeklyBuildingUpkeep(world, nat, frontier);
        Check(upkeepMetro > upkeepFrontier && upkeepFrontier > 0f,
            $"adaptive regional building upkeep scales with development ({upkeepMetro:F4} vs {upkeepFrontier:F4})");
    }

    static void BuildingUpkeepIsIndependentOfInsertionOrder()
    {
        // The 2024 run and its resumed save first diverged in New Mexico on day 7764.
        var world = new Campaign(1130310635, new Defines { StartYear = 2045 });
        var owner = world.AddNation(new Nation { Id = 1, MapIndex = 1119, Tag = "HIS", Name = "HIS" });
        var state = new ScenarioState
        {
            MapIndex = 605, NationMapIndex = owner.MapIndex, Id = "us_nm", Name = "New Mexico",
            Population = 2_983_994, Urbanization = 0.60800004f, StandardOfLiving = 0.5261511f,
            Literacy = 0.97850376f, RegionalIntermediateBurn = 0.53607786f
        };
        world.States.Add(state);
        world.InvalidateStateIndex();
        var kinds = new[] { BuildingKind.Agriculture, BuildingKind.Infrastructure, BuildingKind.Barracks,
            BuildingKind.ExtractionIndustry, BuildingKind.ResearchLab, BuildingKind.CivilianIndustry };
        foreach (var k in kinds)
            state.Buildings.Add(k, k is BuildingKind.Agriculture or BuildingKind.Infrastructure ? 2 : 1);

        float Reference()
        {
            float sum = 0f;
            foreach (var (kind, count) in state.Buildings.OrderBy(p => p.Key))
                sum += EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(world, owner, state, kind, count);
            return sum;
        }
        var expected = Reference();
        var entries = state.Buildings.ToArray();
        int cases = 0;
        bool legacyDrift = false;
        void Visit(int i)
        {
            if (i == entries.Length)
            {
                state.Buildings.Clear();
                float oldSum = 0f;
                foreach (var entry in entries) state.Buildings.Add(entry.Key, entry.Value);
                foreach (var (kind, count) in state.Buildings)
                    oldSum += EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(world, owner, state, kind, count);
                legacyDrift |= state.RegionalIntermediateBurn + oldSum != state.RegionalIntermediateBurn + expected;
                var actual = EconomyValueAdded.RegionWeeklyBuildingUpkeep(world, owner, state);
                EconomyValueAdded.ComputeNationWeeklyValueAdded(world, owner, out _, out _, out var burn, updateRegionalStamp: false);
                if (actual != expected || burn != state.RegionalIntermediateBurn + expected || !state.Buildings.SequenceEqual(entries))
                    throw new Exception($"building order {cases}: upkeep {actual:R} expected {expected:R}, burn {burn:R}");
                cases++;
                return;
            }
            for (int j = i; j < entries.Length; j++)
            {
                (entries[i], entries[j]) = (entries[j], entries[i]);
                Visit(i + 1);
                (entries[i], entries[j]) = (entries[j], entries[i]);
            }
        }
        Visit(0);
        Check(cases == 720 && legacyDrift && expected > 0f,
            $"all {cases} building orders preserve upkeep {expected:R} and national burn where insertion-order sums differed");

        // Include a data-defined building beyond the first 64 ids and sparse
        // unknown ids left by a removed mod. Their fallback costs must still count.
        try
        {
            for (int i = 0; i < 65; i++)
                BuildingCatalog.Declare($"upkeep_probe_{i}", "Workshop", 1.125f, 10, 0f, "");
            Check(BuildingCatalog.TryParse("upkeep_probe_64", out var extra) && (int)extra >= 64,
                "mod fixture reaches a second block of building ids");
            state.Buildings.Clear();
            state.Buildings.Add((BuildingKind)1_000_063, 4);
            state.Buildings.Add(extra, 7);
            state.Buildings.Add((BuildingKind)63, 1);
            state.Buildings.Add(BuildingKind.Hospital, 0);
            state.Buildings.Add(BuildingKind.Agriculture, 3);
            var sparse = state.Buildings.ToArray();
            Check(EconomyValueAdded.RegionWeeklyBuildingUpkeep(world, owner, state) == Reference() &&
                  state.Buildings.SequenceEqual(sparse), "sparse mod ids keep their costs and original insertion order");
        }
        finally { BuildingCatalog.ResetCatalog(); }
    }

    static void LocalServiceStaffing()
    {
        var c = Campaign.CreateBootstrap(11006);
        var nation = c.NationByTag("GBR")!;
        nation.EmployedShare = 1f;
        var state = new ScenarioState
        {
            Id = "staff_test", MapIndex = 9901, NationMapIndex = nation.MapIndex,
            Population = 2544, Literacy = .85f, Urbanization = .81f, StandardOfLiving = .65f
        };
        float Services() => EconomyValueAdded.RegionServicesValueAdded(c, nation, state);
        var urbanOnly = Services();
        state.Buildings[BuildingKind.Agriculture] = 1;
        Check(Services() == urbanOnly && urbanOnly > 0, "job pressure does not erase urban services");
        state.Buildings[BuildingKind.Infrastructure] = 3;
        var small = EconomyValueAdded.RegionServicesValueAdded(c, nation, state, null, out var coverage);
        var available = MarketSystem.WorkersAvailable(state);
        var jobs = EconomyValueAdded.AdaptiveStaffingJobs(c, nation, state, MarketSystem.JobsDemanded(state));
        Check(coverage == available / jobs && coverage > .002f && coverage < .02f && small > urbanOnly,
            "a 2544-person region shares staff between farms and infrastructure despite national full employment");
        state.Buildings[BuildingKind.Agriculture] = 7;
        state.Buildings[BuildingKind.Infrastructure] = 41;
        EconomyValueAdded.RegionServicesValueAdded(c, nation, state, null, out var saturated);
        Check(saturated < .002f && saturated < coverage,
            "a region with the former 1.32M-job load still has severe labour shortages");
        state.Buildings[BuildingKind.Agriculture] = 1;
        state.Buildings[BuildingKind.Infrastructure] = 3;
        nation.EmployedShare = .25f;
        Check(MathF.Abs((Services() - urbanOnly * .25f) - (small - urbanOnly)) < 1e-6f,
            "local labour binds only once when the national floor also applies");
        nation.EmployedShare = 1f;

        foreach (var kind in new[] { BuildingKind.Infrastructure, BuildingKind.RailNetwork, BuildingKind.University })
        {
            var before = Services();
            var preview = ConstructionRoiEstimate.Evaluate(c, nation, state, kind);
            Check(preview.BottleneckNote == Loc.Get("roi.bottleneck.labour_shortage") && Services() == before,
                $"{kind} preview identifies a local shortage without changing production");
            var existed = state.Buildings.TryGetValue(kind, out var prior);
            state.Buildings[kind] = prior + 1;
            var actual = (Services() - before) * nation.OutputScale;
            Check(MathF.Abs(preview.WeeklyServicesValueAddedDelta - actual) < 1e-6f,
                $"{kind} service preview matches a completed level");
            if (existed) state.Buildings[kind] = prior;
            else state.Buildings.Remove(kind);
        }

        state.Population = 8_000_000;
        var large = EconomyValueAdded.RegionServicesValueAdded(c, nation, state, null, out var staffed);
        nation.EmployedShare = .5f;
        Check(staffed == 1f && MathF.Abs(Services() - large * .5f) < 1e-5f,
            "fully staffed regions retain the national output multiplier");
        c.Defines.ServicesSectorScale = 0f;
        Check(Services() == 0f, "a mod disabling services still suppresses services");
        nation.WeeklyCommodityValueAdded = 2f;
        nation.WeeklyServicesValueAdded = 3f;
        nation.GrossOutput = 7f;
        nation.OutputScale = 2f;
        c.Defines.OrganicValueAddedGdpEnabled = true;
        Check(EconomySystem.AnnualisedOutput(c, nation) == 520f, "annual calibration uses both net sectors");
        c.Defines.OrganicValueAddedGdpEnabled = false;
        Check(EconomySystem.AnnualisedOutput(c, nation) == 728f, "legacy calibration uses gross output");
    }

    static void DiminishingMarginalReturnsAndRoiEstimate()
    {
        var c = Campaign.CreateBootstrap(11003);
        c.IsPaused = false;
        c.Defines.HoursPerTick = 24;
        for (var d = 0; d < 7; d++) c.TickDay();
        var kor = c.NationByTag("KOR") ?? c.Nations.First(n => n.Population > 5_000_000 && c.StatesOf(n).Length > 0);
        var region = c.StatesOf(kor)[0];

        var fpBefore = CampaignFingerprint.Of(c);
        var roiCivic = ConstructionRoiEstimate.Evaluate(c, kor, region, BuildingKind.University);
        var roiInd = ConstructionRoiEstimate.Evaluate(c, kor, region, BuildingKind.CivilianIndustry);
        Check(CampaignFingerprint.Of(c) == fpBefore, "ConstructionRoiEstimate.Evaluate is strictly read-only");
        Check(roiCivic.JobsCreated > 0f && roiCivic.WeeklyValueAddedDelta > 0f && float.IsFinite(roiCivic.PaybackYears),
            $"University ROI reports VA+={roiCivic.WeeklyValueAddedDelta:F3}B/wk, jobs={roiCivic.JobsCreated:F2}M, payback={roiCivic.PaybackYears:F1}y");
        Check(roiInd.JobsCreated > 0f && roiInd.WeeklyValueAddedDelta > 0f,
            $"CivilianIndustry ROI reports VA+={roiInd.WeeklyValueAddedDelta:F3}B/wk, payback={roiInd.PaybackYears:F1}y");

        // Over-stacking in an un-urbanized / infra-starved region hits diminishing marginal returns + bottleneck note.
        var sparse = new ScenarioState
        {
            Id = "sparse", Name = "Sparse", MapIndex = 9950, NationMapIndex = kor.MapIndex,
            Population = 1_000_000, Urbanization = 0.12f, StandardOfLiving = 0.40f, Literacy = 0.70f
        };
        sparse.Buildings[BuildingKind.CivilianIndustry] = 2;
        var marginalFirst = EconomyValueAdded.MarginalBuildingFactor(sparse, BuildingKind.CivilianIndustry, 2, c.Defines);
        sparse.Buildings[BuildingKind.CivilianIndustry] = 24;
        var marginalStacked = EconomyValueAdded.MarginalBuildingFactor(sparse, BuildingKind.CivilianIndustry, 24, c.Defines);
        var roiStacked = ConstructionRoiEstimate.Evaluate(c, kor, sparse, BuildingKind.CivilianIndustry);
        Check(marginalStacked < marginalFirst && marginalStacked < 0.78f,
            $"over-stacking cuts marginal building factor ({marginalFirst:F2} -> {marginalStacked:F2})");
        Check(roiStacked.DiminishingReturnsFactor < 0.78f && roiStacked.HasBottleneck,
            $"ROI surfaces over-stacked bottleneck note: '{roiStacked.BottleneckNote}'");

        // Adding infrastructure lifts the region's soft cap cleanly.
        sparse.Buildings[BuildingKind.Infrastructure] = 6;
        var marginalWithInfra = EconomyValueAdded.MarginalBuildingFactor(sparse, BuildingKind.CivilianIndustry, 24, c.Defines);
        Check(marginalWithInfra > marginalStacked,
            $"building infrastructure mitigates industrial diminishing returns ({marginalStacked:F2} -> {marginalWithInfra:F2})");
    }

    static void AuthoritativeBudgetBreakdownReconciles()
    {
        var c = Campaign.CreateBootstrap(11004);
        var kor = c.NationByTag("KOR")!;
        var usa = c.NationByTag("USA")!;

        // Unsettled Day-0 breakdown matches BudgetReading.Of
        var day0Read = BudgetReading.Of(kor, kor.Gdp / 52f, false);
        var day0Break = BudgetReading.BreakdownOf(kor, kor.Gdp / 52f, false);
        CheckReconciled("KOR day 0", day0Read, day0Break);
        Check(day0Break.Taxes > 0f && day0Break.TradeSoe > 0f,
            $"KOR BreakdownOf reflects expanded fiscal & SOE revenue (taxes={day0Break.Taxes:F3}, soe/trade={day0Break.TradeSoe:F3})");

        // Settled breakdown after 14 simulation days matches Nation.WeeklyBalance & BudgetReading.Of
        c.IsPaused = false;
        c.Defines.HoursPerTick = 24;
        for (var d = 0; d < 14; d++) c.TickDay();
        foreach (var n in new[] { kor, usa })
        {
            var weeklyOut = n.Gdp / 52f;
            var reading = BudgetReading.Of(n, weeklyOut, false);
            var breakdown = BudgetReading.BreakdownOf(n, weeklyOut, false);
            CheckReconciled(n.Tag + " settled week 2", reading, breakdown);
            Check(MathF.Abs(breakdown.NetBalance - n.WeeklyBalance) < 1e-4f,
                $"{n.Tag} NetBalance ({breakdown.NetBalance:F4}) matches WeeklyBalance ({n.WeeklyBalance:F4})");
        }
    }

    static void CheckReconciled(string label, BudgetReading reading, BudgetBreakdown b)
    {
        var revSum = b.Taxes + b.Tariffs + b.TradeSoe;
        var expSum = b.Military + b.Admin + b.Policing + b.Welfare + b.Education + b.Healthcare + b.DebtService + b.ForeignAidOther;
        Check(MathF.Abs(revSum - b.TotalRevenue) < 1e-4f, $"{label}: revenue lines sum to TotalRevenue ({revSum:F4} vs {b.TotalRevenue:F4})");
        Check(MathF.Abs(expSum - b.TotalExpenses) < 1e-4f, $"{label}: expense lines sum to TotalExpenses ({expSum:F4} vs {b.TotalExpenses:F4})");
        Check(MathF.Abs((b.TotalRevenue - b.TotalExpenses) - b.NetBalance) < 1e-4f,
            $"{label}: TotalRevenue - TotalExpenses == NetBalance");
        Check(MathF.Abs(b.NetBalance - reading.Balance) < 1e-4f,
            $"{label}: NetBalance ({b.NetBalance:F4}) == BudgetReading.Balance ({reading.Balance:F4})");
    }

    static void SaveRoundtripAndFingerprintParity()
    {
        var c = Campaign.CreateBootstrap(11005);
        c.IsPaused = false;
        c.Defines.HoursPerTick = 24;
        for (var d = 0; d < 14; d++) c.TickDay();
        var usaBefore = c.NationByTag("USA")!;
        var stateBefore = c.StatesOf(usaBefore)[0];
        c.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Repeat((ushort)stateBefore.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)usaBefore.MapIndex, 512).ToArray(),
            32, 16, _ => false));
        c.Armies.Clear();
        var fpBefore = CampaignFingerprint.Of(c);

        var tempDir = Path.Combine(Path.GetTempPath(), "dof-econ-rebalance-" + Guid.NewGuid().ToString("N"));
        try
        {
            c.Defines.SaveTextFormat = true;
            SaveSystem.Save(tempDir, "econ_rebalance", c, "tests");
            var load = SaveSystem.Load(tempDir, "econ_rebalance", "tests");
            Check(load.Success, "save & load succeeded cleanly");
            var loaded = load.Campaign!;
            var usaLoaded = loaded.NationByTag("USA")!;
            var stateLoaded = loaded.StatesOf(usaLoaded)[0];

            Check(MathF.Abs(usaLoaded.WeeklyCommodityValueAdded - usaBefore.WeeklyCommodityValueAdded) < 1e-5f &&
                  MathF.Abs(usaLoaded.WeeklyServicesValueAdded - usaBefore.WeeklyServicesValueAdded) < 1e-5f &&
                  MathF.Abs(usaLoaded.WeeklyIntermediateBurn - usaBefore.WeeklyIntermediateBurn) < 1e-5f,
                "Nation value-added metrics preserve across System.Text.Json save roundtrip");
            Check(MathF.Abs(stateLoaded.RegionalValueAdded - stateBefore.RegionalValueAdded) < 1e-5f &&
                  MathF.Abs(stateLoaded.RegionalIntermediateBurn - stateBefore.RegionalIntermediateBurn) < 1e-5f,
                "ScenarioState regional VA/burn preserve across save roundtrip");
            Check(CampaignFingerprint.Of(loaded) == fpBefore,
                "CampaignFingerprint bit-for-bit identical after save & load");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
