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
    internal string SavedSourceId { get; private set; }
    private Action _saveScenarioSource;

    private void OpenScenarioSourceEditor(ScenarioEntry entry)
    {
        // Open before replacing the browser so a missing source leaves its card and error visible.
        var draft = ScenarioHistoryDraft.Open(entry, AuthorRoot, "history_" + Guid.NewGuid().ToString("N")[..12]);
        var rows = AuthorWindow(Loc.Get("scenario.source.title"));
        var touch = Platform.PlatformProfile.Current.IsTouchPrimary;
        var height = touch ? 46 : 36;
        rows.AddThemeConstantOverride("separation", touch ? 6 : 8);
        var owner = _authorCanvas;

        HBoxContainer Row()
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            rows.AddChild(row);
            return row;
        }

        var settings = Row();
        var caption = Title(Loc.Get("scenario.source.name"), 14, Ui.Colour("text.caption"));
        caption.AutowrapMode = TextServer.AutowrapMode.Off;
        caption.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        settings.AddChild(caption);
        var name = new LineEdit
        {
            Name = "HistorySourceName", Text = draft.Name, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, height), PlaceholderText = Loc.Get("scenario.source.name")
        };
        settings.AddChild(name);
        var neutral = new CheckButton
        {
            Name = "HistorySourceNeutral", Text = Loc.Get("scenario.source.neutral"),
            ButtonPressed = draft.NeutralStart, CustomMinimumSize = new Vector2(0, height)
        };
        settings.AddChild(neutral);
        var hint = Title("", 14, Ui.Colour("text.body_soft"));
        hint.Name = "HistorySourceHint";
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(hint);

        var tabs = Row();
        var categories = new Dictionary<string, Button>();
        var picker = new OptionButton
        {
            Name = "HistorySourceFile", FitToLongestItem = false, ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.65f,
            CustomMinimumSize = new Vector2(0, height)
        };
        var location = Row();
        var path = Title("", 13, Ui.Colour("text.accent"));
        path.Name = "HistorySourcePath";
        path.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        path.AutowrapMode = TextServer.AutowrapMode.Off;
        path.VerticalAlignment = VerticalAlignment.Center;
        path.CustomMinimumSize = new Vector2(0, height);
        path.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        path.ClipText = true;
        location.AddChild(path);
        var search = new LineEdit
        {
            Name = "HistorySourceSearch", PlaceholderText = Loc.Get("scenario.source.search"),
            ClearButtonEnabled = true, CustomMinimumSize = new Vector2(touch ? 224 : 272, height)
        };
        location.AddChild(search);
        var editor = new CodeEdit
        {
            Name = "HistorySourceCode", GuttersDrawLineNumbers = true, WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        editor.AddThemeFontOverride("font", PresentationFonts.Tabular());
        editor.AddThemeFontSizeOverride("font_size", touch ? 16 : 15);
        rows.AddChild(editor);
        var footer = Row();
        var status = Title("", 14, Ui.Colour("text.caption"));
        status.Name = "HistorySourceStatus";
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.MaxLinesVisible = 3;
        footer.AddChild(status);
        string current = "", shown = "", raw = "";
        string[] paths = [];
        var selected = new Dictionary<string, int>();
        var changing = false;
        Button save = null;
        save = ActionButton(Loc.Get("scenario.source.create"), Save, touch ? 220 : 205, height, true);
        save.Name = "HistorySourceSave";
        var check = ActionButton(Loc.Get("scenario.source.check"), Validate, touch ? 188 : 175, height);
        check.Name = "HistorySourceValidate";
        footer.AddChild(check);
        footer.AddChild(save);

        void Status(string message, bool warning = false)
        {
            status.Text = status.TooltipText = message;
            status.AddThemeColorOverride("font_color", Ui.Colour(warning ? "state.warning" : "text.caption"));
        }

        void Refresh()
        {
            _authorDirty = draft.Dirty;
            hint.Text = Loc.Get(draft.NeutralStart ? "scenario.source.neutral_hint" :
                current.StartsWith("history/conflicts/", StringComparison.Ordinal) ? "scenario.source.wars_hint" :
                current.StartsWith("history/factions/", StringComparison.Ordinal) ? "scenario.source.factions_hint" :
                "scenario.source.normal_hint");
            save.Text = Loc.Get(draft.HasSavedVersion ? "scenario.source.save" : "scenario.source.create");
            path.Text = path.TooltipText = current;
            Status(Loc.Get(!draft.HasSavedVersion ? "scenario.source.new" :
                _authorDirty ? "scenario.source.unsaved" : "scenario.source.ready"));
        }

        void Flush()
        {
            if (owner != _authorCanvas || changing || current.Length == 0) return;
            // Godot normalises CRLF in its buffer and can emit TextChanged after a
            // programmatic switch. Selecting or revisiting a file is not an edit.
            var value = editor.Text;
            var text = value == shown ? raw :
                raw.Contains("\r\n", StringComparison.Ordinal) ? value.ReplaceLineEndings("\r\n") : value;
            if (text == draft.Text(current)) return;
            draft.SetText(current, text);
            Refresh();
        }

        void ShowDocument(int index)
        {
            if (index < 0 || index >= paths.Length || current == paths[index]) return;
            Flush();
            changing = true;
            current = paths[index];
            raw = draft.Text(current);
            editor.Text = raw;
            shown = editor.Text;
            editor.ClearUndoHistory();
            // The stock files have long author notes. Start at the data while keeping
            // every note editable just above it, including on short phone screens.
            var first = 0;
            while (first + 1 < editor.GetLineCount())
            {
                var line = editor.GetLine(first).TrimStart();
                if (line.Length != 0 && !line.StartsWith("//", StringComparison.Ordinal) && !line.StartsWith('#')) break;
                first++;
            }
            editor.SetCaretLine(first);
            editor.SetCaretColumn(0);
            editor.SetLineAsFirstVisible(first);
            changing = false;
            Refresh();
        }

        void Switch(string category)
        {
            paths = draft.Paths.Where(p => p.StartsWith("history/" + category + "/", StringComparison.Ordinal)).ToArray();
            if (paths.Length == 0) return;
            foreach (var (key, button) in categories) StyleButton(button, key == category);
            picker.Clear();
            foreach (var file in paths) picker.AddItem(Path.GetFileName(file));
            var index = selected.GetValueOrDefault(category);
            picker.Select(index);
            ShowDocument(index);
        }

        void Search(string term)
        {
            if (string.IsNullOrWhiteSpace(term)) { search.GrabFocus(); return; }
            var found = editor.Search(term, 0, editor.GetCaretLine(), editor.GetCaretColumn());
            if (found.Y < 0) { Status(Loc.Get("scenario.source.no_match"), true); return; }
            var end = found.X + term.EnumerateRunes().Count();
            editor.SetCaretLine(found.Y);
            editor.SetCaretColumn(end);
            editor.Select(found.Y, found.X, found.Y, end);
            editor.CenterViewportToCaret();
            Status(Loc.Format("scenario.source.match_fmt", found.Y + 1));
        }

        void Validate()
        {
            Flush();
            try
            {
                draft.ValidateDocument(current);
                Status(Loc.Format("scenario.source.valid_fmt", Path.GetFileName(current)));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        void Save()
        {
            Flush();
            try
            {
                draft.Save();
                _authorScenarioId = SavedSourceId = draft.Id;
                name.Text = draft.Name;
                raw = draft.Text(current);
                shown = editor.Text;
                Refresh();
                Status(Loc.Format("scenario.source.saved_fmt", draft.Name));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        name.TextChanged += text => { draft.Name = text; Refresh(); };
        neutral.Toggled += value => { draft.NeutralStart = value; Refresh(); };
        editor.TextChanged += Flush;
        search.TextSubmitted += Search;
        var find = ActionButton(Loc.Get("scenario.source.find"), () => Search(search.Text), 104, height);
        find.Name = "HistorySourceFind";
        location.AddChild(find);
        foreach (var category in ScenarioHistorySource.Categories)
        {
            var count = draft.Paths.Count(p => p.StartsWith("history/" + category + "/", StringComparison.Ordinal));
            var button = ActionButton(Loc.Get("scenario.source." + category) + "  ·  " + count,
                () => Switch(category), 0, height);
            button.Name = "History" + char.ToUpperInvariant(category[0]) + category[1..];
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.Disabled = count == 0;
            tabs.AddChild(button);
            categories[category] = button;
        }
        tabs.AddChild(picker);
        picker.ItemSelected += index =>
        {
            if (index < 0 || index >= paths.Length) return;
            selected[paths[0].Split('/')[1]] = (int)index;
            ShowDocument((int)index);
        };
        Switch(categories.First(pair => !pair.Value.Disabled).Key);
        _saveScenarioSource = Save;
    }
}
