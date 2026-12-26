using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One readout for the existing decks. Keep it clear of the menu column,
/// the mod launcher and the build stamp, including in compact landscape windows.</summary>
internal sealed partial class MenuMusicStrip : Control
{
    private MusicDirector _music;
    private Control _column;
    private Control _mods;
    private Label _track;
    private Label _elapsed;
    private Button _pause;
    private Button _skip;
    private double _untilRefresh;
    private int _second = -1;
    private int _length;
    private string _lastTitle;
    private string _language;
    private bool _touch;
    private bool _fits;
    private bool _paused;

    internal void Bind(MusicDirector director, Control column, Control mods, bool touch)
    {
        Name = "MenuMusicStrip";
        MouseFilter = MouseFilterEnum.Ignore;
        _music = director;
        _column = column;
        _mods = mods;
        _touch = touch;
        _track = MakeReadout("MenuTrack", touch ? 16 : 15, MenuChromeTheme.Paper, true);
        _elapsed = MakeReadout("MenuTrackTime", 12, MenuChromeTheme.PaperDim, false);
        _pause = Transport("MenuMusicPause", () => _music.SetPaused(!_music.Paused));
        _skip = Transport("MenuMusicNext", _music.NextMenuTrack);
        _column.VisibilityChanged += Refresh;
        _mods.VisibilityChanged += LayoutForMods;
        LayoutForMods();
    }

    private void LayoutForMods() => Fit(GetParent<Control>().Size);

    internal void Fit(Vector2 view)
    {
        var width = MathF.Min(_touch ? 434 : 400, MathF.Floor(view.X - _column.GetRect().End.X - 46));
        var margin = _touch ? (_mods.Visible ? 116 : 70) : 46;
        var height = _touch ? 64 : 56;
        _fits = width >= 294 && view.Y >= margin + height + 12;
        if (!_fits) { Hide(); return; }
        Size = new Vector2(width, height);
        Position = new Vector2(view.X - width - 24, view.Y - margin - height);
        var side = _touch ? 54 : 48;
        var left = side + 10;
        _track.Position = new Vector2(left, 4);
        _track.Size = new Vector2(width - left - side - 12, height * .48f);
        _elapsed.Position = new Vector2(left, height * .48f + 2);
        _elapsed.Size = new Vector2(width - left - side - 12, height * .4f);
        _pause.Position = new Vector2(4, (height - side) / 2f);
        _skip.Position = new Vector2(width - 4 - side, _pause.Position.Y);
        _pause.Size = _skip.Size = Vector2.One * side;
        Refresh();
    }

    private Label MakeReadout(string name, int size, Color ink, bool title)
    {
        var label = new Label
        {
            Name = name, MouseFilter = MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ClipText = true
        };
        MenuChromeTheme.StyleExistingLabel(label, size, ink, serif: title, tabular: !title);
        AddChild(label);
        return label;
    }

    private Button Transport(string name, Action action)
    {
        var button = new Button { Name = name, Flat = true, MouseDefaultCursorShape = CursorShape.PointingHand };
        button.Pressed += () => { action(); Refresh(); };
        button.Draw += () => DrawTransport(button);
        AddChild(button);
        return button;
    }

    internal void Tick(double delta)
    {
        _untilRefresh -= delta;
        if (_untilRefresh > 0) return;
        _untilRefresh = .5;
        Refresh();
    }

    private void Refresh()
    {
        if (!_fits || !_column.Visible || !IsInstanceValid(_music) || _music.CurrentTrackId.Length == 0 ||
            SettingsCatalog.Number("volume_master") <= 0 || SettingsCatalog.Number("volume_music") <= 0)
        {
            if (Visible) Hide();
            return;
        }
        if (!Visible) Show();
        int elapsed = Math.Max(0, (int)_music.PlaybackPosition);
        int length = Math.Max(0, (int)_music.PlaybackLength);
        string title = _music.CurrentTrack;
        if (elapsed == _second && length == _length && title == _lastTitle &&
            _music.Paused == _paused && Loc.Language == _language) return;
        if (title != _lastTitle || _music.Paused != _paused || Loc.Language != _language)
        {
            _lastTitle = title;
            _language = Loc.Language;
            _paused = _music.Paused;
            _track.Text = title;
            _pause.TooltipText = Loc.Get(_paused ? "Resume soundtrack" : "Pause soundtrack");
            _pause.AccessibilityName = _pause.TooltipText;
            _skip.TooltipText = Loc.Get("Next track");
            _skip.AccessibilityName = _skip.TooltipText;
            _pause.QueueRedraw();
        }
        _second = elapsed;
        _length = length;
        var state = Loc.Get(_paused ? "menu.player.paused" : "menu.player.playing");
        _elapsed.Text = $"{state}   ·   {elapsed / 60}:{elapsed % 60:00}  /  {length / 60}:{length % 60:00}";
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_track is null) return;
        var brass = MenuChromeTheme.BrassHi;
        var bounds = new Rect2(Vector2.Zero, Size);
        DrawRect(bounds, new Color(MenuChromeTheme.WellTop, .94f));
        DrawRect(bounds.Grow(-.5f), new Color(MenuChromeTheme.Brass, .70f), false, 1);
        var x = _track.Position.X;
        var y = Size.Y - 4;
        var span = _track.Size.X;
        DrawLine(new Vector2(x, y), new Vector2(x + span, y), MenuChromeTheme.JournalRule, 1);
        if (_length > 0)
        {
            var head = x + span * Math.Clamp((float)_second / _length, 0, 1);
            DrawLine(new Vector2(x, y), new Vector2(head, y), brass, 2);
            DrawCircle(new Vector2(head, y), 2.2f, brass, antialiased: true);
        }
    }

    private void DrawTransport(Button button)
    {
        var c = button.Size * .5f;
        var ink = MenuChromeTheme.BrassHi;
        if (button == _pause)
        {
            button.DrawCircle(c, 17, MenuChromeTheme.Brass, false, 1, true);
            if (!_paused)
            {
                foreach (var x in new[] { -5f, 2f })
                    button.DrawRect(new Rect2(c.X + x, c.Y - 6, 3, 12), ink);
                return;
            }
        }
        else
        {
            c.X -= 2;
            button.DrawRect(new Rect2(c.X + 8, c.Y - 7, 2, 14), ink);
        }
        button.DrawColoredPolygon(new[] { c + new Vector2(-4, -7), c + new Vector2(7, 0), c + new Vector2(-4, 7) }, ink);
    }
}
