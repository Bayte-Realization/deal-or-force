// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Keep fixed money amounts and the size of a major power in the same units as the bookmark.</summary>
internal static class SituationEra
{
    internal static int Year(Campaign c) => c?.Date.Year > 0 ? c.Date.Year : c?.Defines?.StartYear ?? 2024;

    internal static bool Available(Campaign c, WorldSituationDefinition def)
    {
        var year = Year(c);
        return year >= def.MinYear && year <= def.MaxYear;
    }

    internal static string Key(int year, string key)
    {
        if (year is <= 0 or >= 1914 || string.IsNullOrEmpty(key)) return key;
        var early = key + ".early";
        return Loc.Has(early) ? early : key;
    }

    internal static string Text(int year, string key) => Loc.Get(Key(year, key));

    internal static ScriptedEffects.Effect Consensus(Campaign c, WorldSituationDefinition def) =>
        Year(c) < 1914 ? def.EarlyConsensusEffects ?? def.ConsensusEffects : def.ConsensusEffects;

    // The scenario tables total roughly 22, 50 and 16,815 billion respectively.
    // These are reference budgets, not exchange rates. Scale flat minima only once.
    private static readonly (int Year, float Scale)[] Budgets =
    {
        (1619, .0002f), (1854, .0005f), (1914, .005f), (1945, .020f), (1986, .16f), (2024, 1f)
    };

    internal static float Budget(Campaign c)
    {
        var year = Year(c);
        if (year is >= 2024 or <= 0) return 1f;
        var from = Budgets[0];
        foreach (var to in Budgets.AsSpan(1))
        {
            if (year < to.Year)
                return M.Lerp(from.Scale, to.Scale, (year - from.Year) / (float)(to.Year - from.Year));
            from = to;
        }
        return 1f;
    }

    internal static float Windfall(Campaign c, Nation n)
    {
        // The small-country floor must not pay several years of GDP for a single intervention.
        var output = MathF.Max(0f, n.Gdp);
        var floor = MathF.Min(.25f * Budget(c), output * .004f);
        return MathF.Max(floor, output * .002f);
    }
}
