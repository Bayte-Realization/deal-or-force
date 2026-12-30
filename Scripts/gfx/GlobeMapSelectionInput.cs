using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private const ulong MapSelectionLifetimeMs = 1500;
    private const float CameraOriginToleranceSq = 1e-4f;
    private const float CameraBasisMinDot = 0.99995f;
    private const float CameraProjectionTolerance = 1e-4f;
    private PendingMapSelection? _pendingMapSelection;

    // A queued tap holds one priority read request on its campaign's gate, so the background
    // worker yields at the next stage boundary and stays off until the tap has been served.
    // Paired with _pendingMapSelection; released on cancel, replace, dispatch and _ExitTree.
    private bool _priorityReadHeld;
    private Campaign _priorityWorld;
    private int _priorityReadToken;

    private readonly record struct PendingMapSelection(
        Campaign World, int PlayerId, Rect2 ScreenArea, bool IsBox, bool IsFlat, bool CountryOnly,
        Transform3D CameraTransform, Projection CameraProjection, Vector2I Viewport, ulong QueuedAt,
        int Province, int ShownOwner, int ShownRevision, bool TouchInspection);

    internal Func<bool> HasMapPlacementTool { get; set; }
    internal Func<bool> IsMapCovered { get; set; }
    internal Func<bool> IsDesktopArmyPointOrderArmed { get; set; }
    internal event Action<GlobePick> DesktopArmyPointTargetPicked;

    internal void CancelArmyTargetPointer()
    {
        CancelPendingMapSelection();
        _gesture.Reset(); // A mouse-up after Escape cannot turn into a map selection.
        _boxSelecting = _boxRegions = _dragging = false;
        QueueRedraw();
    }

    internal void CancelPendingMapSelection()
    {
        DismissIslandOffer();
        _pendingMapSelection = null;
        ReleasePendingPriorityRead();
        HideSelectionFeedback();
    }

    internal bool CancelPendingMapInput(InputEvent input)
    {
        if (CancelIslandOfferInput(input)) return true;
        if (!_pendingMapSelection.HasValue)
        {
            if (_selectionNoticeUntil != 0) HideSelectionFeedback();
            return false;
        }
        if (input is InputEventKey)
        {
            CancelPendingMapSelection();
            return true; // Escape was used by the pending pick, not the pause menu.
        }

        // _Input runs before the viewport routes a press to its topmost control.
        // Release the read now but leave the cancel button in the GUI hit test for
        // this event. Removing it here would send its press through to the terrain.
        _pendingMapSelection = null;
        ReleasePendingPriorityRead();
        Callable.From(HideCancelledSelectionFeedback).CallDeferred();
        return false;
    }

    private void ReleasePendingPriorityRead()
    {
        if (!_priorityReadHeld) return;
        _priorityReadHeld = false;
        var world = _priorityWorld;
        _priorityWorld = null;
        world?.AccessGate.ClearPriorityRead();
    }

    private void DispatchPrimaryClick(Vector2 position, bool fromTouch = false)
    {
        CancelPendingMapSelection();
        if (IsDesktopArmyPointOrderArmed?.Invoke() == true)
        {
            // This path is reached by a genuine left-click release, not mouse drag.
            // Misses and blocked reads leave the order armed, never select the terrain.
            if (IsMapCovered?.Invoke() == true || CountrySelectionOnly || PlanEraseMode ||
                !TryBeginPriorityActionRead(out var orderWorld, 120)) return;
            GlobePick target = default;
            bool found;
            try { found = TryPick(position, out target, updateSelection: false) && target.ProvinceId > 0; }
            finally { orderWorld.ExitRead(); }
            if (found) DesktopArmyPointTargetPicked?.Invoke(target);
            return;
        }
        // Placement uses each click to issue an order. A selection can instead be
        // superseded by a newer gesture while the simulation is still stepping.
        var placing = SupportRebaseArmed || HasMapPlacementTool?.Invoke() == true;
        var inspect = fromTouch && !placing && CanInspectIslands();
        if (!TryDispatchPrimaryClick(position, placing ? 150 : 0, priority: placing,
                origin: new PrimaryOrigin(inspect)) && !placing)
            RememberMapSelection(new Rect2(position, Vector2.Zero), isBox: false, touchInspection: inspect);
    }

    private void DispatchBoxUnitSelection(Rect2 rect)
    {
        CancelPendingMapSelection();
        if (!TryDispatchBoxUnitSelection(rect)) RememberMapSelection(rect, isBox: true);
    }

    private bool MayRetryMapSelection() =>
        _mapApplied && IsInstanceValid(_camera) && !_freeCamera && !InterfaceHidden &&
        !PaintMode && !BorderPaintMode && !PlanEraseMode && !SupportRebaseArmed &&
        IsDesktopArmyPointOrderArmed?.Invoke() != true &&
        HasMapPlacementTool?.Invoke() != true && IsMapCovered?.Invoke() != true;

    private void RememberMapSelection(Rect2 rect, bool isBox, bool touchInspection = false)
    {
        if (_campaign is not { } world || !MayRetryMapSelection()) return;
        var province = -1;
        if (!isBox) TryLocate(rect.Position, out _, out _, out _, out province);
        _pendingMapSelection = new PendingMapSelection(world, world.Player?.Id ?? -1,
            rect, isBox, _flatMap, CountrySelectionOnly,
            _camera.GetCameraTransform(), _camera.GetCameraProjection(), ViewportSize(), Time.GetTicksMsec(),
            province, PresentedProvinceOwner(province), _controlRevision, touchInspection && province == 0);
        ShowSelectionFeedback(rect, isBox);
        if (_priorityReadHeld && ReferenceEquals(_priorityWorld, world)) return;
        ReleasePendingPriorityRead();
        world.AccessGate.RequestPriorityRead();
        _priorityReadHeld = true;
        _priorityWorld = world;
        _priorityReadToken++;
    }

    // The writer owns the live map when the click arrives. Read the same immutable
    // base and UI-thread patch as the political map, never the occupation stripes.
    private int PresentedProvinceOwner(int province)
    {
        if (province <= 0 || _paintedOwner is null || province >= _paintedOwner.Length) return -1;
        var offset = province * 4;
        if (_ownerIdPixels is null || offset + 2 >= _ownerIdPixels.Length || _ownerIdPixels[offset + 2] == 0)
            return _paintedOwner[province];
        var owner = _ownerIdPixels[offset] | _ownerIdPixels[offset + 1] << 8;
        return owner == UnownedPaletteIndex ? 0 : owner;
    }

    private static bool SelectionOwnerChanged(Campaign world, PendingMapSelection pending)
    {
        // A revision can change anywhere. Even within one revision a writer may
        // already have moved this border, so always check this province itself.
        if (pending.ShownOwner < 0) return false;
        var owners = world.ProvinceMap?.ProvinceToNation;
        return owners is null || pending.Province >= owners.Length || owners[pending.Province] != pending.ShownOwner;
    }

    /// <summary>
    /// Whether the camera moved enough that a queued screen coordinate no longer names the same
    /// ground. A glide of a hundredth of a unit keeps the tap; a real pan, turn or zoom drops it.
    /// </summary>
    private static bool CameraMovedMaterially(Transform3D now, Transform3D then, Projection nowProjection, Projection thenProjection)
    {
        if ((now.Origin - then.Origin).LengthSquared() > CameraOriginToleranceSq) return true;
        if (now.Basis.Column0.Normalized().Dot(then.Basis.Column0.Normalized()) < CameraBasisMinDot ||
            now.Basis.Column1.Normalized().Dot(then.Basis.Column1.Normalized()) < CameraBasisMinDot ||
            now.Basis.Column2.Normalized().Dot(then.Basis.Column2.Normalized()) < CameraBasisMinDot)
            return true;
        return ProjectionColumnMoved(nowProjection.X, thenProjection.X) ||
               ProjectionColumnMoved(nowProjection.Y, thenProjection.Y) ||
               ProjectionColumnMoved(nowProjection.Z, thenProjection.Z) ||
               ProjectionColumnMoved(nowProjection.W, thenProjection.W);
    }

    private static bool ProjectionColumnMoved(Vector4 a, Vector4 b) =>
        MathF.Abs(a.X - b.X) > CameraProjectionTolerance || MathF.Abs(a.Y - b.Y) > CameraProjectionTolerance ||
        MathF.Abs(a.Z - b.Z) > CameraProjectionTolerance || MathF.Abs(a.W - b.W) > CameraProjectionTolerance;

    private void RetryMapSelection(bool inputBlocked)
    {
        UpdateIslandOffer(inputBlocked);
        if (_pendingMapSelection is not { } pending)
        {
            if (_selectionNoticeUntil != 0 && (inputBlocked || Time.GetTicksMsec() >= _selectionNoticeUntil ||
                !MayRetryMapSelection())) HideSelectionFeedback();
            return;
        }
        var age = Time.GetTicksMsec() - pending.QueuedAt;
        if (inputBlocked ||
            !ReferenceEquals(_campaign, pending.World) || (_campaign.Player?.Id ?? -1) != pending.PlayerId ||
            !MayRetryMapSelection() || _flatMap != pending.IsFlat || CountrySelectionOnly != pending.CountryOnly ||
            ViewportSize() != pending.Viewport ||
            CameraMovedMaterially(_camera.GetCameraTransform(), pending.CameraTransform,
                _camera.GetCameraProjection(), pending.CameraProjection) ||
            (!pending.IsBox && pending.Province > 0 && (!TryLocate(pending.ScreenArea.Position, out _, out _, out _, out var now) ||
                now != pending.Province)))
        {
            CancelPendingMapSelection();
            return;
        }
        if (age >= MapSelectionLifetimeMs)
        {
            CancelPendingMapSelection();
            ShowSelectionNotice("map.pick.expired");
            return;
        }

        // The gate expires stale requests even while their owner is still alive. Renew
        // before polling, without a gap in priority or a wait on the render thread.
        // This scoped request also covers the panel callback if it replaces this tap.
        var gate = pending.World.AccessGate;
        gate.RequestPriorityRead();
        _pendingMapSelection = null;
        var token = _priorityReadToken;
        try
        {
            var dispatched = pending.IsBox
                ? TryDispatchBoxUnitSelection(pending.ScreenArea, timeoutMs: 0, priority: true)
                : TryDispatchPrimaryClick(pending.ScreenArea.Position, timeoutMs: 0, priority: true,
                    origin: new PrimaryOrigin(pending.TouchInspection, pending));
            if (!dispatched && _pendingMapSelection is null && _priorityReadHeld && token == _priorityReadToken)
            {
                _pendingMapSelection = pending;
                if (age >= 120) ShowSelectionWaitText();
            }
        }
        finally
        {
            gate.ClearPriorityRead();
            if (token == _priorityReadToken && _pendingMapSelection is null)
            {
                ReleasePendingPriorityRead();
                HideCancelledSelectionFeedback();
            }
        }
    }
}
