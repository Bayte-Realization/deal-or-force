using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using DealOrForce.Simulation;
using Godot;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private ScrollContainer _sheet;
        private OptionButton _country, _other, _kind;
        private Label _actor, _relation, _pair;
        private LineEdit _cash, _debt, _tax, _army, _linkName;
        private Button _seat, _add, _remove, _open;
        private string _tag = "", _partner = "";
        private readonly Dictionary<string, string> _labels = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<LineEdit, string> _initial = new();
        private ScenarioHistoryDraft.Link _link;

        private static string Sheet(string key) => Loc.Get("scenario.sheet." + key);
        private static string Caption(Kind kind) => Sheet(kind.ToString().ToLowerInvariant());

        private static VBoxContainer Column(Container parent)
        {
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            column.AddThemeConstantOverride("separation", 8);
            parent.AddChild(column);
            return column;
        }

        private static Label Heading(Container parent, string name, string text)
        {
            var label = Title(text, 18, Ui.Colour("text.accent"));
            label.Name = name;
            parent.AddChild(label);
            return label;
        }

        private void BuildSheet()
        {
            _sheet = new ScrollContainer
            {
                Name = "HistorySheetBody", SizeFlagsVertical = SizeFlags.ExpandFill, Visible = false,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _rows.AddChild(_sheet);
            var body = Row(_sheet);
            body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            body.AddThemeConstantOverride("separation", 18);
            BuildCountry(Column(body));
            body.AddChild(new VSeparator());
            _relationsPanel = Column(body);
            BuildDiplomacy(_relationsPanel);
            BuildRevenue(Column(body));
        }

        private LineEdit NumberField(Container row, string name, string title)
        {
            var column = Column(row);
            column.AddThemeConstantOverride("separation", 4);
            var label = Title(Sheet(title), 15, Ui.Colour("text.body_soft"));
            column.AddChild(label);
            return NumericInput(column, name);
        }

        private LineEdit NumericInput(Container parent, string name)
        {
            var field = Field(parent, name, Sheet("automatic"));
            field.AddThemeFontSizeOverride("font_size", Math.Max(Ui.Text(15),
                (int)Math.Ceiling((_touch ? 16f : 14f) / Math.Clamp(Ui.PixelScale(_rows), .5f, 4f))));
            field.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.NumberDecimal;
            field.TextChanged += _ => Refresh();
            field.TextSubmitted += _ => Validate();
            _initial[field] = "";
            return field;
        }

        private void BuildCountry(VBoxContainer panel)
        {
            var header = Row(panel);
            _actor = Heading(header, "HistorySheetActor", Sheet("tab"));
            _actor.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _actor.SizeFlagsStretchRatio = 1.8f;
            _actor.VerticalAlignment = VerticalAlignment.Center;
            _revenueButton = AddButton(header, "HistoryRevenue", "", ToggleRevenue);
            _country = CountryPicker(panel, "Country", ChangeCountry);
            BuildPartyInfo(panel);
            _countryFigures = Column(panel);
            var first = Row(_countryFigures);
            _cash = NumberField(first, "HistorySheetCash", "balance");
            _debt = NumberField(first, "HistorySheetDebt", "debt");
            var second = Row(_countryFigures);
            _tax = NumberField(second, "HistorySheetTax", "tax");
            _army = NumberField(second, "HistorySheetArmy", "army");
            _army.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number;
            var actions = Row(_countryFigures);
            _seat = AddButton(actions, "HistorySheetSeat", Sheet("make_player"), () => ApplyFigures(true));
            if (_draft.CanEditRegions) AddButton(actions, "HistoryRegions", AreaKey("tab"), ShowAreas);
        }

        private void BuildDiplomacy(VBoxContainer panel)
        {
            _pair = Heading(panel, "HistorySheetPair", Sheet("links"));
            _other = CountryPicker(panel, "Partner", ChangePartner);
            var terms = Row(panel);
            _kind = Choices(terms, "HistorySheetKind");
            foreach (var kind in Enum.GetValues<Kind>()) _kind.AddItem(Caption(kind), (int)kind);
            _patronIndex = _kind.ItemCount;
            _kind.AddItem(Loc.Get("scenario.patron.mode"));
            _kind.ItemSelected += _ => RefreshLink();
            _linkName = Field(terms, "HistorySheetTitle", Sheet("link_name"));
            _relation = Title("", 15, Ui.Colour("text.body_soft"));
            _relation.Name = "HistorySheetRelation";
            _relation.CustomMinimumSize = new Vector2(0, Height);
            _relation.VerticalAlignment = VerticalAlignment.Center;
            _relation.MaxLinesVisible = 3;
            panel.AddChild(_relation);
            var buttons = Row(panel);
            _add = AddButton(buttons, "HistorySheetAdd", Sheet("add"), () => ChangeLink(true));
            _editTie = AddButton(buttons, "HistorySheetEdit", Tie("edit"), EditSelectedTie);
            _remove = AddButton(buttons, "HistorySheetRemove", Sheet("remove"), () => ChangeLink(false));
            _open = AddButton(buttons, "HistorySheetFile", Sheet("source"), ShowLink);
            _related = Choices(panel, "HistorySheetExisting");
            _related.ItemSelected += index => ExistingTie((int)index);
            _related.TooltipText = Sheet("link_hint");
        }

        private OptionButton CountryPicker(Container column, string suffix, Func<string, bool> change)
        {
            var row = Row(column);
            var input = Field(row, "HistorySheet" + suffix + "Search", Sheet("filter"));
            if (suffix == "Country") _countrySearch = input;
            else _partnerSearch = input;
            input.ClearButtonEnabled = true;
            var picker = Choices(row, "HistorySheet" + suffix);
            picker.SizeFlagsStretchRatio = 1.65f;
            picker.ItemSelected += index => Choose(picker, (int)index, change);
            input.TextChanged += term => Filter(picker, term.Trim(), change);
            input.TextSubmitted += _ => Choose(picker, 0, change);
            return picker;
        }

        private string CurrentTag(OptionButton picker) => picker == _country ? _tag : _partner;

        private static void Select(OptionButton picker, string tag)
        {
            for (var index = 0; index < picker.ItemCount; index++)
                if (picker.GetItemMetadata(index).AsString() == tag) { picker.Select(index); return; }
            picker.Select(-1);
        }

        private void Choose(OptionButton picker, int index, Func<string, bool> change)
        {
            if (_changing || index < 0 || index >= picker.ItemCount) return;
            var tag = picker.GetItemMetadata(index).AsString();
            if (ChoosingPatron) picker.Select(index);
            Select(picker, change(tag) ? tag : CurrentTag(picker));
        }

        private void Filter(OptionButton picker, string term, Func<string, bool> change)
        {
            picker.Clear();
            foreach (var (tag, label) in _partnerLabels)
            {
                if (!label.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                picker.AddItem(label);
                picker.SetItemMetadata(picker.ItemCount - 1, tag);
            }
            picker.Disabled = picker.ItemCount == 0;
            Select(picker, CurrentTag(picker));
            if (_partnerLabels.ContainsKey(term))
            {
                Select(picker, term.ToUpperInvariant());
                Choose(picker, picker.Selected, change);
            }
            else if (picker.ItemCount == 1) Choose(picker, 0, change);
            else if (ChoosingPatron) RefreshLink();
            if (picker.ItemCount == 0) Status(Loc.Get("scenario.source.no_match"), true);
        }

        private void FillRoster()
        {
            foreach (var country in _draft.Countries)
            {
                var tag = country.Tag;
                var key = "country." + tag + ".name";
                if (!Loc.TryGet(key + "." + _draft.IdentityFolder, out var label) && !Loc.TryGet(key, out label))
                    label = country.Name;
                _labels[tag] = string.IsNullOrWhiteSpace(label) ? tag : tag + "  ·  " + label;
            }
            if (_labels.Count == 0) throw new InvalidDataException(Sheet("unknown"));
            FillPartyNames();
            if (!_partnerLabels.ContainsKey(_tag))
                _tag = _labels.ContainsKey(_draft.PlayerCountry) ? _draft.PlayerCountry : _labels.Keys.First();
            if (!_partnerLabels.ContainsKey(_partner))
                _partner = _labels.Keys.FirstOrDefault(tag => tag != _tag) ?? _tag;
            _countrySearch.Text = _partnerSearch.Text = "";
            Filter(_country, "", ChangeCountry);
            Filter(_other, "", ChangePartner);
        }
    }
}
