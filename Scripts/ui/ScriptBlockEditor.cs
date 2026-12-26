using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The condition and effect builder: a block of a file ("trigger" or "effects") as rows a person reads and changes
/// — "Stability · at least · 40 %", "Treasury · add · 5 bn", "Switch mechanics on · Aviation ×" — and a button that
/// picks a new row from the whole catalogue (<see cref="ScriptVocabulary"/>), grouped and searchable, with the help
/// line of each. A key the catalogue does not know is kept as it is written and can be edited as text. Under the
/// rows the block is read out the way the game reads it, with the game's own complaints. Until 2 December this was
/// JSON by hand. Used by the event editor; decisions and technologies take the same block.
/// </summary>
public partial class ScriptBlockEditor : VBoxContainer
{
    public enum BlockMode { Conditions, Effects }

    private BlockMode _mode;
    private JsonObject _block = new();
    private Action<JsonObject> _changed;
    private Campaign _world;
    private VBoxContainer _rows;
    private Label _readsAs, _complaints;

    /// <summary>Show <paramref name="block"/>; every change hands the new block to <paramref name="changed"/>.</summary>
    public void Setup(BlockMode mode, JsonObject block, Action<JsonObject> changed, Campaign world)
    {
        _mode = mode;
        _block = block?.DeepClone().AsObject() ?? new JsonObject();
        _changed = changed;
        _world = world;
        AddThemeConstantOverride("separation", 6);
        _rows = new VBoxContainer { Name = "Rows", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _rows.AddThemeConstantOverride("separation", 4);
        AddChild(_rows);
        var add = Button(mode == BlockMode.Conditions ? "Add a condition…" : "Add an effect…", OpenPicker);
        add.Name = mode == BlockMode.Conditions ? "AddCondition" : "AddEffect";
        add.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        AddChild(add);
        _readsAs = Text("", "text.muted");
        _readsAs.Name = "ReadsAs";
        AddChild(_readsAs);
        _complaints = Text("", "state.warning");
        _complaints.Name = "Complaints";
        AddChild(_complaints);
        Rebuild();
    }

    private static Label Text(string text, string colour)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        label.AddThemeColorOverride("font_color", Ui.Colour(colour));
        label.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        return label;
    }

    private static float ControlHeight => PlatformProfile.Current.IsTouchPrimary ? MathF.Max(42f, PlatformProfile.Current.RecommendedCloseButtonPx) : 32f;

    private static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = Loc.Get(text), CustomMinimumSize = new Vector2(0, ControlHeight) };
        DealOrForceGame.StyleButton(button, false);
        button.Pressed += pressed;
        return button;
    }

    private void Commit(JsonObject block)
    {
        _block = block;
        _changed?.Invoke(_block.DeepClone().AsObject());
        Describe();
    }

    /// <summary>A copy of the block with one key's value replaced (or the key renamed), order kept.</summary>
    private JsonObject With(string key, string newKey, JsonNode value)
    {
        var copy = new JsonObject();
        foreach (var (k, v) in _block)
            if (k == key) { if (newKey is not null) copy[newKey] = value; }
            else copy[k] = v?.DeepClone();
        if (!_block.ContainsKey(key) && newKey is not null) copy[newKey] = value;
        return copy;
    }

    private void Rebuild()
    {
        foreach (var child in _rows.GetChildren()) child.QueueFree();
        if (_block.Count == 0)
            _rows.AddChild(Text(_mode == BlockMode.Conditions ? "No conditions: it can happen to any country it is for." : "No effects.", "text.caption"));
        foreach (var (key, value) in _block.ToList())
        {
            if (key.StartsWith("//", StringComparison.Ordinal)) continue;
            _rows.AddChild(_mode == BlockMode.Conditions ? ConditionRow(key, value) : EffectRow(key, value));
        }
        Describe();
    }

    private void Describe()
    {
        if (_mode == BlockMode.Conditions)
        {
            var lines = ScriptVocabulary.DescribeConditions(_block);
            _readsAs.Text = lines.Count == 0 ? "" : Loc.Get("When:") + " " + string.Join("; ", lines);
            var errors = ScriptVocabulary.CheckConditions(_block);
            _complaints.Text = string.Join("\n", errors.Take(4));
        }
        else
        {
            var lines = ScriptVocabulary.DescribeEffects(_block, out var errors);
            _readsAs.Text = lines.Count == 0 ? "" : string.Join("\n", lines.Select(line => "• " + line));
            _complaints.Text = string.Join("\n", errors.Take(4));
        }
        _readsAs.Visible = _readsAs.Text.Length > 0;
        _complaints.Visible = _complaints.Text.Length > 0;
    }

    // ---- one row --------------------------------------------------------------------------

    private HBoxContainer Row(string label, string help)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 8);
        var name = Text(label, "text.bright");
        name.CustomMinimumSize = new Vector2(210, 0);
        name.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        name.TooltipText = Ui.Tip(help);
        name.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(name);
        return row;
    }

    private void RemoveButton(HBoxContainer row, string key)
    {
        var remove = Button("×", () => { Commit(With(key, null, null)); Rebuild(); });
        remove.TooltipText = Ui.Tip(Loc.Get("Remove"));
        remove.CustomMinimumSize = new Vector2(ControlHeight, ControlHeight);
        row.AddChild(remove);
    }

    private static OptionButton Choice(params string[] items)
    {
        var choice = new OptionButton { CustomMinimumSize = new Vector2(0, ControlHeight) };
        foreach (var item in items) choice.AddItem(Loc.Get(item));
        return choice;
    }

    private SpinBox Number(double shown, Action<double> changed)
    {
        var box = new SpinBox
        {
            MinValue = -1e12, MaxValue = 1e12, Step = 0.0001, AllowGreater = true, AllowLesser = true, Value = shown,
            CustomMinimumSize = new Vector2(120, ControlHeight), SizeFlagsHorizontal = SizeFlags.ShrinkBegin
        };
        box.GetLineEdit()?.AddThemeFontOverride("font", PresentationFonts.Tabular());
        box.ValueChanged += value => changed(value);
        return box;
    }

    private static readonly string[] OperationNames = { "add", "change by %", "multiply by", "set to" };

    private Control EffectRow(string key, JsonNode value)
    {
        if (!ScriptVocabulary.TryReadEffectKey(key, out var term, out var operation)) return RawRow(key, value);
        var row = Row(term.Label, ScriptVocabulary.HelpOf(term));
        switch (term.Kind)
        {
            case ScriptTermKind.Number:
            {
                var stored = value is JsonValue v && v.TryGetValue<double>(out var x) ? x : 0;
                if (!term.AddOnly)
                {
                    var op = Choice(OperationNames);
                    op.Select((int)operation);
                    op.ItemSelected += index =>
                    {
                        var next = (ScriptOperation)(int)index;
                        // The value keeps its meaning for a person: 3 % stays 3 %, and a multiplier starts at 1.
                        var shown = ScriptVocabulary.ToShown(term, operation, stored);
                        var restored = next == ScriptOperation.Mult ? 1.0 : ScriptVocabulary.FromShown(term, next, shown);
                        Commit(With(key, ScriptVocabulary.EffectKey(term.Key, next), JsonValue.Create(restored)));
                        Rebuild();
                    };
                    row.AddChild(op);
                }
                row.AddChild(Number(ScriptVocabulary.ToShown(term, operation, stored),
                    shown => Commit(With(key, key, JsonValue.Create(ScriptVocabulary.FromShown(term, operation, shown))))));
                row.AddChild(Text(ScriptVocabulary.UnitText(term, operation), "text.muted"));
                break;
            }
            case ScriptTermKind.Features:
                Chips(row, key, value, FeatureChoices(), ScriptVocabulary.FeatureName, asArray: true);
                break;
            case ScriptTermKind.Modifiers when term.Key == "remove_modifier":
                Chips(row, key, value, ModifierChoices(), ScriptVocabulary.ModifierName, asArray: true);
                break;
            case ScriptTermKind.Modifiers:
                Grants(row, key, value as JsonObject ?? new JsonObject());
                break;
            case ScriptTermKind.IncomePenalty:
            {
                var penalty = value as JsonObject ?? new JsonObject();
                var share = penalty["share"] is JsonValue s && s.TryGetValue<double>(out var sv) ? sv : 0.05;
                var days = penalty["days"] is JsonValue d && d.TryGetValue<int>(out var dv) ? dv : 90;
                row.AddChild(Number(share * 100, shown => Commit(With(key, key, new JsonObject { ["share"] = shown / 100.0, ["days"] = days }))));
                row.AddChild(Text("%", "text.muted"));
                row.AddChild(Number(days, shown => Commit(With(key, key, new JsonObject { ["share"] = share, ["days"] = (int)Math.Round(shown) }))));
                row.AddChild(Text("days", "text.muted"));
                break;
            }
        }
        RemoveButton(row, key);
        return row;
    }

    private Control ConditionRow(string key, JsonNode value)
    {
        if (!ScriptVocabulary.TryReadConditionKey(key, out var term, out var atLeast)) return RawRow(key, value);
        var row = Row(term.Label, ScriptVocabulary.HelpOf(term));
        switch (term.Kind)
        {
            case ScriptTermKind.Number:
            {
                var bound = Choice("at least", "at most");
                bound.Select(atLeast ? 0 : 1);
                var stored = value is JsonValue v && v.TryGetValue<double>(out var x) ? x : 0;
                bound.ItemSelected += index => { Commit(With(key, ScriptVocabulary.ConditionKey(term.Key, index == 0), JsonValue.Create(stored))); Rebuild(); };
                row.AddChild(bound);
                row.AddChild(Number(ScriptVocabulary.ToShown(term, ScriptOperation.Add, stored),
                    shown => Commit(With(key, key, JsonValue.Create(ScriptVocabulary.FromShown(term, ScriptOperation.Add, shown))))));
                row.AddChild(Text(ScriptVocabulary.UnitText(term, ScriptOperation.Add), "text.muted"));
                break;
            }
            case ScriptTermKind.YesNo:
            {
                var yes = Choice("yes", "no");
                yes.Select(value is JsonValue b && b.TryGetValue<bool>(out var on) && !on ? 1 : 0);
                yes.ItemSelected += index => Commit(With(key, key, JsonValue.Create(index == 0)));
                row.AddChild(yes);
                break;
            }
            case ScriptTermKind.Countries: Chips(row, key, value, CountryChoices(), tag => tag.ToUpperInvariant(), asArray: true); break;
            case ScriptTermKind.Governments:
                Chips(row, key, value, GovernmentChoices(), ScriptVocabulary.GovernmentName, asArray: true);
                break;
            case ScriptTermKind.Features: Chips(row, key, value, FeatureChoices(), ScriptVocabulary.FeatureName, asArray: true); break;
            case ScriptTermKind.GrandProjects: Chips(row, key, value, ProjectChoices(), ScriptVocabulary.GrandProjectName, asArray: true); break;
            case ScriptTermKind.Goods: Chips(row, key, value, GoodChoices(), id => Loc.Get(id), asArray: true); break;
            case ScriptTermKind.NuclearDoctrines:
                Chips(row, key, value, new[] { "retaliatory_triad", "no_first_use", "escalation_to_deescalate" }
                    .Select(id => (id, Loc.Get(ScriptVocabulary.Humanize(id)))).ToList(), id => Loc.Get(ScriptVocabulary.Humanize(id)), asArray: true);
                break;
        }
        RemoveButton(row, key);
        return row;
    }

    /// <summary>A key this builder does not know, kept as written: its value edited as JSON text.</summary>
    private Control RawRow(string key, JsonNode value)
    {
        var row = Row(key, Loc.Get("Kept as written in the file. The value is JSON: a number, true, a \"text\" or a [list]."));
        var edit = new LineEdit { Text = value?.ToJsonString() ?? "null", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, ControlHeight) };
        void Apply()
        {
            try { Commit(With(key, key, JsonNode.Parse(edit.Text))); edit.RemoveThemeColorOverride("font_color"); }
            catch (Exception) { edit.AddThemeColorOverride("font_color", Ui.Colour("state.negative")); }
        }
        edit.TextSubmitted += _ => Apply();
        edit.FocusExited += Apply;
        row.AddChild(edit);
        RemoveButton(row, key);
        return row;
    }

    /// <summary>A list of ids as removable chips, and a drop-down that adds one.</summary>
    private void Chips(HBoxContainer row, string key, JsonNode value, IReadOnlyList<(string Id, string Name)> choices, Func<string, string> name, bool asArray)
    {
        var chosen = value switch
        {
            JsonArray list => list.Select(item => item is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToList(),
            JsonValue one when one.TryGetValue<string>(out var s) => new List<string> { s },
            _ => new List<string>()
        };
        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 6);
        row.AddChild(flow);
        void Save(List<string> ids) { Commit(With(key, key, new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()))); Rebuild(); }
        foreach (var id in chosen)
        {
            var captured = id;
            var chip = Button(name(id) + "  ×", () => Save(chosen.Where(c => c != captured).ToList()));
            chip.TooltipText = Ui.Tip(Loc.Format("Remove {0}", name(id)));
            flow.AddChild(chip);
        }
        var add = new OptionButton { CustomMinimumSize = new Vector2(180, ControlHeight) };
        add.AddItem(Loc.Get("Add…"));
        var offered = choices.Where(c => !chosen.Contains(c.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var (id, label) in offered) { add.AddItem(label); add.SetItemMetadata(add.ItemCount - 1, id); }
        add.ItemSelected += index => { if (index > 0) Save(chosen.Append(add.GetItemMetadata((int)index).AsString()).ToList()); };
        flow.AddChild(add);
    }

    /// <summary>add_modifier: spirits granted, each for a number of days (0: until removed).</summary>
    private void Grants(HBoxContainer row, string key, JsonObject grants)
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddChild(column);
        void Save(JsonObject next) { Commit(With(key, key, next)); Rebuild(); }
        foreach (var (id, daysNode) in grants.ToList())
        {
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 6);
            line.AddChild(Text(ScriptVocabulary.ModifierName(id), "text.bright"));
            var days = daysNode is JsonValue d && d.TryGetValue<int>(out var n) ? n : 0;
            var captured = id;
            line.AddChild(Number(days, shown =>
            {
                var next = grants.DeepClone().AsObject();
                next[captured] = (int)Math.Round(shown);
                Commit(With(key, key, next));
            }));
            line.AddChild(Text("days", "text.muted"));
            line.AddChild(Button("×", () => { var next = grants.DeepClone().AsObject(); next.Remove(captured); Save(next); }));
            column.AddChild(line);
        }
        var add = new OptionButton { CustomMinimumSize = new Vector2(220, ControlHeight) };
        add.AddItem(Loc.Get("Add…"));
        foreach (var (id, label) in ModifierChoices().Where(c => !grants.ContainsKey(c.Id))) { add.AddItem(label); add.SetItemMetadata(add.ItemCount - 1, id); }
        add.ItemSelected += index =>
        {
            if (index <= 0) return;
            var next = grants.DeepClone().AsObject();
            next[add.GetItemMetadata((int)index).AsString()] = 0;
            Save(next);
        };
        column.AddChild(add);
    }

    // ---- what can be picked ----------------------------------------------------------------

    private IReadOnlyList<(string Id, string Name)> FeatureChoices()
    {
        var ids = new SortedSet<string>(MechanicFeatures.BuiltIns, StringComparer.OrdinalIgnoreCase);
        if (_world?.Defines?.Features is { } features) foreach (var id in features.Keys) ids.Add(id);
        return ids.Select(id => (id, ScriptVocabulary.FeatureName(id))).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private IReadOnlyList<(string Id, string Name)> CountryChoices() =>
        (_world?.Nations ?? new List<Nation>()).Where(n => !string.IsNullOrEmpty(n.Tag))
            .Select(n => (n.Tag, $"{Loc.Get(n.Name)} [{n.Tag}]")).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<(string Id, string Name)> ModifierChoices() =>
        ModifierCatalog.All.Select(m => (m.Id, ScriptVocabulary.ModifierName(m.Id))).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<(string Id, string Name)> GovernmentChoices() =>
        GovernmentCatalog.All.Select(g => (g.Id, Loc.Get(g.Name))).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<(string Id, string Name)> ProjectChoices() =>
        GrandProjectCatalog.All.Select(p => (p.Id, ScriptVocabulary.GrandProjectName(p.Id))).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<(string Id, string Name)> GoodChoices() =>
        CommodityCatalog.All.Select(c => CommodityCatalog.IdOf(c)).Select(id => (id, Loc.Get(id))).OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();

    // ---- the picker ------------------------------------------------------------------------

    /// <summary>
    /// Every term of the catalogue, grouped and searchable, its help line under the list. Choosing one adds a row
    /// with a sensible value: for a condition on a number, the value the player's country has now.
    /// </summary>
    private void OpenPicker()
    {
        var terms = _mode == BlockMode.Conditions ? ScriptVocabulary.Conditions : ScriptVocabulary.Effects;
        var window = new AcceptDialog
        {
            Name = "ScriptTermPicker", Title = Loc.Get(_mode == BlockMode.Conditions ? "Add a condition" : "Add an effect"),
            OkButtonText = Loc.Get("Add"), Exclusive = true, MinSize = new Vector2I(560, 520)
        };
        window.AddCancelButton(Loc.Get("Cancel"));
        var column = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 6);
        window.AddChild(column);
        var search = new LineEdit { Name = "TermSearch", PlaceholderText = Loc.Get("Find…"), ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, ControlHeight) };
        column.AddChild(search);
        var list = new ItemList { Name = "TermList", SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(520, 340) };
        column.AddChild(list);
        var help = Text("", "text.muted");
        help.CustomMinimumSize = new Vector2(520, 54);
        column.AddChild(help);
        var shown = new List<ScriptTerm>();
        void Fill(string filter)
        {
            list.Clear();
            shown.Clear();
            string group = null;
            foreach (var term in terms)
            {
                if (filter.Length > 0 && !term.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase) &&
                    !term.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (term.Group != group)
                {
                    group = term.Group;
                    var header = list.AddItem(ScriptVocabulary.GroupLabel(group).ToUpper(Loc.Culture), null, false);
                    list.SetItemCustomFgColor(header, Ui.Colour("text.accent"));
                    shown.Add(null);
                }
                list.AddItem("   " + term.Label);
                shown.Add(term);
            }
        }
        list.ItemSelected += index => help.Text = shown[(int)index] is { } t ? ScriptVocabulary.HelpOf(t) : "";
        void Take()
        {
            var picked = list.GetSelectedItems();
            if (picked.Length == 0 || shown[picked[0]] is not { } term) return;
            AddTerm(term);
            window.QueueFree();
        }
        list.ItemActivated += _ => Take();
        window.Confirmed += Take;
        window.Canceled += () => window.QueueFree();
        search.TextChanged += Fill;
        Fill("");
        AddChild(window);
        window.PopupCentered();
        Ui.FocusInputIfDesktop(search);
    }

    private void AddTerm(ScriptTerm term)
    {
        string key;
        JsonNode value;
        if (_mode == BlockMode.Effects)
        {
            key = term.Key;
            value = term.Kind switch
            {
                ScriptTermKind.Number => JsonValue.Create(term.Unit == ScriptUnit.Share ? 0.01 : 1.0),
                ScriptTermKind.IncomePenalty => new JsonObject { ["share"] = 0.05, ["days"] = 90 },
                ScriptTermKind.Modifiers when term.Key == "add_modifier" => new JsonObject(),
                _ => new JsonArray()
            };
        }
        else
        {
            key = term.Kind == ScriptTermKind.Number ? ScriptVocabulary.ConditionKey(term.Key, true) : term.Key;
            var player = _world?.Player;
            value = term.Kind switch
            {
                // What the player's country has now is the likeliest place to draw the line.
                ScriptTermKind.Number => JsonValue.Create(player is not null && ScriptedValues.TryRead(_world, player, term.Key, out var now)
                    ? Math.Round(now, term.Unit == ScriptUnit.Share ? 2 : 0) : 0.0),
                ScriptTermKind.YesNo => JsonValue.Create(true),
                ScriptTermKind.Governments when player?.Government is { Length: > 0 } form && GovernmentCatalog.Knows(form)
                    => new JsonArray(JsonValue.Create(form)),
                _ => new JsonArray()
            };
        }
        if (_block.ContainsKey(key)) return;
        var next = _block.DeepClone().AsObject();
        next[key] = value;
        Commit(next);
        Rebuild();
    }
}
