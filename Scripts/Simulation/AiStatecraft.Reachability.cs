using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RBush;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    internal sealed class NationSpatialEntry : ISpatialData
    {
        public readonly Nation Nation;
        private readonly Envelope _envelope;

        public NationSpatialEntry(Nation nation, float normalizedLon, float lat)
        {
            Nation = nation;
            _envelope = new Envelope(normalizedLon, lat, normalizedLon, lat);
        }

        public ref readonly Envelope Envelope => ref _envelope;
    }

    private static float WrapLongitudeDegrees(float lon)
    {
        if (!float.IsFinite(lon)) return 0f;
        if (lon is >= -180f and <= 180f) return lon;
        // A very large finite value from a mod can have a ULP larger than a
        // complete turn. Repeated subtraction would then never make progress.
        var wrapped = lon % 360f;
        if (wrapped == 0f) return 0f;
        if (wrapped > 180f) return wrapped - 360f;
        return wrapped < -180f ? wrapped + 360f : wrapped;
    }

    internal static RBush<NationSpatialEntry> EnsureNationSpatialTree(DailyTables dailyTables,
        IReadOnlyList<Nation> active, int elapsedDays)
    {
        long stamp = ((long)elapsedDays << 32) | (uint)active.Count;
        // Publish the tree before the stamp. A worker must not see the new
        // day beside the previous day's capital positions.
        if (System.Threading.Volatile.Read(ref dailyTables.NationSpatialStamp) == stamp)
            return dailyTables.NationSpatialTree;
        lock (dailyTables.SpatialGate)
        {
            var tree = dailyTables.NationSpatialTree;
            if (dailyTables.NationSpatialStamp == stamp) return tree;
            // Capitals rarely move. Compare directly against the previous
            // inputs without clearing and copying every nation each day.
            if (tree is null || !SameSpatialInputs(active, dailyTables.NationSpatialInputs))
                dailyTables.NationSpatialTree = tree = BuildSpatialTree(dailyTables, active);
            System.Threading.Volatile.Write(ref dailyTables.NationSpatialStamp, stamp);
            return tree;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasSpatialCapital(Nation n) =>
        n is not null && n.Population > 0 && float.IsFinite(n.CapitalLatitude) && float.IsFinite(n.CapitalLongitude);

    private static bool SameSpatialInputs(IReadOnlyList<Nation> active,
        List<(Nation Nation, float Longitude, float Latitude)> previous)
    {
        // Campaign exposes the active array as IReadOnlyList. Avoid dispatching
        // through that interface for every unchanged capital.
        var nations = active as Nation[];
        int count = active.Count;
        int index = 0;
        for (int i = 0; i < count; i++)
        {
            var nation = nations is null ? active[i] : nations[i];
            if (!HasSpatialCapital(nation)) continue;
            if (index >= previous.Count) return false;
            var old = previous[index++];
            if (!ReferenceEquals(nation, old.Nation)) return false;
            if (BitConverter.SingleToInt32Bits(WrapLongitudeDegrees(nation.CapitalLongitude)) !=
                BitConverter.SingleToInt32Bits(old.Longitude)) return false;
            if (BitConverter.SingleToInt32Bits(nation.CapitalLatitude) !=
                BitConverter.SingleToInt32Bits(old.Latitude)) return false;
        }
        return index == previous.Count;
    }

    private static RBush<NationSpatialEntry> BuildSpatialTree(DailyTables tables, IReadOnlyList<Nation> active)
    {
        var inputs = tables.NationSpatialScratch;
        inputs.Clear();
        var entries = new List<NationSpatialEntry>(active.Count);
        for (int i = 0; i < active.Count; i++)
        {
            var n = active[i];
            if (!HasSpatialCapital(n)) continue;
            float lon = WrapLongitudeDegrees(n.CapitalLongitude);
            inputs.Add((n, lon, n.CapitalLatitude));
            entries.Add(new NationSpatialEntry(n, lon, n.CapitalLatitude));
        }
        var tree = new RBush<NationSpatialEntry>();
        if (entries.Count > 0) tree.BulkLoad(entries);
        tables.NationSpatialInputs.Clear();
        tables.NationSpatialInputs.AddRange(inputs);
        return tree;
    }

    internal static void CollectOverseasCandidatesRBush(RBush<NationSpatialEntry> tree, int selfId,
        float fromLat, float fromLon, float reach, List<int> targets, Dictionary<int, float> distByMapIndex) =>
        new InvasionArea(selfId, fromLat, fromLon, reach).Collect(tree, targets, distByMapIndex);

    private readonly struct InvasionArea(int selfId, float fromLat, float fromLon, float reach)
    {
        public void Collect(RBush<NationSpatialEntry> tree, List<int> targets, Dictionary<int, float> distances)
        {
            if (tree is null || tree.Count == 0) return;
            if (!float.IsFinite(fromLat) || !float.IsFinite(fromLon) || reach < 0f) return;

            var clampedLat = Math.Clamp(fromLat, -90f, 90f);
            var normLon = WrapLongitudeDegrees(fromLon);
            var minLat = (double)clampedLat - reach - 0.05;
            var maxLat = (double)clampedLat + reach + 0.05;
            var lonSpan = LongitudeSpan(clampedLat);
            if (lonSpan >= 180.0)
            {
                Scan(tree, new Envelope(-180.1, minLat, 180.1, maxLat), targets, distances);
                return;
            }

            var lo = (double)normLon - lonSpan;
            var hi = (double)normLon + lonSpan;
            // Antimeridian split boxes are strictly disjoint because lonSpan < 180.
            if (lo < -180.0)
            {
                Scan(tree, new Envelope(lo + 360.0, minLat, 180.1, maxLat), targets, distances);
                Scan(tree, new Envelope(-180.1, minLat, hi, maxLat), targets, distances);
            }
            else if (hi > 180.0)
            {
                Scan(tree, new Envelope(lo, minLat, 180.1, maxLat), targets, distances);
                Scan(tree, new Envelope(-180.1, minLat, hi - 360.0, maxLat), targets, distances);
            }
            else
                Scan(tree, new Envelope(lo, minLat, hi, maxLat), targets, distances);
        }

        private double LongitudeSpan(float clampedLat)
        {
            var maxAbsMidLat = Math.Min(89.9, Math.Abs((double)clampedLat) + reach * 0.5 + 0.05);
            var cosMin = Math.Cos(maxAbsMidLat * Math.PI / 180.0);
            return cosMin > 1e-4 ? (reach / cosMin) + 0.05 : 181.0;
        }

        private void Scan(RBush<NationSpatialEntry> tree, in Envelope env, List<int> targets,
            Dictionary<int, float> distances)
        {
            var hits = tree.Search(env);
            for (int i = 0; i < hits.Count; i++)
            {
                var other = hits[i].Nation;
                if (other.Id == selfId || other.Population <= 0) continue;
                float distance = NavalOperations.Distance(fromLat, fromLon, other.CapitalLatitude, other.CapitalLongitude);
                if (distance > reach) continue;
                if (distances.TryAdd(other.MapIndex, distance)) targets?.Add(other.MapIndex);
            }
        }
    }

    [ThreadStatic] private static List<int> _reachableTargetsScratch;
    [ThreadStatic] private static OverseasSearch _overseasSearchScratch;

    private readonly record struct FleetOrigin(int Hulls, float Latitude, float Longitude);
    private readonly record struct InvasionPolicy(int MinimumHulls, float Range, int Wanted)
    {
        public static InvasionPolicy From(Defines defines) =>
            new(defines.AiInvasionMinimumHulls, defines.AiInvasionSearchDegrees,
                Math.Max(1, defines.AiOverseasTargetsConsidered));
    }

    private static void CheckOverseasCount(DailyTables tables, int nationCount)
    {
        if (tables.OverseasNationCount == nationCount) return;
        tables.Overseas.Clear();
        tables.OverseasNationCount = nationCount;
    }

    // A previous decision can change fleets after the parallel review. Use the
    // first positive fleet's home port and sum every positive hull as before.
    private static FleetOrigin LiveFleet(Campaign campaign, int nationId)
    {
        int hulls = 0;
        float latitude = 0f, longitude = 0f;
        foreach (var fleet in campaign.Fleets)
        {
            if (fleet.NationId != nationId || fleet.Hulls <= 0) continue;
            if (hulls == 0)
            {
                latitude = fleet.HomeLatitude;
                longitude = fleet.HomeLongitude;
            }
            hulls += fleet.Hulls;
        }
        return new FleetOrigin(hulls, latitude, longitude);
    }

    private static IReadOnlyList<int> Reachable(Campaign campaign, Nation nation)
    {
        var tables = TablesOf(campaign);
        CheckOverseasCount(tables, campaign.ActiveNations.Count);
        var neighbours = NeighboursOf(campaign, nation.MapIndex);
        var fleet = LiveFleet(campaign, nation.Id);
        var overseas = OverseasTargets(campaign, tables, nation, fleet, InvasionPolicy.From(campaign.Defines), null);
        var targets = _reachableTargetsScratch ??= new List<int>();
        FillTargets(targets, neighbours, overseas);
        return targets;
    }

    private static List<int> OverseasTargets(Campaign campaign, DailyTables tables, Nation nation,
        FleetOrigin fleet, InvasionPolicy policy, DueSlot worker)
    {
        if (fleet.Hulls < policy.MinimumHulls) return null;
        if (tables.Overseas.TryGetValue(nation.Id, out var cached) && cached.Hulls == fleet.Hulls)
            return cached.Targets;

        var tree = EnsureNationSpatialTree(tables, campaign.ActiveNations, campaign.ElapsedDays);
        var search = _overseasSearchScratch ??= new OverseasSearch();
        // Workers never change a list another worker might still be reading.
        var targets = search.Nearest(tree, nation.Id, fleet, policy, worker is null ? cached.Targets : null);
        if (worker is null) tables.Overseas[nation.Id] = (fleet.Hulls, targets);
        else worker.NewOverseas = (fleet.Hulls, targets);
        return targets;
    }

    // Land comes first in border-index order. Overseas choices are already
    // unique and capped, so overlaps consume a place without adding a target.
    private static int FillTargets(List<int> targets, IReadOnlyCollection<int> neighbours, List<int> overseas)
    {
        targets.Clear();
        if (neighbours is HashSet<int> land)
            targets.AddRange(land);
        else
            foreach (int mapIndex in neighbours)
                if (!targets.Contains(mapIndex)) targets.Add(mapIndex);

        int landCount = targets.Count;
        if (overseas is null) return landCount;
        foreach (int mapIndex in overseas)
            if (!neighbours.Contains(mapIndex)) targets.Add(mapIndex);
        return landCount;
    }

    // Keep only the nearest K, typically six. The farthest retained target is
    // evicted first, breaking equal distances by the larger map index.
    private sealed class OverseasSearch
    {
        private readonly Dictionary<int, float> _distances = new();
        private readonly PriorityQueue<int, (float Distance, int MapIndex)> _nearest = new(
            Comparer<(float Distance, int MapIndex)>.Create(static (left, right) => right.CompareTo(left)));

        public List<int> Nearest(RBush<NationSpatialEntry> tree, int self, FleetOrigin fleet, InvasionPolicy policy,
            List<int> reuse)
        {
            _distances.Clear();
            _nearest.Clear();
            CollectOverseasCandidatesRBush(tree, self, fleet.Latitude, fleet.Longitude, policy.Range, null, _distances);
            foreach (var (index, distance) in _distances)
            {
                if (_nearest.Count < policy.Wanted) _nearest.Enqueue(index, (distance, index));
                else _nearest.EnqueueDequeue(index, (distance, index));
            }
            var targets = reuse ?? new List<int>(_nearest.Count);
            targets.Clear();
            while (_nearest.TryDequeue(out int target, out _)) targets.Add(target);
            targets.Reverse();
            return targets;
        }
    }
}
