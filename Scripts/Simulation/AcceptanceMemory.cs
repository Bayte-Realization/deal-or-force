// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Years away for a former government's acceptance to halve. Zero restores the old rule.</summary>
    public int AcceptanceMemoryHalfLifeYears { get; set; } = AcceptanceMemory.DefaultYears;
}

public sealed partial class ScenarioState
{
    // Null on untouched land. Entries are immutable and kept in Nation.Id order.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AcceptanceMemory.Entry> FormerAcceptance;
}

/// <summary>Acceptance follows the people of a region and the particular state that earned it.</summary>
public static class AcceptanceMemory
{
    public const int DefaultYears = 12;
    public readonly record struct Entry(int NationId, int Day, float Value);
    public readonly record struct Recall(bool Known, float AtLoss, float Remaining, int DaysAway);

    public static bool Enabled(Campaign c) => c?.Defines.AcceptanceMemoryHalfLifeYears > 0;

    internal static int? SaveOverride(Campaign c)
    {
        var years = DefinesLayers.ForSave(c).AcceptanceMemoryHalfLifeYears;
        return years == DefaultYears ? null : years;
    }

    /// <summary>Read-only. Current rule uses ConquestAcceptance.Of. This is the former holder's
    /// remaining credit before any penalty for suppressing a rising.</summary>
    public static Recall Read(Campaign c, Nation nation, ScenarioState region)
    {
        if (!Enabled(c)) return default;
        if (nation is null || region?.FormerAcceptance is null) return default;
        if (region.NationMapIndex == nation.MapIndex || c.NationById(nation.Id) != nation) return default;
        return Find(c, region, nation.Id);
    }

    private static Recall Find(Campaign c, ScenarioState region, int id)
    {
        if (region.FormerAcceptance is null) return default;
        foreach (var entry in region.FormerAcceptance)
            if (entry.NationId == id) return Age(c, entry);
        return default;
    }

    private static Recall Age(Campaign c, Entry entry)
    {
        if (entry.Day < 0 || !Positive(entry.Value)) return default;
        int days = Math.Max(0, c.ElapsedDays - entry.Day);
        var start = MathF.Min(1f, entry.Value);
        var remaining = (float)(start * Fraction(c, days));
        return new Recall(true, start, remaining, days);
    }

    private static double Fraction(Campaign c, int days) =>
        days == 0 ? 1d : Math.Pow(0.5d, days / (365d * c.Defines.AcceptanceMemoryHalfLifeYears));

    private static bool Positive(float value) => float.IsFinite(value) && value > 0f;

    // Only positive, previously earned acceptance needs a row. A country's Id outlives
    // retirement, a change of tag and a subsequent restoration of that same country.
    private static void Remember(Campaign c, ScenarioState region, int id)
    {
        var value = region.Acceptance;
        if (!Positive(value) || c.NationById(id) is null) return;
        var records = region.FormerAcceptance ??= new(1);
        var entry = new Entry(id, c.ElapsedDays, MathF.Min(1f, value));
        Store(records, entry);
    }

    private static void Store(List<Entry> records, Entry entry)
    {
        int id = entry.NationId;
        int i = 0;
        while (i < records.Count && records[i].NationId < id) i++;
        if (i < records.Count && records[i].NationId == id) records[i] = entry;
        else records.Insert(i, entry);
    }

    /// <summary>Called only for a legal transfer. Never advance the clock on a screen read,
    /// weekly visit, military occupation or a failed proposal.</summary>
    internal static bool Exchange(Campaign c, ScenarioState region, Nation former, Nation owner)
    {
        if (!Enabled(c))
        {
            region.FormerAcceptance = null;
            return false;
        }
        int previous = region.AcceptanceOf >= 0 ? region.AcceptanceOf : former?.Id ?? -1;
        if (previous != owner.Id) Remember(c, region, previous);
        var credit = Find(c, region, owner.Id);
        if (!credit.Known) return false;

        // Consume once. A later departure records the actual balance, including any
        // reduction from a crushed uprising, rather than a historical maximum.
        region.FormerAcceptance.RemoveAll(row => row.NationId == owner.Id);
        if (region.FormerAcceptance.Count == 0) region.FormerAcceptance = null;
        region.Acceptance = credit.Remaining;
        region.AcceptanceOf = owner.Id;
        return true;
    }

    // An older save can still hold its parent's positive count under a breakaway.
    internal static void PreserveLegacy(Campaign c, ScenarioState region)
    {
        if (Enabled(c) && region.AcceptanceOf >= 0)
            Remember(c, region, region.AcceptanceOf);
    }

    internal static List<Entry> Copy(ScenarioState region) =>
        region.FormerAcceptance is { Count: > 0 } rows ? new List<Entry>(rows) : null;

    private readonly record struct Contribution(int Day, double Total);

    // Combine at the later loss date, never the day borders happen to be redrawn.
    // Count residents of both pieces, including those who never knew this government.
    internal static void Merge(Campaign c, ScenarioState parent, ScenarioState child, Nation owner)
    {
        if (!Enabled(c)) { parent.FormerAcceptance = null; return; }
        if (parent.AcceptanceOf != owner?.Id) PreserveLegacy(c, parent);
        if (child.AcceptanceOf != owner?.Id) PreserveLegacy(c, child);
        if (parent.FormerAcceptance is null && child.FormerAcceptance is null) return;
        var totals = new SortedDictionary<int, Contribution>();
        Collect(c, parent, totals);
        Collect(c, child, totals);
        if (owner is not null) totals.Remove(owner.Id);
        Blend(parent, totals, (double)parent.Population + child.Population);
    }

    private static void Blend(ScenarioState parent, SortedDictionary<int, Contribution> totals, double people)
    {
        parent.FormerAcceptance = null;
        if (people <= 0) return;
        foreach (var (id, weighted) in totals)
        {
            var value = (float)Math.Min(1d, weighted.Total / people);
            if (value > 0f)
                (parent.FormerAcceptance ??= new(totals.Count)).Add(new Entry(id, weighted.Day, value));
        }
    }

    private static void Collect(Campaign c, ScenarioState region, SortedDictionary<int, Contribution> totals)
    {
        if (region.FormerAcceptance is null) return;
        foreach (var entry in region.FormerAcceptance)
        {
            if (c.NationById(entry.NationId) is null) continue;
            var credit = Age(c, entry);
            if (!credit.Known) continue;
            var old = totals.GetValueOrDefault(entry.NationId);
            var day = Math.Max(old.Day, entry.Day);
            var weighted = credit.AtLoss * (double)region.Population * Fraction(c, day - entry.Day);
            totals[entry.NationId] = new(day, old.Total * Fraction(c, day - old.Day) + weighted);
        }
    }
}

public static partial class CampaignFingerprint
{
    private static void MixAcceptancePolicy(Defines rules, ref ulong hash)
    {
        if (rules.AcceptanceMemoryHalfLifeYears == AcceptanceMemory.DefaultYears) return;
        MixText(ref hash, "acceptance_memory_years");
        Mix(ref hash, rules.AcceptanceMemoryHalfLifeYears);
    }

    private static void MixFormerAcceptance(ScenarioState state, ref ulong hash)
    {
        if (state.FormerAcceptance is not { Count: > 0 } rows) return;
        MixText(ref hash, "former_acceptance");
        Mix(ref hash, rows.Count);
        foreach (var row in rows)
        {
            Mix(ref hash, row.NationId);
            Mix(ref hash, row.Day);
            MixFloat(ref hash, row.Value);
        }
    }
}
