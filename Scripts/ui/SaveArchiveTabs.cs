// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// Both the front menu and the in-game archive use a separate, read-only view of backups.
internal sealed class SaveArchiveTabs
{
    private readonly Button _current;
    private readonly Button _previous;
    private readonly Action _refresh;
    internal bool Previous { get; private set; }

    internal SaveArchiveTabs(Container parent, bool touch, Action refresh)
    {
        _refresh = refresh;
        _current = Add(false, "CurrentSaves");
        _previous = Add(true, "PreviousSaves");
        Reset();

        Button Add(bool previous, string name)
        {
            var button = new Button { Name = name, CustomMinimumSize = new Vector2(0, touch ? 48 : 36) };
            button.Pressed += () =>
            {
                if (Previous == previous) return;
                Previous = previous;
                UpdateTabs();
                _refresh();
            };
            parent.AddChild(button);
            return button;
        }
    }

    internal void Reset(bool previous = false)
    {
        Previous = previous;
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        _current.Text = Loc.Get("save.archive.current");
        _previous.Text = Loc.Get("save.archive.previous");
        _previous.TooltipText = Loc.Get("save.archive.tip");
        MenuChromeTheme.StyleTabButton(_current, !Previous);
        MenuChromeTheme.StyleTabButton(_previous, Previous);
    }

    internal static string Title(SaveMetadata save)
    {
        var title = save.ArchiveTitle ?? save.DisplayName ?? save.Slot;
        return SaveTransfer.IsImportedSlot(save.Slot) ? Loc.Get("save.copy.slot") + " · " + title : title;
    }

    internal static string Details(SaveMetadata save, bool extended)
    {
        var items = new System.Collections.Generic.List<string>(5);
        var title = Title(save);
        var country = save.ArchiveSubject ?? Loc.Get(save.NationName ?? "");
        if (!string.IsNullOrEmpty(country) && !title.Contains(country, StringComparison.OrdinalIgnoreCase))
            items.Add(country);
        if (save.DisplayDate.Length > 0 && !title.Contains(save.DisplayDate, StringComparison.OrdinalIgnoreCase) &&
            !title.Contains(save.GameDate, StringComparison.OrdinalIgnoreCase)) items.Add(save.ArchiveDate);
        items.Add(save.SavedUtc.ToLocalTime().ToString("G", Loc.InterfaceCulture));
        if (extended && save.Seed > 0) items.Add(Loc.Format("save.archive.seed", save.Seed));
        items.Add(Loc.Format("{0} KiB", (save.CompressedBytes / 1024f).ToString("0")));
        if (extended && !string.IsNullOrEmpty(save.FormatLabel)) items.Add("[" + save.FormatLabel + "]");
        return string.Join(" · ", items);
    }

    internal static string Empty(bool previous) =>
        Loc.Get(previous ? "save.archive.empty" : "No campaigns saved yet.");
}
