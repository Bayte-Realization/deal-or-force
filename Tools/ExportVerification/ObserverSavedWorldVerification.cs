using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// A world nobody plays, saved and opened again through "Continue".
///
/// Seen on a phone on 30 November 2026: the corner of the new shell read "№ 1" with an empty
/// flag well and every figure at 0 - the values its labels are built with - while the date
/// plate beside it said "Observer", and the camera stood over the Pacific. A world started
/// from "Observe" never showed it, because that path asks the shell to redraw by hand.
///
/// So the step goes the way the player went: an observer world is saved, the screen is then
/// given something else to show (a watched country, a camera over open ocean), and the save
/// comes back through the function behind the menu's "Continue". What the corner and the
/// camera hold after that is what a player would be looking at.
///
/// It writes a save and loads "the latest one", so it runs only inside an isolated documents
/// profile and is the last step of a run: it replaces the campaign.
/// </summary>
public partial class ExportVerification
{
    private static readonly string[] ObserverCornerCells =
        { "Treasury", "GDP", "Population", "Debt", "Inflation", "Stability", "Manpower", "Capital" };

    private static bool HasIsolatedDocuments =>
        !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS"));

    private async Task VerifyObserverSavedWorld(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments)
        {
            GD.Print("SKIP EXPORT_VERIFY observer saved world: it writes and loads a save, so it needs an isolated documents profile");
            return;
        }
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.2);

        game.VerificationBeginObserving();
        await Wait(.4);
        var world = game.VerificationWorld;
        Check(world.ObserverMode && world.Player is null && world.HumanSeats.Count == 0 && game.VerificationWatchingWorld,
            "an observer world has no seat and no viewed country");
        var fresh = ReadObserverCorner(game, world);
        Check(fresh.Rank == Loc.Get("shell.obs.corner") && fresh.Wrong.Count == 0,
            "a new observer world shows the world's figures in the corner" + fresh.Report);
        // "Observe" redraws the shell by hand once. After that nobody is watched and nothing
        // is clicked, so only the clock is left to ask for the corner.
        var opening = WorldFigures(world);
        GD.Print(game.Call("ConsoleAdvance", "7").AsString());
        await Wait(.6);
        var firstWeek = ReadObserverCorner(game, world);
        Check(firstWeek.Rank == Loc.Get("shell.obs.corner") && firstWeek.Wrong.Count == 0,
            $"a week into a new observer world the corner follows it ({opening} -> {WorldFigures(world)})" + firstWeek.Report);

        const string slot = "verify_observer_world";
        await game.VerificationSaveToSlot(slot);
        var latest = SaveSystem.List(DealOrForceGame.ResolveSaveRoot()).FirstOrDefault();
        Check(latest?.Slot == slot, "the observer world is the latest save, the one \"Continue\" opens");
        if (latest?.Slot != slot) return;

        // What the load has to replace: a country in the corner and the camera's own starting
        // place, 17 S 160 E at the distance it is created with - open ocean.
        var openWars = Warfare.OpenWars(world);
        var watched = world.Nations.FirstOrDefault(n => n.Population > 0 && !n.Landless && openWars.Any(w => !w.Ended && w.Involves(n.Id)))
            ?? world.Nations.First(n => n.Population > 0 && !n.Landless);
        game.VerificationWatchCountry(watched);
        game.VerificationFocusMap(-17f, 160f, 12.5f);
        await Wait(.4);
        var country = ReadObserverCorner(game, world);
        Check(country.Rank != Loc.Get("shell.obs.corner") && world.Player?.Id == watched.Id,
            $"watching {watched.Tag} turns the corner to that country (rank label \"{country.Rank}\")");
        Check(ShowsCountryShares(game, out var shares),
            $"watching {watched.Tag} puts that country's debt and inflation where the world's counts were ({shares})");

        game.VerificationContinueLatestSave();
        var deadline = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < deadline && (ReferenceEquals(game.VerificationWorld, world) || game.VerificationLoading))
            await Wait(.1);
        var loaded = game.VerificationWorld;
        Check(!ReferenceEquals(loaded, world) && !game.VerificationLoading, "\"Continue\" restores the saved observer world");
        if (ReferenceEquals(loaded, world) || game.VerificationLoading) return;
        // The shell spreads its heavier views over a few frames; half a second is many of them.
        await Wait(.6);

        Check(loaded.ObserverMode && loaded.Player is null && loaded.HumanSeats.Count == 0 && game.VerificationWatchingWorld,
            "the restored world still has no seat and no viewed country");
        var corner = ReadObserverCorner(game, loaded);
        Check(corner.Rank == Loc.Get("shell.obs.corner"), $"after \"Continue\" the corner's rank label names the world (it reads \"{corner.Rank}\")");
        Check(corner.Wrong.Count == 0, "after \"Continue\" the corner cells show the world's figures" + corner.Report);
        Check((game.FindChild("ShellFlagTexture", true, false) as TextureRect)?.Texture is not null,
            "after \"Continue\" the flag well holds the world crest");

        var camera = game.VerificationCameraTarget;
        Check(NearOverview(camera),
            $"after \"Continue\" the camera opens on the land overview {DealOrForceGame.WorldOverviewLatitude:0} N " +
            $"{DealOrForceGame.WorldOverviewLongitude:0} E (it looks at {camera.Latitude:0.0}, {camera.Longitude:0.0} from {camera.Distance:0.0})");
        await Capture("observer-continue");

        // The same corner a week later: nobody is watched, so nothing but the clock asks for it.
        var before = WorldFigures(loaded);
        GD.Print(game.Call("ConsoleAdvance", "7").AsString());
        await Wait(.6);
        var week = ReadObserverCorner(game, loaded);
        Check(week.Rank == Loc.Get("shell.obs.corner") && week.Wrong.Count == 0,
            $"a week later the corner follows the world ({before} -> {WorldFigures(loaded)})" + week.Report);

        // A window that changes size (a phone turned over) lays the corner out again, and the
        // layout writes a country's captions back. The clock is stopped, so nothing else redraws.
        var windowSize = GetTree().Root.Size;
        GetTree().Root.Size = windowSize.X == 1280 ? new Vector2I(1600, 900) : new Vector2I(1280, 720);
        await Wait(.5);
        var resized = ReadObserverCorner(game, loaded);
        Check(resized.Rank == Loc.Get("shell.obs.corner") && resized.Wrong.Count == 0,
            "after the window changes size the corner still carries the world's captions and figures" + resized.Report);
        GetTree().Root.Size = windowSize;
        await Wait(.3);

        // The overview is for a world nobody looks into. A watched country and a seat keep the view.
        var target = loaded.Nations.First(n => n.Population > 0 && !n.Landless);
        game.VerificationFocusMap(-33f, -60f, 9f);
        await Wait(.2);
        var held = game.VerificationCameraTarget;
        game.VerificationWatchCountry(target);
        await Wait(.4);
        Check(loaded.Player?.Id == target.Id && SameView(game.VerificationCameraTarget, held),
            $"watching {target.Tag} leaves the camera where the observer put it");
        Check(ShowsCountryShares(game, out shares),
            $"watching {target.Tag} after the world puts that country's debt and inflation in the corner ({shares})");
        game.VerificationToggleObserverMode();
        await Wait(.4);
        Check(!loaded.ObserverMode && loaded.HumanSeats.Contains(target.Id) && SameView(game.VerificationCameraTarget, held),
            $"taking control of {target.Tag} leaves the camera where it was");
    }

    private (string Rank, List<string> Wrong, string Report) ReadObserverCorner(DealOrForceGame game, Campaign world)
    {
        var rank = (game.FindChild("ShellRankBadge", true, false) as Label)?.Text ?? "<missing>";
        var summary = ObserverUiRules.ComputeWorldSummary(world);
        var wrong = new List<string>();
        foreach (var id in ObserverCornerCells)
        {
            var cell = game.FindChild("ShellStat_" + id, true, false);
            var figure = (cell?.FindChild("ShellStatFigure", true, false) as Label)?.Text ?? "<missing>";
            var caption = (cell?.FindChild("ShellStatCaption", true, false) as Label)?.Text ?? "<missing>";
            var spec = ShellCornerTelemetry.ResolveWorldCell(id, summary, "");
            if (figure != spec.Fig || caption != Loc.Get(spec.CapKey))
                wrong.Add($"{id} reads \"{caption}\" {figure}, the world's is \"{Loc.Get(spec.CapKey)}\" {spec.Fig}");
        }
        return (rank, wrong, wrong.Count == 0 ? "" : ": " + string.Join("; ", wrong));
    }

    /// <summary>
    /// A country's debt and inflation are shares and end in a percent sign; the world view keeps
    /// the number of movements and of wars in the same two cells.
    /// </summary>
    private static bool ShowsCountryShares(DealOrForceGame game, out string report)
    {
        string Figure(string id) =>
            (game.FindChild("ShellStat_" + id, true, false)?.FindChild("ShellStatFigure", true, false) as Label)?.Text ?? "<missing>";
        var debt = Figure("Debt");
        var inflation = Figure("Inflation");
        report = $"debt {debt}, inflation {inflation}";
        return debt.EndsWith('%') && inflation.EndsWith('%');
    }

    private static string WorldFigures(Campaign world)
    {
        var summary = ObserverUiRules.ComputeWorldSummary(world);
        return string.Join(" ", new[] { "GDP", "Population", "Manpower" }
            .Select(id => { var spec = ShellCornerTelemetry.ResolveWorldCell(id, summary, ""); return spec.Fig + spec.Unit; }));
    }

    private static bool NearOverview((float Latitude, float Longitude, float Distance) camera) =>
        MathF.Abs(camera.Latitude - DealOrForceGame.WorldOverviewLatitude) < 1.5f &&
        MathF.Abs(Mathf.Wrap(camera.Longitude - DealOrForceGame.WorldOverviewLongitude, -180f, 180f)) < 1.5f &&
        MathF.Abs(camera.Distance - DealOrForceGame.WorldOverviewDistance) < .2f;

    private static bool SameView((float Latitude, float Longitude, float Distance) a, (float Latitude, float Longitude, float Distance) b) =>
        MathF.Abs(a.Latitude - b.Latitude) < .05f &&
        MathF.Abs(Mathf.Wrap(a.Longitude - b.Longitude, -180f, 180f)) < .05f &&
        MathF.Abs(a.Distance - b.Distance) < .05f;
}

public partial class DealOrForceGame
{
    internal void VerificationBeginObserving() => BeginObserving();
    internal Task VerificationSaveToSlot(string slot) { SaveToSlot(slot); return _pendingSave; }
    /// <summary>What the main menu's "Continue" runs once the campaign scene is up.</summary>
    internal void VerificationContinueLatestSave() => LoadLatestSave();
    internal bool VerificationLoading => _isLoading;
    internal bool VerificationWatchingWorld => WatchingWorld;
    internal void VerificationToggleObserverMode() => ToggleObserverMode();
    internal void VerificationFocusMap(float latitude, float longitude, float distance) => _globe.FocusOn(latitude, longitude, distance);
    internal (float Latitude, float Longitude, float Distance) VerificationCameraTarget => _globe.VerificationCameraTarget;
}

public sealed partial class GlobePresentation
{
    /// <summary>Where the camera is heading, in the terms <see cref="FocusOn"/> takes, on the globe and on the flat map alike.</summary>
    internal (float Latitude, float Longitude, float Distance) VerificationCameraTarget => _flatMap
        ? (_targetFlatY * 18f, _targetFlatX * 18f, DistanceForFlatZoom(_targetFlatZoom))
        : (-Mathf.RadToDeg(_targetPitch), Mathf.PosMod(Mathf.RadToDeg(_targetYaw), 360f) - 180f, _targetDistance);
}
