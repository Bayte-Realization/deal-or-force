using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// "While you were not watching": one sheet of news paper where the news card lies, laid down
/// when the player stops the clock after a year or more of fast time in which they opened
/// nothing. It goes when it is closed, when the world runs on at speed, or when a screen is
/// opened over it, and it is not laid down twice. The setting `ui_while_away` keeps it away.
///
/// When it is due is the watch's business (ShellAbsenceWatch), what it says the report's
/// (AbsenceReport); this is paper and ink.
/// </summary>
internal sealed class ShellAwayCardView
{
    public const string Setting = "ui_while_away";

    /// <summary>A sentence that runs longer is cut: this is a card.</summary>
    private const int LinesASentence = 3;

    private readonly ShellContext _ctx;
    private readonly ShellAbsenceWatch _watch = new();
    private ShellLayoutProfile _profile;
    private PanelContainer _card;
    private VBoxContainer _rows;
    private Button _close;
    private TextureRect _closeIcon;
    private Label _title, _span;
    private Campaign _shownWorld;
    private bool _obscured;
    private int _settleFrames;

    public bool IsVisible => _card is { Visible: true };

    public ShellAwayCardView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    public void Build()
    {
        _card = new PanelContainer
        {
            Name = "ShellAwayCard", Visible = false, ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop, ZIndex = 21
        };
        _card.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("newspaper_card_9s", 16, 14, 10, 16, 12, "shell.news_paper", "shell.paper_tag_edge", 2));
        _ctx.Root.AddChild(_card);
        if (_ctx.PaperTexture() is { } paperGrain)
        {
            var grain = new TextureRect
            {
                Texture = paperGrain, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Tile,
                Modulate = Ui.Colour("shell.paper", 0.16f), MouseFilter = Control.MouseFilterEnum.Ignore
            };
            _card.AddChild(grain);
        }

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        column.AddThemeConstantOverride("separation", 3);
        _card.AddChild(column);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        head.AddThemeConstantOverride("separation", 6);
        column.AddChild(head);
        _span = MakeLabel("", "shell.sans", 11, "shell.ink_faint");
        _span.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _span.ClipText = true;
        _span.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        head.AddChild(_span);

        _close = new Button
        {
            Name = "ShellAwayCloseButton", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        var hover = new StyleBoxFlat { BgColor = Ui.Colour("shell.ink", 0.12f) };
        hover.SetCornerRadiusAll(3);
        _close.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        _close.AddThemeStyleboxOverride("hover", hover);
        _close.AddThemeStyleboxOverride("pressed", hover);
        _close.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); Dismiss(); };
        _closeIcon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Texture = _ctx.Icon("icon_shell_close"), Modulate = Ui.Colour("shell.ink"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _closeIcon.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _close.AddChild(_closeIcon);
        head.AddChild(_close);

        _title = MakeLabel("", "shell.serif_bold", 16, "shell.ink");
        column.AddChild(_title);
        column.AddChild(ShellContext.CreateRuledLine(31, "shell.ink_faint", 1.2f, 4f));
        _rows = new VBoxContainer { Name = "ShellAwayLines", MouseFilter = Control.MouseFilterEnum.Pass };
        _rows.AddThemeConstantOverride("separation", 4);
        column.AddChild(_rows);
    }

    private Label MakeLabel(string text, string font, int size, string colour)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontOverride("font", _ctx.Font(font));
        label.AddThemeFontSizeOverride("font_size", Ui.Text(size));
        label.AddThemeColorOverride("font_color", Ui.Colour(colour));
        return label;
    }

    /// <summary>The news card's place and width, as tall as what it says and no taller than the map above the strip.</summary>
    public void Layout(ShellLayoutProfile profile)
    {
        _profile = profile;
        if (_card is null) return;
        var touch = profile.TouchMode;
        _close.CustomMinimumSize = touch ? new Vector2(44, 44) : new Vector2(28, 28);
        var inset = touch ? 11f : 6f;
        _closeIcon.OffsetLeft = inset; _closeIcon.OffsetRight = -inset; _closeIcon.OffsetTop = inset; _closeIcon.OffsetBottom = -inset;
        _title.AddThemeFontSizeOverride("font_size", Ui.Text(profile.Compact ? 15 : 17));
        _span.AddThemeFontSizeOverride("font_size", Ui.Text(touch ? 13 : 11));
        foreach (var child in _rows.GetChildren())
            if (child is Label line) line.AddThemeFontSizeOverride("font_size", Ui.Text(LineSize(line)));
        Place();
        _settleFrames = 4;
    }

    private int LineSize(Label line) => line.HasMeta("away_own") ? 13 : _profile is { TouchMode: true } ? 14 : 13;

    private void Place()
    {
        if (_card is null || _profile is null) return;
        var slot = _profile.NewsCard;
        _card.CustomMinimumSize = new Vector2(slot.W, 0f);
        ShellContext.PlaceRect(_card, slot);
        _card.ResetSize();
        var room = Math.Max(slot.H, _profile.Strip.Y - 10f - slot.Y);
        _card.Size = new Vector2(slot.W, Math.Min(_card.GetCombinedMinimumSize().Y, room));
    }

    public void SetModalObscured(bool obscured)
    {
        _obscured = obscured;
        if (obscured && _card is not null) _card.Visible = false;
    }

    public void Dismiss()
    {
        if (_card is not null) _card.Visible = false;
        _shownWorld = null;
    }

    /// <summary>Once a frame. Reading the world waits for its gate; until it opens, the question stands.</summary>
    public void Tick(double delta)
    {
        var world = _ctx.World;
        if (world is null || !SettingsCatalog.Flag(Setting))
        {
            _watch.Reset();
            if (IsVisible) Dismiss();
            return;
        }
        if (IsVisible && !ReferenceEquals(_shownWorld, world)) Dismiss();
        if (IsVisible && _settleFrames > 0) { _settleFrames--; Place(); }
        var hud = _ctx.HudSnapshot is { Version: > 0 } snapshot ? snapshot : null;
        var dialog = _ctx.IsGameDialogOpen?.Invoke() ?? false;
        var ask = _watch.Step(world, hud?.ElapsedDays ?? world.ElapsedDays, hud?.IsPaused ?? world.IsPaused,
            _ctx.GetSpeed?.Invoke() ?? 1, !dialog && (_ctx.IsAnyModalOpen?.Invoke() ?? false),
            _ctx.IsSidePanelOpen?.Invoke() ?? false, dialog, delta);
        switch (ask)
        {
            case AbsenceAsk.Dismiss:
                if (IsVisible) Dismiss();
                break;
            case AbsenceAsk.Count when world.TryEnterRead(0, true):
                try { _watch.Begin(AbsenceReport.Begin(world)); }
                finally { world.ExitRead(); }
                break;
            case AbsenceAsk.Report when !_obscured && world.TryEnterRead(0, true):
                AbsenceReport.Card card;
                try { card = AbsenceReport.Compose(world, _watch.Mark); }
                finally { world.ExitRead(); }
                _watch.Reported();
                if (card is not null) Show(card, world);
                break;
        }
    }

    /// <summary>For the probe: the card as the report would lay it down.</summary>
    internal void Show(AbsenceReport.Card card, Campaign world)
    {
        _shownWorld = world;
        _title.Text = card.Title;
        _close.TooltipText = Ui.Tip(Loc.Get("away.close_tip"));
        _span.Text = card.Span;
        foreach (var child in _rows.GetChildren()) { _rows.RemoveChild(child); child.QueueFree(); }
        foreach (var line in card.World) AddLine(line, own: false);
        if (card.Own.Count > 0)
        {
            _rows.AddChild(ShellContext.CreateRuledLine(37, "shell.ink_faint", 1f, 3f));
            AddLine(card.OwnTitle + ". " + string.Join(" ", card.Own), own: true);
        }
        _card.Visible = !_obscured;
        _card.MoveToFront();
        if (_profile is null) Layout(_ctx.ResolveViewportProfile(atWar: false));
        else Layout(_profile);
        // Wrapped lines know their height only once the containers have given them a width.
        _settleFrames = 4;
        _ctx.PlayCue?.Invoke("shell_drawer_slide");
    }

    private void AddLine(string text, bool own)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var line = MakeLabel(text, own ? "shell.serif_semibold" : "shell.serif", 13, own ? "shell.ink" : "shell.ink_muted");
        line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        line.MaxLinesVisible = own ? LinesASentence + 2 : LinesASentence;
        line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        line.CustomMinimumSize = new Vector2(0f, 0f);
        if (own) line.SetMeta("away_own", true);
        _rows.AddChild(line);
    }
}
