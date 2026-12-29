// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use real buttons and a deterministic pick at the same map-command boundary as a finger tap.
    private async Task VerifyAssaultPreview(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("The forecast needs isolated documents.");
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(world.NationByTag("CHN").Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        game.VerificationSelectPlayerCountry();
        var lang = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") ?? "new");
        game.Call("ApplySetting", "ui_shell");
        Loc.Language = lang;
        game.Call("RefreshLocalisedText");
        await Wait(.25);
        await new AssaultSheetCheck(this, game).Run();
    }

    private sealed class AssaultSheetCheck(ExportVerification probe, DealOrForceGame game)
    {
        private Campaign World => game.VerificationWorld;
        private Window Sheet => probe.GetTree().CurrentScene.GetNodeOrNull<Window>("AssaultPreviewHelp");
        private Button Button(string id) => game.FindChild(id, true, false) as Button;
        private readonly bool touch = PlatformProfile.Current?.IsTouchPrimary == true;
        private Army[] units;
        private int target;

        internal async Task Run()
        {
            SetUpColumn();
            var state = CampaignFingerprint.Of(World);
            var random = World.Random.State;
            var expected = Warfare.PreviewAssault(World, target, units);
            probe.Check(expected is { Line.Count: > 0, Reserve.Count: > 0 }, "preview fixture has reserves");
            game.VerificationOpenArmyOrdersPanel(units);
            await probe.Wait(.25);
            await TryCancel();
            await TryWater();
            await OpenForecast(expected);
            probe.Check(game.VerificationOrderSelection(units) && !game.VerificationOrderArmed && Sheet is null,
                "same selection after dismissing the report");
            probe.Check(World.IsPaused && World.Commands.Count == 0 && random == World.Random.State &&
                state == CampaignFingerprint.Of(World), "preview changes neither clock, orders, rolls nor world state");
        }

        private void SetUpColumn()
        {
            World.AccessGate.EnterWrite();
            try
            {
                units = World.Armies.Where(a => ArmyInteraction.CanSelect(World, a) && a.Personnel > 0 &&
                    !a.InBattle && a.EmbarkedFleetId < 0 && a.ProvinceId > 0).OrderBy(a => a.Id).Take(12).ToArray();
                var map = World.ProvinceMap;
                var lead = units.First(a => map.Neighbors[a.ProvinceId].Any(p => p > 0 && !map.IsWater(p)));
                target = map.Neighbors[lead.ProvinceId].First(p => p > 0 && !map.IsWater(p));
                foreach (var unit in units)
                {
                    unit.ProvinceId = lead.ProvinceId;
                    unit.StateMapIndex = lead.StateMapIndex;
                    unit.Divisions = 1;
                    unit.Organisation = 1;
                    unit.ReadyDay = 0;
                    unit.CutOff = false;
                }
                units[^1].ReadyDay = 90;
            }
            finally { World.AccessGate.ExitWrite(); }
        }

        private async Task Arm()
        {
            if (!game.VerificationOrderRosterShown) await Press("ArmyStripRoster");
            if (!Button("ArmyPreviewAttack").IsVisibleInTree()) await Press("ArmyPageOrders");
            var preview = Button("ArmyPreviewAttack");
            probe.Check(preview?.Text == Loc.Get("army.preview.open") && !preview.Text.StartsWith("army.preview."),
                "forecast button has a caption in " + Loc.Language);
            await probe.Capture("assault-tools");
            await Press("ArmyPreviewAttack");
            probe.Check(game.VerificationForecastArmed &&
                game.VerificationPlanFeedback.Text == Loc.Get("army.preview.aim"), "map is in preview mode");
            if (touch && game.IsNewShellActive)
                probe.Check(Button("ShellTouchMode_Order").Text == Loc.Get("army.preview.badge"),
                    "the active toolbar shows a preview instead of a marching order");
            await probe.Capture("assault-pick");
        }

        private async Task Press(string id)
        {
            await probe.PressRosterTarget(Button(id), id, touch);
            await probe.Wait(.15);
        }

        private async Task TryCancel()
        {
            await Arm();
            await Press("ArmyTapOrder");
            probe.Check(Sheet is null && !game.VerificationOrderArmed && World.Commands.Count == 0,
                "cancel forecast without ordering a march");
        }

        private async Task TryWater()
        {
            await Arm();
            game.VerificationForecastPick(0);
            await probe.Wait(.15);
            probe.Check(Sheet is null && !game.VerificationOrderArmed && World.Commands.Count == 0,
                "open water cannot order a move, fleet transfer or attack");
        }

        private async Task OpenForecast(AssaultFrontage expected)
        {
            await Arm();
            game.VerificationForecastPick(target);
            await probe.Wait(.25);
            var window = Sheet;
            probe.Check(window?.Visible == true && !game.VerificationOrderArmed, "forecast consumes exactly one map pick");
            if (window is null) return;
            var labels = window.FindChildren("AssaultPreview*", "Label", true, false).Cast<Label>()
                .Where(l => l.IsVisibleInTree()).Select(l => l.Text).ToArray();
            probe.Check(labels.Contains(Loc.Get("army.preview.assumes")) &&
                labels.All(t => !t.Contains("army.preview.")), "scope and assumptions are visible");
            CheckLine(labels, "line", expected.Line.Count);
            CheckLine(labels, "reserve", expected.Reserve.Count);
            CheckLine(labels, "waiting", expected.Waiting.Count);
            var close = window.FindChild("CloseAssaultPreviewHelp", true, false) as Button;
            probe.Check(close?.IsVisibleInTree() == true && window.Size.X < game.GetViewportRect().Size.X &&
                window.Size.Y < game.GetViewportRect().Size.Y, "forecast and close fit without hiding the map");
            await probe.Capture("assault-report");
            await probe.PressRosterTarget(close, "dismiss assault preview", touch);
            await probe.Wait(.16);
        }

        private void CheckLine(string[] labels, string key, int expected)
        {
            var title = Loc.Get("army.preview." + key) + " · " + expected;
            probe.Check(labels.Any(t => t == title || t.StartsWith(title + " · ")),
                key + " matches the selected divisions (" + expected + ")");
        }
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationForecastArmed => PreviewingAssault;

    internal void VerificationForecastPick(int province)
    {
        if (!VerificationForecastArmed) throw new InvalidOperationException("Only a preview may receive this pick.");
        OnProvinceCommanded(new GlobePick(null, null, province, 0, 0));
    }
}
