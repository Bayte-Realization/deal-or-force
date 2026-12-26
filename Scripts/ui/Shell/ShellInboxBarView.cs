using System;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One labelled envelope for the date plate and both Atlas layouts.
/// The sealed flap is drawn at the target size, independent of emoji fonts.</summary>
internal sealed class InboxButtonFace
{
    private readonly Button _button;
    private readonly Control _envelope;
    private readonly Label _title;
    private readonly PanelContainer _badge;
    private readonly Label _number;
    private readonly StyleBoxFlat _badgeStyle, _idle, _pending;
    private int _count = -1;
    private string _language = "";
    private Color _stroke;

    internal InboxButtonFace(Button button, bool stacked)
    {
        _button = button;
        button.FocusMode = Control.FocusModeEnum.All;
        button.ClipContents = true;
        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        _idle = Ui.ChromeBox("shell.plate_top", .85f, "shell.brass_dim", .8f, cornerRadius: 2, borderWidth: 1);
        _pending = Ui.ChromeBox("shell.state.warning", .22f, "shell.state.warning", .98f, cornerRadius: 2, borderWidth: 2);
        var hover = Ui.ChromeBox("shell.plate_hover", .98f, "shell.brass_hi", 1f, cornerRadius: 2, borderWidth: 1);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        button.AddThemeStyleboxOverride("focus", Ui.ChromeBox("shell.well", 0f, "shell.paper", .94f, cornerRadius: 2, borderWidth: 2));

        var content = new BoxContainer
        {
            Name = "InboxContent", Vertical = stacked, Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        content.AddThemeConstantOverride("separation", stacked ? 0 : 6);
        button.AddChild(content);
        content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        content.OffsetLeft = stacked ? 2 : 7;
        content.OffsetRight = -content.OffsetLeft;
        var line = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", 6);
        content.AddChild(line);
        _envelope = new Control
        {
            Name = "InboxEnvelope", CustomMinimumSize = new Vector2(22, 16),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _envelope.Draw += DrawEnvelope;
        line.AddChild(_envelope);

        _title = new Label
        {
            Name = "InboxTitle", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, ClipText = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _title.AddThemeFontOverride("font", PresentationFonts.For("shell.serif_semibold"));
        _title.AddThemeFontSizeOverride("font_size", Ui.Text(stacked ? 14 : 15));
        content.AddChild(_title);

        _badge = new PanelContainer
        {
            Name = stacked ? "InboxBadge" : "ShellDiplomaticInboxBadge", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _badgeStyle = Ui.ChromeBox("shell.well", 1f, "shell.engrave", .85f, cornerRadius: 9, borderWidth: 1, padX: 6, padY: 0);
        _badge.AddThemeStyleboxOverride("panel", _badgeStyle);
        (stacked ? line : content).AddChild(_badge);
        _number = new Label
        {
            Name = "InboxCount", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _number.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _number.AddThemeFontSizeOverride("font_size", Ui.Text(stacked ? 14 : 13));
        _badge.AddChild(_number);
        Show(0);
    }

    private void DrawEnvelope()
    {
        _envelope.DrawRect(new Rect2(1, 1, 20, 14), _stroke, false, 1.6f, true);
        _envelope.DrawPolyline(new Vector2[] { new(1, 2), new(11, 9), new(21, 2) }, _stroke, 1.6f, true);
        _envelope.DrawLine(new(1, 14), new(8, 7), _stroke, 1.1f, true);
        _envelope.DrawLine(new(21, 14), new(14, 7), _stroke, 1.1f, true);
    }

    internal void RefreshLanguage()
    {
        if (_language != Loc.Language) Show(Math.Max(0, _count));
    }

    internal void Show(int count)
    {
        if (_count == count && _language == Loc.Language) return;
        _count = count;
        _language = Loc.Language;
        bool hasMail = count > 0;
        _title.Text = Loc.Get("dispatch.inbox.mail");
        _title.AddThemeColorOverride("font_color", Ui.Colour(hasMail ? "shell.state.warning_text" : "shell.paper"));
        _button.AccessibilityName = Loc.Format("Diplomatic inbox ({0})", count);
        _button.TooltipText = Ui.Tip(hasMail
            ? $"{Loc.Format("shell.ws.shell.inbox_pending_tip_fmt", count)}\n{Loc.Get("shell.inbox_tooltip")}"
            : Loc.Get("shell.inbox_tooltip"));
        _button.AddThemeStyleboxOverride("normal", hasMail ? _pending : _idle);
        _stroke = Ui.Colour(hasMail ? "shell.state.warning" : "shell.brass_hi");
        _envelope.QueueRedraw();
        _number.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
        _number.AddThemeColorOverride("font_color", Ui.Colour(hasMail ? "shell.ink" : "shell.paper_muted"));
        _badgeStyle.BgColor = Ui.Colour(hasMail ? "shell.state.warning" : "shell.well");
        _badgeStyle.BorderColor = Ui.Colour(hasMail ? "shell.brass_hi" : "shell.engrave");
    }
}

/// <summary>Keep mail next to the clock even when the newspaper is folded.</summary>
internal sealed class ShellInboxBarView
{
    private readonly ShellContext _ctx;
    private VBoxContainer _container;
    private Button _button;
    private InboxButtonFace _face;
    private int _lastCount = -1;
    private string _lastLang = "";

    public int LastCount => Math.Max(0, _lastCount);
    public bool IsVisible => _container is { Visible: true };

    public ShellInboxBarView(ShellContext ctx) => _ctx = ctx;

    public void Build(VBoxContainer parent)
    {
        _container = new VBoxContainer { Name = "ShellInboxBar", ClipContents = true, MouseFilter = Control.MouseFilterEnum.Pass };
        parent.AddChild(_container);
        _button = new Button { Name = "ShellDiplomaticInboxButton", CustomMinimumSize = new Vector2(0, 40) };
        _button.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            _ctx.OpenDealInbox?.Invoke();
        };
        _container.AddChild(_button);
        _face = new InboxButtonFace(_button, false);
    }

    public void SetCompact(bool compact) => _button.CustomMinimumSize = new Vector2(0, compact ? 36 : 40);

    public bool Refresh()
    {
        if (_container is null) return false;
        if (_ctx.IsObserverMode?.Invoke() == true)
        {
            var was = _container.Visible;
            _container.Visible = false;
            _lastCount = -1;
            return was;
        }
        var wasHidden = !_container.Visible;
        _container.Visible = true;
        var hs = _ctx.HudSnapshot is { Version: > 0 } snap && snap.PlayerId >= 0 ? snap : null;
        var count = _ctx.GetIncomingDiplomaticCount is not null && (_ctx.CanReadCampaignLive?.Invoke() == true || hs is null)
            ? Math.Max(0, _ctx.GetIncomingDiplomaticCount())
            : Math.Max(0, hs is not null ? hs.IncomingDiplomaticCount : (_ctx.GetIncomingDiplomaticCount?.Invoke() ?? 0));
        if (!wasHidden && _lastCount == count && _lastLang == Loc.Language) return false;
        _lastCount = count;
        _lastLang = Loc.Language;
        _face.Show(count);
        return true;
    }
}
