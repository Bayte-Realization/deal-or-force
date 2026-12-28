using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DealOrForce.Simulation;

/// <summary>
/// Step D1 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (the heap diet): the century strip of the
/// ledger, so that four hundred years of charts do not grow with the weeks; and the technologies of
/// a country written in a save as a row of places in the id table, the same list read back.
/// </summary>
public static class HeapDietTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("heap diet: " + label);
        Console.WriteLine("PASS heap diet: " + label);
    }

    [TestSuite("--heap-diet-only", Order = 3110, IncludeInDefaultRun = true,
        Description = "D1: the ledger's century strip bounds four hundred years; technologies round-trip through the save's id table")]
    public static void Run()
    {
        CenturyStrip();
        ReopeningLedgers();
        StripSettings();
        TechnologyRows();
        TechnologiesInASave();
    }

    static NationHistorySample Sample(int day) =>
        new(day, day, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    static void CenturyStrip()
    {
        var bands = CampaignHistory.Bands.Shipped;
        Check(bands.Kept == 50 * 364 && bands.Strip == 3640, "as shipped: quarters to fifty years, then a sample of each 3640 days");

        // 400 years of weeks, thinned at the turn of every year as the game does.
        var values = new List<NationHistorySample>();
        var peak = 0;
        var years = 400;
        for (var year = 0; year < years; year++)
        {
            for (var day = year * 364; day < (year + 1) * 364; day += 7) values.Add(Sample(day));
            CampaignHistory.Thin(values, (year + 1) * 364, bands);
            peak = Math.Max(peak, values.Count);
        }
        var today = years * 364;
        var strip = values.Where(s => today - s.Day > bands.Kept).ToList();
        Check(values[^1].Day >= today - 7, "the ledger still ends this year");
        Check(strip.Count >= 34 && strip.Count <= 36,
            $"350 years beyond the quarters are {strip.Count} points, a decade apart");
        Check(strip.Zip(strip.Skip(1)).All(pair => pair.Second.Day - pair.First.Day is >= 3640 - 91 and <= 3640 + 91),
            "no two strip points closer than a decade less a quarter, none farther than a decade and a quarter");
        Check(values[0].Day < 3640, "the oldest point of the campaign is still there");
        Check(values.Count <= CampaignHistory.MaximumSamplesPerNation + 40,
            $"400 years of one point a week are {values.Count} points at most {peak} at once (the old rule's {CampaignHistory.MaximumSamplesPerNation} plus the strip)");
        Check(values.Zip(values.Skip(1)).All(pair => pair.First.Day < pair.Second.Day), "in order, none twice");
        var once = values.Select(s => s.Day).ToArray();
        CampaignHistory.Thin(values, today, bands);
        Check(once.SequenceEqual(values.Select(s => s.Day)), "thinned again the same day it is the same ledger");

        // The same ledger without a strip is the rule as it was: nothing beyond the quarters.
        var plain = new List<NationHistorySample>();
        for (var day = 0; day <= today; day += 7) plain.Add(Sample(day));
        CampaignHistory.Thin(plain, today, bands with { Strip = 0 });
        Check(plain[0].Day >= today - bands.Kept && plain.Count < values.Count + 60 && plain.Count > values.Count - 60 - 36 &&
              plain.All(s => today - s.Day <= bands.Kept), "with the strip off nothing older than the quarters is kept, as before");

        // Whole-year thinning in one step and year by year keep the same strip days.
        var oneStep = new List<NationHistorySample>();
        for (var day = 0; day <= today; day += 7) oneStep.Add(Sample(day));
        CampaignHistory.Thin(oneStep, today, bands);
        var stripDays = values.Where(s => today - s.Day > bands.Kept).Select(s => s.Day).ToArray();
        var oneStepDays = oneStep.Where(s => today - s.Day > bands.Kept).Select(s => s.Day).ToArray();
        Check(oneStepDays.Length == stripDays.Length && oneStepDays.Zip(stripDays).All(pair => Math.Abs(pair.First - pair.Second) <= 91),
            "thinned at once or year by year the strip is a decade's point either way");

        // A country that closed its books centuries ago keeps the row it closed on, and the strip before it.
        var closed = new List<NationHistorySample>();
        for (var day = 0; day <= 60 * 364; day += 28) closed.Add(Sample(day));
        CampaignHistory.Thin(closed, 300 * 364, bands);
        Check(closed.Count > 1 && closed[^1].Day == 60 * 364 && closed.Count <= 8,
            $"a ledger closed 240 years ago is {closed.Count} points and ends on the day the books closed");
    }

    static void ReopeningLedgers()
    {
        const int boundary = 200 * 364;
        var saved = Enumerable.Range(0, 52 * 200 + 1).Select(i => Sample(i * 7)).ToList();
        CampaignHistory.Thin(saved, boundary, CampaignHistory.Bands.Shipped);
        var history = new CampaignHistory();
        var closed = new List<NationHistorySample> { Sample(7) };
        history.Restore(new() { [7] = saved, [8] = closed, [9] = new() });
        var current = (List<NationHistorySample>)history.ForNation(7);
        Check(current.SequenceEqual(saved) && history.LastDay(9) == -1, "reloading preserves row order and empty ledgers");
        var capacity = current.Capacity;
        for (var week = 1; week <= 52; week++) current.Add(Sample(boundary + week * 7));
        Check(current.Capacity == capacity && capacity < saved.Count * 2, "the first year after reload fits without doubling the backing array");
        Check(history.LastDay(8) == 7 && ((List<NationHistorySample>)history.ForNation(8)).Capacity == 1,
            "a long closed ledger reserves no extra rows");
        Check(saved[^1].Day == boundary && closed.Count == 1, "recording after restore never mutates the source");
        var exported = history.Export();
        exported[7].Clear();
        Check(current[^1].Day == boundary + 364, "an exported copy cannot change the active ledger");
        var original = current.ToArray();
        current.Capacity = current.Count * 4;
        CampaignHistory.Thin(current, boundary + 364, CampaignHistory.Bands.Shipped);
        Check(current.Count < original.Length && current[^1] == original[^1] && current.Capacity > current.Count &&
              current.Capacity <= 2 * current.Count, "annual compaction leaves space for the next live samples");
        var weekCount = current.Count;
        CampaignHistory.Thin(current, boundary + 364, CampaignHistory.Bands.Shipped);
        Check(current.Count == weekCount, "a second sweep leaves the restored ledger unchanged");
    }

    static void StripSettings()
    {
        var shipped = CampaignHistory.Bands.Of(new Defines());
        Check(shipped == CampaignHistory.Bands.Shipped, "the defines as shipped are the shipped rule, strip included");
        var off = CampaignHistory.Bands.Of(new Defines { HistoryStripDays = 0 });
        Check(off.Strip == 0 && off.Kept == shipped.Kept, "a strip of zero days turns the strip off and leaves the rest");
        var tight = CampaignHistory.Bands.Of(new Defines { HistoryStripDays = 30 });
        Check(tight.Strip >= tight.OldSpan && tight.Strip % 7 == 0, "a strip finer than the quarters is put in order: whole weeks, no finer than they are");
        var file = FindDefines();
        var text = file is null ? "" : File.ReadAllText(file);
        Check(text.Contains("\"HistoryStripDays\": 3640") && text.Contains("\"HistoryKeptDays\": 18200"),
            "95_long_campaign.json says what the code ships: 18200 and 3640");
    }

    static string FindDefines()
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 10 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "game", "common", "defines", "95_long_campaign.json");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    static void TechnologyRows()
    {
        var ids = new[] { "agriculture", "bronze_working", "writing", "mathematics", "gunpowder", "printing_press", "steam_engine" };
        var table = SaveStringTable.Build(ids);
        var list = new List<string> { "writing", "agriculture", "steam_engine", "gunpowder" };
        var interned = SaveStringTable.InternIds;
        try
        {
            SaveStringTable.Use(table);
            SaveStringTable.InternIds = true;
            var packed = JsonSerializer.Serialize(list, Options.With(new TechnologyListConverter()));
            Check(packed.StartsWith("[") && packed.All(ch => char.IsDigit(ch) || ch is '[' or ']' or ','),
                $"with a table a country's technologies are a row of numbers ({packed})");
            var back = JsonSerializer.Deserialize<List<string>>(packed, Options.With(new TechnologyListConverter()));
            Check(back.SequenceEqual(list), "and read back they are the same list in the same order");

            var withUnknown = new List<string> { "writing", "not_in_the_table", "gunpowder" };
            var mixed = JsonSerializer.Serialize(withUnknown, Options.With(new TechnologyListConverter()));
            Check(mixed.Contains("\"not_in_the_table\"") &&
                  JsonSerializer.Deserialize<List<string>>(mixed, Options.With(new TechnologyListConverter())).SequenceEqual(withUnknown),
                "an id the table does not hold is written by name and comes back");

            var old = "[\"writing\",\"agriculture\",\"steam_engine\",\"gunpowder\"]";
            Check(JsonSerializer.Deserialize<List<string>>(old, Options.With(new TechnologyListConverter())).SequenceEqual(list),
                "a list of names, as every earlier save wrote it, is read as it was");

            var empty = JsonSerializer.Serialize(new List<string>(), Options.With(new TechnologyListConverter()));
            Check(empty == "[]" && JsonSerializer.Deserialize<List<string>>(empty, Options.With(new TechnologyListConverter())).Count == 0,
                "no technologies are an empty row");

            var a = JsonSerializer.Deserialize<List<string>>(old, Options.With(new TechnologyListConverter()));
            var b = JsonSerializer.Deserialize<List<string>>(old, Options.With(new TechnologyListConverter()));
            Check(ReferenceEquals(a[0], b[0]), "the names read are shared between countries, not one copy each");

            var many = Enumerable.Range(0, 100).Select(i => "technology_number_" + i.ToString("000")).ToList();
            SaveStringTable.Use(SaveStringTable.Build(many));
            var small = JsonSerializer.Serialize(many, Options.With(new TechnologyListConverter()));
            SaveStringTable.InternIds = false;
            var large = JsonSerializer.Serialize(many, Options.With(new TechnologyListConverter()));
            Check(small.Length * 4 < large.Length, $"a hundred technologies are {small.Length} characters as a row, {large.Length} as names");
            SaveStringTable.Use(Array.Empty<string>());
            SaveStringTable.InternIds = true;
            Check(JsonSerializer.Serialize(many, Options.With(new TechnologyListConverter())) == large,
                "with no table to point into the plain list is what is written");
        }
        finally
        {
            SaveStringTable.Use(Array.Empty<string>());
            SaveStringTable.InternIds = interned;
        }
    }

    static JsonSerializerOptions With(this JsonSerializerOptions options, JsonConverter<List<string>> converter)
    {
        var copy = new JsonSerializerOptions(options);
        copy.Converters.Add(converter);
        return copy;
    }

    static void TechnologiesInASave()
    {
        var campaign = Scenario2024GoldenTests.MappedBootstrap(7);
        var catalog = TechnologyCatalog.All.Select(t => t.Id).ToList();
        Check(catalog.Count > 20, $"the catalogue has technologies to give ({catalog.Count})");
        var rng = new Random(11);
        var expected = new Dictionary<int, List<string>>();
        foreach (var nation in campaign.Nations.Take(60))
        {
            nation.Technologies.Clear();
            foreach (var id in catalog.OrderBy(_ => rng.Next()).Take(rng.Next(0, catalog.Count))) nation.Technologies.Add(id);
            expected[nation.Id] = nation.Technologies.ToList();
        }
        var table = SaveStringTable.BuildForStates(campaign.States, campaign.Nations);
        Check(expected.Values.SelectMany(v => v).Distinct().All(id => Array.IndexOf(table, id) >= 0),
            "the save's id table holds every technology a country has");
        var folder = Path.Combine(Path.GetTempPath(), "dof-heap-diet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            SaveSystem.Save(folder, "diet", campaign, "");
            var loaded = SaveSystem.Load(folder, "diet", "");
            Check(loaded.Success, $"the save loads ({loaded.Warning})");
            var same = loaded.Campaign.Nations.Where(n => expected.ContainsKey(n.Id))
                .All(n => n.Technologies.SequenceEqual(expected[n.Id]));
            Check(same && loaded.Campaign.Nations.Count(n => expected.ContainsKey(n.Id)) == expected.Count,
                $"every one of {expected.Count} countries has its technologies back, in order, after a save and a load");
            Check(CampaignFingerprint.Of(loaded.Campaign) == CampaignFingerprint.Of(campaign),
                "and the world after the load is the world that was saved");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}
