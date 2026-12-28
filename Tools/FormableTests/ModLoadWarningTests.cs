// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class ModLoadWarningTests
{
    [TestSuite("--mod-load-warnings-only", IncludeInDefaultRun = false,
        Description = "Load warnings for ordinary data files and managed entry points with an isolated archive.")]
    public static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("load-warnings");
        var root = sandbox.Folder;
        var mods = Path.Combine(root, "mods");
        var profile = Path.Combine(root, "choices.json");
        var saves = Path.Combine(root, "saves");
        var choice = new ContentSelection();

        void Package(string id, string assembly = "", string legacy = "")
        {
            var folder = Directory.CreateDirectory(Path.Combine(mods, id)).FullName;
            File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
            {
                id, name = "Harbour", corecode_assembly = assembly, csharp_assembly = legacy
            }));
            choice.Mods[id] = true;
        }

        void FileMod(string id, string file, string data)
        {
            Package(id);
            var folder = Directory.CreateDirectory(Path.Combine(mods, id, "common", "defines")).FullName;
            File.WriteAllText(Path.Combine(folder, file), data);
        }

        FileMod("ordinary", "01_dock.json", """{"AutosaveIntervalDays":73,"AbsentHarbourFee":91}""");
        FileMod("transit", "02_dock.yaml", "StartYear: no_integer");
        FileMod("broken", "03_dock.json", "{");
        Package("opening");
        var historical = Directory.CreateDirectory(Path.Combine(mods, "opening", "history", "diplomacy")).FullName;
        File.WriteAllText(Path.Combine(historical, "04_ties.json"), "{");
        Package("legacy", legacy: "bin/Old.dll");
        Package("compiled", "corecode/Harbour.dll");
        Package("escaped", Path.Combine(root, "outside.dll"));
        Package("unaffected");
        choice.ModOrder.AddRange(["compiled", "ordinary", "transit"]);
        choice.Dlc["unrelated"] = false;
        choice.Save(profile);
        var original = File.ReadAllBytes(profile);

        var loader = ModLoader.Preview(choice, [mods]);
        var world = ExclaveSupplyTests.Rack();
        world.ModState.Set("ordinary", "paid", "retained");
        try
        {
            Check(loader.TryReadLoadProblems(out var initial) && initial.Count == 0,
                "all manifests pass before the files are applied");
            loader.ApplyCampaignData(world);
            loader.StartCode(null, world);
            Check(loader.TryReadLoadProblems(out var found) && found.Count == 7 && !found.ContainsKey("unaffected"),
                "only packages with a real load error are listed");
            Check(found["ordinary"] == new ModLoadProblem("common/defines/01_dock.json", "AbsentHarbourFee") &&
                  world.Defines.AutosaveIntervalDays == 73, "a partial data error does not claim the entire package stopped");
            Check(found["transit"] == new ModLoadProblem("common/defines/02_dock.yaml", "StartYear") &&
                  found["broken"] == new ModLoadProblem("common/defines/03_dock.json", ""),
                "native YAML and a broken JSON file keep their relative locations");
            Check(found["opening"] == new ModLoadProblem("history/diplomacy/04_ties.json", ""),
                "the actual historical overlay reports its broken diplomacy file");
            Check(found["legacy"] == new ModLoadProblem("bin/Old.dll", "", true) &&
                  found["compiled"] == new ModLoadProblem("corecode/Harbour.dll", "", true),
                "legacy and current assembly declarations report missing files without executing code");
            Check(found["escaped"] == new ModLoadProblem("manifest.json", "corecode_assembly") &&
                  !JsonSerializer.Serialize(found).Contains("outside.dll") &&
                  ModLoadProblem.At("/home/private") == default && ModLoadProblem.At("../file") == default &&
                  ModLoadProblem.At("c:/private") == default && ModLoadProblem.At("world.json", root).Field == "",
                "invalid host paths and arbitrary field text do not enter the UI");
            SaveSystem.Save(saves, "working", world, "before");
            var path = Path.Combine(saves, "working" + SaveSystem.Extension);
            var bytes = File.ReadAllBytes(path);
            var before = CampaignFingerprint.Of(world);
            var fresh = ModLoader.Preview(choice, [mods]);
            Check(fresh.Packages.All(p => p.Errors.Count == 0) && loader.TryReadLoadProblems(out var again) &&
                  again.Count == found.Count && before == CampaignFingerprint.Of(world) &&
                  File.ReadAllBytes(profile).SequenceEqual(original), "preview alone loses the warning but live inspection is read-only");
            Check(ContentSelection.TryChangeMod(profile, new("ordinary", true, true, false)),
                "turning off a data package is an explicit profile action");
            var after = ContentSelection.Load(profile);
            var reopening = ModLoader.Preview(after, [mods]);
            Check(reopening.Packages.All(p => p.Manifest.Id != "ordinary") && after.Mods["compiled"] &&
                  !after.Dlc["unrelated"] && after.ModOrder.SequenceEqual(choice.ModOrder) &&
                  File.ReadAllBytes(profile + ".bak").SequenceEqual(original), "a new opening honours only the chosen switch");
            var reopened = SaveSystem.Load(saves, "working", "after");
            Check(reopened.Success && reopened.Campaign.ModState.Get("ordinary", "paid") == "retained" &&
                  File.ReadAllBytes(path).SequenceEqual(bytes), "the saved campaign and the mod's own data survive");
            sandbox.Passed();
        }
        finally
        {
            loader.StopCode();
            new ModLoader().ApplyCampaignData(ExclaveSupplyTests.Rack());
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL load warning " + label);
        Console.WriteLine("PASS load warning " + label);
    }
}
