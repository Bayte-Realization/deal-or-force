using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

/// <summary>
/// "While you were not watching": when the report is due (the watch), what it says (the report),
/// and that neither changes anything in the world.
/// </summary>
public static class AbsenceReportTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL absence report: " + text);
        _passed++;
        Console.WriteLine("PASS absence report: " + text);
    }

    [TestSuite("--absence-report-only", Order = 2913, IncludeInDefaultRun = true,
        Description = "The card after a stretch of fast time: when it is due and what it says")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Away();
            Interrupted();
            Dialogs();
            Reports();
            Watched();
            Quiet();
            Loc.Language = "russian";
            Russian();
            Wired();
        }
        finally { Loc.Language = language; }
        Console.WriteLine("absence report: " + _passed + " checks");
    }

    /// <summary>The watch with a hand on the clock: it answers Count by itself, as the card does.</summary>
    sealed class Clock
    {
        public readonly Campaign World = AbsenceReportTests.World();
        public readonly ShellAbsenceWatch Watch = new();
        public int Day = 100;
        public bool Paused, Screen, Panel, Dialog;
        public int Speed = 8;

        public AbsenceAsk Frame(double delta = 0.016)
        {
            var ask = Watch.Step(World, Day, Paused, Speed, Screen, Panel, Dialog, delta);
            if (ask == AbsenceAsk.Count)
            {
                var mark = AbsenceReport.Begin(World);
                mark.Day = Day;
                Watch.Begin(mark);
            }
            return ask;
        }

        public AbsenceAsk Run(int days)
        {
            var last = AbsenceAsk.Nothing;
            for (var day = 0; day < days; day++) { Day++; last = Frame(); }
            return last;
        }

        /// <summary>The clock stands for two seconds: whether a report was asked for.</summary>
        public bool Stop()
        {
            Paused = true;
            for (var frame = 0; frame < 125; frame++)
                if (Frame() == AbsenceAsk.Report) { Watch.Reported(); return true; }
            return false;
        }

        public bool Slow(int speed)
        {
            Speed = speed;
            for (var frame = 0; frame < 125; frame++)
            {
                if (frame % 10 == 0) Day++;
                if (Frame() == AbsenceAsk.Report) { Watch.Reported(); return true; }
            }
            return false;
        }
    }

    static void Away()
    {
        var clock = new Clock();
        Check(clock.Frame() == AbsenceAsk.Count && clock.Watch.Mark is not null, "fast time begins an absence: the world is counted");
        Check(clock.Run(400) == AbsenceAsk.Dismiss, "while the world runs on, an older card has no business on the screen");
        Check(clock.Stop(), "a pause after more than a year asks for the report");
        Check(!clock.Stop(), "and asks once");
        clock = new Clock();
        clock.Frame();
        clock.Run(400);
        Check(clock.Slow(6), "so does a slower speed");
        clock = new Clock { Speed = 7 };
        clock.Frame();
        clock.Run(364);
        Check(!clock.Stop(), "less than a year does not");
        clock.Paused = false;
        clock.Run(364);
        Check(!clock.Stop(), "and two stretches of less than a year, with the clock stopped between them, do not add up");
        clock = new Clock { Speed = 7 };
        clock.Frame();
        clock.Run(365);
        Check(clock.Stop(), "a year at speed 7 does");
        clock = new Clock { Speed = 6 };
        clock.Run(2000);
        Check(!clock.Stop(), "six years at speed 6 do not");
        clock = new Clock();
        clock.Frame();
        clock.Run(200);
        clock.Paused = true;
        clock.Frame(0.1);
        clock.Frame(0.1);
        clock.Paused = false;
        clock.Run(200);
        Check(clock.Stop(), "a stutter of the clock does not cut a stretch in two");
        clock = new Clock();
        clock.Frame();
        clock.Run(500);
        clock.Paused = true;
        Check(clock.Frame(0.3) == AbsenceAsk.Nothing && clock.Frame(0.3) == AbsenceAsk.Nothing && clock.Frame(0.3) == AbsenceAsk.Report && clock.Frame(0.3) == AbsenceAsk.Report,
            "a pause has to settle first, and the question stands until it is answered");
    }

    static void Interrupted()
    {
        var clock = new Clock();
        clock.Frame();
        clock.Run(300);
        clock.Screen = true;
        Check(clock.Frame() == AbsenceAsk.Nothing && clock.Watch.Mark is null, "a screen opened over the map ends the absence");
        clock.Run(20);
        clock.Screen = false;
        clock.Run(100);
        Check(!clock.Stop(), "and the days before it do not count");
        clock = new Clock { Panel = true };
        clock.Frame();
        clock.Run(400);
        Check(clock.Stop(), "a panel left open from before says nothing about who is looking");
        clock = new Clock();
        clock.Frame();
        clock.Run(300);
        clock.Panel = true;
        clock.Run(100);
        Check(!clock.Stop(), "a panel opened in the middle does");
        clock = new Clock();
        clock.Frame();
        clock.Run(400);
        clock.Paused = true;
        clock.Screen = true;
        clock.Frame();
        clock.Screen = false;
        Check(!clock.Stop(), "whoever opens a screen the moment they come back is not told");
        clock = new Clock();
        clock.Frame();
        clock.Run(400);
        Check(clock.Watch.Step(World(), clock.Day, true, 8, false, false, false, 2.0) == AbsenceAsk.Nothing && clock.Watch.Mark is null, "another world is another story");
        Check(clock.Watch.Step(null, 0, false, 8, false, false, false, 1.0) == AbsenceAsk.Nothing, "and no world is none");
    }

    static void Dialogs()
    {
        var clock = new Clock();
        clock.Frame();
        clock.Run(300);
        clock.Paused = true;
        clock.Dialog = true;
        for (var frame = 0; frame < 200; frame++) clock.Frame();
        clock.Dialog = false;
        clock.Paused = false;
        clock.Run(100);
        Check(clock.Stop(), "an event the game puts up does not break the stretch");
        clock = new Clock();
        clock.Frame();
        clock.Run(400);
        clock.Paused = true;
        clock.Dialog = true;
        var asked = false;
        for (var frame = 0; frame < 200; frame++) asked |= clock.Frame() == AbsenceAsk.Report;
        Check(!asked, "nothing is laid over a dialog waiting for an answer");
        clock.Dialog = false;
        Check(clock.Stop(), "the card comes when the dialog is gone and the clock still stands");
    }

    static Campaign World(bool played = true)
    {
        var c = new Campaign(20261202) { ScenarioId = "absence" };
        string[] names = { "Alder", "Birch", "Cedar", "Dogwood", "Elm" };
        float[] output = { 400f, 300f, 200f, 100f, 50f };
        for (var id = 0; id < names.Length; id++)
            c.AddNation(new Nation
            {
                Tag = "AW" + id, Name = names[id], MapIndex = 801 + id, Gdp = output[id], Population = 1_000_000L * (id + 1), IsHuman = played && id == 0
            });
        int[] owners = { 0, 0, 0, 1, 1, 2, 3 };
        for (var index = 0; index < owners.Length; index++)
            c.States.Add(new ScenarioState
            {
                Id = "away_region_" + index, Name = "Region " + index, NationId = c.Nations[owners[index]].Tag,
                MapIndex = 2201 + index, NationMapIndex = c.Nations[owners[index]].MapIndex, Population = 100_000
            });
        c.InvalidateStateIndex();
        if (played) c.SetPlayer(0);
        else c.ObserverMode = true;
        return c;
    }

    static void Give(Campaign c, int region, int nationId)
    {
        c.States[region].NationMapIndex = c.Nations[nationId].MapIndex;
        c.States[region].NationId = c.Nations[nationId].Tag;
        c.InvalidateStateIndex();
    }

    /// <summary>Alder takes a region of Birch, Cedar's land becomes Elm's, an old war goes on and a new one is fought and ended.</summary>
    static AbsenceMark Years(Campaign c)
    {
        c.Wars.Add(new StrategicWar { Id = 1, Name = "Old quarrel", AttackerId = 3, DefenderId = 1, StartedDay = -9000, AttackerLosses = 5_000_000f, AnnexedProvinces = 40 });
        c.Wars.Add(new StrategicWar { Id = 2, Name = "Orchard war", AttackerId = 0, DefenderId = 1, StartedDay = 0, AttackerLosses = 10_000f });
        var mark = AbsenceReport.Begin(c);
        Give(c, 3, 0);
        Give(c, 5, 4);
        c.Nations[0].Gdp = 900f;
        c.Nations[0].Population = 3_000_000;
        c.Wars[0].AttackerLosses = 5_004_000f;
        c.Wars[1].DefenderLosses = 80_000f;
        c.Wars[1].AnnexedProvinces = 12;
        c.Wars[1].Ended = true;
        c.Wars.Add(new StrategicWar { Id = 3, Name = "Hedge war", AttackerId = 4, DefenderId = 2, StartedDay = 0, AttackerLosses = 900f });
        return mark;
    }

    static void Reports()
    {
        var c = World();
        var mark = Years(c);
        var hash = CampaignFingerprint.Of(c);
        var lines = c.Chronicle.Entries.Count;
        // The report is made on a later day than it was begun; this world has no clock to run.
        mark.Day = -800;
        c.Wars[1].EndedDay = 0;
        c.Wars[1].StartedDay = -900;
        c.Wars[2].StartedDay = -100;
        hash = CampaignFingerprint.Of(c);
        var card = AbsenceReport.Compose(c, mark);
        var world = string.Join("\n", card.World);
        Check(card.Title == "While you were not watching" && card.Span.Contains(" – "), "the card has a title and says which time it is about");
        Check(card.World[0].Contains("Alder (+1)") && world.Contains("Birch (−1)"), "who gained and who lost ground, in the chronicle's words");
        Check(world.Contains("Cedar") && world.Contains("Elm"), "who is gone and who is new");
        var orchard = card.World.ToList().FindIndex(line => line.Contains("90") || line.Contains("80"));
        Check(card.World.Count(line => line.Contains("Losses in this time")) == 2, "the two costliest wars, and no third");
        Check(orchard >= 0 && card.World[orchard].Contains("80k") && card.World[orchard].Contains("12"), "a war is weighed by what it cost in this time: 80 thousand and twelve provinces");
        Check(card.World.Any(line => line.Contains("4k")) && !world.Contains("5M"), "and an old war by what was added to it, not by its whole history");
        Check(card.OwnTitle == "Alder" && card.Own.Any(line => line.Contains("4") && line.Contains("3") && line.StartsWith("Provinces")) &&
              card.Own.Any(line => line.Contains("3M") && line.Contains("1M")) && card.Own.Any(line => line.StartsWith("Share of world output")) &&
              card.Own.Any(line => line.StartsWith("Wars: 0, were 1")), "the player's own country: land, people, output, wars");
        Check(card.World.Count <= 6 && card.Own.Count <= 4, $"it is a card and not a page ({card.World.Count} and {card.Own.Count} lines)");
        Check(CampaignFingerprint.Of(c) == hash && c.Chronicle.Entries.Count == lines && c.Chronicle.Chapters.Count == 0, "neither counting nor telling changes anything in the world or in its chronicle");

        // A chapter of the same time still counts a war's whole cost, as it always has.
        var book = World();
        ChronicleChapters.Step(book, -900, 2024);
        Years(book);
        book.Wars[1].StartedDay = -800;
        book.Wars[1].EndedDay = -1;
        ChronicleChapters.Step(book, 9132, 2049);
        Check(book.Chronicle.Chapters[0].Wars[0].Losses > 5_000_000f, "the chronicle's chapters are told as before");

        var lost = World();
        var before = AbsenceReport.Begin(lost);
        foreach (var region in new[] { 0, 1, 2 }) Give(lost, region, 1);
        Check(AbsenceReport.Compose(lost, before).Own.First() == "No land is left.", "a country that lost everything is told so");
    }

    static void Watched()
    {
        var c = World(played: false);
        var mark = Years(c);
        var card = AbsenceReport.Compose(c, mark);
        Check(card.Own.Count == 0 && card.OwnTitle.Length == 0 && card.World.Count > 0, "a watcher of the whole world has no own country on the card");
        c = World();
        mark = Years(c);
        c.SetPlayer(1);
        Check(AbsenceReport.Compose(c, mark).Own.Count == 0, "nor has one who took another seat in between");
    }

    static void Quiet()
    {
        var c = World();
        var card = AbsenceReport.Compose(c, AbsenceReport.Begin(c));
        Check(card.World.Count == 1 && card.World[0] == Loc.Get("chapter.borders_still") && card.Own.Any(line => line == "Provinces: 3, as before."),
            "years in which nothing moved are told in a line");
        Check(AbsenceReport.Begin(null) is null && AbsenceReport.Compose(null, null) is null, "no world, no report");
    }

    static void Russian()
    {
        var c = World();
        var mark = Years(c);
        var card = AbsenceReport.Compose(c, mark);
        Check(card.Title == "Пока вы не смотрели" && card.Own.Any(line => line == "Провинций: 4, было 3.") && card.World[0].StartsWith("Больше всех приобрели"), "the card speaks Russian");
        Check(card.World.Any(line => line.Contains("тыс.")) && card.World.Concat(card.Own).All(line => !line.Contains("..")), "and puts one full stop after a shortened word");
    }

    static void Wired()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { root }.Concat(path).ToArray()));
        Check(SettingsCatalog.Of("ui_while_away") is { Kind: SettingKind.Toggle, Default: true, Category: "interface" } ||
              Source("game", "common", "settings", "48_while_away.json").Contains("\"ui_while_away\""), "a setting turns the card off");
        var card = Source("Scripts", "ui", "Shell", "ShellAwayCardView.cs");
        Check(card.Contains("SettingsCatalog.Flag(Setting)") && card.Contains("touch ? new Vector2(44, 44)"), "the card asks the setting and has a button for a finger");
        var orchestrator = Source("Scripts", "ui", "Shell", "ShellOrchestrator.cs");
        Check(orchestrator.Contains("AwayCard.Build();") && orchestrator.Contains("AwayCard.Layout(profile);") && orchestrator.Contains("AwayCard.Tick(delta);") &&
              orchestrator.Contains("AwayCard.SetModalObscured(obscured);"), "the shell builds it, lays it out and lets it watch");
        foreach (var name in new[] { "ShellAwayCardView.cs", "ShellFilmButton.cs", "ShellMessageModalView.cs", "ShellOrchestrator.cs", "NewShellUI.cs" })
            Check(File.ReadAllLines(Path.Combine(root, "Scripts", "ui", "Shell", name)).Length < 800, name + " stays under 800 lines");
    }
}
