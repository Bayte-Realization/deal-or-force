using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal string SavedSourceId { get; private set; }
    private Action _saveScenarioSource;

    private void OpenScenarioSourceEditor(ScenarioEntry entry, bool borders = false)
    {
        // Read before replacing the browser. Missing files leave its card visible.
        var draft = ScenarioHistoryDraft.Open(entry, AuthorRoot, "history_" + Guid.NewGuid().ToString("N")[..12], nativeCopy: true);
        var panel = new SourcePanel(this, draft, borders);
        _saveScenarioSource = panel.Save;
    }

    private sealed partial class SourcePanel
    {
        private readonly DealOrForceGame _game;
        private readonly ScenarioHistoryDraft _draft;
        private readonly VBoxContainer _rows;
        private readonly CanvasLayer _owner;
        private readonly bool _touch = Platform.PlatformProfile.Current.IsTouchPrimary;
        private int Height => _touch ? 46 : 36;
        private bool Live => _game._authorCanvas == _owner;
        private readonly Dictionary<string, Button> _tabs = new();
        private readonly List<string> _details = new();
        private Label _hint, _status;
        private LineEdit _name;
        private Button _save, _check;
        private OptionButton _more;
        private bool _changing;

        internal SourcePanel(DealOrForceGame game, ScenarioHistoryDraft draft, bool borders)
        {
            _game = game;
            _draft = draft;
            _rows = game.AuthorWindow(Loc.Get("scenario.source.title"));
            _rows.AddThemeConstantOverride("separation", _touch ? 6 : 8);
            _owner = game._authorCanvas;
            Settings();
            Tabs();
            BuildFiles();
            BuildSheet();
            BuildTies();
            BuildCaptions();
            BuildAreas();
            BuildBorders();
            Footer();
            ShowSheet();
            if (borders && draft.CanEditBorders) LoadBorders(OpeningMap.Family(MapCatalog.ActiveMapId));
        }

        private static HBoxContainer Row(Container parent)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            parent.AddChild(row);
            return row;
        }

        private Button AddButton(Container parent, string name, string text, Action run)
        {
            var button = _game.ActionButton(text, run, 0, Height);
            button.Name = name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ClipText = true;
            parent.AddChild(button);
            return button;
        }

        private OptionButton Choices(Container parent, string name)
        {
            var box = new OptionButton
            {
                Name = name, FitToLongestItem = false, ClipText = true, AllowReselect = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, Height)
            };
            box.GetPopup().AddThemeFontSizeOverride("font_size", _touch ? 18 : 15);
            parent.AddChild(box);
            return box;
        }

        private LineEdit Field(Container parent, string name, string placeholder)
        {
            var input = new LineEdit
            {
                Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, Height), PlaceholderText = placeholder
            };
            parent.AddChild(input);
            return input;
        }

        private void Settings()
        {
            var row = Row(_rows);
            var caption = Title(Loc.Get("scenario.source.name"), 14, Ui.Colour("text.caption"));
            caption.AutowrapMode = TextServer.AutowrapMode.Off;
            row.AddChild(caption);
            _name = Field(row, "HistorySourceName", Loc.Get("scenario.source.name"));
            _name.Text = _draft.Name;
            _name.TextChanged += text => { _draft.Name = text; Refresh(); };
            _languages = _game.ActionButton(Sheet("languages"), EditCaptions, _touch ? 138 : 120, Height);
            _languages.Name = "HistoryLanguages";
            row.AddChild(_languages);
            var neutral = new CheckButton
            {
                Name = "HistorySourceNeutral", Text = Loc.Get("scenario.source.neutral"),
                ButtonPressed = _draft.NeutralStart, CustomMinimumSize = new Vector2(0, Height)
            };
            row.AddChild(neutral);
            neutral.Toggled += value =>
            {
                if (_ties.Visible && !FlushTie()) { neutral.SetPressedNoSignal(!value); return; }
                if (_ties.Visible) ReturnToPair();
                _draft.NeutralStart = value;
                Refresh();
                RefreshLink();
            };
            _hint = Title("", 15, Ui.Colour("text.body_soft"));
            _hint.Name = "HistorySourceHint";
            _rows.AddChild(_hint);
        }

        private void Tabs()
        {
            var row = Row(_rows);
            _tabs["sheet"] = AddButton(row, "HistorySheet", Loc.Get("scenario.sheet.tab"), ShowSheet);
            if (_draft.CanEditBorders)
                _tabs["borders"] = AddButton(row, "HistoryBorders", Border("tab"),
                    () => LoadBorders(_borderMap?.MapId ?? OpeningMap.Family(MapCatalog.ActiveMapId)));
            foreach (var category in ScenarioHistorySource.Categories)
            {
                var count = _draft.Paths.Count(p => In(p, category));
                var label = Loc.Get("scenario.source." + category) + " · " + count;
                var name = "History" + char.ToUpperInvariant(category[0]) + category[1..];
                var button = AddButton(row, name, label, () => Switch(category));
                button.Disabled = count == 0;
                _tabs[category] = button;
            }
            _more = Choices(row, "HistorySourceCategory");
            _more.SizeFlagsStretchRatio = 1.15f;
            _more.ItemSelected += index =>
            {
                if (index > 0 && index <= _details.Count) Switch(_details[(int)index - 1]);
            };
            _file = Choices(row, "HistorySourceFile");
            _file.SizeFlagsStretchRatio = 1.55f;
            _file.ItemSelected += index => ShowDocument((int)index);
            RefreshDetails();
        }

        private void RefreshDetails()
        {
            foreach (var category in ScenarioHistorySource.Categories)
            {
                var count = _draft.Paths.Count(p => In(p, category));
                _tabs[category].Text = Loc.Get("scenario.source." + category) + " · " + count;
                _tabs[category].Disabled = count == 0;
            }
            _more.Clear();
            _details.Clear();
            _more.AddItem(Loc.Get("scenario.sheet.more"));
            foreach (var category in ScenarioHistorySource.Details.Append(ScenarioHistorySource.Provinces))
            {
                var count = _draft.BrowsePaths.Count(p => In(p, category));
                if (count == 0) continue;
                _details.Add(category);
                _more.AddItem(Loc.Get("scenario.sheet." + category) + " · " + count);
            }
            _more.Disabled = _details.Count == 0;
            _more.Select(_details.IndexOf(_category) + 1);
        }

        private void Footer()
        {
            var row = Row(_rows);
            _status = Title("", 15, Ui.Colour("text.caption"));
            _status.Name = "HistorySourceStatus";
            _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _status.MaxLinesVisible = 3;
            row.AddChild(_status);
            _check = _game.ActionButton(Loc.Get("scenario.sheet.apply"), Validate, _touch ? 204 : 190, Height);
            _check.Name = "HistorySourceValidate";
            row.AddChild(_check);
            _save = _game.ActionButton(Loc.Get("scenario.source.create"), Save, _touch ? 220 : 205, Height, true);
            _save.Name = "HistorySourceSave";
            row.AddChild(_save);
        }

        private void Status(string message, bool warning = false)
        {
            _status.Text = _status.TooltipText = message;
            _status.AddThemeColorOverride("font_color", Ui.Colour(warning ? "state.warning" : "text.caption"));
        }

        private void Refresh()
        {
            if (_changing || !Live || _save is null) return;
            _game._authorDirty = _draft.Dirty || FieldsDirty() || PendingArea || PendingBorder || PendingTie;
            RefreshArea();
            _hint.Text = Loc.Get(HintKey());
            _save.Text = Loc.Get(_draft.HasSavedVersion ? "scenario.source.save" : "scenario.source.create");
            _check.Text = _texts.Visible ? Sheet("check_texts") :
                Loc.Get(_editor.Visible ? "scenario.source.check" : "scenario.sheet.apply");
            RefreshBorders();
            var state = !_draft.HasSavedVersion ? "new" : _game._authorDirty ? "unsaved" : "ready";
            Status(Loc.Get("scenario.source." + state));
        }

        private string HintKey()
        {
            if (_ties.Visible) return "scenario.tie.hint";
            if (_texts.Visible) return "scenario.sheet.texts_hint";
            if (_borderReview.Visible) return "scenario.border.transfer_hint";
            if (_borderBody.Visible) return _draft.NeutralStart ? "scenario.border.neutral" : "scenario.border.layers";
            if (_category == ScenarioHistorySource.Provinces) return "scenario.border.csv";
            if (_areas.Visible) return "scenario.area.hint";
            if (_sheet.Visible) return SheetHint();
            return FileHint();
        }

        private string SheetHint()
        {
            if (_revenue.Visible) return "scenario.sheet.revenue_hint";
            return _draft.NeutralStart ? "scenario.source.neutral_hint" : "scenario.sheet.hint";
        }

        private string FileHint()
        {
            if (_draft.NeutralStart) return "scenario.source.neutral_hint";
            if (_draft.IsInherited(_current)) return "scenario.sheet.inherited_hint";
            return _category switch
            {
                "conflicts" => "scenario.source.wars_hint",
                "factions" => "scenario.source.factions_hint",
                _ => "scenario.source.normal_hint"
            };
        }

        private void Validate()
        {
            if (_ties.Visible) { FlushTie(create: true); return; }
            if (_proposal is not null) { EndReview(true); return; }
            if (!Flush()) return;
            try
            {
                if (_sheet.Visible) { Status(Loc.Get("scenario.sheet.applied")); return; }
                if (_borderBody.Visible) { Status(Border("applied")); return; }
                if (_areas.Visible) { Status(AreaKey("applied")); return; }
                if (_texts.Visible)
                {
                    _draft.ValidateCaptions();
                    Status(Sheet("texts_valid"));
                    return;
                }
                _draft.ValidateDocument(_current);
                Status(Loc.Format("scenario.source.valid_fmt", Path.GetFileName(_current)));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        internal void Save()
        {
            if (!(_ties.Visible ? FlushTie(create: true) : Flush())) return;
            try
            {
                _draft.Save();
                _lastChange = null;
                _game._authorScenarioId = _game.SavedSourceId = _draft.Id;
                _name.Text = _draft.Name;
                if (_editor.Visible) { _raw = _draft.Text(_current); _shown = _editor.Text; }
                RefreshDetails();
                Refresh();
                Status(Loc.Format("scenario.source.saved_fmt", _draft.Name));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }
    }
}
