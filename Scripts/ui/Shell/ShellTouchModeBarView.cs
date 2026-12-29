using System;
using System.Collections.Generic;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Sovereign Brass 2×2 Mobile Touch-Mode control bar (Select / Order 1× [Order Lock] / Box / Pan)
/// docked at top-right immediately left of <see cref="ShellDatePlateView"/> so the bottom-right
/// corner minimap remains 100% unobstructed. Built and shown ONLY on touch-primary platforms
/// during active campaigns (completely absent on Desktop, Main Menu, and Country Picker).
/// </summary>
internal sealed partial class ShellTouchModeBarView
{
    private const double ToastDurationSec = 3.5;
    private const double ToastFadeSec = 0.6;

    private readonly ShellContext _ctx;
    private PanelContainer _panel;
    private PanelContainer _toastPanel;
    private Label _toastLabel;
    private ShellLayoutProfile _lastProfile;
    private readonly Dictionary<TouchTapMode, Button> _buttons = new();
    private StyleBox _normalStyle;
    private StyleBoxFlat _hoverStyle;
    private StyleBoxFlat _activeStyle;

    private bool _modalObscured;
    private bool? _lastVisible;
    private TouchTapMode? _lastMode;
    private bool? _lastSticky;
    private bool _preview;
    private string _lastLang = "";
    private double _toastRemaining;

    public bool IsVisible => _panel is { Visible: true };
    public bool HasActiveToast => _toastRemaining > 0.0 || _toastPanel is { Visible: true };

    public ShellTouchModeBarView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    public void Build()
    {
        var touch = _ctx.IsTouchMode?.Invoke() ?? (PlatformProfile.Current?.IsTouchPrimary == true);
        if (!touch) return;

        _normalStyle = _ctx.NineSlice("button_umber_9s", 8, 2, 16, 2, 2);
        _hoverStyle = Ui.ChromeBox("shell.plate_hover", 0.90f, "shell.brass_hi", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 2, padY: 3);
        _activeStyle = Ui.ChromeBox("shell.well_top", 0.96f, "shell.brass_hi", 0.95f, cornerRadius: 3, borderWidth: 1, padX: 2, padY: 3, leftBorderWidth: 3);

        _activeStyle.ContentMarginTop = _hoverStyle.ContentMarginTop = 16f;
        _panel = new PanelContainer
        {
            Name = "ShellTouchModeBar",
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ZIndex = 12
        };
        _panel.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("plate_umber_9s", 12, 6, 5, 6, 5, "shell.plate_bottom", "shell.border", 3));
        _ctx.Root.AddChild(_panel);
        ChromePlateArt.AttachSurfaceTexture(_panel, "blueprint", 0.22f);
        _ctx.AttachPlateFrame(_panel);

        var grid = new GridContainer
        {
            Name = "ShellTouchModeGrid",
            Columns = 2,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        grid.AddThemeConstantOverride("h_separation", 4);
        grid.AddThemeConstantOverride("v_separation", 4);
        _panel.AddChild(grid);

        var specs = new[]
        {
            (TouchTapMode.Select, "ShellTouchMode_Select"),
            (TouchTapMode.Order, "ShellTouchMode_Order"),
            (TouchTapMode.BoxSelect, "ShellTouchMode_BoxSelect"),
            (TouchTapMode.Pan, "ShellTouchMode_Pan")
        };

        foreach (var (mode, name) in specs)
        {
            var captured = mode;
            var btn = new Button
            {
                Name = name,
                Text = CaptionFor(captured, stickyOrder: false),
                TooltipText = TooltipFor(captured, stickyOrder: false),
                CustomMinimumSize = new Vector2(66, 42),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                FocusMode = Control.FocusModeEnum.None,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            btn.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
            btn.AddThemeFontSizeOverride("font_size", Ui.ChromeText(11));
            btn.Draw += () => DrawGesture(btn, captured);
            btn.Pressed += () =>
            {
                _ctx.PlayCue?.Invoke("ui_select");
                if (captured == TouchTapMode.Order) _ctx.PressTouchOrderMode?.Invoke();
                else _ctx.SetTouchTapMode?.Invoke(captured);
                Refresh();
                ShowModeToast();
            };
            grid.AddChild(btn);
            _buttons[captured] = btn;
        }

        _toastPanel = new PanelContainer
        {
            Name = "ShellTouchModeToast",
            Visible = false,
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 13
        };
        _toastPanel.AddThemeStyleboxOverride("panel",
            _ctx.BorderedBox("shell.plate_bottom", "shell.brass_dim", 1, 2, 5, 1, 5, 1));
        _toastLabel = new Label
        {
            Name = "ShellTouchModeToastLabel",
            AutowrapMode = TextServer.AutowrapMode.Off, ClipText = true, MaxLinesVisible = 2,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _toastLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _toastLabel.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
        _toastLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _toastPanel.AddChild(_toastLabel);
        _ctx.Root.AddChild(_toastPanel);
        BuildGuideControls();
        Refresh();
    }

    private void DrawGesture(Button button, TouchTapMode mode)
    {
        var mid = new Vector2(Mathf.Round(button.Size.X * .5f), 11f);
        var ink = Ui.Colour(_lastMode == mode ? "shell.brass_hi" : "shell.paper_muted");
        void Stroke(float ax, float ay, float bx, float by) =>
            button.DrawLine(mid + new Vector2(ax, ay), mid + new Vector2(bx, by), ink, 1.5f, true);
        switch (mode)
        {
            case TouchTapMode.Select:
                button.DrawArc(mid, 6f, 0, Mathf.Tau, 24, ink, 1.4f, true);
                button.DrawCircle(mid, 2f, ink);
                break;
            case TouchTapMode.BoxSelect:
                for (var sign = -1; sign <= 1; sign += 2)
                {
                    Stroke(-8, sign * 5, -4, sign * 5);
                    Stroke(4, sign * 5, 8, sign * 5);
                    Stroke(sign * 8, -5, sign * 8, 5);
                    button.DrawCircle(mid + new Vector2(sign * 2.5f, 0), 1.6f, ink);
                }
                break;
            case TouchTapMode.Order when _preview:
                button.DrawArc(mid + new Vector2(-2, -1), 5, 0, Mathf.Tau, 24, ink, 1.6f, true);
                Stroke(2, 3, 7, 8);
                break;
            case TouchTapMode.Order:
                button.DrawCircle(mid + new Vector2(-7, 4), 2f, ink);
                Stroke(-6, 4, 0, 4);
                Stroke(0, 4, 0, -3);
                Stroke(0, -3, 8, -3);
                Stroke(4, -7, 8, -3);
                Stroke(4, 1, 8, -3);
                break;
            case TouchTapMode.Pan:
                for (var sign = -1; sign <= 1; sign += 2)
                {
                    Stroke(0, 0, sign * 8, 0);
                    Stroke(0, 0, 0, sign * 6);
                    Stroke(sign * 5, -3, sign * 8, 0);
                    Stroke(sign * 5, 3, sign * 8, 0);
                    Stroke(-3, sign * 3, 0, sign * 6);
                    Stroke(3, sign * 3, 0, sign * 6);
                }
                break;
        }
    }

    public void SetModalObscured(bool obscured)
    {
        if (_modalObscured == obscured) return;
        _modalObscured = obscured;
        if (obscured) HideToast();
        Refresh();
    }

    public void Layout(ShellLayoutProfile profile)
    {
        var resized = _lastProfile?.TouchModeBar != profile.TouchModeBar;
        _lastProfile = profile;
        if (_panel is null) return;
        if (!profile.TouchMode || profile.TouchModeBar.W <= 0f || profile.TouchModeBar.H <= 0f)
        {
            _panel.Visible = false;
            HideToast();
            return;
        }
        ShellContext.PlaceRect(_panel, profile.TouchModeBar);
        if (resized) _toastLabel.LinesSkipped = 0;
        _guideBelowXp = TouchGuideLayout.NeedsMapRow(profile, ShellXpStripView.ResolveStripRect(profile));
        _guideLayoutDirty = true;
    }

    public void Refresh()
    {
        if (_panel is null) return;
        var touch = _ctx.IsTouchMode?.Invoke() ?? (PlatformProfile.Current?.IsTouchPrimary == true);
        var obscured = _modalObscured || (_ctx.IsAnyModalOpen?.Invoke() ?? false);
        var vis = touch && !obscured;
        var curMode = _ctx.GetTouchTapMode?.Invoke() ?? TouchTapMode.Select;
        // The toolbar remembers its series setting even while Select or Map
        // is active. The army strip's temporary target still uses one order.
        var sticky = curMode == TouchTapMode.Order ? _ctx.IsTouchStickyOrder?.Invoke() == true
            : _ctx.PrefersStickyOrder?.Invoke() == true;
        var lang = Loc.Language;

        var preview = curMode == TouchTapMode.Order && _ctx.IsAssaultPreview?.Invoke() == true;
        if ((_lastVisible, _lastMode, _lastSticky, _lastLang, _preview) == (vis, curMode, sticky, lang, preview))
            return;

        if (_preview != preview) _guideLayoutDirty = true;
        _preview = preview;
        _lastVisible = vis;
        _lastMode = curMode;
        _lastSticky = sticky;
        _lastLang = lang;
        _panel.Visible = vis;
        if (!vis)
        {
            HideToast();
            return;
        }

        foreach (var (mode, btn) in _buttons)
        {
            var on = mode == curMode;
            var report = on && _preview;
            btn.Text = report ? Loc.Get("army.preview.badge") : CaptionFor(mode, sticky);
            btn.TooltipText = report ? Loc.Get("army.preview.tip") : TooltipFor(mode, sticky);
            btn.QueueRedraw();
            btn.AccessibilityName = btn.Text;
            btn.AccessibilityDescription = btn.TooltipText;
            btn.AddThemeStyleboxOverride("normal", on ? _activeStyle : _normalStyle);
            btn.AddThemeStyleboxOverride("hover", on ? _activeStyle : _hoverStyle);
            btn.AddThemeStyleboxOverride("pressed", _activeStyle);
            btn.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.brass_hi" : "shell.paper_muted"));
            btn.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
        }
    }

    public void Tick(double delta)
    {
        if (_toastPanel is null || !RefreshGuide()) return;
        if (_guidePinned) return;
        _toastRemaining -= Math.Max(0.0, delta);
        if (_toastRemaining <= 0.0)
        {
            HideToast();
            return;
        }
        var alpha = _toastRemaining < ToastFadeSec ? (float)(_toastRemaining / ToastFadeSec) : 1f;
        _toastPanel.Modulate = Colors.White with { A = alpha };
        if (!_toastPanel.Visible) _toastPanel.Visible = true;
    }

    private void ShowModeToast()
    {
        if (_toastPanel is null || _guideMuted || !IsVisible) return;
        _guidePage = 0;
        _toastLabel.LinesSkipped = 0;
        _firstStep = false;
        _toastRemaining = ToastDurationSec;
        _guideLayoutDirty = true;
        RefreshGuide();
    }

    private void HideToast()
    {
        _toastRemaining = 0.0;
        if (_toastPanel is not null) _toastPanel.Visible = false;
        if (_guideNext is not null) _guideNext.Visible = false;
        if (_guideToggle is not null) _guideToggle.Visible = false;
        _guideLayoutDirty = true;
    }

    private static string L(string key, string fallback)
    {
        var v = Loc.Get(key);
        return v == key ? fallback : v;
    }

    private static string CaptionFor(TouchTapMode mode, bool stickyOrder)
    {
        return mode switch
        {
            TouchTapMode.Select => L("mobile.mode.select.short", "Select"),
            TouchTapMode.Order => stickyOrder
                ? L("mobile.mode.order.sticky", "Order Lock")
                : L("mobile.mode.order.oneshot", "Order 1×"),
            TouchTapMode.BoxSelect => L("mobile.mode.box.short", "Box"),
            TouchTapMode.Pan => L("mobile.mode.pan.short", "Map"),
            _ => L("mobile.mode.select.short", "Select")
        };
    }

    private static string TooltipFor(TouchTapMode mode, bool stickyOrder)
    {
        return mode switch
        {
            TouchTapMode.Select => L("mobile.mode.select.tip", "Tap to select a province, nation, or army. Drag to pan. Hold to issue an order."),
            TouchTapMode.Order => stickyOrder
                ? L("mobile.mode.order.sticky.tip", L("mobile.mode.order.tip", "Order Lock: every tap keeps issuing orders continuously until you tap Order again or switch mode."))
                : L("mobile.mode.order.oneshot.tip", L("mobile.mode.order.tip", "Order 1×: next tap issues one march or context order and returns to Select. Tap Order again to lock.")),
            TouchTapMode.BoxSelect => L("mobile.mode.box.tip", "Drag around units with one finger. Pinch to zoom. Use Map to pan."),
            TouchTapMode.Pan => L("mobile.mode.pan.tip", "Safe map navigation lock: taps and holds never select or issue orders while browsing the map."),
            _ => ""
        };
    }

    private string SelectionGuide()
    {
        var (mode, sticky, count, paused, _, _, route, _) = _guideState;
        if (route) return Loc.Get("mobile.guide.route");
        if (count > 0) return Loc.Format(paused ? "mobile.guide.selected.paused" : "mobile.guide.selected", count);
        return _firstStep ? Loc.Get("mobile.guide.first") : ToastFor(mode, sticky);
    }

    private static string ToastFor(TouchTapMode mode, bool stickyOrder)
    {
        return mode switch
        {
            TouchTapMode.Select => L("mobile.mode.select.toast", "Select mode: tap picks province, country, or army. Hold issues an order."),
            TouchTapMode.Order => stickyOrder
                ? L("mobile.mode.order.sticky.toast", "Order Lock: every tap issues orders until switched off. Tap again to return to 1×.")
                : L("mobile.mode.order.oneshot.toast", "Order 1×: next tap issues one order and returns to Select. Tap again to lock."),
            TouchTapMode.BoxSelect => L("mobile.mode.box.toast", "Drag around your units. Use Map to pan."),
            TouchTapMode.Pan => L("mobile.mode.pan.toast", "Map mode: safe camera navigation — taps never select or issue orders."),
            _ => ""
        };
    }
}
