using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

static partial class ScenarioBorderTests
{
    [TestSuite("--historical-borders-only", IncludeInDefaultRun = false,
        Description = "Native historical brushes, palettes and ownership reload across the shipped map sizes.")]
    public static void HistoricalBorders() => WithTables(root =>
    {
        foreach (var id in new[] { "1986", "1986_neutral", "1854", "1619" })
            CheckPeriod(root, id);
    });

    private static void CheckPeriod(string root, string id)
    {
        var stock = ScenarioLibrary.Discover([], null, includeUnlisted: true).Single(s => s.Id == id);
        var draft = Draft.Open(stock, root, "paint_" + id, nativeCopy: true);
        Check(draft.CanEditBorders && !draft.CanEditRegions, id + " has an independent historical map brush");
        var revised = new Position(id switch { "1619" => "HAB", "1854" => "PRU", _ => "DDR" }, "ESP");
        var neutral = id.EndsWith("_neutral", StringComparison.Ordinal);
        foreach (var size in new[] { Standard, MapCatalog.TacticalId, Compact })
        {
            SelectMap(size);
            var map = new ScenarioBorderMap(draft.BorderInput(size, []));
            var label = id + " " + size;
            Check(map.Countries.Any(c => c.Tag == revised.Owner) &&
                map.Countries.Length == draft.Countries.Count && map.ManagedText == null,
                label + " palette and separate patch");
            var reference = ScenarioLibrary.Create(stock, 811);
            // Isolate CSV ownership from the later treaty and faction layers.
            // The mod below runs untouched, with all political systems enabled.
            reference.LandArrangements.Clear();
            reference.ScenarioFlags.Remove(ScenarioWorld.SeedsFactions);
            reference.AttachProvinceTopology(Topology());
            CheckHistoricalPreview(map, reference, label, neutral);
            var province = Enumerable.Range(1, map.Surface.ProvinceCount)
                .First(p => map.IsLand(p) && map.Read(p).Owner == "FRA" && Holds(reference, p, new("FRA", "FRA")));
            var before = map.Read(province);
            Reject(() => draft.EditBorder(map, province, before, new("BAD_TAG", "ESP")), label + " unknown tag");
            draft.EditBorder(map, province, before, revised);
            draft.StepBorder(map, false);
            Check(map.Read(province) == before && map.ManagedText is null, label + " undo untouched CSV");
            draft.StepBorder(map, true);
            draft.Save();
            var bookmark = Find(root, draft.Id);
            draft = Draft.Open(bookmark, root, "unused");
            var reopened = new ScenarioBorderMap(draft.BorderInput(size, []));
            if (size == Standard) CheckTransfer(draft, reopened, label);
            Check(reopened.Read(province) == revised && !draft.Dirty &&
                File.ReadAllText(Path.Combine(root, reopened.ManagedPath)).Contains($";{revised.Owner};ESP"),
                label + " preserves both tags on disk");
            var played = ScenarioLibrary.Create(bookmark, 811);
            played.AttachProvinceTopology(Topology());
            Check(Holds(played, province, neutral ? new(revised.Owner, revised.Owner) : revised),
                label + " edited owner and effective controller in the campaign");
            played.IsPaused = false;
            played.TickDay();
            Check(played.ElapsedDays == 1 && played.SimulationFault.Length == 0, label + " plays day one");
        }
    }

    private static void CheckTransfer(Draft draft, ScenarioBorderMap source, string label)
    {
        var request = draft.PrepareTransfer(source, Compact, []);
        var preview = Draft.PreviewTransfer(request);
        Check(preview.Changes.Length > 0 && preview.Changes.All(c => c.After.Controller == "ESP") &&
            draft.AcceptTransfer(source, preview), label + " transfers edits above the stock historical baseline");
        draft.StepBorder(source, false);
        var target = new ScenarioBorderMap(draft.BorderInput(Compact, []));
        Check(target.ManagedText == null && !draft.Dirty, label + " undo leaves the destination independent");
    }

    private static void CheckHistoricalPreview(ScenarioBorderMap map, Campaign actual, string label, bool neutral)
    {
        var topology = actual.ProvinceMap;
        var tags = actual.Nations.ToDictionary(n => n.MapIndex, n => n.Tag);
        Check(topology.ProvinceCount == map.Surface.ProvinceCount, label + " province grid");
        int water = 0, rulers = 0, held = 0;
        for (var p = 1; p <= topology.ProvinceCount; p++)
        {
            if (map.IsLand(p) ? topology.IsWater(p) : topology.ProvinceToNation[p] != 0)
            {
                if (++water <= 2) Console.WriteLine($"PREVIEW {label} {p} land={map.IsLand(p)} owner={topology.ProvinceToNation[p]}");
            }
            if (!map.IsLand(p) || topology.IsWater(p)) continue;
            var expected = map.Read(p);
            string Tag(int index) => index == 0 ? expected.Owner is "none" or "UNORG" ? expected.Owner : "UNORG" : tags[index];
            if (Tag(topology.ProvinceToNation[p]) != expected.Owner && ++rulers <= 2)
                Console.WriteLine($"PREVIEW {label} {p} owner {expected.Owner}/{Tag(topology.ProvinceToNation[p])}");
            if (Tag(actual.ProvinceController[p]) != (neutral ? expected.Owner : expected.Controller) && ++held <= 4)
                Console.WriteLine($"PREVIEW {label} {p} held {expected.Controller}/{Tag(actual.ProvinceController[p])}");
        }
        Check(water + rulers + held == 0, $"{label} map coverage errors {water}, owners {rulers}, held {held}");
    }
}
