// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

public static class ModifierOrderTests
{
    private const string Spirit = "qa_order_spirit";
    private const string Policy = "qa_order_decision";
    private const string Event = "qa_order_event";

    private sealed record Layer(string Id, int Days);
    private static readonly Layer First = new("first", 16);
    private static readonly Layer Second = new("second", 18);
    private static readonly Layer Missing = new("missing", 0);

    [TestSuite("--modifier-order-only", IncludeInDefaultRun = false,
        Description = "Modifier grants across scenario switches and ordered data packages")]
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("dof-modifier-order-");
        try
        {
            WriteLayer(temp, First);
            WriteLayer(temp, Second);
            Scenarios(temp);
            Packages(temp);
        }
        finally
        {
            Enter(2024);
            new ModLoader().ApplyCampaignData(World());
            temp.Delete(true);
        }
    }

    private static void Check(bool passed, string claim)
    {
        if (!passed) throw new InvalidOperationException("Modifier order: " + claim);
        Console.WriteLine("PASS modifier order " + claim);
    }

    private static void Write(DirectoryInfo root, string file, object data)
    {
        var path = Path.Combine(root.FullName, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(data));
    }

    private static void WriteLayer(DirectoryInfo parent, Layer layer)
    {
        var (id, days) = layer;
        var root = parent.CreateSubdirectory(id);
        Write(root, "manifest.json", new { id, name = id, version = "1.0", enabled = false });
        Write(root, "common/modifiers/order.json", new { qa_order_spirit = new { name = id, days } });
        Write(root, "common/scripted_effects/order.json", new { qa_order_script = new { add_modifier = new { qa_order_spirit = 0 } } });
        Write(root, "common/decisions/order.json", new { qa_order_decision = new { name = id, effects = new { use = "qa_order_script" } } });
        var choice = new { title = id, effects = new { add_modifier = new { qa_order_spirit = days + 1 } } };
        Write(root, "events/order.json", new { qa_order_event = new { title = id, description = id, options = new[] { choice } } });
    }

    private static Campaign World()
    {
        var world = new Campaign(589) { ScenarioId = ScenarioHistory.Folder, HistoryFolder = ScenarioHistory.Folder };
        world.AddNation(new Nation { Id = 0, MapIndex = 10, Tag = "KOR", Iso = "KOR", Name = "Korea",
            Population = 10_000_000, Gdp = 80, Treasury = 10, Government = "presidential_republic" }, true);
        return world;
    }

    private static void Enter(int start, DirectoryInfo extra = null)
    {
        var year = start.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ScenarioHistory.Use(year);
        var folders = year == "2024" ? Array.Empty<string>() :
            ScenarioWorld.Read(Path.Combine(GameDataLoader.DataFolder("scenarios", year), "scenario.json")).ContentFolders();
        ScenarioContent.Use(extra is null ? folders : folders.Append(extra.FullName));
    }

    private static void Scenarios(DirectoryInfo root)
    {
        Enter(2024);
        CheckAbsent("start");
        var lone = root.CreateSubdirectory("only");
        Write(lone, "common/modifiers/order.json", new { qa_order_spirit = new { days = 37 } });
        ScenarioContent.Use(new[] { lone.FullName });
        Check(ModifierCatalog.Get(Spirit)?.Days == 37, "a layer with modifiers alone");
        Enter(2024);
        CheckAbsent("leaving a declaration-only layer");
        foreach (var year in new[] { 1619, 1854, 2024, 1854, 1619, 2024 })
        {
            if (year == 2024) { Enter(year); CheckAbsent("base campaign"); continue; }
            var layer = year == 1619 ? First : Second;
            Enter(year, root.CreateSubdirectory(layer.Id));
            CheckGrants("scenario " + year, layer);
        }
    }

    private static ModLoader Load(DirectoryInfo root, params Layer[] layers)
    {
        var order = layers.Select(layer => layer.Id).ToArray();
        var selection = new ContentSelection();
        foreach (var id in order) selection.Mods[id] = true;
        selection.ModOrder.AddRange(order);
        var loader = new ModLoader();
        loader.Discover(new[] { root.FullName }, selection, includeDlc: false);
        if (!loader.Packages.Select(p => p.Manifest.Id).SequenceEqual(order))
            throw new InvalidOperationException("Unexpected package order");
        loader.ApplyCampaignData(World());
        return loader;
    }

    private static void Packages(DirectoryInfo root)
    {
        foreach (var year in new[] { 2024, 1619, 1854, 2024, 1854, 1619, 2024 })
        {
            Enter(year);
            if (year == 2024) { Load(root); CheckAbsent("empty package set"); continue; }
            var layer = year == 1619 ? First : Second;
            var one = Load(root, layer);
            Check(one.ErrorCount == 0, "valid same-package grant in " + year);
            CheckGrants("package " + year, layer);
        }
        Load(root, First, Second);
        CheckGrants("forward overlays", Second);
        Load(root, Second, First);
        CheckGrants("reverse overlays", First);
        var empty = new ModLoader();
        empty.ClearInactiveScripts();
        CheckAbsent("fresh campaign after disabling the last package");
        var marker = ModifierCatalog.Get("war_economy");
        empty.ClearInactiveScripts();
        Check(marker is not null && ReferenceEquals(ModifierCatalog.Get("war_economy"), marker), "the next clean campaign keeps its catalogues");
        CheckInvalid(root);
    }

    private static void CheckInvalid(DirectoryInfo root)
    {
        var bad = root.CreateSubdirectory(Missing.Id);
        Write(bad, "manifest.json", new { id = Missing.Id, name = "Missing", enabled = false });
        Write(bad, "common/decisions/order.json", new { qa_order_decision = new
            { effects = new { add_modifier = new { qa_order_spirit = 4 } } } });
        var loader = Load(root, Missing);
        Check(loader.Packages.Single().Errors.Any(s => s.Contains(Spirit) && s.Contains("add_modifier")) &&
            DecisionCatalog.Find(Policy)?.Effect?.Grants.Count == 0, "unknown modifier remains an error after disabling its provider");
        Load(root);
        CheckAbsent("final cleanup");
    }

    private static void CheckAbsent(string step) =>
        Check(ModifierCatalog.Get(Spirit) is null && DecisionCatalog.Find(Policy) is null &&
            !EventCatalog.All.Any(e => e.Id == Event), step + " has no previous grants");

    private static void CheckGrants(string step, Layer layer)
    {
        var (expected, days) = layer;
        var entry = DecisionCatalog.Find(Policy);
        Check(ModifierCatalog.Get(Spirit)?.Name == expected && entry?.Name == expected, step + " precedence");
        var world = World();
        entry?.Effect?.Apply(world, world.Player);
        Check(world.Player.Modifiers.SingleOrDefault(m => m.Id == Spirit)?.ExpiresDay == world.ElapsedDays + days,
            step + " actually grants the modifier with its own lifetime");
        EventCatalog.All.Single(e => e.Id == Event).Options.Single().Effect.Apply(world, world.Player);
        Check(world.Player.Modifiers.Single(m => m.Id == Spirit).ExpiresDay == world.ElapsedDays + days + 1,
            step + " event uses the current override");
    }
}
