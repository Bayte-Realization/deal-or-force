using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private readonly Dictionary<BudgetLine, LineEdit> _revenueFields = new();
        private VBoxContainer _revenue;
        private Button _revenueButton;

        private void BuildRevenue()
        {
            _revenueButton = AddButton(_countryFigures, "HistoryRevenue", "▸ " + Loc.Get("Income"), ToggleRevenue);
            _revenue = Column(_countryFigures);
            _revenue.Visible = false;
            _revenue.AddChild(Title(Sheet("revenue_hint"), 15, Ui.Colour("text.body_soft")));
            foreach (var line in ScenarioHistoryDraft.RevenueLines)
            {
                var row = Row(_revenue);
                var range = Percent(line.Minimum) + "–" + Loc.Format("fmt.percent", Percent(line.Maximum));
                var label = Title(_draft.RevenueName(line) + " · " + range, 15, Ui.Colour("text.body_soft"));
                label.Name = "HistoryRateLabel_" + line.Id;
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                label.VerticalAlignment = VerticalAlignment.Center;
                row.AddChild(label);
                var input = NumericInput(row, "HistoryRate_" + line.Id);
                input.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
                input.CustomMinimumSize = new Vector2(_touch ? 130 : 114, Height);
                _revenueFields.Add(line, input);
            }
            _revenueButton.Visible = _revenueFields.Count > 0;
        }

        private void ToggleRevenue()
        {
            if (_revenue.Visible && !ApplyFigures()) return;
            _revenue.Visible = !_revenue.Visible;
            _revenueButton.Text = (_revenue.Visible ? "▾ " : "▸ ") + Loc.Get("Income");
            if (_revenue.Visible)
                Callable.From(() => _sheet.EnsureControlVisible(_revenueFields.Values.Last())).CallDeferred();
        }

        private void FillRevenue(string tag)
        {
            var rates = tag is null ? null : _draft.CountryRevenue(tag);
            foreach (var (line, field) in _revenueFields)
            {
                var value = rates?.GetValueOrDefault(line.Id) ?? default;
                Fill(field, Percent(value.Local));
                field.PlaceholderText = Loc.Format("fmt.percent", Percent(value.Inherited ?? line.Default));
            }
        }

        private Dictionary<string, float?> RevenueEdits()
        {
            var edits = new Dictionary<string, float?>();
            foreach (var (line, field) in _revenueFields)
            {
                if (field.Text == _initial[field]) continue;
                if (string.IsNullOrWhiteSpace(field.Text)) { edits[line.Id] = null; continue; }
                var error = _draft.RevenueRangeError(line);
                var rate = ParseNumber(field, error) / 100f;
                if (rate is { } number && !ScenarioHistoryDraft.ValidRevenueRate(line, number))
                {
                    field.GrabFocus();
                    throw new InvalidDataException(error);
                }
                edits[line.Id] = rate;
            }
            return edits;
        }
    }
}
