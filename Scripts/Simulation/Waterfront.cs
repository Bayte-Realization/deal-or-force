using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>How much water a place has, for the things that need some.</summary>
public enum WaterAccess
{
    /// <summary>Dry. Nothing floats out of here.</summary>
    None,

    /// <summary>A lake, navigable river or enclosed sea. Local shipping without an ocean outlet.</summary>
    Inland,

    /// <summary>The open ocean and connected seas.</summary>
    Sea
}

/// <summary>Permanent access for a building or a sea colony. The built-in Earth
/// maps distinguish connected ocean from enclosed water. Smaller maps and modded worlds
/// without that convention retain the original four-neighbour rule.</summary>
public static class Waterfront
{
    // A clone can share cells but carry other rivers. Only the identity token and
    // immutable answers may outlive the weak map key on the fast path.
    private readonly record struct Rules(bool Earth, int Revision, float Ice, int Width);
    private sealed record ProvinceCacheEntry(object Identity, Rules Settings, WaterAccess[] Access);
    private sealed class Cache { public ProvinceCacheEntry Current; }
    private static volatile ProvinceCacheEntry _lastProvinceCache;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProvinceTopology, Cache> Known = new();

    /// <summary>
    /// Whether this building is useless away from water. Declared by the building, in
    /// `common/buildings`, so a mod's fishing harbour needs a coast and a mod's river
    /// terminal is a river terminal without either of them touching this file.
    /// </summary>
    public static bool NeedsWater(BuildingKind building) => BuildingCatalog.Get(building).NeedsWater;

    /// <summary>What a province can reach by water.</summary>
    public static WaterAccess OfProvince(ProvinceTopology map, int province)
    {
        if (map is null || province <= 0) return WaterAccess.None;
        var byProvince = ProvinceAccess(map);
        return province < byProvince.Length ? byProvince[province] : WaterAccess.None;
    }

    /// <summary>
    /// What a region can reach by water: the best any of its provinces can. One province
    /// on the coast makes the region coastal, which is how a port works - Bavaria is not
    /// a seaport because Germany has Hamburg, but Hamburg's own region is.
    /// </summary>
    public static WaterAccess OfRegion(Campaign campaign, int stateMapIndex)
    {
        var map = campaign?.ProvinceMap;
        if (map is null || stateMapIndex <= 0) return WaterAccess.None;
        var byProvince = ProvinceAccess(map, campaign);

        var count = campaign.States?.Count ?? 0;
        var ownership = campaign.OwnershipRevision;
        var cache = campaign.Caches.WaterfrontRegions;
        lock (cache.Gate)
        {
            bool changed = count != cache.StateCount || cache.MapRevision != ownership;
            if (changed || !ReferenceEquals(cache.Access, byProvince))
            {
                cache.Access = byProvince;
                cache.StateCount = count;
                cache.MapRevision = ownership;
                IndexRegions(map, byProvince, cache.ByRegion);
            }
            return cache.ByRegion.GetValueOrDefault(stateMapIndex);
        }
    }

    private static void IndexRegions(ProvinceTopology map, WaterAccess[] provinces, Dictionary<int, WaterAccess> regions)
    {
        regions.Clear();
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            var region = map.ProvinceToState[province];
            if (region == 0) continue;
            var here = provinces[province];
            if (here == WaterAccess.None) regions.TryAdd(region, WaterAccess.None);
            else if (!regions.TryGetValue(region, out var best) || here > best) regions[region] = here;
        }
    }

    public static WaterAccess OfRegion(Campaign campaign, ScenarioState state) =>
        state is null ? WaterAccess.None : OfRegion(campaign, state.MapIndex);

    /// <summary>
    /// What an inland yard or wharf is worth against a sea one.
    ///
    /// The compromise, and the reason this is a number rather than a refusal: Duisburg is
    /// the largest inland port on earth, Paraguay runs a merchant fleet a thousand miles
    /// from the sea, and the yards on the Great Lakes built warships for two world wars.
    /// A country with a river should be able to build on it. What it should not get is the
    /// same reach as a country with a deep-water coast, because a barge terminal is not
    /// Rotterdam - so it builds, at the same price, and delivers a fraction.
    /// </summary>
    public static float Yield(Campaign campaign, WaterAccess access) => access switch
    {
        WaterAccess.Sea => 1f,
        WaterAccess.Inland => campaign?.Defines?.InlandWaterworksYield ?? 0.45f,
        _ => 0f
    };

    public static float Yield(Campaign campaign, int stateMapIndex, BuildingKind building) =>
        NeedsWater(building) ? Yield(campaign, OfRegion(campaign, stateMapIndex)) : 1f;

    /// <summary>
    /// Why this cannot be built here, or an empty string when it can.
    ///
    /// Spoken rather than silent: the command below refuses quietly, which is right for an
    /// AI giving the order and wrong for a button, and "the port button does nothing" was
    /// the whole of the complaint that produced this file.
    /// </summary>
    public static string Refusal(Campaign campaign, int stateMapIndex, BuildingKind building)
    {
        if (!NeedsWater(building)) return "";
        if (OfRegion(campaign, stateMapIndex) != WaterAccess.None) return "";
        var name = Loc.Get(BuildingCatalog.Get(building).Name);
        return Loc.Format("{0}: this region has no coast, no lake and no navigable river.", name);
    }

    private static Rules ForMap(ProvinceTopology map, Campaign campaign)
    {
        if (map.Width != WorldMapSource.Width || map.Height != WorldMapSource.Height) return default;
        if ((campaign?.MapId ?? MapCatalog.ActiveMapId) is not
                (MapCatalog.StandardId or MapCatalog.CompactId or MapCatalog.TacticalId)) return default;
        return new Rules(true, SeaPassageCatalog.Revision, campaign?.Defines?.SeaLaneIceLatitude ?? 80f,
            Math.Clamp(campaign?.Defines?.SeaLanePassageWidth ?? 2, 0, 8));
    }

    private static WaterAccess[] ProvinceAccess(ProvinceTopology map, Campaign campaign = null)
    {
        var settings = ForMap(map, campaign);
        var hit = _lastProvinceCache;
        if (hit != null && Matches(hit, map, settings)) return hit.Access;
        var cache = Known.GetValue(map, static _ => new Cache());
        lock (cache)
        {
            if (cache.Current is not { } entry || entry.Settings != settings)
            {
                var access = ClassifyProvinces(map, settings);
                cache.Current = entry = new ProvinceCacheEntry(map.CacheIdentity, settings, access);
            }
            _lastProvinceCache = entry;
            return entry.Access;
        }
    }

    private static bool Matches(ProvinceCacheEntry entry, ProvinceTopology map, Rules settings) =>
        ReferenceEquals(entry.Identity, map.CacheIdentity) && entry.Settings == settings;

    private static WaterAccess[] ClassifyProvinces(ProvinceTopology map, Rules settings)
    {
        if (!settings.Earth) return LegacyClassification(map);
        var id = MapCatalog.MapIdForProvinceCount(null, map.ProvinceCount);
        if (!MapCatalog.TryGet(id, out var pack) || pack is not { IsBuiltIn: true, IsMod: false })
            return LegacyClassification(map);
        if (pack.CompiledProvinceCount != map.ProvinceCount) return LegacyClassification(map);
        var coasts = new WaterfrontBasins(map, settings.Width).Classify(settings.Ice);
        return WithInland(map, coasts);
    }

    internal static WaterAccess[] LegacyClassification(ProvinceTopology map)
    {
        var access = new WaterAccess[map.ProvinceCount + 1];
        var cells = map.CellToProvince;
        var width = map.Width;
        var height = map.Height;

        // A diagonal touch is a corner. Walk rows to avoid dividing every pixel
        // by the raster width. Only horizontal neighbours wrap at the date line.
        var water = map.WaterByProvince;
        for (var y = 0; y < height; y++)
        {
            int row = y * width;
            for (int cell = row; cell < row + width; cell++)
            {
                int province = cells[cell];
                if (!UnclassifiedLand(province, access, water)) continue;
                if (FacesWater(map, cell, row, y)) access[province] = WaterAccess.Sea;
            }
        }
        return WithInland(map, access);
    }

    private static bool UnclassifiedLand(int p, WaterAccess[] access, bool[] water) =>
        p > 0 && p < access.Length && access[p] != WaterAccess.Sea && !water[p];

    private static bool FacesWater(ProvinceTopology map, int cell, int row, int y)
    {
        int end = row + map.Width;
        var cells = map.CellToProvince;
        if (cells[cell + 1 == end ? row : cell + 1] == 0) return true;
        if (cells[cell == row ? end - 1 : cell - 1] == 0) return true;
        if (y > 0 && cells[cell - map.Width] == 0) return true;
        return y + 1 < map.Height && cells[cell + map.Width] == 0;
    }

    private static WaterAccess[] WithInland(ProvinceTopology map, WaterAccess[] access)
    {
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (access[province] == WaterAccess.Sea) continue;
            if (map.HasLakeAccess(province) || map.HasRiver(province))
                access[province] = WaterAccess.Inland;
        }

        return access;
    }
}

/// <summary>Connected water on the built-in Earth raster. Keep horizontal runs and their
/// unions only while scanning. This is the permanent geography: no routing graph, ship
/// orders, current controller or embargo is needed to price a building.</summary>
internal sealed class WaterfrontBasins
{
    private struct Run
    {
        public int Y, From, End, Root, Area;
    }

    private readonly ProvinceTopology _map;
    private readonly List<(int X, byte Kind)>[] _cuts;
    private readonly Dictionary<int, byte> _passages = new();
    private readonly ushort[][] _rows = new ushort[3][];
    private readonly int[] _rowIndex = { -1, -1, -1 };
    private readonly List<Run> _runs;

    internal WaterfrontBasins(ProvinceTopology map, int passageWidth)
    {
        _map = map;
        _runs = new List<Run>(map.Height * 16);
        _cuts = new List<(int, byte)>[map.Height];
        // The shipping raster treats an open canal over a closed one as water.
        // Leave the actual province map untouched, including on an editor clone.
        SeaLanes.DrawPassages(map.Width, map.Height, passageWidth, (x, y, kind) =>
        {
            int pixel = y * map.Width + x;
            if (kind > 0) _passages[pixel] = kind;
            else _passages.TryAdd(pixel, 0);
        });
        foreach (var (pixel, kind) in _passages)
        {
            int y = pixel / map.Width, x = pixel % map.Width;
            (_cuts[y] ??= new()).Add((x, kind));
        }
    }

    // A row and its two neighbours are all either pass reads at once.
    private ReadOnlySpan<ushort> Row(int y)
    {
        var original = _map.CellToProvince.AsSpan(y * _map.Width, _map.Width);
        if (_cuts[y] is not { } changes) return original;
        int slot = y % _rows.Length;
        var line = _rows[slot] ??= new ushort[_map.Width];
        if (_rowIndex[slot] == y) return line;
        original.CopyTo(line);
        foreach (var (x, kind) in changes)
        {
            if (kind > 0) line[x] = 0;
            else if (line[x] == 0) line[x] = ushort.MaxValue;
        }
        _rowIndex[slot] = y;
        return line;
    }

    private int Root(int at)
    {
        var runs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_runs);
        while (runs[at].Root != at)
        {
            runs[at].Root = runs[runs[at].Root].Root;
            at = runs[at].Root;
        }
        return at;
    }

    private void Join(int a, int b)
    {
        a = Root(a);
        b = Root(b);
        if (a == b) return;
        var runs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_runs);
        if (runs[a].Area < runs[b].Area) (a, b) = (b, a);
        runs[b].Root = a;
        runs[a].Area += runs[b].Area;
    }

    private void ConnectRows(float ice)
    {
        var (top, bottom) = SeaLanes.IceEdges(_map.Height, ice);
        int prior = 0;
        for (int y = top; y < bottom; y++)
        {
            int first = _runs.Count;
            AppendRow(y, prior, first);
            if (CrossesDateLine(first)) Join(first, _runs.Count - 1);
            prior = first;
        }
    }

    private bool CrossesDateLine(int first) =>
        _runs.Count > first + 1 && _runs[first].From == 0 && _runs[^1].End == _map.Width;

    private void AppendRow(int y, int prior, int first)
    {
        var row = Row(y);
        for (int cursor = 0; cursor < row.Length;)
        {
            int offset = row[cursor..].IndexOf((ushort)0);
            if (offset < 0) break;
            int start = cursor + offset;
            int width = row[start..].IndexOfAnyExcept((ushort)0);
            cursor = width < 0 ? row.Length : start + width;
            int id = _runs.Count;
            _runs.Add(new Run { Y = y, From = start, End = cursor, Root = id, Area = cursor - start });
            prior = JoinAbove(prior, first, id);
        }
    }

    // Only overlapping runs cross a row. A diagonal contact has no navigable width.
    private int JoinAbove(int prior, int first, int id)
    {
        var run = _runs[id];
        while (prior < first && _runs[prior].End <= run.From) prior++;
        for (int i = prior; i < first && _runs[i].From < run.End; i++) Join(i, id);
        return prior;
    }

    // Large enclosed seas (such as the Caspian) support internal shipping.
    // Small enclosed gaps grant nothing by themselves. Actual lakes and rivers
    // are added independently from the authored hydrology of each map.
    private WaterAccess[] Bodies(int ocean, bool[] wet)
    {
        var kind = new WaterAccess[_runs.Count];
        var small = new Dictionary<int, HashSet<int>>();
        int tileWidth = _map.Width / SeaLanes.Columns, tileHeight = _map.Height / SeaLanes.Rows;
        int limit = tileWidth * tileHeight * (SeaLanes.OpenSeaPieces - 1);
        for (int i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            int row = run.Y / tileHeight;
            int first = run.From / tileWidth, last = (run.End - 1) / tileWidth;
            // FindHarbours considers land in a shipping square only if it contains water.
            Array.Fill(wet, true, row * SeaLanes.Columns + first, last + 1 - first);
            int root = Root(i);
            int area = _runs[root].Area;
            if (area < SeaLanes.OpenSeaPieces) continue;
            // A piece cannot cover more than one shipping square. Only count actual
            // pieces where the area alone does not guarantee a navigable basin.
            if (area > limit) kind[root] = AccessFor(root, ocean);
            else AddPiece(small, root, run, area);
        }
        foreach (var (root, sea) in small)
            if (Navigable(sea, tileWidth, tileHeight)) kind[root] = AccessFor(root, ocean);
        return kind;
    }

    private static WaterAccess AccessFor(int root, int ocean) =>
        root == ocean ? WaterAccess.Sea : WaterAccess.Inland;

    private void AddPiece(Dictionary<int, HashSet<int>> small, int root, Run run, int area)
    {
        if (!small.TryGetValue(root, out var sea)) small[root] = sea = new HashSet<int>(area);
        for (int x = run.From; x < run.End; x++) sea.Add(run.Y * _map.Width + x);
    }

    // Same pieces as BuildManagedGraph: a four-connected patch of one water class
    // inside one square. The three Earth rasters divide evenly into these squares.
    private bool Navigable(HashSet<int> sea, int w, int h)
    {
        var stack = new Stack<int>();
        int pieces = 0;
        while (sea.Count != 0)
        {
            if (++pieces >= SeaLanes.OpenSeaPieces) return true;
            RemovePiece(sea, stack, w, h);
        }
        return false;
    }

    private void RemovePiece(HashSet<int> sea, Stack<int> stack, int w, int h)
    {
        int stride = _map.Width;
        var cursor = sea.GetEnumerator();
        cursor.MoveNext();
        int start = cursor.Current;
        byte water = _passages.GetValueOrDefault(start, (byte)1);
        void Add(int pixel)
        {
            if (_passages.GetValueOrDefault(pixel, (byte)1) == water && sea.Remove(pixel))
                stack.Push(pixel);
        }
        Add(start);
        while (stack.TryPop(out int pixel))
        {
            int x = pixel % stride % w, y = pixel / stride % h;
            if (x != 0) Add(pixel - 1);
            if (x + 1 < w) Add(pixel + 1);
            if (y != 0) Add(pixel - stride);
            if (y + 1 < h) Add(pixel + stride);
        }
    }

    private int LargestBasin()
    {
        int ocean = -1;
        for (int i = 0; i < _runs.Count; i++)
        {
            if (_runs[i].Root != i) continue;
            if (ocean < 0 || _runs[i].Area > _runs[ocean].Area) ocean = i;
        }
        return ocean;
    }

    internal WaterAccess[] Classify(float ice)
    {
        ConnectRows(ice);
        var wet = new bool[SeaLanes.Rows * SeaLanes.Columns];
        var bodies = Bodies(LargestBasin(), wet);
        var shores = new Shores(_map, wet);
        for (int i = 0; i < _runs.Count; i++)
        {
            var kind = bodies[Root(i)];
            if (kind != WaterAccess.None) TraceBanks(_runs[i], kind, shores);
        }
        return shores.Access;
    }

    private void TraceBanks(Run run, WaterAccess kind, in Shores shores)
    {
        var row = Row(run.Y);
        int left = run.From == 0 ? row.Length - 1 : run.From - 1;
        int right = run.End == row.Length ? 0 : run.End;
        shores.Mark(row[left], left, new(run.Y, 0, kind));
        shores.Mark(row[right], right, new(run.Y, 1, kind));
        if (run.Y > 0) shores.Across(Row(run.Y - 1)[run.From..run.End], run.From, new(run.Y - 1, 3, kind));
        if (run.Y + 1 < _map.Height)
            shores.Across(Row(run.Y + 1)[run.From..run.End], run.From, new(run.Y + 1, 2, kind));
    }

    private readonly record struct Bank(int Y, int Side, WaterAccess Kind);

    private readonly struct Shores
    {
        private readonly ProvinceTopology _map;
        private readonly bool[] _wet, _water;
        private readonly (long Distance, int Cell, int Pixel, int Side)[] _best;
        internal readonly WaterAccess[] Access;

        internal Shores(ProvinceTopology map, bool[] wet)
        {
            _map = map;
            _wet = wet;
            Access = new WaterAccess[map.ProvinceCount + 1];
            _water = map.WaterByProvince;
            _best = new (long, int, int, int)[Access.Length];
        }

        internal void Mark(int p, int x, Bank bank)
        {
            if (p <= 0 || p >= Access.Length) return;
            if (_water[p]) return;
            int y = bank.Y;
            int cell = y * SeaLanes.Rows / _map.Height * SeaLanes.Columns + x * SeaLanes.Columns / _map.Width;
            if (!_wet[cell]) return;
            // Keep FindHarbours' nearest coast and break ties in cell, pixel,
            // then side order (east, west, north, south).
            int centre = _map.ProvinceCenterCell[p];
            long distance = SeaLanes.HarbourDistance(_map.Width, x, y, centre % _map.Width, centre / _map.Width);
            var candidate = (distance, cell, y * _map.Width + x, bank.Side);
            if (Access[p] != WaterAccess.None && candidate.CompareTo(_best[p]) >= 0) return;
            _best[p] = candidate;
            Access[p] = bank.Kind;
        }

        internal void Across(ReadOnlySpan<ushort> land, int x, Bank bank)
        {
            // Skip long stretches of open water in the adjacent row.
            while (!land.IsEmpty)
            {
                int at = land.IndexOfAnyExcept((ushort)0);
                if (at < 0) break;
                Mark(land[at], x + at, bank);
                x += at + 1;
                land = land[(at + 1)..];
            }
        }
    }
}
