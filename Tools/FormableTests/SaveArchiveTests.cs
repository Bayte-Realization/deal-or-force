// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class SaveArchiveTests
{
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS archive " + label);
    }

    [TestSuite("--archive-versions-only", Order = 3687, IncludeInDefaultRun = true,
        Description = "Archive lists what it loads, distinguishes previous versions and accepts late headers")]
    internal static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("archive-versions");
        var root = sandbox.Folder;
        var world = ExclaveSupplyTests.Rack();
        world.Defines.SaveTextFormat = true;
        SaveSystem.Save(root, "regular", world, "manifest", "Brno");
        var first = Path.Combine(root, "regular" + SaveSystem.Extension);
        var original = File.ReadAllText(first);
        var fingerprint = CampaignFingerprint.Of(SaveSystem.Load(root, "regular", "manifest").Campaign);
        CheckLegacyNames(root, original, fingerprint);
        CheckLateHeader(root, original, fingerprint);
        CheckBackup(root, world, first, fingerprint);
        CheckNames(root, original);
        CheckTitles(root, world);
        sandbox.Passed();
    }

    private static void CheckTitles(string root, Campaign world)
    {
        var savedLanguage = Loc.Language;
        try
        {
            Loc.Language = "english";
            world.ConfigureSinglePlayer(world.Nations.First().Id);
            world.Date = new GameDate(2062, 9, 18) { Hour = 6 };
            const string first = "campaign_20261227_214702_327";
            const string second = "campaign_20261227_214703_276";
            const string third = "campaign_20261227_214800_116";
            const string literal = "Palestine · 1 January 2024";
            world.Defines.SaveTextFormat = false;
            SaveSystem.Save(root, first, world, "");
            world.Defines.SaveTextFormat = true;
            SaveSystem.Save(root, second, world, "");
            SaveSystem.Save(root, third, world, "", literal);
            var cards = SaveSystem.List(root);
            var a = cards.Single(x => x.Slot == first);
            var b = cards.Single(x => x.Slot == second);
            var custom = cards.Single(x => x.Slot == third);
            Check(a.NationName == world.Player.DisplayName && a.GameHour == 6 &&
                a.DisplayName == b.DisplayName && a.ArchiveTitle != b.ArchiveTitle &&
                a.ArchiveTitle.Contains("18 September 2062, 06:00") && b.ArchiveTitle.StartsWith("2/2"),
                "two formats use one snapshot label with distinct list captions");
            Check(!custom.RefreshOnOverwrite && custom.AutomaticTitle == false && custom.ArchiveTitle == literal,
                "a title explicitly typed in the format of a suggestion stays literal");
            var viewer = SaveSystem.Prepare(root, SaveSystem.ObserverAutoSlot, world, "", null, true, true).Commit();
            Check(viewer.Observer && viewer.NationTag.Length == 0 && viewer.DisplayName == "Observer · World · 18 September 2062, 06:00",
                "world observation cannot inherit the last inspected country's name or flag");

            var stale = new SaveMetadata { Slot = "campaign_20261226_210452", DisplayName = literal,
                NationName = "Palestine", NationTag = "PSE", GameDate = "13 February 2036" };
            var old = new SaveMetadata { Slot = first, DisplayName = "Military Command of Khuzestan · 18 September 2062",
                NationName = "Republic of Khuzestan", NationTag = "K04", GameDate = "18 September 2062" };
            var note = new SaveMetadata { Slot = second, DisplayName = "The last stand · 18 September 2062",
                NationName = old.NationName, NationTag = old.NationTag, GameDate = old.GameDate };
            SaveMetadata.PrepareArchive(new[] { stale, old, note });
            Check(stale.ArchiveTitle == "Palestine · 13 February 2036" && stale.DisplayName == literal &&
                stale.RefreshOnOverwrite && old.ArchiveSubject == "Military Command of Khuzestan",
                "old captions show their real day and a single government without rewriting either header");
            Check(stale.ContinueLine() == stale.ArchiveTitle && old.ContinueLine() == old.ArchiveTitle &&
                old.RefreshOnOverwrite && !note.RefreshOnOverwrite && note.ArchiveTitle == note.DisplayName &&
                note.ArchiveSubject == old.NationName,
                "continue follows corrected captions, and a personal dated note keeps its country and its title");
            Loc.Language = "russian";
            SaveMetadata.PrepareArchive(new[] { stale, custom });
            Check(stale.ArchiveTitle.EndsWith("13 февраля 2036") && custom.ArchiveTitle == literal,
                "the calendar follows the interface while a typed title keeps its language");
        }
        finally { Loc.Language = savedLanguage; }
    }

    private static void CheckNames(string root, string source)
    {
        const string imported = "Island 1";
        var personal = Path.Combine(root, imported + ".dofsave.json");
        var other = Path.Combine(root, "island1" + SaveSystem.Extension);
        File.WriteAllText(personal, source);
        File.WriteAllText(other, source);
        Check(SaveSystem.List(root).Any(m => m.Slot == imported && !m.CanOverwrite)
            && SaveSystem.List(root).Any(m => m.Slot == "island1" && m.CanOverwrite), "different imported and native names stay distinct");
        Check(SaveSystem.Load(root, imported, "manifest").Success && SaveSystem.Delete(root, imported)
            && !File.Exists(personal) && File.Exists(other)
            && !SaveSystem.Delete(root, imported) && File.Exists(other), "deleting an imported name does not sanitize it to another slot");
    }

    private static void CheckBackup(string root, Campaign world, string first, ulong fingerprint)
    {
        Check(!SaveSystem.LoadPrevious(root, "regular", "manifest").Success, "absent backup never loads the main file");
        var cash = world.Nations[0].Treasury;
        world.Nations[0].Treasury += 19;
        world.Defines.SaveTextFormat = false;
        SaveSystem.Save(root, "regular", world, "manifest", "Praha");
        var backup = first + ".bak";
        var firstBytes = File.ReadAllBytes(backup);
        var latestBytes = File.ReadAllBytes(first);
        var previous = SaveSystem.ListPrevious(root).Single();
        Check(previous.DisplayName == "Brno" && previous.Slot == "regular" && previous.FormatLabel == "JSON"
            && SaveSystem.List(root).Single(m => m.Slot == "regular").DisplayName == "Praha", "backup is a separate choice");
        var main = SaveSystem.Load(root, "regular", "manifest");
        Check(main.Success && main.Campaign.Nations[0].Treasury == cash + 19, "latest is the normal load path");
        var older = SaveSystem.LoadPrevious(root, "regular", "manifest");
        Check(older.Success && older.Campaign.Nations[0].Treasury == cash && CampaignFingerprint.Of(older.Campaign) == fingerprint
            && File.ReadAllBytes(backup).SequenceEqual(firstBytes) && File.ReadAllBytes(first).SequenceEqual(latestBytes),
            "opening the older version leaves both files intact");
        File.WriteAllText(first, "{");
        Check(SaveSystem.PreviousCard(root, "regular")?.DisplayName == "Brno"
            && SaveSystem.PreviousCard(root, "Reg ular") is null, "only the exact damaged slot offers its backup");
        Check(!SaveSystem.Load(root, "regular", "manifest").Success &&
            SaveSystem.LoadPrevious(root, "regular", "manifest").Success, "corruption never causes silent time travel");
        File.Delete(first);
        Check(SaveSystem.ListPrevious(root).Single().DisplayName == "Brno" && !SaveSystem.List(root).Any(m => m.Slot == "regular")
            && SaveSystem.LoadPrevious(root, "regular", "manifest").Success,
            "a backup is still available after the primary file goes missing");
        File.WriteAllBytes(first, latestBytes);
        File.WriteAllBytes(backup, latestBytes.AsSpan(0, 7).ToArray());
        Check(SaveSystem.PreviousCard(root, "regular") is null, "an unreadable backup has no recovery shortcut");
        Check(!SaveSystem.LoadPrevious(root, "regular", "manifest").Success &&
            SaveSystem.Load(root, "regular", "manifest").Success, "a damaged backup never replaces the selected save");
        var late = Path.Combine(root, "regular.dofsave.json");
        File.WriteAllBytes(late, firstBytes);
        File.SetLastWriteTimeUtc(late, File.GetLastWriteTimeUtc(first).AddMinutes(1));
        Check(SaveSystem.List(root).Single(m => m.Slot == "regular").DisplayName == "Brno"
            && SaveSystem.Load(root, "regular", "manifest").Campaign.Nations[0].Treasury == cash,
            "the newest file wins independently of the extension");
        File.SetLastWriteTimeUtc(late, File.GetLastWriteTimeUtc(first));
        Check(SaveSystem.List(root).Single(m => m.Slot == "regular").DisplayName == "Praha"
            && SaveSystem.Load(root, "regular", "manifest").Campaign.Nations[0].Treasury == cash + 19,
            "same tie break in the browser and the loader");
    }

    private static void CheckLegacyNames(string root, string source, ulong fingerprint)
    {
        var problems = "";
        foreach (var suffix in new[] { ".dfsave.json", ".dofsave.json", ".bdfsave.json" })
        {
            var name = suffix.Split('.')[1];
            var path = Path.Combine(root, name + suffix);
            File.WriteAllText(path, source, Encoding.UTF8);
            Check(SaveSystem.SlotFromPath(path) == name && SaveSystem.List(root).Any(m => m.Slot == name),
                "listed " + suffix);
            var result = SaveSystem.Load(root, name, "manifest");
            if (!result.Success || CampaignFingerprint.Of(result.Campaign) != fingerprint)
                problems += " " + suffix + " " + result.Warning;
        }
        Check(problems.Length == 0, "all advertised extensions load." + problems);
    }

    private static void CheckLateHeader(string root, string source, ulong fingerprint)
    {
        var path = Path.Combine(root, "late" + SaveSystem.Extension);
        const int rows = 90_000;
        var prefix = "{\"outer\":{\"EmbeddedMetadata\":{\"Slot\":\"decoy\"}},\"x\":["
            + string.Concat(Enumerable.Repeat("\"123456789012345678901234567890123456789012345678901234567890\",", rows))
            + "0],";
        File.WriteAllText(path, prefix + source[(source.IndexOf('{') + 1)..], Encoding.UTF8);
        var before = SaveSystem.List(root).Single(m => m.Slot == "late");
        Check(before.DisplayName == "Brno", "root metadata beyond the first four MiB");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var rowsFound = SaveSystem.List(root);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(rowsFound.Any(m => m.Slot == "late") && allocated < 1_000_000,
            "listing a late header streams through small tokens " + allocated);
        var opened = SaveSystem.Load(root, "late", "manifest");
        Check(opened.Success && CampaignFingerprint.Of(opened.Campaign) == fingerprint, "late metadata still plays");
    }
}
