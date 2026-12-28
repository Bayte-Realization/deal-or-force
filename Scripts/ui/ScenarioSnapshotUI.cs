// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private static string PairLabel(string key) => Loc.Get("scenario.pair." + key);

    private Action BuildPairPicker(VBoxContainer rows, OptionButton first, OptionButton second,
        ScenarioMapDraft.Country[] countries, CheckButton neutral)
    {
        var line = new HBoxContainer { Name = "SnapshotSelection" };
        rows.AddChild(line);
        var saved = new OptionButton { Name = "SnapshotPartners", FitToLongestItem = false,
            CustomMinimumSize = new Vector2(0, 42), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var info = Caption("");
        info.Name = "SnapshotSummary";
        line.AddChild(saved);
        Button edit = null;
        edit = ActionButton("SnapshotPair", PairLabel("edit"), Open);
        line.AddChild(edit);
        rows.AddChild(info);
        DealOrForceGame.StyleButton(edit, true);
        first.ItemSelected += _ => Refresh();
        second.ItemSelected += _ => Refresh();
        saved.ItemSelected += index =>
        {
            if (index <= 0) return;
            second.Select(saved.GetItemId((int)index));
            Refresh();
        };
        Refresh();
        return Refresh;

        void Refresh()
        {
            line.Visible = info.Visible = !neutral.ButtonPressed;
            if (!line.Visible || first.Selected < 0 || second.Selected < 0) return;
            var a = countries[first.Selected].Tag;
            var b = countries[second.Selected].Tag;
            var partners = Draft.StoredPartners(a).ToHashSet(StringComparer.OrdinalIgnoreCase);
            saved.Clear();
            saved.AddItem(Loc.Format("scenario.pair.contacts", a, partners.Count), countries.Length);
            for (var i = 0; i < countries.Length; i++)
            {
                if (!partners.Contains(countries[i].Tag)) continue;
                saved.AddItem(second.GetItemText(i), i);
            }
            saved.Disabled = partners.Count == 0;
            edit.Disabled = a == b;
            edit.Text = PairLabel(partners.Contains(b) ? "edit" : "add");
            info.Text = a == b ? Loc.Get("Choose two countries.") : DescribePair(Draft.ReadSnapshotPair(a, b));
        }

        void Open()
        {
            if (neutral.ButtonPressed || first.Selected < 0 || second.Selected < 0 || first.Selected == second.Selected) return;
            var index = first.Selected;
            var partner = second.Selected;
            var source = Draft.ReadSnapshotPair(countries[index].Tag, countries[partner].Tag);
            var heading = first.GetItemText(index) + "   ↔   " + second.GetItemText(partner);
            ShowSnapshotPair(rows, source, heading, () => { Refresh(); RefreshStatus(); });
        }
    }

    private static string DescribePair(ScenarioMapDraft.SavedPair pair)
    {
        var terms = pair.Terms;
        var state = PairLabel(terms.Stance.ToString());
        var summary = Loc.Format("scenario.pair.current", state, terms.Opinion, terms.Tension);
        if (terms.Trade) summary += " · " + PairLabel("trade");
        if (terms.Pact) summary += " · " + PairLabel("pact");
        return summary;
    }

    private void ShowSnapshotPair(VBoxContainer rows, ScenarioMapDraft.SavedPair pair, string heading, Action refresh)
    {
        var view = new VBoxContainer { Name = "SnapshotSheet", SizeFlagsVertical = SizeFlags.ExpandFill };
        var window = rows.GetWindow();
        rows.GetParent().AddChild(view);
        rows.Hide();
        var title = Caption(heading);
        title.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
        view.AddChild(title);
        var tabs = new TabContainer { Name = "SnapshotTabs", SizeFlagsVertical = SizeFlags.ExpandFill };
        view.AddChild(tabs);
        var form = new PairSheet(pair.Terms);
        form.Build(tabs, pair.First, pair.Second, window.Size.X);
        var raw = BuildPairSource(tabs, pair.Json);
        var trade = new SnapshotTradeSheet(Draft.ReadSnapshotTrade(pair));
        trade.Build(tabs, form.Trade, pair.First, pair.Second, window.Size.X);
        var missions = new SnapshotMissionSheet(Draft.ReadSnapshotMissions(pair));
        missions.Build(tabs, pair.First, pair.Second, window.Size.X);
        // CodeEdit normalizes Windows newlines. Compare against what the widget
        // actually loaded so the untouched JSON tab never shadows the form.
        var initialText = raw.Text;
        var status = Caption("");
        status.Name = "SnapshotStatus";
        view.AddChild(status);
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        view.AddChild(actions);
        actions.AddChild(ActionButton("CancelSnapshot", "Cancel", Close));
        var apply = ActionButton("ApplySnapshot", "Apply to draft", Apply);
        actions.AddChild(apply);
        DealOrForceGame.StyleButton(apply, true);

        void Close()
        {
            view.Hide();
            view.QueueFree();
            rows.Show();
            refresh();
        }

        async void Apply()
        {
            if (window.HasMeta("draft_busy")) return;
            window.SetMeta("draft_busy", true);
            actions.Hide();
            tabs.Hide();
            status.Text = PairLabel("busy");
            status.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
            try
            {
                var draft = Draft;
                var terms = form.Read();
                var offer = terms.Trade ? trade.Changes() : null;
                var assignments = missions.Changes();
                var json = raw.Text;
                if (json != initialText && (terms != pair.Terms || offer is not null || assignments is not null))
                    throw new InvalidOperationException(PairLabel("mixed"));
                await Task.Run(() =>
                {
                    if (json != initialText) draft.EditSnapshotPair(pair, json);
                    else draft.EditSnapshotPair(pair, terms, offer, assignments);
                });
                if (IsInstanceValid(view) && view.IsInsideTree()) Close();
            }
            catch (Exception ex)
            {
                if (!IsInstanceValid(status)) return;
                status.Text = Loc.Get("Could not apply changes") + Loc.Colon + ex.Message;
                status.AddThemeColorOverride("font_color", Ui.Colour("state.negative"));
                actions.Show();
                tabs.Show();
            }
            finally
            {
                if (IsInstanceValid(window)) window.RemoveMeta("draft_busy");
            }
        }
    }

    private static CodeEdit BuildPairSource(TabContainer tabs, string json)
    {
        var raw = new VBoxContainer();
        tabs.AddChild(raw);
        tabs.SetTabTitle(1, PairLabel("advanced"));
        raw.AddChild(Caption(PairLabel("hint")));
        var field = new CodeEdit { Name = "SnapshotJson", Text = json, GuttersDrawLineNumbers = true,
            SizeFlagsVertical = SizeFlags.ExpandFill };
        raw.AddChild(field);
        return field;
    }

    private sealed class PairSheet(ScenarioSnapshotTerms initial)
    {
        internal CheckBox Trade => _switches["trade"];
        private readonly Dictionary<string, (LineEdit Field, float Value)> _values = new();
        private readonly Dictionary<string, CheckBox> _switches = new();
        private readonly OptionButton _stance = new()
        {
            Name = "SnapshotStance", FitToLongestItem = false, CustomMinimumSize = new Vector2(106, 42),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };

        internal void Build(TabContainer tabs, string first, string second, int width)
        {
            var scroll = new ScrollContainer { Name = "SnapshotTerms", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            tabs.AddChild(scroll);
            tabs.SetTabTitle(0, PairLabel("form"));
            var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            scroll.AddChild(box);
            var grid = new GridContainer { Columns = width >= 725 ? 4 : 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 10);
            box.AddChild(grid);
            grid.AddChild(FieldCaption(PairLabel("stance")));
            foreach (var value in Enum.GetValues<DiplomaticStance>())
            {
                _stance.AddItem(PairLabel(value.ToString()), (int)value);
                _stance.SetItemDisabled((int)value, value == DiplomaticStance.AtWar);
            }
            _stance.Select((int)initial.Stance);
            _stance.Disabled = initial.Stance == DiplomaticStance.AtWar;
            grid.AddChild(_stance);
            Number(grid, "opinion", initial.Opinion);
            Number(grid, "tension", initial.Tension);
            Number(grid, "floor", initial.Structural);
            Number(grid, "truce", initial.TruceDays);
            Number(grid, "cohesion", initial.Cohesion * 100);
            var mutual = new HBoxContainer();
            box.AddChild(mutual);
            Toggle(mutual, "pact", initial.Pact);
            Toggle(mutual, "trade", initial.Trade);
            box.AddChild(new HSeparator());
            var sides = new BoxContainer { Vertical = width < 664 };
            sides.AddThemeConstantOverride("separation", 12);
            box.AddChild(sides);
            Side(sides, "1", first, initial.First);
            Side(sides, "2", second, initial.Second);
            box.AddChild(Caption(PairLabel("time")));
        }

        private void Side(Container parent, string suffix, string tag, SnapshotSide input)
        {
            var side = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            parent.AddChild(side);
            var title = Caption(tag);
            title.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
            side.AddChild(title);
            var line = new HBoxContainer();
            side.AddChild(line);
            Number(line, "grievance", input.Grievance, suffix);
            Toggle(side, "guarantee", input.Guarantee, suffix);
            Toggle(side, "passage", input.Passage, suffix);
            Toggle(side, "embargo", input.Embargo, suffix);
        }

        private void Number(Container grid, string key, float value, string suffix = "")
        {
            grid.AddChild(FieldCaption(PairLabel(key)));
            var field = new LineEdit { Name = "Snapshot_" + key + suffix, Text = Fmt.Number(value, "0.##"),
                SelectAllOnFocus = true, CustomMinimumSize = new Vector2(104, 42), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddChild(field);
            _values[key + suffix] = (field, value);
        }

        private void Toggle(Container box, string key, bool active, string suffix = "")
        {
            var field = new CheckBox { Name = "Snapshot_" + key + suffix, Text = PairLabel(key),
                ButtonPressed = active, CustomMinimumSize = new Vector2(0, 40), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            box.AddChild(field);
            _switches[key + suffix] = field;
        }

        private float Value(string key)
        {
            var (field, old) = _values[key];
            if (field.Text == Fmt.Number(old, "0.##")) return old;
            if (float.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
                out var number) && float.IsFinite(number)) return number;
            throw new InvalidOperationException(Loc.Format("scenario.pair.number", PairLabel(key.TrimEnd('1', '2'))));
        }

        private bool On(string key) => _switches[key].ButtonPressed;

        private SnapshotSide ReadSide(string suffix) =>
            new(Value("grievance" + suffix), On("guarantee" + suffix), On("passage" + suffix), On("embargo" + suffix));

        internal ScenarioSnapshotTerms Read()
        {
            var days = Value("truce");
            if (days != MathF.Truncate(days)) throw ScenarioSnapshotTerms.Invalid("scenario.pair.truce");
            var cohesion = Value("cohesion");
            return new((DiplomaticStance)_stance.GetSelectedId(), Value("opinion"), Value("tension"), Value("floor"),
                cohesion == initial.Cohesion * 100 ? initial.Cohesion : cohesion / 100, checked((int)days),
                On("pact"), On("trade"), ReadSide("1"), ReadSide("2"));
        }
    }
}
