// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

internal static class TransferCard
{
    internal static SaveMetadata Read(ref Utf8JsonReader reader)
    {
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        Require(reader.Read() && reader.TokenType == JsonTokenType.PropertyName);
        Require(reader.ValueTextEquals("EmbeddedMetadata"u8), SaveTransferError.Unsupported);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        Require(JsonDocument.TryParseValue(ref reader, out var document), SaveTransferError.TooLarge);
        using (document)
        {
            ValidateFields(document.RootElement);
            var card = document.RootElement.Deserialize<SaveMetadata>();
            CheckIdentity(card);
            CheckLabels(card);
            return card;
        }
    }

    private static void ValidateFields(JsonElement root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in root.EnumerateObject())
        {
            Require(seen.Count < 64 && seen.Add(field.Name));
            Require(field.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null));
        }
        foreach (var key in new[] { "FormatVersion", "GameVersion", "MapDataVersion", "ProvinceCount",
                     "MapId", "Slot", "SavedUtc", "GameDate", "DisplayName" })
            Require(root.TryGetProperty(key, out _), SaveTransferError.Unsupported);
    }

    private static void CheckIdentity(SaveMetadata card)
    {
        Require(card.FormatVersion == SaveSystem.FormatVersion, SaveTransferError.Incompatible);
        Require(card.MapDataVersion == SaveSystem.MapDataVersion, SaveTransferError.Incompatible);
        Require(card.ProvinceCount is > 0 and <= ushort.MaxValue);
        Require(card.ElapsedDays >= 0 && card.GameHour is null or >= 0 and < 24);
        Require(card.SavedUtc.Kind == DateTimeKind.Utc && card.SavedUtc > DateTime.UnixEpoch);
        CheckIdentifier(card.MapId);
        CheckIdentifier(card.Slot);
    }

    private static void CheckLabels(SaveMetadata card)
    {
        Require(Printable(card.DisplayName, 1024) && !string.IsNullOrWhiteSpace(card.DisplayName));
        Require(Printable(card.GameVersion, 64) && Printable(card.GameDate, 128));
        Require(Printable(card.NationTag, 128) && Printable(card.NationName, 1024));
        Require(Printable(card.ModFingerprint, 8192));
    }

    private static bool Printable(string value, int limit) =>
        value is not null && value.Length <= limit && !value.Any(char.IsControl);

    internal static void CheckIdentifier(string value)
    {
        Require(value is not null && !value.Any(char.IsControl));
        Require(!value.Contains("..", StringComparison.Ordinal) && value.IndexOfAny(['/', '\\']) < 0);
        // Existing campaigns may use a broader naming convention than this portable subset.
        Require(value.Length is > 0 and <= 256, SaveTransferError.Unsupported);
        Require(value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'), SaveTransferError.Unsupported);
    }
}
