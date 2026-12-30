// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace DealOrForce.Simulation;

/// <summary>A document grant can be sequential, with no known size or seek support.
/// The caller keeps ownership while the archive checks or writes one private copy.</summary>
internal interface ITransferDocument : IDisposable
{
    bool IsEmpty { get; }
    int Read(Span<byte> destination);
    void Write(ReadOnlySpan<byte> data);
    void Flush();
}

internal sealed class StreamDocument(Stream stream) : ITransferDocument
{
    public bool IsEmpty => !stream.CanSeek || (stream.Length == 0 && stream.Position == 0);
    public int Read(Span<byte> destination) => stream.Read(destination);
    public void Write(ReadOnlySpan<byte> data) => stream.Write(data);
    public void Flush() => stream.Flush();
    public void Dispose() => stream.Dispose();
}

internal sealed record ArchiveSelection(SaveMetadata Save, bool Previous);
