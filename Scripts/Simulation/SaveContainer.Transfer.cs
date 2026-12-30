// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

internal static partial class SaveContainer
{
    // Transfer accepts only today's self-contained writer layouts. Ordinary disk saves keep
    // the more permissive legacy reader, including its sidecars and map migrations.
    internal static long TransferLimit(ReadOnlySpan<byte> start)
    {
        if (IsContainer(start)) return SaveTransfer.BinaryLimit;
        if (start.StartsWith(Encoding.UTF8.Preamble)) start = start[3..];
        Require(start[0] is (byte)'{' or 9 or 10 or 13 or 32, SaveTransferError.Unsupported);
        return SaveTransfer.TextLimit;
    }

    internal static SaveMetadata InspectTransfer(FileStream file, CancellationToken cancel)
    {
        Span<byte> start = stackalloc byte[12];
        file.ReadExactly(start);
        bool binary = IsContainer(start);
        file.Position = 0;
        SaveMetadata card;
        try { card = binary ? InspectBinary(file, start, cancel) : InspectText(file, start, cancel); }
        catch (InvalidOperationException) { throw new TransferFailure(SaveTransferError.Invalid); }
        card.FormatLabel = binary ? "DOF3" : "JSON";
        card.CompressedBytes = file.Length;
        return card;
    }

    private static SaveMetadata InspectText(Stream file, ReadOnlySpan<byte> start, CancellationToken cancel)
    {
        if (start.StartsWith(Encoding.UTF8.Preamble)) file.Position = 3;
        return TransferGraph.Read(file, cancel);
    }

    private static SaveMetadata InspectBinary(Stream file, ReadOnlySpan<byte> start, CancellationToken cancel)
    {
        Require(BinaryPrimitives.ReadUInt16LittleEndian(start[6..]) == ContainerVersion, SaveTransferError.Unsupported);
        Require(BinaryPrimitives.ReadUInt16LittleEndian(start[8..]) == SaveSystem.FormatVersion, SaveTransferError.Incompatible);
        Require(start[10] == 3 && start[11] == 0, SaveTransferError.Unsupported);
        var header = ReadHeader(file);
        Require(header.Length == FixedHeaderLength + 3 * SectionEntryLength);
        CheckLengths(header, file.Length);
        // Verify the stored envelope before any parsing, without loading the graph.
        var sum = Checksum(header.Raw, SHA256.HashData(file));
        Require(sum.AsSpan().SequenceEqual(header.Checksum));
        var card = InspectSection(file, header.Sections[0], cancel);
        InspectSection(file, header.Sections[1], cancel);
        InspectSection(file, header.Sections[2], cancel);
        return card;
    }

    private static void CheckLengths(Header header, long length)
    {
        long offset = header.Length;
        long remaining = SaveTransfer.ExpandedLimit;
        for (int i = 0; i < header.Sections.Length; i++)
        {
            var part = header.Sections[i];
            Require(part.Kind == i + 1, SaveTransferError.Unsupported);
            Require(part.Codec is StoredCodec or BrotliCodec, SaveTransferError.Unsupported);
            Require(part.Offset == offset && part.StoredLength > 0 && part.StoredLength <= length - offset);
            Require(part.RawLength > 0 && part.RawLength <= remaining, SaveTransferError.TooLarge);
            if (part.Codec == StoredCodec) Require(part.StoredLength == part.RawLength);
            remaining -= part.RawLength;
            offset += part.StoredLength;
        }
        Require(offset == length);
    }

    private static SaveMetadata InspectSection(Stream file, Section section, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        file.Position = section.Offset;
        using var stored = new CountingStream(file, null, false, section.StoredLength);
        using var decoded = CodecFor(section.Codec).Decompress(stored);
        // A single extra byte detects over-expansion even if the declared lengths fit.
        using var bounded = new CountingStream(decoded, null, false, section.RawLength + 1);
        SaveMetadata card = null;
        if (section.Kind == GraphSection) card = TransferGraph.Read(bounded, cancel);
        else TransferTables.Check(bounded, section, cancel);
        Require(bounded.ReadByte() == -1 && bounded.Count == section.RawLength);
        Require(stored.Count == section.StoredLength);
        return card;
    }
}
