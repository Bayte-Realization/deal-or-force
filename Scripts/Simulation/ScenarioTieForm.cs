using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

namespace DealOrForce.Simulation;

/// <summary>Edits only fields the author changed. Leave missing optional properties absent.</summary>
public sealed class ScenarioTieForm
{
    private static readonly Dictionary<Kind, string[]> Keys = new()
    {
        [Kind.Alliance] = ["name", "members"],
        [Kind.Organization] = ["name", "members", "charter", "doctrine"],
        [Kind.War] = ["name", "justification", "front_share", "claim", "memories", "occupied_subjects"],
        [Kind.Friendship] = ["opinion", "why"],
        [Kind.Rivalry] = ["opinion", "why"],
        [Kind.Tension] = ["tension", "structural", "grievance"],
        [Kind.Guarantee] = ["to"],
        [Kind.Subject] = ["type", "tenure_days"],
        [Kind.Sponsor] = ["war", "level", "held_days"],
        [Kind.Truce] = ["days"],
        [Kind.Trade] = ["years", "cuts", "goods_first", "goods_second"]
    };

    private readonly string _original;
    private readonly JsonObject _source;
    private readonly bool _newTruce;
    private readonly (string First, string Second) _roles;
    public readonly Kind Type;
    public bool CanReverse => _roles.First is not null;
    public readonly string First, Second;
    public readonly string[] Fields;

    public ScenarioTieForm(string text, Kind kind, string a, string b) : this(text, kind, a, b, false) { }

    internal ScenarioTieForm(string text, Kind kind, string a, string b, bool creating)
    {
        _original = text;
        Type = kind;
        _source = kind == Kind.Pact ? new JsonObject() : ScenarioJsonFields.Object(text);
        _roles = ScenarioHistoryDraft.Roles(kind);
        (Fields, _newTruce) = EditableFields(creating);
        (First, Second) = WrittenOrder(a, b);
    }

    private (string[] Fields, bool NewTruce) EditableFields(bool creating)
    {
        if (Type == Kind.Arrangement)
        {
            var region = _source.ContainsKey("regions") ? "regions" : "region";
            return (["kind", region, "until", "rent", "purpose"], false);
        }
        if (Type == Kind.Truce)
        {
            if (_source.ContainsKey("parties")) return (["name", "start_date", "end_date"], false);
            if (creating) return (["days", "name", "start_date", "end_date"], true);
        }
        return (Keys.GetValueOrDefault(Type) ?? [], false);
    }

    private (string, string) WrittenOrder(string a, string b)
    {
        if (CanReverse) return (_source[_roles.First]!.ToString(), _source[_roles.Second]!.ToString());
        if ((_source["between"] ?? _source["parties"]) is JsonArray { Count: 2 } pair) return (pair[0]!.ToString(), pair[1]!.ToString());
        if (Type == Kind.Guarantee && string.Equals(_source["by"]?.ToString(), b, StringComparison.OrdinalIgnoreCase))
            return (b, a);
        return (a, b);
    }

    internal static bool IsPair(string key) => key is "cuts" or "grievance";
    internal static bool IsList(string key) =>
        key is "members" or "to" or "war" or "regions" or "memories" or "claim" or "occupied_subjects" or "goods_first" or "goods_second";
    internal static bool IsInteger(string key) => key is "days" or "years" or "level" or "held_days" or "tenure_days" or "until";
    internal static bool IsDecimal(string key) => key is "opinion" or "structural" or "tension" or "rent" or "front_share";

    public string Display(string key)
    {
        if (_source[key] is not JsonArray list) return _source[key]?.ToString() ?? "";
        return string.Join(IsPair(key) ? " / " : ", ", list.Select(v => v?.ToString() ?? ""));
    }

    public string Edit(IReadOnlyDictionary<string, string> values, bool reverse)
    {
        if (_newTruce && CalendarTruce(values) is { } dated) return dated;
        var edits = new JsonObject();
        if (reverse && CanReverse)
        {
            edits[_roles.First] = Second;
            edits[_roles.Second] = First;
        }
        CollectChanges(values, edits);
        return edits.Count == 0 ? _original : ScenarioJsonFields.Set(_original, edits);
    }

    private void CollectChanges(IReadOnlyDictionary<string, string> values, JsonObject edits)
    {
        foreach (var key in Fields)
        {
            if (!values.TryGetValue(key, out var value)) continue;
            var current = Display(key);
            var text = value.Trim();
            if (current != text) edits[key] = Parse(key, text);
        }
    }

    private string CalendarTruce(IReadOnlyDictionary<string, string> values)
    {
        string Text(string key) => values.GetValueOrDefault(key)?.Trim() ?? "";
        var start = Text("start_date");
        var end = Text("end_date");
        if (start.Length == 0 && end.Length == 0) return null;
        if (Text("days") is { Length: > 0 } days && days != Display("days"))
            throw new InvalidDataException(Loc.Get("scenario.tie.choose_duration"));
        var (from, until) = Period(start, end);
        var row = new JsonObject();
        if (Text("name") is { Length: > 0 } name) row["name"] = name;
        row["parties"] = new JsonArray(First, Second);
        row["start_date"] = from.ToString();
        row["end_date"] = until.ToString();
        return row.ToJsonString();
    }

    private static (HistoricalDate From, HistoricalDate Until) Period(string start, string end)
    {
        if (HistoricalDate.TryParse(start, out var first) && HistoricalDate.TryParse(end, out var last))
            if (first.DayNumber < last.DayNumber) return (first, last);
        throw new InvalidDataException(Loc.Get("scenario.tie.invalid_period"));
    }

    private static JsonNode Parse(string key, string text)
    {
        InvalidDataException Bad() => new(Loc.Format("scenario.tie.invalid", Loc.Get("scenario.tie." + key)));
        float Real(string value) =>
            float.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
            float.IsFinite(n) ? n : throw Bad();

        if (IsPair(key))
        {
            var pair = text.Split('/', StringSplitOptions.TrimEntries);
            if (pair.Length != 2) throw Bad();
            return new JsonArray(Real(pair[0]), Real(pair[1]));
        }
        if (IsList(key))
        {
            var items = text.Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new JsonArray(items.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());
        }
        if (IsDecimal(key)) return Real(text);
        if (!IsInteger(key)) return text;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : throw Bad();
    }
}
