using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// A paint layer behind a dispatch's existing content. It contributes no minimum size,
/// focus stop or input target. The paper reaches the frame even when the underlying
/// panel came from a nine-slice with its own margins.
/// </summary>
internal sealed class DispatchPrintView
{
    internal enum Type { Heading, Headline, Body, Ink, Accent, Relationship }
    private sealed record Caption(Label Node, Type Role, Color Colour, Font Face, bool Uppercase);

    private readonly PanelContainer _panel;
    private readonly Control _paper;
    private readonly List<Caption> _copy = new();
    private string _era = "";
    private int _fontRevision;
    private string _language = "";
    private Color _paperColour, _rule;
    internal Color Ink { get; private set; }
    internal Color Accent { get; private set; }
    internal DispatchPrintStyle Print { get; private set; }

    internal DispatchPrintView(PanelContainer panel)
    {
        _panel = panel;
        _paper = new Control
        {
            Name = "DispatchPaper", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            FocusMode = Control.FocusModeEnum.None, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        panel.AddChild(_paper);
        _paper.Draw += Draw;
        _paper.Resized += _paper.QueueRedraw;
        panel.Resized += _paper.QueueRedraw;
    }

    internal void Include(Label label, Type role)
    {
        var face = label.HasThemeFontOverride("font") ? label.GetThemeFont("font") : null;
        _copy.Add(new(label, role, label.GetThemeColor("font_color"), face, label.Uppercase));
    }

    internal void Present(string originalEra)
    {
        _era = originalEra;
        Repaint();
    }

    internal void Repaint()
    {
        if (!GodotObject.IsInstanceValid(_panel)) return;
        var print = DispatchPrintStyle.Current(_era);
        if (print == Print && _fontRevision == PresentationFonts.Revision && _language == Loc.Language) return;
        bool restore = Print.Styled && !print.Styled;
        Print = print;
        _language = Loc.Language;
        _fontRevision = PresentationFonts.Revision;
        if (!print.Styled && !restore) return;
        _paper.Visible = print.Styled;
        if (print.Styled)
        {
            _paperColour = new Color(print.Paper);
            Ink = new Color(print.Ink);
            Accent = new Color(print.Accent);
            _rule = new Color(print.Rule);
            _paper.QueueRedraw();
        }
        foreach (var caption in _copy)
        {
            var label = caption.Node;
            if (restore)
            {
                label.Uppercase = caption.Uppercase;
                label.AddThemeColorOverride("font_color", caption.Colour);
                if (caption.Face is null) label.RemoveThemeFontOverride("font");
                else label.AddThemeFontOverride("font", caption.Face);
                continue;
            }

            var role = caption.Role;
            label.AddThemeColorOverride("font_color", role switch
            {
                Type.Heading or Type.Accent => Accent,
                Type.Relationship => LegibleRelationship(caption.Colour),
                _ => Ink
            });
            if (role == Type.Heading)
            {
                // Only an article heading may grow to a second line. Compact news and
                // the handles, costs and deadlines keep their original casing and rhythm.
                label.Uppercase = print.Capitals;
                label.AddThemeFontOverride("font", print.Capitals ? Ui.Tracked(print.HeadingFace) :
                    PresentationFonts.For(print.HeadingFace));
            }
            else if (role is Type.Headline or Type.Body)
                label.AddThemeFontOverride("font",
                    PresentationFonts.For(role == Type.Headline ? print.HeadingFace : print.BodyFace));
        }
    }

    private Color LegibleRelationship(Color colour)
    {
        // Keep the relationship cue even on light paper. Mix only as much of the
        // printed ink into the original theme colour as is needed for contrast.
        colour.A = 1;
        for (int step = 0; step < 10; ++step)
        {
            var sample = colour.Lerp(Ink, step / 10f);
            if (Print.Legible("#" + sample.ToHtml(false))) return sample;
        }
        return Ink;
    }

    private void Draw()
    {
        if (!Print.Styled || _panel.Size.X < 20 || _panel.Size.Y < 20) return;
        var sheet = new Rect2(-_paper.Position, _panel.Size);
        _paper.DrawRect(sheet, _paperColour);
        // A classic clipping can have a single pixel of padding. Keep the
        // ornament outside the text, even when there is no country flag.
        bool small = sheet.Size.Y < 220f;
        bool tight = small && _paper.Position.Y < 7f;
        var edge = sheet.Grow(tight ? -.5f : -2.5f);
        var start = edge.Position;
        var end = edge.End;
        float reach = small ? 14f : 30f;

        if (Print.Frame == 1)
        {
            // A letterpress rule with small diamond stops on the long edges.
            _paper.DrawRect(edge, _rule, false, 1);
            if (tight) return;
            foreach (float y in new[] { start.Y + 3f, end.Y - 3f })
            {
                var middle = new Vector2(edge.GetCenter().X, y);
                _paper.DrawLine(new(start.X + 3, y), middle + Vector2.Left * 6, _rule);
                _paper.DrawLine(middle + Vector2.Right * 6, new(end.X - 3, y), _rule);
                _paper.DrawColoredPolygon(new[] { middle + Vector2.Left * 4, middle + Vector2.Up * 2,
                    middle + Vector2.Right * 4, middle + Vector2.Down * 2 }, Accent);
            }
        }
        else if (Print.Frame == 2)
        {
            // A cable's square registration marks and continuous binding strip.
            _paper.DrawRect(new(sheet.Position, new(tight ? 1 : 4, sheet.Size.Y)), Accent);
            _paper.DrawLine(new(start.X + 5, start.Y), new(end.X, start.Y), _rule);
            _paper.DrawLine(new(start.X + 5, end.Y), end, _rule);
            foreach (float y in new[] { start.Y, end.Y })
            {
                _paper.DrawLine(new(end.X - reach, y), new(end.X, y), Accent, 2);
                _paper.DrawLine(new(end.X, y), new(end.X, y + (y == start.Y ? reach : -reach)), Accent, 2);
            }
        }
        else
        {
            // The gazette's clipped corners leave the same inset as the other frames.
            float cut = tight ? 2f : 7f;
            _paper.DrawPolyline(new[] { start + Vector2.Right * cut, new Vector2(end.X - cut, start.Y),
                new(end.X, start.Y + cut), end + Vector2.Up * cut, end + Vector2.Left * cut,
                new(start.X + cut, end.Y), new(start.X, end.Y - cut), start + Vector2.Down * cut,
                start + Vector2.Right * cut }, _rule, 1.5f, true);
            if (tight) return;
            foreach (float y in new[] { start.Y + 3, end.Y - 3 })
                _paper.DrawLine(new(start.X + reach, y), new(end.X - reach, y), Accent, 2);
        }
    }
}

public partial class DealOrForceGame
{
    private DispatchPrintView _eventPrint;
    private readonly HashSet<DispatchPrintView> _headlinePrints = new();

    private void RefreshDispatchPrints()
    {
        _eventPrint?.Repaint();
        foreach (var headline in _headlinePrints) headline.Repaint();
        _shell?.Alerts.RefreshDispatchPrint();
    }
}

internal sealed partial class ShellAlertColumnView
{
    private DispatchPrintView _newsPrint;
    private Color NewsInk => _newsPrint?.Print.Styled == true ? _newsPrint.Ink : Ui.Colour("shell.ink");
    private Color NewsAccent => _newsPrint?.Print.Styled == true ? _newsPrint.Accent : Ui.Colour("shell.ink_muted");

    internal void RefreshDispatchPrint()
    {
        if (_newsPrint is null || !GodotObject.IsInstanceValid(_newsCard)) return;
        _newsPrint.Repaint();
        PaintNewsControls();
    }

    private void PaintNewsControls()
    {
        _newsPinIcon.Modulate = _newsPacer.IsPinned ? NewsInk : NewsAccent;
        if (_newsCloseBtn?.GetChildCount() > 0 && _newsCloseBtn.GetChild(0) is TextureRect icon)
            icon.Modulate = NewsInk;
        _newsTimerRule.QueueRedraw();
    }
}
