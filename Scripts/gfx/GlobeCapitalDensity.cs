// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private struct SeatMark : IComparable<SeatMark>
    {
        public Sprite3D Star;
        public MeshInstance3D Halo;
        public int Nation, MapIndex, Rank;
        public bool Dot;

        public readonly int CompareTo(SeatMark other) => (Rank, Nation).CompareTo((other.Rank, other.Nation));

        public readonly bool Visible(HashSet<Node3D> visible) =>
            visible.Contains(Star) && IsInstanceValid(Star);
    }

    private readonly record struct SeatFocus(int Player, int Subject, int Highlight)
    {
        internal bool Pinned(in SeatMark mark) =>
            mark.Nation == Subject || mark.MapIndex > 0 && (mark.MapIndex == Player || mark.MapIndex == Highlight);
    }

    private readonly List<SeatMark> _orderedSeats = new();
    private readonly CapitalSpacing _seatGrid = new();
    private Texture2D _seatDot;
    private SeatFocus _lastSeatFocus;
    private int _seatPlayer;
    private (Transform3D Camera, Transform3D Root, Projection Lens, Vector2I Size, bool Flat, int Revision) _seatView;

    // Run only under BuildCapitalMarkers' read fence. Use the same public city
    // order as the name layer. A shared location must not change who owns a pin.
    private void RankCapitalMarks(Campaign campaign)
    {
        _seatPlayer = campaign.Player?.MapIndex ?? -1;
        _orderedSeats.Clear();
        foreach (var nation in campaign.Nations)
        {
            if (!_capitalsShown.TryGetValue(nation.Id, out var item)) continue;
            var seat = CapitalCore.SeatCity(campaign, nation);
            int rank = CityCatalog.IndexOf(seat?.Id);
            _orderedSeats.Add(new SeatMark
            {
                Star = item.Node, Halo = item.Node.GetNodeOrNull<MeshInstance3D>("CapitalHalo"),
                Nation = nation.Id, MapIndex = nation.MapIndex, Rank = rank < 0 ? int.MaxValue : rank,
                Dot = _seatDot is not null && ReferenceEquals(item.Node.Texture, _seatDot)
            });
        }
        _orderedSeats.Sort();
    }

    private SeatFocus CurrentSeatFocus(CampaignRenderSnapshot snap) =>
        new(snap is { Version: > 0 } ? snap.PlayerMapIndex : _seatPlayer, _mapModeSubjectId, _highlightedNation);

    // A selection may change on a stationary, paused globe.
    private void SyncSeatFocus(CampaignRenderSnapshot snap)
    {
        if (_lastSeatFocus == CurrentSeatFocus(snap) || _seatView.Revision != _capitalRTreeVersion) return;
        if (IsInstanceValid(_capitalRoot) && _capitalRoot.Visible)
            LayoutCapitalMarks(ViewportSize(), _capitalRoot.GlobalTransform);
    }

    private void LayoutCapitalMarks(Vector2I size, Transform3D root)
    {
        var focus = CurrentSeatFocus(CurrentRenderSnapshot());
        var pose = (_camera.GetCameraTransform(), root, _camera.GetCameraProjection(), size, _flatMap, _capitalRTreeVersion);
        if (_seatView == pose && _lastSeatFocus == focus) return;
        _seatView = pose;
        _lastSeatFocus = focus;
        float range = _flatMap ? _flatZoom : _distance - GlobeRadius;
        _seatGrid.Reset(range, IsMobileMap);
        PlaceCapitalMarks(pinned: true);
        PlaceCapitalMarks(pinned: false);
    }

    private void PlaceCapitalMarks(bool pinned)
    {
        foreach (ref var mark in CollectionsMarshal.AsSpan(_orderedSeats))
        {
            if (_lastSeatFocus.Pinned(mark) != pinned || !mark.Visible(_capitalPrevVisible)) continue;
            // Actual tangent / relief position, including the nearest flat date-line copy.
            ShowSeatMark(ref mark, _seatGrid.Enabled && SmallerSeat(mark.Star, pinned));
        }
    }

    private bool SmallerSeat(Sprite3D star, bool pinned)
    {
        var point = _camera.UnprojectPosition(star.GlobalPosition);
        var bounds = new Rect2(Vector2.Zero, _seatView.Size);
        return bounds.Grow(8f).HasPoint(point) && !_seatGrid.Accept(new System.Numerics.Vector2(point.X, point.Y), pinned);
    }

    private void ShowSeatMark(ref SeatMark mark, bool dot)
    {
        if (mark.Dot == dot) return;
        mark.Dot = dot;
        mark.Star.Texture = dot ? (_seatDot ??= CreateSeatDot()) : _capitalTexture;
        if (IsInstanceValid(mark.Halo)) mark.Halo.Visible = !dot;
    }

    // One small ink-edged dot. Preserve the exact Sprite3D rectangle used by the
    // support layout, including the dimensions of a mod's replacement texture.
    private ImageTexture CreateSeatDot()
    {
        using var image = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
        PaintSeatDot(image);
        image.GenerateMipmaps();
        var texture = ImageTexture.CreateFromImage(image);
        texture.SetSizeOverride(new Vector2I(_capitalTexture.GetWidth(), _capitalTexture.GetHeight()));
        return texture;
    }

    private static void PaintSeatDot(Image image)
    {
        var gold = new Color(.99f, .85f, .42f);
        var ink = new Color(.09f, .07f, .04f);
        for (int y = 9; y <= 22; y++)
        for (int x = 9; x <= 22; x++)
        {
            float radius2 = new Vector2(x - 15.5f, y - 15.5f).LengthSquared();
            if (radius2 <= 49f) image.SetPixel(x, y, radius2 <= 25f ? gold : ink);
        }
    }
}
