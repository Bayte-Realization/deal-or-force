using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Simulation.Eras;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public int OpeningSubjectTenureDays { get; set; } = 3650;
    public float HistoricalPioneerCost { get; set; } = 2f;
    public float HistoricalAdoptionShare { get; set; } = .2f;
    public float HistoricalCatchUpDiscount { get; set; } = .20f;
    // Absent in older saves and in scenarios that keep world-only pricing.
    public float HistoricalStageCatchUpBonus { get; set; }
}

public sealed partial class LateModernEra
{
    // Windows from ERAS_AND_CHARACTERS_DESIGN_RU. The world may open a
    // frontier. Only a country's own research unlocks its technologies.
    private static readonly Gate[] HistoricalStages =
    {
        new("confessional", 1619, 1619, 1, 0, 0),
        new("absolutism", 1650, 1720, 1820, 2, Signals),
        new("revolutions", 1770, 1815, 1820, 2, Signals),
        new("industrial", 1820, 1875, 1820, 2, Signals),
        new("imperialism", 1870, 1905, 1456, 2, Signals),
        new("total_war", 1905, 1925, 1092, 2, Signals),
        new("cold_war", 1940, 1960, 1092, 2, Signals),
        new("late_cold_war", 1970, 1986, 728, 2, Signals),
        new("globalisation", 1988, 2005, 728, 2, Signals),
        new("multipolar", 2005, 2020, 728, 2, Signals)
    };

    private static readonly (string Key, float Literacy, float Trade)[] Milestones =
    {
        ("estates_fiscal_compact", .16f, .08f),
        ("royal_academies_of_science", .20f, .10f),
        ("steam_power", .25f, .12f),
        ("railways", .30f, .15f),
        ("electrification", .38f, .18f),
        ("broadcast_radio_networks", .50f, .20f),
        ("transistor", .65f, .22f),
        ("personal_computing", .78f, .25f),
        ("world_wide_web", .85f, .30f)
    };

    private static int HistoricalStart(Campaign c)
    {
        if (c.ScenarioMeta?.EraSet != EraSets.DefaultSetId ||
            c.ScenarioFlags?.Contains(ScenarioWorld.AuthoritativeProvinces) != true) return -1;
        return Array.FindIndex(HistoricalStages, g => g.Id == c.ScenarioMeta.Era);
    }

    private ulong ObserveHistorical(Campaign c)
    {
        // Do not bank transient booms from centuries before the transition.
        int next = Clock.Index + 1;
        if (c.Date.Year < HistoricalStages[next].From - 5) return 0;
        var milestone = Milestones[Clock.Index];
        double population = 0, literate = 0, output = 0, adoption = 0;
        int countries = 0;
        foreach (var n in c.Nations)
        {
            if (n.Landless || n.Population <= 0 || n.Movement is not null) continue;
            population += n.Population;
            literate += n.Literacy * (double)n.Population;
            if (n.Gdp <= 0) continue;
            countries++;
            output += n.Gdp;
            if (n.HasTechnology(milestone.Key)) adoption += n.Gdp;
        }
        if (countries < 2) return 0;
        ulong signs = adoption >= Math.Clamp(c.Defines.HistoricalAdoptionShare, .01f, 1f) * output ? Technology : 0;
        if (literate >= milestone.Literacy * population) signs |= Society;
        int needed = (int)Math.Ceiling(countries * milestone.Trade);
        foreach (var pact in c.Relations.Values)
        {
            if (!pact.TradeAgreement || pact.Stance == DiplomaticStance.AtWar ||
                pact.EmbargoBy(pact.A) || pact.EmbargoBy(pact.B)) continue;
            if (--needed == 0) return signs | Commerce;
        }
        return signs;
    }

    private static int StageOf(TechnologyDefinition technology)
    {
        // Contemporary catalogue entries lack a historical marker. A mod
        // can opt an invention into any earlier layer by specifying "era".
        if (technology.Era.Length > 0)
            for (int i = 0; i < HistoricalStages.Length; i++)
                if (HistoricalStages[i].Id == technology.Era) return i;
        return 7;
    }

    internal string ResearchOpens(TechnologyDefinition technology)
    {
        int stage = StageOf(technology);
        // Pioneers may start the next generation early, at a premium.
        int opens = technology.Era.Length == 0 ? stage : Math.Max(0, stage - 1);
        return opens > Clock.Index ? HistoricalStages[opens].Id : null;
    }

    // Explicit, weighted markers only. Unlabelled contemporary or modded
    // technologies must never count towards a country's historical stage.
    private sealed class StageMarkers
    {
        internal readonly List<TechnologyDefinition>[] ByStage = new List<TechnologyDefinition>[HistoricalStages.Length];
        internal readonly long[] Totals = new long[HistoricalStages.Length];
        internal readonly int Revision = TechnologyCatalog.Revision;

        internal StageMarkers()
        {
            foreach (var item in TechnologyCatalog.All)
            {
                if (item.StageWeight <= 0) continue;
                int stage = Array.FindIndex(HistoricalStages, g => g.Id == item.Era);
                if (stage <= 0) continue;
                (ByStage[stage] ??= new()).Add(item);
                Totals[stage] += item.StageWeight;
            }
        }
    }

    [ThreadStatic] private static StageMarkers _markers;

    // The highest demonstrated stage is derived from the saved discoveries.
    // No calendar tick can promote a country, and specialised routes need
    // not follow a particular branch through every earlier generation.
    private static long StageScore(Nation nation, int stage)
    {
        if (_markers is null || _markers.Revision != TechnologyCatalog.Revision) _markers = new();
        if (_markers.ByStage[stage] is not { } items) return 0;
        long score = 0;
        foreach (var item in items)
            if (nation.HasTechnology(item.Id)) score += item.StageWeight;
        return score;
    }

    internal static int NationalStage(Nation nation)
    {
        if (nation is null || nation.Technologies.Count == 0) return 0;
        for (int i = HistoricalStages.Length - 1; i > 0; --i)
        {
            var score = StageScore(nation, i);
            if (score > 0 && score * 2 >= _markers.Totals[i]) return i;
        }
        return 0;
    }

    internal static (long Known, long Required) MarkerProgress(Nation nation, TechnologyDefinition project)
    {
        int stage = StageOf(project);
        if (stage <= 0 || project.StageWeight <= 0 || project.Era != StageId(stage)) return default;
        var known = StageScore(nation, stage);
        return (known, (_markers.Totals[stage] + 1) / 2);
    }

    internal static int StageCount => HistoricalStages.Length;
    internal static string StageId(int stage) => HistoricalStages[stage].Id;

    // Preflight can inspect the clock's actual order without loading a scenario or changing its catalogs.
    internal static ReadOnlySpan<Gate> BuiltInStages(string setId)
    {
        if (string.Equals(setId, EraSets.DefaultSetId, StringComparison.OrdinalIgnoreCase)) return HistoricalStages;
        if (string.Equals(setId, SetId, StringComparison.OrdinalIgnoreCase)) return Stages;
        return default;
    }

    internal float ResearchFactor(TechnologyDefinition technology, Defines rules, Nation buyer)
    {
        int target = StageOf(technology), gap = target - Clock.Index;
        if (gap > 0) return Math.Clamp(rules.HistoricalPioneerCost, 1f, 10f);
        float factor = gap < 0 ? 1f + gap * M.Clamp01(rules.HistoricalCatchUpDiscount) : 1f;
        // Help only the next national step within the world frontier. Do not
        // subsidise pioneering or unlock a single prerequisite for free.
        if (target > 0 && rules.HistoricalStageCatchUpBonus > 0 && technology.Era == HistoricalStages[target].Id &&
            target == NationalStage(buyer) + 1)
            factor *= 1f - M.Clamp01(rules.HistoricalStageCatchUpBonus);
        return MathF.Max(.35f, factor);
    }

    internal static void SeedKnowledge(Campaign c)
    {
        if (c.HistoricalEra is not { Continuous: true } era) return;
        // Scenario content is layered in manifest order. A later list replaces
        // that tag only. An empty list keeps the basics, null restores defaults.
        var overrides = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in GameDataLoader.DataDocuments("common", "starting_technologies"))
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                ScenarioCatalog.LastWorldErrors.Add("starting_technologies: expected a country table.");
                continue;
            }
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                if (entry.Value.ValueKind == JsonValueKind.Null) { overrides.Remove(entry.Name); continue; }
                if (entry.Value.ValueKind != JsonValueKind.Array)
                {
                    ScenarioCatalog.LastWorldErrors.Add($"starting_technologies/{entry.Name}: expected an array.");
                    continue;
                }
                var ids = new List<string>();
                foreach (var value in entry.Value.EnumerateArray())
                {
                    if (value.ValueKind == JsonValueKind.String && TechnologyCatalog.Of(value.GetString()) is { } technology)
                        ids.Add(technology.Id);
                    else ScenarioCatalog.LastWorldErrors.Add($"starting_technologies/{entry.Name}: unknown technology '{value}'.");
                }
                overrides[entry.Name] = ids;
            }
        }
        foreach (var n in c.Nations)
        {
            if (n.Population <= 0 || n.Movement is not null) continue;
            SeedNationalKnowledge(n, era.Clock.Index, overrides.GetValueOrDefault(n.Tag));
        }
    }

    // Applied once, before the economy is seeded. Loading a save or crossing
    // the same date in a different campaign never replays the bookmark.
    internal static void SeedNationalKnowledge(Nation n, int stage, IReadOnlyList<string> authored)
    {
        var known = new HashSet<string>(n.Technologies, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Give(string id)
        {
            if (known.Contains(id)) return true;
            if (TechnologyCatalog.Of(id) is not { } item || !visiting.Add(item.Id)) return false;
            foreach (var key in item.Requires)
                if (!Give(key)) return false;
            visiting.Remove(item.Id);
            known.Add(item.Id);
            n.Technologies.Add(item.Id);
            return true;
        }
        if (n.Literacy >= .08f || stage > 0) Give("movable_type_press");
        if (n.Literacy >= .15f || stage > 0) Give("royal_chancery");
        if (stage >= 3)
        {
            Give("waterwheel_mills");
            Give("double_entry_ledgers");
            if (n.Literacy >= .15f) Give("guild_workshops");
        }
        if (authored is not null)
        {
            foreach (var id in authored)
                if (!Give(id)) ScenarioCatalog.LastWorldErrors.Add($"starting_technologies/{n.Tag}: broken prerequisites for '{id}'.");
        }
        else if (stage >= 3)
        {
            if (n.Literacy >= .30f) Give("steam_power");
            if (n.Literacy >= .45f) Give("railways");
        }
    }
}
