using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class ServiceEligibilityTests
{
    [TestSuite("--service-eligibility-only", Order = 3461, IncludeInDefaultRun = false,
        Description = "Working generation, service laws, small polities, era blending and civilian staffing")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            c.Defines.ServicePoolEnabled = true;
            Check(ServicePool.Enabled(c), "service rules active");
            CheckPersistence(c);
            CheckLimits(c);
            CheckEarlyEraLawsAndMuster(c);
            CheckWorkers(c);
            CheckGates(c);
            CheckOverrides(c);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            PoliticalPolicyCatalog.ResetCatalog();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    private static void CheckPersistence(Campaign c)
    {
        var n = c.NationByTag("KBT");
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var limits = ServiceEligibility.Evaluate(c, n);
        Check(n.Population == 133_419 && limits.Eligible >= HistoricalLevy.People &&
              ServicePool.AvailableNow(c, n) >= HistoricalLevy.People, "Kabarda has room without a new law");
        Check(CampaignFingerprint.Of(c) == before && c.Random.State == random,
            "opening eligibility and availability are read-only");
        var reload = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(reload.Success && ScenarioWorldCheck.AttachMap(reload.Campaign, out _), "1619 load " + reload.Warning);
        var loaded = reload.Campaign;
        Check(loaded.Defines.ServicePoolEnabled &&
            ServiceEligibility.Evaluate(loaded, loaded.NationByTag("KBT")) == limits &&
            CampaignFingerprint.Of(loaded) == before && loaded.Random.State == random,
            "saved population, service limit, RNG and fingerprint agree");
    }

    private static Nation Probe(long population = 89_276) =>
        new() { Population = population, WorkingShare = .62f, ManpowerReserve = 215f, MapIndex = 8, Tag = "PRB" };

    // Isolate the formula here. HistoricalLevyTests separately exercises the real law command.
    private static void SetLaw(Nation n, string id)
    {
        var law = PoliticalPolicyCatalog.Find(id) ?? throw new Exception("Missing law " + id);
        n.Laws[PoliticalPolicies.Slot(law)] = new AdoptedLaw { Id = id };
    }

    private static void CheckLimits(Campaign c)
    {
        var n = Probe();
        var initial = ServiceEligibility.Evaluate(c, n);
        Check(initial.WorkingAge == 55_351 && initial.Eligible == 5_356,
            $"1619 raised base ceiling is 6% at reference age ({initial.Eligible})");

        var tiny = Probe(20_100);
        var tinyInitial = ServiceEligibility.Evaluate(c, tiny);
        Check(tinyInitial.WorkingAge == 12_462 && tinyInitial.Eligible < HistoricalLevy.People,
            $"tiny polity early ceiling starts below one local levy ({tinyInitial.Eligible})");
        SetLaw(tiny, "service_reserve");
        var expanded = ServiceEligibility.Evaluate(c, tiny);
        Check(expanded.Eligible >= HistoricalLevy.People && expanded.IntakeFactor > tinyInitial.IntakeFactor &&
            tiny.ManpowerReserve == 215f && tiny.Population == 20_100,
            $"service_reserve expands tiny polity past one levy without issuing people ({expanded.Eligible})");
        tiny.LawsActive = false;
        Check(ServiceEligibility.Evaluate(c, tiny) == tinyInitial, "inactive laws have no effect");
        tiny.LawsActive = true;
        tiny.WorkingShare = .01f;
        var small = ServiceEligibility.Evaluate(c, tiny);
        Check(small.Eligible < HistoricalLevy.People && small.Eligible <= ServiceEligibility.FitPopulation(c, small.WorkingAge),
            "no headcount floor above the fit cohort");
        c.Defines.DemographyAgeStructureEnabled = false;
        Check(ServiceEligibility.Evaluate(c, tiny) == expanded, "age switch uses the neutral workforce");
        c.Defines.DemographyAgeStructureEnabled = true;
        tiny.WorkingShare = .62f;
        // Verify local-levy working limit switch still guards the 1,500 exception when a mod lowers era cap.
        var levyProbe = Probe(89_276);
        SetLaw(levyProbe, "service_reserve");
        c.EraNorms.SetCustomMultiplier(3, 0.2f);
        try
        {
            Check(ServiceEligibility.Evaluate(c, levyProbe).Eligible == HistoricalLevy.People,
                "local levy exception kicks in under modded low era cap");
            c.Defines.ServiceLocalLevyWorkingLimit = 0;
            Check(ServiceEligibility.Evaluate(c, levyProbe).Eligible < HistoricalLevy.People, "local exception can be disabled");
            c.Defines.ServiceLocalLevyWorkingLimit = .05f;
        }
        finally { c.EraNorms.Disable(); }
        tiny.Population = 0;
        Check(ServiceEligibility.Evaluate(c, tiny) == default, "no land population grants no people");

        Check(MathF.Abs(EraNormsState.EvaluateAtYear(1619f).ConscriptPopCap - 0.060f) < 1e-6f &&
              MathF.Abs(EraNormsState.EvaluateAtYear(1854f).ConscriptPopCap - 0.090f) < 1e-6f,
            "1619 (6.0%) and 1854 (9.0%) era norms raised cleanly below 1914 (12.0%)");
    }

    private static void CheckEarlyEraLawsAndMuster(Campaign c)
    {
        var probe = Probe(70_100);
        probe.Id = 9999;
        probe.Treasury = 5f;
        probe.Gdp = 10f;
        probe.ManpowerReserve = 827f;

        // Modern anachronistic laws are blocked in 1619 confessional era
        foreach (var modernId in new[] { "administration_digital", "environment_carbon", "energy_nuclear_renaissance", "pension_funded", "currency_digital", "research_space" })
        {
            var law = PoliticalPolicyCatalog.Find(modernId) ?? throw new Exception("Missing law " + modernId);
            Check(!Availability.Allowed(c, probe, Availability.Laws, modernId) &&
                  !PoliticalPolicies.CanAdopt(c, probe, law, "", 0, false, out var why) && why.Length > 0,
                $"1619 blocks modern law {modernId}");
        }

        // Early-modern service laws are available and give a 70k polity genuine muster headroom & weekly mobilisation
        var levyLaw = PoliticalPolicyCatalog.Find("service_estate_levy") ?? throw new Exception("Missing service_estate_levy");
        var mercLaw = PoliticalPolicyCatalog.Find("service_mercenary_charters") ?? throw new Exception("Missing service_mercenary_charters");
        Check(Availability.Allowed(c, probe, Availability.Laws, levyLaw.Id) &&
              Availability.Allowed(c, probe, Availability.Laws, mercLaw.Id),
            "1619 offers early-modern estate levy and mercenary charter laws");

        var baseLimits = ServiceEligibility.Evaluate(c, probe);
        Check(baseLimits.Eligible >= 4_000, $"70k polity base 1619 cap reaches >= 4,000 eligible ({baseLimits.Eligible})");

        SetLaw(probe, levyLaw.Id);
        var limits = ServiceEligibility.Evaluate(c, probe);
        Check(limits.Eligible >= 10_000, $"70k polity under estate levy reaches >= 10,000 eligible ({limits.Eligible})");

        // Verify weekly muster rapidly closes the reserve gap towards eligible headroom in early eras
        c.Nations.Add(probe);
        try
        {
            for (int week = 0; week < 8; week++) ServicePool.Mobilise(c);
            Check(ServicePool.AvailableNow(c, probe) >= 3_000f,
                $"70k polity musters >= 3,000 available (full pike_and_shot) within 8 weeks under estate levy ({ServicePool.AvailableNow(c, probe):0})");
        }
        finally { c.Nations.Remove(probe); }
    }

    private static void CheckWorkers(Campaign c)
    {
        var n = Probe(1_000_000);
        var states = new List<ScenarioState> { new() { NationMapIndex = n.MapIndex, Population = 1_000_000 } };
        float workforce = MarketSystem.WorkersAvailable(states[0]);
        float absent = ServiceEligibility.AbsenceShare(c, n, 62_000);
        float net = ServiceEligibility.CivilianWorkers(n, states, workforce, absent);
        Check(Near(absent, .10f) && Near(net, workforce * .9f) && n.Population == 1_000_000 &&
            states[0].Population == n.Population, "actual absences constrain workers without deleting residents");
        Check(MarketSystem.StaffingShare(net * .8f, net) == 1f && Near(MarketSystem.StaffingShare(workforce, net), .9f),
            "spare workers can cover vacancies, full employment cannot");
        states.Add(new ScenarioState { NationMapIndex = n.MapIndex + 1, Population = 500_000 });
        var foreign = MarketSystem.WorkersAvailable(states[1]);
        Check(Near(ServiceEligibility.CivilianWorkers(n, states, workforce + foreign, absent), net + foreign),
            "the holder's service does not deduct occupied workers");
        SetLaw(n, "service_mass");
        Check(ServiceEligibility.AbsenceShare(c, n, 31_000) == 0f &&
            Near((1f - ServiceEligibility.AbsenceShare(c, n, 62_000)) * .94f, .9f),
            "the law's existing six percent output charge counts once");
        c.Defines.ServicePoolEnabled = false;
        float ordinary = MarketSystem.StaffingShare(1, workforce);
        for (int i = 0; i < 32; ++i) _ = ServiceEligibility.CivilianStaffing(c, n, states, 1, workforce);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var same = true;
        for (int i = 0; i < 512; ++i)
        {
            ServiceEligibility.PrepareMarket(c);
            same &= ServiceEligibility.Evaluate(c, n) == default &&
                ServiceEligibility.CivilianStaffing(c, n, states, 1, workforce) == ordinary;
        }
        Check(same && before == GC.GetAllocatedBytesForCurrentThread(), "disabled path allocates nothing and preserves staffing");
        c.Defines.ServicePoolEnabled = true;
    }

    private static void CheckGates(Campaign c)
    {
        int[] duration = [0, 1820, 1820, 1820, 1456, 1092, 1092, 728, 728, 728];
        float previous = ServiceEligibility.EraShare(c);
        int start = 0;
        var random = c.Random.State;
        for (int stage = 1; stage < duration.Length; ++stage)
        {
            float Value(int now)
            {
                DomesticCrisesTests.Day(c, now);
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, start, now, 0, 0));
                return ServiceEligibility.EraShare(c);
            }
            float a = Value(start), middle = Value(start + duration[stage] / 2), b = Value(start + duration[stage]);
            Check(Near(a, previous) && Near(middle, (a + b) * .5f) && !Near(a, b),
                c.HistoricalEra.Id + " smooth opening, midpoint and end");
            previous = b;
            start += duration[stage];
        }
        int elapsed = (new DateTime(2092, 1, 1) - new DateTime(1619, 1, 1)).Days;
        var date = c.Date;
        date.Advance(elapsed * 24);
        c.Date = date;
        DomesticCrisesTests.Day(c, elapsed);
        var fragment = Probe(287_500);
        fragment.ManpowerReserve = 119_000;
        var limits = ServiceEligibility.Evaluate(c, fragment);
        Check(c.Date.Year == 2092 && limits.WorkingAge == 178_250 && limits.Eligible == 12_937 &&
            limits.Eligible < fragment.ManpowerReserve && c.Random.State == random,
            "2092 fragment cannot use the 119,000 reserve as its ceiling");
    }

    private static void CheckOverrides(Campaign c)
    {
        var n = Probe(1_000_000);
        SetLaw(n, "service_reserve");
        var original = ServiceEligibility.Evaluate(c, n);
        var errors = new List<string>();
        using var patch = JsonDocument.Parse("""{"service_reserve":{"service_coverage":0.5,"service_intake":0.7}}""");
        PoliticalPolicyCatalog.MergeLaws(patch.RootElement, errors);
        var mod = ServiceEligibility.Evaluate(c, n);
        Check(errors.Count == 0 && mod.Eligible == 22_500 && mod.Eligible < original.Eligible &&
            Near(mod.IntakeFactor, .7f) && PoliticalPolicyCatalog.Find("service_reserve").Modifiers["output"] == -.02f,
            "later law patch wins and preserves unrelated modifiers");
        using var invalid = JsonDocument.Parse("""{"service_reserve":{"service_intake":-1}}""");
        PoliticalPolicyCatalog.MergeLaws(invalid.RootElement, errors);
        Check(errors.Count == 1 && ServiceEligibility.Evaluate(c, n) == mod, "invalid patch leaves the accepted law intact");
    }

    private static bool Near(float left, float right) => MathF.Abs(left - right) < .000001f;
    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("Service eligibility: " + reason);
        Console.WriteLine("PASS service eligibility " + reason);
    }
}
