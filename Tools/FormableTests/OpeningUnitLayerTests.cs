// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class OpeningUnitLayerTests
{
    [TestSuite("--opening-unit-layers-only", IncludeInDefaultRun = false,
        Description = "Two generated openings, load order, clean switch and preserved live armies and ships")]
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("dof-opening-units-");
        try
        {
            WritePackages(temp.FullName);
            var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null);
            foreach (var year in new[] { "2024", "1619" })
                Compare(temp.FullName, entries.Single(e => e.Id == year));
            Console.WriteLine("PASS opening unit layers, repeat, vanilla and restore");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ModJsonPatcher.Reset();
            MilitaryBootstrap.ResetPersonnel();
            UnitTypeCatalog.ResetCatalog();
            temp.Delete(true);
        }
    }

    private static void Compare(string root, ScenarioEntry entry)
    {
        var clean = Discover(Array.Empty<string>());
        var baseline = Open(clean, entry);
        var original = CampaignFingerprint.Of(baseline);
        var loader = Discover(new[] { root });
        Require(loader.Packages.Count == 2, "package selection");
        var first = Open(loader, entry);
        Check(first);
        var hash = CampaignFingerprint.Of(first);
        var second = Open(loader, entry);
        Check(second);
        Require(CampaignFingerprint.Of(second) == hash, entry.Id + " same seed, second opening");
        if (entry.Id == "1619") CheckRestore(loader, second);
        clean = Discover(Array.Empty<string>());
        var plain = Open(clean, entry);
        Require(CampaignFingerprint.Of(plain) == original, entry.Id + " vanilla after packages");
    }

    private static ModLoader Discover(string[] folders)
    {
        var loader = new ModLoader();
        loader.Discover(folders, new ContentSelection(), includeDlc: false);
        return loader;
    }

    private static Campaign Open(ModLoader loader, ScenarioEntry entry)
    {
        var c = loader.CreateWithUnitHistory(entry, () => ScenarioLibrary.Create(entry, 42));
        if (loader.Packages.Count == 0) return c;
        Check(c);
        var armies = c.Armies.ToArray();
        var fleets = c.Fleets.ToArray();
        loader.ApplyCampaignData(c);
        Require(c.Armies.SequenceEqual(armies) && c.Fleets.SequenceEqual(fleets), "late binding replaced units");
        return c;
    }

    private static void Check(Campaign c)
    {
        bool early = c.ScenarioId == "1619";
        var n = c.NationByTag(early ? "SCO" : "KOR");
        var troops = c.Armies.Where(a => a.NationId == n.Id).ToArray();
        var ship = c.Fleets.Single(f => f.NationId == n.Id);
        Require(troops.Sum(a => a.Personnel) == (early ? 5600 : 45000), "active and load order");
        Require(troops.All(a => a.MaxPersonnel == (early ? 2800 : 15000)), "template available at first seed");
        Require(ship.Name == "Selected" && ship.Hulls == 5, "navy and bookmark order");
        if (!early) Require(!c.Fleets.Any(f => f.NationId == c.NationByTag("JPN").Id), "explicit empty navy");
    }

    private static void CheckRestore(ModLoader loader, Campaign c)
    {
        Require(ScenarioWorldCheck.AttachMap(c, out _), "map");
        var owner = c.NationByTag("SCO");
        var unit = c.Armies.First(a => a.NationId == owner.Id);
        var fleet = c.Fleets.Single(f => f.NationId == owner.Id);
        unit.Personnel -= 11;
        unit.Strength = unit.Personnel / (float)unit.MaxPersonnel;
        fleet.Hulls -= 2;
        fleet.Name = "Survivor";
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Require(result.Success, "restore");
        var restored = result.Campaign;
        MilitaryBootstrap.ResetPersonnel();
        loader.RefreshUnitCatalogs(restored);
        Require(MilitaryBootstrap.Personnel("SCO", 0) == 3200, "restored daily table");
        Require(restored.Fleets.Single(f => f.Id == fleet.Id).Hulls == 3, "catalogue refresh replaced live ships");
        loader.ApplyCampaignData(restored);
        Require(restored.Armies.Single(a => a.Id == unit.Id).Personnel == 2789, "actual soldiers restored");
        var current = restored.Fleets.Single(f => f.Id == fleet.Id);
        Require(current.Name == "Survivor" && current.Hulls == 3, "ship damage and name restored");
    }

    private static void WritePackages(string root)
    {
        var files = new (string Name, string Value)[]
        {
            ("first/manifest.json", """{"id":"opening_first","enabled":true,"load_order":10}"""),
            ("last/manifest.json", """{"id":"opening_last","enabled":true,"load_order":20}"""),
            ("first/history/units/01.json", """{"KOR":70000,"SCO":{"active":3500,"reserves":0}}"""),
            ("last/history/units/02.json", """{"KOR":60000,"SCO":3200}"""),
            ("last/history/units/1986/03.json", """{"KOR":0,"SCO":0}"""),
            ("last/history/units/2024/03.json", """{"KOR":45000,"fleets":{"JPN":[],"KOR":[{"name":"Selected","hulls":5,"latitude":35,"longitude":129}]}}"""),
            ("last/history/units/1619/03.json", """{"SCO":{"active":5600,"reserves":700},"fleets":{"SCO":[{"name":"Selected","hulls":5,"latitude":56,"longitude":-4}]}}"""),
            ("last/common/units/04.json", """{"pike_and_shot":{"recruitment_personnel":2800}}"""),
        };
        foreach (var file in files)
        {
            string target = Path.Combine(root, file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, file.Value);
        }
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidDataException("Opening units " + description);
    }
}
