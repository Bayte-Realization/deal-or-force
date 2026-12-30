// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>One choice, one private draft, one explicit confirmation. No campaign is loaded here.</summary>
internal sealed class SaveCopyFlow
{
    private readonly string _root;
    private readonly CampaignDocuments _documents;
    private static readonly System.Collections.Generic.Dictionary<SaveTransferError, string> Errors = new()
    {
        [SaveTransferError.NotFound] = "not_found",
        [SaveTransferError.Changed] = "changed",
        [SaveTransferError.Unsupported] = "unsupported",
        [SaveTransferError.Incompatible] = "incompatible",
        [SaveTransferError.TooLarge] = "too_large",
        [SaveTransferError.Invalid] = "invalid",
        [SaveTransferError.NoSpace] = "no_space"
    };
    private readonly SaveCopySheet _sheet;
    private readonly Func<bool, Action<string>, bool> _pick;
    private readonly CancellationTokenSource _stop = new();
    private SaveTransfer _draft;
    private bool _busy;
    private bool _choosing;
    private bool _closed;
    private bool _writing;
    private string _slot;
    private readonly Action<string> _closedWith;

    internal SaveCopyFlow(string root, SaveCopySheet sheet,
        Func<bool, Action<string>, bool> picker, Action<string> closed)
    {
        _root = root;
        _documents = new CampaignDocuments(root);
        _pick = picker;
        _closedWith = closed;
        _sheet = sheet;
        _sheet.Cancel += Back;
        _sheet.Root.TreeExiting += Release;
    }

    internal void Begin(ArchiveSelection selected)
    {
        if (selected == null)
            _sheet.Present("import_hint", "choose", () => Choose(false));
        else
            Check(() => SaveTransfer.StageExport(_root, selected, out _draft, _stop.Token), true);
    }

    private void Choose(bool writing)
    {
        if (_closed || _busy) return;
        if (_choosing) return;
        _choosing = true;
        try
        {
            if (_pick(writing, path => Chosen(writing, path))) return;
        }
        catch (InvalidOperationException) { /* Platform picker closed during a scene change. */ }
        _choosing = false;
        _sheet.Present("unavailable");
    }

    private void Chosen(bool writing, string path)
    {
        if (_closed || !_choosing) return;
        _choosing = false;
        if (string.IsNullOrEmpty(path)) return;
        if (writing)
            Work(() => _documents.Write(path, _draft, _stop.Token), () => _sheet.Present("exported"));
        else
            Check(() => _documents.Read(path, _stop.Token, out _draft), false);
    }

    private void Check(Func<SaveTransferError> inspect, bool exporting)
    {
        Work(() => Failure(inspect()), () =>
        {
            _sheet.Describe(_draft, !exporting);
            if (exporting)
                _sheet.Present("export_hint", "save_as", () => Choose(true));
            else
                _sheet.Present("review", "add", Accept);
        }, checking: true);
    }

    private void Accept()
    {
        Work(() => Failure(_draft.Commit(out _slot)), () => _sheet.Present("imported"));
    }

    private async void Work(Func<string> operation, Action done, bool checking = false)
    {
        if (_closed || _busy) return;
        _busy = true;
        _writing = !checking;
        _sheet.Progress(checking);
        string error;
        try
        {
            error = await Task.Run(() => TryWork(operation, checking));
        }
        finally
        {
            _busy = false;
            _writing = false;
            if (_closed) DisposeDraft();
        }

        if (_closed || !_sheet.Active) return;
        if (error == null) done();
        else _sheet.Present(error);
    }

    internal void Back()
    {
        if (_closed || _writing) return;
        Release();
        _sheet.Root.Hide();
        _sheet.Root.QueueFree();
        _closedWith(_slot);
    }

    private void Release()
    {
        if (_closed) return;
        _closed = true;
        _stop.Cancel();
        if (!_busy) DisposeDraft();
    }

    private void DisposeDraft()
    {
        _draft?.Dispose();
        _stop.Dispose();
    }

    private static string TryWork(Func<string> operation, bool checking)
    {
        string result = null;
        var error = TransferFailure.Try(() => result = operation());
        if (error == SaveTransferError.None) return result;
        return checking ? Failure(error) : "partial";
    }

    private static string Failure(SaveTransferError error)
    {
        if (error == SaveTransferError.None) return null;
        return Errors.TryGetValue(error, out var cause) ? cause : "io";
    }
}
