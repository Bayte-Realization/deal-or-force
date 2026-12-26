using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

static partial class ScenarioBorderTests
{
    [TestSuite("--scenario-border-files-only", IncludeInDefaultRun = false,
        Description = "Native ownership CSV, map scope, hand-written rows, conflicting overlays and historical compatibility.")]
    public static void Files() => WithTables(Authored);

    private static string Write(string root, string key, string text)
    {
        var path = Path.Combine(root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Authored(string root)
    {
        const string id = "island_copy";
        var draft = Draft.Open(ScenarioLibrary.Find("2024"), root, id);
        draft.Save();
        var original = new ScenarioBorderMap(draft.BorderInput(Standard, []));
        var islands = Islands(original);
        var province = islands.First();
        var row = province.ToString();
        var package = Path.Combine(root, "independent");
        Write(package, "history/provinces/30_borders.csv", row + ";FRA;GBR\n");
        Write(package, $"history/provinces/{Standard}/01_borders.csv", row + ";CAN;NOR\n");
        var modMap = new ScenarioBorderMap(draft.BorderInput(Standard, [package]));
        Check(modMap.Read(province) == new Position("CAN", "NOR") && original.Read(province).Owner == "ISL",
            "the preview applies enabled package data in root then map order without mutating another view");
        const string folder = "history/provinces/" + id + "/";
        Write(root, folder + "05_own.csv", row + ";DNK;SWE\n# custom marker\n@0,0;GBR;GBR\n");
        var local = Write(root, folder + Standard + "/45_port.csv", row + ";SWE;CAN\n");
        var entry = Find(root, id);
        var opened = Draft.Open(entry, root, "unused");
        Check(new ScenarioBorderMap(opened.BorderInput(Standard, [package])).Read(province) == new Position("SWE", "CAN"),
            "private map rows override the private standard table and active mods in native order");
        var raw = "# keep this description\r\nprovince;owner;controller;note\r\n" + row +
            " ;  isl ; ISL ;dock 9\r\n" + islands[1] + ";ISL;ISL;preserve this\r\n";
        var path = Write(root, modMap.ManagedPath, raw);
        opened = Draft.Open(entry, root, "unused");
        var current = new ScenarioBorderMap(opened.BorderInput(Standard, [package]));
        opened.EditBorder(current, province, current.Read(province), Transfer);
        opened.Save();
        Check(File.ReadAllText(path) == raw.Replace("  isl ; ISL ;", "  DNK ; NOR ;") &&
            File.ReadAllText(path + ".bak") == raw && File.ReadAllText(local) == row + ";SWE;CAN\n",
            "the exact header, notes, spacing, CRLF, unrelated rows, neighbour and backup survive a guided edit");
        var duplicate = raw + row + ";CAN;CAN\n";
        opened.SetText(modMap.ManagedPath, duplicate);
        Reject(() => _ = new ScenarioBorderMap(opened.BorderInput(Standard, [])),
            "two owner rows for one province need an explicit source correction");
        Check(opened.Text(modMap.ManagedPath) == duplicate, "ambiguous manual rows are never discarded");
        TransferConflicts(root);
        PathsAndLegacy(root);
    }

    private static void TransferConflicts(string root)
    {
        var opened = Draft.Open(ScenarioLibrary.Find("2024"), root, "transfer_conflict");
        var folder = "history/provinces/" + opened.Id + "/";
        var clean = new ScenarioBorderMap(opened.BorderInput(Standard, []));
        var walk = ProvinceCrosswalk.Between(Standard, Compact, clean.Surface.Grid);
        var pair = Islands(clean).Where(p => !walk.SourceOf.Contains((ushort)p) && walk.ToTarget(p) > 0)
            .GroupBy(walk.ToTarget).First(g => g.Count() >= 2).Take(2).ToArray();
        opened.EditBorder(clean, pair[0], clean.Read(pair[0]), Transfer);
        opened.EditBorder(clean, pair[1], clean.Read(pair[1]), new("SWE", "SWE"));
        Reject(() => _ = Draft.PreviewTransfer(opened.PrepareTransfer(clean, Compact, [])),
            "two incompatible island assignments cannot collapse into one target");
        opened.StepBorder(clean, false);
        opened.Save();
        var entry = Find(root, opened.Id);
        var path = Path.Combine(root, clean.ManagedPath);
        var review = Draft.PreviewTransfer(opened.PrepareTransfer(clean, Compact, []));
        var at = review.Changes[0].Province;
        var foreign = Write(root, folder + Compact + "/01_existing.csv", at + ";FRA;FRA\n");
        var before = File.ReadAllText(path);
        Reject(() => opened.Save(), "adding an external source aborts publication");
        Check(File.ReadAllText(path) == before && File.ReadAllText(foreign) == at + ";FRA;FRA\n",
            "both source and target survive a refused save");
        var conflict = Draft.Open(entry, root, "unused");
        var fresh = new ScenarioBorderMap(conflict.BorderInput(Standard, []));
        Reject(() => _ = Draft.PreviewTransfer(conflict.PrepareTransfer(fresh, Compact, [])),
            "a transfer never masks the author's existing target province");
        Check(!File.Exists(Path.Combine(root, folder, Compact, ScenarioBorderTable.Name)),
            "a rejected transfer creates no partial overlay");
    }

    private static void PathsAndLegacy(string root)
    {
        const string file = "history/provinces/own/world_standard/zz_workshop.csv";
        ContentWorkbench.Validate(file, "province;owner;controller\n@-17.5,65.2;ISL;DNK\n");
        Reject(() => ContentWorkbench.Validate(file, "oops;ISL\n"), "an invalid first row reports an error");
        Reject(() => ContentWorkbench.Validate(file, "@0,107;ISL\n"), "point latitude is validated by the native CSV parser");
        foreach (var bad in new[] { "provinces/../outside.csv", "provinces/C:/escape.csv",
                     "provinces/map/extra/a.csv", "provinces/map/a.json", "provinces/..\\\\a.csv" })
            Reject(() => _ = ScenarioHistorySource.Relative("own", bad), "invalid private path rejected: " + bad);
        var source = ScenarioLibrary.Find("1986");
        var history = Draft.Open(source, root, "cold_war");
        history.Save();
        var loaded = ScenarioLibrary.Create(Find(root, history.Id), 821);
        loaded.AttachProvinceTopology(Topology());
        Check(!history.CanEditBorders && loaded.Date.Year == 1986 && loaded.NationByTag("DEU").CapitalName == "Bonn" &&
            !Directory.Exists(Path.Combine(root, "history", "provinces", history.Id)),
            "the 1986 roster, original ownership table and historical capital stay independent of the 2024 brush");
    }
}
