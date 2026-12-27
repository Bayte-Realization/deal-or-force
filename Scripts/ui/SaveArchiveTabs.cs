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

    internal static string Title(SaveMetadata save) => save.Slot switch
    {
        SaveSystem.AutoSlot => Loc.Get("AUTOSAVE"),
        SaveSystem.ObserverAutoSlot => Loc.Get("AUTOSAVE") + " · " + Loc.Get("obs.ui.save.world_name"),
        SaveSystem.SuspendSlot => Loc.Get("LAST SESSION"),
        SaveSystem.QuickSlot => Loc.Get("QUICKSAVE"),
        _ => string.IsNullOrWhiteSpace(save.DisplayName) ? save.Slot : save.DisplayName
    };

    internal static string Empty(bool previous) =>
        Loc.Get(previous ? "save.archive.empty" : "No campaigns saved yet.");
}
