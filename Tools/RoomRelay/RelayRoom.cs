// SPDX-License-Identifier: GPL-3.0-only
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace DealOrForce.Rooms;

// All membership changes run under one short lock. No network I/O occurs while holding it.
internal sealed class RelayDirectory(int maxRooms)
{
    internal sealed class Room(string code, RoomPipe owner)
    {
        internal readonly string Code = code;
        internal readonly RoomPipe Owner = owner;
        internal readonly Dictionary<uint, RoomPipe> Guests = new();
        internal readonly CancellationTokenSource Stopped = new();
        internal uint NextSlot = 1;
    }

    private readonly Dictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    internal RoomMessage Admit(RoomPipe pipe, ReadOnlySpan<byte> hello, out Room room, out uint slot)
    {
        room = null;
        slot = 0;
        lock (_gate)
        {
            if (hello is [(byte)RoomMessage.Create])
            {
                if (_rooms.Count >= maxRooms) return RoomMessage.Busy;
                string code;
                do code = RandomNumberGenerator.GetString(RoomInvite.Alphabet, RoomInvite.Length);
                while (_rooms.ContainsKey(code));
                room = new Room(code, pipe);
                _rooms.Add(code, room);
                return RoomMessage.Created;
            }

            if (hello.Length != RoomWire.MaxGreeting || hello[0] != (byte)RoomMessage.Join)
                throw new InvalidDataException();
            var invitation = Encoding.ASCII.GetString(hello[1..]);
            if (!_rooms.TryGetValue(invitation, out room)) return RoomMessage.Missing;
            if (room.Guests.Count >= RoomWire.MaxGuests || room.NextSlot == uint.MaxValue) return RoomMessage.Full;
            slot = room.NextSlot++;
            if (!room.Owner.Post(RoomWire.Frame(RoomMessage.Connected, slot))) return RoomMessage.Busy;
            room.Guests.Add(slot, pipe);
            return RoomMessage.Joined;
        }
    }

    internal void Leave(Room room, uint slot)
    {
        bool close;
        lock (_gate)
        {
            if (slot != 0 && !room.Guests.Remove(slot)) return;
            close = slot == 0 || !room.Owner.Post(RoomWire.Frame(RoomMessage.Left, slot));
            if (close && !_rooms.Remove(room.Code)) return;
        }
        if (close) room.Stopped.Cancel();
    }

    internal void Route(Room room, uint senderSlot, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length <= RoomWire.Header || bytes[0] != (byte)RoomMessage.Packet) throw new InvalidDataException();
        var id = RoomWire.Slot(bytes);
        var body = bytes[RoomWire.Header..];
        if (senderSlot != 0)
        {
            // A guest has exactly one route and no choice of identity.
            if (id != 0) throw new InvalidDataException();
            room.Owner.Post(RoomWire.Frame(RoomMessage.Packet, senderSlot, body));
            return;
        }
        RoomPipe target;
        lock (_gate) { room.Guests.TryGetValue(id, out target); }
        target?.Post(RoomWire.Frame(RoomMessage.Packet, 0, body));
    }
}
