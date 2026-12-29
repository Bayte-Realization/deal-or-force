using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal sealed class CounterSizeRows
{
    internal static bool Grouped(SettingDefinition definition) =>
        definition.Id != CounterSizes.SharedId && CounterSizes.IsSizeSetting(definition.Id) &&
        definition.Kind == SettingKind.Choice &&
        SettingsCatalog.Of(CounterSizes.SharedId) is { Kind: SettingKind.Choice } master &&
        SettingsCatalog.Shown(master) && definition.Category == master.Category && definition.Values.Contains(CounterSizes.Inherit);

    private readonly SettingDefinition[] _choices;
    private readonly Action<string> _apply;
    private readonly Button _show, _reset;
    private readonly VBoxContainer _details = new() { Name = "CounterTypeChoices", Visible = false };

    internal static void Add(Container parent, Action<string> applied)
    {
        var choices = SettingsCatalog.All.Where(d => Grouped(d) && SettingsCatalog.Shown(d)).ToArray();
        if (choices.Length > 0) new CounterSizeRows(choices, applied).Attach(parent);
    }

    private CounterSizeRows(SettingDefinition[] choices, Action<string> applied)
    {
        _choices = choices;
        _apply = applied;
        var height = SettingsCatalog.TouchDevice ? 48 : 34;
        _show = new Button
        {
            Name = "CounterSizesByKind", ToggleMode = true,
            CustomMinimumSize = new Vector2(158, height),
            ActionMode = BaseButton.ActionModeEnum.Release
        };
        _reset = new Button
        {
            Name = "CounterSizesReset", Text = Loc.Get("counter.sizes.reset"),
            CustomMinimumSize = new Vector2(174, height),
            ActionMode = BaseButton.ActionModeEnum.Release
        };
        MenuChromeTheme.StylePlateButton(_show, false, 13);
        MenuChromeTheme.StyleWellButton(_reset, false, 13);
        _show.Toggled += Toggle;
        _reset.Pressed += Reset;
    }

    private void Attach(Container parent)
    {
        var bar = new HBoxContainer { Name = "CounterSizeControls" };
        bar.AddChild(_show);
        bar.AddChild(_reset);
        parent.AddChild(bar);
        parent.AddChild(_details);
        Refresh();
    }

    private void Refresh()
    {
        int count = _choices.Count(d => SettingsCatalog.Chosen(d.Id) != CounterSizes.Inherit);
        _reset.Visible = count > 0;
        _show.Text = (_show.ButtonPressed ? "− " : "+ ") + Loc.Get("counter.sizes.types") +
            (count > 0 ? $" · {count}" : "");
    }

    private void Toggle(bool open)
    {
        if (open && _details.GetChildCount() == 0) BuildChoices();
        _details.Visible = open;
        Refresh();
        if (open) Callable.From(Reveal).CallDeferred();
    }

    private void Reveal()
    {
        if (!GodotObject.IsInstanceValid(_details) || !_details.IsVisibleInTree()) return;
        for (var node = _details.GetParent(); node is not null; node = node.GetParent())
        {
            if (node is not ScrollContainer scroll) continue;
            scroll.EnsureControlVisible(_details);
            return;
        }
    }

    private void BuildChoices()
    {
        var note = DealOrForceGame.RowLabel(Loc.Get("counter.sizes.note"), 12, MenuChromeTheme.PaperFaint);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _details.AddChild(note);
        foreach (var choice in _choices)
            SettingsRows.Build(choice, _details, ApplyChoice, groupCounters: false);
    }

    private void ApplyChoice(string id)
    {
        Refresh();
        _apply?.Invoke(id);
    }

    private void Reset()
    {
        foreach (var choice in _choices)
            if (SettingsCatalog.Chosen(choice.Id) != CounterSizes.Inherit)
                SettingsCatalog.Store(choice.Id, CounterSizes.Inherit);
        foreach (var child in _details.GetChildren())
        {
            _details.RemoveChild(child);
            child.QueueFree();
        }
        _show.SetPressedNoSignal(false);
        _details.Visible = false;
        ApplyChoice(CounterSizes.SharedId);
    }
}
