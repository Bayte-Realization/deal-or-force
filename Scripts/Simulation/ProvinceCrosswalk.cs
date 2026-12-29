#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Which province of one map format lies where a province of another lies. The three built-in maps
/// (and a mod's map) are cut from one region layer on the same 5,760 x 2,880 raster, so two of them
/// can be laid one over the other cell by cell: every target province gets the source province that
/// covers most of it, and every source province the target province that covers most of it.
///
/// A scenario painted province by province on one map is carried to another through this (see
/// <see cref="ScenarioMapConversion"/>), and the country editor writes a country's provinces for
/// every map with it. Until 2 December a scenario saved as a world file opened only on the map it
/// was made on: on the other two it failed as "requires a complete political layer for the current map".
///
/// Building one reads the other map's provinces.png (a few seconds on a phone, about 85 MB for a
/// moment); the answer is a few hundred kilobytes and is kept in the cache folder, so each pair is
/// read once per device.
/// </summary>
public sealed class ProvinceCrosswalk
{
    private const string Magic = "DOFXWALK1";

    public string FromMapId { get; }
    public string ToMapId { get; }
    public int FromCount => TargetOf.Length - 1;
    public int ToCount => SourceOf.Length - 1;

    /// <summary>For each province of the target map, the source province covering most of it; 0 for none.</summary>
    public ushort[] SourceOf { get; }

    /// <summary>For each province of the source map, the target province covering most of it; 0 for none.</summary>
    public ushort[] TargetOf { get; }

    public bool IsIdentity { get; }

    private ProvinceCrosswalk(string from, string to, ushort[] sourceOf, ushort[] targetOf, bool identity)
    {
        FromMapId = from;
        ToMapId = to;
        SourceOf = sourceOf;
        TargetOf = targetOf;
        IsIdentity = identity;
    }

    /// <summary>The target province where source province <paramref name="sourceProvince"/> mostly lies, or 0.</summary>
    public int ToTarget(int sourceProvince) =>
        sourceProvince > 0 && sourceProvince < TargetOf.Length ? TargetOf[sourceProvince] : 0;

    /// <summary>The source province that covers most of target province <paramref name="targetProvince"/>, or 0.</summary>
    public int FromSource(int targetProvince) =>
        targetProvince > 0 && targetProvince < SourceOf.Length ? SourceOf[targetProvince] : 0;

    /// <summary>A map laid over itself.</summary>
    public static ProvinceCrosswalk Identity(string mapId, int provinceCount)
    {
        var same = new ushort[provinceCount + 1];
        for (var p = 1; p <= provinceCount; p++) same[p] = (ushort)p;
        return new ProvinceCrosswalk(mapId, mapId, same, (ushort[])same.Clone(), identity: true);
    }

    /// <summary>
    /// Lay two province grids of the same size one over the other. A province is a run of one id along
    /// most rows, so a run is counted once rather than cell by cell. Ties go to the lower id, so the
    /// answer does not depend on anything but the two grids. A province of either map no cell of the other
    /// reaches (a lake cut one way on one map and another way on the other) takes a province of its own
    /// region when the regions are known, and stays 0 otherwise.
    /// </summary>
    public static ProvinceCrosswalk Build(
        string fromMapId, ReadOnlySpan<ushort> fromCells, int fromCount,
        string toMapId, ReadOnlySpan<ushort> toCells, int toCount,
        ushort[]? fromStates = null, ushort[]? toStates = null)
    {
        if (fromCells.Length != toCells.Length)
            throw new InvalidDataException("Two maps can be laid over each other only when their rasters are the same size.");
        if (fromCount <= 0 || toCount <= 0 || fromCount > ushort.MaxValue || toCount > ushort.MaxValue)
            throw new InvalidDataException("A map needs between 1 and 65,535 provinces.");

        var overlap = new Dictionary<uint, int>(Math.Max(1024, (fromCount + toCount) * 2));
        var runKey = 0u;
        var runLength = 0;
        for (var cell = 0; cell < fromCells.Length; cell++)
        {
            int a = fromCells[cell], b = toCells[cell];
            if (a == 0 || b == 0 || a > fromCount || b > toCount)
            {
                if (runLength > 0) { Add(overlap, runKey, runLength); runLength = 0; }
                continue;
            }
            var key = ((uint)a << 16) | (uint)b;
            if (runLength > 0 && key == runKey) { runLength++; continue; }
            if (runLength > 0) Add(overlap, runKey, runLength);
            runKey = key;
            runLength = 1;
        }
        if (runLength > 0) Add(overlap, runKey, runLength);

        var sourceOf = new ushort[toCount + 1];
        var targetOf = new ushort[fromCount + 1];
        var bestForTarget = new int[toCount + 1];
        var bestForSource = new int[fromCount + 1];
        foreach (var (key, count) in overlap)
        {
            var a = (int)(key >> 16);
            var b = (int)(key & 0xFFFF);
            if (count > bestForTarget[b] || (count == bestForTarget[b] && a < sourceOf[b]))
            {
                bestForTarget[b] = count;
                sourceOf[b] = (ushort)a;
            }
            if (count > bestForSource[a] || (count == bestForSource[a] && b < targetOf[a]))
            {
                bestForSource[a] = count;
                targetOf[a] = (ushort)b;
            }
        }
        FillByRegion(sourceOf, toStates, fromStates, fromCount);
        FillByRegion(targetOf, fromStates, toStates, toCount);
        return new ProvinceCrosswalk(fromMapId, toMapId, sourceOf, targetOf, identity: false);
    }

    private static void Add(Dictionary<uint, int> overlap, uint key, int length)
    {
        overlap.TryGetValue(key, out var count);
        overlap[key] = count + length;
    }

    // A province left without a partner takes the lowest-numbered province of the same region on the other map.
    private static void FillByRegion(ushort[] partner, ushort[]? ownStates, ushort[]? otherStates, int otherCount)
    {
        if (ownStates is null || otherStates is null) return;
        Dictionary<ushort, ushort>? firstByState = null;
        for (var p = 1; p < partner.Length; p++)
        {
            if (partner[p] != 0 || p >= ownStates.Length || ownStates[p] == 0) continue;
            if (firstByState is null)
            {
                firstByState = new Dictionary<ushort, ushort>();
                for (var q = 1; q <= otherCount && q < otherStates.Length; q++)
                    if (otherStates[q] != 0) firstByState.TryAdd(otherStates[q], (ushort)q);
            }
            if (firstByState.TryGetValue(ownStates[p], out var found)) partner[p] = found;
        }
    }

    /// <summary>Where crosswalks are kept when no folder is named; null for the game's cache folder. Tests point it elsewhere.</summary>
    public static string? CacheDirectory { get; set; }

    /// <summary>
    /// The crosswalk between two maps of the catalogue, from the cache when it is there. A grid already
    /// in memory (the running map's topology) may be handed in to spare reading that map's picture.
    /// </summary>
    public static ProvinceCrosswalk Between(string fromMapId, string toMapId, MapProvinceGrid? known = null, string? cacheDirectory = null)
        => Resolve(fromMapId, toMapId, known, cacheDirectory, true, true, out _);

    private static string? PreparedTable(string fromMapId, string toMapId)
    {
        if (fromMapId != MapCatalog.StandardId || !MapCatalog.IsShippedWorld(toMapId)) return null;
        return GameDataLoader.FindDataFile("common", "map_crosswalks", $"{fromMapId}-{toMapId}.json");
    }

    internal static ProvinceCrosswalk Resolve(string fromMapId, string toMapId, MapProvinceGrid? known,
        string? cacheDirectory, bool allowPrepared, bool useCache, out bool usedPrepared)
    {
        usedPrepared = false;
        if (string.Equals(fromMapId, toMapId, StringComparison.Ordinal))
        {
            var count = known is not null && known.MapId == fromMapId ? known.ProvinceCount : MapProvinceGrid.Load(fromMapId).ProvinceCount;
            return Identity(fromMapId, count);
        }
        var fromFiles = MapProvinceGrid.FilesOf(fromMapId);
        var toFiles = MapProvinceGrid.FilesOf(toMapId);
        var stamp = Stamp(fromFiles, toFiles);
        // A caller-supplied grid might be an edited map. Only the exact four
        // catalogue inputs can use a prepared correspondence.
        if (allowPrepared && known is null && PreparedTable(fromMapId, toMapId) is { } path)
        {
            var input = InputDigest(fromFiles, toFiles);
            if (TryPrepared(path, fromMapId, toMapId, input, out var prepared))
            {
                usedPrepared = true;
                DiagnosticLogs.Write("system", $"CROSSWALK_PREPARED {fromMapId}({prepared.FromCount})->{toMapId}({prepared.ToCount})");
                return prepared;
            }
            // A changed file can retain its original size and timestamp. Never
            // accept a metadata-only cache after a content mismatch.
            stamp = BinaryPrimitives.ReadUInt64LittleEndian(input);
        }
        cacheDirectory = useCache ? cacheDirectory ?? CacheDirectory ?? MapBootCache.DefaultWritableCacheDirectory() : null;
        var cachePath = cacheDirectory is null ? null : Path.Combine(cacheDirectory, "crosswalks", $"{Safe(fromMapId)}-{Safe(toMapId)}.bin");
        if (cachePath is not null && TryRead(cachePath, fromMapId, toMapId, stamp, out var cached)) return cached;

        var from = known is not null && known.MapId == fromMapId ? known : MapProvinceGrid.Load(fromMapId);
        var to = known is not null && known.MapId == toMapId ? known : MapProvinceGrid.Load(toMapId);
        var walk = Build(fromMapId, from.Cells, from.ProvinceCount, toMapId, to.Cells, to.ProvinceCount, from.StateOf, to.StateOf);
        if (cachePath is not null) TryWrite(cachePath, walk, stamp);
        DiagnosticLogs.Write("system", $"CROSSWALK_BUILT {fromMapId}({walk.FromCount})->{toMapId}({walk.ToCount})");
        return walk;
    }

    // Two SHA-256 digests per map, in source then target order. Git checkouts
    // and exported assets may use LF or CRLF for the same province rows.
    internal static byte[] InputDigest((string Provinces, string Definition) source,
        (string Provinces, string Definition) target)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (png, csv) in new[] { source, target })
        {
            using var stream = File.OpenRead(png);
            hash.AppendData(SHA256.HashData(stream));
            var rows = File.ReadAllBytes(csv);
            int count = 0;
            for (int i = 0; i < rows.Length; i++)
                if (rows[i] != '\r' || i + 1 == rows.Length || rows[i + 1] != '\n')
                    rows[count++] = rows[i];
            hash.AppendData(SHA256.HashData(rows.AsSpan(0, count)));
        }
        return hash.GetHashAndReset();
    }

    internal static bool TryPrepared(string path, string from, string to, byte[] input, out ProvinceCrosswalk walk)
    {
        walk = null!;
        try
        {
            if (new FileInfo(path).Length > 512 * 1024) return false;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            if (root.GetProperty("format").GetString() != Magic ||
                root.GetProperty("from").GetString() != from || root.GetProperty("to").GetString() != to ||
                root.GetProperty("inputs_sha256").GetString() != Convert.ToHexString(input)) return false;
            var bytes = root.GetProperty("tables").GetBytesFromBase64();
            if (root.GetProperty("tables_sha256").GetString() != Convert.ToHexString(SHA256.HashData(bytes))) return false;
            using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
            var sourceOf = ReadArray(reader);
            var targetOf = ReadArray(reader);
            if (reader.BaseStream.Position != bytes.Length || sourceOf.Length < 2 || targetOf.Length < 2 ||
                sourceOf[0] != 0 || targetOf[0] != 0 || Array.Exists(sourceOf, p => p >= targetOf.Length) ||
                Array.Exists(targetOf, p => p >= sourceOf.Length)) return false;
            walk = new ProvinceCrosswalk(from, to, sourceOf, targetOf, identity: false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
            KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Safe(string id)
    {
        var chars = id.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (!char.IsAsciiLetterOrDigit(chars[i]) && chars[i] is not '_' and not '-') chars[i] = '_';
        return new string(chars);
    }

    // What the two maps' pictures and tables are: their sizes and times. A changed map builds anew.
    private static ulong Stamp((string Provinces, string Definition) from, (string Provinces, string Definition) to)
    {
        var hash = 14695981039346656037UL;
        foreach (var path in new[] { from.Provinces, from.Definition, to.Provinces, to.Definition })
        {
            var info = new FileInfo(path);
            foreach (var value in new[] { info.Length, info.LastWriteTimeUtc.Ticks })
                for (var shift = 0; shift < 64; shift += 8) { hash ^= (byte)(value >> shift); hash *= 1099511628211UL; }
        }
        return hash;
    }

    private static bool TryRead(string path, string from, string to, ulong stamp, out ProvinceCrosswalk walk)
    {
        walk = null!;
        try
        {
            if (!File.Exists(path)) return false;
            using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (reader.ReadString() != Magic || reader.ReadString() != from || reader.ReadString() != to || reader.ReadUInt64() != stamp)
                return false;
            var sourceOf = ReadArray(reader);
            var targetOf = ReadArray(reader);
            if (sourceOf.Length < 2 || targetOf.Length < 2) return false;
            walk = new ProvinceCrosswalk(from, to, sourceOf, targetOf, identity: false);
            return true;
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static ushort[] ReadArray(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length < 0 || length > ushort.MaxValue + 1) throw new IOException("A crosswalk array is out of range.");
        var bytes = reader.ReadBytes(length * 2);
        if (bytes.Length != length * 2) throw new EndOfStreamException();
        var values = new ushort[length];
        for (var i = 0; i < length; i++) values[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2));
        return values;
    }

    internal void WriteTables(BinaryWriter writer)
    {
        foreach (var array in new[] { SourceOf, TargetOf })
        {
            writer.Write(array.Length);
            var bytes = new byte[array.Length * 2];
            for (var i = 0; i < array.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), array[i]);
            writer.Write(bytes);
        }
    }

    internal static string PreparedFormat => Magic;

    private static void TryWrite(string path, ProvinceCrosswalk walk, ulong stamp)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            using (var writer = new BinaryWriter(File.Create(temp), Encoding.UTF8))
            {
                writer.Write(Magic);
                writer.Write(walk.FromMapId);
                writer.Write(walk.ToMapId);
                writer.Write(stamp);
                walk.WriteTables(writer);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DiagnosticLogs.Write("system", $"CROSSWALK_CACHE_SKIPPED {path}: {e.Message}");
        }
    }
}

/// <summary>
/// One map's provinces cell by cell, read from its provinces.png and definition.csv without the engine and
/// without touching the running map: which map the game shows stays as it is.
/// </summary>
public sealed class MapProvinceGrid
{
    public string MapId { get; }
    public ushort[] Cells { get; }
    public int Width { get; }
    public int Height { get; }
    public int ProvinceCount { get; }
    /// <summary>The region of each province, from definition.csv's state_id.</summary>
    public ushort[] StateOf { get; }

    public MapProvinceGrid(string mapId, ushort[] cells, int width, int height, int provinceCount, ushort[] stateOf)
    {
        MapId = mapId;
        Cells = cells;
        Width = width;
        Height = height;
        ProvinceCount = provinceCount;
        StateOf = stateOf;
    }

    /// <summary>The running map's grid as its topology already holds it.</summary>
    public static MapProvinceGrid FromTopology(string mapId, ProvinceTopology topology) =>
        new(mapId, topology.CellToProvince, topology.Width, topology.Height, topology.ProvinceCount, topology.ProvinceToState);

    /// <summary>The picture and the table of a map of the catalogue.</summary>
    public static (string Provinces, string Definition) FilesOf(string mapId)
    {
        if (!MapCatalog.TryGet(mapId, out var entry) || !entry.IsPlayable)
            throw new InvalidDataException(Loc.Format("The map '{0}' is not installed.", mapId));
        string? provinces, definition;
        if (string.Equals(mapId, MapCatalog.ActiveMapId, StringComparison.Ordinal))
        {
            provinces = MapCatalog.ResolveMapFile(MapRasterCatalog.ProvinceFile);
            definition = MapCatalog.ResolveMapFile(MapRasterCatalog.DefinitionFile);
        }
        else if (entry.HasCustomProvinces)
        {
            provinces = entry.ProvincesPath;
            definition = entry.DefinitionPath;
        }
        else
        {
            provinces = GameDataLoader.FindDataFile("map_data", MapRasterCatalog.ProvinceFile);
            definition = GameDataLoader.FindDataFile("map_data", MapRasterCatalog.DefinitionFile);
        }
        if (string.IsNullOrWhiteSpace(provinces) || !File.Exists(provinces) ||
            string.IsNullOrWhiteSpace(definition) || !File.Exists(definition))
            throw new InvalidDataException(Loc.Format("The map '{0}' has no provinces picture or table here.", mapId));
        return (provinces, definition);
    }

    public static MapProvinceGrid Load(string mapId)
    {
        var (provincesPath, definitionPath) = FilesOf(mapId);
        var colorToProvince = new Dictionary<int, ushort>(40000);
        var states = new List<ushort>(40000) { 0 };
        var maxProvince = 0;
        using (var reader = new StreamReader(definitionPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            _ = reader.ReadLine();
            string? raw;
            while ((raw = reader.ReadLine()) is not null)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(';');
                if (parts.Length < 4 || !int.TryParse(parts[0], out var id) || id <= 0 || id > ushort.MaxValue ||
                    !byte.TryParse(parts[1], out var r) || !byte.TryParse(parts[2], out var g) || !byte.TryParse(parts[3], out var b))
                    throw new InvalidDataException($"Invalid province definition in {Path.GetFileName(definitionPath)}: {raw}");
                colorToProvince[(r << 16) | (g << 8) | b] = (ushort)id;
                while (states.Count <= id) states.Add(0);
                states[id] = parts.Length > 4 && ushort.TryParse(parts[4], out var state) ? state : (ushort)0;
                maxProvince = Math.Max(maxProvince, id);
            }
        }
        var raster = DataMapPng.LoadRgb(provincesPath);
        var cells = new ushort[raster.Width * raster.Height];
        var pixels = raster.Pixels;
        var lastColor = -1;
        ushort lastProvince = 0;
        for (var cell = 0; cell < cells.Length; cell++)
        {
            var read = cell * 3;
            var color = (pixels[read] << 16) | (pixels[read + 1] << 8) | pixels[read + 2];
            if (color == 0) continue;
            if (color != lastColor)
            {
                lastColor = color;
                lastProvince = colorToProvince.TryGetValue(color, out var found) ? found : (ushort)0;
            }
            cells[cell] = lastProvince;
        }
        return new MapProvinceGrid(mapId, cells, raster.Width, raster.Height, maxProvince, states.ToArray());
    }
}
