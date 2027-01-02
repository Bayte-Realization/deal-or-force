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
    private int _fontRevision, _localisationRevision;
    private Label _grip;
    private Control _article, _answers;
    private string _mastheadToken;
    private Rect2 _masthead;
    internal Rect2 Masthead => _masthead.HasArea() && _paper.IsVisibleInTree()
        ? _paper.GetGlobalTransform() * _masthead : default;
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

    internal void IncludeArticle(Label grip, Control article, Control answers)
    {
        Include(grip, Type.Ink);
        _grip = grip;
        _article = article;
        _answers = answers;
        grip.Resized += _paper.QueueRedraw;
        article.Resized += _paper.QueueRedraw;
        article.VisibilityChanged += _paper.QueueRedraw;
    }

    internal void Present(string originalEra, CampaignEventDefinition story = null)
    {
        var token = DispatchPrintStyle.MastheadToken(story);
        if (_mastheadToken != token) _paper.QueueRedraw();
        _mastheadToken = token;
        _era = originalEra;
        Repaint();
    }

    internal void Repaint()
    {
        if (!GodotObject.IsInstanceValid(_panel)) return;
        var print = DispatchPrintStyle.Current(_era);
        if (IsCurrent(print)) return;
        _localisationRevision = Loc.Revision;
        bool wasStyled = Print.Styled;
        Print = print;
        _language = Loc.Language;
        _fontRevision = PresentationFonts.Revision;
        if (!print.Styled && !wasStyled) return;
        _paper.Visible = print.Styled;
        if (print.Styled) ApplyPaper(print);
        foreach (var caption in _copy)
        {
            if (print.Styled) StyleCaption(caption, print);
            else RestoreCaption(caption);
        }
    }

    private bool IsCurrent(in DispatchPrintStyle print) =>
        print == Print && _fontRevision == PresentationFonts.Revision &&
        _language == Loc.Language && _localisationRevision == Loc.Revision;

    private void ApplyPaper(in DispatchPrintStyle print)
    {
        _paperColour = new Color(print.Paper);
        Ink = new Color(print.Ink);
        Accent = new Color(print.Accent);
        _rule = new Color(print.Rule);
        _paper.QueueRedraw();
    }

    private static void RestoreCaption(Caption caption)
    {
        var label = caption.Node;
        label.Uppercase = caption.Uppercase;
        label.AddThemeColorOverride("font_color", caption.Colour);
        if (caption.Face is null) label.RemoveThemeFontOverride("font");
        else label.AddThemeFontOverride("font", caption.Face);
    }

    private void StyleCaption(Caption caption, in DispatchPrintStyle print)
    {
        var label = caption.Node;
        label.AddThemeColorOverride("font_color", caption.Role switch
        {
            Type.Heading or Type.Accent => Accent,
            Type.Relationship => LegibleRelationship(caption.Colour),
            _ => Ink
        });
        if (caption.Role == Type.Heading)
        {
            // Only an article heading may grow to a second line. Compact news and
            // the handles, costs and deadlines keep their original casing and rhythm.
            label.Uppercase = print.Capitals;
            label.AddThemeFontOverride("font", print.Capitals ? Ui.Tracked(print.HeadingFace) :
                PresentationFonts.For(print.HeadingFace));
        }
        else if (caption.Role is Type.Headline or Type.Body)
            label.AddThemeFontOverride("font",
                PresentationFonts.For(caption.Role == Type.Headline ? print.HeadingFace : print.BodyFace));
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

    private void DrawBroadsheet(in Page page)
    {
        var edge = page.Edge;
        _paper.DrawRect(edge, _rule, false, 1);
        if (page.Tight) return;
        // A heavy rule paired with a hairline, like the head and foot of a printed column.
        var left = edge.Position.X;
        var right = edge.End.X;
        _paper.DrawLine(new(left, edge.Position.Y + 1), new(right, edge.Position.Y + 1), Ink, 3);
        _paper.DrawLine(new(left, edge.Position.Y + 5), new(right, edge.Position.Y + 5), Ink);
        _paper.DrawLine(new(left, edge.End.Y - 4), new(right, edge.End.Y - 4), Ink);
        _paper.DrawLine(new(left, edge.End.Y - 1), new(right, edge.End.Y - 1), Ink, 2);
        if (_mastheadToken is null || _grip?.IsVisibleInTree() != true) return;

        var local = _paper.GetGlobalTransform().AffineInverse();
        var handle = local * _grip.GetGlobalRect();
        // Keep the width of the handle, but centre type and rules over the full header row.
        // On touch the minimize button is taller than the text beside it.
        var row = local * _grip.GetParent<Control>().GetGlobalRect();
        var header = new Rect2(handle.Position.X, row.Position.Y, handle.Size.X, row.Size.Y);
        if (_article.IsVisibleInTree() && _answers.IsVisibleInTree())
            DrawArticleRules(local * _article.GetGlobalRect(), local * _answers.GetGlobalRect(), header.End.Y);
        DrawMasthead(header, edge.GetCenter().X);
    }

    private void DrawArticleRules(Rect2 story, Rect2 reply, float headerBottom)
    {
        var top = Math.Min(story.Position.Y, reply.Position.Y);
        if (top - headerBottom >= 6)
        {
            float y = MathF.Floor((top + headerBottom) * .5f) + .5f;
            _paper.DrawLine(new(Math.Min(story.Position.X, reply.Position.X), y),
                new(Math.Max(story.End.X, reply.End.X), y), Ink);
        }
        // Only in the empty gutter between side-by-side columns. On a narrow
        // phone the story sits above the answers and needs no vertical line.
        if (story.Position.X > reply.Position.X) (story, reply) = (reply, story);
        if (reply.Position.X - story.End.X >= 8)
        {
            float x = MathF.Floor((reply.Position.X + story.End.X) * .5f) + .5f;
            _paper.DrawLine(new(x, top), new(x, Math.Min(story.End.Y, reply.End.Y)), _rule);
        }
    }

    private void DrawMasthead(Rect2 header, float centre)
    {
        // The drag hint, deadline and minimize control take priority over the masthead.
        string title = Loc.TextIn(Loc.Language, $"dispatch.{Print.Id}.{_mastheadToken}");
        if (!CanShareHeader(title)) return;
        var hintSize = _grip.GetThemeFontSize("font_size");
        float start = MathF.Ceiling(header.Position.X + GripWidth(hintSize) + hintSize);
        float end = MathF.Floor(header.End.X - 8);
        var font = PresentationFonts.For(Print.HeadingFace);
        int size = (int)MathF.Round(hintSize * 1.55f);
        if (font.GetHeight(size) > header.Size.Y)
            size = (int)MathF.Floor(size * header.Size.Y / font.GetHeight(size));
        if (size < Math.Max(14, hintSize)) return;
        var text = font.GetStringSize(title, fontSize: size).Ceil();
        if (text.X <= 0 || text.Y > header.Size.Y) return;
        if (text.X + 48f > end - start) return;
        float x = MathF.Round(Math.Clamp(centre - text.X * .5f, start + 24f, end - 24f - text.X));
        float y = MathF.Round(header.GetCenter().Y - text.Y * .5f);
        _paper.DrawString(font, new(x, y + font.GetAscent(size)), title, fontSize: size, modulate: Ink);
        _masthead = new Rect2(new Vector2(x, y), text);
        float mid = MathF.Floor(header.GetCenter().Y) + .5f;
        _paper.DrawLine(new(start, mid), new(x - 10, mid), _rule);
        _paper.DrawLine(new(x + text.X + 10, mid), new(end, mid), _rule);
    }

    private bool CanShareHeader(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        if (title.Contains('\n') || title.Contains('\r')) return false;
        return _grip.GetLineCount() == 1 && _grip.HorizontalAlignment == HorizontalAlignment.Left && !_grip.IsLayoutRtl();
    }

    private float GripWidth(int hintSize)
    {
        var hint = _grip.Uppercase ? _grip.Text.ToUpper(Loc.Culture) : _grip.Text;
        return _grip.GetThemeFont("font").GetStringSize(hint, fontSize: hintSize).X;
    }

    // A classic clipping can have a single pixel of padding. Keep the
    // ornament outside the text, even when there is no country flag.
    private readonly struct Page
    {
        internal readonly Rect2 Sheet, Edge;
        internal readonly bool Tight;
        internal readonly float Reach;

        internal Page(Vector2 offset, Vector2 size)
        {
            Sheet = new Rect2(-offset, size);
            bool small = size.Y < 220f;
            Tight = small && offset.Y < 7f;
            Edge = Sheet.Grow(Tight ? -.5f : -2.5f);
            Reach = small ? 14f : 30f;
        }
    }

    private void Draw()
    {
        _masthead = default;
        if (!Print.Styled) return;
        if (_panel.Size.X < 20 || _panel.Size.Y < 20) return;
        var page = new Page(_paper.Position, _panel.Size);
        _paper.DrawRect(page.Sheet, _paperColour);
        switch (Print.Frame)
        {
            case 4: DrawBroadsheet(page); break;
            case 1: DrawLetterpress(page); break;
            case 2: DrawCable(page); break;
            default: DrawGazette(page); break;
        }
    }

    private void DrawLetterpress(in Page page)
    {
        // A letterpress rule with small diamond stops on the long edges.
        var edge = page.Edge;
        _paper.DrawRect(edge, _rule, false, 1);
        if (page.Tight) return;
        ReadOnlySpan<float> rules = [edge.Position.Y + 3f, edge.End.Y - 3f];
        foreach (float y in rules)
        {
            var middle = new Vector2(edge.GetCenter().X, y);
            _paper.DrawLine(new(edge.Position.X + 3, y), middle + Vector2.Left * 6, _rule);
            _paper.DrawLine(middle + Vector2.Right * 6, new(edge.End.X - 3, y), _rule);
            _paper.DrawColoredPolygon(new[] { middle + Vector2.Left * 4, middle + Vector2.Up * 2,
                middle + Vector2.Right * 4, middle + Vector2.Down * 2 }, Accent);
        }
    }

    private void DrawCable(in Page page)
    {
        // A cable's square registration marks and continuous binding strip.
        var start = page.Edge.Position;
        var end = page.Edge.End;
        var reach = page.Reach;
        _paper.DrawRect(new(page.Sheet.Position, new(page.Tight ? 1 : 4, page.Sheet.Size.Y)), Accent);
        _paper.DrawLine(new(start.X + 5, start.Y), new(end.X, start.Y), _rule);
        _paper.DrawLine(new(start.X + 5, end.Y), end, _rule);
        ReadOnlySpan<float> rules = [start.Y, end.Y];
        foreach (float y in rules)
        {
            _paper.DrawLine(new(end.X - reach, y), new(end.X, y), Accent, 2);
            _paper.DrawLine(new(end.X, y), new(end.X, y + (y == start.Y ? reach : -reach)), Accent, 2);
        }
    }

    private void DrawGazette(in Page page)
    {
        // The gazette's clipped corners leave the same inset as the other frames.
        var start = page.Edge.Position;
        var end = page.Edge.End;
        float cut = page.Tight ? 2f : 7f;
        _paper.DrawPolyline(new[] { start + Vector2.Right * cut, new Vector2(end.X - cut, start.Y),
            new(end.X, start.Y + cut), end + Vector2.Up * cut, end + Vector2.Left * cut,
            new(start.X + cut, end.Y), new(start.X, end.Y - cut), start + Vector2.Down * cut,
            start + Vector2.Right * cut }, _rule, 1.5f, true);
        if (page.Tight) return;
        var reach = page.Reach;
        ReadOnlySpan<float> rules = [start.Y + 3, end.Y - 3];
        foreach (float y in rules)
            _paper.DrawLine(new(start.X + reach, y), new(end.X - reach, y), Accent, 2);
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
        PaintDispatchButtons();
        _newsPinIcon.Modulate = _newsPacer.IsPinned ? NewsInk : NewsAccent;
        if (_newsCloseBtn?.GetChildCount() > 0 && _newsCloseBtn.GetChild(0) is TextureRect icon)
            icon.Modulate = NewsInk;
        _newsTimerRule.QueueRedraw();
    }
}
