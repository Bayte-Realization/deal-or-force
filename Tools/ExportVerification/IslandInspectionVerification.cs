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
    private const string IslandInspectionOption = "--verify-island-inspection-only";

    // Called before loading the game. Fail early instead of silently falling through to a full tour.
    private static void PrepareIslandInspection(string[] args)
    {
        if (!args.Contains(IslandInspectionOption)) return;
        if (!args.Contains("--verify-development") || !IslandProfileIsIsolated())
            throw new InvalidOperationException("ISLAND requires --verify-development and absolute DOF_VERIFICATION_DOCUMENTS.");
        if (DisplayServer.GetName() == "headless" || !PlatformProfile.Current.IsTouchPrimary)
            throw new InvalidOperationException("ISLAND requires a rendered touch profile. Set DOF_EMULATE_PHONE=1 before launch.");
        SettingsCatalog.Store("map_pack", MapCatalog.GeographicId);
        SettingsCatalog.Store("fresh_world_each_game", false);
        SettingsCatalog.Store("background_fps", "0");
    }

    private static bool IslandProfileIsIsolated() => HasIsolatedDocuments &&
        System.IO.Path.IsPathFullyQualified(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS"));

    private async Task VerifyIslandInspection(DealOrForceGame game, string[] args)
    {
        game.VerifyWindowSample(true, false);
        try
        {
            await StartIslandSeat(game, VerificationArgument(args, "--verify-language"));
            using var run = new IslandRun(this, game);
            await run.Verify();
        }
        finally { game.VerifyWindowClear(); }
    }

    private async Task StartIslandSeat(DealOrForceGame game, string language)
    {
        var world = game.VerificationWorld;
        if (world is not { ScenarioId: "2024", MapId: MapCatalog.GeographicId, ProvinceMap.ProvinceCount: 34000 })
            throw new InvalidOperationException($"ISLAND needs Geographic 2024, got {world.ScenarioId}/{world.MapId}/{world.ProvinceMap?.ProvinceCount}.");
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("RUS").Id);
        }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        var shell = OS.GetEnvironment("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        if (!string.IsNullOrEmpty(language))
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
        }
        CloseTourScreens(game);
        game.VerificationClearOrderUnits();
        game.VerificationCloseContentionSelection();
        game.VerificationSelectPlayerCountry();
        game.VerificationShowcasePan = false;
        game.VerificationGlobe.CountrySelectionOnly = false;
        game.VerificationGlobe.TouchAdapter.SetTapMode(TouchTapMode.Select);
        await Wait(.6);
        Check(game.IsNewShellActive == (shell == "new"), $"ISLAND shell={shell} language={Loc.Language}");
    }

    // Measured on the shipped 5760 x 2880 raster. A blank cell and a distinct
    // adjacent land cell are checked independently of the assistance algorithm.
    internal readonly record struct IslandSite(int Province, Vector2I Ocean, Vector2I Ground)
    {
        internal float Latitude => 90f - (Ocean.Y + .5f) / 16f;
        internal float Longitude => (Ocean.X + .5f) / 16f - 180f;
        internal int Water => Ocean.Y * 5760 + Ocean.X;
        internal int Land => Ground.Y * 5760 + Ground.X;
    }

    private sealed class IslandRun : IDisposable
    {
        private static readonly IslandSite Own = new(7576, new(5331, 669), new(5331, 670));
        private static readonly IslandSite Hidden = new(24269, new(5649, 1418), new(5648, 1418));
        private readonly ExportVerification probe;
        private readonly DealOrForceGame game;
        private readonly GlobePresentation globe;
        private readonly Campaign world;
        private int taps, empty, commands, ordinary, confirmed, acceptedId;
        private ulong fingerprint;

        internal IslandRun(ExportVerification probe, DealOrForceGame game)
        {
            this.probe = probe;
            this.game = game;
            globe = game.VerificationGlobe;
            world = game.VerificationWorld;
            Require(globe.InspectIsland is not null, "inspection callback installed before observation");
            globe.TouchAdapter.TapRequested += TapSeen;
            globe.EmptyMapClicked += EmptySeen;
            globe.CountryPicked += OrdinaryPick;
            globe.InspectIsland += Confirmed;
            globe.ProvinceCommanded += OrderSeen;
            globe.AltProvinceSplitCommanded += OrderSeen;
            globe.DesktopArmyPointTargetPicked += OrderSeen;
        }

        public void Dispose()
        {
            globe.TouchAdapter.TapRequested -= TapSeen;
            globe.EmptyMapClicked -= EmptySeen;
            globe.CountryPicked -= OrdinaryPick;
            globe.InspectIsland -= Confirmed;
            globe.ProvinceCommanded -= OrderSeen;
            globe.AltProvinceSplitCommanded -= OrderSeen;
            globe.DesktopArmyPointTargetPicked -= OrderSeen;
        }

        private void TapSeen(Vector2 point) => taps++;
        private void EmptySeen() => empty++;
        private void OrdinaryPick(GlobePick pick) => ordinary++;
        private void OrderSeen(GlobePick pick) => commands++;
        private void Confirmed(GlobePick pick) { confirmed++; acceptedId = pick.ProvinceId; }

        private void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException($"ISLAND {detail}. {globe.VerificationIslandStatus} " +
                $"taps={taps} empty={empty} commands={commands} ordinary={ordinary} confirmed={confirmed}");
            probe.Check(true, "ISLAND " + detail);
        }

        private ulong Snapshot()
        {
            if (!world.TryEnterRead(500, true)) throw new InvalidOperationException("ISLAND world read timed out.");
            try { return CampaignFingerprint.ForNetwork(world); }
            finally { world.ExitRead(); }
        }

        private void VerifyUnchanged(string phase)
        {
            Require(world.IsPaused && world.Commands.Count == 0 && commands == 0 && ordinary == 0,
                phase + " no orders or ordinary country dispatch");
            Require(Snapshot() == fingerprint, phase + " simulation and live-order fingerprint unchanged");
        }

        internal async Task Verify()
        {
            Require(world.Player is { IsHuman: true, Tag: "RUS" } && world.IsPaused, "paused human RUS");
            Require(world.Wars.Any(w => !w.Ended && w.Involves(world.Player.Id)), "active wartime fixture");
            Require(MapCatalog.ActiveMapId == world.MapId && !game.VerifyWindowHeld, "loaded Geographic window is active");
            fingerprint = Snapshot();
            await CheckCancellation();
            await CheckCameraChange();
            await CheckFog();
            await CheckPanLock();
            await CheckUnitAndBlock();
            await CheckAccept(View.Flat);
            await CheckAccept(View.Globe);
            VerifyUnchanged("complete");
            GD.Print($"ISLAND_INSPECTION complete confirmed={confirmed} ordinary={ordinary} orders={commands} " +
                $"fingerprint={fingerprint:X16} viewport={game.GetViewportRect().Size}");
        }

        private async Task Until(Func<bool> done, string description, TimeSpan? wait = null)
        {
            var end = Time.GetTicksMsec() + (ulong)(wait ?? TimeSpan.FromSeconds(2.2)).TotalMilliseconds;
            while (!done() && Time.GetTicksMsec() < end) await probe.Wait(.035);
            Require(done(), description);
        }

        private enum View { Flat, Globe, WithArmy }

        private async Task<Vector2> Aim(IslandSite site, View view)
        {
            var grid = world.ProvinceMap;
            Require(grid.CellToProvince[site.Water] == 0 && grid.CellToProvince[site.Land] == site.Province,
                $"verified water={site.Water} land={site.Land} expected={site.Province}");
            // With a left-hand roster, keep the target to the right of that panel.
            game.VerificationContinuityView(view != View.Globe, site.Latitude, site.Longitude - (view == View.WithArmy ? 4f : 0f), 5.45f);
            await probe.Wait(.35);
            await Until(() => globe.VerificationIslandSettled(world.Player),
                $"stationary camera and uploaded human visibility view={view}", TimeSpan.FromMilliseconds(5000));
            var pixel = globe.VerificationIslandOcean(site);
            var visible = site == Own;
            Require(globe.VerificationIslandVisibility(site) == (visible, visible),
                $"campaign and published fog independently agree for {site.Province}");
            return pixel;
        }

        private async Task Touch(Control target, Vector2 local, string purpose)
        {
            var viewport = target.GetViewport();
            var point = target.GetGlobalTransformWithCanvas() * local;
            viewport.PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
            var hit = viewport.GuiGetHoveredControl();
            Require(hit == target, $"{purpose} actual GUI hit={hit?.Name} expected={target.Name} at {point}");
            var window = viewport.GetFinalTransform() * point;
            var trace = new IslandTrace();
            target.GuiInput += trace.Observe;
            try
            {
                // Both edges before the next draw. A slow frame cannot turn the tap into a hold.
                Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = window, Pressed = true });
                Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = window, Pressed = false });
                await probe.Wait(.15);
            }
            finally { target.GuiInput -= trace.Observe; }
            GD.Print($"ISLAND_INPUT {purpose} control={target.Name} canvas={point} window={window} {trace}");
            Require(trace.Pair, purpose + " one real ScreenTouch down/up on the intended control");
        }

        private async Task Offer(View view)
        {
            var point = await Aim(Own, view);
            var selection = game.VerificationIslandSelection;
            var previous = (taps, empty, confirmed);
            await Touch(globe, point, "water");
            await Until(() => globe.VerificationIslandOffer == Own.Province, "water offers the one-pixel island");
            Require(taps == previous.taps + 1 && empty == previous.empty && confirmed == previous.confirmed,
                "one map tap and no automatic confirmation or empty-map dispatch");
            Require(selection == game.VerificationIslandSelection, "suggestion preserves the existing selection");
        }

        private async Task ButtonTap(string name)
        {
            var button = globe.FindChild(name, true, false) as Button ??
                throw new InvalidOperationException("ISLAND missing " + name);
            Require(button.IsVisibleInTree() && !button.Disabled && button.Size.Y >= 44f, name + " is a visible touch target");
            var before = taps;
            await Touch(button, button.Size * .5f, name);
            Require(taps == before && globe.VerificationIslandOffer == 0, name + " consumed without tapping the map underneath");
        }

        private async Task CheckCancellation()
        {
            await Offer(View.Flat);
            var state = game.VerificationIslandSelection;
            await ButtonTap("DismissIsland");
            Require(state == game.VerificationIslandSelection && confirmed == 0, "dismiss leaves selection untouched");
            VerifyUnchanged("cancel");
        }

        private async Task CheckCameraChange()
        {
            await Offer(View.Flat);
            var state = game.VerificationIslandSelection;
            game.VerificationContinuityView(true, Own.Latitude, Own.Longitude + 4f, 5.45f);
            await Until(() => globe.VerificationIslandOffer == 0, "camera change drops the stale offer", TimeSpan.FromMilliseconds(1200));
            Require(state == game.VerificationIslandSelection && confirmed == 0, "camera change cannot inspect stale land");
        }

        private async Task CheckFog()
        {
            var point = await Aim(Hidden, View.Flat);
            var before = empty;
            await Touch(globe, point, "hidden-water");
            await Until(() => empty == before + 1, "ordinary ocean handling under fog");
            Require(globe.VerificationIslandOffer == 0 && confirmed == 0, "no hidden-island disclosure");
        }

        private async Task CheckPanLock()
        {
            var point = await Aim(Own, View.Flat);
            var previous = (taps, empty, game.VerificationIslandSelection);
            globe.TouchAdapter.SetTapMode(TouchTapMode.Pan);
            try
            {
                await Touch(globe, point, "pan-locked");
                Require(globe.VerificationIslandOffer == 0 && previous == (taps, empty, game.VerificationIslandSelection),
                    "navigation lock ignores a tap on the same water");
            }
            finally { globe.TouchAdapter.SetTapMode(TouchTapMode.Select); }
        }

        private async Task CheckUnitAndBlock()
        {
            var army = world.Armies.First(a => a.NationId == world.Player.Id && a.Personnel > 0 &&
                ArmyInteraction.CanSelect(world, a));
            game.VerificationPickArmies(new[] { army });
            globe.TouchAdapter.SetTapMode(TouchTapMode.Select);
            var point = await Aim(Own, View.WithArmy);
            Require(game.VerificationIslandArmy(army), "real formation selected during war");
            Require(!game.VerificationOrderArmed && globe.TouchAdapter.ActiveMode == TouchTapMode.Select,
                "ordinary selection, not an armed point order");
            var before = (taps, empty);
            var blocked = globe.MapLayerDrawerInputBlocked;
            try
            {
                globe.MapLayerDrawerInputBlocked = true;
                await Touch(globe, point, "blocked-water");
                Require(game.VerificationIslandArmy(army) && globe.VerificationIslandOffer == 0 && (taps, empty) == before,
                    "blocked water preserves the army without a tap or suggestion");
            }
            finally { globe.MapLayerDrawerInputBlocked = blocked; }
            await Touch(globe, point, "selected-army-water");
            await Until(() => empty == before.empty + 1, "ordinary ocean deselection is preserved");
            Require(game.VerificationOrderSelectionEmpty && globe.VerificationIslandOffer == 0 && confirmed == 0,
                "no island or march while a unit owns the input");
            VerifyUnchanged("wartime selection");
        }

        private async Task CheckAccept(View view)
        {
            var suffix = view == View.Flat ? "flat" : "globe";
            await Offer(view);
            await probe.Capture("island-offer-" + suffix);
            int before = confirmed;
            await ButtonTap("InspectIsland");
            await Until(() => game.VerificationIslandOpened(Own), suffix + " opens the requested territory");
            Require(confirmed == before + 1 && acceptedId == Own.Province, "exactly one explicit confirmation");
            VerifyUnchanged(suffix);
            await probe.Capture("island-inspected-" + suffix);
            game.VerificationCloseContentionSelection();
            await probe.Wait(.25);
        }
    }

    private sealed class IslandTrace
    {
        private int down, up, mouse;
        internal bool Pair => down == 1 && up == 1;
        internal void Observe(InputEvent input)
        {
            if (input is InputEventScreenTouch { Pressed: true }) down++;
            if (input is InputEventScreenTouch { Pressed: false, Canceled: false }) up++;
            if (input is InputEventMouseButton) mouse++;
        }
        public override string ToString() => $"screen_down={down} screen_up={up} mouse_edges={mouse}";
    }
}

public partial class DealOrForceGame
{
    internal (int Nation, int State, int Province, bool Card) VerificationIslandSelection =>
        (_selectedNation?.Id ?? -1, _selectedState?.MapIndex ?? -1, _selectedProvinceId,
            IsNewShellActive ? _shell?.WorkPanel.IsVisible == true : MapSelectionShowing);

    internal bool VerificationIslandOpened(ExportVerification.IslandSite site) =>
        _selectedProvinceId == site.Province && _selectedState?.MapIndex == _campaign.ProvinceMap.ProvinceToState[site.Province] &&
        _selectedNation?.MapIndex == _campaign.ProvinceMap.ProvinceToNation[site.Province] && VerificationIslandSelection.Card;

    internal bool VerificationIslandArmy(Army unit) =>
        ReferenceEquals(_selectedArmy, unit) && _selectedArmies.Count == 1 && _selectedArmies[0] == unit;
}

public sealed partial class GlobePresentation
{
    internal int VerificationIslandOffer => _islandLayer?.IsVisibleInTree() == true
        ? _islandOffer?.Target.Hit.Province ?? -1 : _islandOffer.HasValue ? -1 : 0;

    internal bool VerificationIslandSettled(Nation viewer) =>
        IsMapPresentationReady && !LoadingInputBlocked && !_isActivelyPanning &&
        !(_flatMap ? FlatViewInMotion : GlobeViewInMotion) && FogOfWarActive && VerificationFogReady(viewer.Id);

    internal (bool Uploaded, bool Campaign) VerificationIslandVisibility(ExportVerification.IslandSite site)
    {
        var province = site.Province;
        if (!TryBeginActionRead(out var world, 500)) throw new InvalidOperationException("ISLAND fog read timed out.");
        try { return (_uploadedVisionBytes[province] != 0, CampaignIntel.CanSeeProvince(world, world.Player.Id, province)); }
        finally { world.ExitRead(); }
    }

    internal Vector2 VerificationIslandOcean(ExportVerification.IslandSite site)
    {
        var cell = site.Water;
        float lat = 90f - (cell / MapWidth + .5f) * 180f / MapHeight;
        float lon = (cell % MapWidth + .5f) * 360f / MapWidth - 180f;
        var point = _flatMap ? FlatPoint(lat, lon, 0f) : SurfacePoint(lat, lon, GlobeRadius);
        var pixel = _camera.UnprojectPosition(point);
        if (!TryLocate(pixel, out _, out _, out var located, out var under))
            throw new InvalidOperationException($"ISLAND camera ray missed {cell}.");
        if (located != cell || under != 0)
            throw new InvalidOperationException($"ISLAND expected water {cell}, ray gave cell {located} province {under}.");
        return pixel;
    }

    internal string VerificationIslandStatus =>
        $"offer={VerificationIslandOffer} mode={TouchAdapter?.ActiveMode} idle={CanInspectIslands()} " +
        $"pending={VerificationMapSelectionPending} fog={FogOfWarActive} pan={_isActivelyPanning}";
}
