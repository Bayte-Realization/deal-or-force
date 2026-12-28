// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Patronage = DealOrForce.Simulation.ScenarioHistoryDraft.Patronage;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private int _patronIndex;
        private bool _confirmPatron;
        private Patronage _patron;
        private Patronage[] _patrons = [];
        private bool ChoosingPatron => _kind.Selected == _patronIndex;

        private void ResetPatron()
        {
            _patron = null;
            _confirmPatron = false;
            _remove.Text = Sheet("remove");
            _linkName.Visible = !ChoosingPatron;
        }

        private void SelectPatron(int index)
        {
            _kind.Select(_patronIndex);
            _partnerSearch.Text = "";
            _partner = _patrons[index].Partner(_tag);
            Filter(_other, "", ChangePartner);
            RefreshLink();
        }

        private void MentionPatron(bool only)
        {
            var pair = _patrons.FirstOrDefault(p => string.Equals(p.Partner(_tag), _partner, StringComparison.OrdinalIgnoreCase));
            if (pair is null) return;
            var label = Loc.Format("scenario.patron.existing", pair.Country, pair.Faction.Tag);
            _relation.Text = only ? label : _relation.Text + "\n" + label;
            if (!only) return;
            _foundingPair = pair.Faction;
            _editTie.Disabled = _open.Disabled = false;
        }

        private void DescribePatron()
        {
            _link = null;
            if (_draft.NeutralStart) { _relation.Text = Sheet("neutral_action"); return; }
            if (_country.Selected < 0 || _other.Selected < 0)
            {
                _pair.Text = Sheet("links");
                _relation.Text = Loc.Get("scenario.patron.choose");
                return;
            }
            _patron = _draft.PatronBetween(_tag, _partner);
            if (_patron is null) { _relation.Text = Loc.Get("scenario.patron.choose"); return; }
            _foundingPair = _patron.Faction;
            _open.Disabled = false;
            if (StructuredData.IsYaml(_foundingPair.Path))
            {
                _relation.Text = Loc.Format("scenario.sheet.edit_raw_fmt", _foundingPair.Path);
                return;
            }
            _pair.Text = _patron.Country + "  →  " + _partnerLabels[_foundingPair.Tag];
            _editTie.Disabled = false;
            _add.Disabled = _patron.Active;
            _remove.Disabled = !_patron.Active;
            _relation.Text = Loc.Format(_patron.Active ? "scenario.patron.active" : "scenario.patron.add",
                _patron.Country, _foundingPair.Tag);
        }

        private void ChangePatron(bool add)
        {
            if (_country.Selected < 0 || _other.Selected < 0) { RefreshLink(); return; }
            if (_patron is not { } pair || !ApplyFigures()) return;
            if (!add && !_confirmPatron)
            {
                _confirmPatron = true;
                _remove.Text = Loc.Get("scenario.patron.confirm");
                _relation.Text = Loc.Format("scenario.patron.remove", pair.Country, pair.Faction.Tag);
                return;
            }
            try
            {
                _draft.SetPatron(pair, add);
                FillPartyNames();
                Refresh();
                RefreshLink();
                Status(Loc.Get("scenario.patron.changed"));
            }
            catch (Exception ex) { RefreshLink(); Status(ex.Message, true); }
        }
    }
}
