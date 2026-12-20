using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

public static class LateModernEraTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Historical eras: " + detail);
        Console.WriteLine("PASS 1986: " + detail);
    }

    // Advance only the clock for threshold fixtures. SimBench runs actual unmodified days.
    private static void Week(Campaign world, int day, int year)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.GetSetMethod(true)!
            .Invoke(world, new object[] { 24L * day });
        world.Date = new GameDate(year, 1, 1);
        LateModernEra.Tick(world);
    }

    public static void Run()
    {
        try
        {
            var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
            var world = ScenarioLibrary.Create(entry, 42);
            var era = world.HistoricalEra;
            Check(era?.Id == "late_cold_war" && Availability.WorldEra(world, out var ladder) == 0 &&
                  ladder.SequenceEqual(new[]{"late_cold_war","globalisation","multipolar"}), "manifest starts on its own ladder");
            Check(EraTrace.Measure(world, null)["era"] == era.Id, "trace reports the live era");
            Check(!world.Defines.OpeningOccupationKeepsFigure, "transfers do not create replacement residents");
            foreach (var (tag, count, share) in new[]
            {
                ("IND", 792440000L, .245), ("CHN", 1070180000L, .236), ("USA", 240130000L, .746),
                ("SOV", 279000000L, .655), ("CSK", 15530000L, .692), ("YUG", 23270000L, .482)
            })
            {
                var country = world.NationByTag(tag);
                var regions = world.StatesOf(country);
                var residents = regions.Sum(r => r.Population);
                var towns = regions.Sum(r => r.Population * (double)r.Urbanization);
                Check(residents == count && country.Population == count && Math.Abs(towns / count - share) < .00001,
                    $"{tag} population and urban share before map transfer ({residents}, {towns / count:P3})");
            }
            CheckRegionalOverrides(world);

            // The economic decisions below are artificial. Keep the actual nations and their data.
            var countries = world.Nations.Where(n => !n.Landless && n.Population > 0 && n.Movement is null).ToArray();
            Check(countries.Length > 10, "populated world");
            foreach (var n in countries)
            {
                n.Literacy = 1;
                n.Technologies.Add("digital_education");
            }
            Week(world, 7, 1986);
            Check(era.SignalsMet >= 2 && era.Id == "late_cold_war", "date floor holds even with two signs");
            foreach (var n in countries) n.Literacy = .2f;
            Week(world, 735, 1988);
            Check(era.Id == "globalisation" && era.ForcedCount == 0 && era.SignalsMet == 0 &&
                era.Transition == 0 && Availability.WorldEra(world, out _) == 1, "signals persist, natural entry resets them");
            float worldRate = 1f, partnerRate = 1f;
            era.AdjustDiffusion(ref worldRate, ref partnerRate);
            Check(worldRate == .75f && partnerRate == 1, "no abrupt price jump at entry");
            Week(world, 1099, 1989);
            Check(era.Transition == .5f, "midway through the 728 day blend");

            // Small tactical fixture uses the actual save codec with this scenario's metadata.
            var rack = ExclaveSupplyTests.Rack();
            rack.ScenarioMeta = world.ScenarioMeta.Clone();
            rack.ScenarioId = "1986";
            rack.OwnWorld = true;
            Week(rack, 1099, 1989);
            rack.HistoricalEra = LateModernEra.Restore(rack, era.Clock);
            var before = CampaignFingerprint.Of(rack);
            var loaded = RoundTrip(rack);
            Check(loaded.HistoricalEra?.Clock == era.Clock && loaded.HistoricalEra.Transition == .5f,
                "save restores start, signals and blend");
            Check(CampaignFingerprint.Of(rack) == before, "export leaves authoritative world untouched");
            var old = rack.HistoricalEra;
            rack.HistoricalEra = null;
            Check(CampaignFingerprint.Of(rack) != before, "clock contributes to fingerprint");
            var legacy = RoundTrip(rack);
            Check(legacy.HistoricalEra is null, "absent state stays absent on older saves");
            rack.HistoricalEra = old;
            for (int day = 1106; day <= 1463; day += 7)
            {
                Week(loaded, day, 1989);
                Week(rack, day, 1989);
                if (loaded.HistoricalEra.Clock != rack.HistoricalEra.Clock ||
                    loaded.HistoricalEra.Transition != rack.HistoricalEra.Transition) throw new Exception("resume mismatch");
            }
            Check(loaded.HistoricalEra.Transition == 1, "52 restored weekly checks agree");
            Week(loaded, 12425, 2020);
            Check(loaded.HistoricalEra.Id == "multipolar" && loaded.HistoricalEra.ForcedCount == 1, "latest is recorded");
            Week(loaded, 13153, 2022);
            Check(loaded.HistoricalEra.Transition == 1, "last era finishes blending");
            float global = 1, partners = 1;
            loaded.HistoricalEra.AdjustDiffusion(ref global, ref partners);
            Check(global == 1f && partners == 1.15f, "partner channel changes independently");

            bool rejected = false;
            try { LateModernEra.Restore(rack, new EraClock(5, 0, 0, 0, 0)); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "bad saved index rejected");
            CheckProgressionModes(world);
        }
        finally { ScenarioHistory.UseBase(); }
        var baseline = Campaign.CreateBootstrap(42);
        Check(!LateModernEra.TrySetFreeProgression(baseline, true), "no era mode in the 2024 control");
        Check(baseline.HistoricalEra is null && EraSets.Count == 0, "return to 2024 clears historical rules");
        Check(CampaignFingerprint.Of(baseline) == Scenario2024GoldenTests.UnmappedSeed42Day0, "unchanged 2024 seed 42 opening fingerprint");
    }

    private static void CheckRegionalOverrides(Campaign world)
    {
        var country = world.NationByTag("IND");
        var states = world.StatesOf(country);
        var rows = new System.Collections.Generic.Dictionary<int, HistoryDataLoader.RegionFigures>
        {
            [states[0].MapIndex] = new() { Population = 11, Urbanisation = .2f },
            [states[1].MapIndex] = new() { Population = 1, IsWeight = true, Urbanisation = .1f, InheritedUrbanShare = true },
            [states[2].MapIndex] = new() { Population = 2, IsWeight = true, Urbanisation = .8f, InheritedUrbanShare = true },
            [states[3].MapIndex] = new() { Population = 0, IsWeight = true, Urbanisation = 0f, InheritedUrbanShare = true }
        };
        HistoricalSettlement.Apply(world, rows);
        var fixedRow = rows[states[0].MapIndex];
        Check(fixedRow.Population == 11 && fixedRow.Urbanisation == .2f && rows[states[3].MapIndex].Population == 0,
            "explicit local population, local urbanisation and zero weights survive");
        Check(rows.Values.Sum(r => r.Population) == country.Population &&
              rows[states[1].MapIndex].Population == (country.Population - 11) / 3,
            "inherited weights allocate the exact remainder");
    }

    private static void CheckProgressionModes(Campaign source)
    {
        // Use the same two nations on both sides. No research or trade, so a
        // change at the upper date limit can only come from the historical rule.
        var setup = ExclaveSupplyTests.Rack();
        setup.ScenarioMeta = source.ScenarioMeta.Clone();
        setup.ScenarioId = "1986";
        setup.OwnWorld = true;
        setup.Date = new GameDate(1986, 1, 1);
        foreach (var n in setup.Nations) n.Literacy = .2f;
        LateModernEra.Start(setup);
        var original = CampaignFingerprint.Of(setup);
        Check(setup.HistoricalEra is { FreeProgression: false }, "historical deadlines are the default");
        var historical = RoundTrip(setup);
        Check(historical.HistoricalEra is { FreeProgression: false }, "absent save field preserves historical deadlines");
        Check(LateModernEra.TrySetFreeProgression(setup, true) && CampaignFingerprint.Of(setup) != original,
            "free progression changes the authoritative fingerprint");
        Check(LateModernEra.TrySetFreeProgression(setup, false) && CampaignFingerprint.Of(setup) == original,
            "returning to historical before play restores the original fingerprint");
        Check(LateModernEra.TrySetFreeProgression(setup, true), "choose free progression");
        var free = RoundTrip(setup);
        Check(free.HistoricalEra is { FreeProgression: true }, "free choice survives a day-zero save");
        Week(historical, 6937, 2005);
        Week(free, 6937, 2005);
        Check(historical.HistoricalEra is { Id: "globalisation", ForcedCount: 1 } &&
              free.HistoricalEra is { Id: "late_cold_war", ForcedCount: 0 },
            "only historical progression advances without signals at the deadline");
        Check(!LateModernEra.TrySetFreeProgression(free, false), "cannot switch modes mid-campaign");
        // The game attaches geometry after loading the save. Use an independent
        // topology here so the two branches cannot share ownership arrays.
        free.AttachProvinceTopology(ExclaveSupplyTests.Rack().ProvinceMap);
        var resumed = RoundTrip(free);
        Week(resumed, 7301, 2006);
        Check(resumed.HistoricalEra is { Id: "late_cold_war", FreeProgression: true },
            "restoring past the deadline does not force the era");
        foreach (var n in resumed.Nations)
        {
            n.Literacy = 1;
            n.Technologies.Add("digital_education");
        }
        Week(resumed, 7308, 2006);
        Check(resumed.HistoricalEra is { Id: "globalisation", FreeProgression: true, ForcedCount: 0 },
            "real development unlocks the delayed transition");
    }

    private static Campaign RoundTrip(Campaign world)
    {
        var folder = Directory.CreateTempSubdirectory("dof-era-");
        try
        {
            SaveSystem.Save(folder.FullName, "era", world, "");
            var result = SaveSystem.Load(folder.FullName, "era", "", world.ProvinceMap.ProvinceCount);
            return result.Campaign ?? throw new InvalidDataException(result.Warning);
        }
        finally { folder.Delete(true); }
    }
}
