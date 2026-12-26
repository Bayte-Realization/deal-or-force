// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DealOrForce.Rooms;

/// <summary>One writer per connection. A slow guest cannot block another guest's control frames.</summary>
internal sealed class RoomPipe
{
    private readonly Channel<byte[]> _pending;
    private readonly WebSocket _socket;
    internal RoomPipe(WebSocket socket, int capacity)
    {
        _socket = socket;
        _pending = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
        });
    }

    internal bool Post(byte[] frame) => _pending.Writer.TryWrite(frame);

    internal async Task Run(Func<CancellationToken, Task> receive, CancellationToken stop)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var sending = Send(lifetime.Token);
        var reading = receive(lifetime.Token);
        var first = await Task.WhenAny(reading, sending).ConfigureAwait(false);
        _pending.Writer.TryComplete();
        await lifetime.CancelAsync().ConfigureAwait(false);
        _socket.Abort();
        try { await Task.WhenAll(reading, sending).ConfigureAwait(false); }
        catch (Exception) when (first.IsCompletedSuccessfully || stop.IsCancellationRequested) { }
    }

    private async Task Send(CancellationToken token)
    {
        await foreach (var next in _pending.Reader.ReadAllAsync(token).ConfigureAwait(false))
            await RoomWire.Write(_socket, next, token).ConfigureAwait(false);
    }
}
