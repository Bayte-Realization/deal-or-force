using System;
using System.IO;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class PopulationHistoryTests
{
    [TestSuite("--population-history-only", Order = 3393, IncludeInDefaultRun = false,
        Description = "Age accounting, historical mortality, mod precedence and household batch parity across four bookmarks")]
    public static void Run()
    {
        try
        {
            CheckCohorts();
            foreach (var (year, seed) in new[] { ("1619", 42), ("1854", 20260830), ("1986", 7), ("2024", 42) })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), seed);
                new ModLoader().ApplyCampaignData(c);
                var historical = year is "1619" or "1854";
                Require(c.ScenarioId == year && c.Defines.HistoricalAgeStructure == historical &&
                    HistoricalPopulation.Active(c) == historical, year + " scenario switch");
                var extra = HistoricalPopulation.ExcessMortality(c);
                Require(historical ? extra > 0 : extra == 0, year + " mortality at start");
                if (historical)
                {
                    Require(Near(extra, c.Defines.HistoricalMortalityAnnual * (year == "1619" ? 1f : .20f)),
                        year + " starts on the appropriate part of the curve");
                    c.Defines.DemographyAgeStructureEnabled = false;
                    Require(!HistoricalPopulation.Active(c) && HistoricalPopulation.ExcessMortality(c) == 0,
                        year + " age structure switch also disables the extra mortality");
                    c.Defines.DemographyAgeStructureEnabled = true;
                    CheckOverride(c);
                }
                CheckRates(c);
                CheckBatch(c);
                CheckPopulationSave(c, historical);
                if (year == "1619")
                {
                    CheckStationaryHousehold(c);
                    CheckTransitions(c);
                }
            }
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

    private static void CheckPopulationSave(Campaign c, bool historical)
    {
        var year = c.ScenarioId;
        var rules = c.Defines;
        var enabled = rules.HistoricalAgeStructure;
        var rate = rules.HistoricalMortalityAnnual;
        if (!historical)
            Require(!enabled && rate == 0f, year + " keeps the original population defaults");

        if (!ScenarioWorldCheck.AttachMap(c, out var mapError))
            throw new InvalidOperationException($"{year} population save map: {mapError}");
        var original = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var otherRate = rate == .03125f ? .015625f : .03125f;
        try
        {
            rules.HistoricalAgeStructure = false;
            var disabled = CampaignFingerprint.Of(c);
            if (historical)
                Require(disabled != original, year + " the age switch alone changes the fingerprint");
            rules.HistoricalMortalityAnnual = otherRate;
            Require(CampaignFingerprint.Of(c) == disabled, year + " inactive mortality leaves the fingerprint alone");
            if (historical)
            {
                rules.HistoricalAgeStructure = true;
                Require(CampaignFingerprint.Of(c) != original, year + " the active rate alone changes the fingerprint");
            }
        }
        finally
        {
            rules.HistoricalAgeStructure = enabled;
            rules.HistoricalMortalityAnnual = rate;
        }
        Require(CampaignFingerprint.Of(c) == original && c.Random.State == random,
            year + " restoring both settings restores the original fingerprint without consuming RNG");

        var folder = Directory.CreateTempSubdirectory("dof-population-history-");
        try
        {
            SaveSystem.Save(folder.FullName, "population", c, "");
            var result = SaveSystem.Load(folder.FullName, "population", "", c.ProvinceMap.ProvinceCount);
            var loaded = result.Campaign ?? throw new InvalidDataException($"{year} population load: {result.Warning}");
            if (!ScenarioWorldCheck.AttachMap(loaded, out var reloadError))
                throw new InvalidOperationException($"{year} population reload map: {reloadError}");
            Require(loaded.Defines.HistoricalAgeStructure == enabled && loaded.Defines.HistoricalMortalityAnnual == rate &&
                HistoricalPopulation.Active(loaded) == historical &&
                HistoricalPopulation.ExcessMortality(loaded) == HistoricalPopulation.ExcessMortality(c),
                year + " age rules and effective mortality survive save and load");
            var restored = CampaignFingerprint.Of(loaded);
            Require(restored == original && loaded.Random.State == random,
                $"{year} save restores fingerprint {original:X16} (got {restored:X16}) and RNG");
        }
        finally { folder.Delete(true); }
    }

    private static void CheckOverride(Campaign c)
    {
        var before = DemographyRulesHook.CaptureSnapshot();
        try
        {
            DemographyRulesHook.Install(DemographyRulesHook.ManagedWorkingShare, _ => 1f,
                DemographyRulesHook.ManagedMortalityFactor, DemographyRulesHook.ManagedStepCohorts);
            Require(!HistoricalPopulation.Active(c), c.ScenarioId + " custom age rules take precedence");
        }
        finally { DemographyRulesHook.RestoreSnapshot(before); }
        Require(HistoricalPopulation.Active(c), c.ScenarioId + " built-in rules restored");
    }

    // LastHouseholdReview has already added births and subtracted deaths before the age step.
    // These are head counts, calculated independently of the production share formula.
    private static void CheckCohorts()
    {
        foreach (var (births, deaths) in new[] { (0, 0), (1000, 0), (0, 1000), (1000, 1000) })
        {
            const int start = 1_000_000;
            var end = start + births - deaths;
            HistoricalPopulation.StepCohorts(end, births, deaths, .28f, .08f, 0, 0, 1.4f, 7f / 365,
                out var young, out var old, out var working);
            const double risk = 280000 * 2.5 + 640000 + 80000 * 14;
            var expectedYoung = (280000 + births - deaths * (280000 * 2.5 / risk)) / end;
            var expectedOld = (80000 - deaths * (80000 * 14 / risk)) / end;
            var expectedWorking = (640000 - deaths * (640000 / risk)) / end;
            Require(Near(young, expectedYoung) && Near(old, expectedOld) && Near(working, expectedWorking) &&
                Near(young + old + working, 1), $"three cohorts account for {births} births and {deaths} deaths exactly once");
        }
    }

    private static Nation Household(int id = 0) => new()
    {
        Id = 900000 + id, Tag = "PROBE", Stability = .7f, WarSupport = 1, WelfareSpending = 0,
        Ideology = "liberalism", DeclaredReligion = "catholic", CapitalLatitude = 0
    };

    private static ScenarioState Region(long population = 1_000_000) => new()
    {
        Population = population, YoungShare = .32f, OldShare = .08f,
        StandardOfLiving = .75f, Literacy = .2f, Urbanization = .25f,
        Stability = .7f, Radicalism = .1f
    };

    private static void Supply(Nation n, Commodity item, float amount) =>
        n.Market[item] = new MarketQuote { Commodity = item, Satisfaction = amount };

    private static void CheckRates(Campaign c)
    {
        var n = Household();
        var s = Region();
        var (birth, death, _) = HouseholdEconomy.VitalRates(c, n, s);
        var big = Region(32_000_000_000L);
        var (largeBirth, largeDeath, _) = HouseholdEconomy.VitalRates(c, n, big);
        Require(largeBirth > largeDeath && Near(largeBirth, birth) && Near(largeDeath, death),
            c.ScenarioId + " equal living conditions allow growth even past 32 billion");
        Supply(n, Commodity.Food, .05f);
        Require(HouseholdEconomy.VitalRates(c, n, s).Item2 > death, c.ScenarioId + " famine still raises mortality");
        n.Market.Clear();
        s.Buildings[BuildingKind.Hospital] = 3;
        Require(HouseholdEconomy.VitalRates(c, n, s).Item2 < death, c.ScenarioId + " supplied hospitals save lives");
        s = Region();
        s.WarDamage = .25f;
        Supply(n, Commodity.Pharmaceuticals, .40f);
        var treated = HouseholdEconomy.VitalRates(c, n, s).Item2;
        Supply(n, Commodity.Pharmaceuticals, .10f);
        var untreated = HouseholdEconomy.VitalRates(c, n, s).Item2;
        // Hold supply constant across the damage threshold to separate epidemic risk
        // from the ordinary medicine shortage and the continuous war damage term.
        s.WarDamage = .10f;
        var below = HouseholdEconomy.VitalRates(c, n, s).Item2;
        s.WarDamage = .1001f;
        var above = HouseholdEconomy.VitalRates(c, n, s).Item2;
        Require(untreated > treated && above - below > .001f,
            c.ScenarioId + " medical collapse still causes an epidemic shock");
        if (!HistoricalPopulation.Active(c)) return;
        c.Defines.HistoricalAgeStructure = false;
        var ordinary = HouseholdEconomy.VitalRates(c, n, Region()).Item2;
        c.Defines.HistoricalAgeStructure = true;
        Require(death > ordinary, c.ScenarioId + " historical mortality reaches actual household rates");
    }

    // Exercise both a full batch and its tail. No wars involve these synthetic country ids.
    private static void CheckBatch(Campaign c)
    {
        const int count = 17;
        const float interval = 7f / 365;
        var nations = new Nation[count];
        var states = new ScenarioState[count];
        var birth = new float[count];
        var death = new float[count];
        var burden = new float[count];
        var births = new long[count];
        var deaths = new long[count];
        for (int i = 0; i < count; ++i)
        {
            var n = nations[i] = Household(i);
            var s = states[i] = Region(1_000_000 + i * 412357L);
            s.YoungShare = .12f + i * .025f;
            s.OldShare = .21f - i * .01f;
            s.Literacy = i / 16f;
            s.WarDamage = i % 4 * .2f;
            if (i % 3 == 0) Supply(n, Commodity.Food, .18f);
            if (i % 5 == 0) Supply(n, Commodity.Pharmaceuticals, .12f);
            if (i % 2 == 0) s.Buildings[BuildingKind.Hospital] = 2;
        }
        var native = HouseholdEconomy.ComputeVitalRatesBatch(c, nations, states, new bool[count],
            interval, birth, death, burden, births, deaths);
        for (int i = 0; i < count; ++i)
        {
            var (b, d, oldAge) = HouseholdEconomy.VitalRates(c, nations[i], states[i]);
            long expectedBirths = (long)Math.Round(states[i].Population * (double)b * interval);
            long expectedDeaths = (long)Math.Round(states[i].Population * (double)d * interval);
            if (birth[i] != b || death[i] != d || burden[i] != oldAge ||
                births[i] != expectedBirths || deaths[i] != expectedDeaths)
                throw new InvalidOperationException($"{c.ScenarioId} vital batch at {i}: " +
                    $"rates {birth[i]:R}/{death[i]:R}/{burden[i]:R} vs {b:R}/{d:R}/{oldAge:R}, " +
                    $"counts {births[i]}/{deaths[i]} vs {expectedBirths}/{expectedDeaths}");
        }
        Console.WriteLine($"PASS population history: {c.ScenarioId} household scalar/batch match ({count} rows, native={native})");
    }

    // Diagnostic fixture only. Hold supply, politics and the era constant while iterating
    // the age equations from the extreme age pyramid in the 1619/42 observer save.
    private static void CheckStationaryHousehold(Campaign c)
    {
        var s = Region(100_000_000);
        s.YoungShare = .58f;
        s.OldShare = .02f;
        s.Literacy = .24f;
        s.StandardOfLiving = .07f;
        var n = Household();
        var rules = c.Defines;
        const float interval = 7f / 365;
        for (int week = 0; week < 20 * 52; ++week)
        {
            var (birth, death, _) = HouseholdEconomy.VitalRates(c, n, s);
            var births = (long)Math.Round(s.Population * (double)birth * interval);
            var deaths = (long)Math.Round(s.Population * (double)death * interval);
            s.Population += births - deaths;
            HistoricalPopulation.StepCohorts(s.Population, births, deaths, s.YoungShare, s.OldShare,
                rules.DemographyMaturationAnnual, rules.DemographyAgeingAnnual, rules.DemographyMortalityOldWeight,
                interval, out var young, out var old, out var working);
            if (s.Population <= 0 || !Near(young + old + working, 1) || young <= 0 || old <= 0 || working <= 0)
                throw new InvalidOperationException($"Invalid population or age shares in week {week}");
            s.YoungShare = young;
            s.OldShare = old;
        }
        Require(s.YoungShare < .58f && s.OldShare > .02f,
            $"fixed household leaves the old age-share extremes ({s.YoungShare:R}/{s.OldShare:R})");
    }

    private static void CheckTransitions(Campaign c)
    {
        float[] weights = [1f, .95f, .80f, .20f, .10f, .04f, 0f, 0, 0, 0];
        int[] duration = [0, 1820, 1820, 1820, 1456, 1092, 1092, 728, 728, 728];
        var rate = c.Defines.HistoricalMortalityAnnual;
        var day = 0;
        var random = c.Random.State;
        var n = Household();
        var s = Region();
        var originalDeath = HouseholdEconomy.VitalRates(c, n, s).Item2;
        for (int stage = 1; stage < weights.Length; ++stage)
        {
            foreach (var t in new[] { 0f, .5f, 1f })
            {
                int now = day + (int)(duration[stage] * t);
                DomesticCrisesTests.Day(c, now);
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, day, now, 0, 0));
                var expected = rate * (weights[stage - 1] * (1 - t) + weights[stage] * t);
                if (!Near(c.HistoricalEra.Transition, t) || !Near(HistoricalPopulation.ExcessMortality(c), expected) ||
                    !Near(HouseholdEconomy.VitalRates(c, n, s).Item2, originalDeath - rate + expected))
                    throw new InvalidOperationException($"Mortality curve failed in {c.HistoricalEra.Id} at {t:R}");
            }
            day += duration[stage];
        }
        Require(c.HistoricalEra.Id == "multipolar" && s.Population == 1_000_000 && c.Random.State == random,
            "all nine transitions begin, blend and finish without moving the population or drawing RNG");
    }

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.000001;
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Population history: " + detail);
        Console.WriteLine("PASS population history: " + detail);
    }
}
