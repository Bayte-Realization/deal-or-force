// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private sealed partial class WorkshopProbe
    {
        private int _patronTruce;
        private string _patron;

        internal async Task Patronage()
        {
            Enter("HistorySheetCountrySearch", "SYR");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.truce"));
            foreach (var tag in new[] { "SIG", "SDF", "HTS" })
            {
                Enter("HistorySheetPartnerSearch", tag);
                owner.Check(!Find<Button>("HistorySheetEdit").Disabled && Find<Button>("HistorySheetAdd").Disabled,
                    tag + " has an editable founding status with SYR");
            }
            await Click("HistorySheetEdit");
            owner.Check(Find<LineEdit>("RecordSearch").Text == "HTS / SYR", "opening terms target the selected pair");
            Select("Record_relation", Loc.Get("scenario.faction.truce"));
            _patronTruce = Find<LineEdit>("Record_truce_days").Text == "143" ? 144 : 143;
            Enter("Record_truce_days", "0");
            Find<Button>("ApplyRecord").EmitSignal(BaseButton.SignalName.Pressed);
            owner.Check(Find<Button>("CloseRecords").Disabled, "invalid truce stays in the form for repair");
            Enter("Record_truce_days", _patronTruce.ToString());
            Find<Button>("ApplyRecord").EmitSignal(BaseButton.SignalName.Pressed);
            owner.Check(!Find<Button>("CloseRecords").Disabled, "valid truce applied in the form");
            Find<Button>("CloseRecords").EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.25);
            CheckTruceLabel();

            Enter("HistorySheetCountrySearch", "HTS");
            Select("HistorySheetKind", Loc.Get("scenario.patron.mode"));
            var add = Find<Button>("HistorySheetAdd");
            var remove = Find<Button>("HistorySheetRemove");
            foreach (var tag in new[] { "ISL", "URY", "NZL" })
            {
                Enter("HistorySheetPartnerSearch", tag);
                if (!add.Disabled) { _patron = tag; break; }
            }
            if (_patron is null) throw new InvalidOperationException("No patron available for workshop probe.");
            await owner.Wait(.25);
            await Click("HistorySheetAdd");
            owner.Check(add.Disabled && !remove.Disabled, "adding a patron makes one live relationship");
            await Click("HistorySheetRemove");
            owner.Check(remove.Text == Loc.Get("scenario.patron.confirm"), "removal needs a second press");
            Enter("HistorySheetPartnerSearch", "no_such_partner");
            owner.Check(add.Disabled && remove.Disabled, "an empty search cannot remove the previous partner");
            Enter("HistorySheetPartnerSearch", _patron);
            owner.Check(!remove.Disabled && remove.Text == Loc.Get("scenario.sheet.remove"),
                "returning from an empty search cancels confirmation");
            await Click("HistorySheetRemove");
            ChooseExistingPatron();
            await owner.Wait(.25);
            owner.Check(!remove.Disabled && remove.Text == Loc.Get("scenario.sheet.remove"),
                "reversing sides cancels the pending removal");
            await owner.Capture("scenario-workshop-patron");
            await Click("HistorySheetRemove");
            await Click("HistorySheetRemove");
            owner.Check(!add.Disabled && remove.Disabled, "the country can remove the faction's patronage");
            await Click("HistorySheetAdd");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.pact"));
        }

        private void ChooseExistingPatron()
        {
            Enter("HistorySheetCountrySearch", _patron);
            Select("HistorySheetExisting", Loc.Get("scenario.patron.mode") + " · HTS");
        }

        private void CheckTruceLabel()
        {
            var duration = Loc.Format(Simulation.Plural.Key("scenario.tie.days_left", _patronTruce), _patronTruce);
            owner.Check(Find<Label>("HistorySheetRelation").Text.Contains(duration), "opening truce shows its actual duration");
        }

        private void CheckPatronRestored()
        {
            ChooseExistingPatron();
            owner.Check(!Find<Button>("HistorySheetRemove").Disabled &&
                Find<Label>("HistorySheetPair").Text.StartsWith(_patron + "  →  HTS", StringComparison.Ordinal),
                "the saved patron has the same direction after reopening");
            Enter("HistorySheetCountrySearch", "SYR");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.truce"));
            CheckTruceLabel();
            Enter("HistorySheetCountrySearch", "KOR");
            Enter("HistorySheetPartnerSearch", "JPN");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.pact"));
        }

        private void VerifyPatronArchive(string root, string id)
        {
            var destination = Path.Combine(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS"),
                "workshop-package-" + id);
            var archive = ModPackageTools.Export(root, destination);
            using var stream = File.OpenRead(archive);
            var copy = ModPackageTools.Import(stream, Path.Combine(destination, "mods"), false, Path.Combine(destination, "profile.json"));
            var entry = ScenarioLibrary.Discover([copy.Folder], null).Single(item => item.Id == id);
            var draft = ScenarioHistoryDraft.Open(entry, copy.Folder, "ignored", nativeCopy: true);
            var faction = draft.ParentTie("HTS", "SYR");
            owner.Check(copy.Selected && !draft.NeutralStart && draft.PatronBetween("HTS", _patron).Active &&
                faction.Stance == "truce" && faction.TruceDays == _patronTruce,
                "the exported and reimported .dofmod retains both patron and truce");
        }
    }
}
