// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

// Read column blocks only. The save loader's dictionaries, interned strings and
// population arrays belong to loading a campaign, never to the import preview.
internal sealed class TransferTables
{
    private readonly byte[] _block = new byte[TransferFile.Block];
    private readonly CancellationToken _cancel;
    private readonly BinaryReader _reader;
    private readonly long _size;
    private static readonly UTF8Encoding Strict = new(false, true);

    private TransferTables(BinaryReader reader, long size, CancellationToken cancel)
        => (_reader, _size, _cancel) = (reader, size, cancel);

    internal static void Check(Stream raw, SaveContainer.Section section, CancellationToken cancel)
    {
        using var reader = new BinaryReader(raw, Strict, leaveOpen: true);
        var scan = new TransferTables(reader, section.RawLength, cancel);
        if (section.Kind == SaveContainer.HistorySection) scan.History();
        else scan.Population();
    }

    private int Header(ushort version, int columns, int limit)
    {
        Require(_reader.ReadUInt16() == version, SaveTransferError.Unsupported);
        Require(_reader.ReadUInt16() == columns, SaveTransferError.Unsupported);
        int count = _reader.ReadInt32();
        Require(count >= 0 && count <= limit, SaveTransferError.TooLarge);
        return count;
    }

    private void History()
    {
        int count = Header(SaveHistoryTable.Version, SaveHistoryTable.Columns, 8192);
        var countries = new HashSet<int>();
        int budget = 2_000_000;
        for (int i = 0; i < count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            Require(countries.Add(_reader.ReadInt32()));
            int rows = _reader.ReadInt32();
            if (rows == -1) continue;
            Require(rows >= 0 && rows <= Math.Min(1 << 20, budget), SaveTransferError.TooLarge);
            budget -= rows;
            Read(rows * 4);
            Read(rows * (SaveHistoryTable.Columns - 1) * 4, Finite);
        }
    }

    private void Population()
    {
        int rows = Header(1, 10, 2_000_000);
        int cultures = Strings(), religions = Strings(), jobs = Strings();
        Require(_size - _reader.BaseStream.Position == 35L * rows);
        Read(rows * 4, States);
        Read(rows * 2, data => References(data, cultures));
        Read(rows * 2, data => References(data, religions));
        Read(rows * 2, data => References(data, jobs));
        Read(rows * 9); // ClassAndSector followed by Size.
        Read(rows * 16, Finite);
    }

    private int Strings()
    {
        int count = _reader.ReadInt32();
        Require(count is >= 0 and <= 65_535, SaveTransferError.TooLarge);
        int budget = 1024 * 1024;
        for (int i = 0; i < count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            var bytes = _block.AsSpan(0, _reader.ReadUInt16());
            budget -= bytes.Length;
            Require(budget >= 0, SaveTransferError.TooLarge);
            _reader.BaseStream.ReadExactly(bytes);
            Strict.GetCharCount(bytes);
        }
        return count;
    }

    private void Read(int bytes, Action<ReadOnlySpan<byte>> validate = null)
    {
        Require(bytes <= _size - _reader.BaseStream.Position);
        while (bytes > 0)
        {
            _cancel.ThrowIfCancellationRequested();
            var part = _block.AsSpan(0, Math.Min(_block.Length, bytes));
            _reader.BaseStream.ReadExactly(part);
            validate?.Invoke(part);
            bytes -= part.Length;
        }
    }

    private static void States(ReadOnlySpan<byte> column)
    {
        for (int i = 0; i < column.Length; i += 4)
            Require(BinaryPrimitives.ReadInt32LittleEndian(column[i..]) is > 0 and <= ushort.MaxValue);
    }

    private static void References(ReadOnlySpan<byte> column, int count)
    {
        for (int i = 0; i < column.Length; i += 2)
            Require(BinaryPrimitives.ReadUInt16LittleEndian(column[i..]) < count);
    }

    private static void Finite(ReadOnlySpan<byte> column)
    {
        for (int i = 0; i < column.Length; i += 4)
            Require(float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(column[i..])));
    }
}
