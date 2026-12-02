using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// What the director's camera is showing, in words: the kind of event and its sentence, on one plate
/// over the bottom strip, in the middle of the screen. There while the camera goes to a place and
/// holds it; it catches no click, so the map under it stays the map.
/// </summary>
internal sealed class ShellDirectorCaptionView
{
    private readonly ShellContext _ctx;
    private PanelContainer _plate;
    private TextureRect _icon;
    private Label _kicker, _title;
    private string _shownKey = "", _shownLang = "";
    private ShellLayoutProfile _shownProfile;

    public ShellDirectorCaptionView(ShellContext ctx) => _ctx = ctx;

    public bool IsVisible => _plate is { Visible: true };

    public void Build(Control parent)
    {
        _plate = new PanelContainer
        {
            Name = "ShellDirectorCaption", Visible = false, ClipContents = true, ZIndex = 18, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _plate.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("plate_umber_9s", 14, 14, 7, 14, 8, "shell.plate_bottom", "shell.border", 3));
        parent.AddChild(_plate);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        _plate.AddChild(row);
        _icon = new TextureRect
        {
            Texture = _ctx.Icon("icon_director_camera"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(24, 24),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        ShellContext.ApplyIconRelief(_icon, Ui.Colour("shell.icon"), 0.62f);
        row.AddChild(_icon);

        var lines = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        lines.AddThemeConstantOverride("separation", 1);
        row.AddChild(lines);
        _kicker = NewLine("ShellDirectorKicker", "shell.sans", "shell.paper_faint");
        lines.AddChild(_kicker);
        _title = NewLine("ShellDirectorTitle", "shell.serif_semibold", "shell.paper");
        _title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _title.MaxLinesVisible = 2;
        lines.AddChild(_title);
    }

    private Label NewLine(string name, string font, string colour)
    {
        var label = new Label
        {
            Name = name, MouseFilter = Control.MouseFilterEnum.Ignore, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        label.AddThemeFontOverride("font", _ctx.Font(font));
        label.AddThemeColorOverride("font_color", Ui.Colour(colour));
        return label;
    }

    public void Show(DirectorEvent subject, ShellLayoutProfile profile)
    {
        if (_plate is null || subject is null || profile is null) return;
        if (_plate.Visible && _shownKey == subject.Key && _shownLang == Loc.Language && ReferenceEquals(_shownProfile, profile)) return;
        _shownKey = subject.Key;
        _shownLang = Loc.Language;
        _shownProfile = profile;
        _kicker.Text = Loc.Format("director.caption", Loc.Get("director.kind." + subject.Kind));
        _title.Text = subject.Title;
        Place(profile);
        _plate.Visible = true;
    }

    public void Hide()
    {
        if (_plate is not null) _plate.Visible = false;
        _shownKey = "";
    }

    /// <summary>Over the strip, between the left panel and the map bar, wherever the screen's middle leaves it room.</summary>
    private void Place(ShellLayoutProfile profile)
    {
        var small = profile.Compact && !profile.TouchMode;
        _kicker.AddThemeFontSizeOverride("font_size", Ui.Text(small ? 11 : 12));
        _title.AddThemeFontSizeOverride("font_size", Ui.Text(small ? 13 : 15));
        _icon.CustomMinimumSize = small ? new Vector2(20, 20) : new Vector2(26, 26);
        var rect = ShellLayout.DirectorCaptionRect(profile);
        _plate.CustomMinimumSize = new Vector2(rect.W, 0f);
        _plate.ResetSize();
        var height = Math.Clamp(_plate.GetCombinedMinimumSize().Y, rect.H * 0.6f, rect.H);
        _plate.Position = new Vector2(rect.X, rect.Bottom - height);
        _plate.Size = new Vector2(rect.W, height);
    }
}
