using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Eras;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public int OpeningSubjectTenureDays { get; set; } = 3650;
    public float HistoricalPioneerCost { get; set; } = 2f;
    public float HistoricalAdoptionShare { get; set; } = .2f;
    public float HistoricalCatchUpDiscount { get; set; } = .20f;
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

    internal float ResearchFactor(TechnologyDefinition technology, Defines rules)
    {
        int gap = StageOf(technology) - Clock.Index;
        return gap > 0 ? Math.Clamp(rules.HistoricalPioneerCost, 1f, 10f) :
            gap < 0 ? MathF.Max(.35f, 1f + gap * M.Clamp01(rules.HistoricalCatchUpDiscount)) : 1f;
    }

    internal static void SeedKnowledge(Campaign c)
    {
        if (c.HistoricalEra is not { Continuous: true } era) return;
        // A bookmark uses the authored starting competences. Advancing
        // the clock later never grants any country a free discovery.
        foreach (var n in c.Nations)
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            void Give(string id)
            {
                if (!known.Add(id) || n.HasTechnology(id) || TechnologyCatalog.Of(id) is not { } item) return;
                foreach (var key in item.Requires) Give(key);
                n.Technologies.Add(id);
            }
            if (n.Population <= 0 || n.Movement is not null) continue;
            if (n.Literacy >= .08f || era.Clock.Index > 0) Give("movable_type_press");
            if (n.Literacy >= .15f || era.Clock.Index > 0) Give("royal_chancery");
            if (era.Clock.Index < 3) continue;
            Give("waterwheel_mills");
            Give("double_entry_ledgers");
            if (n.Literacy >= .15f) Give("guild_workshops");
            if (n.Literacy >= .30f) Give("steam_power");
            if (n.Literacy >= .45f) Give("railways");
        }
    }
}
