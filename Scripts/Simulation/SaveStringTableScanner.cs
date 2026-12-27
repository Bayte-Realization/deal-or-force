// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.HighPerformance.Buffers;

namespace DealOrForce.Simulation;

/// <summary>Find the root ID table. Memory follows the longest individual token
/// and the table itself. Old saves can put the table last or omit it.</summary>
internal static class SaveStringTableScanner
{
    internal static string[] Read(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[3..];
        var reader = new Utf8JsonReader(json);
        return new Table().Scan(ref reader) ?? Array.Empty<string>();
    }

    internal static string[] Read(Stream source)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try { return ReadChunks(source, ref buffer); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string[] ReadChunks(Stream source, ref byte[] buffer)
    {
        var table = new Table();
        var state = default(JsonReaderState);
        int count = source.ReadAtLeast(buffer.AsSpan(0, 3), 3, throwOnEndOfStream: false);
        if (buffer.AsSpan(0, count).SequenceEqual(Encoding.UTF8.Preamble)) count = 0;
        while (true)
        {
            if (count == buffer.Length) Grow(ref buffer);
            int read = source.Read(buffer, count, buffer.Length - count);
            count += read;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, count), read == 0, state);
            var result = table.Scan(ref reader);
            if (result is not null) return result;
            if (read == 0) return Array.Empty<string>();
            int used = checked((int)reader.BytesConsumed);
            state = reader.CurrentState;
            count -= used;
            if (used > 0 && count > 0) Buffer.BlockCopy(buffer, used, buffer, 0, count);
        }
    }

    private static void Grow(ref byte[] current)
    {
        var next = ArrayPool<byte>.Shared.Rent(checked(current.Length * 2));
        current.CopyTo(next, 0);
        ArrayPool<byte>.Shared.Return(current);
        current = next;
    }

    private sealed class Table
    {
        private bool _expectArray;
        private List<string> _entries;

        // A null result asks the streaming caller for the next chunk.
        internal string[] Scan(ref Utf8JsonReader reader)
        {
            while (reader.Read())
            {
                if (_entries is not null)
                {
                    if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == 1) return _entries.ToArray();
                    if (reader.TokenType == JsonTokenType.String && reader.CurrentDepth == 2) _entries.Add(Identifier(ref reader));
                }
                else if (_expectArray)
                {
                    if (reader.TokenType != JsonTokenType.StartArray) return Array.Empty<string>();
                    _entries = new List<string>();
                }
                else _expectArray = reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName
                    && reader.ValueTextEquals("StringTable"u8);
            }
            return null;
        }

        private static string Identifier(ref Utf8JsonReader reader)
        {
            if (reader.ValueSpan.IsEmpty) return "";
            if (reader.ValueSpan.Length > 512) return reader.GetString() ?? "";
            return reader.ValueIsEscaped
                ? StringPool.Shared.GetOrAdd(reader.GetString() ?? "")
                : StringPool.Shared.GetOrAdd(reader.ValueSpan, Encoding.UTF8);
        }
    }
}
