using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private void ShowSheet()
        {
            if (_sheet.Visible || !Flush()) return;
            try
            {
                FillRoster();
                LoadFigures(_tag);
                _current = "";
                SetMode("sheet");
                Refresh();
                RefreshLink();
            }
            catch (Exception ex)
            {
                // A broken hand-authored file must remain reachable for repair.
                if (_current.Length == 0) Switch(_draft.Paths.First().Split('/')[1]);
                Status(ex.Message, true);
            }
        }

        private bool ChangeCountry(string tag)
        {
            if (!ApplyFigures()) return false;
            try
            {
                LoadFigures(tag);
                Refresh();
                RefreshLink();
                return true;
            }
            catch (Exception ex) { Status(ex.Message, true); return false; }
        }

        private bool ChangePartner(string tag)
        {
            _partner = tag;
            RefreshLink();
            return true;
        }

        private void LoadFigures(string tag)
        {
            var ordinary = _labels.ContainsKey(tag);
            var values = ordinary ? _draft.CountryFigures(tag) : default;
            _changing = true;
            try
            {
                _tag = tag;
                _actor.Text = _partnerLabels[tag];
                PresentParty(ordinary);
                Fill(_cash, values.Treasury?.ToString("R", Loc.Culture));
                Fill(_debt, values.PublicDebt?.ToString("R", Loc.Culture));
                Fill(_tax, values.TaxRate is { } tax ? (tax * 100f).ToString("0.#####", Loc.Culture) : "");
                Fill(_army, values.Personnel?.ToString(Loc.Culture));
                FillRevenue(ordinary ? tag : null);
                _seat.Disabled = _draft.PlayerCountry == tag;
                _seat.Text = _seat.Disabled ? Sheet("player") : Sheet("make_player");
            }
            finally { _changing = false; }
        }

        private void Fill(LineEdit item, string value) => _initial[item] = item.Text = value ?? "";

        private bool FieldsDirty() => _sheet.Visible && _initial.Any(field => field.Key.Text != field.Value);

        private float? Number(LineEdit item, string problem) => ParseNumber(item, Sheet(problem));

        private float? ParseNumber(LineEdit item, string message)
        {
            if (item.Text == _initial[item]) return null;
            var raw = item.Text.Trim().Replace(',', '.');
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                return value;
            item.GrabFocus();
            throw new InvalidDataException(message);
        }

        private int? Troops()
        {
            if (_army.Text == _initial[_army]) return null;
            if (int.TryParse(_army.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return value;
            _army.GrabFocus();
            throw new InvalidDataException(Sheet("bad_army"));
        }

        private bool ApplyFigures(bool player = false)
        {
            if (!FieldsDirty() && !player) return true;
            try
            {
                var values = new ScenarioHistoryDraft.Figures(Number(_cash, "bad_treasury"),
                    Number(_tax, "bad_tax") / 100f, Troops(), Number(_debt, "bad_debt"));
                _draft.EditCountry(_tag, values with { RevenueEdits = RevenueEdits() }, player);
                LoadFigures(_tag);
                RefreshDetails();
                Refresh();
                Status(Loc.Format("scenario.sheet.changed_fmt", _tag));
                return true;
            }
            catch (Exception ex) { Status(ex.Message, true); return false; }
        }

        private Kind SelectedKind => (Kind)_kind.GetSelectedId();

        private void RefreshLink()
        {
            if (!_sheet.Visible || _changing) return;
            _pair.Text = _tag + "  →  " + _partnerLabels[_partner];
            _foundingPair = null;
            ResetPatron();
            _linkName.Editable = !ChoosingPatron && ScenarioHistoryDraft.Named(SelectedKind) && !_draft.NeutralStart;
            _linkName.PlaceholderText = _linkName.Editable ? Sheet("link_name") : Sheet("no_name");
            _open.Disabled = _editTie.Disabled = _add.Disabled = _remove.Disabled = true;
            try
            {
                RefreshRelated();
                if (_tag == _partner) { _relation.Text = Sheet("same_tag"); return; }
                if (ChoosingPatron) { DescribePatron(); return; }
                DescribeLink();
            }
            catch (Exception ex) { _relation.Text = ex.Message; }
        }

        private void DescribeLink()
        {
            var list = _draft.Links(_tag, _partner).OrderBy(link => link.TruceDays == 0).ToArray();
            var active = list.FirstOrDefault(link => link.Kind == SelectedKind);
            var file = active ?? list.FirstOrDefault();
            _link = file;
            _open.Disabled = file is null;
            if (_draft.NeutralStart) { _relation.Text = Sheet("neutral_action"); return; }
            if (DescribeFoundingPair(active)) return;
            _editTie.Disabled = file is null || !file.Editable;
            var several = SelectedKind is Kind.Organization or Kind.Sponsor or Kind.Guarantee or Kind.Arrangement or Kind.Access or Kind.Embargo;
            _add.Disabled = SelectedKind != Kind.Truce && (active is not null && !several ||
                list.Any(link => link.TruceDays != 0 && ScenarioHistoryDraft.Incompatible(link.Kind, SelectedKind)));
            _remove.Disabled = active is null || active.Group || !active.Editable || list.Count(l => l.Kind == SelectedKind) > 1;
            var kinds = string.Join(", ", list.Select(LinkCaption).Distinct());
            _relation.Text = file is null ? Sheet("no_link") :
                Loc.Format("scenario.sheet.link_fmt", kinds, Path.GetFileName(file.Path));
            if (active?.Group == true) _relation.Text += " " + Sheet("group");
            MentionPatron(file is null);
        }

        private void ChangeLink(bool add)
        {
            if (ChoosingPatron) { ChangePatron(add); return; }
            if (add && SelectedKind is not (Kind.Pact or Kind.Alliance or Kind.War)) { ShowTies(null); return; }
            if (!ApplyFigures()) return;
            try
            {
                var file = add ? _draft.AddLink(_tag, _partner, SelectedKind, _linkName.Text) :
                    _draft.RemoveLink(_tag, _partner, SelectedKind);
                _linkName.Text = "";
                Refresh();
                RefreshLink();
                Status(Loc.Format("scenario.sheet.updated_fmt", file));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void ShowLink()
        {
            if (_foundingPair is { } party) { Switch("factions", party.Path); return; }
            if (_link is not { } link) return;
            Switch(link.Path.Split('/')[1], link.Path);
            if (_sheet.Visible || _current != link.Path) return;
            if (StructuredData.IsYaml(link.Path)) { Search(_partner); return; }
            // The partner may occur in earlier guarantees or alliances. Select
            // the actual array item instead of the first matching country tag.
            var section = ScenarioHistoryDraft.Section(link.Kind);
            var (before, row) = ScenarioJsonFields.RowText(_editor.Text, section, link.Index);
            var line = before.AsSpan().Count('\n');
            var column = before[(before.LastIndexOf('\n') + 1)..].EnumerateRunes().Count();
            var last = line + row.AsSpan().Count('\n');
            var end = row[(row.LastIndexOf('\n') + 1)..].EnumerateRunes().Count();
            _editor.SetCaretLine(line);
            _editor.SetCaretColumn(column);
            _editor.Select(line, column, last, last == line ? column + end : end);
            _editor.CenterViewportToCaret();
            Status(Loc.Format("scenario.source.match_fmt", line + 1));
        }
    }
}
