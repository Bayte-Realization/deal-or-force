// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private sealed partial class WorkshopProbe
    {
        internal async Task LatePartners()
        {
            Enter("HistorySheetCountrySearch", "GZA");
            Enter("HistorySheetPartnerSearch", "ISR");
            await owner.Wait(.3);
            var fields = Find<Control>("HistorySheetCash");
            var action = Find<Button>("HistorySheetEdit");
            var add = Find<Button>("HistorySheetAdd");
            owner.Check(!fields.IsVisibleInTree() && Find<Label>("HistoryPartyInfo").IsVisibleInTree() &&
                !action.Disabled && add.Disabled, "parental war opens its faction sheet instead of adding a contradictory pact");
            await owner.Capture("scenario-workshop-parties");
            owner.Check(Find<OptionButton>("HistorySheetExisting").ItemCount >= 4, "list includes the founding war");
            await Click("HistorySheetEdit");
            owner.Check(Find<LineEdit>("RecordSearch").Text == "GZA / ISR" &&
                Find<Label>("RecordTitle").Text.StartsWith("GZA / ISR", StringComparison.Ordinal),
                "parental action opens the right actor in the source file");
            Find<Button>("CloseRecords").EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.25);
            Enter("HistorySheetCountrySearch", "ISR");
            Select("HistorySheetExisting", Loc.Get("scenario.faction.war") + " · GZA");
            await owner.Wait(.3);
            owner.Check(Find<LineEdit>("RecordSearch").Text == "GZA / ISR", "parent can edit the same war from its list");
            Find<Button>("CloseRecords").EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.25);
            Enter("HistorySheetCountrySearch", "HMS");
            Enter("HistorySheetPartnerSearch", "QAT");
            await owner.Wait(.25);
            owner.Check(!fields.IsVisibleInTree() && !Find<Button>("HistoryPartyTerms").IsVisibleInTree() &&
                !add.Disabled, "a movement can negotiate without a fictitious country budget");
            await Click("HistorySheetAdd");
            owner.Check(add.Disabled && !Find<Button>("HistorySheetRemove").Disabled, "movement pact is editable");
            await owner.Capture("scenario-workshop-movement");
            await Click("HistorySheetRemove");
            Enter("HistorySheetCountrySearch", "PSE");
            Enter("HistorySheetPartnerSearch", "GZA");
            await owner.Wait(.25);
            owner.Check(fields.IsVisibleInTree() && !action.Disabled &&
                Find<Label>("HistorySheetRelation").Text.Contains("00_factions.json", StringComparison.Ordinal),
                "a country can find existing tension from its partner's faction file");
        }
    }
}
