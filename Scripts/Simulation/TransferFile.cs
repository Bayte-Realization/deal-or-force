// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

/// <summary>Private staging below, never in, the flat archive. Only our unique part can be removed.</summary>
internal sealed class TransferFile : IDisposable
{
    internal const int Block = 64 * 1024;
    private const long Reserve = 64L << 20;
    private readonly string _root;
    private readonly string _folder;
    private readonly string _part;
    private bool _owned;
    internal FileStream Stream { get; }
    internal long Bytes { get; private set; }
    internal string Sha256 { get; private set; }

    internal TransferFile(string root)
    {
        CheckRoot(root);
        _root = Path.GetFullPath(root);
        _folder = Path.Combine(_root, ".transfer");
        Directory.CreateDirectory(_folder);
        CheckLocal(_folder);
        _part = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".part");
        Stream = new FileStream(_part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, Block);
        _owned = true;
    }

    internal static void CheckRoot(string root)
    {
        Require(Path.IsPathFullyQualified(root), SaveTransferError.Io);
        if (Directory.Exists(root)) CheckLocal(root);
    }

    internal static void CheckLocal(string path) =>
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, SaveTransferError.Io);

    private void CheckLocation()
    {
        CheckLocal(_root);
        CheckLocal(_folder);
        CheckLocal(_part);
    }

    private long SpaceBudget()
    {
        try
        {
            long available = new DriveInfo(_folder).AvailableFreeSpace;
            return available > 0 ? Math.Max(0, available - Reserve) : long.MaxValue;
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            // Some Android filesystems cannot report free space. A failed write still aborts staging.
            return long.MaxValue;
        }
    }

    internal void Receive(ITransferDocument input, CancellationToken cancel)
    {
        var buffer = new byte[Block];
        long free = SpaceBudget();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count = FirstBlock(input, buffer, cancel);
        long limit = SaveContainer.TransferLimit(buffer.AsSpan(0, count));
        while (count != 0)
        {
            cancel.ThrowIfCancellationRequested();
            Require(count > 0 && count <= buffer.Length);
            Require(Bytes + count <= limit, SaveTransferError.TooLarge);
            Require(Bytes + count <= free, SaveTransferError.NoSpace);
            Stream.Write(buffer, 0, count);
            hash.AppendData(buffer, 0, count);
            Bytes += count;
            int next = (int)Math.Min(buffer.Length, limit - Bytes + 1);
            count = input.Read(buffer.AsSpan(0, next));
            Require(count <= next);
        }
        Stream.Flush(true);
        Stream.Position = 0;
        Sha256 = Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int FirstBlock(ITransferDocument input, byte[] buffer, CancellationToken cancel)
    {
        int count = 0;
        while (count < 4)
        {
            cancel.ThrowIfCancellationRequested();
            int read = input.Read(buffer.AsSpan(count));
            Require(read > 0 && read <= buffer.Length - count);
            count += read;
        }
        return count;
    }

    internal void Send(ITransferDocument output, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // Document providers may not expose either property. Local files must start empty.
        Require(output.IsEmpty, SaveTransferError.Io);
        Stream.Position = 0;
        var block = new byte[Block];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int read = Stream.Read(block, 0, block.Length);
            if (read == 0) break;
            output.Write(block.AsSpan(0, read));
            hash.AppendData(block, 0, read);
        }
        Require(Convert.ToHexString(hash.GetHashAndReset()) == Sha256, SaveTransferError.Changed);
        output.Flush();
    }

    internal string Publish()
    {
        CheckLocation();
        Stream.Position = 0;
        Require(Convert.ToHexString(SHA256.HashData(Stream)) == Sha256, SaveTransferError.Changed);
        Stream.Dispose();
        string slot = SaveTransfer.ImportedPrefix + Guid.NewGuid().ToString("N");
        string target = Path.Combine(_root, slot + SaveSystem.Extension);
        File.Move(_part, target, overwrite: false);
        _owned = false;
        return slot;
    }

    public void Dispose()
    {
        if (!_owned) return;
        _owned = false;
        // A final flush can fail. The private file still needs its own cleanup attempt.
        try { Stream.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { RemovePart(); }
    }

    private void RemovePart()
    {
        try
        {
            CheckLocation();
            File.Delete(_part);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TransferFailure)
        {
            // An inaccessible private part cannot become an archive entry.
        }
    }
}
