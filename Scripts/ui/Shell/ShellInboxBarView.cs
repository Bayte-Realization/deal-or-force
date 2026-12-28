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
    private readonly bool _showAction;
    private readonly Control _envelope;
    private readonly Label _title, _deadline;
    private readonly PanelContainer _badge;
    private readonly Label _number;
    private readonly StyleBoxFlat _badgeStyle, _idle, _pending, _urgent;
    private InboxNotice _notice;
    private string _language = "";
    private Color _stroke;

    internal InboxButtonFace(Button button, bool stacked, bool showAction = false)
    {
        _showAction = showAction;
        _button = button;
        button.FocusMode = Control.FocusModeEnum.All;
        button.ClipContents = true;
        button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        _idle = Ui.ChromeBox("shell.plate_top", .85f, "shell.brass_dim", .8f, cornerRadius: 2, borderWidth: 1);
        _pending = Ui.ChromeBox("shell.state.warning", .22f, "shell.state.warning", .98f, cornerRadius: 2, borderWidth: 2);
        _urgent = Ui.ChromeBox("shell.state.negative", .25f, "shell.state.negative", 1f, cornerRadius: 2, borderWidth: 2);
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
        line.AddThemeConstantOverride("separation", stacked ? 3 : 6);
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
        _deadline = new Label
        {
            Name = "InboxDeadline", VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _deadline.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _deadline.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        (stacked ? line : content).AddChild(_deadline);
        Show(default);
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
        if (_language != Loc.Language) Show(_notice);
    }

    internal void Show(InboxNotice mail)
    {
        if (_notice == mail && _language == Loc.Language) return;
        _notice = mail;
        _language = Loc.Language;
        int count = mail.Count;
        bool hasMail = count > 0;
        var ink = mail.Urgent ? "shell.state.negative_text" : "shell.state.warning_text";
        var accent = mail.Urgent ? "shell.state.negative_text" : "shell.state.warning";
        var reply = _showAction && hasMail;
        _title.Text = Loc.Get(reply ? "capital.briefing.reply" : "dispatch.inbox.mail");
        _title.AddThemeColorOverride("font_color", Ui.Colour(hasMail ? ink : "shell.paper"));
        _deadline.Visible = mail.Timed;
        _deadline.Text = mail.Timed ? mail.Days > 99 || count > 99 ? "!" : Loc.Format("mail.badge.days", mail.Days) : "";
        _deadline.AddThemeColorOverride("font_color", Ui.Colour(ink));
        var first = hasMail ? Loc.Get("mail.kind." + mail.First.Kind) : "";
        if (mail.Timed) first += " · " + Loc.Format("mail.remaining", mail.Days);
        _button.AccessibilityName = Loc.Format("Diplomatic inbox ({0})", count);
        _button.AccessibilityDescription = first;
        _button.TooltipText = Ui.Tip(hasMail
            ? $"{first}\n{Loc.Format("shell.ws.shell.inbox_pending_tip_fmt", count)}\n{Loc.Get("mail.map_tip")}"
            : Loc.Get("shell.inbox_tooltip"));
        _button.AddThemeStyleboxOverride("normal", mail.Urgent ? _urgent : hasMail ? _pending : _idle);
        _stroke = Ui.Colour(hasMail ? accent : "shell.brass_hi");
        _envelope.QueueRedraw();
        _number.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
        _number.AddThemeColorOverride("font_color", Ui.Colour(hasMail ? "shell.ink" : "shell.paper_muted"));
        _badgeStyle.BgColor = Ui.Colour(hasMail ? accent : "shell.well");
        _badgeStyle.BorderColor = Ui.Colour(mail.Urgent ? ink : hasMail ? "shell.brass_hi" : "shell.engrave");
    }
}

/// <summary>Keep mail next to the clock even when the newspaper is folded.</summary>
internal sealed class ShellInboxBarView
{
    private readonly ShellContext _ctx;
    private VBoxContainer _container;
    private Button _button;
    private InboxButtonFace _face;
    internal InboxNotice Notice { get; private set; }
    private string _lastLang = "";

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
        _face = new InboxButtonFace(_button, false, showAction: true);
    }

    public void SetCompact(bool compact) => _button.CustomMinimumSize = new Vector2(0, compact ? 36 : 40);

    public bool Refresh()
    {
        if (_container is null) return false;
        if (_ctx.IsObserverMode?.Invoke() == true)
        {
            var was = _container.Visible;
            _container.Visible = false;
            Notice = default;
            return was;
        }
        var wasHidden = !_container.Visible;
        _container.Visible = true;
        var mail = _ctx.MailNotice(_ctx.HudSnapshot);
        if (!wasHidden && Notice == mail && _lastLang == Loc.Language) return false;
        Notice = mail;
        _lastLang = Loc.Language;
        _face.Show(mail);
        return true;
    }
}
