using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Additional rows for history/diplomacy and the same section inside scenario.json.</summary>
internal static class OpeningTreaties
{
    internal static readonly string[] Sections = ["truces", "trade_agreements", "military_access", "embargoes"];

    internal static void Apply(Campaign c, JsonElement root, List<string> errors, bool conflicts = false)
    {
        foreach (var key in Sections)
        {
            if (conflicts && key != "truces") continue;
            if (conflicts && root.TryGetProperty("wars", out _) && !root.TryGetProperty("opening_wars", out _)) continue;
            if (!root.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            var index = 0;
            foreach (var row in list.EnumerateArray())
            {
                index++;
                try
                {
                    if (row.ValueKind != JsonValueKind.Object) throw Bad(key);
                    if (c.OpeningActors?.Defer(key, row) == true) continue;
                    var record = ScenarioJsonFields.Object(row.GetRawText());
                    var (left, right) = Pair(key, record);
                    var a = c.NationByTag(left);
                    var b = c.NationByTag(right);
                    if (a is null || b is null || a.Id == b.Id) throw Bad($"{left} / {right}");
                    Write(c, key, record, a.Id, b.Id);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException or FormatException)
                {
                    var message = $"{key}[{index}] · {ex.Message}";
                    if (errors is not null) errors.Add(message);
                    else DiagnosticLogs.Write("simulation", "HISTORY_TREATY_SKIPPED " + message);
                }
            }
        }
    }

    private static void Write(Campaign world, string key, JsonObject row, int a, int b)
    {
        // Validate terms before Get creates a pair. Country ids in saves are sorted,
        // but the tariff columns follow the author's order, even when it is reversed.
        var trade = key == "trade_agreements" ? Trade(row, a < b) : null;
        var days = key == "truces" ? Days(row, world.Date) : 0;
        if (key == "truces" && days == 0) return;
        var r = CampaignDiplomacy.Get(world, a, b);
        switch (key)
        {
            case "military_access":
                MilitaryAccess.Set(world, r, a, true);
                break;
            case "embargoes":
                if (r.A == a) r.EmbargoByA = true;
                else r.EmbargoByB = true;
                break;
            case "trade_agreements":
                AgreementSystem.Sign(world, r, AgreementKind.TradeAgreement, trade);
                break;
            case "truces":
                if (r.Stance == DiplomaticStance.AtWar) throw Bad(key);
                r.TruceUntil = Math.Max(r.TruceUntil, world.ElapsedDays + days);
                if (r.Stance == DiplomaticStance.Neutral) r.Stance = DiplomaticStance.Truce;
                break;
        }
    }

    internal static bool Valid(string key, JsonObject row)
    {
        var (a, b) = Pair(key, row);
        if (key == "trade_agreements") Trade(row, true);
        if (key == "truces") Days(row, null);
        return a.Length > 0 && b.Length > 0 && !a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static (string, string) Pair(string key, JsonObject row)
    {
        static string Tag(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var tag) ? tag.Trim() : "";
        return key switch
        {
            "military_access" => (Tag(row["host"]), Tag(row["guest"])),
            "embargoes" => (Tag(row["by"]), Tag(row["against"])),
            "truces" when row["parties"] is JsonArray { Count: 2 } parties => (Tag(parties[0]), Tag(parties[1])),
            _ when row["between"] is JsonArray { Count: 2 } pair => (Tag(pair[0]), Tag(pair[1])),
            _ => throw Bad("between")
        };
    }

    // The scenario editor must use the same end-exclusive interval as the campaign.
    internal static int Days(JsonObject row, GameDate? opening)
    {
        if (!row.ContainsKey("parties"))
            return row["days"] is JsonValue v && v.TryGetValue<int>(out var days) && days is > 0 and <= 365000
                ? days : throw Bad("days");
        if (row.ContainsKey("days") || row.ContainsKey("between") ||
            !HistoricalDate.TryParse(row["start_date"]?.ToString(), out var start) ||
            !HistoricalDate.TryParse(row["end_date"]?.ToString(), out var end) || start.DayNumber >= end.DayNumber)
            throw Bad("start_date / end_date");
        if (opening is not { } date) return 0;
        int today = new HistoricalDate(date.Year, date.Month, date.Day).DayNumber;
        return today < start.DayNumber || today >= end.DayNumber ? 0 : end.DayNumber - today;
    }

    private static TradeTerms Trade(JsonObject row, bool forward)
    {
        var terms = TradeTerms.Legacy();
        if (row.ContainsKey("years"))
        {
            if (row["years"] is not JsonValue v || !v.TryGetValue<int>(out terms.Years)) throw Bad("years");
        }
        if (row.ContainsKey("cuts"))
        {
            if (row["cuts"] is not JsonArray { Count: 2 } cuts) throw Bad("cuts");
            terms.CutA = Cut(cuts[forward ? 0 : 1]);
            terms.CutB = Cut(cuts[forward ? 1 : 0]);
        }
        terms.GoodsA = Basket(row, forward ? "goods_first" : "goods_second");
        terms.GoodsB = Basket(row, forward ? "goods_second" : "goods_first");
        if (terms.GoodsA.Length + terms.GoodsB.Length > 0 || row.ContainsKey("cuts")) terms.Preset = "";
        var error = TradeTerms.Sanitize(terms, 1, 2);
        if (error.Length > 0) throw new InvalidDataException(error);
        return terms;
    }

    private static float Cut(JsonNode node)
    {
        if (node is not JsonValue value || !value.TryGetValue<float>(out var cut) || !float.IsFinite(cut) || cut < 0 || cut > 1)
            throw Bad("cuts");
        var step = TradeTermsCatalog.Spec.CutStep;
        if (Math.Abs(MathF.Round(cut / step) * step - cut) > 1e-5f) throw Bad("cuts");
        return cut;
    }

    private static string[] Basket(JsonObject row, string name)
    {
        if (!row.ContainsKey(name)) return [];
        if (row[name] is not JsonArray list || list.Count > 64) throw Bad(name);
        return list.Select(item => item is JsonValue v && v.TryGetValue<string>(out var id) &&
            CommodityCatalog.TryParse(id, out var good) ? CommodityCatalog.IdOf(good) : throw Bad(name)).ToArray();
    }

    private static InvalidDataException Bad(string field) => new(Loc.Format("scenario.tie.invalid", field));
}
