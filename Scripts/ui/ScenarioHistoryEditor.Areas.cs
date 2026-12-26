using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private ScrollContainer _areas;
        private OptionButton _regions;
        private Button _undoArea, _redoArea;
        private Label _areaCountry, _preview;
        private LineEdit _population, _urban, _literacy, _industry, _infrastructure;
        private LineEdit _capital, _latitude, _longitude, _countrySearch;
        private readonly Dictionary<LineEdit, string> _areaBefore = new();
        private readonly Dictionary<LineEdit, string> _areaNames = new();
        private readonly Dictionary<string, string> _areaChoice = new();
        private Draft.Location _place;
        private Draft.Area _area;
        private string _lastChange;
        private static string AreaKey(string key) => Loc.Get("scenario.area." + key);

        private void BuildAreas()
        {
            _areas = new ScrollContainer
            {
                Name = "HistoryAreaBody", Visible = false, SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _rows.AddChild(_areas);
            if (!_draft.CanEditRegions) return;
            var body = Row(_areas);
            body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            body.AddThemeConstantOverride("separation", 18);
            BuildRegionColumn(Column(body));
            body.AddChild(new VSeparator());
            BuildCapitalColumn(Column(body));
        }

        private void BuildRegionColumn(Container panel)
        {
            _areaCountry = Heading(panel, "HistoryAreaCountry", AreaKey("tab"));
            _regions = Choices(panel, "HistoryAreaRegions");
            _regions.ItemSelected += index => ChooseRegion((int)index);
            var residents = Row(panel);
            _population = AreaField(residents, "Population", "population", true);
            _urban = AreaField(residents, "Urban", "urban");
            _literacy = AreaField(residents, "Literacy", "literacy");
            var works = Row(panel);
            _infrastructure = AreaField(works, "Roads", "infrastructure", true);
            _industry = AreaField(works, "Industry", "industry", true);
            var history = Row(panel);
            _undoArea = AddButton(history, "HistoryAreaUndo", AreaKey("undo"), () => Step(false));
            _redoArea = AddButton(history, "HistoryAreaRedo", AreaKey("redo"), () => Step(true));
            AddButton(history, "HistoryAreaSource", AreaKey("region_file"), () => AreaFile(false));
        }

        private void BuildCapitalColumn(Container panel)
        {
            Heading(panel, "HistoryCapitalHeading", AreaKey("capital"));
            _capital = Field(panel, "HistoryAreaCapital", AreaKey("capital"));
            Track(_capital, "capital");
            var coords = Row(panel);
            _latitude = AreaField(coords, "Latitude", "latitude");
            _longitude = AreaField(coords, "Longitude", "longitude");
            // Some mobile decimal keyboards omit the minus sign.
            _latitude.VirtualKeyboardType = _longitude.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Default;
            _preview = Title("", 15, Ui.Colour("text.body_soft"));
            _preview.Name = "HistoryAreaPreview";
            _preview.MaxLinesVisible = 4;
            panel.AddChild(_preview);
            AddButton(panel, "HistoryAreaCapitalSource", AreaKey("capital_file"), () => AreaFile(true));
        }

        private LineEdit AreaField(Container row, string suffix, string key, bool integer = false)
        {
            var column = Column(row);
            column.AddThemeConstantOverride("separation", 4);
            var label = Title(AreaKey(key), 15, Ui.Colour("text.body_soft"));
            label.MaxLinesVisible = 2;
            column.AddChild(label);
            var field = Field(column, "HistoryArea" + suffix, Sheet("automatic"));
            field.VirtualKeyboardType = integer ? LineEdit.VirtualKeyboardTypeEnum.Number :
                LineEdit.VirtualKeyboardTypeEnum.NumberDecimal;
            Track(field, key);
            return field;
        }

        private void Track(LineEdit field, string key)
        {
            field.AddThemeFontSizeOverride("font_size", Math.Max(Ui.Text(15),
                (int)Math.Ceiling((_touch ? 16f : 14f) / Math.Clamp(Ui.PixelScale(_rows), .5f, 4f))));
            _areaNames[field] = AreaKey(key);
            field.TextChanged += _ =>
            {
                if (_changing || !_areas.Visible) return;
                _lastChange = null;
                Refresh();
            };
            field.TextSubmitted += _ => Validate();
        }

        private bool PendingArea => _areas.Visible && _areaBefore.Any(pair => pair.Key.Text != pair.Value);

        private string Differences() => string.Join("  ·  ", _areaBefore.Where(pair => pair.Key.Text != pair.Value)
            .Select(pair => $"{_areaNames[pair.Key]} {Shown(pair.Value)} → {Shown(pair.Key.Text)}"));

        private static string Shown(string text) => string.IsNullOrWhiteSpace(text) ? "—" : text;

        private void RefreshArea()
        {
            if (!_areas.Visible) return;
            _undoArea.Disabled = !PendingArea && !_draft.CanUndoRegion;
            _redoArea.Disabled = PendingArea || !_draft.CanRedoRegion;
            var preview = PendingArea ? Differences() : _lastChange ?? AreaKey("preview");
            _preview.Text = _preview.TooltipText = preview;
        }
    }
}
