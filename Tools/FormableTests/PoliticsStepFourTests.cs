using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 4 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.1, I.7-I.9 and Part
/// III): the popularity of ideologies with memory. Every country keeps a share for each ideology,
/// filled from today's PoliticalMood.Shares and then reviewed weekly on its own day: pulled towards
/// what its regions call for, bent by the ideologies' drivers, pushed by public lines of the
/// chronicle. The arrays are written in Campaign.PartyIdeologyOrder and put back in order by id.
/// </summary>
public static class PoliticsStepFourTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("politics step 4: " + label);
        Console.WriteLine("PASS politics step 4: " + label);
    }

    private static readonly string[] NewValues = { "unemployment", "urbanisation", "debt_ratio", "war_lost_recent", "occupied_share" };

    [TestSuite("--popularity-only", Order = 2936, IncludeInDefaultRun = true,
        Description = "Popularity of ideologies: the five new values a trigger reads (unemployment, urbanisation, debt_ratio, war_lost_recent, occupied_share), the drivers and shocks of the base data, migration from PoliticalMood.Shares (the first week within 0.02), the invariants every day of a mapped run, the arrays put in order by id, and a save that comes back the same world.")]
    public static void RunPopularity()
    {
        try
        {
            Values();
            Data();
            Migration();
            Order();
            Running();
        }
        finally
        {
            IdeologyCatalog.ResetCatalog();
        }
    }

    [TestSuite("--popularity-drivers-only", Order = 2937, IncludeInDefaultRun = true,
        Description = "Popularity of ideologies, metamorphic against a control with the same seed: ten points of unemployment raise the left, a lost war raises nationalism, an inflation shock raises the ideologies that read inflation and only in that country, a public line of the chronicle pushes its ideologies (one lookup, no garbage), a general strike lands in the country struck and never in the movement, and the ablation (a response of 1e9 days) freezes it.")]
    public static void RunDrivers()
    {
        Unemployment();
        LostWar();
        Inflation();
        Chronicle();
        StrikeLands();
        Ablation();
    }

    [TestSuite("--popularity-pass-only", Order = 2938, IncludeInDefaultRun = true,
        Description = "The Parties pass: the 13th SimulationPass right after PoliticalMood, the same rules for the player, its switch, no garbage and its time on a still world, the fingerprint (shares to 0.001, nothing before the first review), the retired forget it, and the read-only bar in the dossier's Society tab with its English and Russian text.")]
    public static void RunPass()
    {
        Pass();
        Fingerprint();
        Interface();
    }

    // ---- the values --------------------------------------------------------------------------

    private static void Values()
    {
        foreach (var key in NewValues)
        {
            Check(ScriptedValues.IsReadable(key) && ScriptedValues.IsReadOnly(key) && !ScriptedEffects.IsKnown(key),
                $"`{key}` is a value a condition reads and no effect writes");
            Check(ScriptVocabulary.Condition(key) is not null, $"`{key}` is in the vocabulary of conditions");
        }
        var problems = new List<string>();
        IdeologyCatalog.Validate(System.Text.Json.JsonDocument.Parse("""
            { "probe": { "economic": 0, "authority": 0, "drivers": [ { "value": "unemploymnet", "above": 0.1, "push": 0.1 } ] } }
            """).RootElement, problems);
        Check(problems.Count == 1 && problems[0].Contains("Did you mean `unemployment`"),
            $"a driver with a misspelt new value is an error with the nearest name ({string.Join(" | ", problems)})");

        var c = Campaign.CreateBootstrap(4);
        var living = c.Nations.Where(n => n.Population > 0 && n.Movement is null).ToList();
        foreach (var n in living)
        {
            var read = NewValues.ToDictionary(k => k, k => ScriptedValues.TryRead(c, n, k, out var v) ? v : float.NaN);
            if (!(read["unemployment"] is >= 0f and <= 1f && read["urbanisation"] is >= 0f and <= 1f &&
                  float.IsFinite(read["debt_ratio"]) && read["debt_ratio"] >= 0f &&
                  read["war_lost_recent"] is >= 0f and <= 1f && read["occupied_share"] is >= 0f and <= 1f))
                Check(false, $"{n.Tag}: the five values in range ({string.Join(", ", read.Select(p => $"{p.Key} {p.Value}"))})");
        }
        Check(true, $"the five values are in range for all {living.Count} countries");

        // The readers the weekly review uses give exactly what a trigger reads.
        var keys = PartyPolitics.DriverValues.Concat(NewValues).Concat(new[] { "credit_confidence", "brain_drain", "tax_rate", "war_support", "public_debt", "gdp" }).Distinct().ToList();
        var mismatches = 0;
        foreach (var key in keys)
        {
            var reader = PartyPolitics.ReaderOf(key);
            foreach (var n in living)
            {
                var trigger = ScriptedValues.TryRead(c, n, key, out var v) ? v : 0f;
                if (BitConverter.SingleToInt32Bits(reader(c, n)) != BitConverter.SingleToInt32Bits(trigger)) mismatches++;
            }
        }
        Check(mismatches == 0, $"the review's readers give the trigger's number bit for bit, {keys.Count} values x {living.Count} countries ({mismatches} differ)");
        // And the three the review sums in its own walk over the regions, as the review reads them.
        CheckReviewValues(c, living, "at the start");

        // unemployment: one minus the people-weighted employment of the regions.
        var x = living.First(n => c.StatesOf(n).Count(r => r.Population > 0) >= 2);
        var regions = c.StatesOf(x).Where(r => r.Population > 0).ToArray();
        foreach (var r in regions) r.EmploymentTarget = 0.95f;
        regions[0].EmploymentTarget = 0.55f;
        var people = regions.Sum(r => (double)r.Population);
        var expected = (float)(regions[0].Population * 0.40 / people + 0.05);
        Check(MathF.Abs(CountryConditions.Unemployment(c, x) - expected) < 1e-4f,
            $"unemployment is the people-weighted share without work ({CountryConditions.Unemployment(c, x):0.0000} = {expected:0.0000})");
        // occupied_share: the people of the regions another country holds.
        regions[0].HeldById = living.First(n => n.Id != x.Id).Id;
        Check(MathF.Abs(CountryConditions.OccupiedShare(c, x) - (float)(regions[0].Population / people)) < 1e-5f,
            "occupied_share is the people of the regions another country holds");
        CheckReviewValues(c, new List<Nation> { x }, "with a region out of work and held by another country");
        regions[0].HeldById = -1;
        Check(CountryConditions.OccupiedShare(c, x) == 0f, "and 0 when nobody holds any");
        // war_lost_recent: 1 for two years after a peace signed as a loser, its allies too, then fading.
        var winner = living.First(n => n.Id != x.Id);
        var ally = living.First(n => n.Id != x.Id && n.Id != winner.Id);
        Check(CountryConditions.WarLostRecent(c, x) == 0f, $"{x.Tag} has lost no war at the start");
        var war = new StrategicWar { Id = 990001, Name = "probe war", AttackerId = winner.Id, DefenderId = x.Id, StartedDay = c.ElapsedDays - 200,
            Ended = true, EndedDay = c.ElapsedDays, WinnerId = winner.Id };
        war.DefenderAllies.Add(ally.Id);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        Check(CountryConditions.WarLostRecent(c, x) == 1f && CountryConditions.WarLostRecent(c, ally) == 1f &&
              CountryConditions.WarLostRecent(c, winner) == 0f, "the loser and its ally read 1 the day of the peace, the winner 0");
        var day = c.ElapsedDays;
        SetDay(c, day + c.Defines.WarLostRecentDays + c.Defines.WarLostFadeDays / 2);
        Check(MathF.Abs(CountryConditions.WarLostRecent(c, x) - 0.5f) < 0.01f, $"half faded halfway through the fade ({CountryConditions.WarLostRecent(c, x):0.000})");
        SetDay(c, day + c.Defines.WarLostRecentDays + c.Defines.WarLostFadeDays + 1);
        Check(CountryConditions.WarLostRecent(c, x) == 0f, "and 0 once it has faded");
    }

    private static void CheckReviewValues(Campaign c, List<Nation> nations, string when)
    {
        var differ = new List<string>();
        var count = 0;
        foreach (var n in nations)
            foreach (var (key, value) in PartyPolitics.ReviewValuesOf(c, n))
            {
                count++;
                var trigger = ScriptedValues.TryRead(c, n, key, out var v) && float.IsFinite(v) ? v : 0f;
                if (BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(trigger)) differ.Add($"{n.Tag} {key} {value} vs {trigger}");
            }
        Check(count > 0 && differ.Count == 0,
            $"{when}: the values the weekly review reads (three summed in its own walk over the regions) are the trigger's, bit for bit, {count} readings ({string.Join(", ", differ.Take(3))})");
    }

    private static void Data()
    {
        var errors = new List<string>();
        IdeologyCatalog.ResetCatalog(errors);
        Check(errors.Count == 0, $"the base ideologies load without a complaint ({string.Join(" | ", errors.Take(3))})");
        var recorded = RecordedKinds();
        Check(recorded.Count > 100, $"the kinds of chronicle line the code records are found ({recorded.Count})");
        foreach (var ideology in IdeologyCatalog.All)
        {
            Check(ideology.Drivers.Count > 0 && ideology.Drivers.All(d => ScriptedValues.IsReadable(d.Value) && d.Span > 0f && d.Push != 0f),
                $"{ideology.Id}: {ideology.Drivers.Count} driver(s), each a value a country has ({string.Join(", ", ideology.Drivers.Select(d => d.Value))})");
            Check(ideology.Shocks.Count > 0 && ideology.Shocks.All(s => recorded.Contains(s.Kind)),
                $"{ideology.Id}: {ideology.Shocks.Count} shock(s), each a kind of line the code records ({string.Join(", ", ideology.Shocks.Select(s => s.Kind + (s.AtTarget ? "@target" : "")))})");
        }
        var nationalism = IdeologyCatalog.Of("nationalism");
        Check(nationalism.Drivers.Select(d => d.Value).SequenceEqual(new[] { "war_lost_recent", "occupied_share", "unemployment" }) &&
              nationalism.Shocks.Any(s => s is { Kind: "war_started", AtTarget: true, Amount: 0.03f }),
            "nationalism carries the design's example: a lost war, occupation and unemployment, war_started@target 0.03");
        Check(PartyPolitics.ShockKinds.ToHashSet().SetEquals(IdeologyCatalog.All.SelectMany(i => i.Shocks).Select(s => s.Kind)),
            $"the chronicle's table holds exactly the kinds the ideologies answer ({PartyPolitics.ShockKinds.Count})");
        var defines = new Defines();
        Check(defines.PopularityResponseDays == 140f && defines.PopularityFloor == 0.005f && defines.ShockKeep == 0.75f &&
              defines.PopularityReviewDays == 7 && defines.WarLostRecentDays == 730 && defines.WarLostFadeDays == 730,
            "the compiled defines are the design's (140 days, floor 0.005, keep 0.75, a week)");
        var loaded = Campaign.CreateBootstrap(6).Defines;
        Check(loaded.PopularityResponseDays == defines.PopularityResponseDays && loaded.PopularityFloor == defines.PopularityFloor &&
              loaded.ShockKeep == defines.ShockKeep && loaded.PopularityReviewDays == defines.PopularityReviewDays,
            "common/defines/80_parties.json says the same");
    }

    // ---- migration ------------------------------------------------------------------------------

    private static void Migration()
    {
        var c = Campaign.CreateBootstrap(5);
        Check(c.Nations.All(n => n.Parties is null) && c.PartyIdeologyOrder is null,
            "a campaign before its first day, like a save from before the parties, has no popularity and no order");
        Check(CampaignFingerprint.Of(c) == CampaignFingerprint.Of(c, true, parties: false),
            "and its fingerprint is the one it had before the parties existed");
        var living = c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null).ToList();
        var old = living.ToDictionary(n => n.Id, n => PoliticalMood.Shares(c, n).ToDictionary(s => s.Ideology, s => s.Share));
        var d0 = c.ElapsedDays;
        PartyPolitics.Tick(c);
        Check(c.PartyIdeologyOrder is { } order && order.SequenceEqual(IdeologyCatalog.All.Select(i => i.Id)),
            "the first pass writes the order: the catalogue's ids");
        var today = living.Where(n => (d0 + n.Id) % 7 == 0).ToList();
        Check(today.Count > 20 && today.All(n => n.Parties is { Initialized: true } s && s.LastReviewDay == d0 && s.Shock.All(v => v == 0f)) &&
              living.Except(today).All(n => n.Parties is null),
            $"the first day fills the {today.Count} countries whose day it is, with no push, and leaves the rest for theirs (I.7: the first review fills it)");
        var filledOn = new Dictionary<int, int>();
        foreach (var n in today) filledOn[n.Id] = d0;
        for (var day = 1; day < 7; day++)
        {
            SetDay(c, d0 + day);
            PartyPolitics.Tick(c);
            foreach (var n in living)
                if (n.Parties is { Initialized: true } && !filledOn.ContainsKey(n.Id)) filledOn[n.Id] = c.ElapsedDays;
        }
        Check(living.All(n => filledOn.TryGetValue(n.Id, out var on) && (on + n.Id) % 7 == 0),
            $"by the end of the first week each of the {living.Count} countries is filled, each on its own day");
        Check(c.Nations.Where(n => n.Movement is not null || n.Population <= 0).All(n => n.Parties is null),
            "movements and countries without people are left alone");
        var floor = c.Defines.PopularityFloor;
        var first = Deviation(c, living, old);
        // Raising the smallest shares to the floor takes what they gain from the rest in proportion:
        // at most a few times the floor from the largest share.
        Check(first <= 0.015f, $"the fill is today's PoliticalMood.Shares, raised to the floor (max {first:0.0000})");
        Check(living.All(n => Sound(n.Parties.Popularity, floor)), "the sum is 1 and no share is below the floor");

        var reviewed = new Dictionary<int, int>();
        for (var day = 7; day < 14; day++)
        {
            SetDay(c, d0 + day);
            PartyPolitics.Tick(c);
            foreach (var n in living)
                if (n.Parties.LastReviewDay == c.ElapsedDays) reviewed[n.Id] = reviewed.GetValueOrDefault(n.Id) + 1;
        }
        Check(living.All(n => reviewed.GetValueOrDefault(n.Id) == 1 && (n.Parties.LastReviewDay + n.Id) % 7 == 0),
            "in the next week each country is reviewed exactly once, on its own day, (day + id) % 7 == 0");
        var week = Deviation(c, living, old);
        Check(week <= 0.02f, $"after its first week every share is within 0.02 of the old Shares (max {week:0.0000})");
        Check(living.All(n => Sound(n.Parties.Popularity, floor)), "still summing to 1 above the floor");
    }

    private static float Deviation(Campaign c, List<Nation> nations, Dictionary<int, Dictionary<string, float>> old)
    {
        var worst = 0f;
        foreach (var n in nations)
            foreach (var (ideology, share) in old[n.Id])
                worst = MathF.Max(worst, MathF.Abs(PartyPolitics.PopularityOf(c, n, ideology) - share));
        return worst;
    }

    private static bool Sound(float[] p, float floor)
    {
        if (p is null) return false;
        double sum = 0;
        foreach (var v in p)
        {
            if (!float.IsFinite(v) || v < floor - 1e-6f) return false;
            sum += v;
        }
        return Math.Abs(sum - 1) <= 1e-4;
    }

    // ---- the order ------------------------------------------------------------------------------

    private static void Order()
    {
        var c = Campaign.CreateBootstrap(8);
        FillWeek(c);
        var ids = c.PartyIdeologyOrder;
        var n = c.ActiveNations.First(x => x.Parties is { Initialized: true });
        var before = (float[])n.Parties.Popularity.Clone();

        // A save written in another order: every value comes back to its ideology, bit for bit.
        var reversed = Enumerable.Reverse(ids).ToArray();
        foreach (var x in c.Nations.Where(x => x.Parties is { Initialized: true }))
        { Array.Reverse(x.Parties.Popularity); Array.Reverse(x.Parties.Shock); }
        PartyPolitics.AfterLoad(c, reversed);
        Check(c.PartyIdeologyOrder.SequenceEqual(ids) && n.Parties.Popularity.Select(BitConverter.SingleToInt32Bits)
                  .SequenceEqual(before.Select(BitConverter.SingleToInt32Bits)),
            "arrays saved in another order are put back by id, bit for bit");

        // An ideology the save had and the catalogue has not: its share goes to the rest in proportion.
        var ghost = ids.Append("ghost_creed").ToArray();
        foreach (var x in c.Nations.Where(x => x.Parties is { Initialized: true }))
        {
            x.Parties.Popularity = x.Parties.Popularity.Select(v => v * 0.8f).Append(0.2f).ToArray();
            x.Parties.Shock = x.Parties.Shock.Append(0.05f).ToArray();
        }
        PartyPolitics.AfterLoad(c, ghost);
        var spread = n.Parties.Popularity.Zip(before, (now, was) => MathF.Abs(now - was)).Max();
        Check(n.Parties.Popularity.Length == ids.Length && spread < 1e-5f && Sound(n.Parties.Popularity, c.Defines.PopularityFloor),
            $"a share whose ideology is gone is shared out in proportion (back within {spread:0.0000000} of the original)");

        // An ideology the catalogue has and the save had not: it starts at the floor.
        var missing = ids.Where(id => id != "agrarianism").ToArray();
        var index = Array.IndexOf(ids, "agrarianism");
        foreach (var x in c.Nations.Where(x => x.Parties is { Initialized: true }))
        {
            x.Parties.Popularity = x.Parties.Popularity.Where((_, i) => i != index).ToArray();
            x.Parties.Shock = x.Parties.Shock.Where((_, i) => i != index).ToArray();
        }
        PartyPolitics.AfterLoad(c, missing);
        Check(n.Parties.Popularity.Length == ids.Length && Sound(n.Parties.Popularity, c.Defines.PopularityFloor) &&
              MathF.Abs(n.Parties.Popularity[index] - c.Defines.PopularityFloor) < 1e-6f,
            "an ideology new to the save starts at the floor and the rest still sum to 1");

        // A mod adds an ideology during play: the next pass puts the arrays in order, and the new one
        // comes up from the floor towards what the people want of it.
        var errors = new List<string>();
        IdeologyCatalog.Merge("""
            { "step4_probe_creed": { "name": "Probe creed", "economic": 0.30, "authority": 0.15, "order": 25,
              "drivers": [ { "value": "stability", "above": 0.0, "span": 1.0, "push": 0.1 } ],
              "shocks": { "state_visit": 0.01 } } }
            """, errors);
        Check(errors.Count == 0 && IdeologyCatalog.Knows("step4_probe_creed"), "a mod's ideology without any party data merges");
        var probeIndex = IdeologyCatalog.All.ToList().FindIndex(i => i.Id == "step4_probe_creed");
        var d0 = c.ElapsedDays;
        PartyPolitics.Tick(c);
        Check(c.PartyIdeologyOrder.Length == ids.Length + 1 && c.PartyIdeologyOrder[probeIndex] == "step4_probe_creed" &&
              c.Nations.Where(x => x.Parties is { Initialized: true }).All(x => x.Parties.Popularity.Length == ids.Length + 1 &&
                  MathF.Abs(x.Parties.Popularity[probeIndex] - c.Defines.PopularityFloor) < 1e-6f),
            "the next pass puts every country's arrays in the new order, the new ideology at the floor");
        for (var day = 1; day <= 70; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        var risen = c.Nations.Count(x => x.Parties is { Initialized: true } && x.Parties.Popularity[probeIndex] > 0.02f);
        Check(risen > 20, $"ten weeks later it has a following in {risen} countries");
        IdeologyCatalog.ResetCatalog();
        PartyPolitics.Tick(c);
        Check(c.PartyIdeologyOrder.SequenceEqual(ids) && c.Nations.Where(x => x.Parties is { Initialized: true })
                  .All(x => Sound(x.Parties.Popularity, c.Defines.PopularityFloor)),
            "taking the mod away puts the arrays back, the creed's share spread over the rest, without an exception");
    }

    // ---- the save file ------------------------------------------------------------------------------

    /// <summary>
    /// Through the real save file: a world no review has reached comes back with no order and no
    /// popularity, the fingerprint it was written with; a world that has run comes back with both,
    /// every country's shares bit for bit.
    /// </summary>
    private static void FileRoundTrip(Campaign c, string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-popularity-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fresh = c.PartyIdeologyOrder is null;
            var before = CampaignFingerprint.Of(c);
            SaveSystem.Save(folder, name, c, "tests");
            var loaded = SaveSystem.Load(folder, name, "tests");
            Check(loaded.Success, $"{name}: the save file loads ({loaded.Warning})");
            var b = loaded.Campaign;
            if (fresh)
            {
                Check(b.PartyIdeologyOrder is null && b.Nations.All(n => n.Parties is null) && CampaignFingerprint.Of(b) == before,
                    $"{name}: a world no review has reached is read back as written: no order, no popularity, the same fingerprint");
                return;
            }
            var same = c.Nations.All(n =>
                (n.Parties is null) == (b.NationById(n.Id).Parties is null) &&
                (n.Parties is null || n.Parties.Popularity.Select(BitConverter.SingleToInt32Bits)
                    .SequenceEqual(b.NationById(n.Id).Parties.Popularity.Select(BitConverter.SingleToInt32Bits))));
            Check(same && b.PartyIdeologyOrder.SequenceEqual(c.PartyIdeologyOrder) && CampaignFingerprint.Of(b) == before,
                $"{name}: a world that has run is read back with its order and every country's popularity bit for bit");
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    // ---- a mapped run ------------------------------------------------------------------------------

    private static void Running()
    {
        var c = Mapped(1);
        FileRoundTrip(c, "before the first day");
        var floor = c.Defines.PopularityFloor;
        var bad = new List<string>();
        byte[] snapshot = null;
        HashSet<int> fromTheStart = null, aliveOnDayOne = null;
        Dictionary<int, float[]> atSave = null;
        ulong printAtSave = 0, unbrokenAt40 = 0, unbrokenAt40Bare = 0;
        PartyPolitics.ResetShockTallies();
        for (var day = 1; day <= 50; day++)
        {
            c.TickDay();
            if (c.SimulationFault.Length > 0) Check(false, $"day {day} runs ({c.SimulationFault})");
            // The first week fills each country on its own day; from the eighth every one that lived on
            // the first has it.
            static bool Living(Nation n) => n.Population > 0 && n.Movement is null;
            if (day == 1) aliveOnDayOne = c.ActiveNations.Where(Living).Select(n => n.Id).ToHashSet();
            if (day == 8)
            {
                fromTheStart = c.ActiveNations.Where(n => n.Parties is { Initialized: true }).Select(n => n.Id).ToHashSet();
                foreach (var n in c.ActiveNations.Where(n => Living(n) && aliveOnDayOne.Contains(n.Id) && !fromTheStart.Contains(n.Id)))
                    bad.Add($"day 8 {n.Tag}: not filled in the first week");
            }
            foreach (var n in c.ActiveNations)
            {
                if (n.Population <= 0 || n.Movement is not null) continue;
                if (n.Parties is not { Initialized: true } s)
                {
                    // A country that came into the world since is filled on its own day.
                    if (day >= 8 && fromTheStart.Contains(n.Id)) bad.Add($"day {day} {n.Tag}: no longer filled");
                    continue;
                }
                if (!Sound(s.Popularity, floor)) bad.Add($"day {day} {n.Tag}: sum {s.Popularity.Sum()} min {s.Popularity.Min()}");
                if (s.Shock.Any(v => !float.IsFinite(v))) bad.Add($"day {day} {n.Tag}: a push is not a number");
            }
            if (day == 25)
            {
                FileRoundTrip(c, "day 25");
                snapshot = SaveSystem.ExportNetworkSnapshot(c, "step4");
                atSave = c.Nations.ToDictionary(n => n.Id, n => n.Parties?.Popularity is { } p ? (float[])p.Clone() : null);
                printAtSave = CampaignFingerprint.Of(c);
            }
            if (day == 40)
            {
                unbrokenAt40 = CampaignFingerprint.Of(c);
                unbrokenAt40Bare = CampaignFingerprint.Of(c, true, parties: false);
            }
        }
        Check(bad.Count == 0, $"every day of 50: every country filled, its shares summing to 1 above the floor ({string.Join(" | ", bad.Take(4))})");
        var offDay = c.ActiveNations.Where(n => fromTheStart.Contains(n.Id) && n.Population > 0 && n.Movement is null && n.Parties is { Initialized: true })
            .Where(n => (n.Parties.LastReviewDay + n.Id) % c.Defines.PopularityReviewDays != 0 || c.ElapsedDays - n.Parties.LastReviewDay >= 7)
            .Select(n => $"{n.Tag}#{n.Id} last {n.Parties.LastReviewDay} today {c.ElapsedDays}").ToList();
        Check(fromTheStart.Count > 200 && offDay.Count == 0,
            $"each of the {fromTheStart.Count} countries filled in the first week was last reviewed on its own day, within the week ({string.Join(", ", offDay.Take(5))})");
        Check(PartyPolitics.ShocksApplied > 0, $"the chronicle has pushed popularity ({PartyPolitics.ShocksApplied} pushes so far in this process)");
        // Where the answers of the data went in fifty days: an answer whose pushes all fell on a
        // movement names a side that is never reviewed, and moves nothing (general_strike, once).
        var tallies = PartyPolitics.ShockTallies();
        Console.WriteLine("INFO politics step 4: pushes in fifty days by answer (landed/on a movement/on no reviewed country): " +
                          string.Join(", ", tallies.Where(t => t.Landed + t.OnMovement + t.Unreviewed > 0)
                              .Select(t => $"{t.Ideology}:{t.Key} {t.Landed}/{t.OnMovement}/{t.Unreviewed}")));
        var neverLands = tallies.Where(t => t.OnMovement > 0 && t.Landed == 0).Select(t => $"{t.Ideology}:{t.Key} on a movement {t.OnMovement}").ToList();
        Check(tallies.Any(t => t.Landed > 0) && neverLands.Count == 0,
            $"no answer of the data falls only on movements ({tallies.Sum(t => t.Landed)} landed, {tallies.Sum(t => t.OnMovement)} on a movement; {string.Join(", ", neverLands)})");
        CheckReviewValues(c, c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null).ToList(), "after fifty days of a mapped world");

        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "step4");
        Check(loaded.Success, $"the snapshot of day 25 loads ({loaded.Warning})");
        var b = loaded.Campaign;
        Check(b.PartyIdeologyOrder is { } order && order.SequenceEqual(IdeologyCatalog.All.Select(i => i.Id)),
            "the order comes back with the save");
        var asLoaded = b.Nations.All(n => n.Parties?.Popularity is not { } p ? atSave[n.Id] is null :
            atSave[n.Id] is { } q && p.Select(BitConverter.SingleToInt32Bits).SequenceEqual(q.Select(BitConverter.SingleToInt32Bits)));
        Check(asLoaded && CampaignFingerprint.Of(b) == printAtSave, $"the loaded world is the saved one, popularity bit for bit ({CampaignFingerprint.Of(b)} = {printAtSave})");
        // The same save read twice runs to the same world, popularity and all.
        var twin = SaveSystem.ImportNetworkSnapshot(snapshot, "step4").Campaign;
        b.IsPaused = twin.IsPaused = false;
        for (var day = 26; day <= 40; day++) { b.TickDay(); twin.TickDay(); }
        var same = b.Nations.Zip(twin.Nations).All(pair =>
            (pair.First.Parties is null) == (pair.Second.Parties is null) &&
            (pair.First.Parties is null || pair.First.Parties.Popularity.Select(BitConverter.SingleToInt32Bits)
                .SequenceEqual(pair.Second.Parties.Popularity.Select(BitConverter.SingleToInt32Bits))));
        Check(same && CampaignFingerprint.Of(b) == CampaignFingerprint.Of(twin),
            $"the day-25 save read twice and run to day 40 gives one world, every country's popularity bit for bit ({CampaignFingerprint.Of(b)})");
        // The resumed run against the unbroken one, both on day 40. The popularity may not be what
        // parts them: where the world without it agrees, the world with it agrees too.
        var resumedBare = CampaignFingerprint.Of(b, true, parties: false);
        if (resumedBare == unbrokenAt40Bare)
            Check(CampaignFingerprint.Of(b) == unbrokenAt40,
                $"saved on day 25 and resumed, day 40 is the unbroken run's day 40, popularity and all ({unbrokenAt40})");
        else
            // Not this step's: the rest of the world already parts the two in this short mapped run.
            Console.WriteLine($"INFO politics step 4: day 40 resumed {resumedBare} against unbroken {unbrokenAt40Bare} " +
                              "without the popularity; the rest of the world parts them, so the popularity is not compared");
    }

    // ---- metamorphic ------------------------------------------------------------------------------

    /// <summary>Two worlds from one seed, filled on the same day; the change goes into the second.</summary>
    private static (Campaign Control, Campaign Treated) Twins(int seed)
    {
        var control = Campaign.CreateBootstrap(seed);
        var treated = Campaign.CreateBootstrap(seed);
        FillWeek(control);
        FillWeek(treated);
        return (control, treated);
    }

    private static void Weeks(Campaign c, int weeks)
    {
        var d0 = c.ElapsedDays;
        for (var day = 1; day <= weeks * 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
    }

    private static bool OthersUntouched(Campaign control, Campaign treated, params int[] changed) =>
        control.Nations.Zip(treated.Nations).Where(p => !changed.Contains(p.First.Id)).All(p =>
            (p.First.Parties is null && p.Second.Parties is null) ||
            p.First.Parties.Popularity.Select(BitConverter.SingleToInt32Bits).SequenceEqual(p.Second.Parties.Popularity.Select(BitConverter.SingleToInt32Bits)));

    private static float Share(Campaign c, Nation n, string ideology) => PartyPolitics.PopularityOf(c, n, ideology);

    private static Nation Pick(Campaign c, Func<Nation, bool> fit) =>
        c.ActiveNations.Where(n => n.Population > 1_000_000 && n.Movement is null && n.Parties is { Initialized: true } && fit(n))
            .OrderBy(n => n.Id).First();

    private static void Unemployment()
    {
        var (control, treated) = Twins(7);
        // A world that has not run its economy yet stands at the households' default of 90% in work;
        // the country is put at 98% in both worlds, and the treated one loses ten points.
        var x = Pick(treated, n => treated.StatesOf(n).Length >= 2);
        foreach (var r in control.StatesOf(control.NationById(x.Id))) r.EmploymentTarget = 0.98f;
        foreach (var r in treated.StatesOf(x)) r.EmploymentTarget = 0.88f;
        Check(CountryConditions.Unemployment(treated, x) - CountryConditions.Unemployment(control, control.NationById(x.Id)) > 0.09f,
            $"{x.Tag}: unemployment up ten points ({CountryConditions.Unemployment(treated, x):0.000})");
        Weeks(control, 16); Weeks(treated, 16);
        var left = IdeologyCatalog.All.Where(i => i.Economic < 0f).Select(i => i.Id).ToList();
        float Left(Campaign c) => left.Sum(id => Share(c, c.NationById(x.Id), id));
        Check(Left(treated) > Left(control) + 0.002f,
            $"{x.Tag}: sixteen weeks later the left ({string.Join(", ", left)}) holds {Left(treated):0.0000} against {Left(control):0.0000}");
        Check(Share(treated, x, "social_democracy") > Share(control, control.NationById(x.Id), "social_democracy"),
            "social democracy, whose driver it is, is up");
        Check(OthersUntouched(control, treated, x.Id), "every other country is exactly as in the control");
    }

    private static void LostWar()
    {
        var (control, treated) = Twins(9);
        var x = Pick(treated, n => CountryConditions.WarLostRecent(treated, n) == 0f);
        var winner = Pick(treated, n => n.Id != x.Id);
        treated.Wars.Add(new StrategicWar { Id = 990002, Name = "probe war", AttackerId = winner.Id, DefenderId = x.Id,
            StartedDay = treated.ElapsedDays - 300, Ended = true, EndedDay = treated.ElapsedDays, WinnerId = winner.Id });
        treated.MarkWarsChanged();
        Weeks(control, 16); Weeks(treated, 16);
        var now = Share(treated, x, "nationalism");
        var was = Share(control, control.NationById(x.Id), "nationalism");
        Check(now > was * 1.05f, $"{x.Tag}: a lost war raises nationalism ({now:0.0000} against {was:0.0000})");
        Check(Share(treated, winner, "nationalism") == Share(control, control.NationById(winner.Id), "nationalism"),
            $"{winner.Tag}, the winner, is not moved");
        Check(OthersUntouched(control, treated, x.Id), "nor is any other country");
    }

    private static void Inflation()
    {
        var (control, treated) = Twins(10);
        var x = Pick(treated, n => n.Inflation < 0.04f);
        treated.NationById(x.Id).Inflation = 0.25f;
        Weeks(control, 16); Weeks(treated, 16);
        var readers = IdeologyCatalog.All.Where(i => i.Drivers.Any(d => d.Value == "inflation")).Select(i => i.Id).ToList();
        Check(readers.Count >= 2, $"ideologies read inflation: {string.Join(", ", readers)}");
        foreach (var id in readers)
            Check(Share(treated, x, id) > Share(control, control.NationById(x.Id), id),
                $"{x.Tag}: inflation of 25% raises {id} ({Share(treated, x, id):0.0000} against {Share(control, control.NationById(x.Id), id):0.0000})");
        var others = IdeologyCatalog.All.Where(i => !readers.Contains(i.Id)).Sum(i => Share(treated, x, i.Id));
        var othersBefore = IdeologyCatalog.All.Where(i => !readers.Contains(i.Id)).Sum(i => Share(control, control.NationById(x.Id), i.Id));
        Check(others < othersBefore, "and the rest lose what they gain");
        Check(OthersUntouched(control, treated, x.Id), "only in that country: every other is exactly as in the control");
    }

    private static void Chronicle()
    {
        var (control, treated) = Twins(11);
        var x = Pick(treated, _ => true);
        var attacker = Pick(treated, n => n.Id != x.Id);
        var ix = Array.IndexOf(treated.PartyIdeologyOrder, "nationalism");
        var shocks = PartyPolitics.ShocksApplied;
        treated.Chronicle.Record(treated, "war_started", attacker.Id, x.Id);
        Check(MathF.Abs(x.Parties.Shock[ix] - 0.03f) < 1e-6f && MathF.Abs(attacker.Parties.Shock[ix] - 0.01f) < 1e-6f &&
              PartyPolitics.ShocksApplied - shocks == 2,
            "war_started pushes nationalism by 0.03 in the country attacked (@target) and 0.01 in the attacker");
        var before = treated.Nations.Where(n => n.Parties is not null).ToDictionary(n => n.Id, n => (float[])n.Parties.Shock.Clone());
        treated.Chronicle.Record(treated, "state_visit", attacker.Id, x.Id);
        treated.Chronicle.Record(treated, "sovereign_default", x.Id, isPublic: false);
        Check(treated.Nations.Where(n => n.Parties is not null).All(n => n.Parties.Shock.SequenceEqual(before[n.Id])),
            "a kind no ideology answers and a private line push nothing");
        Weeks(control, 4); Weeks(treated, 4);
        Check(Share(treated, x, "nationalism") > Share(control, control.NationById(x.Id), "nationalism") + 0.02f,
            $"four weeks later {x.Tag} is more nationalist than the control ({Share(treated, x, "nationalism"):0.0000} against {Share(control, control.NationById(x.Id), "nationalism"):0.0000})");
        Check(x.Parties.Shock[ix] < 0.03f * 0.75f * 0.75f * 0.75f + 1e-6f, $"the push is being spent ({x.Parties.Shock[ix]:0.00000} left)");
        Check(OthersUntouched(control, treated, x.Id, attacker.Id), "no other country moved");

        // One lookup a line: no walk of the catalogue, no garbage, a kind nobody answers stops there.
        var source = StripComments(File.ReadAllText(Path.Combine(FindScriptsRoot(), "Simulation", "PartyPolitics.cs")));
        var witness = Regex.Match(source, @"public static void Witness\(.*?\n    }", RegexOptions.Singleline).Value;
        Check(witness.Contains("plan.Shocks.TryGetValue(kind, out var reactions)") && !witness.Contains("IdeologyCatalog") &&
              witness.IndexOf("TryGetValue", StringComparison.Ordinal) < witness.IndexOf("Enabled(c)", StringComparison.Ordinal),
            "Witness is one dictionary lookup of the kind before anything else, and never walks the catalogue");
        var chronicle = StripComments(File.ReadAllText(Path.Combine(FindScriptsRoot(), "Simulation", "WorldChronicle.cs")));
        Check(chronicle.Contains("PartyPolitics.Witness(campaign, kind, actor, target)"), "WorldChronicle.Record calls it for public lines");
        PartyPolitics.Witness(treated, "war_started", x, attacker);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100_000; i++)
        {
            PartyPolitics.Witness(treated, "no_such_kind", x, attacker);
            PartyPolitics.Witness(treated, "war_started", x, attacker);
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(bytes == 0, $"two hundred thousand lines, with and without an answer, allocate nothing ({bytes} bytes)");
    }

    /// <summary>
    /// A general strike is written by the striking movement (MovementPower: actor the movement,
    /// target the country struck), and a movement has no popularity: the ideologies answer it in the
    /// country struck, <c>general_strike@target</c>. Shown on a real strike, beside a probe ideology
    /// answering on the actor's side, whose push falls on the movement and is counted there - the
    /// tally that SimBench --popularity reports and the long run below holds to account.
    /// </summary>
    private static void StrikeLands()
    {
        using var definition = System.Text.Json.JsonDocument.Parse("""
            { "strike_fixture": { "tag": "SPX", "name": "Strike fixture",
              "peoples": ["strike_supporter"], "homeland": [], "traits": [] } }
            """);
        MovementCatalog.Merge(definition.RootElement, null);
        var errors = new List<string>();
        IdeologyCatalog.Merge("""
        { "probe_striker": { "name": "Probe striker", "economic": -0.5, "authority": -0.3,
            "shocks": { "general_strike": 0.01 } } }
        """, errors);
        try
        {
            Check(errors.Count == 0, $"a probe ideology answering the strike on the actor's side merges ({string.Join(" | ", errors)})");
            foreach (var id in new[] { "conservatism", "socialism", "communism" })
                Check(IdeologyCatalog.Of(id).Shocks.Any(s => s is { Kind: "general_strike", AtTarget: true }) &&
                      IdeologyCatalog.Of(id).Shocks.All(s => s.Kind != "general_strike" || s.AtTarget),
                    $"{id} answers a general strike in the country struck (@target), never in the movement");

            var c = new Campaign(4, new Defines()) { ScenarioId = "strike_lands_fixture" };
            var host = c.AddNation(new Nation { Tag = "SHS", MapIndex = 601, Population = 1_000_000,
                Treasury = 30, Gdp = 60, Stability = .6f, CapitalStateMapIndex = 4001 });
            var movement = c.AddNation(new Nation { Tag = "SPX", MapIndex = 602, Treasury = 1,
                Movement = new MovementState { Id = "strike_fixture", Legitimacy = .9f, Cadres = 1000 } });
            var region = new ScenarioState { MapIndex = 4001, NationMapIndex = host.MapIndex, NationId = host.Tag,
                Id = "strike_region", Name = "Strike region", Population = 1_000_000, Stability = .6f };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "strike_supporter", Size = region.Population });
            c.States.Add(region); c.InvalidateStateIndex();
            movement.Movement.Support[region.MapIndex] = .7f;
            SetDay(c, 7);
            c.AttachProvinceTopology(ProvinceTopology.Build(Enumerable.Repeat((ushort)4001, 32).ToArray(),
                Enumerable.Repeat((ushort)601, 32).ToArray(), 8, 4, _ => false));
            c.ConfigureSinglePlayer(movement.Id);
            SovereignFinance.NormalizeAccounts(c);
            foreach (var nation in c.Nations) nation.OutputScale = 1f;
            FillWeek(c);
            Check(host.Parties is { Initialized: true } && movement.Parties is null,
                "the struck country keeps a popularity after its first week; the movement keeps none");
            Check(MovementPower.Refusal(c, movement, "strike") == "", $"the movement can strike ({MovementPower.Refusal(c, movement, "strike")})");

            var order = c.PartyIdeologyOrder;
            var before = (float[])host.Parties.Shock.Clone();
            PartyPolitics.ResetShockTallies();
            new MovementActionCommand { IssuerId = movement.Id, Action = "strike" }.Apply(c);
            Check(ModifierSystem.Has(host, "general_strike"), "the strike is called in the host");
            float Pushed(string id) => host.Parties.Shock[Array.IndexOf(order, id)] - before[Array.IndexOf(order, id)];
            Check(MathF.Abs(Pushed("socialism") - 0.015f) < 1e-6f && MathF.Abs(Pushed("conservatism") - 0.006f) < 1e-6f &&
                  MathF.Abs(Pushed("communism") - 0.008f) < 1e-6f && Pushed("probe_striker") == 0f,
                $"the strike pushes socialism 0.015, communism 0.008 and conservatism 0.006 in the country struck " +
                $"({Pushed("socialism"):0.0000}, {Pushed("communism"):0.0000}, {Pushed("conservatism"):0.0000}), the actor's side nothing there");
            var tallies = PartyPolitics.ShockTallies().Where(t => t.Kind == "general_strike").ToList();
            Check(tallies.Where(t => t.AtTarget).Select(t => t.Ideology).OrderBy(id => id).SequenceEqual(new[] { "communism", "conservatism", "socialism" }) &&
                  tallies.Where(t => t.AtTarget).All(t => t is { Landed: 1, OnMovement: 0, Unreviewed: 0 }),
                "the tally: each of the three @target answers landed once");
            Check(tallies.SingleOrDefault(t => t.Ideology == "probe_striker") is { AtTarget: false, Landed: 0, OnMovement: 1, Unreviewed: 0 },
                "and the probe's answer on the actor's side fell on the movement, counted as such: an answer that can never land shows");
        }
        finally
        {
            IdeologyCatalog.ResetCatalog();
            MovementCatalog.ResetCatalog();
        }
    }

    private static void Ablation()
    {
        var c = Campaign.CreateBootstrap(12);
        c.Defines.PopularityResponseDays = 1e9f;
        FillWeek(c);
        var start = c.Nations.Where(n => n.Parties is { Initialized: true }).ToDictionary(n => n.Id, n => (float[])n.Parties.Popularity.Clone());
        Weeks(c, 8);
        var frozen = start.Max(p => p.Value.Zip(c.NationById(p.Key).Parties.Popularity, (a, b) => MathF.Abs(a - b)).Max());
        Check(frozen < 1e-5f, $"a response of 1e9 days without pushes freezes popularity where it began (moved at most {frozen:0.0000000})");
        var live = Campaign.CreateBootstrap(12);
        FillWeek(live);
        Weeks(live, 8);
        var moved = start.Select(p => p.Value.Zip(live.NationById(p.Key).Parties.Popularity, (a, b) => MathF.Abs(a - b)).Sum() / 2f).OrderBy(v => v).ToList();
        Check(moved[moved.Count / 2] > 0.005f && moved.Count(v => v > 0.002f) > moved.Count * 3 / 4,
            $"with the shipped numbers it moves: the median country by {moved[moved.Count / 2]:0.0000} in eight weeks, the most by {moved[^1]:0.0000}");
    }

    // ---- the pass ------------------------------------------------------------------------------

    private static void Pass()
    {
        // Members are only ever appended: ForeignSway (step 9 of the influence design) came after it.
        Check((int)SimulationPass.Parties == 12 && Enum.GetValues<SimulationPass>().Length >= 13,
            "SimulationPass.Parties is the 13th member, appended");
        var ticks = StripComments(File.ReadAllText(Path.Combine(FindScriptsRoot(), "Simulation", "Campaign.TickStages.cs")));
        var mood = ticks.IndexOf("SimulationPass.PoliticalMood, PoliticalMood.TickStages", StringComparison.Ordinal);
        var parties = ticks.IndexOf("SimulationPass.Parties, PartyPolitics.TickStages", StringComparison.Ordinal);
        var promises = ticks.IndexOf("GovernmentPromises.TickStages", StringComparison.Ordinal);
        Check(mood > 0 && parties > mood && promises > parties && ticks.Contains("SimProfiler.Measure(\"parties\")"),
            "the day runs it right after PoliticalMood, measured as `parties`");

        var c = Campaign.CreateBootstrap(13);
        FillWeek(c);
        Check(c.Player is { } player && player.Parties is { Initialized: true } && (player.Parties.LastReviewDay + player.Id) % 7 == 0,
            $"the player's country is filled like any other, on its own day ({c.Player?.Tag})");
        var d0 = c.ElapsedDays;
        // The same rule for the player: its review day and its arithmetic are everybody's.
        var playerDay = Enumerable.Range(1, 7).First(d => (d0 + d + c.Player.Id) % 7 == 0);
        for (var d = 1; d <= playerDay; d++) { SetDay(c, d0 + d); PartyPolitics.Tick(c); }
        Check(c.Player.Parties.LastReviewDay == d0 + playerDay, "and reviewed on its own day of the week");

        // Switched off, nothing happens and nothing is pushed.
        c.FeatureOverrides["parties"] = false;
        var frozen = c.Nations.Where(n => n.Parties is not null).ToDictionary(n => n.Id, n => (float[])n.Parties.Popularity.Clone());
        var shocks = PartyPolitics.ShocksApplied;
        for (var d = 1; d <= 14; d++) { SetDay(c, d0 + playerDay + d); PartyPolitics.Tick(c); }
        c.Chronicle.Record(c, "war_started", c.Nations[0].Id, c.Player.Id);
        Check(PartyPolitics.ShocksApplied == shocks && c.Nations.Where(n => n.Parties is not null).All(n => n.Parties.Popularity.SequenceEqual(frozen[n.Id])),
            "with the `parties` switch off there is no review and no push");
        c.FeatureOverrides.Remove("parties");

        // No garbage on a still world, and its time.
        var d1 = c.ElapsedDays;
        for (var d = 1; d <= 7; d++) { SetDay(c, d1 + d); PartyPolitics.Tick(c); }
        long bytes = 0;
        var steady = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var d = 8; d <= 35; d++)
        {
            SetDay(c, d1 + d);
            // Since step 5 the parties live a month on the fourth week after filling: a founding or a
            // split makes its party, its name and a line of the chronicle. Those days are events, not
            // the pass's steady garbage, and are left out of it (PoliticsStepFiveTests measures the same).
            var events = PartyPolitics.Events.Sum();
            var before = GC.GetAllocatedBytesForCurrentThread();
            PartyPolitics.Tick(c);
            var spent = GC.GetAllocatedBytesForCurrentThread() - before;
            if (PartyPolitics.Events.Sum() != events) continue;
            bytes += spent;
            steady++;
        }
        clock.Stop();
        var perDay = bytes / (double)Math.Max(1, steady);
        Check(steady >= 14 && perDay <= 256, $"no steady garbage: {perDay:0} bytes a day over {steady} of four weeks' days without a party's founding, split, merger or dissolution (the pass's own enumerator)");
        var ms = clock.Elapsed.TotalMilliseconds / 28;
        Check(ms < 2.0, $"time on a still world: {ms:0.000} ms a day in this build (budget 0.15 ms on a PC core in Release; SimBench --popularity measures it)");

        // A retired country forgets it: LongCampaign drops the field.
        Check(LongCampaign.Dropped.Contains("Parties") && !LongCampaign.UnknownDroppedNames().Any(),
            "a retired country drops its popularity with the rest it no longer needs");
    }

    private static void Fingerprint()
    {
        var c = Campaign.CreateBootstrap(14);
        var d0 = c.ElapsedDays;
        SetDay(c, d0 + 6);
        var bare = CampaignFingerprint.Of(c);
        SetDay(c, d0);
        FillWeek(c);
        var filled = CampaignFingerprint.Of(c);
        Check(filled != bare && CampaignFingerprint.Of(c, true, parties: false) == bare,
            "the fingerprint takes the popularity in once it exists, and without it is the world as before");
        var n = c.ActiveNations.First(x => x.Parties is { Initialized: true });
        var keep = n.Parties.Popularity[0];
        n.Parties.Popularity[0] = keep + 0.002f;
        var moved = CampaignFingerprint.Of(c);
        n.Parties.Popularity[0] = MathF.Round(keep * 1000f) / 1000f + 0.0001f;
        var rounded = CampaignFingerprint.Of(c);
        n.Parties.Popularity[0] = MathF.Round(keep * 1000f) / 1000f;
        var exact = CampaignFingerprint.Of(c);
        n.Parties.Popularity[0] = keep;
        Check(moved != filled && rounded == exact, "a share counts to 0.001: two thousandths move it, a ten-thousandth does not");
        var shock = n.Parties.Shock[0];
        n.Parties.Shock[0] = 0.01f;
        Check(CampaignFingerprint.Of(c) != filled, "an unspent push counts too");
        n.Parties.Shock[0] = shock;
        var order = c.PartyIdeologyOrder;
        c.PartyIdeologyOrder = Enumerable.Reverse(order).ToArray();
        Check(CampaignFingerprint.Of(c) != filled, "and the order the arrays are written in");
        c.PartyIdeologyOrder = order;
        Check(CampaignFingerprint.Of(c) == filled, "restored, it is the same number");
    }

    private static void Interface()
    {
        var root = FindScriptsRoot();
        var dossier = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountryDossierView.cs"));
        var telemetry = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountryTelemetryView.cs"));
        var society = Regex.Match(dossier, @"public static void PopulateSociety\(.*?\n    }", RegexOptions.Singleline).Value;
        // The bar and the share bar it draws with, method by method: since step 5 the parties' rows
        // (with the tab's one new button, PoliticsStepFiveTests) stand between them in the same class.
        var bar = Regex.Match(telemetry, @"internal static void AddPopularityBar\(.*?\n    }", RegexOptions.Singleline).Value +
                  Regex.Match(telemetry, @"private static void AddShareBar\(.*?\n    }", RegexOptions.Singleline).Value;
        Check(society.Contains("ShellCountryTelemetryView.AddPopularityBar(ctx, cabCard, world, nation)") &&
              bar.Contains("PartyPolitics.PopularityOf(world, nation, out _)") &&
              !telemetry.Contains("new Color(", StringComparison.Ordinal) && !bar.Contains("Button", StringComparison.Ordinal),
            "the Society tab of the dossier draws the bar in the government card: read-only, no new button, no raw colour");
        Check(bar.Contains("legendRows: 5") && bar.Contains("ClipContents = true") && bar.Contains("clip: true, expand: true"),
            "five names under the bar, clipped to the card so a long name cannot widen it past a phone's 600 px");
        var game = Path.Combine(Directory.GetParent(root)!.FullName, "game", "localization");
        foreach (var language in new[] { "english", "russian" })
        {
            var text = File.ReadAllText(Path.Combine(game, language, "zz_490_parties.json"));
            Check(text.Contains("\"shell.ideology_popularity\"") && text.Contains("\"shell.ideology_popularity_hint\""),
                $"{language}: the bar's title and hint are translated");
        }
        var russian = File.ReadAllText(Path.Combine(game, "russian", "zz_490_parties.json"));
        Check(!Regex.IsMatch(russian, @"\b(Вы|Вас|Вам|Ваш\w*|вы|вас|вам|ваш\w*)\b"), "the Russian text never addresses the player with «вы»");
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static Campaign Mapped(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message))
            throw new Exception(message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            map.AttachHydrology(hydrology);
        c.AttachProvinceTopology(map);
        c.IsPaused = false;
        return c;
    }

    private static HashSet<string> RecordedKinds()
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(FindScriptsRoot(), "Simulation"), "*.cs", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"Chronicle\.Record\([^;]*?""([a-z_]+)""", RegexOptions.Singleline))
                kinds.Add(m.Groups[1].Value);
        return kinds;
    }

    /// <summary>A week of passes from today, so that every country has had its day and is filled; ends on the week's last day.</summary>
    private static void FillWeek(Campaign c)
    {
        var d0 = c.ElapsedDays;
        for (var day = 0; day < 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string StripComments(string source) => Comments.Replace(source, "");

    private static string FindScriptsRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Scripts");
                if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
            }
        throw new Exception("Scripts/ not found from the test's working directory");
    }
}
