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
    private readonly LineEdit _search;
    private readonly Dictionary<string, Button> _entries = new(StringComparer.OrdinalIgnoreCase);
    private string _current = "";

    /// <summary>The column itself, for the screen to put beside its page.</summary>
    public Control Root { get; }

    /// <summary>What is typed in the field, trimmed; empty when no search is being made.</summary>
    public string Query => _search.Text.Trim();

    private static bool Touch => SettingsCatalog.TouchDevice;
    private static float EntryHeight => Touch ? Ui.Metric("tab.height.touch", 56) : Ui.Metric("tab.height", 32);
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

        var scroll = new ScrollContainer
        {
            Name = "SettingsContentsScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        column.AddChild(scroll);
        _list = new VBoxContainer { Name = "SettingsContentsList", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", (int)Ui.Metric("tab.gap", 6));
        scroll.AddChild(_list);
        Rebuild();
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
        foreach (var section in SettingsSections.Contents())
        {
            var id = section;
            var button = new Button
            {
                Name = "SettingsSection_" + id,
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(0, EntryHeight),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            // A section pressed is a section wanted: the search gives way to it.
            button.Pressed += () => { ClearSearch(); _open?.Invoke(id); };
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
        _current = current ?? "";
        var wanted = SettingsSections.Contents();
        if (wanted.Count != _entries.Count || !AllListed(wanted)) Rebuild();
        _search.PlaceholderText = DealOrForceGame.Tr("Find a setting…");
        var searching = Query.Length > 0;
        foreach (var (id, button) in _entries)
        {
            var name = SettingsRows.CategoryName(id);
            button.Text = name;
            button.TooltipText = SettingsSections.Of(id)?.Description is { Length: > 0 } description
                ? Ui.Tip(DealOrForceGame.Tr(description))
                : Ui.Tip(name);
            MenuChromeTheme.StyleTabButton(button, !searching && string.Equals(id, _current, StringComparison.OrdinalIgnoreCase), EntryFont);
        }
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
