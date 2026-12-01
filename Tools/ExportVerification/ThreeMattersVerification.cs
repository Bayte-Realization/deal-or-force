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
        var rows = Rows(game, "ShellAlertRows");
        Check(rows.Count(r => r.Name.ToString().StartsWith("ShellMatter_", StringComparison.Ordinal)) is > 0 and <= 3, "the new shell shows three matters at most");
        Check(rows.Where(r => r.Name.ToString().StartsWith("ShellMatter_", StringComparison.Ordinal))
                .All(r => (r.FindChild("ShellMatterWhy", true, false) as Label)?.Text.Length > 0), "each with a line on why it counts now");
        var alerts = CampaignAlerts.Read(world, played).Count;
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

        game.VerificationBeginObserving();
        await Wait(.6);
        world = game.VerificationWorld;
        Check(world.ObserverMode && world.Player is null, "the world is watched and nobody is in the seat");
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
        var actor = pair[flat ? 3 : 1];
        var target = pair[flat ? 9 : 7];
        world.Chronicle.Record(world, "nuclear_strike", actor.Id, target.Id, "", "");
        var before = game.VerificationCameraTarget;
        await Wait(2.0);
        Check(SameView(game.VerificationCameraTarget, before), "and it waits while the map was touched a moment ago");
        await Wait(11.0);
        var expected = WorldPlaces.TryOf(world, actor.Id, target.Id, "nuclear_strike", out var latitude, out var longitude) ? (latitude, longitude) : (0f, 0f);
        var camera = game.VerificationCameraTarget;
        var off = DirectorView.Degrees(camera.Latitude, Mathf.Wrap(camera.Longitude, -180f, 180f), expected.Item1, expected.Item2);
        // On the flat map the top and the bottom edge hold the view back, so nearness is enough there.
        Check(off < (flat ? 25f : 2f) || game.VerificationDirector.Subject is not null, $"then goes to the largest event ({where}: {off:0.0} degrees off {target.Tag})");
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
    internal DirectorCamera VerificationDirector => _director;
    internal bool VerificationFlatMap => _globe.IsFlatMap;
    internal void VerificationToggleProjection() => ToggleProjection();
}
