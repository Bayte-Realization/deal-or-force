// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal sealed record Party(string Tag, string Name, string Parent = "", string Stance = "", string Path = "",
        string Overlord = "", int Index = -1, JsonObject Row = null)
    {
        internal int TruceDays => Row?["truce_days"] is JsonValue value && value.TryGetValue<int>(out var days)
            ? Math.Max(1, days) : 365;
        internal IEnumerable<string> Patrons => Row?["patrons"] is JsonArray list
            ? list.Select(Value).Where(tag => tag.Length > 0) : [];
    }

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
        var start = OpeningDate.DayNumber;
        var rows = new Dictionary<string, (JsonObject Row, string Path, int Index)>(StringComparer.Ordinal);
        foreach (var path in OrderedFiles("factions"))
        {
            if (ReadDocument(path)["factions"] is not JsonArray list) continue;
            for (int i = 0; i < list.Count; i++)
                if (list[i] is JsonObject row)
                {
                    var key = Value(row["id"]);
                    rows[key.Length > 0 ? key : Value(row["tag"]).ToLowerInvariant()] = (row, path, i);
                }
        }
        foreach (var (id, (row, path, index)) in rows)
        {
            var tag = Value(row["tag"]).ToUpperInvariant();
            if (tag.Length == 0) continue;
            if (HistoricalDate.TryParse(Value(row["date"]), out var appear) && appear.DayNumber > start) continue;
            var stance = row["co_belligerent_against"] is JsonArray { Count: > 0 } ? "ally" :
                row["relation"] is null ? "war" : Value(row["relation"]).ToLowerInvariant();
            yield return (id, new Party(tag, Value(row["name"]), Value(row["parent"]).ToUpperInvariant(), stance, path,
                Value(row["overlord"]).ToUpperInvariant(), index, row));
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

    // Keep imported histories readable and repairable. Only a new assignment or a
    // reversal can add a contested subject. Checking on file load would lock it in.
    private void CheckOverlord(string overlord, string subject, Link original = null, bool fromFaction = false)
    {
        if (original?.Row is JsonObject old && Same(Value(old["subject"]), subject)) return;
        var warning = OverlordWarning(overlord, subject, original, fromFaction);
        if (warning.Length > 0) throw new InvalidDataException(warning);
    }

    internal string OverlordWarning(string overlord, string subject, Link exclude, bool fromFaction = false)
    {
        string Message(string prior, string path) =>
            $"{prior} → {subject} · {overlord} → {subject}. " +
            Loc.Format("scenario.tie.overlord_conflict", Path.GetFileName(path));

        foreach (var link in LinkRows())
            if (link != exclude && link.Kind == LinkKind.Subject && link.Row is JsonObject row &&
                Same(Value(row["subject"]), subject)) return Message(Value(row["overlord"]), link.Path);
        if (fromFaction) return "";
        foreach (var (_, actor) in OpeningFactions())
            if (actor.Overlord.Length > 0 && Same(actor.Tag, subject)) return Message(actor.Overlord, actor.Path);
        return "";
    }

    internal static bool SetByFaction(Party pair, LinkKind kind) => pair is not null && kind switch
    {
        LinkKind.War or LinkKind.Truce => true,
        LinkKind.Alliance => pair.Stance != "peace",
        _ => pair.Stance == "war" && PeaceOnly(kind)
    };
}
