using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace DealOrForce.Simulation;

public sealed record RgbDataMap(int Width, int Height, byte[] Pixels);

/// <summary>
/// Small engine-independent PNG reader/writer for authoritative map data. It deliberately
/// supports only non-interlaced 8-bit grayscale/RGB/RGBA files: map authors get ordinary
/// lossless PNGs, while accidental indexed palettes or lossy formats fail with a useful error.
/// </summary>
public static class DataMapPng
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public static RgbDataMap LoadRgb(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 262144, FileOptions.SequentialScan);
        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual(Signature)) throw new InvalidDataException($"{Path.GetFileName(path)} is not a PNG file.");

        var width = 0;
        var height = 0;
        var colorType = -1;
        var initialCap = stream.Length > 0 && stream.Length < int.MaxValue ? (int)stream.Length : 65536;
        using var compressed = new MemoryStream(initialCap);
        var chunkHeader = new byte[8];
        var chunkCrc = new byte[4];
        var chunkBuf = new byte[65536];
        while (stream.Position < stream.Length)
        {
            stream.ReadExactly(chunkHeader);
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkHeader.AsSpan(0, 4)));
            var isIhdr = chunkHeader[4] == (byte)'I' && chunkHeader[5] == (byte)'H' && chunkHeader[6] == (byte)'D' && chunkHeader[7] == (byte)'R';
            var isIdat = chunkHeader[4] == (byte)'I' && chunkHeader[5] == (byte)'D' && chunkHeader[6] == (byte)'A' && chunkHeader[7] == (byte)'T';
            var isIend = chunkHeader[4] == (byte)'I' && chunkHeader[5] == (byte)'E' && chunkHeader[6] == (byte)'N' && chunkHeader[7] == (byte)'D';
            if (isIhdr || isIdat)
            {
                if (chunkBuf.Length < length) chunkBuf = new byte[length];
                stream.ReadExactly(chunkBuf.AsSpan(0, length));
                stream.ReadExactly(chunkCrc);
                if (isIhdr)
                {
                    if (length != 13) throw new InvalidDataException("Invalid PNG header.");
                    width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkBuf.AsSpan(0, 4)));
                    height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkBuf.AsSpan(4, 4)));
                    if (chunkBuf[8] != 8 || chunkBuf[10] != 0 || chunkBuf[11] != 0 || chunkBuf[12] != 0)
                        throw new InvalidDataException("Data maps must use non-interlaced 8-bit PNG pixels.");
                    colorType = chunkBuf[9];
                    if (colorType is not (0 or 2 or 6))
                        throw new InvalidDataException("Data maps must be grayscale, RGB or RGBA PNG; indexed palettes are not accepted.");
                }
                else
                {
                    compressed.Write(chunkBuf, 0, length);
                }
            }
            else
            {
                if (stream.CanSeek) stream.Seek(length + 4L, SeekOrigin.Current);
                else
                {
                    if (chunkBuf.Length < length) chunkBuf = new byte[length];
                    stream.ReadExactly(chunkBuf.AsSpan(0, length));
                    stream.ReadExactly(chunkCrc);
                }
                if (isIend) break;
            }
        }
        if (width <= 0 || height <= 0 || colorType < 0) throw new InvalidDataException("PNG has no valid IHDR chunk.");

        var channels = colorType == 0 ? 1 : colorType == 2 ? 3 : 4;
        var stride = checked(width * channels);
        var rgb = new byte[checked(width * height * 3)];
        var previous = new byte[stride];
        var row = new byte[stride];
        var encoded = new byte[stride];
        var vecWidth = System.Numerics.Vector<byte>.Count;
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress, true);
        using var buffered = new BufferedStream(zlib, 131072);
        for (var y = 0; y < height; y++)
        {
            var filter = buffered.ReadByte();
            if (filter < 0) throw new EndOfStreamException("PNG pixel stream ended before the final row.");
            buffered.ReadExactly(encoded);
            switch (filter)
            {
                case 0:
                    encoded.AsSpan().CopyTo(row);
                    break;
                case 1:
                    for (var x = 0; x < channels; x++) row[x] = encoded[x];
                    for (var x = channels; x < stride; x++)
                        row[x] = unchecked((byte)(encoded[x] + row[x - channels]));
                    break;
                case 2:
                {
                    var x = 0;
                    if (System.Numerics.Vector.IsHardwareAccelerated)
                    {
                        var limit = stride - vecWidth;
                        for (; x <= limit; x += vecWidth)
                        {
                            var v = new System.Numerics.Vector<byte>(encoded, x) + new System.Numerics.Vector<byte>(previous, x);
                            v.CopyTo(row, x);
                        }
                    }
                    for (; x < stride; x++)
                        row[x] = unchecked((byte)(encoded[x] + previous[x]));
                    break;
                }
                case 3:
                    for (var x = 0; x < channels; x++)
                        row[x] = unchecked((byte)(encoded[x] + (previous[x] >> 1)));
                    for (var x = channels; x < stride; x++)
                        row[x] = unchecked((byte)(encoded[x] + ((row[x - channels] + previous[x]) >> 1)));
                    break;
                case 4:
                    for (var x = 0; x < channels; x++)
                        row[x] = unchecked((byte)(encoded[x] + previous[x]));
                    for (var x = channels; x < stride; x++)
                        row[x] = unchecked((byte)(encoded[x] + Paeth(row[x - channels], previous[x], previous[x - channels])));
                    break;
                default:
                    throw new InvalidDataException($"Unsupported PNG filter {filter}.");
            }
            var rowDst = y * width * 3;
            if (channels == 3)
            {
                Buffer.BlockCopy(row, 0, rgb, rowDst, stride);
            }
            else if (channels == 1)
            {
                for (var x = 0; x < width; x++)
                {
                    var v = row[x];
                    var write = rowDst + x * 3;
                    rgb[write] = v;
                    rgb[write + 1] = v;
                    rgb[write + 2] = v;
                }
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var src = x * 4;
                    var write = rowDst + x * 3;
                    rgb[write] = row[src];
                    rgb[write + 1] = row[src + 1];
                    rgb[write + 2] = row[src + 2];
                }
            }
            (previous, row) = (row, previous);
        }
        return new RgbDataMap(width, height, rgb);
    }

    /// <summary>
    /// Writes a picture. Map data is packed as small as it goes, once; a film packs hundreds of
    /// frames and asks for speed instead.
    /// </summary>
    public static void SaveRgb(string path, int width, int height, ReadOnlySpan<byte> rgb,
        CompressionLevel level = CompressionLevel.SmallestSize)
    {
        if (width <= 0 || height <= 0 || rgb.Length != width * height * 3)
            throw new ArgumentException("RGB data does not match the declared dimensions.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        stream.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        WriteChunk(stream, "IHDR", ihdr);
        using var payload = new MemoryStream();
        using (var zlib = new ZLibStream(payload, level, true))
        {
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgb.Slice(y * width * 3, width * 3));
            }
        }
        WriteChunk(stream, "IDAT", payload.ToArray());
        WriteChunk(stream, "IEND", ReadOnlySpan<byte>.Empty);
    }

    private static int Paeth(int left, int up, int upperLeft)
    {
        var value = left + up - upperLeft;
        var leftDistance = Math.Abs(value - left);
        var upDistance = Math.Abs(value - up);
        var diagonalDistance = Math.Abs(value - upperLeft);
        return leftDistance <= upDistance && leftDistance <= diagonalDistance ? left : upDistance <= diagonalDistance ? up : upperLeft;
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crcInput = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(crcInput, 0);
        data.CopyTo(crcInput.AsSpan(typeBytes.Length));
        BinaryPrimitives.WriteUInt32BigEndian(length, Crc32(crcInput));
        stream.Write(length);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }
}

/// <summary>Authoritative Paradox-familiar raster contract and layered mod paths.</summary>
public static class MapRasterCatalog
{
    public const string DescriptorFile = "default.map";
    public const string ProvinceFile = "provinces.png";
    public const string DefinitionFile = "definition.csv";
    public const string RiverFile = "rivers.png";
    public const string LakeFile = "lakes.png";
    public const string StampFile = "compiled.json";

    public static string ProvincePath { get; private set; }
    public static string DefinitionPath { get; private set; }
    public static string RiverPath { get; private set; }
    public static string LakePath { get; private set; }
    public static string StampPath { get; private set; }
    public static string SourceControlPath { get; private set; }
    public static string SourceStatesPath { get; private set; }
    public static string SourceDisputesPath { get; private set; }
    private static string _sourceRevision = "";
    private static bool _resettingSources;

    private sealed record PrefetchedProvinceMap(
        string ProvincePath,
        string DefinitionPath,
        RgbDataMap Raster,
        Dictionary<int, int> ColorToProvince);

    private static readonly object PrefetchLock = new();
    private static readonly RasterCache<PrefetchedProvinceMap> Prefetched = new();

    private static void ClearPrefetch()
    {
        lock (PrefetchLock) Prefetched.Value = null;
    }

    public static void ReleasePrefetch() => ClearPrefetch();

    private static bool TryTakePrefetch(string provincePath, string definitionPath,
        out RgbDataMap raster, out Dictionary<int, int> definitions)
    {
        lock (PrefetchLock)
        {
            var cached = Prefetched.Value;
            Prefetched.Value = null;
            if (cached is not null &&
                string.Equals(cached.ProvincePath, provincePath, StringComparison.Ordinal) &&
                string.Equals(cached.DefinitionPath, definitionPath, StringComparison.Ordinal))
            {
                raster = cached.Raster;
                definitions = cached.ColorToProvince;
                return true;
            }
        }
        raster = null;
        definitions = null;
        return false;
    }

    static MapRasterCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        ClearPrefetch();
        _resettingSources = true;
        try
        {
        WorldMapTables.ResetCatalog();
        ProvincePath = null;
        DefinitionPath = null;
        RiverPath = null;
        LakePath = null;
        StampPath = null;
        SourceControlPath = SourceStatesPath = SourceDisputesPath = null;
        if (!string.Equals(MapCatalog.ActiveMapId, MapCatalog.StandardId, StringComparison.Ordinal) &&
            MapCatalog.ActiveEntry is { } pack && !string.IsNullOrWhiteSpace(pack.Directory))
        {
            var baseDescriptor = GameDataLoader.FindDataFile("map_data", DescriptorFile);
            if (baseDescriptor is not null) ApplyDirectory(Path.GetDirectoryName(baseDescriptor)!, null);
            ApplyDirectory(pack.Directory, null);
            ProvincePath = MapCatalog.ResolveMapFile(ProvinceFile);
            DefinitionPath = MapCatalog.ResolveMapFile(DefinitionFile);
            RiverPath = MapCatalog.ResolveMapFile(RiverFile);
            LakePath = MapCatalog.ResolveMapFile(LakeFile);
            StampPath = MapCatalog.ResolveMapFile(StampFile);
            SourceControlPath = MapCatalog.ResolveMapFile("source_control.png");
            SourceStatesPath = MapCatalog.ResolveMapFile("source_states.png");
            SourceDisputesPath = MapCatalog.ResolveMapFile("source_disputes.png");
        }
        else
        {
            var descriptor = MapCatalog.ResolveMapFile(DescriptorFile);
            if (descriptor is not null) ApplyDirectory(Path.GetDirectoryName(descriptor)!, null);
            else
            {
                ProvincePath = MapCatalog.ResolveMapFile(ProvinceFile);
                DefinitionPath = MapCatalog.ResolveMapFile(DefinitionFile);
                RiverPath = MapCatalog.ResolveMapFile(RiverFile);
                LakePath = MapCatalog.ResolveMapFile(LakeFile);
                StampPath = MapCatalog.ResolveMapFile(StampFile);
                SourceControlPath = MapCatalog.ResolveMapFile("source_control.png");
                SourceStatesPath = MapCatalog.ResolveMapFile("source_states.png");
                SourceDisputesPath = MapCatalog.ResolveMapFile("source_disputes.png");
            }
        }
        }
        finally
        {
            _resettingSources = false;
            RefreshSourceRevision();
        }
    }

    private static void RefreshSourceRevision()
    {
        if (_resettingSources) return;
        string Revision(string path)
        {
            if (path is null || !File.Exists(path)) return "missing:" + path;
            var file = new FileInfo(path);
            return $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        }
        var revision = string.Join(";", Revision(SourceControlPath), Revision(SourceStatesPath), Revision(SourceDisputesPath));
        // Catalog refreshes must not discard the campaign's repaired region grid when
        // its source files are unchanged. Changed files/paths still invalidate it.
        if (revision == _sourceRevision) return;
        _sourceRevision = revision;
        WorldMapSource.ReleaseDecodedGrids();
    }

    public static void ApplyDirectory(string directory, List<string> errors)
    {
        if (!Directory.Exists(directory)) return;
        var descriptor = ReadDescriptor(Path.Combine(directory, DescriptorFile), errors);
        string FileFor(string key, string fallback)
        {
            var name = descriptor.TryGetValue(key, out var configured) ? configured : fallback;
            if (Path.IsPathRooted(name) || name.Split('/', '\\').Contains(".."))
            {
                errors?.Add($"Unsafe map-data path for '{key}': {name}");
                return Path.Combine(directory, fallback);
            }
            return Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar));
        }
        var province = FileFor("provinces", ProvinceFile);
        var definition = FileFor("definition", DefinitionFile);
        if (descriptor.ContainsKey("provinces") && !File.Exists(province))
            errors?.Add($"default.map references missing province image: {Path.GetFileName(province)}");
        if (descriptor.ContainsKey("definition") && !File.Exists(definition))
            errors?.Add($"default.map references missing province definition: {Path.GetFileName(definition)}");
        if (File.Exists(province) != File.Exists(definition))
            errors?.Add("map_data/provinces.png and definition.csv must be overridden together.");
        else if (File.Exists(province))
        {
            ClearPrefetch();
            ProvincePath = province;
            DefinitionPath = definition;
        }
        var rivers = FileFor("rivers", RiverFile);
        var lakes = FileFor("lakes", LakeFile);
        if (descriptor.ContainsKey("rivers") && !File.Exists(rivers))
            errors?.Add($"default.map references missing river image: {Path.GetFileName(rivers)}");
        if (descriptor.ContainsKey("lakes") && !File.Exists(lakes))
            errors?.Add($"default.map references missing lake image: {Path.GetFileName(lakes)}");
        if (File.Exists(rivers)) RiverPath = rivers;
        if (File.Exists(lakes)) LakePath = lakes;
        var stamp = Path.Combine(directory, StampFile);
        if (File.Exists(stamp)) StampPath = stamp;
        SourceControlPath = SourceFileFor("source_control", "source_control.png", SourceControlPath);
        SourceStatesPath = SourceFileFor("source_states", "source_states.png", SourceStatesPath);
        SourceDisputesPath = SourceFileFor("source_disputes", "source_disputes.png", SourceDisputesPath);
        WorldMapTables.ApplyDirectory(directory, errors);
        RefreshSourceRevision();

        string SourceFileFor(string key, string fallback, string previous)
        {
            var path = FileFor(key, fallback);
            if (!File.Exists(path))
            {
                if (descriptor.ContainsKey(key))
                {
                    var message = $"default.map references missing source image: {Path.GetFileName(path)}";
                    if (errors is null) throw new InvalidDataException(message);
                    errors.Add(message);
                }
                return previous;
            }
            try
            {
                // Validate before committing a mod override. An invalid mod must not
                // replace a working base layer or leak old decoded ids into a new map.
                if (errors is not null) SourceMapGrid.Load(path, WorldMapSource.Width, WorldMapSource.Height);
                return path;
            }
            catch (Exception exception) when (errors is not null)
            {
                errors.Add($"source map: {exception.Message}");
                return previous;
            }
        }
    }

    /// <summary>
    /// One number standing for the whole region layer, so a map can say what it was cut from.
    ///
    /// Provinces are grown inside regions and never cross one, which makes the province
    /// raster an output of the region layer rather than something that stands on its own. If
    /// the two are ever built by different code the province layer refuses the map, and the
    /// refusal reads as "the map is corrupt" when what actually happened is that one half of
    /// it is older than the other - a game that was not rebuilt after the region code
    /// changed, or a map that was not recompiled after the data did. The fingerprint is
    /// written beside the raster so the refusal can say which half.
    /// </summary>
    public static ulong RegionFingerprint(ushort[] states)
    {
        var hash = 14695981039346656037UL;
        if (BitConverter.IsLittleEndian)
        {
            var bytes = MemoryMarshal.AsBytes(states.AsSpan());
            for (var i = 0; i < bytes.Length; i++)
                hash = (hash ^ bytes[i]) * 1099511628211UL;
            return hash;
        }
        for (var i = 0; i < states.Length; i++)
        {
            var index = states[i];
            hash = (hash ^ (byte)index) * 1099511628211UL;
            hash = (hash ^ (byte)(index >> 8)) * 1099511628211UL;
        }
        return hash;
    }

    /// <summary>The region layer the province raster on disk was cut from, if it says.</summary>
    private static ulong? StampedFingerprint()
    {
        if (string.IsNullOrWhiteSpace(StampPath) || !File.Exists(StampPath)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(StampPath));
            if (document.RootElement.TryGetProperty("regions", out var value) &&
                value.TryGetUInt64(out var fingerprint)) return fingerprint;
        }
        catch { /* A map pack that says nothing is treated as one that was never stamped. */ }
        return null;
    }

    /// <summary>
    /// On non-Windows-x64 platforms (Android ARM64, Linux, macOS ARM64), C <c>libm</c>
    /// transcendentals and FMA rounding in polar/organic region growth can shift a handful of
    /// boundary cells by 1 ULP, causing <see cref="RegionFingerprint"/> to diverge from the
    /// authored <c>compiled.json</c> stamp and rejecting <c>provinces.png</c>.
    ///
    /// When that happens, reconstruct the exact authored <paramref name="states"/> and
    /// <paramref name="control"/> cells from <c>provinces.png</c> + <c>definition.csv</c>,
    /// verify the reconstructed region fingerprint matches <c>compiled.json</c> bit-for-bit,
    /// commit the reconciled arrays, and hand off the already-decoded raster/definitions to
    /// <see cref="TryBuildProvinceTopology"/> via a 1-shot cache so <c>provinces.png</c> is
    /// never decoded twice.
    ///
    /// Windows x64 returns immediately (0 ms, strict stamp check unchanged).
    /// </summary>
    public static bool ReconcileCrossArchitectureRegions(ushort[] states, ushort[] control, int width, int height)
    {
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            return false;
        return ReconcileFromProvinceRaster(states, control, width, height);
    }

    internal static bool ReconcileFromProvinceRaster(ushort[] states, ushort[] control, int width, int height)
    {
        if (states is null || control is null || width <= 0 || height <= 0)
            return false;
        var cellCount = width * height;
        if (states.Length != cellCount || control.Length != cellCount)
            return false;
        var provincePath = ProvincePath;
        var definitionPath = DefinitionPath;
        if (string.IsNullOrWhiteSpace(provincePath) || string.IsNullOrWhiteSpace(definitionPath))
            return false;
        var stamped = StampedFingerprint();
        if (stamped is null || RegionFingerprint(states) == stamped.Value)
            return false;

        try
        {
            var definitionsTask = Task.Run(() => LoadFullDefinitions(definitionPath));
            var raster = DataMapPng.LoadRgb(provincePath);
            var fullDefs = definitionsTask.GetAwaiter().GetResult();
            if (raster.Width != width || raster.Height != height || fullDefs is null)
                return false;

            var authoredStates = new ushort[cellCount];
            var authoredControl = new ushort[cellCount];
            var pixels = raster.Pixels;
            var colorToProvince = fullDefs.ColorToProvince;
            var stateByProv = fullDefs.StateByProvince;
            var nationByProv = fullDefs.NationByProvince;
            for (var cell = 0; cell < cellCount; cell++)
            {
                var off = cell * 3;
                var color = (pixels[off] << 16) | (pixels[off + 1] << 8) | pixels[off + 2];
                if (color == 0) continue;
                if (colorToProvince.TryGetValue(color, out var provId))
                {
                    authoredStates[cell] = stateByProv[provId];
                    authoredControl[cell] = nationByProv[provId];
                }
            }

            if (RegionFingerprint(authoredStates) != stamped.Value)
                return false;

            Array.Copy(authoredStates, states, cellCount);
            for (var cell = 0; cell < cellCount; cell++)
                if (authoredStates[cell] != 0)
                    control[cell] = authoredControl[cell];

            lock (PrefetchLock)
                Prefetched.Value = new PrefetchedProvinceMap(provincePath, definitionPath, raster, colorToProvince);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryBuildProvinceTopology(ushort[] states, ushort[] control, int width, int height,
        out ProvinceTopology topology, out string message)
    {
        topology = null;
        if (string.IsNullOrWhiteSpace(ProvincePath) || string.IsNullOrWhiteSpace(DefinitionPath))
        {
            message = "no province raster pair found";
            return false;
        }
        var stamped = StampedFingerprint();
        if (stamped is not null && stamped != RegionFingerprint(states))
        {
            TerritorialTopology.EnsureBaseRepairsOnMismatch(control, states, width, height);
        }
        if (stamped is not null && stamped != RegionFingerprint(states))
        {
            message = $"{Path.GetFileName(ProvincePath)} was cut from a different region layer " +
                "than this build draws. Nothing is corrupt - one half of the map is simply older " +
                "than the other. If the data changed, recompile the map with Tools/MapDataCompiler; " +
                "if the code that draws regions changed, rebuild the game first and then recompile";
            return false;
        }
        try
        {
            // Read terrain, province definitions, and the province raster in parallel: none
            // of the three depend on each other until FromColorRaster/AttachTerrain merge them.
            // If ReconcileCrossArchitectureRegions already decoded provinces.png + definition.csv,
            // consume the 1-shot prefetch instead of decoding them twice.
            var groundTask = Task.Run(TerrainCatalog.LoadTerrainMap);
            RgbDataMap raster;
            Dictionary<int, int> definitions;
            if (!TryTakePrefetch(ProvincePath, DefinitionPath, out raster, out definitions))
            {
                var definitionsTask = Task.Run(() => LoadDefinitions(DefinitionPath));
                raster = DataMapPng.LoadRgb(ProvincePath);
                definitions = definitionsTask.GetAwaiter().GetResult();
            }
            topology = ProvinceTopology.FromColorRaster(states, control, width, height, raster, definitions);
            topology.AttachTerrain(groundTask.GetAwaiter().GetResult());
            // The straits an army can walk over (map_data/crossings) are part of what is next to
            // what, so they are on the graph before anybody is handed it: the game, the bench
            // and every test stand read the map through here and get the same edges.
            LandCrossings.Attach(topology);
            TerritorialTopology.ApplyProvinceSliverHealing(topology);
            message =$"{Path.GetFileName(ProvincePath)} + {Path.GetFileName(DefinitionPath)}";
            return true;
        }
        catch (Exception exception)
        {
            message = exception.Message;
            return false;
        }
    }

    public static bool TryLoadHydrology(int width, int height, out HydrologyRaster raster, out string message)
    {
        raster = null;
        if (string.IsNullOrWhiteSpace(RiverPath) || string.IsNullOrWhiteSpace(LakePath))
        {
            message = "rivers.png or lakes.png is missing";
            return false;
        }
        try
        {
            var lakesTask = Task.Run(() => DataMapPng.LoadRgb(LakePath));
            var rivers = DataMapPng.LoadRgb(RiverPath);
            var lakes = lakesTask.GetAwaiter().GetResult();
            RequireDimensions(rivers, width, height, RiverFile);
            RequireDimensions(lakes, width, height, LakeFile);
            var cellCount = width * height;
            var pixels = new byte[cellCount * 2];
            var riverPixels = rivers.Pixels;
            var lakePixels = lakes.Pixels;
            for (var cell = 0; cell < cellCount; cell++)
            {
                var off = cell * 3;
                var riverColor = (riverPixels[off] << 16) | (riverPixels[off + 1] << 8) | riverPixels[off + 2];
                pixels[cell * 2 + 1] = riverColor switch
                {
                    0x000000 => 0,
                    0x1E5AA8 => 96,
                    0x1E8CD2 => 160,
                    0x2DD4FF => 225,
                    _ => throw new InvalidDataException($"Unknown river colour #{riverColor:X6} at pixel {cell}; use the documented palette.")
                };
                var lakeColor = (lakePixels[off] << 16) | (lakePixels[off + 1] << 8) | lakePixels[off + 2];
                pixels[cell * 2] = lakeColor switch
                {
                    0x000000 => 0,
                    0x3366FF => 255,
                    _ => throw new InvalidDataException($"Unknown lake colour #{lakeColor:X6} at pixel {cell}; use #3366FF or black.")
                };
            }
            raster = new HydrologyRaster(width, height, pixels, 0, 0, "raster data maps", AuthoredRivers: true);
            message = $"{Path.GetFileName(RiverPath)} + {Path.GetFileName(LakePath)}";
            return true;
        }
        catch (Exception exception)
        {
            message = exception.Message;
            return false;
        }
    }

    /// <summary>Re-evaluate the shipped province colours against a revised region layer.
    /// FromColorRaster rejects a split province, a missing definition or a change of coastline.</summary>
    public static void ExportReboundPack(string directory, ushort[] states, ushort[] control, int width, int height)
    {
        var byColour = LoadDefinitions(DefinitionPath);
        var topology = ProvinceTopology.FromColorRaster(states, control, width, height,
            DataMapPng.LoadRgb(ProvincePath), byColour);
        // Some shipped colours were assigned manually after a recut. Preserve
        // their exact RGB values as well as their IDs when only regions change.
        var colours = new int[topology.ProvinceCount + 1];
        foreach (var (colour, id) in byColour)
        {
            if (id >= colours.Length || colours[id] != 0)
                throw new InvalidDataException($"Invalid or duplicate province {id}.");
            colours[id] = colour;
        }
        ExportProvinceFiles(directory, topology, states, colours);
    }

    public static void ExportPack(string directory, ProvinceTopology topology, ushort[] states = null) =>
        ExportProvinceFiles(directory, topology, states);

    public static void Export(string directory, ProvinceTopology topology, HydrologyRaster hydrology,
        ushort[] states = null)
    {
        ExportProvinceFiles(directory, topology, states);

        var rivers = new byte[topology.Width * topology.Height * 3];
        var lakes = new byte[rivers.Length];
        for (var cell = 0; cell < topology.Width * topology.Height; cell++)
        {
            var lake = hydrology.Pixels[cell * 2];
            var river = hydrology.Pixels[cell * 2 + 1];
            if (lake > 0) WriteColor(lakes, cell * 3, 0x3366FF);
            if (river > 0) WriteColor(rivers, cell * 3, river <= 110 ? 0x1E5AA8 : river <= 190 ? 0x1E8CD2 : 0x2DD4FF);
        }
        DataMapPng.SaveRgb(Path.Combine(directory, RiverFile), topology.Width, topology.Height, rivers);
        DataMapPng.SaveRgb(Path.Combine(directory, LakeFile), topology.Width, topology.Height, lakes);
    }

    private static void ExportProvinceFiles(string directory, ProvinceTopology topology, ushort[] states, int[] colours = null)
    {
        Directory.CreateDirectory(directory);
        if (states is not null)
        {
            var regionFingerprint = RegionFingerprint(states);
            var note = "Written by Tools/MapDataCompiler. Not hand-edited - it records which " +
                "region layer provinces.png was cut from, so a mismatch can say so instead of " +
                "looking like a corrupt map.";
            var stamp = new StringBuilder();
            stamp.AppendLine("{");
            stamp.AppendLine($"  \"//\": \"{note}\",");
            stamp.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  \"regions\": {regionFingerprint},"));
            stamp.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  \"provinces\": {topology.ProvinceCount}"));
            stamp.AppendLine("}");
            File.WriteAllText(Path.Combine(directory, StampFile), stamp.ToString(), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(directory, MapCatalog.RegionFingerprintFile),
                regionFingerprint.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
        }

        var provinces = new byte[topology.Width * topology.Height * 3];
        for (var cell = 0; cell < topology.CellToProvince.Length; cell++)
        {
            var id = topology.CellToProvince[cell];
            if (id <= 0) continue;
            var color = colours is null ? ColorForProvince(id) : colours[id];
            provinces[cell * 3] = (byte)(color >> 16);
            provinces[cell * 3 + 1] = (byte)(color >> 8);
            provinces[cell * 3 + 2] = (byte)color;
        }
        DataMapPng.SaveRgb(Path.Combine(directory, ProvinceFile), topology.Width, topology.Height, provinces);
        using var writer = new StreamWriter(Path.Combine(directory, DefinitionFile), false, new UTF8Encoding(false));
        writer.WriteLine("province_id;r;g;b;state_id;nation_id");
        for (var id = 1; id <= topology.ProvinceCount; id++)
        {
            var color = colours is null ? ColorForProvince(id) : colours[id];
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{id};{(color >> 16) & 255};{(color >> 8) & 255};{color & 255};{topology.ProvinceToState[id]};{topology.ProvinceToNation[id]}"));
        }
    }

    internal static Dictionary<int, int> LoadDefinitions(string path)
    {
        var result = new Dictionary<int, int>(40000);
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);
        _ = reader.ReadLine(); // header
        string raw;
        while ((raw = reader.ReadLine()) is not null)
        {
            var span = raw.AsSpan().TrimStart();
            if (span.IsEmpty || span[0] == '#') continue;
            if (!TryNextIntColumn(ref span, out var id) ||
                !TryNextByteColumn(ref span, out var r) ||
                !TryNextByteColumn(ref span, out var g) ||
                !TryNextByteColumn(ref span, out var b) ||
                id <= 0 || id > ushort.MaxValue)
                throw new InvalidDataException($"Invalid province definition: {raw}");
            var color = (r << 16) | (g << 8) | b;
            if (color == 0 || !result.TryAdd(color, id)) throw new InvalidDataException($"Duplicate or black province colour in definition.csv: {raw}");
        }
        if (result.Count == 0) throw new InvalidDataException("definition.csv contains no provinces.");
        return result;
    }

    private sealed record FullProvinceDefinitions(
        Dictionary<int, int> ColorToProvince,
        ushort[] StateByProvince,
        ushort[] NationByProvince);

    private static FullProvinceDefinitions LoadFullDefinitions(string path)
    {
        var colorToProvince = new Dictionary<int, int>(40000);
        var stateByProv = new ushort[ushort.MaxValue + 1];
        var nationByProv = new ushort[ushort.MaxValue + 1];
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);
        _ = reader.ReadLine(); // header
        string raw;
        while ((raw = reader.ReadLine()) is not null)
        {
            var span = raw.AsSpan().TrimStart();
            if (span.IsEmpty || span[0] == '#') continue;
            if (!TryNextIntColumn(ref span, out var id) ||
                !TryNextByteColumn(ref span, out var r) ||
                !TryNextByteColumn(ref span, out var g) ||
                !TryNextByteColumn(ref span, out var b) ||
                !TryNextUshortColumn(ref span, out var stateId) ||
                !TryNextUshortColumn(ref span, out var nationId) ||
                id <= 0 || id > ushort.MaxValue)
                return null;
            var color = (r << 16) | (g << 8) | b;
            if (color == 0 || !colorToProvince.TryAdd(color, id)) return null;
            stateByProv[id] = stateId;
            nationByProv[id] = nationId;
        }
        return colorToProvince.Count > 0 ? new FullProvinceDefinitions(colorToProvince, stateByProv, nationByProv) : null;
    }

    private static bool TryNextUshortColumn(ref ReadOnlySpan<char> span, out ushort value)
    {
        var sep = span.IndexOf(';');
        ReadOnlySpan<char> col;
        if (sep < 0) { col = span; span = ReadOnlySpan<char>.Empty; }
        else { col = span.Slice(0, sep); span = span.Slice(sep + 1); }
        return ushort.TryParse(col, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryNextIntColumn(ref ReadOnlySpan<char> span, out int value)
    {
        var sep = span.IndexOf(';');
        ReadOnlySpan<char> col;
        if (sep < 0) { col = span; span = ReadOnlySpan<char>.Empty; }
        else { col = span.Slice(0, sep); span = span.Slice(sep + 1); }
        return int.TryParse(col, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryNextByteColumn(ref ReadOnlySpan<char> span, out byte value)
    {
        var sep = span.IndexOf(';');
        ReadOnlySpan<char> col;
        if (sep < 0) { col = span; span = ReadOnlySpan<char>.Empty; }
        else { col = span.Slice(0, sep); span = span.Slice(sep + 1); }
        return byte.TryParse(col, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static Dictionary<string, string> ReadDescriptor(string path, List<string> errors)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Split('#', 2)[0].Trim();
                if (line.Length == 0) continue;
                var equals = line.IndexOf('=');
                if (equals <= 0) throw new InvalidDataException($"Invalid default.map line: {raw}");
                var key = line[..equals].Trim();
                var value = line[(equals + 1)..].Trim().Trim('"');
                if (key is not ("provinces" or "definition" or "rivers" or "lakes" or "wrap_x"))
                    throw new InvalidDataException($"Unknown default.map key '{key}'.");
                result[key] = value;
            }
            if (result.TryGetValue("wrap_x", out var wrap) && !wrap.Equals("yes", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Only wrap_x = yes is supported by the global map.");
        }
        catch (Exception exception) { errors?.Add($"default.map: {exception.Message}"); }
        return result;
    }

    private static int ColorForProvince(int id) => (int)((uint)id * 0x9E3779B1u & 0xFFFFFFu);
    private static int Packed(byte[] pixels, int index) => (pixels[index] << 16) | (pixels[index + 1] << 8) | pixels[index + 2];
    private static void WriteColor(byte[] pixels, int index, int color)
    {
        pixels[index] = (byte)(color >> 16);
        pixels[index + 1] = (byte)(color >> 8);
        pixels[index + 2] = (byte)color;
    }
    private static void RequireDimensions(RgbDataMap map, int width, int height, string name)
    {
        if (map.Width != width || map.Height != height)
            throw new InvalidDataException($"{name} is {map.Width}x{map.Height}; expected {width}x{height}.");
    }
}
