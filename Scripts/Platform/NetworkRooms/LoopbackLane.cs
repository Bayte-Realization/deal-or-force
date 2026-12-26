// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace DealOrForce.Rooms;

/// <summary>One local UDP source port per guest, so ENet retains its own peer IDs and retransmission state.
/// Neither the server nor a remote guest can supply a socket address.</summary>
internal sealed class LoopbackLane : IAsyncDisposable
{
    private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly Task _receive;
    private readonly CancellationTokenSource _stop;
    private IPEndPoint _localPeer;

    internal int Port { get; }

    internal LoopbackLane(uint id, int hostPort, RoomPipe pipe, CancellationToken lifetime)
    {
        Port = ((IPEndPoint)_udp.Client.LocalEndPoint).Port;
        if (hostPort > 0) _localPeer = new IPEndPoint(IPAddress.Loopback, hostPort);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _receive = Forward(id, pipe, _stop.Token);
    }

    private async Task Forward(uint id, RoomPipe pipe, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var packet = await _udp.ReceiveAsync(token).ConfigureAwait(false);
                if (packet.Buffer.Length is 0 or > RoomWire.MaxDatagram) continue;
                if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)) continue;
                // The joining ENet client sends its first connect datagram before the host can answer.
                var local = Interlocked.CompareExchange(ref _localPeer, packet.RemoteEndPoint, null);
                if (local != null && !local.Equals(packet.RemoteEndPoint)) continue;
                // This boundary carries datagrams. ENet, not an unbounded queue, handles retry.
                pipe.Post(RoomWire.Frame(RoomMessage.Packet, id, packet.Buffer));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
    }

    internal async ValueTask Deliver(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        if (_receive.IsFaulted) throw new IOException("Local ENet lane closed.", _receive.Exception);
        var target = Volatile.Read(ref _localPeer);
        if (target is not null) await _udp.SendAsync(packet, target, token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _udp.Dispose();
        try { await _receive.ConfigureAwait(false); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        finally { _stop.Dispose(); }
    }
}
