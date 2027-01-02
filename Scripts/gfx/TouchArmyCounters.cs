using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // At a strategic distance the 176×104 plate can project to just 30×17
    // physical pixels. Draw the primary information in the HUD's own pixels.
    // The existing 3D nodes still own the geography, fog and tactical grouping.
    private sealed class TouchArmyCard
    {
        public readonly List<ArmyStackMarker> Members = new(2);
        public ArmyStackMarker Host => Members[0];
        public Rect2 Room;
        public Vector2 Anchor;
        public bool Selected, Separate, Known;
        public Color Ink;
        public float Divisions, Organisation, Strength;
        public byte Flags, Stance;

        public void Add(ArmyStackMarker marker)
        {
            var count = marker.DisplayDivisions > 0f ? marker.DisplayDivisions :
                marker.IsLockFreeSynced ? marker.LockFreeDivisions : marker.ShownDivisions;
            count = MathF.Max(0, count);
            var condition = marker.IsLockFreeSynced
                ? (marker.LockFreeConditionKnown, marker.LockFreeOrgBin, marker.LockFreeStrBin,
                    marker.LockFreeConditionFlags, marker.LockFreeCounterStance)
                : marker.LiveCondition;
            if (Members.Count == 0)
            {
                Known = true;
                Divisions = Organisation = Strength = 0f;
                Flags = 0;
                Stance = condition.Item5;
                Ink = marker.TintsKnown ? marker.CountTintShown : marker.Count?.Modulate ?? Colors.White;
            }
            Members.Add(marker);
            Divisions += count;
            Known &= condition.Item1;
            Organisation += count * condition.Item2;
            Strength += count * condition.Item3;
            Flags |= condition.Item4;
        }
    }

    private bool _touchArmyProfile, _touchArmyOverview, _touchArmyDirty;
    private readonly HashSet<ArmyStackMarker> _touchArmySources = new();
    private readonly HashSet<ArmyStackMarker> _touchArmyTransports = new();
    private readonly List<TouchArmyCard> _touchCards = new();
    private readonly Stack<TouchArmyCard> _touchCardPool = new();
    private readonly Dictionary<Sprite3D, TouchArmyCard> _touchCardForPlate = new();
    private readonly Dictionary<Vector2I, int> _touchCardGrid = new();
    private Transform3D _touchArmyCamera;
    private Vector2 _touchArmyView, _touchCardSize, _touchCardStep;
    private Vector2I _touchArmyOutput;
    private int _touchArmyBadgeCount;
    private float _touchArmyZoom, _touchArmyScreenScale;
    private bool _touchArmyFlat;
    partial void ObserveTouchArmyLayout();
    partial void ObserveTouchArmyDraw(bool begin);

    // Visibility changes already include the shell, horizon and map density
    // decisions. Don't enumerate every army in the world again on each swipe.
    private void TrackTouchArmyPlate(ArmyStackMarker marker)
    {
        if (!_touchArmyProfile || ReferenceEquals(marker.TouchPlate, marker.Plate)) return;
        var plate = marker.TouchPlate = marker.Plate;
        void Change(bool visible)
        {
            if (!ReferenceEquals(marker.Plate, plate)) return;
            if (visible) _touchArmySources.Add(marker);
            else _touchArmySources.Remove(marker);
            SetTouchArmyLayers(marker, visible && _touchArmyOverview);
            _touchArmyDirty = true;
        }
        plate.VisibilityChanged += () => Change(plate.IsVisibleInTree());
        plate.TreeExiting += () => Change(false);
        Change(plate.IsVisibleInTree());
    }

    // Keep Visible meaningful to the existing merge and fog code. A zero
    // render layer removes the original meshes without changing those flags.
    private static void SetTouchArmyLayers(ArmyStackMarker marker, bool canvas)
    {
        if (marker.OnTouchCanvas == canvas) return;
        marker.OnTouchCanvas = canvas;
        if (canvas)
            marker.OriginalLayers = (marker.Plate.Layers, marker.Count.Layers,
                marker.Glow?.Layers ?? 1u, marker.ConditionBars?.Layers ?? marker.Plate.Layers);
        marker.Plate.Layers = canvas ? 0u : marker.OriginalLayers.Plate;
        if (IsInstanceValid(marker.Count)) marker.Count.Layers = canvas ? 0u : marker.OriginalLayers.Count;
        if (IsInstanceValid(marker.Glow)) marker.Glow.Layers = canvas ? 0u : marker.OriginalLayers.Glow;
        if (IsInstanceValid(marker.ConditionBars)) marker.ConditionBars.Layers = canvas ? 0u : marker.OriginalLayers.Bars;
    }

    private void ClearTouchArmyCards()
    {
        foreach (var card in _touchCards)
        {
            card.Members.Clear();
            _touchCardPool.Push(card);
        }
        _touchCards.Clear();
        _touchCardGrid.Clear();
        _touchCardForPlate.Clear();
        _touchArmyTransports.Clear();
    }

    private void LeaveTouchArmyOverview()
    {
        if (!_touchArmyOverview) return;
        _touchArmyOverview = false;
        _touchArmyDirty = true;
        foreach (var marker in _touchArmySources) SetTouchArmyLayers(marker, false);
        ClearTouchArmyCards();
        QueueRedraw();
    }

    private float TouchArmyWidthAtCentre(Transform3D camera)
    {
        if (_flatMap)
            return Math.Clamp(Ui.Metric("map.flat_counter_width", 64f), 40f, 96f) *
                   _flatCounterRatio;
        var centre = camera.Origin.Normalized() * GlobeRadius;
        var worldWidth = SurfaceCounterWidthAt(centre, unscaled: true);
        var depth = MathF.Max(.001f, (camera.Origin - centre).Dot(camera.Basis.Z));
        return worldWidth / (depth * _surfaceUnitsPerPixelScale);
    }

    private void PositionTouchArmyCounters()
    {
        if (!_touchArmyProfile || !_mapApplied || !MilitaryMarkersEnabled ||
            !IsInstanceValid(_camera) || !IsInstanceValid(_armyRoot) || !_armyRoot.IsVisibleInTree())
        {
            LeaveTouchArmyOverview();
            return;
        }
        var camera = _camera.GlobalTransform;
        var view = Size;
        var zoom = _flatMap ? _flatZoom : ViewDistance;
        if (!_touchArmyDirty && _touchArmyCamera == camera && _touchArmyFlat == _flatMap &&
            _touchArmyZoom == zoom && _touchArmyView == view && _touchArmyOutput == _mapOutputSize &&
            _touchArmyBadgeCount == _seaBadges.Count) return;
        _touchArmyDirty = false;
        _touchArmyCamera = camera;
        _touchArmyView = view;
        _touchArmyOutput = _mapOutputSize;
        _touchArmyBadgeCount = _seaBadges.Count;
        _touchArmyFlat = _flatMap;
        _touchArmyZoom = zoom;
        var scale = _touchArmyScreenScale = MathF.Max(.25f, MathF.Abs(GetViewport().GetScreenTransform().Scale.Y));
        var physical = TouchArmyWidthAtCentre(camera) * scale;
        // The dead band keeps a pinch at the detail boundary from alternating
        // between a full tactical plate and a single-line readout.
        if (physical >= (_touchArmyOverview ? 56f : 50f) && !(_flatMap && _flatStrategicCounters))
        {
            LeaveTouchArmyOverview();
            return;
        }
        var entering = !_touchArmyOverview;
        _touchArmyOverview = true;
        var minimum = Math.Clamp(view.Y * scale / 25f, 36f, 44f);
        var width = MathF.Max(minimum, MathF.Max(minimum, physical) * _counterSizes.Army) / scale;
        _touchCardSize = new Vector2(width, width * .58f);
        _touchCardStep = _touchCardSize + Vector2.One * (3f / scale);
        var bounds = new Rect2(Vector2.Zero, view);
        var root = _armyRoot.GlobalTransform;
        var viewNormal = camera.Origin.Normalized();
        var horizon = _flatMap ? 0f : CityHorizon();
        var oldCount = _touchCards.Count;
        ClearTouchArmyCards();
        foreach (var badge in _seaBadges)
            if (badge.FleetId < 0 && _armyStacks.TryGetValue(badge.ArmyKey, out var transport))
                _touchArmyTransports.Add(transport);
        foreach (var marker in _touchArmySources)
        {
            if (entering) SetTouchArmyLayers(marker, true);
            var world = root * marker.DisplayPosition;
            // A gliding stack may have just crossed the horizon since the
            // visibility tick. The screen-space draw has no depth buffer.
            if (!_flatMap && world.Normalized().Dot(viewNormal) <= horizon) continue;
            if (_camera.IsPositionBehind(world)) continue;
            var at = _camera.UnprojectPosition(world);
            if (!at.IsFinite() || !bounds.HasPoint(at)) continue;
            PlaceTouchArmyCard(marker, at);
        }
        ObserveTouchArmyLayout();
        if (entering || oldCount > 0 || _touchCards.Count > 0) QueueRedraw();
    }

    private Vector2I TouchArmyCell(Vector2 point) => new(
        Mathf.FloorToInt(point.X / _touchCardStep.X),
        Mathf.FloorToInt(point.Y / _touchCardStep.Y));

    private int TouchArmyOverlap(Vector2 at)
    {
        var cell = TouchArmyCell(at);
        for (var y = cell.Y - 1; y <= cell.Y + 1; y++)
        for (var x = cell.X - 1; x <= cell.X + 1; x++)
        {
            if (!_touchCardGrid.TryGetValue(new Vector2I(x, y), out var index)) continue;
            var delta = (_touchCards[index].Room.GetCenter() - at).Abs();
            if (delta.X < _touchCardStep.X && delta.Y < _touchCardStep.Y) return index;
        }
        return -1;
    }

    private void PlaceTouchArmyCard(ArmyStackMarker marker, Vector2 at)
    {
        bool selected = marker.Glow is { Visible: true };
        bool fighting = marker.IsLockFreeSynced ? marker.LockFreeAnyInBattle :
            (marker.LiveCondition.Flags & ArmyFlagInBattle) != 0;
        bool separate = selected || marker.CachedIsMoving || fighting || _touchArmyTransports.Contains(marker);
        var centre = at;
        var conflict = TouchArmyOverlap(at);
        if (conflict >= 0)
        {
            var neighbour = _touchCards[conflict];
            if (!separate && !neighbour.Separate && marker.NationId == neighbour.Host.NationId)
            {
                neighbour.Add(marker);
                _touchCardForPlate[marker.Plate] = neighbour;
                return;
            }
            // Never fold an opponent, a selection, a convoy or a live action
            // into a friendly count. Use the closest free slot around the clash.
            var basePoint = neighbour.Room.GetCenter();
            var best = float.PositiveInfinity;
            for (int ring = 1; ring <= 3 && !float.IsFinite(best); ring++)
            for (int y = -ring; y <= ring; y++)
            for (int x = -ring; x <= ring; x++)
            {
                if (Math.Max(Math.Abs(x), Math.Abs(y)) != ring) continue;
                var test = basePoint + new Vector2(x, y) * (_touchCardStep + Vector2.One / _touchArmyScreenScale);
                var distance = (test - at).LengthSquared();
                if (distance >= best || test.X < 0 || test.Y < 0 ||
                    test.X >= _touchArmyView.X || test.Y >= _touchArmyView.Y || TouchArmyOverlap(test) >= 0) continue;
                best = distance;
                centre = test;
            }
        }
        var card = _touchCardPool.Count > 0 ? _touchCardPool.Pop() : new TouchArmyCard();
        card.Room = new Rect2(centre - _touchCardSize * .5f, _touchCardSize);
        card.Anchor = at;
        card.Separate = separate;
        card.Selected = selected;
        card.Add(marker);
        _touchCardGrid[TouchArmyCell(centre)] = _touchCards.Count;
        _touchCardForPlate[marker.Plate] = card;
        _touchCards.Add(card);
    }

    private Vector2 ArmyScreenCentre(ArmyStackMarker marker) =>
        _touchArmyOverview && _touchCardForPlate.TryGetValue(marker.Plate, out var card)
            ? card.Room.GetCenter() : _camera.UnprojectPosition(marker.Node.GlobalPosition);

    private readonly HashSet<int> _touchPickIds = new();

    private void CollectVisibleTouchArmyIds(TouchArmyCard picked, bool selectableOnly)
    {
        _touchPickIds.Clear();
        foreach (var marker in picked.Members)
        {
            if (!VisibleCounterPlate(marker.Plate)) continue;
            // The card still consumes the tap if the covered units moved since the last frame.
            AddDisplayedArmyIds(marker);
            if (selectableOnly && TryCoveredPlayerStack(marker, out var own))
                AddCoveredTouchArmyIds(own, marker.EffectiveProvinceId);
        }
    }

    private void AddCoveredTouchArmyIds(ArmyStackMarker covered, int province)
    {
        foreach (var army in CounterArmies(covered, true))
            if (StillInCounter(army, province)) _touchPickIds.Add(army.Id);
    }

    private void AddDisplayedArmyIds(ArmyStackMarker marker)
    {
        if (marker.IsLockFreeSynced && marker.LockFreeArmyIds.Count > 0)
        {
            _touchPickIds.UnionWith(marker.LockFreeDisplayArmyIds.Count > 0
                ? marker.LockFreeDisplayArmyIds : marker.LockFreeArmyIds);
            return;
        }
        foreach (var army in marker.DisplayStack.Count > 0 ? marker.DisplayStack : marker.Stack)
            _touchPickIds.Add(army.Id);
    }

    private IReadOnlyList<Simulation.Army> ResolveTouchSelection(Simulation.Campaign campaign, bool selectableOnly)
    {
        _pickedArmyScratch.Clear();
        foreach (var army in campaign.Armies)
        {
            if (!_touchPickIds.Contains(army.Id)) continue;
            if (!selectableOnly || Simulation.ArmyInteraction.CanSelect(campaign, army)) _pickedArmyScratch.Add(army);
        }
        return _pickedArmyScratch.ToArray();
    }

    private static bool TouchArmyDrawn(TouchArmyCard card) =>
        card.Host.OnTouchCanvas && IsInstanceValid(card.Host.FullPlateTexture);

    private TouchArmyCard TouchArmyAt(Vector2 pixel)
    {
        // In a packed view the last card drawn owns the overlapping pixels.
        for (var index = _touchCards.Count - 1; index >= 0; index--)
        {
            var card = _touchCards[index];
            if (card.Room.HasPoint(pixel) && TouchArmyDrawn(card)) return card;
        }
        return null;
    }

    private bool TryPickTouchArmyCard(Vector2 pixel, out IReadOnlyList<Simulation.Army> armies, bool selectableOnly)
    {
        armies = null;
        if (_campaign is null || _touchCards.Count == 0) return false;
        var picked = TouchArmyAt(pixel);
        if (picked is null) return false;
        var campaign = _campaign;
        var locked = campaign.AccessGate.IsHeldByCurrentThread;
        if (!locked && !TryBeginPriorityActionRead(out campaign, 45)) return false;
        try
        {
            CollectVisibleTouchArmyIds(picked, selectableOnly);
            if (_touchPickIds.Count == 0) return false;
            armies = ResolveTouchSelection(campaign, selectableOnly);
            return true;
        }
        finally { if (!locked) campaign.ExitRead(); }
    }

    private void DrawTouchArmyCounters()
    {
        if (!_touchArmyOverview || _touchCards.Count == 0 || !MilitaryMarkersEnabled) return;
        var font = PresentationFonts.For("map.counters");
        if (font is null) return;
        ObserveTouchArmyDraw(true);
        var pixel = 1f / _touchArmyScreenScale;
        var ink = Ui.Colour("military.ready");
        var rim = Ui.Colour("map.counter_rim");
        var selected = Ui.Colour("globe.selection");
        var danger = Ui.Colour("state.negative");
        var warning = Ui.Colour("state.warning");
        var organisation = Ui.Colour("combat.organisation");
        var equipment = Ui.Colour("combat.equipment");
        var ally = Ui.Colour("state.info");
        var dark = new Color(.035f, .05f, .069f);
        foreach (var card in _touchCards)
        {
            if (card.Room.HasPoint(card.Anchor)) continue;
            DrawLine(card.Anchor, card.Room.GetCenter(), dark, 3 * pixel);
            DrawLine(card.Anchor, card.Room.GetCenter(), rim, pixel);
        }
        foreach (var card in _touchCards)
        {
            if (!TouchArmyDrawn(card)) continue;
            var plate = card.Host.FullPlateTexture;
            var r = card.Room;
            var x = r.Position.X;
            var y = r.Position.Y;
            var w = r.Size.X;
            var h = r.Size.Y;
            var border = card.Selected ? selected : !card.Known ? rim :
                (card.Flags & ArmyFlagInBattle) != 0 || card.Stance == StanceEnemy ? danger :
                card.Stance == StanceAlly ? ally : rim;
            DrawRect(r.Grow(pixel), dark);
            DrawRect(r, border);
            DrawRect(r.Grow(-(card.Selected ? 2 : 1) * pixel), dark);
            // Both crops come straight from the active painted plate, including
            // custom flags and unit art. No image readback or extra texture cache.
            DrawTextureRectRegion(plate, new Rect2(x + w * .045f, y + h * .08f, w * .31f, h * .70f),
                new Rect2(9, 6, 49, 69));
            DrawTextureRectRegion(plate, new Rect2(x + w * .39f, y + pixel, w * .56f, h * .07f),
                new Rect2(62, 9, 20, 8));
            var colour = !card.Known ? ink : (card.Flags & ArmyFlagEncircled) != 0 ? danger.Lightened(.25f) :
                (card.Flags & ArmyFlagLowSupply) != 0 ? warning : card.Ink.A > 0 ? card.Ink.Lightened(.12f) : ink;
            var count = MarkerTextCache.ArmyCount(Mathf.CeilToInt(card.Divisions), 0, true);
            var fontSize = Math.Max(6, CounterFontSize(Mathf.RoundToInt(h * .70f)));
            var textWidth = w * .56f;
            var measured = font.GetStringSize(count, HorizontalAlignment.Left, -1, fontSize).X;
            if (measured > textWidth) fontSize = Math.Max(5, Mathf.FloorToInt(fontSize * textWidth / measured));
            var baseline = y + h * .46f + (font.GetAscent(fontSize) - font.GetDescent(fontSize)) * .5f;
            var start = (new Vector2(x + w * .39f, baseline) * _touchArmyScreenScale).Round() * pixel;
            DrawString(font, start, count, HorizontalAlignment.Center, textWidth, fontSize, colour);
            if (!card.Known || card.Divisions <= 0f) continue;
            if ((card.Flags & (ArmyFlagMoving | ArmyFlagEntrenched)) != 0)
                DrawRect(new Rect2(x + w * .78f, y + pixel, w * .17f, h * .07f),
                    (card.Flags & ArmyFlagMoving) != 0 ? organisation : ally);
            var org = Math.Clamp(card.Organisation / (card.Divisions * 10f), 0f, 1f);
            var strength = Math.Clamp(card.Strength / (card.Divisions * 10f), 0f, 1f);
            var barWidth = w * .90f;
            var thickness = MathF.Max(pixel, h * .055f);
            DrawRect(new Rect2(x + w * .05f, y + h * .80f, barWidth * org, thickness),
                org <= .2f ? danger : org <= .5f ? warning : organisation);
            DrawRect(new Rect2(x + w * .05f, y + h * .88f, barWidth * strength, thickness),
                strength <= .3f ? danger : equipment);
        }
        ObserveTouchArmyDraw(false);
    }
}
