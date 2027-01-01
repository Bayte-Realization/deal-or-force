// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class OpeningFaithTests
{
    [TestSuite("--opening-faith-only", IncludeInDefaultRun = false,
        Description = "Historical residents, package priority, file worlds and unchanged occupations")]
    public static void Run()
    {
        using var scope = new ScenarioCatalogScope();
        var root = Directory.CreateTempSubdirectory("dof-opening-faith-");
        try
        {
            var clean = Open(root);
            CheckResidentMajority(clean);
            CheckAllocation(clean);
            CheckResidentMajority(Open(root, "editor_workspace"));
            CheckResidentMajority(Open(root, "other_empty"));
            CheckExplicitPopulation(root);
            CheckSuppressed(root);
            CheckResidentMajority(Open(root));
            CheckHamburg(root);
        }
        finally
        {
            Reset();
            root.Delete(true);
        }
    }

    // Load both dates with and without a package hiding only that date's residents.
    // Exercise the same opening data route used by the campaign, including the mod policy.
    internal static void VerifyBookmarkOverlays(DirectoryInfo root)
    {
        using var scope = new ScenarioCatalogScope();
        try
        {
            CheckResidentMajority(Open(root));
            CheckHamburg(root);
            var augsburg = Open(root, "excluded");
            Check(DemographyCatalog.OpeningProfiles(augsburg)?.ContainsKey("AUG") != true, "exclude 1619 residents");
            var hamburg = Open(root, "excluded_hamburg", hamburg: true);
            Check(DemographyCatalog.OpeningProfiles(hamburg)?.ContainsKey("HAM") != true, "exclude 1854 residents");
        }
        finally { Reset(); }
    }

    private static void Reset()
    {
        ScenarioHistory.UseBase();
        ModOverlayPolicy.SetScenarioLayer(null);
        ModOverlayPolicy.Reset();
        ModJsonPatcher.Reset();
        MapCatalog.SetModRoots(Array.Empty<string>());
        DemographyCatalog.ResetCatalog();
        ProvinceOwnership.ResetCatalog();
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Opening faith: " + label);
        Console.WriteLine("PASS opening faith " + label);
    }

    private static Campaign Open(DirectoryInfo parent, string package = "", bool hamburg = false)
    {
        Reset();
        var map = hamburg ? MapCatalog.TacticalId : "world_compact_1619";
        if (!MapCatalog.SetActiveMap(map)) throw new InvalidDataException(map);
        var mod = Load(parent, package);
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), null).Single(x => x.Id == (hamburg ? "1854" : "1619"));
        var c = ScenarioLibrary.Create(entry, 42);
        mod.ApplyCampaignData(c);
        Check(c.StatesOf(c.NationByTag(hamburg ? "HAM" : "AUG")).Length == 0, "no provisional residents");
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidDataException(error);
        return c;
    }

    private static ModLoader Load(DirectoryInfo parent, string name)
    {
        var loader = new ModLoader();
        if (name.Length == 0) return loader;
        var root = parent.CreateSubdirectory(name);
        var directory = root.CreateSubdirectory(name);
        WritePackage(directory, name);
        var selection = new ContentSelection();
        selection.Mods[name] = true;
        loader.Discover(new[] { root.FullName }, selection, includeDlc: false);
        Check(loader.EnabledCount == 1, "enabled " + name);
        return loader;
    }

    private static void WritePackage(DirectoryInfo directory, string id)
    {
        var replace_paths = id == "replaced" ? new[] { "history/faiths" } : Array.Empty<string>();
        var exclude_paths = id switch
        {
            "excluded" => new[] { "history/faiths/1619/00_residents.json" },
            "excluded_hamburg" => new[] { "history/faiths/1854/00_residents.json" },
            _ => Array.Empty<string>()
        };
        var manifest = new { id, name = id, enabled = true, replace_paths, exclude_paths };
        File.WriteAllText(Path.Combine(directory.FullName, "manifest.json"), JsonSerializer.Serialize(manifest));
        var folder = directory.CreateSubdirectory("history/faiths");
        if (id is not ("explicit_mix" or "empty_mix")) return;
        var profile = id == "explicit_mix"
            ? """{"countries":{"AUG":{"peoples":{"german":{"faiths":{"jewish":1}}}}}}"""
            : """{"countries":{"AUG":{}}}""";
        File.WriteAllText(Path.Combine(folder.FullName, "opening.json"), profile);
    }

    private static void CheckResidentMajority(Campaign c)
    {
        var n = c.NationByTag("AUG");
        var share = StateIdentity.ReligionShare(c, n, "protestant");
        Check(share is > .79f and < .81f && n.OpeningFaith is null, "Augsburg resident estimate");
        Check(StateIdentity.ReligionShare(c, c.NationByTag("HAM"), "protestant") < .50f, "Hamburg only in 1854");
        Check(StateIdentity.ReligionShare(c, c.NationByTag("GNV"), "protestant") == 0f, "no invented Geneva split");
    }

    private static void CheckHamburg(DirectoryInfo root)
    {
        var c = Open(root, hamburg: true);
        var n = c.NationByTag("HAM");
        Check(StateIdentity.ReligionShare(c, n, "protestant") is > .94f and < .98f, "Hamburg majority");
        Check(StateIdentity.ReligionShare(c, n, "jewish") > 0f, "Hamburg Jewish residents");
        Check(StateIdentity.ReligionShare(c, n, "catholic") > 0f, "Hamburg Catholic residents");
    }

    private static void CheckSuppressed(DirectoryInfo root)
    {
        foreach (var name in new[] { "empty_mix", "replaced", "excluded" })
        {
            var c = Open(root, name);
            Check(StateIdentity.ReligionShare(c, c.NationByTag("AUG"), "protestant") < .50f,
                "explicit override " + name);
        }
    }

    private static void CheckExplicitPopulation(DirectoryInfo root)
    {
        var c = Open(root, "explicit_mix");
        CheckMod(c, "package");
        var packet = SaveSystem.ExportNetworkSnapshot(c, "mod");
        var json = SaveSystem.ExportScenarioJson(c, "1619");
        Reset();
        var result = SaveSystem.ImportNetworkSnapshot(packet, "mod");
        if (!result.Success) throw new InvalidDataException(result.Warning);
        CheckImported(result.Campaign, "snapshot without active mod");
        var file = SaveSystem.ImportScenarioJson(json, "1619");
        CheckImported(file, "world.json with the stock id");
    }

    private static void CheckImported(Campaign c, string label)
    {
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidDataException(error);
        Check(!ScenarioWorldBuilder.HasPlan(c), label);
        CheckMod(c, label);
    }

    private static void CheckMod(Campaign c, string label) =>
        Check(StateIdentity.ReligionShare(c, c.NationByTag("AUG"), "jewish") > .9999f, label);

    private static void CheckAllocation(Campaign c)
    {
        var n = c.NationByTag("AUG");
        var profile = DemographyCatalog.OpeningProfiles(c)["AUG"];
        var region = c.StatesOf(n)[0].Id;
        var baseline = Measure(n, region);
        n.OpeningFaith = profile;
        try
        {
            Check(OpeningFaithMix.For("french", region, n).Families[0].Religion == "catholic", "unlisted culture");
            var bytes = Measure(n, region);
            Check(bytes == 0 && bytes <= baseline, $"10000 reads, original {baseline} bytes, profile {bytes} bytes");
            DemographyCatalog.LoadFaithSettings("""{"regions":{"test_region":{}}}""", null);
            Check(OpeningFaithMix.For("german", "test_region", n).Families[0].Religion == "catholic",
                "regional override outranks stock profile");
        }
        finally { n.OpeningFaith = null; }
    }

    private static long Measure(Nation n, string region)
    {
        var warm = Repeat(n, region);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var value = Repeat(n, region);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (warm != value) throw new InvalidOperationException("Unstable profile read");
        return bytes;
    }

    private static long Repeat(Nation n, string region)
    {
        long sum = 0;
        for (var i = 0; i < 10_000; i++)
        {
            var mix = OpeningFaithMix.For("german", region, n);
            var credited = mix.Credited(1000, 60);
            sum += mix.Share(0, credited, 60);
        }
        return sum;
    }
}
