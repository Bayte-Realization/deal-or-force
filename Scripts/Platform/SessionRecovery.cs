// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;

namespace DealOrForce.Platform;

/// <summary>A fatal signal for one managed process. An unfinished session alone means nothing.</summary>
internal sealed class SessionRecovery : IDisposable
{
    internal const string FileName = "session-recovery.v1";
    private const int TokenSize = 16;
    private static ReadOnlySpan<byte> Magic => "DOFR0001"u8;
    private readonly FileStream _stream;
    private readonly byte[] _token;
    private readonly bool _launcher;
    private int _offer;
    private int _marked;

    private SessionRecovery(FileStream stream, bool launcher)
    {
        _stream = stream;
        _launcher = launcher;
        _offer = PreviousConfirmed(stream) ? 1 : 0;
        _token = Guid.NewGuid().ToByteArray();
        // Clear the previous confirmation before the menu can offer it. Nothing
        // is inferred from a missing exit, a pause, or a stale diagnostic file.
        stream.SetLength(0);
        stream.Position = 0;
        stream.Write(Magic);
        stream.Write(_token);
        stream.Write(new byte[TokenSize]);
        stream.Flush(true);
    }

    private static bool PreviousConfirmed(FileStream stream)
    {
        if (stream.Length != Magic.Length + 2 * TokenSize) return false;
        Span<byte> data = stackalloc byte[Magic.Length + 2 * TokenSize];
        stream.ReadExactly(data);
        var started = data.Slice(Magic.Length, TokenSize);
        if (!data.StartsWith(Magic)) return false;
        return new Guid(started) != Guid.Empty && started.SequenceEqual(data[(Magic.Length + TokenSize)..]);
    }

    // One lease per profile. Failure to acquire it must not block startup.
    internal static SessionRecovery Begin(string directory, string watcher)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) return null;
        FileStream stream = null;
        try
        {
            stream = new FileStream(Path.Combine(directory, FileName), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
            return new SessionRecovery(stream, watcher == "launcher");
        }
        catch
        {
            try { stream?.Dispose(); } catch { }
            return null;
        }
    }

    internal bool TakeNotice() => Interlocked.Exchange(ref _offer, 0) != 0;

    // May run on a worker under memory pressure. No Godot API, stack formatting,
    // paths, timestamps, save names or exception text on this path.
    internal void OnUnhandled(bool terminating, bool attached)
    {
        if (!terminating) return;
        if (attached || _launcher) return;
        if (Interlocked.Exchange(ref _marked, 1) != 0) return;
        try
        {
            _stream.Position = Magic.Length + TokenSize;
            _stream.Write(_token);
            _stream.Flush(true);
        }
        catch { }
    }

    public void Dispose() => _stream.Dispose();
}
