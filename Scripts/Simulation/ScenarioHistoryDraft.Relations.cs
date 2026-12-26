using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    public enum LinkKind { Pact, Alliance, War }
    public sealed record Link(LinkKind Kind, string Path, int Index, bool Group);

    internal static string Section(LinkKind kind) => kind switch
    {
        LinkKind.Pact => "pacts",
        LinkKind.Alliance => "alliances",
        LinkKind.War => "opening_wars",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Category(LinkKind kind) => kind == LinkKind.War ? "conflicts" : "diplomacy";

    private IEnumerable<string> LinkFiles(LinkKind kind) =>
        OrderedFiles(Category(kind)).Where(path => ReadDocument(path).ContainsKey(Section(kind)));

    private static JsonArray Members(LinkKind kind, JsonNode row)
    {
        if (kind == LinkKind.Pact) return row as JsonArray;
        if (row is not JsonObject record) return null;
        return kind == LinkKind.Alliance ? record["members"] as JsonArray
            : new JsonArray(Value(record["attacker"]), Value(record["defender"]));
    }

    private static bool Includes(JsonArray members, string tag) =>
        members.Any(item => string.Equals(Value(item), tag, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<Link> Links(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) yield break;
        foreach (var kind in Enum.GetValues<LinkKind>())
        foreach (var path in LinkFiles(kind))
            foreach (var link in Matching(kind, path, left, right))
                yield return link;
    }

    private IEnumerable<Link> Matching(LinkKind kind, string path, string left, string right)
    {
        if (ReadDocument(path)[Section(kind)] is not JsonArray list)
            throw new InvalidDataException(Loc.Format("scenario.sheet.repair_fmt", path));
        for (var index = 0; index < list.Count; index++)
        {
            var members = Members(kind, list[index]);
            if (members is null || !Includes(members, left) || !Includes(members, right)) continue;
            yield return new(kind, path, index, members.Count > 2);
        }
    }

    private void CheckPair(string a, string b)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.sheet.neutral_action"));
        if (a == b) throw new InvalidDataException(Loc.Get("scenario.sheet.same_tag"));
    }

    private string LinkTarget(LinkKind kind)
    {
        var path = LinkFiles(kind).FirstOrDefault(name => !StructuredData.IsYaml(name));
        if (path is not null) return path;
        var target = ScenarioHistorySource.Relative(Id, Category(kind) + "/zz_workshop.json");
        var existing = OrderedFiles(Category(kind)).FirstOrDefault(p => SameStem(p, target));
        if (existing is not null && StructuredData.IsYaml(existing))
            throw new InvalidDataException(Loc.Format("scenario.sheet.edit_raw_fmt", existing));
        return existing ?? target;
    }

    public string AddLink(string left, string right, LinkKind kind, string name = "")
    {
        var a = Tag(left);
        var b = Tag(right);
        CheckPair(a, b);
        foreach (var other in Links(a, b))
            if (other.Kind == kind || other.Kind == LinkKind.War || kind == LinkKind.War)
                throw new InvalidDataException(Loc.Format("scenario.sheet.conflict_fmt", other.Path));
        var target = LinkTarget(kind);
        var text = _documents.GetValueOrDefault(target, "{\n}\n");
        var row = MakeRow(kind, a, b, name);
        var next = ScenarioJsonFields.Append(text, Section(kind), [row]);
        ValidateText(target, next);
        _documents[target] = next;
        return target;
    }

    private static JsonNode MakeRow(LinkKind kind, string a, string b, string name)
    {
        if (kind == LinkKind.Pact) return new JsonArray(a, b);
        var title = string.IsNullOrWhiteSpace(name) ? $"{a} — {b}" : name.Trim();
        if (kind == LinkKind.Alliance)
            return new JsonObject { ["name"] = title, ["members"] = new JsonArray(a, b) };
        return new JsonObject { ["name"] = title, ["attacker"] = a, ["defender"] = b, ["justification"] = "scenario" };
    }

    public string RemoveLink(string left, string right, LinkKind kind)
    {
        var a = Tag(left);
        var b = Tag(right);
        CheckPair(a, b);
        var matches = Links(a, b).Where(link => link.Kind == kind).ToArray();
        if (matches.Length == 0) throw new InvalidDataException(Loc.Get("scenario.sheet.no_link"));
        var link = matches[0];
        if (link.Group || matches.Length > 1 || StructuredData.IsYaml(link.Path))
            throw new InvalidDataException(Loc.Format("scenario.sheet.edit_raw_fmt", link.Path));
        var next = ScenarioJsonFields.RemoveItem(_documents[link.Path], Section(kind), link.Index);
        ValidateText(link.Path, next);
        _documents[link.Path] = next;
        return link.Path;
    }
}
