// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Scale drawing in the order book. The coloured marks count hulls already available on commissioning.</summary>
internal sealed partial class ShipyardPlate : Control
{
    private string _design;
    private int _ready, _ships;
    private Color _paper, _brass, _wash, _ink;

    internal void Present(string design, FleetQuote quote)
    {
        var order = (design, quote.Ready, quote.Ready + quote.Ordered);
        if ((_design, _ready, _ships) == order) return;
        (_design, _ready, _ships) = order;
        QueueRedraw();
    }

    public override void _Draw()
    {
        _paper = Ui.Colour("shell.paper", .94f);
        _brass = Ui.Colour("shell.brass_hi");
        _wash = Ui.Colour("shell.paper", .17f);
        _ink = Ui.Colour("surface.panel");
        var scale = Mathf.Min(Size.X / 388f, Size.Y / 170f);
        if (scale < .1f) return;
        DrawRect(new Rect2(Vector2.Zero, Size), _ink);
        DrawSetTransform((Size - new Vector2(388, 170) * scale) * .5f, 0, Vector2.One * scale);
        Grid();
        switch (_design)
        {
            case "yards.sail": Galleon(); break;
            case "yards.steam": Paddler(); break;
            case "yards.steel": Armoured(); break;
            default: Cruiser(); break;
        }
        Waterline();
        DrawSetTransform(Vector2.Zero, 0, Vector2.One);
    }

    private void Grid()
    {
        for (int x = 14; x < 385; x += 20) Rule(new(x, 8), new(x, 143), .22f);
        for (int y = 16; y <= 136; y += 20) Rule(new(14, y), new(374, y), .22f);
        foreach (int side in new[] { -1, 1 })
        {
            int edge = 194 + side * 177;
            DrawLine(new(edge, 9), new(edge, 21), _brass, 1, true);
            DrawLine(new(edge, 9), new(edge - side * 13, 9), _brass, 1, true);
        }
    }

    private void Waterline()
    {
        DrawLine(new(19, 136), new(369, 136), _brass, 1.6f, true);
        for (int x = 24; x < 371; x += 10)
            DrawLine(new(x, 136), new(x, x % 50 == 24 ? 143 : 139), _paper, 1, true);
        float spacing = Mathf.Min(46f, 340f / Mathf.Max(1, _ships));
        var left = (388f - _ships * spacing) * .5f;
        for (int i = 0; i < _ships; i++)
        {
            var bounds = new Rect2(left + i * spacing + 1.5f, 153, spacing - 3, 5);
            DrawRect(bounds, i < _ready ? _brass : _wash);
            DrawRect(bounds, i < _ready ? _brass : _paper, false, .65f);
        }
    }

    private void Rule(Vector2 from, Vector2 to, float weight = .68f) =>
        DrawLine(from, to, new Color(_paper, weight), .85f, true);

    private void Panel(params Vector2[] outline)
    {
        DrawColoredPolygon(outline, _ink);
        DrawColoredPolygon(outline, _wash);
        DrawPolyline(outline, _paper, 1.15f, true);
        DrawLine(outline[^1], outline[0], _paper, 1.15f, true);
    }

    private void Galleon()
    {
        Panel(new(64, 92), new(100, 92), new(125, 108), new(238, 110), new(263, 102),
            new(304, 102), new(295, 119), new(266, 136), new(92, 136), new(76, 128));
        DrawPolyline(new Vector2[] { new(65, 99), new(118, 115), new(192, 119), new(269, 115), new(301, 108) }, _brass, 1.65f, true);
        Rule(new(274, 110), new(353, 74));
        Rule(new(345, 79), new(255, 40));
        Panel(new(297, 94), new(329, 84), new(308, 110));
        Panel(new(50, 43), new(110, 93), new(143, 95));
        Mast(new(107, 40), 26);
        Mast(new(188, 12), 42);
        Mast(new(255, 28), 33);
        Lights(new(95, 124), 17);
    }

    private void Mast(Vector2 peak, float span)
    {
        var (x, top) = (peak.X, peak.Y);
        var foot = new Vector2(x, 108);
        Rule(new(x, top), foot, 1f);
        Rule(new(x, top + 8), new(x + span + 21, 105));
        Rule(new(x, top + 8), new(x - span - 10, 106));
        DrawLine(new(x, top), new(x - 19, top + 3), _brass, 3f, true);
        float middle = top + (108 - top) * 5 / 12;
        Canvas(new Rect2(x - span * .72f, top + 13, span * 1.44f, middle - top - 13));
        Canvas(new Rect2(x - span, middle + 4, span * 2f, 93 - middle));
    }

    private void Canvas(Rect2 field)
    {
        var (x, y) = (field.GetCenter().X, field.Position.Y);
        var (bottom, half) = (field.End.Y, field.Size.X * .5f);
        Rule(new(x - half - 5, y), new(x + half + 5, y), 1f);
        Panel(new(x - half, y), new(x + half, y), new(x + half - 2, (y + bottom) / 2),
            new(x + half + 3, bottom), new(x, bottom - 4), new(x - half + 4, bottom));
        for (int i = -1; i <= 1; i++) Rule(new(x + i * half * .5f, y), new(x + i * half * .5f - 2, bottom - 4), .45f);
    }

    private void Paddler()
    {
        Hull();
        Mast(new(99, 31), 33);
        Mast(new(266, 24), 37);
        Stack(new(166, 49));
        Stack(new(198, 49));
        var hub = new Vector2(189, 121);
        DrawCircle(hub, 28, _ink);
        DrawArc(hub, 27, -Mathf.Pi, 0, 40, _paper, 2, true);
        DrawArc(hub, 20, -Mathf.Pi, 0, 40, _brass, 1.5f, true);
        for (int i = 0; i <= 12; i++)
            Rule(hub, hub + Vector2.Left.Rotated(Mathf.Pi * i / 12f) * 25);
        DrawCircle(hub, 4, _brass);
    }

    private void Hull()
    {
        Panel(new(31, 102), new(97, 106), new(259, 106), new(353, 98),
            new(332, 136), new(71, 136), new(40, 120));
        Rule(new(42, 116), new(341, 113));
        Lights(new(67, 123), 23);
    }

    private void Lights(Vector2 first, int count)
    {
        for (int i = 0; i < count; ++i)
            DrawRect(new Rect2(first + Vector2.Right * (11 * i), new Vector2(4, 3)), _brass);
    }

    private void Stack(Vector2 top)
    {
        var (x, y) = (top.X, top.Y);
        Panel(new(x - 11, 104), new(x - 16, y), new(x, y), new(x + 5, 104));
        DrawLine(new(x - 17, y + 6), new(x + 1, y + 6), _brass, 3, true);
    }

    private void Armoured()
    {
        Hull();
        Stack(new(158, 53));
        Stack(new(196, 53));
        Tower(new(111, 32));
        Tower(new(235, 21));
        Panel(new(96, 106), new(94, 88), new(263, 88), new(270, 105));
        Turret(new(282, 102), 1);
        Turret(new(79, 104), -1);
        Lights(new(111, 94), 13);
    }

    private void Cruiser()
    {
        Hull();
        Panel(new(61, 105), new(74, 86), new(145, 86), new(152, 74), new(211, 74),
            new(220, 57), new(265, 57), new(276, 103));
        Panel(new(143, 85), new(153, 55), new(187, 55), new(195, 86));
        Tower(new(232, 15));
        DrawLine(new(220, 64), new(260, 64), _brass, 4, true);
        Lights(new(84, 94), 7);
        Turret(new(304, 101), 1);
    }

    private void Tower(Vector2 top)
    {
        var (x, y) = (top.X, top.Y);
        Rule(new(x, y), new(x - 17, 91));
        Rule(new(x, y), new(x + 15, 91));
        Rule(new(x - 20, y + 15), new(x + 20, y + 15));
        DrawLine(new(x, y), new(x, 88), _paper, 2, true);
        DrawRect(new Rect2(x - 8, y + 31, 16, 5), _brass);
    }

    private void Turret(Vector2 basePoint, int side)
    {
        var (x, y) = (basePoint.X, basePoint.Y);
        Panel(new(x - 13, y), new(x - 8, y - 10), new(x + 9, y - 10), new(x + 13, y));
        DrawLine(new(x, y - 6), new(x + side * 35, y - 12), _paper, 2.5f, true);
    }
}
