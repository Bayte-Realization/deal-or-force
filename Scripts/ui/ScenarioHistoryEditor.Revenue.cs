using System.Collections.Generic;
using System.IO;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private readonly Dictionary<BudgetLine, LineEdit> _revenueFields = new();
        private VBoxContainer _revenue, _relationsPanel;
        private Button _revenueButton;

        private void BuildRevenue(VBoxContainer panel)
        {
            _revenue = panel;
            _revenue.Visible = false;
            Heading(_revenue, "HistoryRevenueHeading", Loc.Get("Income"));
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
            ShowRevenue(false);
        }

        private void ToggleRevenue()
        {
            if (_revenue.Visible && !ApplyFigures()) return;
            ShowRevenue(!_revenue.Visible);
            _sheet.ScrollVertical = 0;
            Refresh();
        }

        private void ShowRevenue(bool show)
        {
            _revenue.Visible = show;
            _relationsPanel.Visible = !show;
            _revenueButton.Text = "▸ " + Loc.Get(show ? "Diplomacy" : "Income");
        }

        private void FillRevenue(string tag)
        {
            _revenueButton.Visible = tag is not null && _revenueFields.Count > 0;
            if (!_revenueButton.Visible) ShowRevenue(false);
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
