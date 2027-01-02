using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class DiplomaticRelation
{
    // One table at a time. Neither the wire format nor the dormancy predicate sees this index.
    [JsonIgnore] internal int TableSlot = -1;
}

public sealed partial class Campaign
{
    internal readonly RelationTableOrder ActiveOrder = new();
    internal readonly RelationTableOrder DormantOrder = new();
}

/// <summary>
/// Markets and crises walk the relation tables in storage order. Deleting a pair leaves
/// a slot reused before a new row is appended. Saving just the surviving pairs preserves
/// today's order, but changes the next insertion. Remember only the vacant slots, in
/// removal order. The running simulation still uses the original dictionaries.
/// </summary>
internal sealed class RelationTableOrder
{
    private readonly List<int> _vacant = new();

    internal int[] Snapshot() => _vacant.Count == 0 ? null : _vacant.ToArray();

    internal void Insert(Dictionary<long, DiplomaticRelation> table, long key, DiplomaticRelation row)
    {
        var last = _vacant.Count - 1;
        row.TableSlot = last < 0 ? table.Count : _vacant[last];
        if (last >= 0) _vacant.RemoveAt(last);
        table.Add(key, row);
    }

    internal bool Remove(Dictionary<long, DiplomaticRelation> table, long key, out DiplomaticRelation row)
    {
        if (!table.Remove(key, out row)) return false;
        if (row.TableSlot >= 0) _vacant.Add(row.TableSlot);
        row.TableSlot = -1;
        return true;
    }

    internal void Compact(Dictionary<long, DiplomaticRelation> table,
        List<KeyValuePair<long, DiplomaticRelation>> kept)
    {
        _vacant.Clear();
        table.Clear();
        foreach (var entry in kept) Insert(table, entry.Key, entry.Value);
    }

    // Recreate the original insertion/removal history with temporary keys outside
    // the nonnegative country-pair domain. The table is private to the loader here.
    internal void Restore(Dictionary<long, DiplomaticRelation> table,
        Dictionary<long, DiplomaticRelation> rows, bool dormant, int[] vacant)
    {
        table.Clear();
        _vacant.Clear();
        if (vacant is not { Length: > 0 })
        {
            foreach (var entry in rows)
                if (entry.Value.Dormant == dormant) Insert(table, entry.Key, entry.Value);
            return;
        }

        if (vacant.Length > 1_000_000) throw new InvalidDataException("Too many vacant relation slots.");
        var length = vacant.Length;
        foreach (var row in rows.Values)
            if (row.Dormant == dormant) length++;
        var gaps = new bool[length];
        foreach (var slot in vacant)
        {
            if ((uint)slot >= (uint)length || gaps[slot])
                throw new InvalidDataException("Invalid or duplicate vacant relation slot.");
            gaps[slot] = true;
        }

        // Reserve the validated slots once, including the temporary gap keys.
        table.EnsureCapacity(length);
        using var iter = ((IEnumerable<KeyValuePair<long, DiplomaticRelation>>)rows).GetEnumerator();
        for (var i = 0; i < length; i++)
        {
            if (gaps[i])
            {
                table.Add(~(long)i, null);
                continue;
            }
            do
            {
                if (!iter.MoveNext()) throw new InvalidDataException("Missing diplomatic relation.");
            } while (iter.Current.Value.Dormant != dormant);
            Insert(table, iter.Current.Key, iter.Current.Value);
        }
        foreach (var slot in vacant) table.Remove(~(long)slot);
        _vacant.AddRange(vacant);
    }
}
