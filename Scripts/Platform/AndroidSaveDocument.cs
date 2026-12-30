// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using DealOrForce.Simulation;
using Godot;
using Document = Godot.FileAccess;

namespace DealOrForce.Platform;

/// <summary>One URI returned by the Android document picker. Never resolve a filesystem path.</summary>
internal sealed class AndroidSaveDocument : ITransferDocument
{
    private readonly Document _file;

    internal AndroidSaveDocument(string uri, Document.ModeFlags mode)
    {
        if (!uri.StartsWith("content://", StringComparison.Ordinal)) throw new IOException();
        _file = Document.Open(uri, mode) ?? throw new IOException();
    }

    // Only the system Create Document action gives us a writable URI.
    public bool IsEmpty => _file.GetPosition() == 0 && _file.GetLength() == 0;

    public int Read(Span<byte> destination)
    {
        if (destination.IsEmpty) return 0;
        var bytes = _file.GetBuffer(destination.Length);
        var status = _file.GetError();
        if (status is not (Error.Ok or Error.FileEof)) throw new IOException();
        // Godot 4.8 SAF also returns zero on an I/O failure, without setting EOF.
        if (bytes.Length == 0 && status != Error.FileEof) throw new IOException();
        bytes.AsSpan().CopyTo(destination);
        return bytes.Length;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (!_file.StoreBuffer(data)) throw new IOException();
    }

    public void Flush()
    {
        _file.Flush();
        if (_file.GetError() != Error.Ok) throw new IOException();
    }

    public void Dispose() => _file.Dispose();
}
