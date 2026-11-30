using System;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The political map through the years: a first map and, for each year after it, only the
/// provinces whose owner changed. Any year's map can be rebuilt from it, it survives a save, it
/// costs four bytes in a year without a border change, and it changes nothing in the world.
/// </summary>
public static class MapTimelineTests
{
    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL map timeline: " + text);
        Console.WriteLine("PASS map timeline: " + text);
    }

    const int Provinces = 3000;

    /// <summary>Twelve countries in bands of 250 provinces; index 0 is not a province.</summary>
    static ushort[] Map()
    {
        var owners = new ushort[Provinces + 1];
        for (var province = 1; province <= Provinces; province++) owners[province] = (ushort)(1 + (province - 1) / 250);
        return owners;
    }

    public static void Run()
    {
        Rebuilds();
        Saved();
        Guarded();
        InTheCampaign();
    }

    static void Rebuilds()
    {
        var timeline = new MapTimeline();
        var owners = Map();
        Check(!timeline.Started && timeline.Export() is null && timeline.Frames().Count == 0 && timeline.FirstMap().Length == 0,
            "an empty timeline has no map, no frames and nothing to save");
        timeline.Step(owners, Provinces, 0, 2024);
        Check(timeline.Started && timeline.FrameCount == 0 && timeline.ProvinceCount == Provinces &&
              timeline.FirstMap().SequenceEqual(owners), "the first day takes the whole map");
        timeline.Step(owners, Provinces, 200, 2024);
        Check(timeline.FrameCount == 0, "the same year takes no second frame");

        var maps = new System.Collections.Generic.List<ushort[]> { (ushort[])owners.Clone() };
        var random = new Random(301126);
        var quiet = 0;
        for (var year = 1; year <= 300; year++)
        {
            // Most years no border moves; in the rest a stretch of provinces goes to a neighbour,
            // or to a country that did not exist (an owner above 255 takes two bytes).
            if (random.Next(4) == 0)
            {
                var from = 1 + random.Next(Provinces - 60);
                var to = (ushort)(year % 40 == 0 ? 300 + year : 1 + random.Next(12));
                for (var province = from; province < from + 1 + random.Next(60); province++) owners[province] = to;
            }
            else quiet++;
            var bytes = timeline.FrameBytes;
            var changes = timeline.Changes;
            timeline.Step(owners, Provinces, year * 365, 2024 + year);
            if (timeline.Changes == changes && timeline.FrameBytes - bytes != 4)
                Check(false, $"a year without a change costs four bytes, not {timeline.FrameBytes - bytes}");
            maps.Add((ushort[])owners.Clone());
        }
        Check(quiet > 150, "a year without a border change costs four bytes (" + quiet + " such years)");
        Check(timeline.FrameCount == 300 && timeline.Years == (2024, 2324), "three hundred years are three hundred frames");
        var frames = timeline.Frames();
        Check(frames.Count == 300 && frames[0].Day == 365 && frames[0].Year == 2025 && frames[^1].Day == 300 * 365 &&
              frames.Sum(frame => (long)frame.Changes.Count) == timeline.Changes,
            "each frame knows its day and year, and together they hold every change");
        var same = true;
        foreach (var year in new[] { 0, 1, 37, 150, 299, 300 })
            same &= timeline.MapAfter(year).SequenceEqual(maps[year]);
        Check(same && timeline.MapAfter(1000).SequenceEqual(maps[300]), "the map of any year is rebuilt from the first map and the frames");
        var perChange = (timeline.FrameBytes - 4.0 * 300) / timeline.Changes;
        Check(perChange is > 1.9 and < 4.1,
            $"a changed province costs two to four bytes: {perChange:0.00} here ({timeline.Changes} changes, {timeline.FrameBytes} bytes)");
        Check(timeline.MemoryBytes >= 4L * (Provinces + 1) + timeline.FrameBytes && timeline.MemoryBytes < 4L * (Provinces + 1) + 2L * timeline.FrameBytes + 64,
            "in memory it is two maps at two bytes a province and the frames' buffer");
    }

    static void Saved()
    {
        var timeline = new MapTimeline();
        var owners = Map();
        timeline.Step(owners, Provinces, 10, 1936);
        for (var year = 1; year <= 40; year++)
        {
            owners[1 + year * 7] = (ushort)(400 + year);
            owners[Provinces - year] = 0;
            timeline.Step(owners, Provinces, 10 + year * 365, 1936 + year);
        }
        var blob = timeline.Export();
        Check(blob.Length < 200 + timeline.FrameBytes, $"the first map is saved in runs of one owner: {blob.Length} bytes in all");
        var loaded = new MapTimeline();
        loaded.Restore(blob);
        Check(loaded.FrameCount == 40 && loaded.Changes == 80 && loaded.Years == (1936, 1976) &&
              loaded.Export().SequenceEqual(blob) && loaded.MapAfter(40).SequenceEqual(owners),
            "a saved timeline comes back whole and is saved again byte for byte");
        owners[5] = 9;
        timeline.Step(owners, Provinces, 10 + 41 * 365, 1977);
        loaded.Step(owners, Provinces, 10 + 41 * 365, 1977);
        Check(loaded.Export().SequenceEqual(timeline.Export()) && loaded.FrameCount == 41, "and goes on exactly as the one never saved");

        var cut = new MapTimeline();
        cut.Restore(blob.Take(blob.Length / 2).ToArray());
        var wrong = new MapTimeline();
        wrong.Restore(new byte[] { 99, 1, 2, 3, 4, 5 });
        var none = new MapTimeline();
        none.Restore(null);
        Check(!cut.Started && !wrong.Started && !none.Started, "a timeline cut short, of another version or absent is no timeline");
        none.Step(owners, Provinces, 50000, 2161);
        Check(none.Started && none.Years == (2161, 2161) && none.FrameCount == 0,
            "a save from before the timeline begins one from the map as it is found");
    }

    static void Guarded()
    {
        var timeline = new MapTimeline();
        var owners = Map();
        timeline.Step(owners, Provinces, 0, 2024);
        timeline.Step(owners, Provinces, 365, 2025);
        timeline.Step(null, Provinces, 730, 2026);
        timeline.Step(owners, Provinces + 5, 730, 2026);
        Check(timeline.FrameCount == 1, "a map that is absent or shorter than it says is not read");
        var other = new ushort[1201];
        timeline.Step(other, 1200, 730, 2026);
        Check(timeline.ProvinceCount == 1200 && timeline.FrameCount == 0 && timeline.Years == (2026, 2026),
            "a map with another number of provinces begins the timeline again");
        var slow = new MapTimeline();
        slow.Step(owners, Provinces, 0, 2024, every: 10);
        for (var year = 1; year <= 30; year++) slow.Step(owners, Provinces, year * 365, 2024 + year, every: 10);
        Check(slow.FrameCount == 3, "MapTimelineYears 10 takes a frame a decade");
    }

    static void InTheCampaign()
    {
        var c = new Campaign(20261130) { ScenarioId = "map_timeline" };
        var first = c.AddNation(new Nation { Tag = "MTA", Name = "Upland", MapIndex = 701, Population = 1_000_000, Gdp = 10 });
        var second = c.AddNation(new Nation { Tag = "MTB", Name = "Lowland", MapIndex = 702, Population = 1_000_000, Gdp = 10 });
        c.States.Add(new ScenarioState { Id = "mt_a", Name = "Upland", NationId = first.Tag, MapIndex = 3001, NationMapIndex = first.MapIndex });
        c.States.Add(new ScenarioState { Id = "mt_b", Name = "Lowland", NationId = second.Tag, MapIndex = 3002, NationMapIndex = second.MapIndex });
        c.InvalidateStateIndex();
        MapTimeline.Tick(c);
        Check(!c.MapTimeline.Started, "a world without a province map keeps no timeline");
        c.AttachProvinceTopology(ProvinceTopology.Build(new ushort[] { 3001, 3001, 3002, 3002 },
            new ushort[] { 701, 701, 702, 702 }, 4, 1, _ => false));
        c.SetPlayer(first.Id);
        // The owners as this test means them, whatever opening data an earlier suite left loaded.
        for (var province = 1; province <= c.ProvinceMap.ProvinceCount; province++)
            c.ProvinceMap.ProvinceToNation[province] = (ushort)(c.ProvinceMap.ProvinceToState[province] == 3001 ? 701 : 702);
        var hash = CampaignFingerprint.Of(c);
        c.Defines.MapTimelineYears = 0;
        MapTimeline.Tick(c);
        Check(!c.MapTimeline.Started, "MapTimelineYears 0 keeps none");
        c.Defines.MapTimelineYears = 1;
        MapTimeline.Tick(c);
        var owners = c.ProvinceMap.ProvinceToNation;
        var year = c.Date.Year;
        Check(c.MapTimeline.Started && c.MapTimeline.ProvinceCount == c.ProvinceMap.ProvinceCount &&
              c.MapTimeline.FirstMap().Skip(1).SequenceEqual(owners.Skip(1)) && c.MapTimeline.Years == (year, year),
            "the campaign's day takes the owners of its provinces");
        Check(CampaignFingerprint.Of(c) == hash, "and the fingerprint does not see the timeline");
        var taken = Array.IndexOf(owners, (ushort)702);
        owners[taken] = 701;
        c.MapTimeline.Step(owners, c.ProvinceMap.ProvinceCount, 366, year + 1);
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "timeline"), "timeline");
        Check(saved.Success, "a world with a timeline saves and loads: " + saved.Warning);
        var loaded = saved.Campaign.MapTimeline;
        Check(loaded.FrameCount == 1 && loaded.Frames()[0].Changes.Single() == new MapTimelineChange(taken, 701) &&
              loaded.Export().SequenceEqual(c.MapTimeline.Export()),
            "the save carries the first map and the province that changed owner");
        c.MapTimeline.Restore(null);
        var bare = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "timeline"), "timeline");
        Check(bare.Success && !bare.Campaign.MapTimeline.Started &&
              CampaignFingerprint.Of(bare.Campaign) == CampaignFingerprint.Of(saved.Campaign),
            "and the world loads the same with a timeline or without one");
    }
}
