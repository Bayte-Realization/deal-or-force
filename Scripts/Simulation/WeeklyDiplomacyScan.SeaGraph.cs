using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // The geometry is immutable for a harbour table and distance threshold.
    // The live controller projection is rebuilt independently of this graph.
    private readonly record struct StaticHarbourEntry(long CellKey, int Province, int Basin, float Lat, float Lon, float WrappedLon);

    private struct StaticSeaCell
    {
        public int Basin;
        public float MinLat;
        public float MaxLat;
        public float MinLon;
        public float MaxLon;
        public int HarbourStart;
        public int HarbourEnd;
        public bool SelfAllConnected;
    }

    // Append each edge once, in exactly the original order. Growing parallel
    // lists and copying their contents on publication allocated tens of MB on
    // the opening map. Each block stays below the large-object threshold.
    private sealed class StaticSeaLinks
    {
        private const int BlockLength = 8192;
        private readonly List<(int A, int B)[]> _blocks = new();
        private (int A, int B)[] _tail = Array.Empty<(int, int)>();
        private int _used;

        internal int BlockCount => _blocks.Count;
        internal ReadOnlySpan<(int A, int B)> Block(int index) =>
            index == _blocks.Count - 1 ? _tail.AsSpan(0, _used) : _blocks[index];

        internal void Add(int a, int b)
        {
            if (_used == _tail.Length)
            {
                _tail = new (int, int)[_blocks.Count == 0 ? 128 : BlockLength];
                _blocks.Add(_tail);
                _used = 0;
            }
            _tail[_used++] = (a, b);
        }

        internal uint[] Pack()
        {
            int count = 0;
            for (int i = 0; i < BlockCount; i++) count += Block(i).Length;
            if (count == 0) return Array.Empty<uint>();
            var packed = new uint[count];
            int at = 0;
            for (int i = 0; i < BlockCount; i++)
                foreach (var (a, b) in Block(i))
                    packed[at++] = ((uint)a << 16) | (uint)b;
            return packed;
        }
    }


    private sealed class StaticSeaGraph
    {
        public int ThresholdBits { get; init; }
        public int HarbourCount => Provinces.Length;
        public int[] Provinces { get; init; }
        public StaticSeaCell[] Cells { get; init; }
        public StaticSeaLinks Interior { get; init; }
        public StaticSeaLinks Boundary { get; init; }
        public NativeOpinionSeaZones.Graph Compact { get; init; }

        internal void Connect(int i, int j)
        {
            if (i == j) Cells[i].SelfAllConnected = true;
            if (Compact is not null) Compact.Connect(i, j);
            else if (i != j) Interior.Add(i, j);
        }
    }

    private sealed class StaticSeaGraphCache
    {
        public readonly object Sync = new();
        public readonly List<StaticSeaGraph> Entries = new(2);
    }

    private static readonly ConditionalWeakTable<SeaLanes.HarbourTable, StaticSeaGraphCache> StaticSeaGraphs = new();

    private static float ComputeSeaZoneThreshold(Campaign campaign) =>
        MathF.Max(1f, MathF.Max(campaign.Defines?.AiInvasionSearchDegrees ?? 15f,
            (campaign.Defines?.WitnessNearKm ?? 1500f) / 111.32f));

    // The attachment may be on the UI thread. Only queue the pure geometry
    // from a sea that already exists. Ownership, diplomacy and country selection
    // are read on the simulation thread as before, at the actual time of use.
    internal static void ScheduleSeaGraph(Campaign campaign)
    {
        var source = SeaLanes.PublishedHarbours(campaign.ProvinceMap);
        if (source is null) return;
        var threshold = ComputeSeaZoneThreshold(campaign);
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { GetStaticSeaGraph(source(), threshold); }
            catch (Exception ex)
            {
                // A failed construction publishes nothing. Normal lookup retries.
                DiagnosticLogs.Write("simulation", "SEA_GRAPH_PREPARE " + ex.Message);
            }
        });
    }

    private static StaticSeaGraph GetStaticSeaGraph(SeaLanes.HarbourTable harbours, float seaThreshold)
    {
        var thresholdBits = BitConverter.SingleToInt32Bits(seaThreshold);
        var cache = StaticSeaGraphs.GetOrCreateValue(harbours);
        lock (cache.Sync)
        {
            for (var i = 0; i < cache.Entries.Count; i++)
            {
                if (cache.Entries[i].ThresholdBits == thresholdBits)
                    return cache.Entries[i];
            }

            var built = BuildStaticSeaGraph(harbours, seaThreshold, thresholdBits);
            cache.Entries.Add(built);
            return built;
        }
    }


    private static StaticSeaGraph BuildStaticSeaGraph(SeaLanes.HarbourTable harbours, float threshold, int thresholdBits)
    {
        var entries = CollectionsMarshal.AsSpan(SortedHarbours(harbours));
        var provinces = new int[entries.Length];
        for (int i = 0; i < entries.Length; i++) provinces[i] = entries[i].Province;
        var cells = entries.Length < 2 ? Array.Empty<StaticSeaCell>() : GroupHarbours(entries);
        var compact = CompactGraph(cells, entries.Length, threshold);
        var boundary = new StaticSeaLinks();
        var graph = new StaticSeaGraph
        {
            ThresholdBits = thresholdBits,
            Provinces = provinces,
            Cells = cells,
            Compact = compact,
            Interior = compact is null ? new StaticSeaLinks() : null,
            Boundary = compact is null ? boundary : null
        };
        ConnectSeaCells(graph, boundary, entries, new SeaRadius(threshold));
        if (compact is not null) compact.Boundary = boundary.Pack();
        return graph;
    }

    private static List<StaticHarbourEntry> SortedHarbours(SeaLanes.HarbourTable harbours)
    {
        const float cellDegrees = 2f;
        const int longitudeBins = 180;
        var entries = new List<StaticHarbourEntry>(harbours.Province.Length);
        for (int i = 0; i < harbours.Province.Length; i++)
        {
            int basin = harbours.Basin[i], province = harbours.Province[i];
            if (basin < 0 || province <= 0) continue;
            float lat = harbours.Latitude[i], lon = harbours.Longitude[i];
            float normalized = WrapHarbourLongitude(lon);
            int latBin = Math.Clamp((int)MathF.Floor((lat + 90f) / cellDegrees), 0, 90);
            int lonBin = Math.Clamp((int)MathF.Floor((normalized + 180f) / cellDegrees), 0, longitudeBins - 1);
            long key = ((long)basin << 32) | (uint)((latBin << 8) | lonBin);
            entries.Add(new StaticHarbourEntry(key, province, basin, lat, lon, normalized));
        }
        entries.Sort(static (a, b) =>
        {
            int order = a.CellKey.CompareTo(b.CellKey);
            return order != 0 ? order : a.Province.CompareTo(b.Province);
        });
        return entries;
    }

    private static float WrapHarbourLongitude(float value)
    {
        while (value > 180f) value -= 360f;
        while (value < -180f) value += 360f;
        return value;
    }

    private static StaticSeaCell[] GroupHarbours(ReadOnlySpan<StaticHarbourEntry> entries)
    {
        var groups = new List<StaticSeaCell>(Math.Max(64, entries.Length / 4));
        int end = 0;
        while (end < entries.Length)
        {
            ref readonly var first = ref entries[end];
            var cell = new StaticSeaCell
            {
                Basin = first.Basin, HarbourStart = end++,
                MinLat = first.Lat, MaxLat = first.Lat,
                MinLon = first.WrappedLon, MaxLon = first.WrappedLon
            };
            while (end < entries.Length && entries[end].CellKey == first.CellKey)
                ExtendSeaCell(ref cell, entries[end++]);
            cell.HarbourEnd = end;
            groups.Add(cell);
        }

        // Scan only cells in the same basin that overlap the latitude band.
        var cells = groups.ToArray();
        Array.Sort(cells, static (a, b) =>
        {
            int order = a.Basin.CompareTo(b.Basin);
            if (order != 0) return order;
            order = a.MinLat.CompareTo(b.MinLat);
            return order != 0 ? order : a.MinLon.CompareTo(b.MinLon);
        });
        return cells;
    }

    private static void ExtendSeaCell(ref StaticSeaCell cell, in StaticHarbourEntry entry)
    {
        if (entry.Lat < cell.MinLat) cell.MinLat = entry.Lat;
        if (entry.Lat > cell.MaxLat) cell.MaxLat = entry.Lat;
        if (entry.WrappedLon < cell.MinLon) cell.MinLon = entry.WrappedLon;
        if (entry.WrappedLon > cell.MaxLon) cell.MaxLon = entry.WrappedLon;
    }

    private static NativeOpinionSeaZones.Graph CompactGraph(StaticSeaCell[] cells, int ports, float threshold)
    {
        if (ports > 65536 || cells.Length is < 1 or > 4096) return null;
        if (cells.Length > 512 && !(threshold >= 15f)) return null;
        var graph = new NativeOpinionSeaZones.Graph(cells.Length);
        for (int i = 0; i < cells.Length; i++)
            graph.Cells[i] = new(cells[i].HarbourStart, cells[i].HarbourEnd);
        return graph;
    }

    private static void ConnectSeaCells(StaticSeaGraph graph, StaticSeaLinks boundary,
        ReadOnlySpan<StaticHarbourEntry> entries, in SeaRadius radius)
    {
        var cells = graph.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            ref readonly var first = ref cells[i];
            for (int j = i; j < cells.Length; j++)
            {
                ref readonly var second = ref cells[j];
                if (second.Basin != first.Basin || second.MinLat - first.MaxLat > radius.High) break;
                var overlap = radius.Compare(first, second);
                if (overlap == SeaOverlap.Complete) graph.Connect(i, j);
                else if (overlap == SeaOverlap.Partial)
                    radius.CheckBoundary(boundary, entries, first, second);
            }
        }
    }

    private enum SeaOverlap { None, Partial, Complete }

    // Keep the conservative margins and single-precision operation order:
    // points close to the limit are decided by NavalOperations.Distance.
    private readonly struct SeaRadius
    {
        private const float DegToRad = MathF.PI / 180f;
        private readonly float _degrees, _low, _lowSquared, _highSquared;
        internal readonly float High;

        internal SeaRadius(float degrees)
        {
            _degrees = degrees;
            _low = MathF.Max(0f, degrees - 1e-3f);
            High = degrees + 1e-3f;
            _lowSquared = _low * _low;
            _highSquared = High * High;
        }

        internal SeaOverlap Compare(in StaticSeaCell a, in StaticSeaCell b)
        {
            float minLat = MathF.Max(0f, MathF.Max(a.MinLat - b.MaxLat, b.MinLat - a.MaxLat));
            if (minLat > High) return SeaOverlap.None;
            float mid = 0.5f * (a.MinLon + a.MaxLon) - 0.5f * (b.MinLon + b.MaxLon);
            float difference = MathF.Abs(WrapHarbourLongitude(mid));
            float span = 0.5f * (a.MaxLon - a.MinLon) + 0.5f * (b.MaxLon - b.MinLon);
            float lower = 0.5f * (a.MinLat + b.MinLat), upper = 0.5f * (a.MaxLat + b.MaxLat);
            float minCos = MathF.Max(0f, MathF.Cos(MathF.Max(MathF.Abs(lower), MathF.Abs(upper)) * DegToRad) - 1e-4f);
            float minLon = MathF.Max(0f, difference - span - 1e-3f) * minCos;
            if (minLon > High || minLat * minLat + minLon * minLon > _highSquared) return SeaOverlap.None;

            float maxLat = MathF.Max(MathF.Abs(a.MaxLat - b.MinLat), MathF.Abs(b.MaxLat - a.MinLat));
            if (maxLat > _low) return SeaOverlap.Partial;
            float maxCos = lower <= 0f && upper >= 0f
                ? 1f
                : MathF.Min(1f, MathF.Cos(MathF.Min(MathF.Abs(lower), MathF.Abs(upper)) * DegToRad) + 1e-4f);
            float maxLon = MathF.Min(180f, difference + span + 1e-3f) * maxCos;
            return maxLon <= _low && maxLat * maxLat + maxLon * maxLon <= _lowSquared
                ? SeaOverlap.Complete : SeaOverlap.Partial;
        }

        internal void CheckBoundary(StaticSeaLinks boundary, ReadOnlySpan<StaticHarbourEntry> ports,
            in StaticSeaCell a, in StaticSeaCell b)
        {
            bool same = a.HarbourStart == b.HarbourStart;
            for (int i = a.HarbourStart; i < a.HarbourEnd; i++)
            {
                ref readonly var left = ref ports[i];
                for (int j = same ? i + 1 : b.HarbourStart; j < b.HarbourEnd; j++)
                {
                    ref readonly var right = ref ports[j];
                    if (NavalOperations.Distance(left.Lat, left.Lon, right.Lat, right.Lon) <= _degrees)
                        boundary.Add(i, j);
                }
            }
        }
    }
}
