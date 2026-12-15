using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Each chart belongs to the selected region. Never interpolate a missing month
    // or mix the dispute's fixed baseline with the last six rolling observations.
    private sealed class RegionalIndicators
    {
        private readonly Label _before, _now, _delta, _memory, _trendTitle;
        private readonly Control _plot, _gauge;
        private float[] _points;
        private float _approval;
        private static Color Ink(float change) =>
            Ui.Colour(change > .0001f ? "state.positive" : change < -.0001f ? "state.warning" : "text.caption");

        internal RegionalIndicators(Container parent)
        {
            var row = new HBoxContainer { Name = "RegionalMeasures" };
            row.AddThemeConstantOverride("separation", 14);
            parent.AddChild(row);

            VBoxContainer Column(float weight)
            {
                var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = weight };
                column.AddThemeConstantOverride("separation", 4);
                row.AddChild(column);
                return column;
            }

            var employment = Column(.38f);
            CareersText(employment, "regional_ui.employment", "text.caption", 13);
            var pair = new HBoxContainer();
            employment.AddChild(pair);
            _before = CareersText(pair, "", "text.body_soft", 16);
            _before.Name = "RegionalEmploymentBefore";
            var arrow = CareersText(pair, "→", "text.accent");
            arrow.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            arrow.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            _now = CareersText(pair, "", "text.bright", 17);
            _now.Name = "RegionalEmploymentNow";
            _now.HorizontalAlignment = HorizontalAlignment.Right;
            _delta = CareersText(employment, "", "text.caption", 12);

            var trend = Column(.29f);
            _trendTitle = CareersText(trend, "regional_ui.history", "text.caption", 13);
            _plot = new Control
            {
                Name = "RegionalEmploymentTrend", CustomMinimumSize = new Vector2(0, 40),
                MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill
            };
            _plot.Draw += PaintEmployment;
            _plot.Resized += _plot.QueueRedraw;
            trend.AddChild(_plot);

            var opinion = Column(.33f);
            CareersText(opinion, "regional_ui.trust", "text.caption", 13);
            _memory = CareersText(opinion, "", "text.bright", 17);
            _memory.Name = "RegionalTrust";
            _gauge = new Control
            {
                Name = "RegionalTrustScale", CustomMinimumSize = new Vector2(0, 14),
                MouseFilter = MouseFilterEnum.Ignore
            };
            _gauge.Draw += PaintMemory;
            _gauge.Resized += _gauge.QueueRedraw;
            opinion.AddChild(_gauge);
            CareersText(opinion, "regional_ui.neutral", "text.caption", 12);
        }

        internal void Render(RegionalPoliticsView view)
        {
            _before.Text = Fmt.Percent(view.EmploymentBefore);
            _now.Text = Fmt.Percent(view.EmploymentNow);
            var difference = view.EmploymentNow - view.EmploymentBefore;
            _delta.Text = Loc.Format("regional_ui.delta", (difference * 100).ToString("+0.#;-0.#;0", Loc.Culture));
            _delta.AddThemeColorOverride("font_color", Ink(difference));
            _approval = Mathf.Clamp(view.Memory, -1, 1);
            _memory.Text = (_approval * 100f).ToString("+0;-0;0", Loc.Culture) + " / 100";
            _memory.AddThemeColorOverride("font_color", Ink(_approval));
            _gauge.QueueRedraw();

            _points = view.EmploymentHistory;
            _plot.Visible = _points is { Length: > 1 };
            _trendTitle.Text = _plot.Visible
                ? Loc.Format("regional_ui.months", _points.Length) : Loc.Get("regional_ui.history");
            _plot.QueueRedraw();
        }

        private void PaintEmployment()
        {
            if (_points is not { Length: > 1 } || _plot.Size.X < 12f || _plot.Size.Y < 12f) return;
            float low = 1, high = 0;
            foreach (var point in _points)
            {
                low = Mathf.Min(low, point);
                high = Mathf.Max(high, point);
            }
            // Keep at least a five percentage-point range so rounding noise never
            // looks like a collapse. The start/current figures carry the absolute scale.
            float mid = (low + high) / 2f, span = Mathf.Max(.05f, high - low);
            var width = _plot.Size.X - 10;
            var height = _plot.Size.Y - 10;
            var ink = Ink(_points[^1] - _points[0]);
            var grid = Ui.Colour("text.caption", .22f);
            var previous = Vector2.Zero;
            for (int i = 0; i < _points.Length; i++)
            {
                float x = 5f + width * i / (_points.Length - 1);
                var p = new Vector2(x, 5f + height * (.5f - (_points[i] - mid) / span));
                _plot.DrawLine(new Vector2(x, 1), new Vector2(x, height + 9), grid);
                if (i > 0) _plot.DrawLine(previous, p, ink, 2f, true);
                bool latest = i == _points.Length - 1;
                _plot.DrawCircle(p, latest ? 4f : 2.5f, latest ? Ui.Colour("text.bright") : ink);
                previous = p;
            }
        }

        private void PaintMemory()
        {
            var middle = _gauge.Size.X * .5f;
            float fill = middle * _approval;
            _gauge.DrawRect(new Rect2(0, 4, _gauge.Size.X, 6), Ui.Colour("text.caption", .18f));
            _gauge.DrawRect(new Rect2(middle + Mathf.Min(0, fill), 4, Mathf.Abs(fill), 6), Ink(_approval));
            _gauge.DrawLine(new Vector2(middle, 0), new Vector2(middle, 14), Ui.Colour("text.caption"), 1.5f);
        }
    }
}
