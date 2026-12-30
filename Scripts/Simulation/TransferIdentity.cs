// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;
using static DealOrForce.Simulation.TransferFailure;

namespace DealOrForce.Simulation;

internal sealed class TransferIdentity(SaveMetadata card)
{
    // Disk deserialization is case-insensitive. An alternate spelling cannot bypass a check.
    private static readonly HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        "EmbeddedMetadata", "FormatVersion", "GameVersion", "MapDataVersion", "MapId", "ProvinceCount",
        "Date", "Nations", "States", "ProvinceOwner", "ProvinceController", "ProvinceOccupation", "ProvinceState",
        "ElapsedDays", "Seed", "ModFingerprint", "ScenarioId", "HistoryFolder", "SkinOverlay", "StringTable", "History", "MapTimeline"
    };
    private GameDate _date;
    private string _component;

    internal static string Normalize(string field) => Fields.TryGetValue(field, out var key) ? key : field;

    internal void Match(string field, ref Utf8JsonReader reader)
    {
        if (field is "ScenarioId" or "HistoryFolder" or "SkinOverlay")
        {
            TransferCard.CheckIdentifier(reader.GetString());
            return;
        }
        bool valid = field switch
        {
            "FormatVersion" => reader.GetInt32() == card.FormatVersion,
            "ProvinceCount" => reader.GetInt32() == card.ProvinceCount,
            "ElapsedDays" => reader.GetInt32() == card.ElapsedDays,
            "Seed" => reader.GetInt32() == card.Seed,
            _ => MatchName(field, ref reader)
        };
        Require(valid);
    }

    private bool MatchName(string field, ref Utf8JsonReader reader) => field switch
    {
        "GameVersion" => reader.ValueTextEquals(card.GameVersion),
        "MapDataVersion" => reader.ValueTextEquals(card.MapDataVersion),
        "MapId" => reader.ValueTextEquals(card.MapId),
        "ModFingerprint" => reader.ValueTextEquals(card.ModFingerprint),
        _ => true
    };

    internal void DateField(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.PropertyName)
        {
            _component = reader.GetString();
            return;
        }
        int value = reader.GetInt32();
        switch (_component)
        {
            case "Year": _date.Year = value; break;
            case "Month": _date.Month = value; break;
            case "Day": _date.Day = value; break;
            case "Hour": _date.Hour = value; break;
            default: throw new TransferFailure(SaveTransferError.Invalid);
        }
    }

    internal void CheckDate()
    {
        Require(_date.Day > 0 && _date.Day <= HistoricalDate.DaysInMonth(_date.Year, _date.Month));
        Require(_date.Hour is >= 0 and < 24 && _date.ToString() == card.GameDate);
        if (card.GameHour.HasValue) Require(_date.Hour == card.GameHour);
    }
}
