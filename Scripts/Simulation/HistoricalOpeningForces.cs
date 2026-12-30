// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Opening rolls are not a new daily replacement rule for campaigns already in progress.</summary>
internal sealed class HistoricalOpeningForces
{
    internal readonly record struct Roll(int Active, int? Reserves);
    internal readonly record struct Formation(string Template, int Personnel, int Capacity, float Weight);

    // Keep the public numeric table intact for old saves and the daily logistics calculation.
    internal readonly Dictionary<string, float> Numbers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Roll> _rolls = new(StringComparer.OrdinalIgnoreCase);

    internal static HistoricalOpeningForces Read()
    {
        if (ScenarioHistory.IdentityFolder is not ("1619" or "1854")) return null;
        var result = new HistoricalOpeningForces();
        foreach (var document in ScenarioHistory.Documents("units"))
            using (document)
                result.Merge(document.RootElement);
        return result;
    }

    internal void Merge(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in document.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetSingle(out var number))
            {
                Numbers[entry.Name] = number;
                _rolls.Remove(entry.Name); // A later scalar replaces both fields of an earlier roll.
            }
            if (TryRoll(entry.Value, out var roll)) _rolls[entry.Name] = roll;
        }
    }

    private static bool TryRoll(JsonElement value, out Roll roll)
    {
        roll = default;
        if (Count(value, out var scalar))
        {
            roll = new(scalar, null);
            return true;
        }
        if (value.ValueKind != JsonValueKind.Object) return false;
        if (!value.TryGetProperty("active", out var active) ||
            !Count(active, out var serving)) return false;
        int? reserve = null;
        if (value.TryGetProperty("reserves", out var amount))
        {
            if (!Count(amount, out var people)) return false;
            reserve = people;
        }
        roll = new(serving, reserve);
        return true;
    }

    private static bool Count(JsonElement value, out int people)
    {
        people = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out people) && people >= 0;
    }

    internal Roll? Opening(Campaign c, Nation n, UnitTypeDefinition infantry)
    {
        if (!infantry.HistoricalInfantry || !_rolls.TryGetValue(n.Tag, out var roll)) return null;
        return RecruitmentSystem.IsTemplateAvailable(c, n, infantry.Id) ? roll : null;
    }

    // Retain legal specialist roles from the original deployment, each at its own
    // recruitment size. Only whole specialist units draw from the opening roll.
    internal static List<Formation> Muster(Defines rules, UnitTypeDefinition infantry, int active,
        List<Formation> original)
    {
        var result = new List<Formation>();
        foreach (var unit in original)
        {
            if (unit.Template == infantry.Id) continue;
            var model = UnitTypeCatalog.Get(unit.Template);
            var size = model.RecruitmentPersonnel;
            if (active - size < infantry.RecruitmentPersonnel) continue;
            result.Add(new(unit.Template, size, size, HistoricalInfantry.Weight(model, size)));
            active -= size;
        }
        AddInfantry(result, infantry, active, Math.Max(16, rules.AiPeacetimeMaxDivisions));
        return result;
    }

    private static void AddInfantry(List<Formation> result, UnitTypeDefinition model, int active, int softLimit)
    {
        int size = model.RecruitmentPersonnel;
        int regiments = 1 + (active - 1) / size;
        // A grouped formation remains below the two-division split threshold.
        // Exceed the soft record budget before exceeding that establishment.
        int maxGroup = Math.Max(1, (2 * (int)MilitaryBootstrap.DivisionSize - 1) / size);
        int fewest = 1 + (regiments - 1) / maxGroup;
        int records = Math.Clamp(softLimit - result.Count, fewest, regiments);
        // Share vacancies so a small remainder never becomes a broken last unit.
        while (records > 0)
        {
            int group = 1 + (regiments - 1) / records;
            int capacity = group * size;
            int people = (int)((long)active * group / regiments);
            result.Add(new(model.Id, people, capacity, HistoricalInfantry.Weight(model, capacity)));
            active -= people;
            regiments -= group;
            records--;
        }
    }
}
