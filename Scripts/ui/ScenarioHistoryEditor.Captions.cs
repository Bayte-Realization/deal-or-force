using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private sealed record LocalizedFields(LineEdit Title, TextEdit Brief)
        {
            internal ScenarioHistoryDraft.Caption Read() => new(Title.Text, Brief.Text);

            internal void Show(ScenarioHistoryDraft.Caption value)
            {
                Title.Text = value.Title;
                Brief.Text = value.Brief;
                Brief.ClearUndoHistory();
            }
        }

        private HBoxContainer _texts;
        private Button _languages;
        private LocalizedFields _english, _russian;

        private void BuildCaptions()
        {
            _texts = Row(_rows);
            _texts.Visible = false;
            _texts.SizeFlagsVertical = SizeFlags.ExpandFill;
            _texts.AddThemeConstantOverride("separation", 18);
            _english = BuildLanguage("english", "EN");
            _texts.AddChild(new VSeparator());
            _russian = BuildLanguage("russian", "RU");
        }

        private LocalizedFields BuildLanguage(string language, string suffix)
        {
            var column = Column(_texts);
            Heading(column, "HistoryHeading" + suffix, Sheet(language));
            var title = Field(column, "HistoryTitle" + suffix, Loc.Get("scenario.source.name"));
            title.AddThemeFontSizeOverride("font_size", _touch ? 16 : 15);
            var prompt = Title(Sheet("brief"), 15, Ui.Colour("text.body_soft"));
            column.AddChild(prompt);
            var brief = new TextEdit
            {
                Name = "HistoryBrief" + suffix, SizeFlagsVertical = SizeFlags.ExpandFill,
                WrapMode = TextEdit.LineWrappingMode.Boundary, PlaceholderText = Sheet("brief_hint"),
                CustomMinimumSize = new Vector2(0, 76)
            };
            brief.AddThemeFontSizeOverride("font_size", _touch ? 16 : 15);
            column.AddChild(brief);
            var path = Title(ScenarioHistoryDraft.CaptionPath(_draft.Id, language), 14, Ui.Colour("text.caption"));
            path.AutowrapMode = TextServer.AutowrapMode.Off;
            path.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            path.ClipText = true;
            column.AddChild(path);
            title.TextChanged += _ => ReadCaptions();
            brief.TextChanged += ReadCaptions;
            return new(title, brief);
        }

        private void EditCaptions()
        {
            if (_texts.Visible) { ShowSheet(); return; }
            if (!Flush()) return;
            _changing = true;
            try
            {
                _english.Show(_draft.ReadCaption("english"));
                _russian.Show(_draft.ReadCaption("russian"));
                _current = "";
                SetMode("texts");
            }
            finally { _changing = false; }
            Refresh();
        }

        private void ReadCaptions()
        {
            if (_changing || !Live || !_texts.Visible) return;
            _draft.SetCaptions(_english.Read(), _russian.Read());
            _name.Text = _draft.Name;
            Refresh();
        }
    }
}
