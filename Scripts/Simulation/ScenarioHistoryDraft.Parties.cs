// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal sealed record Party(string Tag, string Name, string Parent = "", string Stance = "", string Path = "");

    // Do not add these to Countries. They are founded only once the map exists.
    // The border painter and country figures must still use the original roster.
    internal IEnumerable<Party> AdditionalParties()
    {
        var seen = Countries.Select(item => item.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, party) in OpeningFactions())
        {
            if (!seen.Add(party.Tag)) continue;
            present.Add(id);
            yield return party;
        }
        foreach (var item in MovementCatalog.All)
        {
            if (!item.StartActive || item.Template || string.IsNullOrWhiteSpace(item.Tag)) continue;
            if (item.Worlds.Count > 0 && !item.Worlds.Contains(IdentityFolder, StringComparer.OrdinalIgnoreCase)) continue;
            if (present.Contains(item.TerritorialFaction) || !seen.Add(item.Tag)) continue;
            yield return new Party(item.Tag, item.Name);
        }
    }

    private IEnumerable<(string Id, Party Actor)> OpeningFactions()
    {
        if (!_source.Flags.GetValueOrDefault(ScenarioWorld.SeedsFactions, true)) yield break;
        var start = _source.TryResolveStartDate(out var date, out _) ? date.DayNumber : new HistoricalDate(2024, 1, 1).DayNumber;
        var rows = new Dictionary<string, (JsonObject Row, string Path)>(StringComparer.Ordinal);
        foreach (var path in OrderedFiles("factions"))
        {
            if (ReadDocument(path)["factions"] is not JsonArray list) continue;
            foreach (var row in list.OfType<JsonObject>())
                rows[Value(row["id"] ?? row["tag"])] = (row, path);
        }
        foreach (var (id, (row, path)) in rows)
        {
            var tag = Value(row["tag"]).ToUpperInvariant();
            if (tag.Length == 0) continue;
            if (HistoricalDate.TryParse(Value(row["date"]), out var appear) && appear.DayNumber > start) continue;
            var stance = row["co_belligerent_against"] is JsonArray { Count: > 0 } ? "ally" :
                row["relation"] is null ? "war" : Value(row["relation"]).ToLowerInvariant();
            yield return (id, new Party(tag, Value(row["name"]), Value(row["parent"]).ToUpperInvariant(), stance, path));
        }
    }

    private string PartnerTag(string input)
    {
        var tag = input?.Trim();
        return Countries.FirstOrDefault(c => Same(c.Tag, tag)).Tag
            ?? AdditionalParties().FirstOrDefault(p => Same(p.Tag, tag))?.Tag
            ?? throw new InvalidDataException(Loc.Get("scenario.sheet.unknown"));
    }

    internal Party ParentTie(string a, string b) => OpeningFactions().Select(pair => pair.Actor)
        .FirstOrDefault(p => Same(a, p.Tag) && Same(b, p.Parent) || Same(b, p.Tag) && Same(a, p.Parent));

    internal static bool SetByFaction(Party pair, LinkKind kind) => pair is not null && kind switch
    {
        LinkKind.War or LinkKind.Truce => true,
        LinkKind.Alliance => pair.Stance != "peace",
        _ => pair.Stance == "war" && PeaceOnly(kind)
    };
}
