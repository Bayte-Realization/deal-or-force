// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private SaveArchiveTabs _archiveTabs;
    private ScrollContainer _archiveScroll;
    private Label _versionNote;

    private void BuildArchive()
    {
        var veil = new ColorRect
        {
            Color = MenuChromeTheme.VeilColor,
            MouseFilter = MouseFilterEnum.Stop,
            Visible = false
        };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(veil);
        _archive = veil;
        if (IsMobileOrTouchPlatform) TouchScrollController.EnsureInstalled(veil);

        var panel = new PanelContainer { ClipContents = true };
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: 26, padY: 20);
        panel.SetAnchorsPreset(LayoutPreset.Center);
        panel.AnchorLeft = panel.AnchorTop = 0.5f;
        panel.AnchorRight = panel.AnchorBottom = 0.5f;
        panel.OffsetLeft = -400;
        panel.OffsetRight = 400;
        panel.OffsetTop = -310;
        panel.OffsetBottom = 310;
        panel.GrowHorizontal = GrowDirection.Both;
        panel.GrowVertical = GrowDirection.Both;
        veil.AddChild(panel);
        _archivePanel = panel;

        var frame = new VBoxContainer();
        frame.AddThemeConstantOverride("separation", 10);
        panel.AddChild(frame);

        var title = MenuCaption("CAMPAIGN ARCHIVE", 24, MenuChromeTheme.Paper, serif: true);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        var top = new HBoxContainer();
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.ClipText = true;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        top.AddChild(title);
        frame.AddChild(top);
        _archiveTabs = new SaveArchiveTabs(top, IsMobileOrTouchPlatform, RefreshArchive);
        frame.AddChild(MenuChromeTheme.CreateEngravedRule("ArchiveHeaderRule", 1f));

        var well = new PanelContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = true
        };
        well.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 10));
        frame.AddChild(well);

        _archiveScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        well.AddChild(_archiveScroll);
        _archiveRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _archiveRows.AddThemeConstantOverride("separation", 6);
        _archiveScroll.AddChild(_archiveRows);

        ArchiveActions(frame);
    }

    private void ArchiveActions(VBoxContainer frame)
    {
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 10);
        frame.AddChild(actions);
        var back = MenuAction("Back", HideArchive, IsMobileOrTouchPlatform ? 48 : 40);
        back.CustomMinimumSize = new Vector2(130, back.CustomMinimumSize.Y);
        actions.AddChild(back);
        _versionNote = MenuCaption("save.archive.previous_hint", 12, MenuChromeTheme.PaperDim);
        _versionNote.VerticalAlignment = VerticalAlignment.Center;
        _versionNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _versionNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        actions.AddChild(_versionNote);
        CopyAction(actions);
        if (Platform.PlatformProfile.Current.IsDesktopFileDialogSupported)
        {
            var folder = MenuAction("Open folder",
                () => Platform.GodotPlatformBridge.TryOpenLocalFolderSafely(DealOrForceGame.ResolveSaveRoot()), 40);
            folder.CustomMinimumSize = new Vector2(170, 40);
            actions.AddChild(folder);
        }
    }

    private static string _recoverySlot;

    private void ShowArchive() => ShowArchive(null);

    private void ShowArchive(string recoverySlot)
    {
        if (_archive is null) return;
        _archiveTabs.Reset(previous: !string.IsNullOrEmpty(recoverySlot));
        RefreshArchive(recoverySlot);
        if (_menu is not null) _menu.Visible = false;
        _archive.Visible = true;
    }

    private void RefreshArchive() => RefreshArchive(null);

    private void RefreshArchive(string recoverySlot)
    {
        foreach (var child in _archiveRows.GetChildren())
        {
            _archiveRows.RemoveChild(child);
            child.QueueFree();
        }
        var previous = _archiveTabs.Previous;
        _versionNote.Visible = previous;
        _versionNote.Text = Loc.Get("save.archive.previous_hint");
        _archiveScroll.ScrollVertical = 0;
        try
        {
            var root = DealOrForceGame.ResolveSaveRoot();
            var saves = previous ? SaveSystem.ListPrevious(root) : SaveSystem.List(root);
            if (saves.Count == 0) ArchiveNote(SaveArchiveTabs.Empty(previous));
            int row = 0;
            if (recoverySlot is not null)
            {
                foreach (var save in saves)
                    if (save.Slot == recoverySlot) AddArchiveRow(save, row++, previous);
                if (row == 0) ArchiveNote(Loc.Get("save.archive.gone"));
            }
            foreach (var save in saves)
                if (save.Slot != recoverySlot) AddArchiveRow(save, row++, previous);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ArchiveNote(Loc.Format("save.archive.error", e.Message));
        }
    }

    private void ArchiveNote(string text)
    {
        var note = MenuCaption(text, 14, MenuChromeTheme.PaperDim);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _archiveRows.AddChild(note);
    }

    private void AddArchiveRow(SaveMetadata save, int i, bool previous)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var bgTop = i % 2 == 0 ? MenuChromeTheme.BodyTop : MenuChromeTheme.BodyBottom;
        var bgBot = i % 2 == 0 ? MenuChromeTheme.BodyBottom : MenuChromeTheme.WellBottom;
        card.AddThemeStyleboxOverride("panel", MenuChromeTheme.GradientPlateBox(
            bgTop, bgBot, MenuChromeTheme.RuleLight,
            innerTopLine: new Color(MenuChromeTheme.Highlight, 0.05f),
            innerBottomLine: MenuChromeTheme.RuleDark,
            brassEdge: null, borderThickness: 1, padLeft: 12, padTop: 8, padRight: 12, padBottom: 8));
        _archiveRows.AddChild(card);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        card.AddChild(row);

        var titleText = SaveArchiveTabs.Title(save);
        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 2);
        row.AddChild(textCol);

        var heading = new Label
        {
            Text = titleText,
            TooltipText = titleText,
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true
        };
        MenuChromeTheme.StyleExistingLabel(heading, 15, MenuChromeTheme.Paper, serif: true);
        textCol.AddChild(heading);

        var details = new Label
        {
            Text = SaveArchiveTabs.Details(save, extended: false),
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true
        };
        details.TooltipText = details.Text;
        MenuChromeTheme.StyleExistingLabel(details, 12, MenuChromeTheme.PaperFaint, tabular: true);
        textCol.AddChild(details);

        var slot = save.Slot;
        CopyAction(row, save, previous);
        var load = MenuAction(previous ? "save.archive.read" : "Load", () =>
        {
            WantedSlot = slot;
            Enter(previous ? MenuIntent.LoadPrevious : MenuIntent.LoadSlot);
        }, IsMobileOrTouchPlatform ? 48 : 36, true);
        load.Name = "LoadArchiveVersion";
        load.CustomMinimumSize = new Vector2(previous ? 168 : 114, load.CustomMinimumSize.Y);
        row.AddChild(load);
    }

    private void HideArchive()
    {
        if (_archive is not null) _archive.Visible = false;
        if (_menu is not null) _menu.Visible = true;
    }
}
