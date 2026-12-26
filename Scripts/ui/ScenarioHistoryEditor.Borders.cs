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
        private HBoxContainer _borderBody;
        private VBoxContainer _borderReview;
        private ScenarioMapCanvas _borderCanvas;
        private ScenarioBorderMap _borderMap;
        private Draft.TransferReview _proposal;
        private OptionButton _mapFormat, _targetFormat, _politicalLayer;
        private OptionButton _ownerList, _holderList;
        private LineEdit _province, _ownerFilter, _holderFilter;
        private Button _borderUndo, _borderRedo, _borderSource, _copyBorders, _centre;
        private Label _comparison, _reviewTitle, _reviewPath;
        private TextEdit _changes;
        private bool _borderBusy, _choosing;
        private int _selected;
        private ScenarioBorderMap.Position _previous;

        private static string Border(string key) => Loc.Get("scenario.border." + key);
        private bool InBorders => _borderBody.Visible || _borderReview.Visible;
        private bool PendingBorder => _borderBody.Visible && _selected > 0 &&
            !Draft.SameBorder(_previous, Proposed());

        private void BuildBorders()
        {
            _borderBody = Row(_rows);
            _borderBody.Name = "HistoryBorderBody";
            _borderBody.SizeFlagsVertical = SizeFlags.ExpandFill;
            _borderBody.Visible = false;
            _borderBody.AddThemeConstantOverride("separation", 12);
            _borderReview = new VBoxContainer { Name = "HistoryTransferReview", Visible = false,
                SizeFlagsVertical = SizeFlags.ExpandFill };
            _rows.AddChild(_borderReview);
            if (!_draft.CanEditBorders) return;
            var map = Column(_borderBody);
            map.SizeFlagsStretchRatio = 1.25f;
            MapTools(map);
            _borderCanvas = new ScenarioMapCanvas
            {
                Name = "HistoryBorderCanvas", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true
            };
            _borderCanvas.Picked += TapProvince;
            map.AddChild(_borderCanvas);
            _borderBody.AddChild(new VSeparator());
            var scope = new ScrollContainer
            {
                Name = "HistoryBorderForm", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            _borderBody.AddChild(scope);
            BorderFields(Column(scope));
            TransferPanel();
        }

        private void MapTools(VBoxContainer parent)
        {
            var tools = Row(parent);
            _mapFormat = Choices(tools, "HistoryMapFormat");
            _mapFormat.SizeFlagsStretchRatio = 1.3f;
            _mapFormat.ItemSelected += _ => LoadBorders(Selected(_mapFormat));
            _politicalLayer = Choices(tools, "HistoryBorderLayer");
            _politicalLayer.AddItem(Border("owner"));
            _politicalLayer.AddItem(Border("controller"));
            _politicalLayer.ItemSelected += index => _borderCanvas.PresentBorders(_borderMap, index == 1);
            void Tool(string name, string title, Action run, int width)
            {
                var button = _game.ActionButton(title, run, width, Height);
                button.Name = "HistoryBorder" + name;
                tools.AddChild(button);
            }
            Tool("Out", "−", () => _borderCanvas.ZoomBorder(.72f), 48);
            Tool("In", "+", () => _borderCanvas.ZoomBorder(1.4f), 48);
            Tool("Fit", Border("fit"), () => _borderCanvas.Fit(), 88);
        }

        private void BorderFields(VBoxContainer panel)
        {
            panel.AddThemeConstantOverride("separation", 5);
            var find = Row(panel);
            _province = Field(find, "HistoryProvince", Border("province"));
            _province.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number;
            _province.TextSubmitted += _ => FindProvince();
            AddButton(find, "HistoryProvinceFind", Border("find"), FindProvince);
            _centre = AddButton(find, "HistoryProvinceCentre", Border("focus"), FocusActor);
            _centre.SizeFlagsStretchRatio = 1.2f;
            (_ownerFilter, _ownerList) = BorderPicker(panel, "Owner", Border("owner"));
            (_holderFilter, _holderList) = BorderPicker(panel, "Controller", Border("controller"));
            _comparison = Title("", 15, Ui.Colour("text.body_soft"));
            _comparison.Name = "HistoryBorderComparison";
            _comparison.CustomMinimumSize = new Vector2(0, 52);
            panel.AddChild(_comparison);
            var history = Row(panel);
            _borderUndo = AddButton(history, "HistoryBorderUndo", AreaKey("undo"), () => BorderStep(false));
            _borderRedo = AddButton(history, "HistoryBorderRedo", AreaKey("redo"), () => BorderStep(true));
            _borderSource = AddButton(history, "HistoryBorderSource", Border("file"), OpenBorderFile);
            var transfer = Row(panel);
            _targetFormat = Choices(transfer, "HistoryBorderTarget");
            _copyBorders = AddButton(transfer, "HistoryPreviewTransfer", Border("preview"), PreviewTransfer);
        }

        private (LineEdit, OptionButton) BorderPicker(Container parent, string suffix, string caption)
        {
            var row = Row(parent);
            var label = Title(caption, 15, Ui.Colour("text.accent"));
            label.CustomMinimumSize = new Vector2(_touch ? 108 : 128, Height);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(label);
            var search = Field(row, "History" + suffix + "Search", Border("tag"));
            search.ClearButtonEnabled = true;
            var menu = Choices(row, "History" + suffix);
            menu.SizeFlagsStretchRatio = 1.9f;
            menu.ItemSelected += _ => RefreshBorderChoice();
            search.TextChanged += term => FilterBorder(menu, term);
            return (search, menu);
        }

        private void TransferPanel()
        {
            var heading = Row(_borderReview);
            _reviewTitle = Heading(heading, "HistoryTransferTitle", Border("preview"));
            _reviewTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var back = _game.ActionButton(Border("cancel"), () => EndReview(false), 224, Height);
            back.Name = "HistoryCancelTransfer";
            heading.AddChild(back);
            _reviewPath = Title("", 15, Ui.Colour("text.caption"));
            _reviewPath.Name = "HistoryTransferPath";
            _borderReview.AddChild(_reviewPath);
            _changes = new TextEdit
            {
                Name = "HistoryTransferRows", Editable = false, SizeFlagsVertical = SizeFlags.ExpandFill,
                WrapMode = TextEdit.LineWrappingMode.Boundary
            };
            _changes.AddThemeFontOverride("font", PresentationFonts.Tabular());
            _changes.AddThemeColorOverride("font_readonly_color", Ui.Colour("text.body_soft"));
            _changes.AddThemeFontSizeOverride("font_size", _touch ? 16 : 15);
            _borderReview.AddChild(_changes);
        }
    }
}
