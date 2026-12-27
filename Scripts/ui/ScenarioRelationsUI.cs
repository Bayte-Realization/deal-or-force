using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The scenario's first morning, between countries: who is at war with whom, allied, at truce, bound by a
/// non-aggression pact, guaranteed, or answering to another. The two countries come from the map - the paint
/// target and the country of the selected province - so an author picks them by clicking, not by tag.
/// </summary>
public partial class ScenarioMapEditor
{
    private void EditOpeningDocuments()
    {
        _map.FinishStroke();
        var (window, rows) = EditorDialog("ScenarioHistoryFiles", "History files", 870, 680);
        rows.AddChild(Caption(Draft.UsesHistoryFiles
            ? "Edit the lists below. Apply to the draft, then save the scenario to write both files."
            : "This older scenario stores the lists in scenario.json. Apply to the draft, then save to keep that layout."));
        var tabs = new TabContainer { Name = "HistoryTabs", SizeFlagsVertical = SizeFlags.ExpandFill };
        rows.AddChild(tabs);
        var edits = new Dictionary<string, CodeEdit>();
        foreach (var (path, text) in Draft.OpeningDocuments())
        {
            var tab = new VBoxContainer();
            tabs.AddChild(tab);
            var diplomacy = path.StartsWith("history/diplomacy/", StringComparison.Ordinal);
            tabs.SetTabTitle(tabs.GetTabCount() - 1, Loc.Get(diplomacy ? "Diplomacy" : "Wars"));
            var file = new LineEdit
            {
                Text = Draft.UsesHistoryFiles ? path : $"scenarios/{Draft.Id}/scenario.json",
                Editable = false, SelectAllOnFocus = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            tab.AddChild(file);
            var edit = new CodeEdit
            {
                Name = diplomacy ? "StartingDiplomacy" : "StartingWars",
                Text = text, GuttersDrawLineNumbers = true,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            tab.AddChild(edit);
            edits.Add(path, edit);
        }
        var error = Caption("");
        error.AddThemeColorOverride("font_color", Ui.Colour("state.negative"));
        rows.AddChild(error);
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        rows.AddChild(actions);
        actions.AddChild(ActionButton("CancelHistoryEdit", "Cancel", () => window.QueueFree()));
        var apply = ActionButton("ApplyHistoryEdit", "Apply to draft", () =>
        {
            try
            {
                Draft.ApplyOpeningDocuments(edits.ToDictionary(p => p.Key, p => p.Value.Text));
                RefreshStatus();
                window.QueueFree();
            }
            catch (Exception ex) { error.Text = Loc.Get("Could not apply changes") + Loc.Colon + ex.Message; }
        });
        DealOrForceGame.StyleButton(apply, true);
        actions.AddChild(apply);
        window.PopupCentered();
    }

    private void EditStartingRelations()
    {
        _map.FinishStroke();
        var (window, pages) = EditorDialog("ScenarioRelations", "Relations at the start", 878, 680);
        var rows = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        pages.AddChild(rows);
        rows.AddThemeConstantOverride("separation", 6);
        var neutral = new CheckButton
        {
            Name = "ScenarioNeutralStart",
            Text = Loc.Get("Neutral start"),
            ButtonPressed = Draft.NeutralStart,
            CustomMinimumSize = new Vector2(0, 40),
            ActionMode = BaseButton.ActionModeEnum.Release
        };
        rows.AddChild(neutral);
        var explanation = Caption(Draft.NeutralStart ? "scenario.pair.neutral" : "scenario.pair.layer");
        rows.AddChild(explanation);

        var countries = Draft.Countries.OrderBy(c => Loc.Get(c.Name), StringComparer.CurrentCultureIgnoreCase).ToArray();
        OptionButton CountryPicker(string id, int preferredMapIndex)
        {
            var picker = new OptionButton { Name = id, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(220, 40), FitToLongestItem = false };
            for (var i = 0; i < countries.Length; i++) picker.AddItem($"{Loc.Get(countries[i].Name)} ({countries[i].Tag})", i);
            var chosen = Array.FindIndex(countries, c => c.MapIndex == preferredMapIndex);
            if (chosen >= 0) picker.Select(chosen);
            return picker;
        }

        var adder = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        adder.AddThemeConstantOverride("h_separation", 12);
        adder.AddThemeConstantOverride("v_separation", 8);
        rows.AddChild(adder);
        adder.AddChild(FieldCaption("First country"));
        var first = CountryPicker("RelationFirst", _owner);
        adder.AddChild(first);
        adder.AddChild(FieldCaption("Second country"));
        var second = CountryPicker("RelationSecond", _inspectedProvince > 0 ? Draft.OwnerAt(_inspectedProvince) : -1);
        if (second.Selected == first.Selected && countries.Length > 1)
            second.Select((first.Selected + 1) % countries.Length);
        adder.AddChild(second);
        var refreshPair = BuildPairPicker(rows, first, second, countries, neutral);
        rows.AddChild(new HSeparator());
        var extra = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        extra.AddThemeConstantOverride("h_separation", 12);
        extra.AddThemeConstantOverride("v_separation", 6);
        rows.AddChild(extra);
        extra.AddChild(FieldCaption("Relation"));
        var kind = new OptionButton { Name = "RelationKind", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 40) };
        var kindLabels = new[] { "is at war with (attacks)", "is allied with", "has a truce with", "has a non-aggression pact with", "guarantees", "holds as a dependency" };
        for (var i = 0; i < kindLabels.Length; i++) kind.AddItem(Loc.Get(kindLabels[i]), i);
        extra.AddChild(kind);
        extra.AddChild(FieldCaption("Details"));
        var detailRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        extra.AddChild(detailRow);
        var detail = new LineEdit { Name = "RelationDetail", PlaceholderText = Loc.Get("Name of the war or alliance (optional)"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 40) };
        detailRow.AddChild(detail);
        var subjectKind = new OptionButton { Name = "RelationSubjectKind", Visible = false, CustomMinimumSize = new Vector2(200, 40) };
        foreach (var id in SubjectCatalog.All.Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal)) subjectKind.AddItem(id);
        detailRow.AddChild(subjectKind);
        void KindChanged(long index)
        {
            var k = Simulation.ScenarioMapDraft.RelationKinds[(int)index];
            subjectKind.Visible = k == "subject";
            detail.Visible = k is "war" or "alliance" or "truce";
            detail.PlaceholderText = Loc.Get(k == "truce" ? "Days of truce (365)" : "Name of the war or alliance (optional)");
            detail.Text = "";
        }
        kind.ItemSelected += KindChanged;
        KindChanged(0);

        var error = Caption("");
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        neutral.Toggled += enabled =>
        {
            Draft.SetNeutralStart(enabled);
            explanation.Text = Loc.Get(enabled ? "scenario.pair.neutral" : "scenario.pair.layer");
            refreshPair();
            Refresh();
            RefreshStatus();
        };
        void Refresh()
        {
            foreach (var child in list.GetChildren()) child.QueueFree();
            var relations = Draft.StartingRelations();
            if (relations.Count == 0) list.AddChild(Caption(Draft.NeutralStart
                ? "No exceptions. All countries start neutral."
                : "No additional relations. The starting world keeps its existing diplomacy."));
            foreach (var relation in relations)
            {
                var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                row.AddThemeConstantOverride("separation", 10);
                list.AddChild(row);
                var text = Caption(Describe(relation));
                text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.AddChild(text);
                var captured = relation;
                row.AddChild(ActionButton("RemoveRelation", "Remove", () =>
                {
                    Draft.RemoveStartingRelation(captured);
                    Refresh();
                    RefreshStatus();
                }));
            }
        }

        var add = ActionButton("AddRelation", "Add relation", () =>
        {
            try
            {
                if (first.Selected < 0 || second.Selected < 0) throw new InvalidOperationException(Loc.Get("Choose two countries."));
                var k = Simulation.ScenarioMapDraft.RelationKinds[kind.Selected];
                var value = k == "subject" ? subjectKind.GetItemText(Math.Max(0, subjectKind.Selected)) : detail.Text;
                Draft.AddStartingRelation(k, countries[first.Selected].Tag, countries[second.Selected].Tag, value);
                error.Text = "";
                Refresh();
                RefreshStatus();
            }
            catch (Exception e) { error.Text = Loc.Get("Could not apply changes") + ": " + Loc.Get(e.Message); }
        });
        DealOrForceGame.StyleButton(add, true);
        rows.AddChild(add);
        rows.AddChild(error);
        rows.AddChild(new HSeparator());
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill };
        rows.AddChild(scroll);
        scroll.AddChild(list);
        Refresh();
        rows.AddChild(Caption("Changes stay in the draft. Close this window and use Undo to reverse an edit."));
        var close = ActionButton("CloseRelations", "Close", () => window.QueueFree());
        rows.AddChild(close);
        window.PopupCentered();
    }

    private string Describe(Simulation.ScenarioMapDraft.StartingRelation relation)
    {
        string Name(string tags) => string.Join(", ", tags.Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(tag => Loc.Get(Draft.Countries.FirstOrDefault(c => c.Tag == tag)?.Name ?? tag)));
        var (a, b) = (Name(relation.A), Name(relation.B));
        var named = relation.Detail.Length > 0 && relation.Kind is "war" or "alliance" ? $" — {relation.Detail}" : "";
        return relation.Kind switch
        {
            "war" => Loc.Format("{0} attacks {1}", a, b) + named,
            "alliance" => Loc.Format("{0} and {1} are allies", a, b) + named,
            "truce" => Loc.Format("{0} and {1}: truce for {2} days", a, b, relation.Detail),
            "pact" => Loc.Format("{0} and {1}: non-aggression pact", a, b),
            "guarantee" => Loc.Format("{0} guarantees {1}", a, b),
            "subject" => Loc.Format("{1} answers to {0} ({2})", a, b, relation.Detail),
            _ => relation.Kind
        };
    }
}
