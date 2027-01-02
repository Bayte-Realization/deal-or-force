using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // DOF_VERIFY_MIXED_SELECTION=1 with --verify-army-activity-only, in an isolated campaign.
    private async Task VerifyMixedSelection(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Mixed selection needs isolated documents.");
        await ConfigureVerificationWindow();
        game.VerificationPause();
        var world = game.VerificationWorld;
        var foreign = world.NationByTag("DEU");
        var province = world.Armies.First(a => a.NationId == foreign.Id && a.ProvinceId > 0 &&
            world.ProvinceMap.LandNeighbors[a.ProvinceId].Any()).ProvinceId;
        var flag = new Army { Id = 93100, NationId = foreign.Id, Name = "Visible flag",
            Divisions = 6, Personnel = 60000, MaxPersonnel = 60000 };
        var player = world.NationByTag("POL");
        var own = new[] { 1, 2 }.Select(i => new Army { Id = flag.Id + i, Name = $"Own {i}",
            NationId = player.Id, Divisions = 1, Personnel = 10000 }).ToArray();
        PlaceMixedFixture(world, flag, own, province);
        await OpenMixedSelectionMap(game);
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        foreach (var count in new[] { 0, 1, 2 })
        {
            game.VerificationClearOrderUnits();
            if (count > 0) JoinMixedStack(world, own[count - 1], province);
            await CheckMixedSelection(game, flag, own.Take(count).ToArray(), touch);
        }
        game.VerificationClearOrderUnits();
        game.VerificationOrderObserver(true);
        Check(game.VerificationGlobe.VerifyMixedCounter(flag, Array.Empty<Army>(), touch, snapshot: false),
            "observer still inspects the visible country without selecting covered troops");
    }

    private async Task OpenMixedSelectionMap(DealOrForceGame game)
    {
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("map_divisions", "all");
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.4);
    }

    private static void JoinMixedStack(Campaign world, Army army, int province)
    {
        world.AccessGate.EnterWrite();
        try { MoveFixtureDivision(world, army, province); }
        finally { world.AccessGate.ExitWrite(); }
    }

    private static void PlaceMixedFixture(Campaign world, Army flag, Army[] own, int province)
    {
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(own[0].NationId);
            world.Armies.Clear();
            world.Armies.Add(flag);
            world.Armies.AddRange(own);
            MoveFixtureDivision(world, flag, province);
            var nearby = world.ProvinceMap.LandNeighbors[province].First();
            foreach (var unit in own) MoveFixtureDivision(world, unit, nearby);
        }
        finally { world.AccessGate.ExitWrite(); }
    }

    private static void MoveFixtureDivision(Campaign world, Army army, int province)
    {
        army.ProvinceId = province;
        army.StateMapIndex = world.ProvinceMap.ProvinceToState[province];
        (army.Latitude, army.Longitude) = world.ProvinceMap.CenterOf(province);
        CampaignIntel.Invalidate(world);
    }

    private async Task CheckMixedSelection(DealOrForceGame game, Army flag, Army[] expected, bool touch)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        var label = $"mixed stack touch={touch} own={expected.Length}";
        var globe = game.VerificationGlobe;
        Check(globe.VerifyMixedCounter(flag, expected, touch, snapshot: false), label + " live and foreign inspection");
        Check(globe.VerifyMixedCounter(flag, expected, touch, snapshot: true), label + " snapshot and primary click");
        await Wait(.25);
        Check(expected.Length == 0 ? game.VerificationOrderSelectionEmpty :
            game.VerificationOrderSelection(expected) && game.VerificationArmyOrdersVisible &&
            globe.VerificationArmyIdsMatch(expected.Select(a => a.Id)), label + " selection and order recipients");
        if (expected.Length > 1)
        {
            Check(game.VerificationRosterScroll.IsVisibleInTree() && expected.All(a =>
                game.VerificationRosterButton(a.Id)?.IsVisibleInTree() == true), label + " both roster rows visible");
            await Capture("mixed-army-selection");
        }
        Check(world.IsPaused && world.Commands.Count == 0 && CampaignFingerprint.Of(world) == before,
            label + " no orders or simulation changes");
    }
}

public sealed partial class GlobePresentation
{
    internal bool VerifyMixedCounter(Army flag, Army[] expected, bool touch, bool snapshot)
    {
        PrepareMixedCounter(flag, touch, snapshot);
        if (!_armyStacks.TryGetValue(ArmyPresentationBucket(_campaign, flag), out var marker)) return false;
        var pixel = ArmyScreenCentre(marker);
        var inspected = InspectsForeignFlag(pixel, flag);
        var selected = TryPickArmyStack(pixel, out var units) && units.SequenceEqual(expected);
        GD.Print($"MIXED_PICK touch={_touchArmyOverview} snapshot={marker.IsLockFreeSynced} " +
            $"pixel={pixel} visible={marker.Node.IsVisibleInTree()} inspect={inspected} covered={_coveredCounters.Count} " +
            $"expected={expected.Length} picked={units?.Count}");
        if (marker.IsLockFreeSynced != snapshot || _touchArmyOverview != touch) return false;
        if (!inspected || !selected) return false;
        if (snapshot) DispatchPrimaryClick(pixel, fromTouch: touch);
        return true;
    }

    private bool InspectsForeignFlag(Vector2 pixel, Army flag) =>
        TryPickArmyStack(pixel, out var seen, selectableOnly: false) && seen.Count == 1 && seen[0] == flag;

    private void PrepareMixedCounter(Army flag, bool touch, bool snapshot)
    {
        MilitaryMarkersEnabled = true;
        FogOfWarActive = false;
        VerificationContinuityView(false, flag.Latitude, flag.Longitude, touch ? 9.4f : 5.8f);
        if (snapshot)
        {
            var visual = new WorldVisualState();
            visual.CaptureFrom(_campaign, CampaignRenderSnapshot.Capture(_campaign, CampaignRenderSnapshot.Empty,
                CountryRankings.Weights.Default, 1));
            SyncArmyMarkersLockFree(_campaign.ProvinceMap, visual, false, CurrentSelectedArmyHash());
        }
        else ReconcileArmyMarkers(_campaign);
        SnapArmyMarkerPositions();
        UpdateCounterScale(force: true);
        RefreshArmyMarkerVisibility();
        PositionTouchArmyCounters();
    }
}
