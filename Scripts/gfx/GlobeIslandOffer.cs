// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private Control _islandLayer;
    private Button _islandInspect;
    private Button _islandDismiss;
    private int _islandFinger = -1;
    private Vector2 _islandDown;
    private ulong _islandDownAt;
    private TouchGestureConfig _islandGesture;
    private Button _islandPressed;

    private bool CanInspectIslands() =>
        _touchAdapter is { ActiveMode: TouchTapMode.Select, IsTouchActive: false } &&
        InspectIsland is not null && IslandInspectionAllowed?.Invoke() == true &&
        MayRetryMapSelection() && IslandMapIdle() && IslandUnitsIdle();

    private bool IslandMapIdle() =>
        EditorDraft is null && !CountrySelectionOnly && !IslandInputBlocked() &&
        !_boxSelecting && !_isActivelyPanning && !(_flatMap ? FlatViewInMotion : GlobeViewInMotion);

    private bool IslandInputBlocked() =>
        LoadingInputBlocked || MediaLibraryInputBlocked || MapLayerDrawerInputBlocked || _externalViewportPaused;

    private bool IslandUnitsIdle() =>
        !SupportCommandMode && _selectedSupportIds.Count == 0 &&
        _selectedArmyIds.Count == 0 && _selectedFleetId < 0 && _selectedFleetIds.Count == 0;

    private bool CurrentIslandOffer(IslandOffer offer) =>
        ReferenceEquals(_campaign, offer.World) && CanInspectIslands() &&
        ActiveIslandView == offer.View &&
        Time.GetTicksMsec() - offer.Started < IslandLifetimeMs &&
        !CameraMovedMaterially(_camera.GetCameraTransform(), offer.Camera,
            _camera.GetCameraProjection(), offer.Projection);

    private void UpdateIslandOffer(bool blocked)
    {
        if (_islandOffer is not { } offer) return;
        if (blocked || !ValidIslandFrame(offer)) DismissIslandOffer();
    }

    private bool ValidIslandFrame(IslandOffer offer) => CurrentIslandOffer(offer) && OfferStillShown(offer);

    private bool OfferStillShown(IslandOffer offer) =>
        PresentedProvinceOwner(offer.Target.Hit.Province) == offer.Target.Owner &&
        (!offer.View.Fog || FogAlreadyShowsIsland(offer.Target.Hit.Province, offer.Target.Player));

    private void EnsureIslandButtons()
    {
        if (IsInstanceValid(_islandLayer)) return;
        _islandLayer = new Control
        {
            Name = "IslandSuggestion", MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        AddChild(_islandLayer);
        _islandLayer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _islandLayer.Draw += MarkIsland;
        _islandInspect = IslandButton("InspectIsland");
        _islandDismiss = IslandButton("DismissIsland");
        _islandDismiss.Text = "×";
    }

    private Button IslandButton(string name)
    {
        var button = new Button
        {
            Name = name, MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.None,
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        foreach (var state in new[] { "normal", "hover", "pressed" })
            button.AddThemeStyleboxOverride(state, Ui.ChromeBox("shell.plate_top", .98f,
                "shell.brass_hi", .95f, 6, state == "pressed" ? 2 : 1, 8, 4));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        // Accept only a real second touch. A synthetic mouse release cannot accept.
        button.GuiInput += input => IslandButtonInput(button, input);
        _islandLayer.AddChild(button);
        return button;
    }

    private void MarkIsland()
    {
        if (_islandOffer is not { } current) return;
        _islandLayer.DrawArc(current.Pin, 11f, 0f, Mathf.Tau, 32, Ui.Colour("shell.plate_top"), 5f, true);
        _islandLayer.DrawArc(current.Pin, 11f, 0f, Mathf.Tau, 32, Ui.Colour("shell.brass_hi"), 2f, true);
    }

    private void ShowIslandOffer(IslandOffer offer)
    {
        if (!CurrentIslandOffer(offer)) return;
        if (Size.X < 260 || Size.Y < 180) return;
        EnsureIslandButtons();
        _islandOffer = offer;
        _islandInspect.Text = Loc.Get("map.island.inspect");
        _islandDismiss.TooltipText = Loc.Get("map.island.cancel");
        var font = Math.Clamp(Ui.Text(16), 14, 22);
        _islandInspect.AddThemeFontSizeOverride("font_size", font);
        _islandDismiss.AddThemeFontSizeOverride("font_size", font + 4);
        var height = Math.Clamp(48f / Ui.PixelScale(this), 46f, 70f);
        var width = Math.Min(Size.X - 12f, height + 6f + Math.Max(190f, font * 11f));
        var top = offer.Pin.Y - height - 34f;
        if (top < 8f) top = offer.Pin.Y + 34f;
        var pos = FitSelectionBadge(new Vector2(offer.Pin.X - width / 2f, top), new Vector2(width, height));
        _islandInspect.Position = pos;
        _islandInspect.Size = new Vector2(width - height - 6f, height);
        _islandDismiss.Position = pos + new Vector2(width - height, 0f);
        _islandDismiss.Size = Vector2.One * height;
        _islandLayer.Show();
        _islandLayer.QueueRedraw();
    }

    private void DismissIslandOffer()
    {
        _islandOffer = null;
        _islandFinger = -1;
        _islandPressed = null;
        if (IsInstanceValid(_islandLayer)) _islandLayer.Hide();
    }

    // The global handler sees presses before the GUI. Leave a real button press
    // in the hit test, otherwise the new map gesture proceeds as usual.
    private bool CancelIslandOfferInput(InputEvent input)
    {
        if (_islandOffer is null) return false;
        if (input is InputEventScreenTouch touch && IsIslandButtonPress(touch)) return false;
        DismissIslandOffer();
        return input is InputEventKey;
    }

    private bool IsIslandButtonPress(InputEventScreenTouch touch) =>
        _islandFinger < 0 && (_islandInspect.GetGlobalRect().HasPoint(touch.Position) ||
            _islandDismiss.GetGlobalRect().HasPoint(touch.Position));

    private void IslandButtonInput(Button button, InputEvent input)
    {
        if (_islandOffer is not { } offer) return;
        if (input is InputEventScreenDrag drag)
        {
            ObserveIslandDrag(drag);
            button.AcceptEvent();
            return;
        }
        if (input is not InputEventScreenTouch t) return;
        button.AcceptEvent();
        if (t.Canceled) { DismissIslandOffer(); return; }
        if (t.Pressed)
        {
            _islandFinger = t.Index;
            _islandPressed = button;
            _islandDown = t.Position;
            _islandDownAt = Time.GetTicksMsec();
            _islandGesture = TouchGestureConfig.ForProfile(PlatformProfile.Current);
            return;
        }
        var accept = IslandReleasedInside(t, button);
        DismissIslandOffer();
        if (accept) AcceptIsland(offer);
    }

    private void ObserveIslandDrag(InputEventScreenDrag drag)
    {
        if (drag.Index == _islandFinger && !WithinIslandButton(drag.Position))
            _islandPressed = null;
    }

    private bool WithinIslandButton(Vector2 position) =>
        position.DistanceSquaredTo(_islandDown) < _islandGesture.PanDeadzonePx * _islandGesture.PanDeadzonePx;

    private bool IslandReleasedInside(InputEventScreenTouch touch, Button button) =>
        touch.Index == _islandFinger && button == _islandPressed && button == _islandInspect &&
        new Rect2(Vector2.Zero, button.Size).HasPoint(touch.Position) &&
        Time.GetTicksMsec() - _islandDownAt < 1000d * _islandGesture.MaxTapDurationSec &&
        WithinIslandButton(touch.Position);
}
