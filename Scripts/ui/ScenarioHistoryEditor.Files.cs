using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private OptionButton _file;
        private CodeEdit _editor;
        private HBoxContainer _location;
        private Button _partyForms;
        private Label _path;
        private LineEdit _search;
        private string _current = "", _category = "", _shown = "", _raw = "";
        private string[] _paths = [];
        private readonly Dictionary<string, string> _selection = new();

        private static bool In(string path, string category) =>
            path.StartsWith("history/" + category + "/", StringComparison.Ordinal);

        private void BuildFiles()
        {
            _location = Row(_rows);
            _path = Title("", 14, Ui.Colour("text.accent"));
            _path.Name = "HistorySourcePath";
            _path.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _path.AutowrapMode = TextServer.AutowrapMode.Off;
            _path.VerticalAlignment = VerticalAlignment.Center;
            _path.CustomMinimumSize = new Vector2(0, Height);
            _path.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _path.ClipText = true;
            _location.AddChild(_path);
            _partyForms = _game.ActionButton(Loc.Get("scenario.faction.open"), EditFactionRecords, _touch ? 236 : 218, Height);
            _partyForms.Name = "HistoryFactionRecords";
            _location.AddChild(_partyForms);
            _search = Field(_location, "HistorySourceSearch", Loc.Get("scenario.source.search"));
            _search.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
            _search.CustomMinimumSize = new Vector2(_touch ? 224 : 272, Height);
            _search.ClearButtonEnabled = true;
            _search.TextSubmitted += Search;
            var find = _game.ActionButton(Loc.Get("scenario.source.find"), () => Search(_search.Text), 104, Height);
            find.Name = "HistorySourceFind";
            _location.AddChild(find);
            _editor = new CodeEdit
            {
                Name = "HistorySourceCode", GuttersDrawLineNumbers = true, WrapMode = TextEdit.LineWrappingMode.Boundary,
                SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            _editor.AddThemeFontOverride("font", PresentationFonts.Tabular());
            _editor.AddThemeFontSizeOverride("font_size", _touch ? 16 : 15);
            _editor.TextChanged += FlushText;
            _rows.AddChild(_editor);
        }

        private bool Flush()
        {
            if (_changing || !Live) return false;
            if (_ties.Visible) return FlushTie();
            if (_sheet.Visible) return ApplyFigures();
            if (_areas.Visible) return ApplyArea();
            if (InBorders) return ApplyBorder();
            if (_texts.Visible) { ReadCaptions(); return true; }
            FlushText();
            return true;
        }

        private void EditFactionRecords()
        {
            if (!Flush() || _category != "factions") return;
            try
            {
                var book = _draft.FactionRecords(_current);
                ScenarioMapEditor.OpenRecords(_rows, "scenario.faction.title", book, () =>
                {
                    if (!Live) return;
                    _changing = true;
                    try
                    {
                        _editor.Text = _raw = _draft.Text(_current);
                        _shown = _editor.Text;
                        _editor.ClearUndoHistory();
                    }
                    finally { _changing = false; }
                    Refresh();
                });
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void FlushText()
        {
            if (!Live || _changing || _current.Length == 0 || _sheet.Visible) return;
            // Programmatic selections can normalize CRLF and emit a late signal.
            var value = _editor.Text;
            var text = value == _shown ? _raw :
                _raw.Contains("\r\n", StringComparison.Ordinal) ? value.ReplaceLineEndings("\r\n") : value;
            if (text == _draft.Text(_current)) return;
            _draft.SetText(_current, text);
            Refresh();
        }

        private void SetMode(string category)
        {
            _category = category;
            _sheet.Visible = category == "sheet";
            _ties.Visible = category == "ties";
            _texts.Visible = category == "texts";
            _areas.Visible = category == "area";
            _borderBody.Visible = category == "borders";
            _borderReview.Visible = false;
            _name.Editable = !_texts.Visible;
            StyleButton(_languages, _texts.Visible);
            _file.Visible = _location.Visible = _editor.Visible = !_sheet.Visible && !_ties.Visible && !_texts.Visible && !_areas.Visible && !InBorders;
            foreach (var (key, button) in _tabs) StyleButton(button, key == category);
            RefreshDetails();
        }

        private void Switch(string category, string selected = null)
        {
            if (!Flush()) { _more.Select(_details.IndexOf(_category) + 1); return; }
            var options = _draft.BrowsePaths.Where(p => In(p, category)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (options.Length == 0) return;
            _paths = options;
            SetMode(category);
            _file.Clear();
            foreach (var file in _paths)
                _file.AddItem(category == ScenarioHistorySource.Provinces ? string.Join('/', file.Split('/')[3..]) : Path.GetFileName(file));
            var index = Array.IndexOf(_paths, selected ?? _selection.GetValueOrDefault(category));
            ShowDocument(Math.Max(0, index));
        }

        private void ShowDocument(int index)
        {
            if (index < 0 || index >= _paths.Length) return;
            FlushText();
            _changing = true;
            try
            {
                _file.Select(index);
                _current = _selection[_category] = _paths[index];
                _partyForms.Visible = _category == "factions" && !StructuredData.IsYaml(_current);
                _path.Text = _path.TooltipText = _current;
                _editor.Text = _raw = _draft.Text(_current);
                _shown = _editor.Text;
                _editor.ClearUndoHistory();
                JumpToData();
            }
            finally { _changing = false; }
            Refresh();
        }

        private void JumpToData()
        {
            var first = 0;
            while (first + 1 < _editor.GetLineCount())
            {
                var line = _editor.GetLine(first).TrimStart();
                if (line.Length != 0 && !line.StartsWith("//", StringComparison.Ordinal) && !line.StartsWith('#')) break;
                first++;
            }
            _editor.SetCaretLine(first);
            _editor.SetCaretColumn(0);
            _editor.SetLineAsFirstVisible(first);
        }

        private void Search(string term)
        {
            if (string.IsNullOrWhiteSpace(term)) { _search.GrabFocus(); return; }
            var found = _editor.Search(term, 0, _editor.GetCaretLine(), _editor.GetCaretColumn());
            if (found.Y < 0) { Status(Loc.Get("scenario.source.no_match"), true); return; }
            var end = found.X + term.EnumerateRunes().Count();
            _editor.SetCaretLine(found.Y);
            _editor.SetCaretColumn(end);
            _editor.Select(found.Y, found.X, found.Y, end);
            _editor.CenterViewportToCaret();
            Status(Loc.Format("scenario.source.match_fmt", found.Y + 1));
        }
    }
}
