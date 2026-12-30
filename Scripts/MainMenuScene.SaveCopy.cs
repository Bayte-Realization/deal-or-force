// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private SaveCopyFlow _copyFlow;
    internal Func<bool, Action<string>, bool> DocumentPicker { get; set; } = PickCampaignDocument;

    private static bool PickCampaignDocument(bool writing, Action<string> selected)
    {
        if (!DisplayServer.HasFeature(DisplayServer.Feature.NativeDialogFile)) return false;
        var mode = writing ? DisplayServer.FileDialogMode.SaveFile : DisplayServer.FileDialogMode.OpenFile;
        var title = Loc.Get(writing ? "save.copy.export_title" : "save.copy.import_title");
        var name = writing ? $"Deal-or-Force-{DateTime.UtcNow:yyyyMMdd-HHmmss}.dofsave" : "";
        var callback = Callable.From((bool ok, string[] paths, int _) =>
            selected(ok && paths is { Length: 1 } ? paths[0] : ""));
        return DisplayServer.FileDialogShow(title, "", name, false, mode, Filters(writing), callback) == Error.Ok;
    }

    // A provider need not assign a MIME type to .dofsave. Inspect the selected bytes instead.
    private static string[] Filters(bool writing)
    {
        if (OS.GetName() == "Android") return [];
        return writing ? ["*.dofsave; Deal or Force"]
            : ["*.dofsave,*.dfsave,*.bdfsave,*.dofsave.json,*.dfsave.json,*.bdfsave.json; Deal or Force"];
    }

    private void CopyAction(HBoxContainer row, SaveMetadata selected = null, bool previous = false)
    {
        var importing = selected == null;
        var action = MenuAction(importing ? "save.copy.import" : "save.copy.export",
            () => ShowCopy(importing ? null : new ArchiveSelection(selected, previous)), IsMobileOrTouchPlatform ? 48 : 40);
        action.Name = importing ? "ImportCampaign" : "ExportCampaign";
        action.CustomMinimumSize = new Vector2(importing ? 160 : 126, action.CustomMinimumSize.Y);
        row.AddChild(action);
    }

    private void ShowCopy(ArchiveSelection selected)
    {
        if (_copyFlow != null || !_archive.Visible) return;
        try
        {
            var directory = DealOrForceGame.ResolveSaveRoot();
            var sheet = new SaveCopySheet(this, selected != null, IsMobileOrTouchPlatform);
            _copyFlow = new SaveCopyFlow(directory, sheet, DocumentPicker, ReturnToArchive);
            _archive.Hide();
            _copyFlow.Begin(selected);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ArchiveNote(Loc.Get("save.copy.io"));
        }
    }

    private void ReturnToArchive(string importedSlot)
    {
        _copyFlow = null;
        _archive.Show();
        if (string.IsNullOrEmpty(importedSlot)) return;
        _archiveTabs.Reset(previous: false);
        RefreshArchive(importedSlot);
        RefreshContinue();
    }
}
