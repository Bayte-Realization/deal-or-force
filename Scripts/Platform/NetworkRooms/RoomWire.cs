// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace DealOrForce.Rooms;

// One binary WebSocket message per ENet datagram, never an address or a destination port.
// A slot is allocated by the service, is never reused in a room and is unrelated to a Godot peer ID.
internal enum RoomMessage : byte
{
    Create = 1, Join, Created, Joined, Missing, Full, Busy,
    Connected = 16, Left, Packet
}

internal static class RoomWire
{
    internal const string Protocol = "dof.enet.v1";
    internal const string Path = "/dof/rooms";
    internal const int MaxGuests = 8;
    internal const int Header = 5;
    internal const int MaxDatagram = 4096;
    internal const int MaxFrame = MaxDatagram + Header;
    internal const int MaxGreeting = 1 + RoomInvite.Length;

    internal static byte[] Frame(RoomMessage type, uint slot, ReadOnlySpan<byte> payload = default)
    {
        if (payload.Length > MaxDatagram) throw new InvalidDataException();
        var result = new byte[Header + payload.Length];
        result[0] = (byte)type;
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(1), slot);
        payload.CopyTo(result.AsSpan(Header));
        return result;
    }

    internal static uint Slot(ReadOnlySpan<byte> frame) => BinaryPrimitives.ReadUInt32BigEndian(frame[1..]);

    internal static async ValueTask<int> Read(WebSocket socket, Memory<byte> buffer, CancellationToken token)
    {
        int position = 0;
        while (position < buffer.Length)
        {
            var result = await socket.ReceiveAsync(buffer[position..], token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return 0;
            if (result.MessageType != WebSocketMessageType.Binary || result.Count == 0) throw new InvalidDataException();
            position += result.Count;
            if (result.EndOfMessage) return position;
        }
        throw new InvalidDataException();
    }

    internal static ValueTask Write(WebSocket socket, ReadOnlyMemory<byte> packet, CancellationToken token) =>
        socket.SendAsync(packet, WebSocketMessageType.Binary, true, token);
}
