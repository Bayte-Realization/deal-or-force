using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    public enum LinkKind
    {
        Pact, Alliance, War, Friendship, Rivalry, Tension, Guarantee, Subject, Organization,
        Arrangement, Sponsor, Truce, Trade, Access, Embargo
    }

    private sealed record LinkRule(string Section, string First = null, string Second = null, string Category = "diplomacy");

    private static readonly Dictionary<LinkKind, LinkRule> LinkRules = new()
    {
        [LinkKind.Pact] = new("pacts"),
        [LinkKind.Alliance] = new("alliances"),
        [LinkKind.War] = new("opening_wars", "attacker", "defender", "conflicts"),
        [LinkKind.Friendship] = new("friendships"),
        [LinkKind.Rivalry] = new("rivalries"),
        [LinkKind.Tension] = new("tensions", Category: "conflicts"),
        [LinkKind.Guarantee] = new("guarantees"),
        [LinkKind.Subject] = new("subjects", "overlord", "subject"),
        [LinkKind.Organization] = new("organizations"),
        [LinkKind.Arrangement] = new("arrangements", "owner", "holder"),
        [LinkKind.Sponsor] = new("sponsorships", "sponsor", "client", "conflicts"),
        [LinkKind.Truce] = new("truces"),
        [LinkKind.Trade] = new("trade_agreements"),
        [LinkKind.Access] = new("military_access", "host", "guest"),
        [LinkKind.Embargo] = new("embargoes", "by", "against")
    };

    internal static string Section(LinkKind kind) => LinkRules[kind].Section;
    private static string Category(LinkKind kind) => LinkRules[kind].Category;
    internal static (string First, string Second) Roles(LinkKind kind) => (LinkRules[kind].First, LinkRules[kind].Second);

    private IEnumerable<string> LinkFiles(LinkKind kind) =>
        OrderedFiles(Category(kind)).Where(path => ReadDocument(path).ContainsKey(Section(kind)));

    private void CheckPair(string a, string b)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.sheet.neutral_action"));
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Get("scenario.sheet.same_tag"));
    }

    private string LinkTarget(LinkKind kind, JsonNode row)
    {
        // Keep calendar settlements beside the opening wars, never in the research seed.
        if (kind == LinkKind.Truce && row["parties"] is JsonArray)
        {
            var history = OrderedFiles("conflicts").FirstOrDefault(name => !StructuredData.IsYaml(name) &&
                ReadDocument(name)["opening_wars"] is JsonArray);
            if (history is not null) return history;
        }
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
        var a = PartnerTag(left);
        var b = PartnerTag(right);
        return WriteLink(a, b, kind, MakeRow(kind, a, b, name).ToJsonString());
    }

    private static JsonNode MakeRow(LinkKind kind, string a, string b, string name)
    {
        if (kind == LinkKind.Pact) return new JsonArray(a, b);
        var title = string.IsNullOrWhiteSpace(name) ? $"{a} — {b}" : name.Trim();
        var (first, second) = Roles(kind);
        var row = first is not null ? new JsonObject { [first] = a, [second] = b } : new JsonObject();
        switch (kind)
        {
            case LinkKind.War:
                row["name"] = title;
                row["justification"] = "scenario";
                break;
            case LinkKind.Alliance:
            case LinkKind.Organization:
                row["name"] = title;
                row["members"] = new JsonArray(a, b);
                if (kind == LinkKind.Organization) row["charter"] = "cooperation";
                break;
            case LinkKind.Guarantee: row["by"] = a; row["to"] = new JsonArray(b); break;
            case LinkKind.Subject: row["type"] = "associated_state"; break;
            case LinkKind.Arrangement: row["kind"] = "lease"; row["region"] = ""; break;
            case LinkKind.Sponsor: row["war"] = new JsonArray(b, ""); row["level"] = 1; break;
            case LinkKind.Access:
            case LinkKind.Embargo: break;
            default:
                row["between"] = new JsonArray(a, b);
                if (kind == LinkKind.Friendship) row["opinion"] = 30;
                if (kind == LinkKind.Rivalry) row["opinion"] = -45;
                if (kind == LinkKind.Tension) row["tension"] = 25;
                if (kind == LinkKind.Truce) row["days"] = 365;
                if (kind == LinkKind.Trade) row["years"] = 0;
                break;
        }
        return row;
    }

    public string RemoveLink(string left, string right, LinkKind kind)
    {
        var a = PartnerTag(left);
        var b = PartnerTag(right);
        CheckPair(a, b);
        var matches = Links(a, b).Where(link => link.Kind == kind).ToArray();
        if (matches.Length == 0) throw new InvalidDataException(Loc.Get("scenario.sheet.no_link"));
        var link = matches[0];
        if (link.Group || matches.Length > 1 || StructuredData.IsYaml(link.Path))
            throw new InvalidDataException(Loc.Format("scenario.sheet.edit_raw_fmt", link.Path));
        return DeleteLink(link);
    }
}
