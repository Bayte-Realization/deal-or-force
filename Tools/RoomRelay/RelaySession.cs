// SPDX-License-Identifier: GPL-3.0-only
using System.Net.WebSockets;
using System.Threading.RateLimiting;
using static DealOrForce.Rooms.RelayDirectory;

namespace DealOrForce.Rooms;

internal sealed class RelaySession(RelayDirectory directory)
{
    internal async Task Handle(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || context.Request.Headers.ContainsKey("Origin") ||
            !context.WebSockets.WebSocketRequestedProtocols.Contains(RoomWire.Protocol) ||
            context.Request.QueryString.HasValue)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync(RoomWire.Protocol);
        try { await Serve(socket, context.RequestAborted); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidDataException)
        {
            // Invalid or interrupted sessions terminate locally. Payloads and invitations are never logged.
            socket.Abort();
        }
    }

    private async Task Serve(WebSocket socket, CancellationToken stop)
    {
        using var helloLimit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        helloLimit.CancelAfter(TimeSpan.FromSeconds(8));
        var hello = new byte[RoomWire.MaxGreeting];
        int n = await RoomWire.Read(socket, hello, helloLimit.Token);
        if (n == 0) return;
        var pipe = new RoomPipe(socket, hello[0] == (byte)RoomMessage.Create ? 2048 : 512);
        var result = directory.Admit(pipe, hello.AsSpan(0, n), out var room, out var slot);
        if (result is not (RoomMessage.Created or RoomMessage.Joined))
        {
            await RoomWire.Write(socket, new[] { (byte)result }, helloLimit.Token);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", helloLimit.Token);
            return;
        }
        try
        {
            var welcome = slot == 0 ? RoomInvite.Greeting(result, room.Code) : new[] { (byte)result };
            await RoomWire.Write(socket, welcome, helloLimit.Token);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop, room.Stopped.Token);
            await pipe.Run(token => Pump(socket, room, slot, token), lifetime.Token);
        }
        finally { directory.Leave(room, slot); }
    }

    private async Task Pump(WebSocket socket, Room room, uint slot, CancellationToken token)
    {
        // Permit snapshot bursts but bound sustained traffic per connection. The relay never
        // decodes a game message. ENet owns retransmission and congestion control.
        int budget = slot == 0 ? 16 : 4;
        using var bytes = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = budget * 2 * 1024 * 1024, TokensPerPeriod = budget * 256 * 1024,
            QueueLimit = 0, ReplenishmentPeriod = TimeSpan.FromMilliseconds(250), AutoReplenishment = true
        });
        var buffer = new byte[RoomWire.MaxFrame];
        while (true)
        {
            var n = await RoomWire.Read(socket, buffer, token);
            if (n == 0) return;
            using var lease = bytes.AttemptAcquire(Math.Max(n, 256));
            if (!lease.IsAcquired) continue;
            directory.Route(room, slot, buffer.AsSpan(0, n));
        }
    }
}
