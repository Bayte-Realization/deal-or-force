// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    private static string DetectContainerFormat(Stream file)
    {
        if (!file.CanSeek) return "";
        var position = file.Position;
        file.Position = 0;
        Span<byte> prefix = stackalloc byte[4];
        int length = file.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        file.Position = position;
        var bytes = prefix[..length];
        if (SaveContainer.IsContainer(bytes)) return "DOF3";
        if (bytes.SequenceEqual("BDF2"u8)) return "BROTLI";
        return bytes is [GzipMagic0, GzipMagic1, ..] ? "GZIP" : "JSON";
    }

    private static Stream OpenPayloadStream(FileStream file, string format, bool leaveOpen = false)
    {
        file.Position = 0;
        switch (format)
        {
            case "DOF3": return SaveContainer.OpenGraph(file, SaveContainer.ReadHeader(file), leaveOpen);
            case "GZIP": return new GZipStream(file, CompressionMode.Decompress, leaveOpen);
            case "BROTLI":
                file.Position = 4;
                return new BrotliStream(file, CompressionMode.Decompress, leaveOpen);
            default: return file;
        }
    }

    internal static Stream OpenJson(FileStream file) => OpenPayloadStream(file, DetectContainerFormat(file));

    private static SaveMetadata ReadEmbeddedMetadata(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            ScanIoBufferBytes, FileOptions.SequentialScan);
        string format = DetectContainerFormat(file);
        using var source = OpenPayloadStream(file, format, leaveOpen: true);
        using var header = new HeaderReader(source);
        var metadata = header.Read();
        if (metadata is null) return null;
        metadata.FormatLabel = format;
        metadata.CompressedBytes = file.Length;
        return metadata;
    }

    // Most saves put the header first. Older, hand-edited files can put a long
    // ledger before it. Keep only the current token or header, never the ledger.
    private sealed class HeaderReader(Stream source) : IDisposable
    {
        private byte[] _buffer = ArrayPool<byte>.Shared.Rent(ScanIoBufferBytes);
        private int _count;
        private bool _end;

        public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);

        public SaveMetadata Read()
        {
            if (!ReadMore(0, MaxHeaderScanBytes)) return null;
            var state = default(JsonReaderState);
            var expected = false;
            int start = _count - StripUtf8Bom(_buffer.AsSpan(0, _count)).Length;
            do
            {
                var reader = new Utf8JsonReader(_buffer.AsSpan(start, _count - start), _end, state);
                while (reader.Read())
                {
                    if (expected) return reader.TokenType == JsonTokenType.StartObject
                        ? Metadata(start + (int)reader.TokenStartIndex) : null;
                    expected = reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName
                        && reader.ValueTextEquals("EmbeddedMetadata"u8);
                }
                if (_end) return null;
                state = reader.CurrentState;
                int next = start + (int)reader.BytesConsumed;
                start = 0;
                if (!ReadMore(next, MaxHeaderScanBytes)) return null;
            }
            while (_count != 0);
            return null;
        }

        private SaveMetadata Metadata(int start)
        {
            while (true)
            {
                var reader = new Utf8JsonReader(_buffer.AsSpan(start, _count - start), _end, default);
                if (JsonDocument.TryParseValue(ref reader, out var document))
                {
                    using (document) return document.RootElement.Deserialize<SaveMetadata>(MetadataOptions);
                }
                if (_end || !ReadMore(start, MaxEmbeddedMetadataBytes)) return null;
                start = 0;
            }
        }

        private bool ReadMore(int consumed, int limit)
        {
            _count -= consumed;
            if (_count >= limit) return false;
            if (_count == _buffer.Length) Grow();
            if (_count > 0 && consumed > 0) Buffer.BlockCopy(_buffer, consumed, _buffer, 0, _count);
            var free = _buffer.AsSpan(_count);
            int read = source.ReadAtLeast(free, free.Length, throwOnEndOfStream: false);
            _end = read < free.Length;
            _count += read;
            return _count > 0;
        }

        private void Grow()
        {
            var next = ArrayPool<byte>.Shared.Rent(_count * 2);
            Buffer.BlockCopy(_buffer, 0, next, 0, _count);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = next;
        }
    }
}
