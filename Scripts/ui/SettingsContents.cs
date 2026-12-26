using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The settings screen's table of contents: a search field, and under it the sections in order, one
/// press each - shared by both settings screens, as the rows are (<see cref="SettingsRows"/>).
///
/// It replaced a row of four tabs (Game, Interface, Display, Sound) that held ninety options between
/// them; twelve sections do not fit in a row on a phone, and a column has room for all of them on a
/// monitor and scrolls on a phone. A column of names down the left of the page is how the handbook
/// lists its articles, with its search over them; this is the same arrangement, with the tabs' own
/// look for the entries, because each entry still opens a page.
///
/// Typing in the field shows what it finds from every section at once, under each section's name;
/// pressing a section clears the field and opens that section.
/// </summary>
public sealed class SettingsContents
{
    // The column's width: the longest section name in Russian ("Управление и камера") at the tab's
    // type step, with the tab's own padding. A phone's tab type is larger (ui.font.tab.touch).
    private const float ColumnWidth = 200f, TouchColumnWidth = 220f;

    private readonly Action<string> _open;
    private readonly Action _searched;
    private readonly VBoxContainer _list;
    private readonly ScrollContainer _scroll;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Label _position;
    private readonly List<string> _order = new();
    private readonly LineEdit _search;
    private readonly Dictionary<string, Button> _entries = new(StringComparer.OrdinalIgnoreCase);
    private string _current = "";

    /// <summary>The column itself, for the screen to put beside its page.</summary>
    public Control Root { get; }

    /// <summary>What is typed in the field, trimmed; empty when no search is being made.</summary>
    public string Query => _search.Text.Trim();

    private static bool Touch => SettingsCatalog.TouchDevice;
    private static float EntryHeight => Touch ? MathF.Max(44, Ui.Metric("settings.category_height.touch", 46)) : Ui.Metric("tab.height", 32);
    private static int EntryFont => Touch ? (int)Ui.Metric("ui.font.tab.touch", 15) : (int)Ui.Metric("ui.font.tab", 13);

    /// <param name="open">Opens a section's page; called with the section's id.</param>
    /// <param name="searched">The search text changed: the screen draws its page again.</param>
    public SettingsContents(Action<string> open, Action searched)
    {
        _open = open;
        _searched = searched;
        var column = new VBoxContainer
        {
            Name = "SettingsContents",
            CustomMinimumSize = new Vector2(Touch ? TouchColumnWidth : ColumnWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        column.AddThemeConstantOverride("separation", (int)Ui.Metric("tab.gap", 6));
        Root = column;

        _search = new LineEdit
        {
            Name = "SettingsSearch",
            PlaceholderText = DealOrForceGame.Tr("Find a setting…"),
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(0, SettingsRows.ControlHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        MenuChromeTheme.StyleLineEdit(_search);
        _search.TextChanged += _ => _searched?.Invoke();
        column.AddChild(_search);

        _scroll = new ScrollContainer
        {
            Name = "SettingsContentsScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        column.AddChild(_scroll);
        _list = new VBoxContainer { Name = "SettingsContentsList", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", Touch ? 3 : (int)Ui.Metric("tab.gap", 6));
        _scroll.AddChild(_list);
        var navigation = new HBoxContainer { Name = "SettingsPaging", Visible = Touch };
        column.AddChild(navigation);
        _previous = PageButton(-1);
        _next = PageButton(1);
        _position = DealOrForceGame.RowLabel("", EntryFont, MenuChromeTheme.BrassHi);
        _position.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _position.HorizontalAlignment = HorizontalAlignment.Center;
        navigation.AddChild(_previous);
        navigation.AddChild(_position);
        navigation.AddChild(_next);
        Rebuild();
    }

    private Button PageButton(int direction)
    {
        var button = new Button
        {
            Name = direction < 0 ? "SettingsPrevious" : "SettingsNext",
            Text = direction < 0 ? "‹" : "›",
            CustomMinimumSize = new Vector2(62, SettingsRows.ControlHeight),
            ActionMode = BaseButton.ActionModeEnum.Release
        };
        button.Pressed += () =>
        {
            var index = _order.IndexOf(_current) + direction;
            if (index >= 0 && index < _order.Count) OpenSection(_order[index]);
        };
        MenuChromeTheme.StylePlateButton(button, false, 21);
        return button;
    }

    private void OpenSection(string id)
    {
        ClearSearch();
        _open?.Invoke(id);
    }

    private void RevealSection(string id)
    {
        if (_current != id || !_entries.TryGetValue(id, out var button) ||
            !GodotObject.IsInstanceValid(button) || !button.IsVisibleInTree()) return;
        // A fast sequence of presses may arrive before Godot has moved the list.
        // Anchor to the row in content coordinates, not its previous screen position.
        var top = button.Position.Y;
        var bottom = top + button.Size.Y;
        var height = _scroll.GetVScrollBar().Page;
        if (height <= 0) return;
        if (top < _scroll.ScrollVertical) _scroll.ScrollVertical = (int)Math.Floor(top);
        else if (bottom > _scroll.ScrollVertical + height)
            _scroll.ScrollVertical = (int)Math.Ceiling(bottom - height);
    }

    /// <summary>The entries, from the sections there are now (a mod enabled, a language changed).</summary>
    private void Rebuild()
    {
        foreach (var child in _list.GetChildren())
        {
            _list.RemoveChild(child);
            child.QueueFree();
        }
        _entries.Clear();
        _order.Clear();
        foreach (var section in SettingsSections.Contents())
        {
            var id = section;
            var button = new Button
            {
                Name = "SettingsSection_" + id,
                ActionMode = BaseButton.ActionModeEnum.Release,
                MouseForcePassScrollEvents = true,
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(0, EntryHeight),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            // A section pressed is a section wanted: the search gives way to it.
            button.Pressed += () => OpenSection(id);
            _order.Add(id);
            _list.AddChild(button);
            _entries[id] = button;
        }
    }

    /// <summary>
    /// Light the open section (none while a search is shown) and put every word in the language being
    /// read. Called each time the page is drawn, so a language change reaches the column too.
    /// </summary>
    public void Show(string current)
    {
        var previous = _current;
        _current = current ?? "";
        var wanted = SettingsSections.Contents();
        if (wanted.Count != _entries.Count || !AllListed(wanted)) Rebuild();
        _search.PlaceholderText = DealOrForceGame.Tr("Find a setting…");
        var searching = Query.Length > 0;
        var index = _order.IndexOf(_current);
        _position.Text = $"{index + 1} / {_order.Count}";
        _previous.Disabled = index <= 0;
        _next.Disabled = index < 0 || index + 1 >= _order.Count;
        _previous.TooltipText = DealOrForceGame.Tr("Previous section");
        _next.TooltipText = DealOrForceGame.Tr("Next section");
        foreach (var (id, button) in _entries)
        {
            var name = SettingsRows.CategoryName(id);
            var active = !searching && string.Equals(id, _current, StringComparison.OrdinalIgnoreCase);
            button.Text = active ? "› " + name : name;
            button.TooltipText = SettingsSections.Of(id)?.Description is { Length: > 0 } description
                ? Ui.Tip(DealOrForceGame.Tr(description))
                : Ui.Tip(name);
            MenuChromeTheme.StyleTabButton(button, active, EntryFont);
            if (active) button.AddThemeColorOverride("font_color", MenuChromeTheme.BrassHi);
        }
        // Never pull a browsing finger back when only the values on the page change.
        if (!searching && previous != _current)
            Callable.From(() => RevealSection(current)).CallDeferred();
    }

    private bool AllListed(IReadOnlyList<string> wanted)
    {
        foreach (var id in wanted)
            if (!_entries.ContainsKey(id)) return false;
        return true;
    }

    /// <summary>Empty the search field without drawing the page again (the screen is about to).</summary>
    public void ClearSearch()
    {
        _search.SetBlockSignals(true);
        _search.Text = "";
        _search.SetBlockSignals(false);
    }
}
