// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

/// <summary>A detached, verified archive entry. The caller owns both external streams.
/// Use one worker at a time and dispose the draft after confirmation or cancellation.</summary>
internal sealed class SaveTransfer : IDisposable
{
    internal const string ImportedPrefix = "import_";

    internal static bool IsImportedSlot(string slot) =>
        slot?.StartsWith(ImportedPrefix, StringComparison.Ordinal) == true &&
        Guid.TryParseExact(slot.AsSpan(ImportedPrefix.Length), "N", out _);

    internal const long BinaryLimit = 128L << 20;
    internal const long TextLimit = 256L << 20;
    internal const long ExpandedLimit = 512L << 20;

    private readonly TransferFile _copy;
    private readonly bool _import;
    private bool _finished;

    private SaveTransfer(TransferFile copy, SaveMetadata metadata, bool import)
    {
        _copy = copy;
        Metadata = metadata;
        _import = import;
    }

    internal SaveMetadata Metadata { get; }
    internal long Bytes => _copy.Bytes;
    internal string Sha256 => _copy.Sha256;

    internal static SaveTransferError StageImport(string saveRoot, ITransferDocument source,
        out SaveTransfer draft, CancellationToken cancel = default)
    {
        SaveTransfer next = null;
        var result = Try(() => next = Stage(saveRoot, source, null, cancel));
        draft = next;
        return result;
    }

    internal static SaveTransferError StageExport(string saveRoot, ArchiveSelection selected,
        out SaveTransfer draft, CancellationToken cancel = default)
    {
        SaveTransfer next = null;
        var result = Try(() =>
        {
            cancel.ThrowIfCancellationRequested();
            Require(selected != null, SaveTransferError.NotFound);
            using var source = SaveSystem.OpenForTransfer(saveRoot, selected.Save, selected.Previous);
            Require(source.Length <= TextLimit, SaveTransferError.TooLarge);
            next = Stage(saveRoot, new StreamDocument(source), selected.Save, cancel);
        });
        // Closing the selected source can fail after the copy has passed inspection.
        if (result != SaveTransferError.None)
        {
            next?.Dispose();
            next = null;
        }
        draft = next;
        return result;
    }

    private static SaveTransfer Stage(string root, ITransferDocument source, SaveMetadata selected, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Require(source is not null, SaveTransferError.Io);
        var copy = new TransferFile(root);
        try
        {
            copy.Receive(source, cancel);
            var card = SaveContainer.InspectTransfer(copy.Stream, cancel);
            if (selected is not null) Match(selected, card);
            cancel.ThrowIfCancellationRequested();
            return new SaveTransfer(copy, card, selected is null);
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static void Match(SaveMetadata expected, SaveMetadata actual)
    {
        // A reimport gets its own filename. The old slot in its embedded card is never a path.
        Require(expected.SavedUtc == actual.SavedUtc && expected.Seed == actual.Seed, SaveTransferError.Changed);
        Require(expected.CompressedBytes == actual.CompressedBytes, SaveTransferError.Changed);
        Require(expected.DisplayName == actual.DisplayName && expected.MapId == actual.MapId, SaveTransferError.Changed);
        actual.Slot = expected.Slot;
    }

    /// <summary>The destination must be a new, empty document from the system create action.</summary>
    internal SaveTransferError WriteTo(ITransferDocument destination, CancellationToken cancel = default) => Try(() =>
    {
        Require(!_import && !_finished && destination is not null, SaveTransferError.Invalid);
        _finished = true;
        _copy.Send(destination, cancel);
    });

    // Check an external copy after closing and reopening the provider's document.
    internal bool Matches(ITransferDocument input, CancellationToken token = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[TransferFile.Block];
        long remaining = Bytes;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int requested = (int)Math.Min(remaining, buffer.Length);
            int count = input.Read(buffer.AsSpan(0, requested));
            if (count <= 0 || count > requested) return false;
            remaining -= count;
            hash.AppendData(buffer, 0, count);
        }
        return input.Read(buffer.AsSpan(0, 1)) == 0 && Convert.ToHexString(hash.GetHashAndReset()) == Sha256;
    }

    internal SaveTransferError Commit(out string slot)
    {
        string local = null;
        var result = Try(() =>
        {
            Require(_import && !_finished);
            _finished = true;
            local = _copy.Publish();
        });
        slot = local;
        return result;
    }

    public void Dispose()
    {
        _finished = true;
        _copy.Dispose();
    }
}

public static partial class SaveSystem
{
    // Match the exact archive card. Never fall back to a normalised name or another version.
    internal static FileStream OpenForTransfer(string root, SaveMetadata card, bool previous)
    {
        TransferFile.CheckRoot(root);
        Require(!string.IsNullOrEmpty(card?.Slot), SaveTransferError.NotFound);
        Require(LatestFiles(root, previous).TryGetValue(card.Slot, out var selected), SaveTransferError.NotFound);
        Require(selected.Slot == card.Slot, SaveTransferError.Changed);
        // A legacy suffix may hold today's exact bytes. Only the verified document travels.
        TransferFile.CheckLocal(selected.Path);
        return new FileStream(selected.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            DefaultIoBufferBytes, FileOptions.SequentialScan);
    }
}
