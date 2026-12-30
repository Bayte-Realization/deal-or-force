// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

// Resolve map references against this one document, not against the active map or current campaign.
internal sealed class TransferLinks
{
    private const byte Country = 1, Region = 2;
    private readonly byte[] _found = new byte[65536];
    private readonly byte[] _used = new byte[65536];
    private bool _readingIndex;
    private bool _present;

    internal void Row(JsonTokenType token)
    {
        if (token == JsonTokenType.EndObject) Require(_present);
        _present = false;
        _readingIndex = false;
    }

    internal void Field(ref Utf8JsonReader reader, bool country)
    {
        if (reader.TokenType == JsonTokenType.PropertyName)
        {
            _readingIndex = reader.ValueTextEquals("MapIndex"u8);
            return;
        }
        if (!_readingIndex) return;
        ushort id = reader.GetUInt16();
        byte kind = country ? Country : Region;
        Require(!_present && id > 0 && (_found[id] & kind) == 0);
        _found[id] |= kind;
        _present = true;
        _readingIndex = false;
    }

    internal void Element(ref Utf8JsonReader reader, string field)
    {
        switch (field)
        {
            case "Nations" or "States": Require(reader.TokenType == JsonTokenType.StartObject); break;
            case "StringTable": Require(reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length <= 4096); break;
            case "ProvinceOccupation": Require(reader.TryGetSingle(out var value) && float.IsFinite(value)); break;
            default: _used[reader.GetUInt16()] |= field == "ProvinceState" ? Region : Country; break;
        }
    }

    internal void Check()
    {
        // Ground with no country or region uses zero.
        for (int i = 1; i < _used.Length; i++)
            Require((_used[i] & _found[i]) == _used[i]);
    }
}
