// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Render the fact in the language selected now and the era in which it was reported.</summary>
internal static class SituationStory
{
    internal static bool IsSituation(ChronicleEntry entry) =>
        entry.Kind?.StartsWith("world_situation_", StringComparison.Ordinal) == true;

    internal static string Title(Campaign c, ChronicleEntry entry)
    {
        var stored = entry.Subject ?? "";
        if (Loc.Has(stored)) return SituationEra.Text(entry.Date.Year, stored);
        var key = OldTitle(stored) ?? TitleOnDay(c, entry);
        return string.IsNullOrEmpty(key) ? stored : SituationEra.Text(entry.Date.Year, key);
    }

    // Previous versions wrote a translated caption. Never open a phone's other language packs
    // just to reverse the lookup. A unique dated record can identify a caption in an unloaded one.
    private static string OldTitle(string stored)
    {
        if (stored.Length == 0) return null;
        var tables = Loc.LoadedNameTables();
        foreach (var def in WorldSituationCatalog.All)
            if (Translated(tables, def.NameKey, stored)) return def.NameKey;
        return null;
    }

    private static bool Translated(System.Collections.Generic.IReadOnlyDictionary<string, string>[] tables, string key, string stored)
    {
        foreach (var table in tables)
            if (table.TryGetValue(key, out var text) && text == stored) return true;
        return false;
    }

    private static string TitleOnDay(Campaign c, ChronicleEntry entry)
    {
        if (c == null) return null;
        string key = null;
        foreach (var item in c.WorldSituations)
        {
            if (!Matches(item, entry)) continue;
            if (key != null) return null;
            key = Topic(item);
        }
        return key;
    }

    private static string Topic(WorldSituationInstance item) => WorldSituationCatalog.Find(item.DefinitionId)?.NameKey;

    private static bool Matches(WorldSituationInstance item, ChronicleEntry entry) => entry.Kind switch
    {
        "world_situation_started" => item.StartedDay == entry.Day,
        "world_situation_summit_convened" => item.SummitHostId == entry.ActorId && ActiveOn(item, entry.Day),
        _ => item.ResolvedDay == entry.Day && Result(item.Outcome) == entry.Kind
    };

    private static bool ActiveOn(WorldSituationInstance item, int day) =>
        item.StartedDay <= day && (item.ResolvedDay < 0 || day <= item.ResolvedDay);

    private static string Result(SituationOutcome outcome) => outcome switch
    {
        SituationOutcome.StabilizedConsensus => "world_situation_resolved_consensus",
        SituationOutcome.CrisisEscalation => "world_situation_resolved_escalation",
        SituationOutcome.FracturedMultipolarity => "world_situation_resolved_multipolar",
        _ => ""
    };
}
