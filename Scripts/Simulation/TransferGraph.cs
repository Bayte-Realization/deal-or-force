// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

/// <summary>Stream through the whole graph. Keep only the card, names of top-level
/// fields and counts, never construct a second campaign in the archive menu.</summary>
internal sealed class TransferGraph
{
    private const int Window = 256 * 1024;
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase) { "EmbeddedMetadata" };
    private readonly TransferLinks _links = new();
    private readonly SaveMetadata _card;
    private readonly TransferIdentity _identity;
    private string _field;
    private int _items;
    private int _tokens;
    private bool _end;
    private bool _timelinePending;
    private static readonly SearchValues<byte> MapSymbols = SearchValues.Create(
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"u8);

    private TransferGraph(SaveMetadata card) => (_card, _identity) = (card, new TransferIdentity(card));

    internal static SaveMetadata Read(Stream stream, CancellationToken cancel)
    {
        var buffer = new byte[Window];
        int keep = 0;
        var state = default(JsonReaderState);
        TransferGraph graph = null;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int next = stream.ReadAtLeast(buffer.AsSpan(keep), Window - keep, false);
            int count = keep + next;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, count), count < Window, state);
            graph ??= new TransferGraph(TransferCard.Read(ref reader));
            graph.Scan(ref reader);
            if (count < Window) return graph.Complete();
            state = reader.CurrentState;
            keep = count - (int)reader.BytesConsumed;
            if (keep > 0) Buffer.BlockCopy(buffer, count - keep, buffer, 0, keep);
            if (keep == Window) keep = graph.ContinueTimeline(buffer);
        }
    }

    // A long campaign can have megabytes of political map history inside one
    // base64 value. Validate complete quartets in the preview buffer. Retain the
    // opening quote and the tail so the reader consumes the end and any padding.
    // The staged document and its hash still contain every byte of the original.
    private int ContinueTimeline(Span<byte> buffer)
    {
        Require(_timelinePending, SaveTransferError.TooLarge);
        Require(buffer[0] == (byte)'"');
        int checkedBytes = (buffer.Length - 5) & ~3;
        Require(!buffer.Slice(1, checkedBytes).ContainsAnyExcept(MapSymbols));
        buffer[(checkedBytes + 1)..].CopyTo(buffer[1..]);
        return buffer.Length - checkedBytes;
    }

    private void Scan(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (++_tokens > 48_000_000) throw new TransferFailure(SaveTransferError.TooLarge);
            Require(System.Text.Unicode.Utf8.IsValid(reader.ValueSpan));
            switch (reader.CurrentDepth)
            {
                case 0: _end = reader.TokenType == JsonTokenType.EndObject; break;
                case 1: Root(ref reader); break;
                case 2 when _field == "Date": _identity.DateField(ref reader); break;
                case 2 when IsArray(_field): Item(ref reader); break;
                case 3 when _field is "States" or "Nations": _links.Field(ref reader, _field == "Nations"); break;
            }
        }
    }

    private void Root(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.PropertyName)
        {
            Require(_keys.Count < 1024 && reader.ValueSpan.Length <= 256, SaveTransferError.TooLarge);
            _field = TransferIdentity.Normalize(reader.GetString());
            Require(_keys.Add(_field));
            _timelinePending = _field == "MapTimeline";
            _items = 0;
            return;
        }
        if (_timelinePending)
        {
            _timelinePending = false;
            CheckTimeline(ref reader);
            return;
        }
        if (IsArray(_field)) ArrayBoundary(reader.TokenType);
        else if (_field is "Date" or "History")
            Require(reader.TokenType is JsonTokenType.StartObject or JsonTokenType.EndObject);
        else _identity.Match(_field, ref reader);
    }

    private static void CheckTimeline(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return;
        Require(reader.TokenType == JsonTokenType.String);
        if (reader.ValueIsEscaped) Require(reader.TryGetBytesFromBase64(out _));
        else Require(Base64.IsValid(reader.ValueSpan));
    }

    private static bool IsLayer(string field) =>
        field is "ProvinceController" or "ProvinceOccupation" or "ProvinceOwner" or "ProvinceState";

    private static bool IsArray(string field) =>
        IsLayer(field) || field is "States" or "Nations" or "StringTable";

    private void ArrayBoundary(JsonTokenType token)
    {
        if (token == JsonTokenType.StartArray) return;
        Require(token == JsonTokenType.EndArray);
        if (IsLayer(_field)) Require(_items == _card.ProvinceCount + 1);
        if (_field is "Nations" or "States") Require(_items > 0);
    }

    private void Item(ref Utf8JsonReader reader)
    {
        if (_field is "States" or "Nations") _links.Row(reader.TokenType);
        if (reader.TokenType == JsonTokenType.EndObject) return;
        int limit = _field == "Nations" ? 8192 : 65536;
        Require(++_items <= limit, SaveTransferError.TooLarge);
        _links.Element(ref reader, _field);
    }

    private SaveMetadata Complete()
    {
        Require(_end);
        _identity.CheckDate();
        _links.Check();
        foreach (var key in new[] { "FormatVersion", "GameVersion", "MapDataVersion", "MapId", "ProvinceCount",
                     "Date", "Nations", "States", "ProvinceOwner", "ProvinceController", "ProvinceOccupation", "ProvinceState" })
            Required(key);
        if (_card.Seed != 0) Required("Seed");
        if (_card.ElapsedDays != 0) Required("ElapsedDays");
        if (_card.ModFingerprint.Length > 0) Required("ModFingerprint");
        return _card;
    }

    private void Required(string name) =>
        Require(_keys.TryGetValue(name, out var actual) && name == actual);
}
