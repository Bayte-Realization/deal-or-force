using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;
using Link = DealOrForce.Simulation.ScenarioHistoryDraft.Link;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private VBoxContainer _ties;
        private Button _editTie, _reverseTie, _deleteTie, _tieSource, _leaveTie;
        private OptionButton _related;
        private LineEdit _partnerSearch;
        private Link[] _countryTies = [];
        private string _departing;
        private OptionButton _tieList;
        private Label _tieDescription, _tieNames;
        private ScrollContainer _tieScroll;
        private GridContainer _tieFields;
        private readonly Dictionary<string, LineEdit> _tieInputs = new();
        private ScenarioTieForm _terms;
        private Link[] _tiesForPair = [];
        private int _selectedTie;
        private Link ActiveTie => _selectedTie < 0 ? null : _tiesForPair[_selectedTie];
        private bool _flip;
        private enum Removal { None, Member, Agreement }
        private Removal _removal;
        private bool PendingTie => _ties?.Visible == true && _terms is not null &&
            (_flip || _tieInputs.Any(item => item.Value.Text.Trim() != _terms.Display(item.Key)));

        private static string Tie(string key) => Loc.Get("scenario.tie." + key);

        private static string LinkCaption(Link item) => item.TruceDays switch
        {
            0 => Tie("history_only"),
            int days => Loc.Format(Simulation.Plural.Key("scenario.tie.days_left", days), days),
            _ when item.Kind == Kind.Truce => Tie("check_period"),
            _ => Caption(item.Kind)
        };

        private void RefreshRelated()
        {
            _related.Clear();
            _related.Disabled = true;
            _countryTies = _draft.LinksFor(_tag).Where(l => _partnerLabels.ContainsKey(l.Partner(_tag))).ToArray();
            RelatedParties();
            if (_related.Disabled) return;
            foreach (var link in _countryTies)
            {
                var title = link.Name.Length > 0 ? link.Name : _partnerLabels[link.Partner(_tag)];
                _related.AddItem(LinkCaption(link) + " · " + title);
            }
            AddPartyRows();
        }

        private void ExistingTie(int index)
        {
            var links = _countryTies.Length + _family.Length;
            if (index <= 0 || index > links + _patrons.Length || !ApplyFigures()) return;
            if (index > links) { SelectPatron(index - links - 1); return; }
            if (index > _countryTies.Length) { EditFamily(index - _countryTies.Length - 1); return; }
            var link = _countryTies[index - 1];
            _kind.Select((int)link.Kind);
            _partnerSearch.Text = "";
            _partner = link.Partner(_tag);
            Filter(_other, "", ChangePartner);
            RefreshLink();
            if (link.Editable) ShowTies(link);
            else { _link = link; ShowLink(); }
        }

        private void BuildTies()
        {
            _ties = Column(_rows);
            _ties.Name = "HistoryTies";
            _ties.SizeFlagsVertical = SizeFlags.ExpandFill;
            _ties.Visible = false;
            var header = Row(_ties);
            _tieList = Choices(header, "HistoryTieList");
            _tieList.SizeFlagsStretchRatio = 2;
            _tieList.ItemSelected += index => ChooseTie((int)index);
            _reverseTie = AddButton(header, "HistoryTieFlip", Tie("flip"), FlipTie);
            _tieSource = AddButton(header, "HistoryTieFile", Sheet("source"), OpenTieSource);
            AddButton(header, "HistoryTieCancel", Tie("cancel"), ReturnToPair);
            _tieNames = Title("", 17, Ui.Colour("text.accent"));
            _tieNames.Name = "HistoryTieParties";
            _ties.AddChild(_tieNames);
            _tieScroll = new ScrollContainer
            {
                Name = "HistoryTieScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            _ties.AddChild(_tieScroll);
            var contents = Column(_tieScroll);
            _tieDescription = Title("", 15, Ui.Colour("text.body_soft"));
            _tieDescription.Name = "HistoryTieDescription";
            contents.AddChild(_tieDescription);
            _tieFields = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _tieFields.AddThemeConstantOverride("h_separation", 20);
            _tieFields.AddThemeConstantOverride("v_separation", 10);
            contents.AddChild(_tieFields);
            var actions = Row(_ties);
            _deleteTie = AddButton(actions, "HistoryTieDelete", Tie("delete"), RemoveTie);
            _leaveTie = AddButton(actions, "HistoryTieLeave", "", RemoveMember);
            AddButton(actions, "HistoryTieBack", Tie("return"), () => { if (FlushTie(create: true)) ReturnToPair(); });
        }

        private void ShowTies(Link row)
        {
            if (_draft.NeutralStart || !ApplyFigures()) return;
            try
            {
                ReadPair();
                if (row is null) _tieList.AddItem(Tie("new") + " · " + Caption(SelectedKind));
                LoadTie(row is null ? -1 : Array.IndexOf(_tiesForPair, row));
                _current = "";
                SetMode("ties");
                Refresh();
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void ReadPair()
        {
            _tiesForPair = _draft.Links(_tag, _partner).Where(link => link.Editable).ToArray();
            _tieList.Clear();
            foreach (var item in _tiesForPair) _tieList.AddItem(TieTitle(item));
        }

        private string TieTitle(Link item) =>
            $"{LinkCaption(item)} · {(item.Name.Length > 0 ? item.Name : Path.GetFileName(item.Path))} · {item.Index + 1}";

        private void ChooseTie(int index)
        {
            if (_changing || index == _tieList.Selected && index == _selectedTie) return;
            if (PendingTie)
            {
                _tieList.Select(_selectedTie < 0 ? _tiesForPair.Length : _selectedTie);
                Status(Tie("pending"), true);
                return;
            }
            LoadTie(index < _tiesForPair.Length ? index : -1);
            Refresh();
        }

        private void LoadTie(int index)
        {
            _selectedTie = index;
            _flip = false;
            var current = ActiveTie;
            var kind = current?.Kind ?? SelectedKind;
            var text = _draft.LinkText(_tag, _partner, kind, current, _linkName.Text);
            _terms = new ScenarioTieForm(text, kind, _tag, _partner, creating: current is null);
            _tieList.Select(index < 0 ? _tiesForPair.Length : index);
            _tieScroll.ScrollVertical = 0;
            _tieSource.Disabled = _deleteTie.Disabled = current is null;
            _departing = kind == Kind.Guarantee ? _terms.Second : _tag;
            _leaveTie.Visible = current?.Group == true && (current.Kind != Kind.Organization ||
                current.Row["members"] is System.Text.Json.Nodes.JsonArray { Count: > 2 });
            _reverseTie.Visible = _terms.CanReverse;
            var archive = current is null && kind == Kind.Truce && _draft.HistoryOnlyTruce(_tag, _partner);
            _tieDescription.Text = TieHelp(kind, current, archive);
            ResetDelete();
            DrawTieNames();
            _tieInputs.Clear();
            foreach (var child in _tieFields.GetChildren()) { _tieFields.RemoveChild(child); child.QueueFree(); }
            foreach (var key in _terms.Fields)
                if (!archive || key != "days") AddTieInput(key);
        }

        private string TieHelp(Kind kind, Link current, bool archive)
        {
            if (kind != Kind.Truce || !_terms.Fields.Contains("start_date")) return Tie("help." + kind.ToString().ToLowerInvariant());
            var key = archive ? "archive_period" : current is null ? "create_period" : "period";
            return Loc.Format("scenario.tie." + key, _draft.OpeningDate);
        }

        private void AddTieInput(string key)
        {
            var column = Column(_tieFields);
            column.AddThemeConstantOverride("separation", 3);
            column.AddChild(Title(Tie(key), 15, Ui.Colour("text.body")));
            var hint = ScenarioTieForm.IsPair(key) ? Tie("pair_hint") : ScenarioTieForm.IsList(key) ? Tie("list_hint") : Sheet("automatic");
            var input = Field(column, "HistoryTie_" + key, hint);
            input.Text = _terms.Display(key);
            input.AddThemeFontSizeOverride("font_size", Ui.Text(_touch ? 17 : 15));
            if (ScenarioTieForm.IsInteger(key)) input.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number;
            else if (ScenarioTieForm.IsDecimal(key) && key != "opinion")
                input.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.NumberDecimal;
            input.TextChanged += _ => { ResetDelete(); Refresh(); };
            _tieInputs.Add(key, input);
        }

        private void FlipTie()
        {
            if (_terms?.CanReverse != true) return;
            _flip = !_flip;
            ResetDelete();
            DrawTieNames();
            Refresh();
        }

        private void DrawTieNames()
        {
            var first = _flip ? _terms.Second : _terms.First;
            var second = _flip ? _terms.First : _terms.Second;
            if (_terms.Type == Kind.Subject)
            {
                var warning = _draft.OverlordWarning(first, second, ActiveTie);
                _tieDescription.Text = warning.Length > 0 ? warning : Tie("help.subject");
            }
            var directional = _terms.CanReverse || _terms.Type == Kind.Guarantee;
            _tieNames.Text = _partnerLabels.GetValueOrDefault(first, first) + (directional ? "  →  " : "  ·  ") + _partnerLabels.GetValueOrDefault(second, second);
        }

        private void ResetDelete()
        {
            _removal = Removal.None;
            _deleteTie.Text = Tie(ActiveTie?.Group == true ? "delete_group" : "delete");
            _leaveTie.Text = Loc.Format("scenario.tie.leave", _departing);
        }

        private void RemoveMember() => RemoveTie(Removal.Member);
        private void RemoveTie() => RemoveTie(Removal.Agreement);

        private void RemoveTie(Removal action)
        {
            if (ActiveTie is not { } link) return;
            if (PendingTie) { Status(Tie("pending"), true); return; }
            var single = action == Removal.Member;
            if (_removal != action)
            {
                ResetDelete();
                _removal = action;
                (single ? _leaveTie : _deleteTie).Text = Tie("confirm");
                Status(single ? Loc.Format("scenario.tie.single", _departing) : Tie(link.Group ? "whole" : "remove_hint"), true);
                return;
            }
            try
            {
                if (single) _draft.RemoveMember(link, _departing);
                else _draft.DeleteLink(link, confirmWholeGroup: true);
                ReturnToPair();
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void OpenTieSource()
        {
            if (ActiveTie is null || !FlushTie()) return;
            _link = ActiveTie;
            ShowLink();
        }

        private bool FlushTie(bool create = false)
        {
            if (!PendingTie && (!create || ActiveTie is not null)) return true;
            try
            {
                var old = ActiveTie;
                var kind = _terms.Type;
                var raw = _terms.Edit(_tieInputs.ToDictionary(p => p.Key, p => p.Value.Text), _flip);
                var path = _draft.WriteLink(_tag, _partner, kind, raw, old);
                ReadPair();
                var index = Array.FindLastIndex(_tiesForPair, item => item.Path == path && item.Kind == kind &&
                    (old is null || old.Index == item.Index));
                LoadTie(index);
                Refresh();
                Status(Loc.Format("scenario.sheet.updated_fmt", path));
                return true;
            }
            catch (Exception ex) { Status(ex.Message, true); return false; }
        }

        private void ReturnToPair()
        {
            if (_terms is not null) _kind.Select((int)_terms.Type);
            _terms = null;
            _linkName.Text = "";
            SetMode("sheet");
            Refresh();
            RefreshLink();
        }
    }
}
