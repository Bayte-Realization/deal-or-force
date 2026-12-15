using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class BlankWorldTests
{
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Blank world: " + description);
        Console.WriteLine("PASS blank world: " + description);
    }

    [TestSuite("--blank-world-only", Order = 3146, IncludeInDefaultRun = true,
        Description = "Blank scenario integrity, additive country and region editing, undo, save, reopen and map attach")]
    public static void Run()
    {
        var world = ExclaveSupplyTests.Rack();
        var count = world.ProvinceMap.ProvinceCount;
        var source = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(world, "source"), count, "source");
        var before = source.Export();
        var draft = source.NewBlank("abc", "A", "#346b80", "North", 250_000);
        Check(draft.Id != source.Id && draft.IsBlankWorld && !draft.HasSavedVersion, "independent blank copy");
        Check(Enumerable.Range(1, count).All(p => draft.OwnerAt(p) == 0 && draft.StateAt(p) == 0),
            "all land starts neutral");
        var root = Path.Combine(Path.GetTempPath(), "dof-blank-" + Guid.NewGuid().ToString("N"));
        try
        {
            try { draft.Save(root); throw new Exception("Saved unsupported unpainted region"); }
            catch (InvalidDataException) { }
            Check(!Directory.Exists(root), "save with no territory refused before writing files");
            draft.Paint(1, 1, 1); draft.EndStroke();
            try { draft.AddBlankCountry("ABC", "Duplicate", "#aaaaff", "Wrong"); throw new Exception("Duplicate accepted"); }
            catch (InvalidDataException) { }
            var second = draft.AddBlankCountry("XYZ", "B", "#3388aa", "East", 180_000);
            draft.Undo();
            Check(draft.Countries.Length == 1 && draft.Regions.Length == 1, "undo creation as one action");
            draft.Redo();
            draft.Paint(2, second, draft.Regions.Last().MapIndex); draft.EndStroke();
            var south = draft.AddBlankRegion(1, "South", 50_000);
            draft.Undo(); draft.Redo();
            draft.Paint(4, 1, south); draft.EndStroke();
            var path = draft.Save(root, "Fresh world");
            var entry = ScenarioLibrary.Discover(Array.Empty<string>(), Path.Combine(root, "scenarios")).Single(e => e.Id == draft.Id);
            var opened = ScenarioMapDraft.OpenForEditing(entry, count, root, "other_copy");
            Check(File.Exists(path) && opened.IsBlankWorld && opened.Countries.Length == 2 && opened.Regions.Length == 3,
                "blank template stays editable after save and reopen");
            var loaded = SaveSystem.ImportScenarioJson(opened.Export(), draft.Id, count);
            var map = ExclaveSupplyTests.Rack().ProvinceMap;
            loaded.AttachProvinceTopology(map);
            Check(loaded.Player?.Tag == "ABC" && loaded.Nations.Count == 2 && loaded.States.Count == 3 &&
                loaded.Nations[0].Population == 300_000 && loaded.States.Sum(s => s.Population) == 480_000,
                "player and authored population survive attachment");
            Check(loaded.Armies.Count == 0 && loaded.Wars.Count == 0 && loaded.Fleets.Count == 0 &&
                loaded.ElapsedDays == 0 && loaded.IsPaused, "no inherited simulation or clock");
            Check(Enumerable.Range(1, count).All(p => map.ProvinceToNation[p] == draft.OwnerAt(p) &&
                loaded.ProvinceController[p] == draft.OwnerAt(p)), "neutral and painted land retained");
            Check(source.Export() == before, "source untouched");
            loaded.IsPaused = false;
            for (var i = 0; i < 8; i++) loaded.TickDay();
            Check(loaded.ElapsedDays == 8 && string.IsNullOrEmpty(loaded.SimulationFault), "day zero through first economy week");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            ScenarioHistory.UseBase();
        }
    }
}
