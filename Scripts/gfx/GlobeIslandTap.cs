// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    internal Func<bool> IslandInspectionAllowed { get; set; }
    internal Action<GlobePick> InspectIsland { get; set; }

    private readonly record struct PrimaryOrigin(bool TouchInspection, PendingMapSelection? Queued = null);
    private readonly record struct PrimaryMiss(IslandOffer? Island);

    private PrimaryMiss CheckPrimaryMiss(PrimaryOrigin origin, Vector2 position) =>
        origin.TouchInspection && TryProposeIsland(position, out var island)
            ? new PrimaryMiss(island) : default;

    private void FinishPrimaryMiss(PrimaryMiss miss)
    {
        if (miss.Island is { } island) ShowIslandOffer(island);
        else EmptyMapClicked?.Invoke();
    }

    private const ulong IslandLifetimeMs = 4500;
    private readonly record struct IslandTarget(ProvinceTopology Map, int Player, int Owner,
        int Region, IslandRasterProbe.Hit Hit);

    private readonly record struct IslandView(bool Flat, bool Fog, Vector2I Viewport);
    private IslandView ActiveIslandView => new(_flatMap, FogOfWarActive, ViewportSize());

    private readonly record struct IslandOffer(
        Campaign World, IslandTarget Target, IslandView View, Vector2 Miss, Vector2 Pin,
        Transform3D Camera, Projection Projection, ulong Started);

    private IslandOffer? _islandOffer;

    // Called inside the same read fence as the original hit test. No UI mutation.
    private bool TryProposeIsland(Vector2 miss, out IslandOffer? proposal)
    {
        proposal = null;
        if (!CanInspectIslands() || _campaign?.Player is not { IsHuman: true } player) return false;
        if (_campaign.ProvinceMap is not { } map) return false;
        if (!FindIsland(map, miss, out var hit)) return false;
        if (!IslandVisible(map, hit.Province, player.Id) || !ProjectIsland(miss, hit, out var pin)) return false;
        if (CounterAtIsland(pin)) return false;
        var target = new IslandTarget(map, player.Id, map.ProvinceToNation[hit.Province],
            map.ProvinceToState[hit.Province], hit);
        proposal = new IslandOffer(_campaign, target, ActiveIslandView, miss, pin,
            _camera.GetCameraTransform(), _camera.GetCameraProjection(), Time.GetTicksMsec());
        return true;
    }

    private bool FindIsland(ProvinceTopology map, Vector2 miss, out IslandRasterProbe.Hit hit)
    {
        hit = default;
        if (!SameIslandRaster(map)) return false;
        if (!TryLocate(miss, out _, out _, out var ocean, out var under) || under != 0) return false;
        return new IslandRasterProbe(map).TryFind(ocean, out hit);
    }

    private bool SameIslandRaster(ProvinceTopology map) =>
        map.Width == MapWidth && map.Height == MapHeight &&
        ReferenceEquals(map.CellToProvince, _provinceTopology?.CellToProvince);

    private bool IslandVisible(ProvinceTopology map, int id, int viewer)
    {
        if (id <= 0 || id > map.ProvinceCount) return false;
        if (map.IsWater(id)) return false;
        if (!VisibleIslandOwner(id, map.ProvinceToNation[id])) return false;
        if (!FogOfWarActive) return true;
        return FogAlreadyShowsIsland(id, viewer) && CampaignIntel.CanSeeProvince(_campaign, viewer, id);
    }

    private bool VisibleIslandOwner(int id, int owner) =>
        owner > 0 && _nationByMapIndex.ContainsKey(owner) && PresentedProvinceOwner(id) == owner;

    private bool FogAlreadyShowsIsland(int id, int viewer) =>
        _hasUploadedVisionBytes && ReferenceEquals(_uploadedFogCampaign, _campaign) &&
        _uploadedVisionViewer == viewer && (uint)id < (uint)_uploadedVisionBytes.Length &&
        _uploadedVisionBytes[id] != 0;

    // Invert TryLocate on its actual pick surface, without marker relief offsets.
    private bool ProjectIsland(Vector2 miss, IslandRasterProbe.Hit hit, out Vector2 pin)
    {
        pin = default;
        var position = IslandCellCenter(hit);
        if (_camera.IsPositionBehind(position)) return false;
        pin = _camera.UnprojectPosition(position);
        if (!new Rect2(Vector2.Zero, Size).HasPoint(pin)) return false;
        return WithinIslandTap(miss, pin) && MatchesIslandRay(hit, pin);
    }

    private Vector3 IslandCellCenter(IslandRasterProbe.Hit hit)
    {
        var lat = 90f - (hit.Cell / MapWidth + .5f) * 180f / MapHeight;
        var lon = (hit.Cell % MapWidth + .5f) * 360f / MapWidth - 180f;
        return _flatMap ? FlatPoint(lat, lon, 0f) : SurfacePoint(lat, lon, GlobeRadius);
    }

    private bool MatchesIslandRay(IslandRasterProbe.Hit hit, Vector2 pin) =>
        TryLocate(pin, out _, out _, out var cell, out var id) && new IslandRasterProbe.Hit(id, cell) == hit;

    private bool WithinIslandTap(Vector2 miss, Vector2 pin)
    {
        float radius = Math.Clamp(24f / Ui.PixelScale(this), 16f, 32f);
        return pin.DistanceSquaredTo(miss) <= radius * radius;
    }

    private bool CounterAtIsland(Vector2 pixel) =>
        (_movementLayer is not null && _movementLayer.TryPickAt(pixel, out _)) ||
        TryPickBattle(pixel, out _) || TryPickArmyStack(pixel, out _, selectableOnly: false) ||
        TryPickFleet(pixel, out _) || TryPickSupport(pixel, out _);

    private bool ValidateIsland(IslandOffer offer)
    {
        if (CounterAtIsland(offer.Miss) || !TryProposeIsland(offer.Miss, out var next)) return false;
        return next?.Target == offer.Target;
    }

    private bool CommitIslandPick(Campaign world, IslandOffer offer, out GlobePick pick)
    {
        pick = default;
        if (!ReferenceEquals(world, offer.World) || !ValidateIsland(offer)) return false;
        if (!TryPick(offer.Pin, out pick, updateSelection: false) || pick.ProvinceId != offer.Target.Hit.Province)
            return false;
        return TryPick(offer.Pin, out pick);
    }

    private void AcceptIsland(IslandOffer offer)
    {
        if (!CurrentIslandOffer(offer) || !TryBeginActionRead(out var world, 0)) return;
        world.AccessGate.RequestPriorityRead();
        try
        {
            GlobePick pick;
            try { if (!CommitIslandPick(world, offer, out pick)) return; }
            finally { world.ExitRead(); }
            InspectIsland?.Invoke(pick with { PointerPosition = offer.Pin });
        }
        finally { world.AccessGate.ClearPriorityRead(); }
    }
}
