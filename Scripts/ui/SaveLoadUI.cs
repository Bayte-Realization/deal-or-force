using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The campaign archive: as many saves as somebody cares to keep, in a folder they can find.
///
/// It used to be seven fixed slots - an autosave, a quicksave and five numbered ones - in
/// `user://save_games`, which on Windows is a folder five levels inside AppData that nobody
/// stumbles on. Both halves of that were wrong for a game meant to be played for a hundred
/// hours: a campaign is not something to overwrite because slot four was the least recently
/// used, and a save nobody can find is a save nobody can send to anybody.
///
/// So: any number of saves, each under a name of its own, listed newest first, in
/// `Documents/Deal or Force/save games`. The autosave and the quicksave keep reserved names,
/// because F5 has to land somewhere predictable.
///
/// The file is still named by a sanitised slug and the name a player typed lives in the
/// metadata beside it. That is not fussiness: names in this game arrive in Russian as often
/// as in English, and a file name is the one place that cannot be relied on to hold them.
/// </summary>
public partial class DealOrForceGame
{
    private Control _saveLoadLayer = null!;
    private Label _saveStatus = null!;
    private Label _saveFolderLine = null!;
    private LineEdit _saveNameField = null!;
    private LineEdit _saveSearchField = null!;
    private Label _saveCountPill = null!;
    private VBoxContainer _saveList = null!;
    private string _saveSearchQuery = "";

    private string _saveRoot;

    /// <summary>
    /// Where the saves live: `saves/` inside the one game folder. This used to be a path built
    /// here out of three strings - `Documents/Deal or Force/save games` - which is exactly how
    /// the game ended up with its saves in one folder and its settings in another. The layout
    /// belongs to <see cref="GamePaths"/> now and this asks for it.
    ///
    /// The two older places are emptied into it once, by the folder's own migration: the engine's
    /// `user://save_games` and the pre-publisher `Documents/Deal or Force/save games`.
    /// </summary>
    private string SaveRoot => string.IsNullOrEmpty(_saveRoot) ? _saveRoot = GamePaths.Saves : _saveRoot;

    /// <summary>
    /// The folder itself, worked out without a campaign - so the main menu, which is a scene
    /// of its own with no campaign behind it, lists the same saves the game writes.
    /// </summary>
    internal static string ResolveSaveRoot()
    {
        GamePaths.Prepare();
        try
        {
            Directory.CreateDirectory(GamePaths.Saves);
            return GamePaths.Saves;
        }
        catch (Exception exception)
        {
            // A documents folder that cannot be written to is a real situation - a redirected
            // profile, a locked-down machine - and not worth losing the ability to save over.
            DiagnosticLogs.Write("errors", $"SAVE_ROOT_FALLBACK {exception.Message}");
            var legacy = System.IO.Path.Combine(ProjectSettings.GlobalizePath("user://"), "save_games");
            try { Directory.CreateDirectory(legacy); } catch (Exception) { /* reported by the caller */ }
            return legacy;
        }
    }

    private string ModFingerprint => string.Join(";", _modLoader.Packages.Select(package =>
        $"{package.Manifest.Id}@{package.Manifest.Version}"));

    private void BuildSaveLoadInterface()
    {
        _saveLoadLayer = FullLayer("SaveLoad");
        _saveLoadLayer.Visible = false;
        _saveLoadLayer.MouseFilter = MouseFilterEnum.Stop;
        AddChild(_saveLoadLayer);

        var veil = new ColorRect { Color = MenuChromeTheme.VeilColor, MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _saveLoadLayer.AddChild(veil);
        ChromePlateArt.AttachModalBackdrop(veil);

        var panel = TexturedPanel(_saveLoadLayer, PanelSurface.Modal);
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true);
        ChromePlateArt.AttachSurfaceTexture(panel, "laid_paper");
        Ui.Place(panel, "modal.save_load");
        var rows = ScrollablePanelRows(panel, 28, 24, 10);
        var openFolder = ActionButton("Open folder", OpenSaveFolder, 128, 32);
        MenuChromeTheme.StyleWellButton(openFolder, false, 13);
        openFolder.TooltipText = Ui.Tip(Tr("Open the folder these are kept in, to copy a campaign somewhere or send one to somebody."));
        var headerClose = ActionButton("×", HideSaveLoadInterface, 38, 32);
        MenuChromeTheme.StyleWellButton(headerClose, false, 15);
        ScreenHeader(rows, "Campaign archive",
            Platform.PlatformProfile.Current.IsTouchPrimary
                ? "mobile.override.archive_subtitle"
                : "Compressed saves by default · F5 quicksave · F9 quickload",
            false, openFolder, headerClose);
        MenuChromeTheme.StyleScreenHeader(rows.GetChildOrNull<PanelContainer>(0));

        var folderRow = new HBoxContainer();
        folderRow.AddThemeConstantOverride("separation", 8);
        rows.AddChild(folderRow);
        _saveFolderLine = RowLabel("", 11, MenuChromeTheme.PaperFaint);
        MenuChromeTheme.StyleExistingLabel(_saveFolderLine, 11, MenuChromeTheme.PaperFaint, tabular: true);
        _saveFolderLine.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        folderRow.AddChild(_saveFolderLine);

        var newRow = new HBoxContainer();
        newRow.AddThemeConstantOverride("separation", 8);
        rows.AddChild(newRow);
        _saveNameField = new LineEdit
        {
            PlaceholderText = Tr("Name this campaign…"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        MenuChromeTheme.StyleLineEdit(_saveNameField);
        _saveNameField.TextSubmitted += _ => SaveAsNew();
        newRow.AddChild(_saveNameField);
        var saveNewButton = ActionButton("Save", SaveAsNew, 118, 36, true);
        MenuChromeTheme.StylePrimaryCta(saveNewButton, 14, serif: false);
        newRow.AddChild(saveNewButton);

        _saveStatus = Title("", 13, MenuChromeTheme.BrassHi);
        rows.AddChild(_saveStatus);

        var filterRow = new HBoxContainer();
        filterRow.AddThemeConstantOverride("separation", 8);
        rows.AddChild(filterRow);

        _saveSearchField = new LineEdit
        {
            PlaceholderText = Loc.Get("shell.search_campaigns_placeholder"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 32),
            ClearButtonEnabled = true
        };
        MenuChromeTheme.StyleLineEdit(_saveSearchField);
        _saveSearchField.TextChanged += q => { _saveSearchQuery = q.Trim(); RefreshSaveSlots(); };
        filterRow.AddChild(_saveSearchField);

        _saveCountPill = Title("", 11, MenuChromeTheme.BrassHi);
        _saveCountPill.VerticalAlignment = VerticalAlignment.Center;
        filterRow.AddChild(_saveCountPill);

        var listCaption = Title("SAVED CAMPAIGNS", 11, MenuChromeTheme.PaperFaint);
        rows.AddChild(listCaption);
        rows.AddChild(MenuChromeTheme.CreateEngravedRule("SaveListDivider", 1f));
        var saveWell = new PanelContainer { Name = "SaveListWell", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        saveWell.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 10));
        rows.AddChild(saveWell);
        _saveList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _saveList.AddThemeConstantOverride("separation", 6);
        saveWell.AddChild(_saveList);

        var closeSaveLoad = ActionButton("Close", HideSaveLoadInterface, 160, 38);
        MenuChromeTheme.StyleWellButton(closeSaveLoad, false, 14);
        rows.AddChild(closeSaveLoad);
    }

    private void OpenSaveFolder()
    {
        try
        {
            Directory.CreateDirectory(SaveRoot);
            OS.ShellOpen(SaveRoot);
        }
        catch (Exception exception)
        {
            _saveStatus.Text = Simulation.Loc.Format("Could not open the folder: {0}", exception.Message);
        }
    }

    // Opened from the pause menu, the save list goes back to it when it closes.
    private bool _saveLoadFromPause;

    private void ShowSaveLoadInterface()
    {
        EnsureScreen("save_load", BuildSaveLoadInterface);
        _saveLoadFromPause = _pauseMenuLayer is { Visible: true };
        if (_campaign is not null) _campaign.IsPaused = true;
        if (_pause is not null) _pause.Text = Tr("▶");
        if (_pauseMenuLayer is not null) _pauseMenuLayer.Visible = false;
        if (_campaign is not null && string.IsNullOrWhiteSpace(_saveNameField.Text))
        {
            var subject = _campaign.Player?.DisplayName ?? Tr("obs.ui.save.world_name");
            _saveNameField.Text = $"{subject} · {_campaign.Date.Display()}";
        }
        RefreshSaveSlots();
        _saveLoadLayer.Visible = true;
        _saveLoadLayer.MoveToFront();
    }

    private void HideSaveLoadInterface()
    {
        if (_saveLoadLayer is not null) _saveLoadLayer.Visible = false;
        if (_saveLoadFromPause && _hudLayer is { Visible: true } && _campaign is not null) ShowPauseMenu();
        _saveLoadFromPause = false;
    }

    /// <summary>
    /// Rebuild the list from the folder.
    ///
    /// Rebuilt rather than updated, because how many saves there are is now whatever the
    /// player has made - and a fixed set of rows to update is exactly the assumption this
    /// screen was rewritten to stop making.
    /// </summary>
    private void RefreshSaveSlots()
    {
        if (!IsInstanceValid(_saveFolderLine) || !IsInstanceValid(_saveList)) return;
        _saveFolderLine.Text = SaveRoot;
        foreach (var child in _saveList.GetChildren())
        {
            _saveList.RemoveChild(child);
            child.QueueFree();
        }

        var saves = SaveSystem.List(SaveRoot);
        if (!string.IsNullOrWhiteSpace(_saveSearchQuery))
        {
            saves = saves.Where(s =>
                (s.DisplayName?.Contains(_saveSearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (s.Slot?.Contains(_saveSearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (s.NationName?.Contains(_saveSearchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (s.NationTag?.Contains(_saveSearchQuery, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        if (_saveCountPill is not null)
            _saveCountPill.Text = Loc.Format("shell.campaigns_count_fmt", saves.Count);

        if (saves.Count == 0)
        {
            _saveList.AddChild(RowLabel("No campaigns saved yet.", 13, MenuChromeTheme.PaperDim));
            return;
        }

        foreach (var save in saves) AddSaveRow(save);
    }

    private void AddSaveRow(SaveMetadata save)
    {
        var accent = save.Slot switch
        {
            SaveSystem.AutoSlot or SaveSystem.ObserverAutoSlot or SaveSystem.SuspendSlot => MenuChromeTheme.PaperFaint,
            SaveSystem.QuickSlot => MenuChromeTheme.PauseAmber,
            _ => MenuChromeTheme.BrassHi
        };
        var alternate = _saveList.GetChildCount() % 2 == 1;
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", ChromePlateArt.BuildCardWrapperStyle(10, 8, 10, 8) ?? MenuChromeTheme.GradientPlateBox(
            alternate ? MenuChromeTheme.BodyBottom : MenuChromeTheme.BodyTop,
            alternate ? MenuChromeTheme.WellBottom : MenuChromeTheme.BodyBottom,
            MenuChromeTheme.RuleLight,
            innerTopLine: new Color(MenuChromeTheme.Highlight, 0.05f),
            innerBottomLine: MenuChromeTheme.RuleDark,
            brassEdge: null, borderThickness: 1, padLeft: 10, padTop: 8, padRight: 10, padBottom: 8));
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

        var title = save.Slot switch
        {
            SaveSystem.AutoSlot => Tr("AUTOSAVE"),
            SaveSystem.ObserverAutoSlot => Tr("AUTOSAVE") + " · " + Tr("obs.ui.save.world_name"),
            SaveSystem.SuspendSlot => Tr("LAST SESSION"),
            SaveSystem.QuickSlot => Tr("QUICKSAVE"),
            _ => string.IsNullOrWhiteSpace(save.DisplayName) ? save.Slot : save.DisplayName
        };
        var seedSuffix = save.Seed > 0 ? Simulation.Loc.Format(" · seed {0}", save.Seed) : "";
        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 2);
        row.AddChild(textCol);

        var heading = new Label
        {
            Text = title,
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
                save.NationName + seedSuffix, save.DisplayDate,
                save.SavedUtc.ToLocalTime().ToString("g"),
                (save.CompressedBytes / 1024f).ToString("0"),
                formatPill),
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        MenuChromeTheme.StyleExistingLabel(meta, 12, MenuChromeTheme.PaperFaint, tabular: true);
        textCol.AddChild(meta);

        var slot = save.Slot;
        var kept = save.DisplayName;
        var loadBtn = ActionButton("Load", () => LoadFromSlot(slot), 90, 34, true);
        MenuChromeTheme.StylePrimaryCta(loadBtn, 13, serif: false);
        row.AddChild(loadBtn);
        // Overwriting keeps the name it already had: a campaign saved over is the same
        // campaign later, and renaming it every time would turn the list into strangers.
        var overwriteBtn = ActionButton("Overwrite", () => SaveToSlot(slot, displayName: kept), 112, 34);
        MenuChromeTheme.StyleWellButton(overwriteBtn, false, 13);
        row.AddChild(overwriteBtn);
        var deleteBtn = ActionButton("Delete", () => DeleteSave(slot), 88, 34);
        MenuChromeTheme.StyleWellButton(deleteBtn, false, 13);
        row.AddChild(deleteBtn);
    }

    /// <summary>
    /// Write a new save under a name of its own.
    ///
    /// The file gets a slug made from the clock and the typed name is kept in the metadata.
    /// Naming the file after what was typed would mean two campaigns called the same thing
    /// overwrite each other, and a campaign named in Russian getting a file name with
    /// nothing left in it.
    /// </summary>
    private void SaveAsNew()
    {
        if (_campaign is null) { _saveStatus.Text = Tr("No campaign."); return; }
        var name = _saveNameField.Text.Trim();
        var subject = _campaign.Player?.DisplayName ?? Tr("obs.ui.save.world_name");
        if (string.IsNullOrWhiteSpace(name)) name = $"{subject} · {_campaign.Date.Display()}";
        SaveToSlot($"campaign_{DateTime.Now:yyyyMMdd_HHmmss}", displayName: name);
    }

    /// <summary>The save still being written, if one is. Completed when there is none.</summary>
    private System.Threading.Tasks.Task _pendingSave = System.Threading.Tasks.Task.CompletedTask;
    private bool _waitingForSave;

    /// <summary>
    /// Snapshot on the thread that owns the live campaign, then write the detached data on a worker.
    ///
    /// One write at a time. An autosave that falls due while the last save is still being
    /// written is skipped - the next is a month away - and a save the player asked for waits
    /// for it asynchronously without blocking the UI frame.
    /// </summary>
    private async void SaveToSlot(string slot, bool autosave = false, string displayName = null)
    {
        if (_campaign is null) return;
        if (_waitingForSave) return;
        if (!_pendingSave.IsCompleted)
        {
            if (autosave) return;
            await WaitForPendingSaveAsync();
        }
        if (!IsInstanceValid(this) || !IsInsideTree() || _campaign is null) return;

        var targetCampaign = _campaign;
        var saveRoot = SaveRoot;
        var modFp = ModFingerprint;
        System.Threading.Tasks.Task<SaveMetadata> write;
        if (WantsBackgroundSimulation &&
            _simRunner.IsActive &&
            ReferenceEquals(_simRunner.Campaign, targetCampaign))
        {
            var preparation = _simRunner.QueueSavePreparation(targetCampaign, saveRoot, slot, modFp, displayName, autosave);
            if (IsInstanceValid(_saveStatus)) _saveStatus.Text = Tr("Saving…");
            write = System.Threading.Tasks.Task.Run(async () => (await preparation.ConfigureAwait(false)).Commit());
        }
        else
        {
            SaveSystem.PreparedSave prepared;
            try
            {
                var subject = targetCampaign.Player?.DisplayName ?? Tr("obs.ui.save.world_name");
                var effectiveName = string.IsNullOrWhiteSpace(displayName)
                    ? $"{subject} · {targetCampaign.Date.Display()}"
                    : displayName;
                prepared = SaveSystem.Prepare(saveRoot, slot, targetCampaign, modFp, effectiveName, autosave);
            }
            catch (Exception exception)
            {
                ReportSaveFailure(exception, targetCampaign);
                return;
            }

            if (IsInstanceValid(_saveStatus)) _saveStatus.Text = Tr("Saving…");
            write = System.Threading.Tasks.Task.Run(prepared.Commit);
        }
        _pendingSave = write;
        try
        {
            var metadata = await write;
            if (!ReferenceEquals(_campaign, targetCampaign) || !IsInstanceValid(_saveStatus)) return;
            _saveStatus.Text = Simulation.Loc.Format("Saved {0} on {1}.", metadata.NationName, metadata.DisplayDate);
            if (!autosave) PlayStrategicCue("save_complete");
            if (_saveLoadLayer is { Visible: true }) RefreshSaveSlots();
        }
        catch (System.OperationCanceledException) when (!ReferenceEquals(_campaign, targetCampaign) ||
                                                         !IsInstanceValid(this) || !IsInsideTree())
        {
            // The campaign was left before the worker could take its snapshot.
        }
        catch (Exception exception)
        {
            ReportSaveFailure(exception, targetCampaign);
        }
    }

    private void ReportSaveFailure(Exception exception, Simulation.Campaign targetCampaign = null)
    {
        DiagnosticLogs.Write("errors", $"SAVE_EXCEPTION {exception}");
        var message = exception is CampaignIntegrityException
            ? Tr("Saving stopped: invalid simulation values. The last good save is unchanged.")
            : Simulation.Loc.Format("Save failed: {0}", exception.Message);
        var currentCampaign = targetCampaign is null || ReferenceEquals(_campaign, targetCampaign);
        if (currentCampaign && IsInstanceValid(_saveStatus)) _saveStatus.Text = message;
        if (exception is CampaignIntegrityException integrity)
        {
            var campaign = targetCampaign ?? _campaign;
            if (_simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, campaign))
                _simRunner.RunWrite(world => world.BlockSimulation(integrity.Issue));
            else
                campaign?.BlockSimulation(integrity.Issue);
            if (currentCampaign && IsInsideTree())
                ShowCampaignFault(message, integrity.DiagnosticPath, integrity.Issue);
        }
        GD.PushError(message);
    }

    private CanvasLayer _campaignFaultCanvas;

    private void DismissCampaignFault()
    {
        if (IsInstanceValid(_campaignFaultCanvas)) _campaignFaultCanvas.QueueFree();
    }

    private void OpenCampaignFaultArchive()
    {
        // Offer the same selection as the normal archive. The newest slot may
        // belong to a different campaign, so never select or load one for the player.
        DismissCampaignFault();
        ShowSaveLoadInterface();
    }

    private void ShowCampaignFault(string message, string diagnosticPath, string detail)
    {
        if (IsInstanceValid(_campaignFaultCanvas)) return;
        var diagnostic = string.IsNullOrEmpty(diagnosticPath)
            ? Tr("A diagnostic snapshot could not be written; see the error log.")
            : Simulation.Loc.Format("Diagnostic snapshot (not a playable save): {0}", diagnosticPath);
        var layer = FullLayer("CampaignFaultModal");
        layer.MouseFilter = MouseFilterEnum.Stop;
        // The newspaper and touch HUD have their own draw order. Keep the fault above
        // those and the campaign workspaces, below the loading screen on layer 100.
        _campaignFaultCanvas = new CanvasLayer { Name = "CampaignFaultCanvas", Layer = 90 };
        AddChild(_campaignFaultCanvas);
        _campaignFaultCanvas.AddChild(layer);
        var veil = new ColorRect { Color = MenuChromeTheme.VeilColor, MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        layer.AddChild(veil);
        var panel = TexturedPanel(layer, PanelSurface.Modal);
        panel.Name = "CampaignFaultPanel";
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true);
        Ui.Place(panel, "modal.peace_offer");
        var rows = PanelRows(panel, 28, 22, 12);
        var dismissX = ActionButton("×", DismissCampaignFault, 38, 32);
        MenuChromeTheme.StyleWellButton(dismissX, false, 15);
        ScreenHeader(rows, "Campaign integrity",
            message,
            false, dismissX);
        MenuChromeTheme.StyleScreenHeader(rows.GetChildOrNull<PanelContainer>(0));
        var well = new PanelContainer { Name = "FaultDiagnosticWell", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        well.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 10));
        rows.AddChild(well);
        var wellRows = PanelRows(well, 12, 10, 8);
        var diagLabel = Title(diagnostic, 12, MenuChromeTheme.PaperDim);
        diagLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        wellRows.AddChild(diagLabel);
        // The error log still has the full stack even if a diagnostic snapshot
        // is missing or the short inline details have to fit a phone.
        var logFolder = string.IsNullOrEmpty(DiagnosticLogs.DirectoryPath) ? GamePaths.Logs : DiagnosticLogs.DirectoryPath;
        var errorLog = Path.Combine(logFolder, "errors.log");
        var errorLogLabel = Title("", 11, MenuChromeTheme.PaperDim);
        errorLogLabel.Name = "FaultErrorLogPath";
        errorLogLabel.Text = errorLog;
        errorLogLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        wellRows.AddChild(errorLogLabel);
        detail ??= "";
        var detailSummary = detail.Length > 240 ? detail[..240] + "\u2026" : detail;
        if (!string.IsNullOrEmpty(detailSummary))
        {
            var detailLabel = Title(detailSummary, 12, MenuChromeTheme.Warning);
            detailLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            wellRows.AddChild(detailLabel);
        }
        var actions = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 6);
        rows.AddChild(actions);
        var copyErrorLog = ActionButton("film.copy_path", () => DisplayServer.ClipboardSet(errorLog), 136, 36);
        copyErrorLog.Name = "FaultCopyErrorLog";
        copyErrorLog.AccessibilityName = "errors.log";
        copyErrorLog.TooltipText = errorLog;
        MenuChromeTheme.StyleWellButton(copyErrorLog, false, 13);
        actions.AddChild(copyErrorLog);
        if (!string.IsNullOrEmpty(diagnosticPath))
        {
            var copyBtn = ActionButton("Copy diagnostic path", () => DisplayServer.ClipboardSet(diagnosticPath), 190, 36);
            MenuChromeTheme.StyleWellButton(copyBtn, false, 13);
            actions.AddChild(copyBtn);
        }
        var archiveBtn = ActionButton("Campaign archive", OpenCampaignFaultArchive, 168, 36, true);
        archiveBtn.Name = "FaultOpenCampaignArchive";
        MenuChromeTheme.StylePrimaryCta(archiveBtn, 14, serif: false);
        actions.AddChild(archiveBtn);
        var closeBtn = ActionButton("Close", DismissCampaignFault, 95, 36);
        MenuChromeTheme.StyleWellButton(closeBtn, false, 13);
        actions.AddChild(closeBtn);
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        _campaign?.MarkStrategicChange();
    }

    /// <summary>
    /// Let a save that is still being written finish. Before a load, which may be reading the
    /// file it is writing, and before the game closes, which would otherwise leave the player
    /// with the save they asked for a moment ago never written.
    /// </summary>
    private void WaitForPendingSave()
    {
        try { _pendingSave.Wait(TimeSpan.FromSeconds(30)); }
        catch (Exception) { /* SaveToSlot has already reported it */ }
    }

    private async System.Threading.Tasks.Task WaitForPendingSaveAsync()
    {
        var pending = _pendingSave;
        if (pending.IsCompleted) return;
        if (IsInstanceValid(_saveStatus))
            _saveStatus.Text = Tr("Waiting for the previous save to finish…");
        _waitingForSave = true;
        try
        {
            await pending;
        }
        catch (Exception) { /* SaveToSlot has already reported it */ }
        finally { _waitingForSave = false; }
    }

    private async void LoadFromSlot(string slot)
    {
        var restored = await RunLoadingOperation("Restoring a campaign", async () =>
        {
            await LoadingPhase("Reading and checking the save", 20);
            await RestoreCampaignFromSlot(slot);
        }, canReturn: true, onFailureDismissed: ReturnToMainMenuIfNoSurface);
        if (!restored && !_isLoading) ReturnToMainMenuIfNoSurface();
    }
    private void ReturnToMainMenuIfNoSurface()
    {
        if (!_campaignInProgress && (_hudLayer is null || !_hudLayer.Visible) &&
            (_pickerLayer is null || !_pickerLayer.Visible) && (_saveLoadLayer is null || !_saveLoadLayer.Visible))
            ShowMainMenu();
    }

    private async System.Threading.Tasks.Task RestoreCampaignFromSlot(string slot)
    {
        if (!_pendingSave.IsCompleted)
            await WaitForPendingSaveAsync();
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        // Gzip and the save graph are plain data. Parsing them off this thread lets the
        // loading plate keep drawing; the campaign is swapped in only after the parse returns.
        var provinces = _campaign?.ProvinceMap?.ProvinceCount ?? _globe?.ProvinceCount ?? 0;
        var result = await BindSavedCampaign(slot, provinces, atBoot: false);
        await WaitForMapPresentation();
        EnsureLoadingAlive();
        FinishSavedCampaign(result, atBoot: false);
    }

    private async System.Threading.Tasks.Task<SaveLoadResult> BindSavedCampaign(string slot, int provinces, bool atBoot)
    {
        var root = SaveRoot;
        var fingerprint = ModFingerprint;
        // The editor workspace is a mod too. A disabled workspace must not
        // override the campaigns of any enabled package with the same id.
        var sourceRoots = ScenarioRoots.ToArray();
        var result = await System.Threading.Tasks.Task.Run(() => ScenarioHistory.ReadWithRoots(sourceRoots,
            () => SaveSystem.Load(root, slot, fingerprint, provinces)));
        EnsureLoadingAlive();
        DiagnosticLogs.Write(result.Success ? "system" : "errors", $"LOAD_RESULT slot={slot} success={result.Success} detail={result.Warning}");
        if (!result.Success)
        {
            if (IsInstanceValid(_saveStatus)) _saveStatus.Text = result.Warning;
            throw new System.InvalidOperationException(result.Warning);
        }
        await LoadingPhase("Restoring countries, armies and orders", atBoot ? 40 : 70);
        // A mid-game failure cannot safely return to the previous world.
        // Cold entry instead dismisses to the independent front menu.
        _loadingCanReturn = atBoot;
        if (_campaign is not null) _campaign.Changed -= Refresh;
        _campaign = result.Campaign;
        ApplySkinOverlay();
        _pickerScenarioEntry = null;
        _campaignSeed = _campaign.Seed;
        if (_pickerSeed is not null) _pickerSeed.Text = _campaignSeed.ToString();
        _campaign.Changed += Refresh;

        // Everything the interface was pointing at belonged to the campaign that just
        // ended. An army, a state or a screen carried across would be a live reference
        // into a dead object graph, so selection is dropped wholesale rather than remapped.
        _selectedNation = _campaign.Player;
        _selectedState = _campaign.Player is { } seat
            ? _campaign.States.FirstOrDefault(state => state.NationMapIndex == seat.MapIndex)
            : ObserverUiRules.DefaultObservedState(_campaign);
        _pickerNation = _campaign.Player;
        _selectedArmy = null;
        _selectedArmies.Clear();
        _selectedProvinceId = 0;
        _openScreen = "";
        // Who an observer was watching, and whom to come back to, were countries of the world just left.
        _observerWatched = null;
        _observerReturnNationId = -1;
        _globe.SelectArmy(-1);
        // Formation ids are handed out in order from the seed, so a selection carried into
        // another save of the same scenario names real formations there - the same nation's,
        // never selected in this world - and the next right-click would send them.
        ClearSupportMapSelection();
        ClearDetail();
        ResetTrends();
        _lastAutosaveDay = -1;
        _leftAtHours = -1;
        // This is somebody's campaign now, so a new game started later has to build a new
        // world rather than carry this one into it.
        _campaignInProgress = !atBoot;
        if (atBoot) BindCampaignCommandsAndFlags();

        RebindCodeMods(fromSave: true);
        // Flags are chosen against the world they fly in; left on the last one, a country born
        // in this one - a secession, a rising - has no flag, only an empty frame.
        BindFlags(_campaign);
        _globe.BindCampaign(_campaign);
        return result;
    }

    private void FinishSavedCampaign(SaveLoadResult result, bool atBoot)
    {
        // Disk loads may contain a lost capital from an older build. Repair only after
        // restoring the political raster, even when paused; network attachment is read-only.
        CapitalCore.Tick(_campaign);
        // The save's own step and autosave, not whatever the player has set since - and for
        // a save written before campaigns kept their options, the player's current ones,
        // which the first read writes into it.
        if (atBoot) ApplyAllSettings();
        else
            foreach (var definition in SettingsCatalog.All)
                if (definition.Campaign) ApplySetting(definition.Id);
        ResetStrategicAudioState();
        // Any of these may not exist yet: a save continued from the front door never built the
        // country picker, and "Continue" ended on a NullReferenceException at the loading screen.
        if (_menuLayer is not null) _menuLayer.Visible = false;
        if (_pickerLayer is not null) _pickerLayer.Visible = false;
        if (_pauseMenuLayer is not null) _pauseMenuLayer.Visible = false;
        if (_saveLoadLayer is not null) _saveLoadLayer.Visible = false;
        if (_ledgerLayer is not null) _ledgerLayer.Visible = false;
        if (_researchLayer is not null) _researchLayer.Visible = false;
        if (_eventLayer is not null) _eventLayer.Visible = false;
        _hudLayer.Visible = true;
        _sidePanel.Visible = false;
        SetArmyPanelVisible(false);
        _pause.Text = _campaign.IsPaused ? "▶" : "II";
        StyleButton(_pause, _campaign.IsPaused);
        if (IsInstanceValid(_saveStatus))
            _saveStatus.Text = string.IsNullOrWhiteSpace(result.Warning) ? Tr("Campaign restored.") : result.Warning;
        PrepareCampaignEntryVisuals(frameOpeningView: true);
        Refresh();
    }

    private async void DeleteSave(string slot)
    {
        if (_waitingForSave) return;
        if (!_pendingSave.IsCompleted)
            await WaitForPendingSaveAsync();
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        if (IsInstanceValid(_saveStatus))
            _saveStatus.Text = SaveSystem.Delete(SaveRoot, slot) ? Tr("Save deleted.") : Tr("Slot was already empty.");
        RefreshSaveSlots();
    }

    private void QuickSave() => SaveToSlot(SaveSystem.QuickSlot);
    private void QuickLoad() => LoadFromSlot(SaveSystem.QuickSlot);

    private void LoadLatestSave()
    {
        var latest = SaveSystem.List(SaveRoot).FirstOrDefault();
        if (latest is null) { ShowSaveLoadInterface(); _saveStatus.Text = Tr("No saves exist yet."); return; }
        LoadFromSlot(latest.Slot);
    }

    private ulong _lastAutosaveMsec;

    /// <summary>
    /// Save when the calendar says so, but never twice inside
    /// <see cref="Defines.AutosaveMinimumSeconds"/> of real time. The first one of a session
    /// falls on the calendar's own day - the thirtieth, the sixtieth; after that it is the
    /// interval since the last one, so a save the clock held back is taken as soon as it may
    /// be rather than skipped until the calendar comes round again.
    /// </summary>
    private void MaybeAutosave()
    {
        var interval = _campaign?.Defines.AutosaveIntervalDays ?? 0;
        if (interval <= 0 || _campaign.ElapsedDays <= 0 || _campaign.ElapsedDays == _lastAutosaveDay) return;
        var due = _lastAutosaveDay < 0
            ? _campaign.ElapsedDays % interval == 0
            : _campaign.ElapsedDays - _lastAutosaveDay >= interval;
        if (!due) return;
        var now = Time.GetTicksMsec();
        var gap = (ulong)(Math.Max(0f, _campaign.Defines.AutosaveMinimumSeconds) * 1000f);
        if (_lastAutosaveMsec > 0 && now - _lastAutosaveMsec < gap) return;
        _lastAutosaveDay = _campaign.ElapsedDays;
        _lastAutosaveMsec = now;
        // Nobody in any chair: a watched world. A seated player who only looks around through F7 keeps his slot.
        var watched = _campaign.HumanSeats.Count == 0 && !_campaign.Nations.Any(nation => nation.IsHuman);
        SaveToSlot(watched ? SaveSystem.ObserverAutoSlot : SaveSystem.AutoSlot, true);
    }

    private long _leftAtHours = -1;

    /// <summary>
    /// A phone hid the game: the home button, a call, another app. Time stops, so the world does not run on
    /// with nobody watching, and the world is written to a slot of its own. A phone short of memory ends a
    /// hidden game without asking (seen on the S22, with either runtime), and what the player came back to
    /// was his last monthly autosave, or nothing if he keeps those off.
    /// A shared game is left alone: its clock is the host's, and every guest's with it.
    /// </summary>
    private void LeaveForBackground()
    {
        if (!OS.HasFeature("mobile") && Platform.PlatformProfile.Current?.IsMobile != true) return;
        if (_campaign is null || !_campaignInProgress || _networkConnected) return;
        var runnerHolds = _simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, _campaign);
        if (!(runnerHolds ? _simRunner.DesiredPaused : _campaign.IsPaused)) TogglePause();
        if (_campaign.ElapsedDays <= 0 || _campaign.SimulationFault.Length > 0) return;
        if (_waitingForSave || !_pendingSave.IsCompleted || _campaign.ElapsedHours == _leftAtHours) return;
        _leftAtHours = _campaign.ElapsedHours;
        SaveToSlot(SaveSystem.SuspendSlot, autosave: true);
    }
}
