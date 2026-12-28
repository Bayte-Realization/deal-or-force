// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Party = DealOrForce.Simulation.ScenarioHistoryDraft.Party;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private readonly Dictionary<string, string> _partnerLabels = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Party> _parties = new(StringComparer.OrdinalIgnoreCase);
        private VBoxContainer _countryFigures, _partyInfo;
        private Label _partySummary;
        private Button _partyButton;
        private Party _foundingPair;
        private Party[] _family = [];

        private void BuildPartyInfo(Container panel)
        {
            _partyInfo = Column(panel);
            _partySummary = Title("", 17, Ui.Colour("text.body_soft"));
            _partySummary.Name = "HistoryPartyInfo";
            _partyInfo.AddChild(_partySummary);
            _partyButton = AddButton(_partyInfo, "HistoryPartyTerms", Loc.Get("scenario.faction.title"),
                () => EditParty(_parties[_tag]));
        }

        private void FillPartyNames()
        {
            _parties.Clear();
            _partnerLabels.Clear();
            foreach (var (tag, name) in _labels) _partnerLabels[tag] = name;
            foreach (var party in _draft.AdditionalParties())
            {
                _parties[party.Tag] = party;
                var type = Loc.Get(party.Parent.Length > 0 ? "scenario.party.faction" : "scenario.party.movement");
                _partnerLabels[party.Tag] = $"{party.Tag}  ·  {Loc.Get(party.Name)}  ·  {type}";
            }
        }

        private static string Stance(Party actor) => actor.Stance == "truce"
            ? Loc.Format(Simulation.Plural.Key("scenario.tie.days_left", actor.TruceDays), actor.TruceDays)
            : Loc.Get("scenario.faction." + actor.Stance);

        private string RelativeTag(Party party) => party.Tag == _tag ? party.Parent : party.Tag;

        private void RelatedParties()
        {
            _family = _parties.Values.Where(p => p.Parent == _tag || p.Tag == _tag)
                .Where(p => _partnerLabels.ContainsKey(RelativeTag(p))).ToArray();
            _patrons = _draft.PatronsFor(_tag).Where(pair => _labels.ContainsKey(pair.Country)).ToArray();
            var count = _countryTies.Length + _family.Length + _patrons.Length;
            _related.AddItem(Loc.Format("scenario.tie.all", _tag, count));
            _related.Disabled = _draft.NeutralStart || count == 0;
        }

        private void AddPartyRows()
        {
            foreach (var party in _family)
            {
                var other = RelativeTag(party);
                _related.AddItem(Stance(party) + " · " + _partnerLabels.GetValueOrDefault(other, other));
            }
            foreach (var pair in _patrons)
                _related.AddItem(Loc.Get("scenario.patron.mode") + " · " + _partnerLabels[pair.Partner(_tag)]);
        }

        private void EditFamily(int index)
        {
            var selected = _family[index];
            if (ChoosingPatron) _kind.Select((int)ScenarioHistoryDraft.LinkKind.War);
            _partnerSearch.Text = "";
            _partner = RelativeTag(selected);
            Filter(_other, "", ChangePartner);
            RefreshLink();
            EditParty(selected);
        }

        private void PresentParty(bool ordinary)
        {
            _countryFigures.Visible = ordinary;
            _partyInfo.Visible = !ordinary;
            if (ordinary) return;
            var actor = _parties[_tag];
            _partyButton.Visible = actor.Path.Length > 0;
            _partySummary.Text = _partyButton.Visible
                ? Loc.Format("scenario.party.details", _partnerLabels.GetValueOrDefault(actor.Parent, actor.Parent), Stance(actor)) +
                    "\n" + Loc.Get("scenario.patron.guide")
                : Loc.Get("scenario.party.support");
        }

        private bool DescribeFoundingPair(ScenarioHistoryDraft.Link active)
        {
            if (active is not null) return false;
            var party = _family.FirstOrDefault(p => RelativeTag(p) == _partner);
            if (!ScenarioHistoryDraft.SetByFaction(party, SelectedKind)) return false;
            _foundingPair = party;
            _open.Disabled = _editTie.Disabled = false;
            _relation.Text = Loc.Format("scenario.party.change", Stance(party));
            return true;
        }

        private void EditSelectedTie()
        {
            if (_foundingPair is { } party) EditParty(party);
            else ShowTies(_link);
        }

        private void EditParty(Party party)
        {
            if (!ApplyFigures()) return;
            if (StructuredData.IsYaml(party.Path)) { Switch("factions", party.Path); return; }
            try
            {
                var book = _draft.FactionRecords(party.Path);
                ScenarioMapEditor.OpenRecords(_rows, "scenario.faction.title", book, () =>
                {
                    if (!Live) return;
                    FillRoster();
                    LoadFigures(_tag);
                    Refresh();
                    RefreshLink();
                }, $"{party.Tag} / {party.Parent}");
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }
    }
}
