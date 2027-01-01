// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

// Optional fifteenth column. [version, pack, count, width, height, [side, province, cell, ...], ...]
// Side 0 cedes from actor to target, 1 in reverse. No names, prices or pending terms.
internal sealed partial record DealFootprint
{
    private const int Version = 1;
    private const int MaxAreas = 2 * 100; // DealMaxRegions is capped at 100 on each side.
    private const int MaxMapId = 256;
    private static readonly DealFootprint Unavailable = new(default, Array.Empty<DealArea>());

    internal static void Write(Utf8JsonWriter writer, ChronicleEntry entry)
    {
        if (!DealLocations.HasSnapshot(entry)) return;
        var land = entry.Land;
        writer.WriteStartArray();
        WriteGrid(writer, land.Grid);
        foreach (var area in land.Areas) WriteArea(writer, area);
        writer.WriteEndArray();
    }

    private static void WriteGrid(Utf8JsonWriter writer, DealGrid grid)
    {
        writer.WriteNumberValue(Version);
        writer.WriteStringValue(grid.Id);
        writer.WriteNumberValue(grid.Count);
        writer.WriteNumberValue(grid.Width);
        writer.WriteNumberValue(grid.Height);
    }

    private static void WriteArea(Utf8JsonWriter writer, DealArea area)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(area.FromTarget ? 1 : 0);
        foreach (var (province, cell) in area.Ground)
        {
            writer.WriteNumberValue(province);
            writer.WriteNumberValue(cell);
        }
        writer.WriteEndArray();
    }

    internal static DealFootprint Read(ref Utf8JsonReader reader, bool visible, string kind)
    {
        // Parse on a copy. Unknown or invalid metadata still consumes exactly one
        // column on the main reader, even when a save arrives in many blocks.
        var data = reader;
        SaveRowReader.SkipValue(ref reader);
        if (!visible || !DealLocations.IsDeal(kind)) return null;
        var grid = ReadGrid(ref data);
        if (grid.Count == 0) return Unavailable;
        var areas = ReadAreas(ref data, grid);
        return areas is null ? Unavailable : new(grid, areas);
    }

    private static DealGrid ReadGrid(ref Utf8JsonReader data)
    {
        if (data.TokenType != JsonTokenType.StartArray || NextInt(ref data) != Version) return default;
        var id = ReadMapId(ref data);
        if (id is null) return default;
        var count = NextInt(ref data);
        if (count is <= 0 or > ushort.MaxValue) return default;
        var width = NextInt(ref data);
        var height = NextInt(ref data);
        return HasGridSize(width, height) ? new(id, count, width, height) : default;
    }

    private static bool HasGridSize(int width, int height) =>
        width > 0 && height > 0 && (long)width * height <= int.MaxValue;

    private static string ReadMapId(ref Utf8JsonReader data)
    {
        if (!data.Read() || !HasBoundedName(ref data)) return null;
        try
        {
            var id = data.GetString();
            if (string.IsNullOrWhiteSpace(id)) return null;
            return id.Length <= MaxMapId ? id : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    private static bool HasBoundedName(ref Utf8JsonReader data)
    {
        if (data.TokenType != JsonTokenType.String) return false;
        var bytes = data.HasValueSequence ? data.ValueSequence.Length : data.ValueSpan.Length;
        return bytes <= 6 * MaxMapId;
    }

    private static int NextInt(ref Utf8JsonReader data) => data.Read() ? Number(ref data) : -1;

    private static int Number(ref Utf8JsonReader data) =>
        data.TokenType == JsonTokenType.Number && data.TryGetInt32(out var n) ? n : -1;

    private static DealArea[] ReadAreas(ref Utf8JsonReader data, DealGrid grid)
    {
        // Allocate only for observed, distinct ushort IDs. Never size a collection
        // from a packet's declared count, coordinates or an unrestricted JSON array.
        var seen = new HashSet<int>();
        var areas = new List<DealArea>();
        while (data.Read() && data.TokenType != JsonTokenType.EndArray)
        {
            if (data.TokenType != JsonTokenType.StartArray || areas.Count == MaxAreas) return null;
            var side = NextInt(ref data);
            if (side is not (0 or 1)) return null;
            var ground = ReadGround(ref data, grid, seen);
            if (ground is null) return null;
            areas.Add(new(side == 1, ground));
        }
        return Finished(ref data, areas.Count) ? areas.ToArray() : null;
    }

    private static bool Finished(ref Utf8JsonReader data, int count) =>
        count > 0 && data.TokenType == JsonTokenType.EndArray;

    private static (int, int)[] ReadGround(ref Utf8JsonReader data, DealGrid grid, HashSet<int> seen)
    {
        var ground = new List<(int, int)>();
        while (data.Read() && data.TokenType != JsonTokenType.EndArray)
        {
            if (ReadPoint(ref data, grid, seen) is not { } point) return null;
            ground.Add(point);
        }
        return Finished(ref data, ground.Count) ? ground.ToArray() : null;
    }

    private static (int, int)? ReadPoint(ref Utf8JsonReader data, DealGrid grid, HashSet<int> seen)
    {
        var province = Number(ref data);
        if (province <= 0 || province > grid.Count) return null;
        if (!seen.Add(province)) return null;
        var cell = NextInt(ref data);
        if ((uint)cell >= grid.Width * grid.Height) return null;
        return (province, cell);
    }
}
