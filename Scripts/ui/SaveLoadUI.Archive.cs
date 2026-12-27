// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private SaveArchiveTabs _saveTabs;
    private ScrollContainer _saveScroll;
    private HBoxContainer _saveNewRow;
    private Label _saveVersionNote;
    private IReadOnlyList<SaveMetadata> _saveCards = Array.Empty<SaveMetadata>();

    private void RefreshSaveSlots()
    {
        if (!IsInstanceValid(_saveList)) return;
        _saveFolderLine.Text = SaveRoot;
        var previous = _saveTabs.Previous;
        _saveNewRow.Visible = !previous;
        _saveVersionNote.Visible = previous;
        _saveVersionNote.Text = Tr("save.archive.previous_hint");
        try { _saveCards = previous ? SaveSystem.ListPrevious(SaveRoot) : SaveSystem.List(SaveRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _saveCards = Array.Empty<SaveMetadata>();
            _saveStatus.Text = Loc.Format("save.archive.error", e.Message);
        }
        RenderSaveRows();
    }

    // Typing in the search bar must not reopen and decompress every save.
    private void RenderSaveRows()
    {
        if (!IsInstanceValid(_saveList)) return;
        _saveScroll.ScrollVertical = 0;
        foreach (var child in _saveList.GetChildren())
        {
            _saveList.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var card in _saveCards)
            if (MatchesSave(card)) AddSaveRow(card);
        var count = _saveList.GetChildCount();
        _saveCountPill.Text = Loc.Format("shell.campaigns_count_fmt", count);
        if (count != 0) return;
        var caption = _saveCards.Count == 0 ? SaveArchiveTabs.Empty(_saveTabs.Previous) : Tr("save.archive.no_results");
        var note = RowLabel(caption, 13, MenuChromeTheme.PaperDim);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _saveList.AddChild(note);
    }

    private bool MatchesSave(SaveMetadata save)
    {
        bool Contains(string value) => value?.Contains(_saveSearchQuery, StringComparison.OrdinalIgnoreCase) == true;
        return _saveSearchQuery.Length == 0 || Contains(save.DisplayName) || Contains(save.Slot)
            || Contains(save.NationName) || Contains(Loc.Get(save.NationName ?? ""))
            || Contains(save.NationTag) || Contains(SaveArchiveTabs.Title(save));
    }

    private void AddSaveRow(SaveMetadata save)
    {
        var accent = save.Slot switch
        {
            SaveSystem.AutoSlot or SaveSystem.ObserverAutoSlot or SaveSystem.SuspendSlot => MenuChromeTheme.PaperFaint,
            SaveSystem.QuickSlot => MenuChromeTheme.PauseAmber,
            _ => MenuChromeTheme.BrassHi
        };
        var touch = SettingsCatalog.TouchDevice;
        int pad = touch ? 5 : 8;
        var alternate = _saveList.GetChildCount() % 2 == 1;
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", ChromePlateArt.BuildCardWrapperStyle(10, pad, 10, pad) ?? MenuChromeTheme.GradientPlateBox(
            alternate ? MenuChromeTheme.BodyBottom : MenuChromeTheme.BodyTop,
            alternate ? MenuChromeTheme.WellBottom : MenuChromeTheme.BodyBottom,
            MenuChromeTheme.RuleLight,
            innerTopLine: new Color(MenuChromeTheme.Highlight, 0.05f),
            innerBottomLine: MenuChromeTheme.RuleDark,
            brassEdge: null, borderThickness: 1, padLeft: 10, padTop: pad, padRight: 10, padBottom: pad));
        _saveList.AddChild(card);

        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 10);
        card.AddChild(row);
        var edge = new Panel { CustomMinimumSize = new Vector2(3, 0), MouseFilter = MouseFilterEnum.Ignore };
        var edgeStyle = new StyleBoxFlat { BgColor = accent };
        edgeStyle.SetCornerRadiusAll(1);
        edge.AddThemeStyleboxOverride("panel", edgeStyle);
        row.AddChild(edge);

        var flagTex = !string.IsNullOrEmpty(save.NationTag) ? FlagTextureFor(save.NationTag) : null;
        if (flagTex is not null)
        {
            var flagRect = new TextureRect
            {
                Texture = flagTex,
                CustomMinimumSize = new Vector2(28, 18),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            row.AddChild(flagRect);
        }

        var title = SaveArchiveTabs.Title(save);
        var seedSuffix = save.Seed > 0 ? " · " + Loc.Format("save.archive.seed", save.Seed) : "";
        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 2);
        row.AddChild(textCol);

        var heading = new Label
        {
            Text = title,
            TooltipText = title,
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        MenuChromeTheme.StyleExistingLabel(heading, 15, MenuChromeTheme.Paper, serif: true);
        textCol.AddChild(heading);

        var formatPill = string.IsNullOrEmpty(save.FormatLabel) ? "DOF3" : save.FormatLabel;
        var meta = new Label
        {
            Text = Simulation.Loc.Format("{0} · {1} · {2} · {3} KiB · [{4}]",
                Loc.Get(save.NationName ?? "") + seedSuffix, save.DisplayDate,
                save.SavedUtc.ToLocalTime().ToString("g"),
                (save.CompressedBytes / 1024f).ToString("0"),
                formatPill),
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        meta.TooltipText = meta.Text;
        MenuChromeTheme.StyleExistingLabel(meta, 12, MenuChromeTheme.PaperFaint, tabular: true);
        textCol.AddChild(meta);

        AddSaveActions(row, save, title, touch ? 48 : 34);
    }

    private void AddSaveActions(HBoxContainer row, SaveMetadata save, string title, int height)
    {
        var previous = _saveTabs.Previous;
        var load = ActionButton(previous ? "save.archive.read" : "Load",
            () => LoadFromSlot(save.Slot, previous), previous ? 164 : 106, height, true);
        load.Name = "LoadArchiveVersion";
        MenuChromeTheme.StylePrimaryCta(load, 13, serif: false);
        if (load.Icon is not null) ReserveButtonIconSpace(load);
        row.AddChild(load);
        if (previous) return;

        var overwrite = save.CanOverwrite
            ? ActionButton("Overwrite", () => LeaveConfirmation.Ask(this,
                "Overwrite", Loc.Format("save.archive.overwrite", title), "Overwrite",
                () => SaveToSlot(save.Slot, displayName: save.DisplayName)), 128, height)
            : ActionButton("save.archive.write_copy", () => { _saveNameField.Text = title; SaveAsNew(); }, 128, height);
        overwrite.Name = "OverwriteArchiveSlot";
        MenuChromeTheme.StyleWellButton(overwrite, false, 13);
        row.AddChild(overwrite);
        var delete = ActionButton("Delete", () => LeaveConfirmation.Ask(this,
            "Delete", Loc.Format("save.archive.confirm_delete", title), "Delete",
            () => DeleteSave(save.Slot)), 94, height);
        delete.Name = "DeleteArchiveSlot";
        MenuChromeTheme.StyleWellButton(delete, false, 13);
        row.AddChild(delete);
    }
}
