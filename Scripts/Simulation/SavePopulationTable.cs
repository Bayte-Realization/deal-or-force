using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DealOrForce.Simulation;

/// <summary>
/// Columnar binary table for the BDF3 container's population section (<see cref="SaveContainer.PopulationSection"/>).
/// Modeled directly on <see cref="SaveHistoryTable"/>: stores distinct culture, religion, and profession
/// string tables followed by contiguous column arrays so save and load touch zero managed
/// <see cref="PopulationGroup"/> objects.
/// </summary>
internal static class SavePopulationTable
{
    private const ushort FormatVersion = 1;
    private const ushort Columns = 10;
    private const int MaxStringCount = 65_535;
    private const int MaxRowCount = 8_000_000;

    internal static void Write(BinaryWriter writer, PopulationSoA population)
    {
        if (population is null || population.LiveCount == 0)
        {
            writer.Write(FormatVersion);
            writer.Write(Columns);
            writer.Write(0);
            WriteStringTable(writer, new[] { "" });
            WriteStringTable(writer, new[] { "" });
            WriteStringTable(writer, new[] { "" });
            return;
        }

        // Ensure rows are compactly packed before streaming columnar slices.
        if (population.Count != population.LiveCount) population = population.CloneCompactDataOnly();

        var count = population.Count;
        var emp = population.Employment;
        var wealth = population.Wealth;
        var sol = population.StandardOfLiving;
        var rad = population.Radicalism;
        for (var i = 0; i < count; i++)
        {
            if (!float.IsFinite(emp[i]) || !float.IsFinite(wealth[i]) ||
                !float.IsFinite(sol[i]) || !float.IsFinite(rad[i]))
                throw new ArgumentException("Population table contains a non-finite number.");
        }

        writer.Write(FormatVersion);
        writer.Write(Columns);
        writer.Write(count);

        WriteStringTable(writer, population.Cultures);
        WriteStringTable(writer, population.Religions);
        WriteStringTable(writer, population.Professions);

        WriteInt32Column(writer, population.StateMapIndex);
        WriteUInt16Column(writer, population.CultureId);
        WriteUInt16Column(writer, population.ReligionId);
        WriteUInt16Column(writer, population.ProfessionId);
        writer.Write(population.ClassAndSector);
        WriteInt64Column(writer, population.Size);
        WriteSingleColumn(writer, emp);
        WriteSingleColumn(writer, wealth);
        WriteSingleColumn(writer, sol);
        WriteSingleColumn(writer, rad);
    }

    internal static PopulationSoA Read(BinaryReader reader)
    {
        var version = reader.ReadUInt16();
        var columns = reader.ReadUInt16();
        if (version != FormatVersion || columns != Columns)
            throw new InvalidDataException($"Unsupported population table shape (version {version}, columns {columns}).");

        var count = reader.ReadInt32();
        if (count < 0 || count > MaxRowCount)
            throw new InvalidDataException("Invalid population table row count.");

        var cultures = ReadStringTable(reader);
        var religions = ReadStringTable(reader);
        var professions = ReadStringTable(reader);

        var soa = new PopulationSoA();
        soa.SetStringTables(cultures, religions, professions);
        if (count == 0) return soa;

        soa.AllocateRaw(count);
        ReadInt32Column(reader, soa.StateMapIndex);
        ReadUInt16Column(reader, soa.CultureId);
        ReadUInt16Column(reader, soa.ReligionId);
        ReadUInt16Column(reader, soa.ProfessionId);
        ReadExactBytes(reader, soa.ClassAndSector);
        ReadInt64Column(reader, soa.Size);
        ReadSingleColumn(reader, soa.Employment);
        ReadSingleColumn(reader, soa.Wealth);
        ReadSingleColumn(reader, soa.StandardOfLiving);
        ReadSingleColumn(reader, soa.Radicalism);

        ValidateLoaded(soa, cultures.Length, religions.Length, professions.Length);
        return soa;
    }

    private static void ValidateLoaded(PopulationSoA soa, int cultureCount, int religionCount, int professionCount)
    {
        var map = soa.StateMapIndex;
        var cul = soa.CultureId;
        var rel = soa.ReligionId;
        var pro = soa.ProfessionId;
        var emp = soa.Employment;
        var wlth = soa.Wealth;
        var sol = soa.StandardOfLiving;
        var rad = soa.Radicalism;
        for (var i = 0; i < soa.Count; i++)
        {
            if (map[i] <= 0 || cul[i] >= cultureCount || rel[i] >= religionCount || pro[i] >= professionCount)
                throw new InvalidDataException($"Population table references an invalid state or string table id (row={i}/{soa.Count}, map={map[i]}, cul={cul[i]}/{cultureCount}, rel={rel[i]}/{religionCount}, pro={pro[i]}/{professionCount}).");
            if (!float.IsFinite(emp[i]) || !float.IsFinite(wlth[i]) ||
                !float.IsFinite(sol[i]) || !float.IsFinite(rad[i]))
                throw new InvalidDataException("Population table contains a non-finite number.");
        }
    }

    private static void WriteStringTable(BinaryWriter writer, IReadOnlyList<string> values)
    {
        var count = values?.Count ?? 0;
        if (count > MaxStringCount) throw new InvalidDataException("Population string table exceeds limit.");
        writer.Write(count);
        for (var i = 0; i < count; i++)
        {
            var s = values![i] ?? "";
            var byteCount = Encoding.UTF8.GetByteCount(s);
            if (byteCount > ushort.MaxValue) throw new InvalidDataException("Population string entry exceeds 64 KB.");
            writer.Write((ushort)byteCount);
            if (byteCount == 0) continue;
            var rented = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                Encoding.UTF8.GetBytes(s, 0, s.Length, rented, 0);
                writer.Write(rented, 0, byteCount);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static string[] ReadStringTable(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > MaxStringCount)
            throw new InvalidDataException("Invalid population string table size.");
        var table = new string[count];
        for (var i = 0; i < count; i++)
        {
            var byteCount = reader.ReadUInt16();
            if (byteCount == 0) { table[i] = ""; continue; }
            var rented = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                var span = rented.AsSpan(0, byteCount);
                ReadExactBytes(reader, span);
                table[i] = string.Intern(Encoding.UTF8.GetString(span));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        return table;
    }

    private static void WriteInt32Column(BinaryWriter writer, ReadOnlySpan<int> values)
    {
        if (BitConverter.IsLittleEndian) { writer.Write(MemoryMarshal.AsBytes(values)); return; }
        for (var i = 0; i < values.Length; i++) writer.Write(values[i]);
    }

    private static void WriteUInt16Column(BinaryWriter writer, ReadOnlySpan<ushort> values)
    {
        if (BitConverter.IsLittleEndian) { writer.Write(MemoryMarshal.AsBytes(values)); return; }
        for (var i = 0; i < values.Length; i++) writer.Write(values[i]);
    }

    private static void WriteInt64Column(BinaryWriter writer, ReadOnlySpan<long> values)
    {
        if (BitConverter.IsLittleEndian) { writer.Write(MemoryMarshal.AsBytes(values)); return; }
        for (var i = 0; i < values.Length; i++) writer.Write(values[i]);
    }

    private static void WriteSingleColumn(BinaryWriter writer, ReadOnlySpan<float> values)
    {
        if (BitConverter.IsLittleEndian) { writer.Write(MemoryMarshal.AsBytes(values)); return; }
        for (var i = 0; i < values.Length; i++) writer.Write(values[i]);
    }

    private static void ReadInt32Column(BinaryReader reader, Span<int> target)
    {
        if (BitConverter.IsLittleEndian) { ReadExactBytes(reader, MemoryMarshal.AsBytes(target)); return; }
        for (var i = 0; i < target.Length; i++) target[i] = reader.ReadInt32();
    }

    private static void ReadUInt16Column(BinaryReader reader, Span<ushort> target)
    {
        if (BitConverter.IsLittleEndian) { ReadExactBytes(reader, MemoryMarshal.AsBytes(target)); return; }
        for (var i = 0; i < target.Length; i++) target[i] = reader.ReadUInt16();
    }

    private static void ReadInt64Column(BinaryReader reader, Span<long> target)
    {
        if (BitConverter.IsLittleEndian) { ReadExactBytes(reader, MemoryMarshal.AsBytes(target)); return; }
        for (var i = 0; i < target.Length; i++) target[i] = reader.ReadInt64();
    }

    private static void ReadSingleColumn(BinaryReader reader, Span<float> target)
    {
        if (BitConverter.IsLittleEndian) { ReadExactBytes(reader, MemoryMarshal.AsBytes(target)); return; }
        for (var i = 0; i < target.Length; i++) target[i] = reader.ReadSingle();
    }

    private static void ReadExactBytes(BinaryReader reader, Span<byte> destination)
    {
        var readTotal = 0;
        while (readTotal < destination.Length)
        {
            var chunk = reader.Read(destination[readTotal..]);
            if (chunk == 0) throw new EndOfStreamException("Unexpected end of population table stream.");
            readTotal += chunk;
        }
    }
}
