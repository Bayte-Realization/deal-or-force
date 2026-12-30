// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class DockyardLessonTests
{
    private const string Mod = "dockyard_lesson";
    private const string Bookmark = "dockyard_1618";
    private const string Topic = "dockyard_convoys";
    private const string SituationFile = "common/situations/90_dover.json";

    [TestSuite("--dockyard-lesson-only", IncludeInDefaultRun = false,
        Description = "An opt-in workshop bookmark, its year gate, opening roll, fleet and historical hull costs.")]
    public static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("dockyard");
        using var catalogs = new ScenarioCatalogScope();
        try
        {
            var loader = Install(sandbox.Folder);
            var root = loader.Packages.Single().PhysicalRoot;
            var entries = ScenarioLibrary.Discover([root], null);
            var lesson = entries.Single(e => e.Id == Bookmark);
            var world = ScenarioLibrary.ReadMechanics(lesson);
            Check(world.Date.Year == 1618 && world.HistoryFolder == "1619", "alternate start");
            Check(ScenarioHistory.IdentityFolder == "1619", "opening identities");
            Seed(world);
            CheckRoll(world);
            loader.ApplyCampaignData(world);
            Check(loader.Packages.Single().Errors.Count == 0, "data overlay rejected");
            CheckFleet(world);
            CheckCalendar(world);
            CheckModern(loader, entries.Single(e => e.Id == "2024"));
            CheckTreeEditing(root);
            sandbox.Passed();
            Console.WriteLine("PASS dockyard lesson");
        }
        finally
        {
            ModJsonPatcher.Reset();
            ModOverlayPolicy.Reset();
            MilitaryBootstrap.ResetPersonnel();
            WorldSituationCatalog.ResetCatalog();
        }
    }

    private static ModLoader Install(string sandbox)
    {
        var source = Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), "..", "mods", "_templates", Mod));
        var templates = Path.Combine(sandbox, "_templates");
        var copy = Path.Combine(templates, Mod);
        foreach (var file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var report = ModValidator.ValidateMod(copy);
        Check(report.IsValid, report.FormatSummary());
        var choice = new ContentSelection();
        Check(ModLoader.Preview(choice, [templates]).EnabledCount == 0, "enabled by default");
        choice.Mods[Mod] = true;
        Check(ModLoader.Preview(choice, [sandbox]).EnabledCount == 0, "nested template discovered");
        var loader = ModLoader.Preview(choice, [templates]);
        Check(loader.Packages.Single().Manifest.Id == Mod, "explicit selection");
        Check(!ScenarioLibrary.Discover([], null).Any(e => e.Id == Bookmark), "base includes lesson");
        return loader;
    }

    private static void CheckRoll(Campaign world)
    {
        var book = HistoricalOpeningForces.Read();
        var model = HistoricalInfantry.Current(world);
        var roll = book?.Opening(world, world.Player, model);
        Check(roll == new HistoricalOpeningForces.Roll(12_000, 6_000), "last opening roll");
        Check(MilitaryBootstrap.Personnel("ENG", world.Player.Population) == 12_000, "standing strength");
    }

    private static void Seed(Campaign c)
    {
        foreach (var tag in new[] { "ENG", "BOH", "HAB" })
        {
            var id = c.Nations.Count;
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = tag, CapitalName = tag, Population = 1_000_000, Gdp = 1 });
        }
        c.ConfigureSinglePlayer(0);
        MilitaryBootstrap.Seed(c);
        Check(c.Armies.Where(a => a.NationId == c.Player.Id).Sum(a => a.Personnel) == 12_000, "fielded soldiers");
        NavalBootstrap.Seed(c);
        WarBootstrap.Seed(c);
        Check(c.Wars.Count == 1, "one opening war");
    }

    private static void CheckFleet(Campaign c)
    {
        var fleet = c.Fleets.Single(f => f.NationId == c.Player.Id);
        Check(fleet.Name == "Dover" && fleet.Hulls == 12 && fleet.Establishment == 12, "one replacement fleet");
        Check(MathF.Abs(ShipPrices.HullCost(c) - .000045f) < 1e-10f, "standard hull price");
    }

    private static void CheckCalendar(Campaign c)
    {
        var definition = WorldSituationCatalog.Find(Topic);
        Check(definition is { MinYear: 1618, MaxYear: 1618, MinStartDay: 7 }, "catalogue dates");
        foreach (int year in new[] { 1617, 1619, 1854, 1986, 2024 })
        {
            c.Date = new GameDate(year, 9, 8);
            Check(WorldSituations.TryTriggerOrganic(c, Topic, true) is null, "forced outside window");
        }
        c.Date = new GameDate(1618, 9, 1);
        Check(WorldSituations.TryTriggerOrganic(c, Topic) is null, "too early");
        c.RestoreRuntimeState(new GameDate(1618, 9, 8), 7, true, c.Random.State, 0,
            [0], 0, c.NextBattleId, c.MapRevision, true, null, null, null, null);
        WorldSituations.Tick(c);
        Check(c.WorldSituations.Single().DefinitionId == Topic, "first weekly review");
    }

    private static void CheckModern(ModLoader loader, ScenarioEntry stock)
    {
        var modern = ScenarioLibrary.ReadMechanics(stock);
        loader.ApplyCampaignData(modern);
        Check(modern.Date.Year == 2024 && modern.Defines.HullPrice1619 == .00010f, "global define leaked");
        Check(ShipPrices.HullCost(modern) == .9f, "modern price");
        Check(WorldSituations.TryTriggerOrganic(modern, Topic, true) is null, "modern gate");
    }

    private static void CheckTreeEditing(string root)
    {
        var original = File.ReadAllText(Path.Combine(root, SituationFile));
        Check(ContentWorkbench.IsEditable(SituationFile), "editor file");
        var revised = ContentWorkbench.SetValue(original, "/" + Topic + "/max_year", "1620", SituationFile);
        ContentWorkbench.Validate(SituationFile, revised);
        using var doc = JsonDocument.Parse(revised);
        WorldSituationCatalog.Merge(doc.RootElement);
        Check(WorldSituationCatalog.Find(Topic) is { MinYear: 1618, MaxYear: 1620 }, "integer edit");
        var quoted = ContentWorkbench.SetValue(revised, "/" + Topic + "/max_year", "\"1650\"", SituationFile);
        using var invalid = JsonDocument.Parse(quoted);
        WorldSituationCatalog.Merge(invalid.RootElement);
        Check(WorldSituationCatalog.Find(Topic).MaxYear == 1620, "quoted year ignored");
        Check(File.ReadAllText(Path.Combine(root, SituationFile)) == original, "editor wrote during preview");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Dockyard lesson: " + detail);
    }
}
