// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DealOrForce.Rooms;

internal enum RoomState { Connecting, Ready, Missing, Full, Busy, Offline, Closed, TimedOut, Invalid }

/// <summary>Worker-side transport only. Godot sees the published state on its main thread.</summary>
internal sealed class RoomLink : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<uint, LoopbackLane> _lanes = new();
    private readonly int _hostPort;
    private volatile RoomState _state = RoomState.Connecting;
    private int _disposed;
    internal RoomState State => _state;
    internal Uri Endpoint { get; }
    internal bool Hosting => _hostPort > 0;
    internal string Code { get; private set; }
    internal int GuestPort { get; private set; }
    internal Task Completion { get; }

    internal RoomLink(Uri endpoint, int hostPort, string code = "")
    {
        if (!RoomInvite.TryEndpoint(endpoint?.AbsoluteUri, out var validated) || validated != endpoint)
            throw new ArgumentException("Expected a validated room endpoint.");
        if (hostPort is < 0 or > 65535 || hostPort == 0 && RoomInvite.Code(code).Length == 0)
            throw new ArgumentException("Invalid local host or guest invitation.");
        Endpoint = endpoint;
        _hostPort = hostPort;
        Code = RoomInvite.Code(code);
        Completion = Task.Run(Run);
    }

    private async Task Run()
    {
        try
        {
            using var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol(RoomWire.Protocol);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
            var outcome = await Connect(socket, _stop.Token).ConfigureAwait(false);
            if (outcome != RoomState.Ready) { _state = outcome; return; }
            var pipe = new RoomPipe(socket, Hosting ? 2048 : 512);
            if (!Hosting) GuestPort = Add(0, pipe, _stop.Token).Port;
            _state = RoomState.Ready;
            await pipe.Run(token => Receive(socket, pipe, token), _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { _state = RoomState.TimedOut; }
        catch (InvalidDataException) { _state = RoomState.Invalid; }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        catch (Exception) { _state = _state == RoomState.Ready ? RoomState.Closed : RoomState.Offline; }
        finally
        {
            if (_state is RoomState.Ready or RoomState.Connecting) _state = RoomState.Closed;
            foreach (var lane in _lanes.Values) await lane.DisposeAsync().ConfigureAwait(false);
            _lanes.Clear();
        }
    }

    private async Task<RoomState> Connect(ClientWebSocket socket, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var http = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        await socket.ConnectAsync(Endpoint, http, token).ConfigureAwait(false);
        if (socket.SubProtocol != RoomWire.Protocol) return RoomState.Invalid;
        var request = Hosting ? new[] { (byte)RoomMessage.Create } : RoomInvite.Greeting(RoomMessage.Join, Code);
        await RoomWire.Write(socket, request, token).ConfigureAwait(false);
        var answer = new byte[RoomWire.MaxGreeting];
        int n = await RoomWire.Read(socket, answer, token).ConfigureAwait(false);
        return ReadWelcome(answer, n);
    }

    private RoomState ReadWelcome(byte[] message, int bytes)
    {
        var type = (RoomMessage)message[0];
        if (Hosting && type == RoomMessage.Created && bytes == RoomWire.MaxGreeting)
        {
            Code = RoomInvite.Code(Encoding.ASCII.GetString(message, 1, RoomInvite.Length));
            return Code.Length == RoomInvite.Length ? RoomState.Ready : RoomState.Invalid;
        }
        if (bytes != 1) return RoomState.Invalid;
        return type switch
        {
            RoomMessage.Joined when !Hosting => RoomState.Ready,
            RoomMessage.Missing => RoomState.Missing,
            RoomMessage.Busy => RoomState.Busy,
            RoomMessage.Full => RoomState.Full,
            _ => RoomState.Invalid
        };
    }

    private LoopbackLane Add(uint id, RoomPipe pipe, CancellationToken token)
    {
        if (_lanes.Count >= RoomWire.MaxGuests || _lanes.ContainsKey(id)) throw new InvalidDataException();
        var lane = new LoopbackLane(id, _hostPort, pipe, token);
        _lanes.Add(id, lane);
        return lane;
    }

    private async Task Receive(WebSocket socket, RoomPipe pipe, CancellationToken token)
    {
        var buffer = new byte[RoomWire.MaxFrame];
        while (true)
        {
            int n = await RoomWire.Read(socket, buffer, token).ConfigureAwait(false);
            if (n == 0) return;
            if (n < RoomWire.Header) throw new InvalidDataException();
            var id = RoomWire.Slot(buffer);
            if ((id != 0) != Hosting) throw new InvalidDataException();
            switch ((RoomMessage)buffer[0])
            {
                case RoomMessage.Connected when Hosting && n == RoomWire.Header:
                    Add(id, pipe, token);
                    break;
                case RoomMessage.Left when Hosting && n == RoomWire.Header:
                    if (_lanes.Remove(id, out var left)) await left.DisposeAsync().ConfigureAwait(false);
                    break;
                case RoomMessage.Packet when n > RoomWire.Header:
                    if (_lanes.TryGetValue(id, out var lane))
                        await lane.Deliver(buffer.AsMemory(RoomWire.Header, n - RoomWire.Header), token).ConfigureAwait(false);
                    break;
                default:
                    throw new InvalidDataException();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _ = Completion.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
