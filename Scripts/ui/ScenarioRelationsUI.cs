using System;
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
    private void EditStartingRelations()
    {
        _map.FinishStroke();
        var (window, rows) = EditorDialog("ScenarioRelations", "Relations at the start", 760, 680);
        rows.AddChild(Caption("Wars, alliances and dependencies the scenario opens with. Pick the first country as the paint target and click a province of the second: both are filled in here."));

        var countries = Draft.Countries.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        OptionButton CountryPicker(string id, int preferredMapIndex)
        {
            var picker = new OptionButton { Name = id, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(220, 40) };
            for (var i = 0; i < countries.Length; i++) picker.AddItem($"{countries[i].Name} ({countries[i].Tag})", i);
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
        adder.AddChild(FieldCaption("Relation"));
        var kind = new OptionButton { Name = "RelationKind", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 40) };
        var kindLabels = new[] { "is at war with (attacks)", "is allied with", "has a truce with", "has a non-aggression pact with", "guarantees", "holds as a dependency" };
        for (var i = 0; i < kindLabels.Length; i++) kind.AddItem(Loc.Get(kindLabels[i]), i);
        adder.AddChild(kind);
        adder.AddChild(FieldCaption("Second country"));
        var second = CountryPicker("RelationSecond", _inspectedProvince > 0 ? Draft.OwnerAt(_inspectedProvince) : -1);
        adder.AddChild(second);
        adder.AddChild(FieldCaption("Details"));
        var detailRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        adder.AddChild(detailRow);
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
        void Refresh()
        {
            foreach (var child in list.GetChildren()) child.QueueFree();
            var relations = Draft.StartingRelations();
            if (relations.Count == 0) list.AddChild(Caption("The scenario opens at peace: no relations are set yet."));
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
        rows.AddChild(Caption("Saved with the scenario. Ctrl+Z undoes a change here as on the map."));
        var close = ActionButton("CloseRelations", "Close", () => window.QueueFree());
        rows.AddChild(close);
        window.PopupCentered();
    }

    private string Describe(Simulation.ScenarioMapDraft.StartingRelation relation)
    {
        string Name(string tags) => string.Join(", ", tags.Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(tag => Draft.Countries.FirstOrDefault(c => c.Tag == tag)?.Name ?? tag));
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
