using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    // One index per unchanged source. Moving between partners reuses it. A raw edit
    // invalidates only that document, even if its JSON array now has a different order.
    private readonly Dictionary<string, (string Source, Link[] Rows)> _ties = new(StringComparer.Ordinal);

    public sealed class Link
    {
        public LinkKind Kind { get; }
        public string Path { get; }
        public int Index { get; }
        public bool Group => _members.Length > 2 || Kind == LinkKind.Organization;
        internal JsonNode Row { get; }
        public string Name => Row is JsonObject entry ? Value(entry["name"]) : "";
        public bool Editable => !StructuredData.IsYaml(Path);
        // A dated row outside the opening is still editable history.
        internal int? TruceDays { get; }
        private readonly string[] _members;

        internal Link(LinkKind kind, string path, int index, JsonNode row, int? truceDays)
        {
            Kind = kind;
            Path = path;
            Index = index;
            Row = row;
            TruceDays = truceDays;
            _members = Participants(kind, row);
        }

        public string Partner(string actor)
        {
            var index = Array.FindIndex(_members, tag => Same(tag, actor));
            if (index < 0 || _members.Length < 2) return "";
            return _members[index == 0 ? 1 : 0];
        }

        internal bool Covers(string first, string second) => PartiesMatch(Kind, _members, first, second);
    }

    private static bool Same(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    private static string[] Participants(LinkKind kind, JsonNode row)
    {
        if (row is JsonArray pair) return pair.Select(Value).ToArray();
        if (row is not JsonObject record) return [];
        var (a, b) = Roles(kind);
        if (a is not null) return [Value(record[a]), Value(record[b])];
        if (kind == LinkKind.Guarantee && record["to"] is JsonArray targets)
            return [Value(record["by"]), .. targets.Select(Value)];
        var key = kind is LinkKind.Alliance or LinkKind.Organization ? "members" :
            kind == LinkKind.Truce && record.ContainsKey("parties") ? "parties" : "between";
        return record[key] is JsonArray parties ? parties.Select(Value).ToArray() : [];
    }

    private static bool PartiesMatch(LinkKind kind, string[] tags, string a, string b)
    {
        if (tags.Length < 2 || Same(a, b)) return false;
        // A guarantor connects to every protected country. Two recipients have no mutual obligation.
        if (kind == LinkKind.Guarantee && !Same(tags[0], a) && !Same(tags[0], b)) return false;
        return tags.Contains(a, StringComparer.OrdinalIgnoreCase) && tags.Contains(b, StringComparer.OrdinalIgnoreCase);
    }

    private static bool Matches(LinkKind kind, JsonNode row, string left, string right) =>
        PartiesMatch(kind, Participants(kind, row), left, right);

    public IEnumerable<Link> Links(string left, string right) =>
        LinkRows().Where(link => link.Covers(left, right));

    public IEnumerable<Link> LinksFor(string tag) => LinkRows().Where(link => link.Partner(tag).Length > 0);

    internal bool HistoryOnlyTruce(string left, string right) => Links(left, right)
        .Any(link => link.Kind == LinkKind.War || link.Kind == LinkKind.Truce && link.TruceDays != 0);

    private IEnumerable<Link> LinkRows()
    {
        foreach (var category in new[] { "diplomacy", "conflicts", "factions" })
        foreach (var path in OrderedFiles(category))
        {
            var raw = Text(path);
            if (!_ties.TryGetValue(path, out var saved) || !ReferenceEquals(saved.Source, raw))
                _ties[path] = saved = (raw, ParseRows(category, path).ToArray());
            foreach (var entry in saved.Rows) yield return entry;
        }
    }

    internal HistoricalDate OpeningDate => _source.TryResolveStartDate(out var day, out _) ? day : new(2024, 1, 1);

    private int? TruceDaysAtStart(LinkKind kind, JsonNode row)
    {
        if (kind != LinkKind.Truce || row is not JsonObject treaty) return null;
        var start = OpeningDate;
        // A bad imported period must still be selectable for repair. WriteLink
        // validates any proposed replacement strictly before it reaches this step.
        try { return OpeningTreaties.Days(treaty, new GameDate(start.Year, start.Month, start.Day)); }
        catch (InvalidDataException) { return null; }
    }

    private IEnumerable<Link> ParseRows(string category, string path)
    {
        var document = ReadDocument(path);
        foreach (var kind in Enum.GetValues<LinkKind>())
        {
            if (!document.TryGetPropertyValue(Section(kind), out var node)) continue;
            if (!Supports(category, kind, document)) continue;
            if (node is not JsonArray list) throw new InvalidDataException(Loc.Format("scenario.sheet.repair_fmt", path));
            for (int i = 0; i < list.Count; i++)
                if (list[i] is { } row) yield return new Link(kind, path, i, row, TruceDaysAtStart(kind, row));
        }
    }

    private static bool Supports(string category, LinkKind kind, JsonObject document)
    {
        if (category == Category(kind)) return true;
        if (category == "factions" && kind is LinkKind.Sponsor or LinkKind.Tension) return true;
        return kind == LinkKind.Truce && category is "conflicts" or "factions" &&
            (!document.ContainsKey("wars") || document.ContainsKey("opening_wars"));
    }
}
