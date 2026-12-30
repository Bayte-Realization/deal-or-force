// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private static Button ArchiveAction(Node root, string name)
    {
        if (root.FindChild(name, true, false) is Button { Disabled: false } b && b.IsVisibleInTree()) return b;
        throw new InvalidOperationException($"Unavailable archive control {name}");
    }

    private static void PressArchive(Node root, string name) =>
        ArchiveAction(root, name).EmitSignal(BaseButton.SignalName.Pressed);

    private static void RequireEmptyArchive(string root)
    {
        var isolated = Path.GetFullPath(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS"));
        var relative = Path.GetRelativePath(isolated, Path.GetFullPath(root));
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative)
            || Directory.EnumerateFiles(root).Any())
            throw new InvalidOperationException("Archive test requires its own empty verification folder.");
    }

    private static void PrepareArchive(string root)
    {
        RequireEmptyArchive(root);
        using var scope = new ScenarioCatalogScope();
        if (!MapCatalog.SetActiveMap(MapCatalog.CompactId)) throw new InvalidOperationException("Compact map missing.");
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 730);
        if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
        world.IsPaused = true;
        world.Defines.SaveTextFormat = false;
        var ru = Loc.Language == "russian";
        int index = 0;
        foreach (var tag in new[] { "JPN", "NOR", "IND", "KOR", "BRA", "AUS", "MAR", "CAN", "MEX", "DEU" })
        {
            var nation = world.NationByTag(tag);
            world.ConfigureSinglePlayer(nation.Id);
            SaveSystem.Save(root, "sample_" + index++, world, "", nation.DisplayName);
        }
        world.ConfigureSinglePlayer(world.NationByTag("PSE").Id);
        SaveSystem.Save(root, "checkpoint", world, "", ru ? "До голосования" : "Before the vote");
        world.ConfigureSinglePlayer(world.NationByTag("FRA").Id);
        SaveSystem.Save(root, "checkpoint", world, "", ru ? "После голосования" : "After the vote");
        world.ConfigureSinglePlayer(world.NationByTag("PSE").Id);
        world.Date = new GameDate(2036, 2, 13) { Hour = 6 };
        SaveSystem.Save(root, "campaign_20261226_210451", world, "");
        SaveSystem.Save(root, "campaign_20261226_210452", world, "");
        world.Date = new GameDate(2036, 9, 14) { Hour = 18 };
        SaveSystem.Save(root, "campaign_20261226_210519", world, "");
    }

    private async Task VerifyArchive(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        var language = OS.GetEnvironment("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("language", language);
        Loc.Language = language;
        menu.VerificationArchiveLanguage();
        var root = DealOrForceGame.ResolveSaveRoot();
        await Task.Run(() => PrepareArchive(root));
        PressArchive(menu, "CampaignArchive");
        await Wait(.5);
        var tabs = ArchiveAction(menu, "PreviousSaves");
        Check(ArchiveAction(menu, "CurrentSaves").Text == Loc.Get("save.archive.current")
            && tabs.Text == Loc.Get("save.archive.previous"), "the menu names both versions in the chosen language");
        await Capture("archive-main");
        PressArchive(menu, "PreviousSaves");
        await Wait(.4);
        var load = ArchiveAction(menu, "LoadArchiveVersion");
        Check(load.Text == Loc.Get("save.archive.read") && load.GetGlobalRect().Intersects(GetViewport().GetVisibleRect()),
            "the independent archive offers a visible copy button");
        await Capture("archive-previous");
        PressArchive(menu, "LoadArchiveVersion");
        var until = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < until && GetTree().CurrentScene is not DealOrForceGame { VerificationArchiveReady: true })
            await Wait(.2);
        if (GetTree().CurrentScene is not DealOrForceGame { VerificationArchiveReady: true } game)
        {
            Check(false, "menu copy opens a playable world");
            return;
        }
        Check(game.VerificationWorld.Player?.Tag == "PSE" && game.VerificationWorld.MapId == MapCatalog.CompactId,
            "the previous country and its map survived the scene change");
        await VerifyArchivePanel(game, root);
    }

    private async Task VerifyArchivePanel(DealOrForceGame game, string root)
    {
        game.VerificationPause();
        Check(SaveSystem.List(root).Any(x => x.Slot == "checkpoint" && x.NationTag == "FRA") &&
            SaveSystem.ListPrevious(root).Single(x => x.Slot == "checkpoint").NationTag == "PSE",
            "the current and previous file survived the load");
        var surface = game.VerificationOpenArchive();
        await Wait(.6);
        var scroll = (ScrollContainer)surface.FindChild("SaveListScroll", true, false);
        var clip = scroll.GetGlobalRect();
        var buttons = surface.FindChildren("LoadArchiveVersion", "Button", true, false).Cast<Button>().ToArray();
        var captions = surface.FindChildren("*", "Label", true, false).Cast<Label>().Select(l => l.Text);
        var current = SaveSystem.List(root).Single(x => x.Slot == "checkpoint");
        Check(captions.Any(t => t.Contains(Loc.Get(current.NationName)) && t.Contains(Loc.Format("save.archive.seed", 730))),
            "country and seed are localized and separated");
        var field = (LineEdit)surface.FindChild("CampaignSaveTitle", true, false);
        Check(captions.Count(t => t.Contains("06:00") && (t.StartsWith("2/2") || t.StartsWith("1/2"))) == 2 &&
              captions.Any(t => t.Contains("2036, 18:00")),
            "two same-hour saves are distinguishable beside a newer dated save");
        var world = game.VerificationWorld;
        var date = world.Date;
        var next = date;
        next.Advance(30);
        game.CommitImmediateCampaignWrite(c => c.Date = next, refreshHud: false);
        game.VerificationOpenArchive();
        Check(field.Text == SaveMetadata.Suggest(world, false) && field.Text.Contains(next.Display(withTime: true)),
            "reopening the archive proposes the current campaign date and hour");
        field.Text = "My campaign · 1986";
        field.EmitSignal(LineEdit.SignalName.TextChanged, field.Text);
        game.CommitImmediateCampaignWrite(c => c.Date = date, refreshHud: false);
        game.VerificationOpenArchive();
        Check(field.Text == "My campaign · 1986", "reopening never clobbers a hand-written title");
        field.Clear();
        field.EmitSignal(LineEdit.SignalName.TextChanged, "");
        game.VerificationOpenArchive();
        await Wait(.25);
        buttons = surface.FindChildren("LoadArchiveVersion", "Button", true, false).Cast<Button>().ToArray();
        int fit = buttons.Count(b => clip.Encloses(b.GetGlobalRect()));
        Check(fit >= 5, $"at least five whole saves in view. Full rows {fit} of {buttons.Length}");
        Check(buttons.All(b => !SettingsCatalog.TouchDevice || b.Size.Y >= 44), "tap heights");
        await Capture("archive-game");
        var top = ArchiveAction(surface, "PreviousSaves").GlobalPosition;
        scroll.ScrollVertical = 5000;
        await Wait(.2);
        Check(scroll.ScrollVertical > 0 && ArchiveAction(surface, "PreviousSaves").GlobalPosition == top,
            "the version controls stay in view when scrolling");
        PressArchive(surface, "PreviousSaves");
        await Wait(.25);
        Check(scroll.ScrollVertical == 0 && surface.FindChild("OverwriteArchiveSlot", true, false) is null
            && surface.FindChild("DeleteArchiveSlot", true, false) is null, "previous versions cannot be overwritten or deleted here");
        await Capture("archive-game-previous");
        PressArchive(surface, "CurrentSaves");
        await Wait(.25);
        game.VerificationArchiveSearch("CHECKPOINT");
        await Wait(.25);
        Check(surface.FindChildren("LoadArchiveVersion", "Button", true, false).Count == 1, "search keeps only the exact slot");
        PressArchive(surface, "DeleteArchiveSlot");
        await Wait(.2);
        var dialog = game.GetChildren().OfType<ConfirmationDialog>().FirstOrDefault(d => d.Visible);
        Check(dialog is not null, "deleting asks before touching either version");
        if (dialog is null) return;
        dialog.EmitSignal(ConfirmationDialog.SignalName.Canceled);
        await Wait(.3);
        Check(SaveSystem.ListPrevious(root).Any(x => x.Slot == "checkpoint"), "cancel preserves backup");
        var prior = game.VerificationWorld;
        PressArchive(surface, "LoadArchiveVersion");
        var until = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < until && (ReferenceEquals(game.VerificationWorld, prior) || game.VerificationLoading))
            await Wait(.2);
        Check(!game.VerificationLoading && game.VerificationWorld.Player?.Tag == "FRA" && !surface.Visible,
            "switching back through the active campaign restores the current version");
        game.VerificationOpenArchive();
        Check(field.Text == SaveMetadata.Suggest(game.VerificationWorld, false),
            "the archive field follows the new player instead of the campaign left behind");
    }
}

public partial class MainMenuScene
{
    internal void VerificationArchiveLanguage() => Relabel(this);
}

public partial class DealOrForceGame
{
    internal bool VerificationArchiveReady => _startupComplete && _campaignInProgress && !_isLoading && _hudLayer is { Visible: true };
    internal Control VerificationOpenArchive() { ShowSaveLoadInterface(); return _saveLoadLayer; }
    internal void VerificationArchiveSearch(string query)
    {
        _saveSearchField.Text = query;
        _saveSearchField.EmitSignal(LineEdit.SignalName.TextChanged, query);
    }
}
