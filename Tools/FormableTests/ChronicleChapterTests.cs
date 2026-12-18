using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// The chronicle's chapters: every ChapterYears years the book closes one from the world counted
/// at both ends. A chapter names who gained and lost ground, who is gone and who is new, and the
/// costliest wars; it is saved, reads the same played or watched, and changes nothing in the world.
/// </summary>
public static class ChronicleChapterTests
{
    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL chronicle chapters: " + text);
        Console.WriteLine("PASS chronicle chapters: " + text);
    }

    static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };

    static string Written(Campaign c) => JsonSerializer.Serialize(c.Chronicle.ExportChapters(), Fields);

    /// <summary>
    /// Four countries and seven regions: Alder holds three, Birch two, Cedar one, Dogwood one and
    /// Elm - a government with no ground - none.
    /// </summary>
    static Campaign World(bool played = false, bool watched = false, bool mapped = false)
    {
        var c = new Campaign(20261130) { ScenarioId = "chronicle_chapters" };
        string[] names = { "Alder", "Birch", "Cedar", "Dogwood", "Elm" };
        float[] output = { 400f, 300f, 200f, 100f, 50f };
        for (var id = 0; id < names.Length; id++)
            c.AddNation(new Nation
            {
                Tag = "CH" + id, Name = names[id], MapIndex = 601 + id, Gdp = output[id],
                Population = 1_000_000L * (id + 1), IsHuman = played && id == 0
            });
        int[] owners = { 0, 0, 0, 1, 1, 2, 3 };
        for (var index = 0; index < owners.Length; index++)
            c.States.Add(new ScenarioState
            {
                Id = "chapter_region_" + index, Name = "Region " + index, NationId = c.Nations[owners[index]].Tag,
                MapIndex = 2001 + index, NationMapIndex = c.Nations[owners[index]].MapIndex, Population = 100_000
            });
        c.InvalidateStateIndex();
        // A block of cells a region, side by side: a save is not written for a world without a map.
        if (mapped)
        {
            const int side = 8;
            var regions = new ushort[owners.Length * side * side];
            var nations = new ushort[regions.Length];
            for (var cell = 0; cell < regions.Length; cell++)
            {
                var region = cell % (owners.Length * side) / side;
                regions[cell] = (ushort)c.States[region].MapIndex;
                nations[cell] = (ushort)c.States[region].NationMapIndex;
            }
            c.AttachProvinceTopology(ProvinceTopology.Build(regions, nations, owners.Length * side, side, _ => false));
            // Attaching a map lays the opening of a scenario over it - land nobody owns, ground held
            // by treaty - from whatever data the suites before this one left loaded. This world
            // has no such history: every province is owned by the owner of its region.
            for (var region = 0; region < owners.Length; region++) Give(c, region, owners[region]);
        }
        if (played) c.SetPlayer(0);
        c.ObserverMode = watched;
        return c;
    }

    static void Give(Campaign c, int region, int nationId)
    {
        c.States[region].NationMapIndex = c.Nations[nationId].MapIndex;
        c.States[region].NationId = c.Nations[nationId].Tag;
        c.InvalidateStateIndex();
        if (c.ProvinceMap is not { } map) return;
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (map.ProvinceToState[province] == c.States[region].MapIndex)
                map.ProvinceToNation[province] = (ushort)c.Nations[nationId].MapIndex;
    }

    /// <summary>A quarter of a century in one world: a conquest, a country gone, a country born, four wars.</summary>
    static void Quarter(Campaign c)
    {
        Give(c, 3, 0);                      // Alder takes a region of Birch
        Give(c, 5, 4);                      // Cedar's only region goes to Elm: Cedar is gone, Elm is new
        c.Nations[0].Gdp = 900f;            // and Alder's part of the world's output grows
        c.Nations[0].Population = 3_000_000;
        c.Wars.Add(new StrategicWar
        {
            Id = 1, Name = "Old quarrel", AttackerId = 1, DefenderId = 3, StartedDay = -900,
            Ended = true, EndedDay = -30, AttackerLosses = 900_000f
        });
        c.Wars.Add(new StrategicWar
        {
            Id = 2, Name = "Orchard war", AttackerId = 0, DefenderId = 1, StartedDay = 400,
            Ended = true, EndedDay = 2300, AttackerLosses = 30_000f, DefenderLosses = 45_000f, AnnexedProvinces = 12
        });
        c.Wars.Add(new StrategicWar
        {
            Id = 3, Name = "Hedge war", AttackerId = 4, DefenderId = 2, StartedDay = 8000,
            AttackerLosses = 2_000f, DefenderLosses = 1_500f
        });
        c.Wars.Add(new StrategicWar { Id = 4, Name = "Paper war", AttackerId = 3, DefenderId = 4, StartedDay = 9000 });
    }

    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Opens();
            Closes();
            PlayedAndWatched();
            Saved();
            OlderSave();
            Capped();
            ByProvinces();
            English();
            Loc.Language = "russian";
            Russian();
        }
        finally { Loc.Language = language; }
    }

    static void Opens()
    {
        var c = World();
        var hash = CampaignFingerprint.Of(c);
        var lines = c.Chronicle.Entries.Count;
        Check(c.Chronicle.OpenChapterYear is null && c.Chronicle.Chapters.Count == 0, "a new book has no chapter, open or closed");
        ChronicleChapters.Step(c, 0, 2024);
        Check(c.Chronicle.OpenChapterYear == 2024 && c.Chronicle.Chapters.Count == 0, "the first day opens a chapter and closes none");
        Check(c.Chronicle.OpenMarks.Length == 4 && c.Chronicle.OpenMarks.Select(m => m.NationId).SequenceEqual(new[] { 0, 1, 2, 3 }),
            "the opening count is every country holding ground, in id order, and not the landless one");
        ChronicleChapters.Step(c, 8765, 2048);
        Check(c.Chronicle.Chapters.Count == 0, "twenty-four years do not close a chapter of twenty-five");
        Check(CampaignFingerprint.Of(c) == hash && c.Chronicle.Entries.Count == lines,
            "opening a chapter records no chronicle line and leaves the fingerprint alone");
        var off = World();
        off.Defines.ChapterYears = 0;
        ChronicleChapters.Step(off, 0, 2024);
        ChronicleChapters.Step(off, 20000, 2080);
        Check(off.Chronicle.OpenChapterYear is null && off.Chronicle.Chapters.Count == 0, "ChapterYears 0 keeps the book without chapters");
    }

    static ChronicleChapter Closed(Campaign c)
    {
        ChronicleChapters.Step(c, 0, 2024);
        Quarter(c);
        ChronicleChapters.Step(c, 9132, 2049);
        return c.Chronicle.Chapters.Count == 1 ? c.Chronicle.Chapters[0] : null;
    }

    static void Closes()
    {
        var c = World();
        var before = CampaignFingerprint.Of(c);
        ChronicleChapters.Step(c, 0, 2024);
        Quarter(c);
        var moved = CampaignFingerprint.Of(c);
        var lines = c.Chronicle.Entries.Count;
        ChronicleChapters.Step(c, 9132, 2049);
        Check(before != moved && CampaignFingerprint.Of(c) == moved && c.Chronicle.Entries.Count == lines,
            "closing a chapter records no chronicle line and leaves the fingerprint alone");
        Check(c.Chronicle.Chapters.Count == 1, "the twenty-fifth year closes the chapter");
        var chapter = c.Chronicle.Chapters[0];
        Check(chapter.Number == 1 && chapter.FromYear == 2024 && chapter.ToYear == 2049 && chapter.FromDay == 0 && chapter.ToDay == 9132,
            "it is chapter one, from the opening day to the closing day");
        Check(chapter.CountriesBefore == 4 && chapter.CountriesAfter == 4 &&
              chapter.PopulationBefore == 10_000_000 && chapter.PopulationAfter == 14_000_000,
            "the world is counted at both ends: countries with ground and their people");
        Check(chapter.Risen.Count == 1 && chapter.Risen[0].NationId == 0 && chapter.Risen[0].LandBefore == 3 && chapter.Risen[0].LandAfter == 4,
            "Alder gained ground");
        Check(chapter.Declined.Count == 1 && chapter.Declined[0].NationId == 1 && chapter.Declined[0].LandAfter == 1,
            "Birch lost ground and is still on the map");
        Check(chapter.FallenCount == 1 && chapter.Fallen.Single().NationId == 2 && chapter.Fallen[0].Name == "Cedar",
            "Cedar is gone from the map");
        Check(chapter.BornCount == 1 && chapter.Born.Single().NationId == 4, "Elm is new on the map");
        Check(chapter.Richer.Count == 1 && chapter.Richer[0].NationId == 0 &&
              Math.Abs(chapter.Richer[0].ShareBefore - 0.4f) < 0.0001f && chapter.Richer[0].ShareAfter > 0.6f,
            "Alder's part of the world's output grew; nobody else's did by a tenth of a point");
        Check(chapter.WarsBegun == 3 && chapter.WarsEnded == 1 && chapter.WarsOpen == 2,
            "a war over before the chapter is not counted; three began, one ended, two go on");
        Check(chapter.Wars.Select(w => w.WarId).SequenceEqual(new[] { 2, 3 }) && chapter.Wars[0].Losses == 75_000f &&
              chapter.Wars[0].EndedDay == 2300 && chapter.Wars[1].EndedDay == -1,
            "the wars named are the costliest first; a war nobody fought is counted and not named");
        Check(c.Chronicle.OpenChapterYear == 2049 && c.Chronicle.OpenMarks.Select(m => m.NationId).SequenceEqual(new[] { 0, 1, 3, 4 }),
            "the next chapter opens on the same day from the same count");
        ChronicleChapters.Step(c, 9133, 2049);
        Check(c.Chronicle.Chapters.Count == 1, "the day after closes nothing");
    }

    static void PlayedAndWatched()
    {
        var played = World(played: true);
        var watched = World(watched: true);
        var nobody = World();
        Check(played.Player is not null && watched.NobodyPlays, "one world is played and one is watched");
        Closed(played);
        Closed(watched);
        Closed(nobody);
        var text = Written(nobody);
        Check(Written(played) == text && Written(watched) == text && text.Contains("Cedar"),
            "the played world, the watched one and one with nobody in it close the same chapter");
        Check(CampaignChronicle.Describe(played, played.Chronicle.Chapters[0]).Lines
                .SequenceEqual(CampaignChronicle.Describe(watched, watched.Chronicle.Chapters[0]).Lines),
            "and it reads the same in both");
    }

    static void Saved()
    {
        var c = World(played: true, mapped: true);
        var first = Closed(c);
        Check(first is { FallenCount: 1, BornCount: 1 } && c.Chronicle.OpenMarks.Length == 4,
            $"a mapped world closes its chapter ({c.ProvinceMap.ProvinceCount} provinces, {c.Chronicle.Chapters.Count} chapter(s), " +
            $"gone {first?.FallenCount}, new {first?.BornCount}, holding ground {c.Chronicle.OpenMarks?.Length})");
        var written = Written(c);
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "chapters"), "chapters");
        Check(saved.Success, "a world with a closed chapter saves and loads: " + saved.Warning);
        var loaded = saved.Campaign;
        loaded.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Check(Written(loaded) == written, "the closed chapter and the open one's count come back as they were saved");
        // The same quarter in a world whose book was never opened: what a save restores of the
        // world itself does not depend on the chapters beside it.
        var plain = World(played: true, mapped: true);
        Quarter(plain);
        Check(plain.Chronicle.Chapters.Count == 0 && plain.Chronicle.OpenChapterYear is null &&
              CampaignFingerprint.Of(plain) == CampaignFingerprint.Of(c), "a world without chapters is the same world");
        var bare = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(plain, "chapters"), "chapters");
        Check(bare.Success && bare.Campaign.Chronicle.Chapters.Count == 0 &&
              CampaignFingerprint.Of(bare.Campaign) == CampaignFingerprint.Of(loaded),
            "and both load as the same world, with chapters or without");
        // The next quarter, in the saved world and in the one that was never saved.
        foreach (var world in new[] { c, loaded })
        {
            Give(world, 4, 3);
            world.Nations[3].Gdp = 700f;
            ChronicleChapters.Step(world, 18263, 2074);
        }
        Check(loaded.Chronicle.Chapters.Count == 2 && loaded.Chronicle.Chapters[1].Number == 2 &&
              loaded.Chronicle.Chapters[1].Fallen.Single().NationId == 1,
            "the loaded world closes chapter two from the count it was saved with");
        Check(Written(loaded) == Written(c), "exactly as the world that was never saved does");
    }

    static void OlderSave()
    {
        var c = World();
        c.Chronicle.RestoreChapters(null);
        Check(c.Chronicle.Chapters.Count == 0 && c.Chronicle.OpenChapterYear is null, "a save from before chapters has none");
        Quarter(c);
        ChronicleChapters.Step(c, 30000, 2106);
        Check(c.Chronicle.Chapters.Count == 0 && c.Chronicle.OpenChapterYear == 2106 && c.Chronicle.OpenDay == 30000,
            "its first day opens a chapter from the world as it is found, and invents no past");
        ChronicleChapters.Step(c, 39132, 2131);
        Check(c.Chronicle.Chapters.Count == 1 && c.Chronicle.Chapters[0].FromYear == 2106 && c.Chronicle.Chapters[0].WarsBegun == 0,
            "and that chapter covers what happened after it opened");
    }

    static void Capped()
    {
        var c = World();
        c.Defines.ChapterYears = 1;
        for (var year = 0; year <= WorldChronicle.ChapterCapacity + 20; year++)
            ChronicleChapters.Step(c, year * 365, 2024 + year);
        var chapters = c.Chronicle.Chapters;
        Check(chapters.Count == WorldChronicle.ChapterCapacity && chapters[^1].Number == WorldChronicle.ChapterCapacity + 20 &&
              chapters[0].Number == 21,
            "the book keeps its newest chapters and their numbers when it is full");
    }

    static void ByProvinces()
    {
        var c = World();
        // Six provinces in two rows; the regions and the owners are the first two regions' and
        // Alder's and Birch's.
        c.AttachProvinceTopology(ProvinceTopology.Build(
            new ushort[] { 2001, 2001, 2002, 2004, 2004, 2005 },
            new ushort[] { 601, 601, 601, 602, 602, 602 }, 3, 2, _ => false));
        var count = c.ProvinceMap.ProvinceCount;
        // The owners as this test means them, whatever opening data an earlier suite left loaded.
        for (var province = 1; province <= count; province++)
            c.ProvinceMap.ProvinceToNation[province] = (ushort)(c.ProvinceMap.ProvinceToState[province] <= 2002 ? 601 : 602);
        ChronicleChapters.Step(c, 0, 2024);
        var held = c.Chronicle.OpenMarks.ToDictionary(m => m.NationId, m => m.Land);
        Check(held.Count == 2 && held[0] + held[1] == count && count > 0,
            "with a province map the ground is counted in provinces, and only owners are countries");
        var owners = c.ProvinceMap.ProvinceToNation;
        var taken = 0;
        for (var province = 1; province <= count; province++)
            if (owners[province] == 602) { owners[province] = 601; taken++; }
        ChronicleChapters.Step(c, 9132, 2049);
        var chapter = c.Chronicle.Chapters.Single();
        Check(chapter.Risen.Single().NationId == 0 && chapter.Risen[0].LandAfter - chapter.Risen[0].LandBefore == taken &&
              chapter.Fallen.Single().NationId == 1 && chapter.Born.Count == 0,
            "provinces that changed owner are the ground gained, and the country that lost its last is gone");
    }

    static void English()
    {
        var c = World(played: true);
        var chapter = Closed(c);
        var hash = CampaignFingerprint.Of(c);
        var text = CampaignChronicle.Describe(c, chapter);
        Check(text.Number == 1 && text.Title == "Chapter 1: 2024–2049" && text.Years == "2024–2049",
            "the title is the number of the chapter and its years: " + text.Title);
        Check(text.Lead == "Countries on the map: 4, were 4. People in the world: 14M, were 10M.", "the lead counts the world: " + text.Lead);
        var cedar = Loc.Get("Cedar");
        Check(cedar == "Cedar", "the English country label stays Cedar");
        string[] expected =
        {
            "Gained the most ground, in provinces: Alder (+1).",
            "Lost the most ground, in provinces: Birch (−1).",
            $"Gone from the map: {cedar}.",
            "New on the map: Elm.",
            "A larger part of the world economy: Alder (40% → 66.7%).",
            "Wars begun: 3. Ended: 1. Still being fought: 2.",
            "Orchard war, 2025–2030. Losses: 75k. Provinces that changed hands: 12.",
            "Hedge war, since 2045. Losses: 3.5k."
        };
        Check(text.Lines.SequenceEqual(expected), "the chapter reads:\n  " + string.Join("\n  ", text.Lines));
        var all = CampaignChronicle.Chapters(c);
        Check(all.Count == 1 && all[0].Title == text.Title && CampaignFingerprint.Of(c) == hash, "reading the chapters changes nothing");
        var line = NewsFeed.ChapterLine(c, chapter);
        Check(line.Sequence == -1 && line.Kind == CampaignChronicle.ChapterKind && line.Day == 9132 &&
              line.Text == text.Title + ". " + text.Lead && NewsFeed.Importance(line.Kind) == 3,
            "as news it is one line of the highest importance, numbered below every chronicle line");
        var pacer = new DealOrForce.Simulation.Shell.ShellNewsPacer();
        var priority = DealOrForce.Simulation.Shell.ShellNewsPacer.ClassifyPriority(line, urgent: false, involvesPlayer: false,
            NewsFeed.Importance(line.Kind));
        Check(priority == DealOrForce.Simulation.Shell.ShellNewsPriority.Crisis && pacer.Offer(line, "shell.ws.modal.chapter_pill", priority, urgent: false) &&
              !pacer.Offer(line, "shell.ws.modal.chapter_pill", priority, urgent: false) &&
              Loc.Get("shell.ws.modal.chapter_pill") == "Chapter" && Loc.Format("shell.ws.modal.chapter_pill_fmt", 1) == "CHAPTER 1",
            "the news card takes it once, ahead of routine news, under the heading Chapter");
        // What the interface has still to announce: nothing a world came with, then each chapter once.
        var watch = new DealOrForce.Simulation.Shell.ShellChapterWatch();
        Check(watch.Fresh(null).Count == 0 && watch.Fresh(c).Count == 0 && watch.Fresh(c).Count == 0,
            "a world met with a closed chapter announces none: it is read in the book");
        ChronicleChapters.Step(c, 18263, 2074);
        ChronicleChapters.Step(c, 27394, 2099);
        var fresh = watch.Fresh(c);
        Check(fresh.Count == 2 && fresh[0].Sequence == -2 && fresh[1].Sequence == -3 && fresh[1].Day == 27394 && watch.Fresh(c).Count == 0,
            "chapters closed since are announced once each, oldest first");
        var other = World();
        Check(watch.Fresh(other).Count == 0 && watch.Fresh(c).Count == 0, "and another world begins the watch again");
        var still = World();
        ChronicleChapters.Step(still, 0, 2024);
        ChronicleChapters.Step(still, 9132, 2049);
        var quiet = CampaignChronicle.Describe(still, still.Chronicle.Chapters[0]).Lines;
        Check(quiet.SequenceEqual(new[] { "No country gained or lost ground.", "Wars begun: 0. Ended: 0. Still being fought: 0." }),
            "a quarter in which nothing moved says so:\n  " + string.Join("\n  ", quiet));
        Check(CampaignChronicle.Chapters(World()).Count == 0, "a book without chapters reads as an empty list");
    }

    static void Russian()
    {
        var c = World();
        var text = CampaignChronicle.Describe(c, Closed(c));
        Check(text.Title == "Глава 1: 2024–2049", "по-русски глава названа: " + text.Title);
        // The fixture's Cedar is also a translated atlas entry. Elm has no such entry.
        var cedar = Loc.Get("Cedar");
        Check(cedar == "Сидар", "по-русски название переведено: " + cedar);
        Check(text.Lines.Contains($"Исчезли с карты: {cedar}.") && text.Lines.Contains("Появились на карте: Elm.") &&
              text.Lines.Contains("Войн началось: 3. Закончилось: 1. Ещё идёт: 2."),
            "и читается по-русски:\n  " + text.Lead + "\n  " + string.Join("\n  ", text.Lines));
        foreach (var line in text.Lines.Append(text.Lead).Append(text.Title))
            Check(!line.Contains("chapter.") && !line.Contains("{"), "без ключей и пустых мест: " + line);
    }
}
