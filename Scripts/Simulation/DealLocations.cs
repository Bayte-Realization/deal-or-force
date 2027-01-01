// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>One region (or a part held separately) as ceded, in the order of the signed terms.</summary>
public sealed record DealLocation(int GiverId, int ReceiverId, IReadOnlyList<int> Provinces);

public static class DealLocations
{
    internal static bool IsDeal(string kind) => kind is "deal_signed" or "border_sale" or "border_purchase" or "border_swap";

    /// <summary>True even if the map no longer matches. Do not guess another location in that case.</summary>
    public static bool HasSnapshot(ChronicleEntry entry) =>
        entry is { Public: true, Land: not null } && IsDeal(entry.Kind);

    public static IReadOnlyList<DealLocation> For(Campaign c, ChronicleEntry entry)
    {
        if (c is null || !HasSnapshot(entry)) return Array.Empty<DealLocation>();
        return ReferenceEquals(NewsFeed.Stored(c, entry.Sequence), entry)
            ? entry.Land.Resolve(c, entry) : Array.Empty<DealLocation>();
    }

    public static IReadOnlyList<DealLocation> For(Campaign c, NewsFeed.Line line)
    {
        if (line is null || !IsDeal(line.Kind)) return Array.Empty<DealLocation>();
        if (c is null or { Player: null, ObserverMode: false }) return Array.Empty<DealLocation>();
        var entry = NewsFeed.Stored(c, line.Sequence);
        return HasSnapshot(entry) && SameEvent(line, entry)
            ? entry.Land.Resolve(c, entry) : Array.Empty<DealLocation>();
    }

    private static bool SameEvent(NewsFeed.Line line, ChronicleEntry entry) =>
        (line.Kind, line.Day, line.ActorId, line.TargetId) == (entry.Kind, entry.Day, entry.ActorId, entry.TargetId);
}

public static partial class Ultimatum
{
    public sealed partial record DealOutcome
    {
        // Border diplomacy reports its own headline after the signed deal.
        internal DealFootprint Land { get; init; }
    }
}

// Neither the current owner nor a reusable state number is a reliable key after reunion.
internal readonly record struct DealArea(bool FromTarget, (int Province, int Cell)[] Ground)
{
    internal bool Matches(ProvinceTopology map) => Ground.All(point =>
        (uint)point.Cell < map.CellToProvince.Length && map.ProvinceCenterCell[point.Province] == point.Cell &&
        map.CellToProvince[point.Cell] == point.Province);

    internal DealLocation Locate(ProvinceTopology map, ChronicleEntry entry)
    {
        var ids = Ground.Where(p => !map.IsWater(p.Province)).Select(p => p.Province).ToArray();
        if (ids.Length == 0) return null;
        var (giver, receiver) = FromTarget ? (entry.TargetId, entry.ActorId) : (entry.ActorId, entry.TargetId);
        return new(giver, receiver, Array.AsReadOnly(ids));
    }
}

internal readonly record struct DealGrid(string Id, int Count, int Width, int Height)
{
    internal static DealGrid Of(Campaign c)
    {
        var map = c.ProvinceMap;
        var id = string.IsNullOrWhiteSpace(c.MapId) ? MapCatalog.StandardId : c.MapId.Trim();
        return new(id, map.ProvinceCount, map.Width, map.Height);
    }

    internal bool Matches(Campaign c)
    {
        if (c.ProvinceMap is null) return false;
        var current = Of(c);
        return (Count, Width, Height) == (current.Count, current.Width, current.Height) &&
            string.Equals(Id, current.Id, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed partial record DealFootprint
{
    private DealGrid Grid { get; }
    internal DealArea[] Areas { get; }

    private DealFootprint(DealGrid grid, DealArea[] areas) => (Grid, Areas) = (grid, areas);

    internal static DealFootprint Capture(Campaign c, Ultimatum.Deal deal, int[] fromGround, int[] toGround)
    {
        if (deal.From.ReleaseRegions) fromGround = Array.Empty<int>();
        if (deal.To.ReleaseRegions) toGround = Array.Empty<int>();
        if (fromGround.Length + toGround.Length == 0) return null;
        var map = c.ProvinceMap;
        var areas = Half(map, fromGround, false).Concat(Half(map, toGround, true)).ToArray();
        return new(DealGrid.Of(c), areas);
    }

    private static IEnumerable<DealArea> Half(ProvinceTopology map, int[] ground, bool fromTarget) =>
        ground.GroupBy(p => map.ProvinceToState[p]).OrderBy(group => group.Key)
            .Select(group => new DealArea(fromTarget, group.Select(p => (p, map.ProvinceCenterCell[p])).ToArray()));

    internal IReadOnlyList<DealLocation> Resolve(Campaign c, ChronicleEntry entry)
    {
        if (!ValidParties(entry) || !SameGrid(c)) return Array.Empty<DealLocation>();
        return Array.AsReadOnly(Areas.Select(area => area.Locate(c.ProvinceMap, entry))
            .Where(location => location is not null).ToArray());
    }

    private static bool ValidParties(ChronicleEntry entry) =>
        entry.ActorId >= 0 && entry.TargetId >= 0 && entry.ActorId != entry.TargetId;

    private bool SameGrid(Campaign c) => Grid.Matches(c) && Areas.All(area => area.Matches(c.ProvinceMap));

    // Chronicle rows have value equality, including after a save or a peer join.
    public bool Equals(DealFootprint other) =>
        other is not null && Grid == other.Grid &&
        Areas.Length == other.Areas.Length && Areas.Zip(other.Areas).All(pair =>
            pair.First.FromTarget == pair.Second.FromTarget && pair.First.Ground.AsSpan().SequenceEqual(pair.Second.Ground));

    public override int GetHashCode() => HashCode.Combine(Grid, Areas.Length);
}
