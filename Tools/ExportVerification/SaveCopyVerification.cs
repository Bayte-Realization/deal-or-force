// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use real saves and real buttons. Choose only files inside the empty QA profile.
    private sealed record CopyFixture(MainMenuScene Menu, DirectoryInfo Archive, FileInfo File, string Expected);

    private async Task VerifyCampaignCopy(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        menu.VerificationArchiveLanguage();
        var root = DealOrForceGame.ResolveSaveRoot();
        RequireEmptyArchive(root);
        var folder = Path.Combine(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS"), "copy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "campaign.dofsave");
        var source = Path.Combine(root, "checkpoint" + SaveSystem.Extension);
        var picker = menu.DocumentPicker;
        try
        {
            var archive = new DirectoryInfo(root);
            await CopyCancel(menu, archive);
            await Task.Run(() => PrepareCopyPair(archive));
            var original = await Task.Run(() => CopyDigest(source));
            var fixture = new CopyFixture(menu, archive, new FileInfo(file), original);
            await CopyExport(fixture);
            await CopyImport(fixture);
            var current = SaveSystem.List(root);
            var copy = current.Single(save => save.Slot != "checkpoint");
            Check(SaveArchiveTabs.Title(copy).StartsWith(Loc.Get("save.copy.slot"), StringComparison.Ordinal),
                "imported slot visibly distinct even when both titles and dates match");
            Check(SaveArchiveTabs.Details(copy, false).Contains(copy.SavedUtc.ToLocalTime().ToString("G", Loc.InterfaceCulture)),
                "archive timestamp follows the chosen language");
            var imported = Path.Combine(root, copy.Slot + SaveSystem.Extension);
            Check(original == await Task.Run(() => CopyDigest(imported)), "copy survives export and import byte for byte");
            Check(original == await Task.Run(() => CopyDigest(source)), "copy leaves the existing slot intact");
            Check(SaveSystem.ListPrevious(root).Single().NationTag == "PSE", "copy leaves the previous version intact");
            Check(menu.FindChild("HeroContinueCard", true, false) != null, "continue card updates after import");
            await CopyExportPrevious(fixture);
        }
        finally { menu.DocumentPicker = picker; }
    }

    private static void PrepareCopyPair(DirectoryInfo archive)
    {
        var root = archive.FullName;
        using var scope = new ScenarioCatalogScope();
        if (!MapCatalog.SetActiveMap(MapCatalog.CompactId)) throw new InvalidOperationException("Compact map missing.");
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 730);
        if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
        world.IsPaused = true;
        world.Defines.SaveTextFormat = false;
        world.ConfigureSinglePlayer(world.NationByTag("PSE").Id);
        SaveSystem.Save(root, "checkpoint", world, "", "First government");
        world.ConfigureSinglePlayer(world.NationByTag("FRA").Id);
        world.Defines.SaveTextFormat = true;
        SaveSystem.Save(root, "checkpoint", world, "", "Second government");
    }

    private async Task CopyCancel(MainMenuScene menu, DirectoryInfo archive)
    {
        menu.DocumentPicker = (write, finish) =>
        {
            Check(!write, "copy requests read access for imports");
            finish("");
            return true;
        };
        await CopyClick(menu, "CampaignArchive");
        await CopyClick(menu, "ImportCampaign");
        await CopyClick(menu, "CopyProceed");
        await CopyClick(menu, "CopyBack");
        Check(!archive.EnumerateFiles().Any(), "cancel on a fresh installation creates no save");
        menu.VerificationArchiveLanguage();
    }

    private async Task CopyExport(CopyFixture fixture)
    {
        var menu = fixture.Menu;
        string file = fixture.File.FullName;
        var expected = fixture.Expected;
        menu.DocumentPicker = (write, finish) =>
        {
            Check(write, "copy requests a new document for export");
            finish(file);
            return true;
        };
        // Refresh the list without reopening the game.
        await CopyClick(menu, "PreviousSaves");
        await CopyClick(menu, "CurrentSaves");
        await Capture("copy-list");
        await CopyClick(menu, "ExportCampaign");
        await CopyStatus(menu, "export_hint");
        await Capture("copy-export");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "exported");
        await CopyClick(menu, "CopyBack");
        Check(expected == await Task.Run(() => CopyDigest(file)), "exported file matches the selected save");
        await CopyClick(menu, "ExportCampaign");
        await CopyStatus(menu, "export_hint");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "exists");
        await CopyClick(menu, "CopyBack");
        Check(expected == await Task.Run(() => CopyDigest(file)), "existing document kept");
    }

    private async Task CopyImport(CopyFixture fixture)
    {
        var menu = fixture.Menu;
        var root = fixture.Archive.FullName;
        var file = fixture.File.FullName;
        menu.DocumentPicker = (write, finish) =>
        {
            Check(!write, "import never requests write access");
            finish(file);
            return true;
        };
        await CopyClick(menu, "ImportCampaign");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "review");
        await Capture("copy-review");
        Check(SaveSystem.List(root).Count == 1, "review does not install a campaign");
        await CopyClick(menu, "CopyBack");
        Check(SaveSystem.List(root).Count == 1, "cancelling review leaves the slot list alone");
        await CopyClick(menu, "ImportCampaign");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "review");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "imported");
        await CopyClick(menu, "CopyBack");
        await Capture("copy-installed");
    }

    private async Task CopyExportPrevious(CopyFixture fixture)
    {
        var menu = fixture.Menu;
        var folder = fixture.File.DirectoryName;
        string path = Path.Combine(folder, "previous.dofsave");
        menu.DocumentPicker = (_, finish) => { finish(path); return true; };
        await CopyClick(menu, "PreviousSaves");
        await CopyClick(menu, "ExportCampaign");
        await CopyStatus(menu, "export_hint");
        var name = menu.FindChild("CopyName", true, false) as Label;
        Check(name?.Text.Contains("First government") == true, "previous-version preview identifies the correct government");
        await CopyClick(menu, "CopyProceed");
        await CopyStatus(menu, "exported");
        await CopyClick(menu, "CopyBack");
        Check(File.Exists(path), "previous version exported separately");
    }

    private static string CopyDigest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private async Task CopyClick(MainMenuScene menu, string name)
    {
        var control = ArchiveAction(menu, name);
        await PressRosterTarget(control, "archive " + name, Platform.PlatformProfile.Current.IsTouchPrimary);
        await Wait(.2);
    }

    private async Task CopyStatus(MainMenuScene menu, string suffix)
    {
        var expected = Loc.Get("save.copy." + suffix);
        var until = Time.GetTicksMsec() + 30_000;
        var line = menu.FindChild("CopyStatus", true, false) as Label;
        if (line == null) throw new InvalidOperationException("Missing copy status");
        while (line.Text != expected && Time.GetTicksMsec() < until) await Wait(.12);
        if (line.Text != expected) throw new InvalidOperationException("Copy status expected " + suffix + ", got " + line?.Text);
        Check(line.IsVisibleInTree(), "visible copy status " + suffix);
        await Wait(.12);
    }
}
