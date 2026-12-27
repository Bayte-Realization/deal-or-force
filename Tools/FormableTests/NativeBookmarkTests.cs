using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

static partial class ScenarioWorkshopTests
{
    [TestSuite("--native-bookmarks-only", IncludeInDefaultRun = false,
        Description = "Make plain, editable, stock-format copies of every shipped bookmark and play each from disk.")]
    public static void NativeBookmarks()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-ordinary-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            var installed = ScenarioLibrary.Discover([], null, includeUnlisted: true);
            foreach (var id in new[] { "2024", "1986", "1986_neutral", "2024_neutral", "1854", "1619" })
                NativeBookmark(root, installed.Single(s => s.Id == id));
        }
        finally
        {
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void NativeBookmark(string root, ScenarioEntry source)
    {
        var id = "book_" + source.Id;
        var original = ScenarioLibrary.Create(source, 42);
        if (!ScenarioWorldCheck.AttachMap(original, out var why)) throw new InvalidOperationException(why);
        var draft = ScenarioHistoryDraft.Open(source, root, id, nativeCopy: true);
        var path = draft.Save();
        var first = File.ReadAllText(path);
        var doc = ScenarioJsonFields.Object(first);
        Check(doc["id"]?.ToString() == id && doc["history"]?.ToString() == id &&
            doc["generated_world"]?.GetValue<bool>() == true && !doc.ContainsKey("world") &&
            !doc.ContainsKey("workshop_history") && !doc.ContainsKey("starting_history"), id + " uses the stock generated-world format");
        draft.Save();
        Check(!draft.Dirty && File.ReadAllText(path) == first && !File.Exists(path + ".bak"), id + " no rewrite on save");
        var entry = Find(root, id);
        var opened = ScenarioHistoryDraft.Open(entry, root, "unused", nativeCopy: true);
        var inherited = draft.BrowsePaths.Where(draft.IsInherited).ToList();
        Check(draft.BrowsePaths.ToHashSet().SetEquals(opened.BrowsePaths) &&
            inherited.All(p => opened.IsInherited(p) && opened.Text(p) == draft.Text(p)),
            $"{id} reopens all {inherited.Count} inherited documents without importing them as overrides");
        opened.Save();
        Check(!inherited.Any(p => File.Exists(Path.Combine(root, p))), id + " browsing inherited files leaves them in the game");
        if (source.Id == "1619")
            Check(opened.Links("NLD", "ESP").Count(link => link.Kind == ScenarioHistoryDraft.LinkKind.Truce) == 1,
                "the signed truce is selectable once, without the reference seed");
        Check(opened.HasSavedVersion && !opened.Dirty && opened.Countries.Count == draft.Countries.Count &&
            opened.CanEditBorders == draft.CanEditBorders && opened.CanEditRegions == draft.CanEditRegions,
            id + " ordinary data reopens in the same editor");
        var copy = ScenarioLibrary.Create(entry, 42);
        if (source.Id == "1619")
        {
            var pair = CampaignDiplomacy.Peek(copy, copy.NationByTag("NLD").Id, copy.NationByTag("ESP").Id);
            Check(pair?.TruceUntil == new HistoricalDate(1621, 4, 9).DayNumber - new HistoricalDate(1619, 1, 1).DayNumber,
                "the opening truce ends on its written calendar day");
        }
        if (!ScenarioWorldCheck.AttachMap(copy, out why)) throw new InvalidOperationException(why);
        Check(copy.Date.Year == original.Date.Year && copy.Player.Tag == original.Player.Tag &&
            copy.Nations.Count == original.Nations.Count && copy.States.Count == original.States.Count &&
            copy.Wars.Count == original.Wars.Count && copy.Organizations.Count == original.Organizations.Count,
            $"{id} year {copy.Date.Year}, countries {copy.Nations.Count}/{original.Nations.Count}, " +
            $"regions {copy.States.Count}/{original.States.Count}, wars {copy.Wars.Count}/{original.Wars.Count}");
        Check(copy.ProvinceMap.ProvinceToNation.SequenceEqual(original.ProvinceMap.ProvinceToNation) &&
            copy.ProvinceController.SequenceEqual(original.ProvinceController), id + " every owner and controller match");
        Check(copy.Nations.Select(n => (n.Tag, n.Population, n.Gdp, n.Treasury)).SequenceEqual(
                original.Nations.Select(n => (n.Tag, n.Population, n.Gdp, n.Treasury))) &&
            copy.Armies.Count == original.Armies.Count,
            $"{id} economic figures and formations match ({copy.Armies.Count}/{original.Armies.Count})");
        copy.IsPaused = false;
        copy.TickDay();
        Check(copy.ElapsedDays == 1 && copy.SimulationFault.Length == 0, id + " plays a full day");
        var tag = original.Player.Tag;
        opened.EditCountry(tag, new(13.875f, null, null, null));
        opened.Save();
        Check(ScenarioLibrary.Create(Find(root, id), 42).NationByTag(tag).Treasury == 13.875f, id + " a second edit reaches play");
    }
}
