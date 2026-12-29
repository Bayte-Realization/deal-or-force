using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal static bool Named(LinkKind kind) => kind is LinkKind.Alliance or LinkKind.War or LinkKind.Organization;

    public string LinkText(string left, string right, LinkKind kind, Link link = null, string name = "")
    {
        if (link is null) return MakeRow(kind, PartnerTag(left), PartnerTag(right), name).ToJsonString();
        if (link.Kind != kind || !link.Covers(left, right)) throw StaleLink();
        return ScenarioJsonFields.RowText(CheckSource(link), Section(kind), link.Index).Row;
    }

    private static InvalidDataException StaleLink() => new(Loc.Get("scenario.tie.stale"));

    private string CheckSource(Link link)
    {
        if (!link.Editable) throw new InvalidDataException(Loc.Format("scenario.sheet.edit_raw_fmt", link.Path));
        if (!_documents.TryGetValue(link.Path, out var raw) || link.Row is null ||
            ReadDocument(link.Path)[Section(link.Kind)] is not JsonArray list ||
            link.Index < 0 || link.Index >= list.Count || !ReferenceEquals(link.Row, list[link.Index]))
            throw StaleLink();
        return raw;
    }

    // Applies one row only after validation. The caller must pass the original Link
    // so a changed list cannot silently redirect an edit to its next neighbour.
    public string WriteLink(string left, string right, LinkKind kind, string text, Link original = null)
    {
        var a = PartnerTag(left);
        var b = PartnerTag(right);
        CheckPair(a, b);
        if (SetByFaction(ParentTie(a, b), kind)) throw new InvalidDataException(Loc.Get("scenario.party.parent"));
        if (original is not null && (original.Kind != kind || !original.Covers(a, b))) throw StaleLink();
        var key = Section(kind);
        var row = JsonNode.Parse(text, documentOptions: GameDataLoader.ForgivingJson);
        if (!ValidRow(key, row) || !Matches(kind, row, a, b))
            throw new InvalidDataException(Loc.Format("scenario.tie.pair", a, b));
        CheckTerms(kind, row);
        if (kind == LinkKind.Alliance) CheckAllianceOpponents(row["members"].AsArray(), original);
        if (kind == LinkKind.Subject) CheckOverlord(Value(row["overlord"]), Value(row["subject"]), original);
        var archived = TruceDaysAtStart(kind, row) == 0;
        foreach (var other in Links(a, b))
        {
            if (other == original || !Conflicts(kind, row, other, archived)) continue;
            throw new InvalidDataException(Loc.Format("scenario.sheet.conflict_fmt", other.Path));
        }
        var path = original?.Path ?? LinkTarget(kind, row);
        var next = original is null
            ? ScenarioJsonFields.Append(_documents.GetValueOrDefault(path, "{\n}\n"), key, [row])
            : ScenarioJsonFields.ReplaceItem(CheckSource(original), key, original.Index, text);
        ValidateText(path, next);
        _documents[path] = next;
        return path;
    }

    // The selected pair may exclude both sides of another war. Check all opening wars in one pass.
    private void CheckAllianceOpponents(JsonArray roster, Link original)
    {
        if (roster.Count <= 2) return;
        var members = roster.Select(Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Check(string attacker, string defender)
        {
            if (!members.Contains(attacker) || !members.Contains(defender) || original?.Covers(attacker, defender) == true) return;
            throw new InvalidDataException($"{attacker} — {defender}. " + Loc.Get("scenario.tie.enemies"));
        }
        foreach (var link in LinkRows())
            if (link.Kind == LinkKind.War && link.Row is JsonObject war)
                Check(Value(war["attacker"]), Value(war["defender"]));
        foreach (var (_, actor) in OpeningFactions())
            if (actor.Stance == "war") Check(actor.Tag, actor.Parent);
    }

    private static bool PeaceOnly(LinkKind kind) =>
        kind is LinkKind.Pact or LinkKind.Alliance or LinkKind.Truce or LinkKind.Access or LinkKind.Trade or LinkKind.Subject;

    internal static bool Incompatible(LinkKind first, LinkKind second) =>
        first == LinkKind.War && PeaceOnly(second) || second == LinkKind.War && PeaceOnly(first) ||
        first == LinkKind.Trade && second == LinkKind.Embargo || second == LinkKind.Trade && first == LinkKind.Embargo;

    private static bool Conflicts(LinkKind kind, JsonNode row, Link other, bool archived)
    {
        if (archived || other.TruceDays == 0) return kind == other.Kind && JsonNode.DeepEquals(row, other.Row);
        if (other.Kind != kind) return Incompatible(kind, other.Kind);
        return kind switch
        {
            LinkKind.Guarantee or LinkKind.Embargo => EqualAt("by"),
            LinkKind.Access => EqualAt("host"),
            LinkKind.Sponsor => EqualAt("sponsor") && JsonNode.DeepEquals(row["war"], other.Row["war"]),
            LinkKind.Organization => EqualAt("name"),
            LinkKind.Arrangement => JsonNode.DeepEquals(row, other.Row),
            _ => true
        };

        bool EqualAt(string key) => string.Equals(Value(row[key]), Value(other.Row[key]), StringComparison.OrdinalIgnoreCase);
    }

    private void CheckTerms(LinkKind kind, JsonNode row)
    {
        if (row is not JsonObject fields) return;
        if (Named(kind)) Require(Filled(fields["name"]), "name");
        if (kind is LinkKind.Alliance or LinkKind.Organization)
        {
            CheckCountries(fields["members"], "members", 2);
            if (kind == LinkKind.Organization && fields.ContainsKey("charter"))
                Require(InternationalOrganizations.Charter(Value(fields["charter"])) is not null, "charter");
        }
        else if (kind == LinkKind.Guarantee) CheckCountries(fields["to"], "to", 1, Value(fields["by"]));
        else if (kind == LinkKind.Sponsor) CheckCountries(fields["war"], "war", 2);
        else if (kind == LinkKind.Subject) Require(SubjectCatalog.Knows(Value(fields["type"])), "type");
        else if (kind == LinkKind.Arrangement) Require(Value(fields["kind"]) is "lease" or "presence", "kind");
        CheckValues(kind, fields);
    }

    private static void Require(bool valid, string key)
    {
        if (!valid) throw new InvalidDataException(Loc.Format("scenario.tie.invalid", Loc.Get("scenario.tie." + key)));
    }

    private void CheckCountries(JsonNode node, string key, int minimum, string except = "")
    {
        Require(Tags(node, minimum), key);
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { except };
        foreach (var member in node.AsArray()) Require(all.Add(PartnerTag(Value(member))), key);
    }

    private static void CheckValues(LinkKind kind, JsonObject fields)
    {
        void Range(string key, float low, float high)
        {
            if (!fields.TryGetPropertyValue(key, out var value)) return;
            Require(Number(value) is { } n && n >= low && n <= high, key);
            if (ScenarioTieForm.IsInteger(key)) Require(value is JsonValue json && json.TryGetValue<int>(out _), key);
        }

        switch (kind)
        {
            case LinkKind.War:
                Range("front_share", 0, 1);
                foreach (var key in new[] { "memories", "claim", "occupied_subjects" })
                    if (fields.ContainsKey(key)) Require(Tags(fields[key], 0), key);
                break;
            case LinkKind.Rivalry: Range("opinion", -100, 0); break;
            case LinkKind.Friendship: Range("opinion", 0, 100); break;
            case LinkKind.Tension:
                Range("tension", 0, 100);
                Range("structural", 0, 100);
                if (fields.ContainsKey("grievance"))
                    Require(fields["grievance"] is JsonArray { Count: 2 } pair && pair.All(v => Number(v) is >= 0 and <= 100), "grievance");
                break;
            case LinkKind.Subject: Range("tenure_days", 0, 365000); break;
            case LinkKind.Arrangement:
                Range("rent", 0, float.MaxValue);
                Range("until", 0, 999999);
                break;
            case LinkKind.Sponsor:
                Range("level", 1, 3);
                Range("held_days", 0, 365000);
                break;
        }
    }

    public string DeleteLink(Link link, bool confirmWholeGroup = false)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.sheet.neutral_action"));
        if (link.Group && !confirmWholeGroup) throw new InvalidDataException(Loc.Get("scenario.tie.whole"));
        var next = ScenarioJsonFields.RemoveItem(CheckSource(link), Section(link.Kind), link.Index);
        ValidateText(link.Path, next);
        _documents[link.Path] = next;
        return link.Path;
    }

    public void RemoveMember(Link link, string country)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.sheet.neutral_action"));
        var source = CheckSource(link);
        var field = link.Kind == LinkKind.Guarantee ? "to" : "members";
        var min = field == "to" ? 1 : 2;
        if (!link.Group || link.Row[field] is not JsonArray list || list.Count <= min)
            throw new InvalidDataException(Loc.Get("scenario.tie.whole"));
        var index = list.Select(Value).ToList().FindIndex(tag => Same(tag, country));
        if (index < 0) throw StaleLink();
        var kind = Section(link.Kind);
        var raw = ScenarioJsonFields.RowText(source, kind, link.Index).Row;
        var patched = ScenarioJsonFields.RemoveItem(raw, field, index);
        var next = ScenarioJsonFields.ReplaceItem(source, kind, link.Index, patched);
        ValidateText(link.Path, next);
        _documents[link.Path] = next;
    }
}
