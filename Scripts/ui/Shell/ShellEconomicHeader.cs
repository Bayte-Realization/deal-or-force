// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>Shared header for the economy and construction workspaces.</summary>
internal sealed class ShellEconomicHeader
{
    private readonly ShellContext _ctx;
    private readonly bool _touch;
    private readonly bool _construction;
    private readonly HBoxContainer _tabs;
    internal VBoxContainer Titles { get; }
    internal Button CloseButton { get; }

    // At first layout a translated caption may still be wrapping at the old width.
    // A PanelContainer grows to that minimum but will not shrink when it falls.
    internal static void FitAfterWrap(PanelContainer panel, Func<ShellLayoutProfile> current)
    {
        panel.MinimumSizeChanged += () =>
        {
            if (current() is not { } profile) return;
            var rect = profile.FullWorkspace;
            if (panel.Size.X <= rect.W + 1 && panel.Size.Y <= rect.H + 1) return;
            var requested = new Vector2(rect.W, rect.H).Max(panel.GetCombinedMinimumSize());
            if (!panel.Size.IsEqualApprox(requested)) panel.Size = requested;
        };
    }

    internal ShellEconomicHeader(ShellContext context, VBoxContainer parent, bool construction, Action close)
    {
        _ctx = context;
        _construction = construction;
        _touch = context.IsTouchMode?.Invoke() ?? (Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        var head = new HBoxContainer { ClipContents = true };
        // The construction catalogue needs the height for another complete
        // offer. Its five tabs fit beside a single title and a wrapped action.
        head.AddThemeConstantOverride("separation", construction && _touch ? 6 : 10);
        parent.AddChild(head);
        AddEmblem(head, construction ? "icon_industry" : "icon_economy");
        Titles = AddTitle(head);
        _tabs = AddTabRow(head, parent);
        AddProjects(head);
        CloseButton = AddClose(head, close);
    }

    private void AddEmblem(HBoxContainer head, string icon)
    {
        var emblem = new PanelContainer { CustomMinimumSize = new Vector2(44, 44), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        emblem.AddThemeStyleboxOverride("panel", _ctx.NineSlice("round_bezel", 0, 9, 9, 9, 9, "shell.plate_top", "shell.brass", 24));
        emblem.AddChild(new TextureRect
        {
            Texture = _ctx.Icon(icon), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.brass_hi")
        });
        head.AddChild(emblem);
    }

    private VBoxContainer AddTitle(HBoxContainer head)
    {
        var words = new VBoxContainer { CustomMinimumSize = new Vector2(180, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, ClipContents = true };
        words.AddThemeConstantOverride("separation", 1);
        head.AddChild(words);
        var title = new Label
        {
            Name = _construction ? "ShellConstructionTitle" : "ShellEconomyTitle",
            Text = Loc.Get(_construction ? "shell.tab_build" : "Economy"),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        title.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", Ui.Text(22));
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        words.AddChild(title);
        if (_touch) FitTouchTitle(words, title);
        return words;
    }

    private void FitTouchTitle(VBoxContainer words, Label title)
    {
        // Reserve a real line even before the wrapping label gets its width.
        title.ClipText = false;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.CustomMinimumSize = new Vector2(0, title.GetLineHeight());
        if (!_construction)
        {
            words.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            return;
        }
        var width = title.GetThemeFont("font").GetStringSize(title.Text, fontSize: title.GetThemeFontSize("font_size")).X;
        words.CustomMinimumSize = new Vector2(Math.Clamp(MathF.Ceiling(width) + 2, 112, 180), 0);
    }

    private HBoxContainer AddTabRow(HBoxContainer head, VBoxContainer parent)
    {
        var tabs = new HBoxContainer
        {
            Name = _construction ? "ShellConstructionTabs" : "ShellEconomyTabs",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
            ClipContents = true
        };
        tabs.AddThemeConstantOverride("separation", 4);
        if (!_touch)
        {
            head.AddChild(tabs);
            return tabs;
        }
        var host = _construction ? TouchStrip(head, 2f) : TouchStrip(parent);
        host.AddChild(tabs);
        return tabs;
    }

    // Keep each caption whole. Only its strip scrolls on a very narrow canvas.
    internal static ScrollContainer TouchStrip(BoxContainer parent, float share = 1f)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = share,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        parent.AddChild(scroll);
        return scroll;
    }

    internal Button AddTab(string key, Action action, bool selected = false, string name = null)
    {
        var text = Loc.Get(key);
        // Unclipped buttons report the actual caption width, including after
        // the bank changes to a mint. A stretch ratio alone can still shrink it.
        var tab = new Button
        {
            Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = _touch ? new Vector2(44, Math.Max(44, Ui.Metric("tab.height.touch", 58))) : new Vector2(0, 32),
            ClipText = !_touch, TextOverrunBehavior = _touch ? TextServer.OverrunBehavior.NoTrimming : TextServer.OverrunBehavior.TrimEllipsis,
            TooltipText = Ui.Tip(text), MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        if (name is not null) tab.Name = name;
        tab.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        tab.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        var normal = selected
            ? _ctx.NineSlice("tab_folder_9s", 10, 8, 5, 8, 5, "shell.body_bottom", "shell.brass_hi", 2)
            : _ctx.PressedWellStyle(padX: 8, padY: 5);
        tab.AddThemeStyleboxOverride("normal", normal);
        tab.AddThemeStyleboxOverride("hover", selected ? normal : _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 10, 5, 10, 5));
        tab.AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.paper" : "shell.paper_faint"));
        tab.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); action(); };
        _tabs.AddChild(tab);
        return tab;
    }

    private void AddProjects(HBoxContainer head)
    {
        var projects = new Button
        {
            Name = _construction ? "ShellConstructionOpenGrandProjectsButton" : "ShellOpenGrandProjectsButton",
            Text = Loc.Get("gp.ui.title"), CustomMinimumSize = new Vector2(0, _touch ? 44 : 32),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("gp.ui.subtitle"))
        };
        if (_touch)
        {
            projects.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            projects.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        projects.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        projects.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        projects.AddThemeStyleboxOverride("normal", _ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_top", "shell.brass_hi", 3));
        projects.AddThemeStyleboxOverride("hover", _ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_hover", "shell.paper", 3));
        projects.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        projects.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); _ctx.OpenGrandProjects?.Invoke(); };
        head.AddChild(projects);
    }

    private Button AddClose(HBoxContainer head, Action close)
    {
        var button = new Button
        {
            Name = _construction ? "CloseShellConstructionWorkspace" : "CloseShellEconomyWorkspace",
            Text = "×", CustomMinimumSize = _touch ? new Vector2(44, 44) : new Vector2(34, 34),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("Close"))
        };
        button.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(_touch ? 22 : 18));
        button.AddThemeStyleboxOverride("normal", _ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 0, 0, 0, 0));
        button.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 0, 0, 0, 0));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        button.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); close(); };
        head.AddChild(button);
        return button;
    }
}
