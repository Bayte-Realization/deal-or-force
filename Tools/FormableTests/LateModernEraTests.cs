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
            CheckJournal(world);
        }
        finally { ScenarioHistory.UseBase(); }
        var baseline = Campaign.CreateBootstrap(42);
        Check(!LateModernEra.TrySetFreeProgression(baseline, true), "no era mode in the 2024 control");
        Check(baseline.HistoricalEra is null && EraSets.Count == 0, "return to 2024 clears historical rules");
        Check(SaveSystem.CampaignSave.Capture(baseline, "").EraJournal is null,
            "a standard world adds no journal to the save");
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

    private static void CheckJournal(Campaign source)
    {
        Campaign Pilot(bool free)
        {
            var c = ExclaveSupplyTests.Rack();
            c.ScenarioMeta = source.ScenarioMeta.Clone();
            c.ScenarioId = "1986";
            c.OwnWorld = true;
            c.Date = new GameDate(1986, 1, 1);
            foreach (var country in c.Nations)
            {
                country.Technologies.Clear();
                country.Literacy = .2f;
            }
            LateModernEra.Start(c);
            if (free) LateModernEra.TrySetFreeProgression(c, true);
            return c;
        }
        var normal = Pilot(false);
        var free = Pilot(true);
        var commerce = Pilot(false);
        foreach (var country in commerce.Nations) country.Literacy = .9f;
        var deal = CampaignDiplomacy.Get(commerce, 0, 1);
        deal.TradeAgreement = true;
        deal.EmbargoByA = true;
        Week(commerce, 7, 1986);
        Check(commerce.HistoricalEra.Clock.Met == 4 &&
              commerce.HistoricalEra.JournalFor(commerce, commerce.Nations[0]).Single().ProjectId == "digital_education",
              "an embargo blocks the trade sign, an early sign does not override the first year");
        var restored = RoundTrip(commerce);
        Check(restored.HistoricalEra.CaptureJournal().Single().Society.Date.Year == 1986,
            "the first observation survives a save before the gate opens");
        foreach (var country in restored.Nations) country.Literacy = .2f;
        CampaignDiplomacy.Get(restored, 0, 1).EmbargoByA = false;
        foreach (var c in new[] { normal, free, restored }) Week(c, 6937, 2005);
        var natural = restored.HistoricalEra.CaptureJournal().Single();
        Check(natural is { Stage: "globalisation", Forced: false, Met: 6, Adoption: null } &&
              natural.Society.Date.Year == 1986 && natural.Trade.Date.Year == 2005,
            "literacy then trade at the deadline counts as a natural transition");
        Check(normal.HistoricalEra.CaptureJournal().Single() is { Forced: true, Met: 0 } &&
              free.HistoricalEra.Id == "late_cold_war" && free.HistoricalEra.CaptureJournal() is null,
            "same date, insufficient signs: the historical journal records a deadline, free mode waits");
        // The previous transition reset the clock. Three pacts and five equal
        // economies already exceed the next gate's survey caps (two and four).
        var ready = Pilot(true);
        for (int i = 2; i < 5; i++)
            ready.Nations.Add(new Nation { Id = i, Tag = "TC" + i, MapIndex = 100 + i,
                Name = "Centre " + i, Gdp = 100, Population = 1_000_000 });
        foreach (var country in ready.Nations) country.Literacy = .9f;
        for (int i = 1; i <= 3; i++) CampaignDiplomacy.Get(ready, 0, i).TradeAgreement = true;
        Week(ready, 6937, 2005);
        var almost = Pilot(true);
        foreach (var country in almost.Nations) country.Literacy = .799999f;
        var originalLanguage = Loc.Language;
        try
        {
            foreach (var c in new[] { restored, normal, free })
            {
                var before = CampaignFingerprint.Of(c);
                var random = c.Random.State;
                var view = c.Nations[0];
                foreach (var language in new[] { "english", "russian" })
                {
                    Loc.Language = language;
                    var top = c.HistoricalEra.JournalFor(c, view).First();
                    Check(top.StatusKeys.Length == top.Evidence.Length &&
                        top.StatusKeys.Count(k => k == "earned") == (c == restored ? 2 : 0) &&
                        top.StatusKeys.All(k => k is "missing" or "earned"), $"{language} earned and missing signs");
                    Check(top.ProjectId == "digital_education" && !view.HasTechnology(top.ProjectId) &&
                        !top.ProjectLabel.Contains("era.log.") && !top.Reason.Contains("era.log.") &&
                        !top.Reason.Contains("{0}") && top.Completed == (c != free) &&
                        (c == free ? top.Timing.Contains("2005") : top.Reason.Contains("2005")),
                        $"{language} shows the decision and an unlearned local project");
                    Check(!top.Country.Contains("era.story.") && top.Country == Loc.Format("era.story.open",
                        view.DisplayName, Loc.Get(TechnologyCatalog.Of(top.ProjectId).Name)) &&
                        top.Recheck(c, view)?.Id == top.ProjectId,
                        language + " separates the local offer from the world clock");
                    string causes = Loc.Format("era.log.cause_pair", Loc.Get("era.log.cause_trade"), Loc.Get("era.log.cause_literacy"));
                    if (c == normal)
                        Check(top.Reason == Loc.Format("era.log.forced", c.Date.Display(c.Calendar), 2005, 0, 2) &&
                              !top.Reason.Contains(causes), $"{language} names the deadline, not unearned signs");
                    if (c == restored)
                    {
                        Check(top.Reason == Loc.Format("era.story.path", natural.Date.Display(c.Calendar), causes,
                                Loc.Get(TechnologyCatalog.Of(top.ProjectId).Name)) &&
                            top.Reason.Contains(causes) && !top.Reason.Contains(Loc.Get("era.log.cause_adoption")),
                            $"{language} names only the earned pact and literacy signs after literacy fell");
                        var next = c.HistoricalEra.JournalFor(c, view).Single(x => !x.Completed);
                        var step = TechnologyCatalog.Of(next.ProjectId);
                        Check(step?.Id == "digital_education" && ResearchWorkspace.CanStart(c, view, step) &&
                            next.ProjectLabel == Loc.Format("era.log.step", Loc.Get(step.Name)),
                            $"{language} offers the accessible step toward the next technology");
                        Check(top.Evidence.Any(s => s.Contains("1986")) && top.Evidence.Any(s => s.Contains("2005")),
                            $"{language} displays the actual observation dates");
                        var preview = ready.HistoricalEra.JournalFor(ready, ready.Nations[0]).Single(x => !x.Completed);
                        Check(ready.HistoricalEra.SignalsMet == 0 &&
                              preview.StatusKeys.SequenceEqual(new[] { "missing", "ready", "ready" }) &&
                              preview.Evidence.Length == preview.StatusKeys.Length &&
                              preview.Reason.Contains(Loc.Get("era.log.next_check")) &&
                              preview.Evidence[1].Contains(Loc.Format("era.log.at_least", "2")) &&
                              preview.Evidence[2].Contains(Loc.Format("era.log.at_least", "4")),
                              $"{language} two live thresholds, neither banked, survey caps are lower bounds");
                        var near = almost.HistoricalEra.JournalFor(almost, almost.Nations[0]).Single();
                        Check(near.StatusKeys[2] == "missing" &&
                              near.Evidence[2].Contains(Loc.Format("era.log.below", 0.8.ToString("0.##%", Loc.InterfaceCulture))),
                              $"{language} rounding cannot make a missing literacy sign appear earned");
                    }
                    Console.WriteLine($"JOURNAL {language} {top.Heading} | {top.Reason} | {top.Timing} | {string.Join(" / ", top.Evidence)}");
                }
                Check(before == CampaignFingerprint.Of(c) && random == c.Random.State &&
                    view.Technologies.Count == 0 && view.CurrentResearch.Length == 0,
                    "reading and relocalising the chronicle never starts a project or changes the world");
            }
        }
        finally { Loc.Language = originalLanguage; }
        Week(ready, 6944, 2005);
        var recorded = ready.HistoricalEra.JournalFor(ready, ready.Nations[0]).First();
        Check(recorded.Completed && recorded.StatusKeys.SequenceEqual(new[] { "missing", "earned", "earned" }),
            "both thresholds become earned only at the next weekly check");

        restored.AttachProvinceTopology(ExclaveSupplyTests.Rack().ProvinceMap);
        var reopened = RoundTrip(restored);
        Check(reopened.HistoricalEra.CaptureJournal().Single() == natural, "a closed transition is saved with its evidence");
        var legacy = SaveSystem.CampaignSave.Capture(restored, "");
        legacy.EraJournal = null;
        var old = legacy.Restore();
        var older = old.HistoricalEra.JournalFor(old, old.Nations[0]).First();
        Check(older.Completed && older.Evidence.Length == 0 && older.StatusKeys.Length == 0 && older.Reason == Loc.Get("era.log.old") &&
            CampaignFingerprint.Of(old) == CampaignFingerprint.Of(reopened), "no fabricated evidence for older saves");
        legacy.EraJournal = Enumerable.Repeat(natural, 4).ToArray();
        Check(legacy.Restore().HistoricalEra.CaptureJournal() is null, "reject an oversized journal without changing the clock");

        var led = Pilot(true);
        led.Nations[1].Technologies.Add("digital_education");
        Week(led, 7, 1986);
        var lead = led.HistoricalEra.CaptureJournal().Single().Adoption;
        Check(lead.Leader == led.Nations[1].Name && lead.Value == .5 &&
              led.HistoricalEra.JournalFor(led, led.Nations[1]).Single().ProjectId.Length == 0,
            "largest adopting economy is recorded but its known discovery needs no link");
        for (int day = 14; day <= 700; day += 7) Week(led, day, 1986);
        Check(led.HistoricalEra.CaptureJournal().Length == 1, "repeated weeks do not grow the journal");

        led.Nations[1].Name = "Later country name";
        CampaignDiplomacy.Get(led, 0, 1).TradeAgreement = true;
        Week(led, 707, 2005);
        var ledChapter = led.HistoricalEra.JournalFor(led, led.Nations[0]).First();
        Check(ledChapter.Reason.Contains(Loc.Get("era.log.cause_adoption")) &&
            ledChapter.Reason.Contains(Loc.Get(lead.Leader)) &&
            ledChapter.Reason.Contains(lead.Date.Display(led.Calendar)) &&
            !ledChapter.Reason.Contains(led.Nations[1].Name) &&
            ledChapter.Evidence.Any(x => x.Contains(Loc.Get(TechnologyCatalog.Of("digital_education").Name))),
            "the recorded largest adopting economy and observation date survive later changes");
        var ledReload = RoundTrip(led);
        Check(ledReload.HistoricalEra.JournalFor(ledReload, ledReload.Nations[0]).First().Reason == ledChapter.Reason,
            "the same observed reason is read after a real save and load");

        var full = ExclaveSupplyTests.Rack();
        full.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = "confessional" };
        full.ScenarioFlags = new System.Collections.Generic.HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        full.Defines.HistoricalAdoptionShare = .6f;
        foreach (var n in full.Nations) n.Literacy = 1;
        full.Nations[0].Technologies.Add("estates_fiscal_compact");
        LateModernEra.Start(full);
        Week(full, 7, 1644);
        var opening = full.HistoricalEra.JournalFor(full, full.Nations[0]).Single();
        Check(opening.StatusKeys.Length == opening.Evidence.Length &&
              opening.StatusKeys.SequenceEqual(new[] { "note", "missing", "missing", "missing" }),
            "the observation window is a note, not a fourth sign");
        Check(full.HistoricalEra.Clock.Met == 0 && full.HistoricalEra.CaptureJournal() is null,
            "the continuous campaign starts observing five years before its floor");
        Week(full, 14, 1645);
        Check(full.HistoricalEra.Clock.Met == 4, "the scenario adoption threshold applies to GDP share");
        CampaignDiplomacy.Get(full, 0, 1).TradeAgreement = true;
        for (int i = 1; i < LateModernEra.StageCount; i++) Week(full, 14 + 7 * i, 2200);
        Check(full.HistoricalEra.Id == "multipolar" && full.HistoricalEra.CaptureJournal().Length == 9 &&
              full.HistoricalEra.JournalFor(full, full.Nations[0]).Count == 9,
            "all nine transitions fit, the final era has no invented gate");
        CheckJournalAccess(Pilot(false));

        // Use the real historical catalogue. The pilot has no early-modern projects.
        var start = ScenarioLibrary.Discover([], null, includeUnlisted: true).Single(e => e.Id == "1619");
        var historical = ScenarioLibrary.Create(start, 42);
        var scholar = historical.Nations.First(n => !n.Landless && n.Population > 0 && n.Movement is null);
        scholar.Technologies.Clear();
        scholar.CurrentResearch = "";
        var initial = historical.HistoricalEra.JournalFor(historical, scholar).Single();
        Check(ResearchWorkspace.CanStart(historical, scholar, TechnologyCatalog.Of(initial.ProjectId)) &&
            !ResearchWorkspace.CanStart(historical, scholar, TechnologyCatalog.Of("estates_fiscal_compact")) &&
            scholar.Technologies.Count == 0, "continuous history opens a prerequisite from its own catalogue");
    }

    private static void CheckJournalAccess(Campaign world)
    {
        // The second chapter points to a marker that depends on the first.
        Week(world, 7, 2005);
        var reader = world.Nations[0];
        var first = TechnologyCatalog.Of("digital_education");
        var second = TechnologyCatalog.Of("digital_government");
        EraChapterText Next() => world.HistoricalEra.JournalFor(world, reader).Single(x => !x.Completed);
        var prior = second.Gate;
        var needs = second.Requires.ToArray();
        try
        {
            reader.ResearchProgress[first.Id] = 17;
            CheckJournalGovernment(world, second, first);
            second.Requires.Clear();
            second.Gate = new AvailabilityRule { RequiresTechnologies = new[] { first.Id } };
            var fp = CampaignFingerprint.Of(world);
            var rng = world.Random.State;
            Check(Next().ProjectId == first.Id && reader.ResearchProgress[first.Id] == 17 &&
                fp == CampaignFingerprint.Of(world) && rng == world.Random.State && reader.CurrentResearch.Length == 0,
                "a catalogue gate offers an unlearned step without spending progress or changing the world");
            second.Gate = new AvailabilityRule { Enabled = false };
            Check(Next().ProjectId.Length == 0, "an unavailable mod project has no dead link");
            second.Gate = null;
            second.Requires.Add(second.Id);
            Check(Next().ProjectId.Length == 0, "a cyclic prerequisite cannot trap the journal");
        }
        finally
        {
            second.Gate = prior;
            second.Requires.Clear();
            second.Requires.AddRange(needs);
        }
        reader.CurrentResearch = first.Id;
        Check(Next().ProjectId.Length == 0, "the current project is not advertised as a new choice");
        reader.CurrentResearch = "";
        reader.Technologies.Add(first.Id);
        Check(Next().ProjectId == second.Id && !reader.HasTechnology(second.Id),
            "after local discovery the next available step is the marker itself");
        world.SetFeature("research", false);
        Check(Next().ProjectId.Length == 0, "a disabled research feature has no action");
    }

    private static void CheckJournalGovernment(Campaign world, TechnologyDefinition target, TechnologyDefinition prerequisite)
    {
        var reader = world.Nations[0];
        var priorGovernment = reader.Government;
        var priorRule = target.Gate;
        var language = Loc.Language;
        var errors = new System.Collections.Generic.List<string>();
        AvailabilityRule Rule(string json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return new AvailabilityRule { Trigger = ScriptedTrigger.Parse(doc.RootElement, "era test", errors) };
        }
        EraChapterText Next() => world.HistoricalEra.JournalFor(world, reader).Single(row => !row.Completed);
        var openToRepublic = Rule("""{"governments":["parliamentary_republic"]}""");
        openToRepublic.RequiresTechnologies = new[] { prerequisite.Id };
        var otherCondition = Rule("""{"governments":["parliamentary_republic"],"tags":["OTHER"]}""");
        Check(errors.Count == 0, "valid government and country conditions");
        var before = CampaignFingerprint.Of(world);
        var random = world.Random.State;
        try
        {
            foreach (var lang in new[] { "english", "russian" })
            {
                Loc.Language = lang;
                target.Gate = openToRepublic;
                reader.Government = "parliamentary_republic";
                var hint = Next();
                Check(hint.ProjectId == prerequisite.Id && hint.Recheck(world, reader) == prerequisite &&
                    hint.Country == Loc.Format("era.story.via", reader.DisplayName, Loc.Get(target.Name), Loc.Get(prerequisite.Name)),
                    lang + " names the reachable first step and its goal");
                reader.Government = "absolute_monarchy";
                var blocked = Next();
                Check(ResearchWorkspace.CanStart(world, reader, prerequisite) &&
                    Availability.Verdict(world, reader, target, out _) == AvailabilityVerdict.NeedsTechnology &&
                    hint.Recheck(world, reader) is null && blocked.ProjectId.Length == 0 &&
                    blocked.Country == Loc.Format("era.story.government", reader.DisplayName, Loc.Get(target.Name)) &&
                    !blocked.Country.Contains("era.story."),
                    lang + " government change cancels a stale link even when that step is still available");
                reader.Government = "parliamentary_republic";
                Check(Next().ProjectId == prerequisite.Id && hint.Recheck(world, reader) == prerequisite,
                    lang + " changing back restores a valid link in the same week");
                target.Gate = otherCondition;
                var restricted = Next();
                Check(restricted.ProjectId.Length == 0 && !restricted.Country.Contains("OTHER") &&
                    restricted.Country != blocked.Country && !ResearchWorkspace.CanStart(world, reader, target),
                    lang + " meeting the government condition does not clear unrelated restrictions");
                target.Gate = new AvailabilityRule { Enabled = false };
                var locked = Next();
                Check(target.Requires.Contains(prerequisite.Id) && !reader.HasTechnology(prerequisite.Id) &&
                    locked.ProjectId.Length == 0 && locked.Country.Contains(Loc.Get("This is disabled by the scenario.")),
                    lang + " a closed scenario names the lock even when a prerequisite is also missing");
            }
        }
        finally
        {
            target.Gate = priorRule;
            reader.Government = priorGovernment;
            Loc.Language = language;
        }
        Check(CampaignFingerprint.Of(world) == before && world.Random.State == random &&
            reader.ResearchProgress[prerequisite.Id] == 17 && !reader.HasTechnology(prerequisite.Id) &&
            !reader.HasTechnology(target.Id), "no clock, investment, discovery or RNG change on inspection");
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
