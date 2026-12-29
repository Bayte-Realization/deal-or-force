using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// The three matters and the director's camera in the running game. First a country is played in
/// the classic shell, so that its list has "Cabinet vacancies" and "No current research"; then the
/// world is watched and the shells are switched both ways, and none of that country's rows may be
/// on the screen. Then the director: it must go to an event of the world, stand still while a hand
/// is on the map, and do both on the flat map as well.
///
/// It leaves an observer world behind it, so it runs before the step that saves one.
/// </summary>
public partial class ExportVerification
{
    private async Task VerifyThreeMatters(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        if (HasIsolatedDocuments && System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        var played = world.NationByTag("POL") ?? world.Nations.First(n => n.Population > 0 && !n.Landless);
        SettingsCatalog.Store("ui_shell", "classic");
        game.Call("ApplySetting", "ui_shell");
        world.ConfigureSinglePlayer(played.Id);
        world.IsPaused = true;
        played.Cabinet.Clear();
        played.CurrentResearch = "";
        game.Call("Refresh");
        game.Call("RefreshSituationRoom", true);
        await Wait(.4);
        Check(PlayedRows(game).Count > 0, $"the classic list has rows of {played.Tag} to be mistaken for the world's");

        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.4);
        await VerifyTouchBriefing(game, false);
        var rows = Rows(game, "ShellAlertRows");
        Check(rows.Count(r => r.Name.ToString().StartsWith("ShellMatter_", StringComparison.Ordinal)) is > 0 and <= 3, "the new shell shows three matters at most");
        Check(rows.Where(r => r.Name.ToString().StartsWith("ShellMatter_", StringComparison.Ordinal))
                .All(r => (r.FindChild("ShellMatterWhy", true, false) as Label)?.Text.Length > 0), "each with a line on why it counts now");
        await VerifyMatterOverflow(game, CampaignAlerts.Read(world, played).Count);

        game.VerificationBeginObserving();
        await Wait(.6);
        world = game.VerificationWorld;
        Check(world.ObserverMode && world.Player is null, "the world is watched and nobody is in the seat");
        await VerifyTouchBriefing(game, true);
        Check(WatcherRowsOnly(game, out var strange), "the new shell's column is the world's" + strange);
        foreach (var shell in new[] { "classic", "new", "classic" })
        {
            SettingsCatalog.Store("ui_shell", shell);
            game.Call("ApplySetting", "ui_shell");
            await Wait(1.2);
            var left = PlayedRows(game);
            Check(left.Count == 0, $"after switching to the {shell} shell no row of {played.Tag} is on the screen" + (left.Count == 0 ? "" : ": " + string.Join(", ", left)));
            Check(game.FindChild("CampaignAlertPopup", true, false) is not Control { Visible: true }, $"nor is the whole list open by itself ({shell})");
        }
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.6);
        Check(WatcherRowsOnly(game, out strange), "and the new shell's column is still the world's" + strange);
        await Capture("three-matters-observer");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) WorldMatters.Read(world);
        var read = clock.Elapsed.TotalMilliseconds / 20.0;
        clock.Restart();
        for (var i = 0; i < 20; i++) new WorldEventWatch().Fresh(world);
        GD.Print($"[verify] the world's matters read in {read:0.00} ms, the director's events in {clock.Elapsed.TotalMilliseconds / 20.0:0.00} ms " +
                 $"({Warfare.OpenWars(world).Count} wars, {world.ActiveNations.Count} countries)");

        await VerifyDirectorCamera(game, world, flat: false);
        game.VerificationToggleProjection();
        await Wait(.8);
        await VerifyDirectorCamera(game, world, flat: true);
        game.VerificationToggleProjection();
        await Wait(.5);
    }

    private async Task VerifyDirectorCamera(DealOrForceGame game, Campaign world, bool flat)
    {
        var where = flat ? "flat map" : "globe";
        Check(game.VerificationFlatMap == flat, $"the {where} is on the screen");
        var medallion = game.FindChild("ShellDirectorBtn", true, false) as Button;
        var spin = game.FindChild("ShellShowcasePanBtn", true, false) as Button;
        Check(medallion is { Visible: true } && spin is { Visible: false }, "a watcher's map bar has the director in place of the turning Earth");
        var pair = world.Nations.Where(n => n.Population > 0 && !n.Landless && MathF.Abs(n.CapitalLatitude) + MathF.Abs(n.CapitalLongitude) > 1f)
            .OrderByDescending(n => n.Gdp).Take(40).ToArray();
        // Somewhere the director has no reason to be by itself: over open ocean.
        game.VerificationFocusMap(-35f, -110f, 11f);
        await Wait(.5);
        medallion?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Check(game.DirectorCameraOn, $"a press on it starts the director ({where})");
        var actor = pair[0];
        var target = pair[flat ? 9 : 7];
        // As the simulation writes it: who struck whom, and the region by the name it goes by.
        world.Chronicle.Record(world, "nuclear_strike", actor.Id, target.Id, "", world.StateByMapIndex(target.CapitalStateMapIndex)?.DisplayName ?? "");
        var before = game.VerificationCameraTarget;
        await Wait(2.0);
        Check(SameView(game.VerificationCameraTarget, before), "and it waits while the map was touched a moment ago");
        await Wait(11.0);
        var subject = game.VerificationDirector.Subject;
        Check(subject is { Kind: "nuclear" }, $"then goes to the largest event ({where}: {subject?.Key ?? "nothing"})");
        var camera = game.VerificationCameraTarget;
        // On the flat map the top and the bottom edge hold the view back, so across is what is measured there.
        var off = subject is null ? 180f : flat
            ? MathF.Abs(Mathf.Wrap(camera.Longitude - subject.Longitude, -180f, 180f))
            : DirectorView.Degrees(camera.Latitude, Mathf.Wrap(camera.Longitude, -180f, 180f), subject.Latitude, subject.Longitude);
        Check(off < 1f, $"and stands over it ({where}: {off:0.00} degrees off)");
        var struck = subject is null ? 180f : DirectorView.Degrees(subject.Latitude, subject.Longitude, target.CapitalLatitude, target.CapitalLongitude);
        Check(flat || struck < 12f, $"which is where the blow fell, not where it came from ({struck:0.0} degrees from {target.Tag}'s capital)");
        var caption = game.FindChild("ShellDirectorCaption", true, false) as Control;
        var title = (game.FindChild("ShellDirectorTitle", true, false) as Label)?.Text ?? "";
        Check(caption is { Visible: true } && title.Length > 0 && !title.Contains("chronicle.", StringComparison.Ordinal), $"and names it on the caption: {title}");
        await Capture("director-" + (flat ? "flat" : "globe"));

        game.VerificationFocusMap(20f, 100f, 9f);
        world.Chronicle.Record(world, "world_war_began", pair[2].Id, pair[5].Id, "x");
        await Wait(.6);
        var held = game.VerificationCameraTarget;
        await Wait(3.0);
        Check(SameView(game.VerificationCameraTarget, held), $"a hand that moves the map has it to itself, whatever happens in the world ({where})");
        Check(game.FindChild("ShellDirectorCaption", true, false) is not Control { Visible: true }, "and the caption is gone with the camera");
        medallion?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Check(!game.DirectorCameraOn, "a second press stops the director");
        var last = game.VerificationCameraTarget;
        await Wait(8.0);
        Check(SameView(game.VerificationCameraTarget, last), "and the camera stays where it was left");
    }

    private async Task VerifyMatterOverflow(DealOrForceGame game, int alerts)
    {
        if (game.FindChild("ShellMattersMore", true, false) is Button more)
        {
            more.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.2);
            var open = Rows(game, "ShellMattersRestRows").Count(r => r.Name.ToString().StartsWith("ShellMatterRest_", StringComparison.Ordinal));
            Check(open + 3 >= alerts, $"the more row opens all the rest ({open} of {alerts - 3})");
            var sheet = game.FindChild("ShellAlertColumn", true, false) as Control;
            Check(sheet is not null && sheet.GetGlobalRect().End.Y <= game.Size.Y, "and the sheet stays on the screen");
            await Capture("three-matters-player");
            (game.FindChild("ShellMattersMore", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.2);
            Check(game.FindChild("ShellMattersRest", true, false) is null, "and folds it again");
        }
        else Check(alerts <= 3, $"no more row only because there is nothing for it ({alerts})");

        var (folded, expanded, restored) = ShellAlertColumnView.VerificationHiddenMatterHeight();
        Check(expanded == folded, $"only the restore row remains above Watching ({expanded} vs {folded})");
        Check(restored, "the last hidden matter can still be restored without an overflow list");
    }

    private async Task VerifyTouchBriefing(DealOrForceGame game, bool watching)
    {
        var toggle = game.FindChild("ShellBriefingToggle", true, false) as Button;
        var panel = game.FindChild("ShellBriefingDetails", true, false) as Control;
        var mail = game.FindChild("ShellBriefingMail", true, false) as Button;
        var sheet = game.FindChild("ShellAlertColumn", true, false) as Control;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        Check(toggle?.IsVisibleInTree() == touch, "one-line briefing follows touch input");
        if (!touch || toggle is null || panel is null || sheet is null) return;
        Check(!panel.IsVisibleInTree() && sheet.Size.Y <= 76f, "the map starts with just a compact briefing");
        Check(mail is not null && mail.IsVisibleInTree() != watching, "the mail shortcut belongs to a player");
        await Capture(watching ? "briefing-observer" : "briefing-player");
        if (!watching)
        {
            await VerifyTouchReadouts(game);
            await ClickCampaignIdentity(game.FindChild("ShellBriefingNews", true, false) as Button, "news journal");
            Check(game.FindChild("ShellRecentNewsModal", true, false) is Control { Visible: true }, "the news journal opens from the map");
            await ClickCampaignIdentity(game.FindChild("CloseShellNewsModal", true, false) as Button, "close news journal");
            await Wait(.2);
        }
        await ClickCampaignIdentity(toggle, "expand briefing");
        Check(panel.IsVisibleInTree(), "expansion exposes the full list and outliner");
        await ClickCampaignIdentity(toggle, "collapse briefing");
        Check(!panel.IsVisibleInTree() && sheet.Size.Y <= 76f, "the map is free again after folding");
        await ClickCampaignIdentity(toggle, "reopen briefing");
    }

    private async Task VerifyTouchReadouts(DealOrForceGame game)
    {
        Button ButtonNamed(string name) => game.FindChild(name, true, false) as Button;
        bool Visible(string name) => game.FindChild(name, true, false) is Control c && c.IsVisibleInTree();
        var page = ButtonNamed("ShellMetricPage");
        var war = Visible("ShellStat_War");
        if (page?.IsVisibleInTree() == true)
        {
            Check(Visible("ShellStat_Treasury") && Visible("ShellStat_Manpower") && !Visible("ShellStat_GDP"),
                "the first touch page shows cash and reserves");
            await ClickCampaignIdentity(page, "economic figures");
            Check(Visible("ShellStat_GDP") && Visible("ShellStat_Population") && Visible("ShellStat_Inflation") &&
                Visible("ShellStat_Debt") && Visible("ShellOutputNote") && !Visible("ShellStat_Manpower") &&
                war == Visible("ShellStat_War"), "the second page explains GDP and retains the war indicator");
            await Wait(.4);
            var note = game.FindChild("ShellOutputText", true, false) as Label;
            Check(note?.IsVisibleInTree() == true && note.Size.X > 120 && note.Size.Y > 10 &&
                  note.Text == Loc.Get("hud.economy.short") && note.GetVisibleLineCount() > 0,
                  "the output explanation occupies a visible line under the figures");
            await Capture("briefing-economy");
            await ClickCampaignIdentity(page, "back to first figures");
            Check(!Visible("ShellOutputNote") && Visible("ShellStat_Capital") && Visible("ShellStat_Stability"),
                "the first page restores government indicators");
        }
        else Check(Visible("ShellStat_Treasury") && Visible("ShellStat_Population"), "wide touch layouts expose all figures");
        var clock = game.FindChild("ShellClockState", true, false) as Label;
        var pause = ButtonNamed("ShellDatePauseButton");
        Check(clock?.Text.Contains(Loc.Format("hud.clock.paused", game.VerificationClockSpeed)) == true, "paused state includes selected speed");
        await ClickCampaignIdentity(pause, "start time");
        Check(clock?.Text == Loc.Format("hud.clock.running", game.VerificationClockSpeed), "running state replaces pause immediately");
        await Capture("briefing-running");
        await ClickCampaignIdentity(pause, "pause time");
        Check(clock?.Text == Loc.Format("hud.clock.paused", game.VerificationClockSpeed), "second tap returns to pause");
        await ClickCampaignIdentity(ButtonNamed("ShellTouchMode_BoxSelect"), "select with a box");
        var toast = game.FindChild("ShellTouchModeToastLabel", true, false) as Label;
        Check(toast?.IsVisibleInTree() == true && toast.Text == Loc.Get("mobile.mode.box.toast"),
            "box selection gives the gesture without hover");
        await Capture("briefing-box");
        await ClickCampaignIdentity(ButtonNamed("ShellTouchMode_Select"), "return to selection");
    }

    private static List<Button> Rows(Node game, string container) =>
        (game.FindChild(container, true, false)?.FindChildren("*", "Button", true, false) ?? new Godot.Collections.Array<Node>())
            .OfType<Button>().Where(b => !b.IsQueuedForDeletion()).ToList();

    /// <summary>Rows of a played country's own matters that are on the screen now, in either shell.</summary>
    private static List<string> PlayedRows(DealOrForceGame game)
    {
        var found = new List<string>();
        foreach (var prefix in new[] { "CampaignAlertRow_", "CampaignHint_", "ShellMatter_", "ShellMatterRest_" })
            foreach (var row in game.FindChildren(prefix + "*", "Button", true, false).OfType<Button>())
            {
                var id = row.Name.ToString()[prefix.Length..];
                if (row.IsVisibleInTree() && !row.IsQueuedForDeletion() && !id.StartsWith("world", StringComparison.Ordinal) && !id.StartsWith("obs_", StringComparison.Ordinal))
                    found.Add(row.Name.ToString());
            }
        return found;
    }

    private static bool WatcherRowsOnly(DealOrForceGame game, out string report)
    {
        var strange = Rows(game, "ShellAlertRows").Select(r => r.Name.ToString())
            .Where(n => n.StartsWith("ShellMatter", StringComparison.Ordinal) && !n.StartsWith("ShellMatters", StringComparison.Ordinal) && !n.Contains("_obs_", StringComparison.Ordinal)).ToArray();
        report = strange.Length == 0 ? "" : ": " + string.Join(", ", strange);
        return strange.Length == 0;
    }
}

public partial class DealOrForceGame
{
    internal int VerificationClockSpeed => _speed;
    internal DirectorCamera VerificationDirector => _director;
    internal bool VerificationFlatMap => _globe.IsFlatMap;
    internal void VerificationToggleProjection() => ToggleProjection();
}

internal sealed partial class ShellAlertColumnView
{
    // A detached sheet avoids touching the player's snoozes. The last row has
    // just been hidden while both More and Watching were open.
    internal static (float Folded, float Expanded, bool Restored) VerificationHiddenMatterHeight()
    {
        var sheet = new PanelContainer();
        try
        {
            var view = new ShellAlertColumnView(new ShellContext(), null)
            {
                _profile = ShellLayout.ForViewport(1024, 768, touchMode: true),
                _sheet = sheet, _outlinerOpen = true,
                _alertRows = new VBoxContainer(), _briefingRow = new HBoxContainer(),
                EventDock = new VBoxContainer(), _outlinerTopRule = new Control(), _outlinerToggleBtn = new Button()
            };
            sheet.AddChild(view._briefingRow);
            sheet.AddChild(view.EventDock);
            sheet.AddChild(view._alertRows);
            sheet.AddChild(view._outlinerTopRule);
            sheet.AddChild(view._outlinerToggleBtn);
            var snap = new ShellAlertSnapshot(Array.Empty<ShellAlertEntry>(), 0, Array.Empty<ShellOutlinerGroup>(), false);
            view._snoozes.Hide(new CampaignAlert("hidden", CampaignAlertGroup.Should, "", "", CampaignAlertRoute.Situation), 0, 7);
            var folded = view.MattersHeight(snap);
            view._moreOpen = true;
            view.BuildMatterRows(snap);
            var expanded = view.MattersHeight(snap);
            var restore = view._alertRows.FindChild("ShellMattersHidden", true, false) as Button;
            if (restore is not { Visible: true } || view._alertRows.GetChildCount() != 1) return (folded, expanded, false);
            restore.EmitSignal(BaseButton.SignalName.Pressed);
            return (folded, expanded, view.HiddenCount == 0);
        }
        finally { sheet.Free(); }
    }
}
