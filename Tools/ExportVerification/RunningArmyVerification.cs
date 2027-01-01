// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private static bool WantsLateGestureWindow(string[] args) =>
        args.Any(arg => arg is "--verify-late-save-diplomacy" or "--verify-late-save-army"
            or "--verify-late-save-yards" or "--verify-late-save-dispatch" or "--verify-late-save-strain"
            or "--verify-late-save-caption" or "--verify-late-save-land-name" or "--verify-late-save-deal-places");

    // Only the existing development-only PrivateLateCopy loader may supply this world.
    private Task VerifyRunningArmy(DealOrForceGame game, Campaign world) => new LiveArmyRun(this, game, world).Run();

    private sealed class LiveArmyRun(ExportVerification probe, DealOrForceGame game, Campaign world)
    {
        private CampaignHudSnapshot Hud()
        {
            if (!ReferenceEquals(world, game.VerificationWorld) || !game.VerificationBackgroundSimulation)
                throw new InvalidOperationException("LIVE_ARMY lost the original background worker");
            var hud = game.VerificationFirstPlayRunner.ReadHudSnapshot(world);
            if (hud is null || hud.HasSimulationFault)
                throw new InvalidOperationException("LIVE_ARMY missing HUD or simulation fault");
            return hud;
        }

        private async Task Until(string stage, Func<bool> ready)
        {
            var limit = Time.GetTicksMsec() + 10000;
            while (!ready())
            {
                if (Time.GetTicksMsec() >= limit) throw new TimeoutException("LIVE_ARMY timeout " + stage);
                await probe.Wait(.04);
            }
        }

        private async Task<T> Read<T>(Func<T> query)
        {
            var limit = Time.GetTicksMsec() + 5000;
            while (!world.TryEnterRead(0, requestWindowOnMiss: true))
            {
                if (Time.GetTicksMsec() >= limit) throw new TimeoutException("LIVE_ARMY read window");
                await probe.Wait(.04);
            }
            try { return query(); }
            finally { world.ExitRead(); }
        }

        private void ValidateSeat()
        {
            if (DisplayServer.GetName() == "headless" || !game.LiveArmyLocal)
                throw new InvalidOperationException("LIVE_ARMY requires a paused rendered local human seat");
            if (!world.IsPaused || world.ProvinceController is null)
                throw new InvalidOperationException("LIVE_ARMY requires a paused world with province control");
            if (world.Commands.SubmitInterceptor != null || world.Commands.Count != 0)
                throw new InvalidOperationException("LIVE_ARMY needs an isolated empty command queue");
        }

        private async Task<Army[]> OpenRoster()
        {
            var pair = await Read(() => CheckedMarch.PickPair(world));
            game.GetViewport().NotifyMouseExited();
            game.GetViewport().NotifyMouseEntered();
            game.VerificationResetArmyOrdersPanel();
            game.VerificationPickArmies(pair);
            await probe.Wait(.22);
            if (!game.VerificationOrderRosterShown)
                await probe.PressRosterTarget(LiveButton(game, "ArmyStripRoster"), "live-roster", Platform.PlatformProfile.Current?.IsTouchPrimary == true);
            await Until("roster", () => game.VerificationOrderRosterShown && game.VerificationOrderSelection(pair) &&
                game.LiveArmyViewsReady);
            return pair;
        }

        internal async Task Run()
        {
            ValidateSeat();
            using var shell = new UiShellScope(SettingsCatalog.Chosen("ui_shell"));
            var requested = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
            game.ApplySettingChoice("ui_shell", requested);
            await probe.Wait(.4);
            if (game.IsNewShellActive != (requested == "new"))
                throw new InvalidOperationException("LIVE_ARMY requested shell did not activate");
            GD.Print($"LIVE_ARMY shell={requested}");
            var pair = await OpenRoster();
            var from = world.ElapsedHours;
            using var watch = new CheckedMarch(world, pair[1]);
            try
            {
                game.VerificationStartMaximumSpeed();
                await Until("worker start", () => RunningAfter(from));
                await SelectRows(pair);
                await March(watch, from);
                probe.Check(game.VerificationRosterLead(pair[1]), "one friendly march from the selected row");
            }
            finally
            {
                if (ReferenceEquals(world, game.VerificationWorld)) game.LiveArmyPause();
            }
            await Until("pause", () => Hud().IsPaused && game.VerificationFirstPlayRunner.DesiredPaused);
            watch.RequireIssued();
            probe.Check(world.Commands.Count == 0 && !Hud().HasSimulationFault, "live army queue drained without fault");
            GD.Print($"LIVE_ARMY complete row_presses=2 moves={watch.Attempts} hours={Hud().ElapsedHours - from} paused=true");
        }

        private async Task March(CheckedMarch watch, long from)
        {
            var target = await Read(watch.Prepare);
            if (world.AccessGate.IsHeldByCurrentThread || !RunningAfter(from))
                throw new InvalidOperationException("LIVE_ARMY cannot dispatch inside a read or a pause");
            GD.Print("LIVE_ARMY dispatch begin");
            var start = Time.GetTicksMsec();
            game.LiveArmyMarch(target);
            var elapsed = Time.GetTicksMsec() - start;
            GD.Print($"LIVE_ARMY dispatch end ms={elapsed} attempts={watch.Attempts} result={watch.Move?.Result}");
            if (elapsed >= 10000) throw new TimeoutException("LIVE_ARMY dispatch");
            watch.RequireIssued();
            var sent = Hud().ElapsedHours;
            await Until("post-order progress", () => RunningAfter(sent) && game.LiveArmyViewsReady);
            if (!await Read(watch.HasRouteOrArrived)) throw new InvalidOperationException("LIVE_ARMY route not applied");
            watch.RequireIssued();
        }

        private bool RunningAfter(long hour)
        {
            var snapshot = Hud();
            return !snapshot.IsPaused && snapshot.ElapsedHours > hour && !game.VerificationFirstPlayRunner.DesiredPaused;
        }

        private async Task SelectRows(Army[] pair)
        {
            await Press(LiveButton(game, "ArmyChooseSeveral"), "begin");
            await Until("chooser", () => game.LiveArmyChoosing && game.LiveArmyViewsReady);
            await Press(game.VerificationRosterButton(pair[0].Id), "first-row");
            await Until("one marked", () => game.LiveArmyMarked(pair[0]) && game.LiveArmyViewsReady);
            await Press(LiveButton(game, "ArmyChooseCancel"), "cancel");
            await Until("cancelled", () => !game.LiveArmyChoosing && game.VerificationOrderSelection(pair) &&
                game.LiveArmyViewsReady);
            await Press(game.VerificationRosterButton(pair[1].Id), "second-row");
            var single = new[] { pair[1] };
            await Until("one recipient", () => game.LiveArmyViewsReady && game.VerificationRosterLead(pair[1]) &&
                game.VerificationOrderSelection(single) && game.VerificationRosterButton(pair[1].Id)?.IsVisibleInTree() == true);
        }

        private async Task Press(Button button, string name)
        {
            if (Hud().IsPaused || !GodotObject.IsInstanceValid(button))
                throw new InvalidOperationException("LIVE_ARMY unreachable " + name);
            TooltipKeeper.DismissFor(game);
            await probe.RevealDiplomacyButton(button);
            var point = PressPoint(button);
            using var gesture = new DiplomacyGesture(button);
            await gesture.Send("army-" + name, point, () =>
            {
                game.LiveArmyRefresh();
                return probe.Wait(.09);
            });
            await probe.Wait(.09);
            if (gesture.Result is not { Presses: 1, ReadyAtRelease: true, RemovedBeforeRelease: false })
                throw new InvalidOperationException("LIVE_ARMY lost or repeated " + name);
            GD.Print($"LIVE_ARMY click={name} presses=1 worker={!Hud().IsPaused}");
        }

        private Vector2 PressPoint(Button button)
        {
            if (button.Disabled || !button.IsVisibleInTree()) throw new InvalidOperationException("LIVE_ARMY inactive button");
            var root = game.GetTree().Root;
            var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            if (button.GetWindow() != root) point += button.GetWindow().Position;
            root.PushInput(new InputEventMouseMotion { Position = point }, true);
            if (button.GetViewport().GuiGetHoveredControl() != button)
                throw new InvalidOperationException("LIVE_ARMY covered target");
            return root.GetFinalTransform() * point;
        }
    }

    // The test observes the ordinary queue. An unexpected or duplicate command fails closed.
    private sealed class CheckedMarch : IDisposable
    {
        private readonly Campaign _world;
        private readonly Army _unit;
        private readonly int _issuer;
        private int _origin, _target;
        internal int Attempts { get; private set; }
        internal MoveArmyCommand Move { get; private set; }

        internal CheckedMarch(Campaign world, Army unit)
        {
            _world = world;
            _unit = unit;
            _issuer = unit.NationId;
            if (world.Commands.SubmitInterceptor != null) throw new InvalidOperationException("LIVE_ARMY transport in use");
            world.Commands.SubmitInterceptor = Inspect;
        }

        private static bool Own(Campaign c, int p) => p > 0 && p <= c.ProvinceMap.ProvinceCount &&
            !c.ProvinceMap.IsWater(p) && c.ProvinceMap.ProvinceToNation[p] == c.Player.MapIndex &&
            c.ProvinceController[p] == c.Player.MapIndex;

        private static bool Available(Campaign c, Army a) => ArmyInteraction.CanSelect(c, a) &&
            a is { InBattle: false, EmbarkedFleetId: < 0, Personnel: > 0 } && Own(c, a.ProvinceId);

        private static int Next(Campaign c, Army a) =>
            c.ProvinceMap.LandNeighbors[a.ProvinceId].FirstOrDefault(p => p != a.ProvinceId && Own(c, p));

        internal static Army[] PickPair(Campaign c)
        {
            var own = c.Armies.Where(a => Available(c, a)).OrderBy(a => a.Route.Count > 0).ThenBy(a => a.Id).ToArray();
            var mover = own.FirstOrDefault(a => Next(c, a) > 0);
            if (own.Length < 2 || mover is null)
                throw new InvalidOperationException("LIVE_ARMY fixture needs two own land units and an adjacent own destination");
            return new[] { own.First(a => a != mover), mover };
        }

        internal GlobePick Prepare()
        {
            if (Attempts != 0) throw new InvalidOperationException("LIVE_ARMY unexpected order during selection");
            if (!Available(_world, _unit) || !_world.Armies.Contains(_unit))
                throw new InvalidOperationException("LIVE_ARMY unavailable unit");
            _origin = _unit.ProvinceId;
            _target = Next(_world, _unit);
            if (_target <= 0) throw new InvalidOperationException("LIVE_ARMY friendly destination changed");
            var map = _world.ProvinceMap;
            var centre = map.CenterOf(_target);
            return new GlobePick(_world.Player, _world.StateByMapIndex(map.ProvinceToState[_target]),
                _target, centre.Latitude, centre.Longitude);
        }

        private bool Inspect(ICampaignCommand input)
        {
            Attempts++;
            if (Attempts != 1 || input is not MoveArmyCommand { AppendWaypoint: false, SupportAttack: false } order) return true;
            if (!_world.AccessGate.IsWriterHeldByCurrentThread || _world.IsPaused) return true;
            if (!Matches(order) || !StillFriendly()) return true;
            Move = order;
            return false;
        }

        private bool Matches(MoveArmyCommand order) =>
            (order.IssuerId, order.ArmyId, order.TargetProvinceId) == (_issuer, _unit.Id, _target);

        private bool StillFriendly() => _unit.ProvinceId == _origin && _world.Armies.Contains(_unit) &&
            Available(_world, _unit) && Own(_world, _target);

        internal bool HasRouteOrArrived() => _unit.ProvinceId == _target ||
            _unit.OrderProvinceId == _target && _unit.DirectOrder && _unit.Route.Contains(_target);

        internal void RequireIssued()
        {
            if (Attempts != 1 || Move?.Result != ArmyMoveResult.Issued)
                throw new InvalidOperationException("LIVE_ARMY expected exactly one applied friendly march");
        }

        public void Dispose()
        {
            if (_world.Commands.SubmitInterceptor == Inspect) _world.Commands.SubmitInterceptor = null;
        }
    }
}

public partial class DealOrForceGame
{
    internal bool LiveArmyLocal => !_networkConnected && _campaign?.Player is { IsHuman: true } &&
        !ObserverUiRules.IsObserving(_campaign, _observerMode) && _hudLayer.Visible;

    internal bool LiveArmyChoosing => _rosterChoiceSource is not null;
    internal bool LiveArmyMarked(Army army) => _rosterChoice.Count == 1 && _rosterChoice.Contains(army);
    internal bool LiveArmyViewsReady => !_armyReadQueued && _pendingWorkspaceNavigation is null;
    internal void LiveArmyRefresh() { RefreshArmyPanel(); RefreshPlanningBar(); }
    internal void LiveArmyMarch(GlobePick target) => OnProvinceCommanded(target);

    internal void LiveArmyPause()
    {
        if (VerificationBackgroundSimulation ? !_simRunner.DesiredPaused : !_campaign.IsPaused) TogglePause();
    }
}
