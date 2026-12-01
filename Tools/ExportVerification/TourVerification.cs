using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// `--verify-tour-only`: what a player sees, photographed, and then the time run at the top speed with the log
    /// naming what held the long frames. The pictures are the winter map from four heights, a movement's card and the
    /// list of them, the display settings with their ready sets, the scenario window; the run is
    /// DOF_TOUR_SECONDS seconds (90) of a watched world at speed 8.
    /// </summary>
    private async Task VerifyTour(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("The tour stores settings: it requires an isolated documents profile.");
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        game.VerificationBeginObserving();
        await Wait(1.0);
        foreach (var (name, latitude, longitude, distance) in new[]
                 { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("region", 54f, 32f, 7.2f), ("near", 52.5f, 24f, 6.2f), ("sea", 42f, 18f, 8f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(3.0);
            await Capture("tour-winter-" + name);
        }

        var movement = game.VerificationWorld.ActiveNations.FirstOrDefault(n => n.Movement is { Landless: true, Dissolved: false });
        if (movement is not null)
        {
            game.VerificationShowMovement(movement.Id);
            await Wait(.8);
            await Capture("tour-movement");
            game.VerificationShowMovement(-1);
            await Wait(.8);
            Check(game.FindChild("ObservedMovementsDirectory", true, false) is Control { Visible: true }, "the list of all movements is a page of its own");
            await Capture("tour-movements");
            game.VerificationCloseMovement();
        }

        game.VerificationFocusMap(48f, 14f, 9f);
        game.VerificationSetSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 90f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        var frames = Engine.GetProcessFrames();
        await Wait(seconds);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        GD.Print($"TOUR days={game.VerificationWorld.ElapsedDays - day} seconds={took:0.0} days_per_second={(game.VerificationWorld.ElapsedDays - day) / took:0.00} fps={(Engine.GetProcessFrames() - frames) / took:0.0}");
        Check(game.VerificationWorld.ElapsedDays > day, "time runs at the top speed");
        game.VerificationPause();
        await Wait(1.5);
        await Capture("tour-after");

        game.Call("ShowSettings");
        await Wait(.3);
        game.Call("ShowSettingsCategory", "video");
        await Wait(.8);
        await Capture("tour-settings");
        game.VerificationCloseSettings();
        await Wait(.3);
        game.VerificationWorkshopOpen("library");
        await Wait(1.5);
        await Capture("tour-scenarios");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationShowMovement(int nationId)
    {
        if (nationId < 0) ShowMovementDirectory();
        else OpenObservedMovement(nationId);
    }

    internal void VerificationSetSpeed(int speed) => SetSpeed(speed);
    internal void VerificationPause() { if (!_campaign.IsPaused) TogglePause(); }
    internal void VerificationCloseSettings() { if (_settingsLayer is { Visible: true }) _settingsLayer.Visible = false; }
}
