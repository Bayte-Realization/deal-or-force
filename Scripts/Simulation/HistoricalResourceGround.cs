// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Opening and deferred regional potential on a historical map.
/// The history keys identify the original region. Splitting it never multiplies a field.</summary>
internal static class HistoricalResourceGround
{
    internal static void Seed(Campaign world, IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        Place(world, written, ReadProfiles());
    }

    private static void Place(Campaign world, IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written,
        Dictionary<string, Dictionary<Commodity, float>> profiles)
    {
        if (profiles.Count == 0) return;
        foreach (var family in world.States.GroupBy(Root))
        {
            var id = world.StateByMapIndex(family.Key)?.Id;
            if (string.IsNullOrEmpty(id) || !profiles.TryGetValue(id, out var fields)) continue;
            if (Authored(written, family.Key)) continue;
            Distribute(family, fields, written);
        }
    }

    private static int Root(ScenarioState region) =>
        region.ParentMapIndex == 0 ? region.MapIndex : region.ParentMapIndex;

    private static bool Authored(IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written, int index) =>
        written.GetValueOrDefault(index)?.Resources is not null;

    // A mod's explicit resources table (including an empty table) wins. Its
    // share stays unassigned rather than raising the neighbours' potential.
    internal static void Distribute(IEnumerable<ScenarioState> family, Dictionary<Commodity, float> fields,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        var regions = family.Where(s => s.Population > 0 && !s.Unclaimed).ToArray();
        var people = regions.Sum(s => (double)s.Population);
        if (people <= 0) return;
        var recipients = regions.Where(r => !Authored(written, r.MapIndex)).ToArray();
        foreach (var (good, amount) in fields)
        {
            if (amount <= 0f || regions.Any(s => s.ResourceDeposits.ContainsKey(good))) continue;
            Allocate(recipients, good, amount, people);
        }
    }

    private static void Allocate(ScenarioState[] recipients, Commodity good, float amount, double people)
    {
        foreach (var state in recipients)
            state.ResourceDeposits.Add(good, (float)(amount * (state.Population / people)));
    }

    private static Dictionary<string, Dictionary<Commodity, float>> ReadProfiles(
        Dictionary<string, Dictionary<Commodity, float>> future = null)
    {
        var profiles = new Dictionary<string, Dictionary<Commodity, float>>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("deposits"))
            using (document)
            {
                ReadDocument(profiles, document.RootElement);
                if (future != null) MergeMarkets(future, document.RootElement);
            }
        return profiles;
    }

    private static void ReadDocument(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("regional_potential", out var table)) return;
        if (table.ValueKind != JsonValueKind.Object) return;
        foreach (var row in table.EnumerateObject()) Merge(profiles, row);
    }

    private static void Merge(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonProperty row)
    {
        if (row.Value.ValueKind != JsonValueKind.Object) return;
        var fields = Region(profiles, row.Name);
        foreach (var entry in row.Value.EnumerateObject())
            if (CommodityCatalog.TryParse(entry.Name, out var good) && Potential(entry.Value, out var amount))
                fields[good] = amount;
    }

    private static Dictionary<Commodity, float> Region(Dictionary<string, Dictionary<Commodity, float>> profiles, string id)
    {
        if (!profiles.TryGetValue(id, out var fields))
            profiles[id] = fields = new Dictionary<Commodity, float>();
        return fields;
    }

    private static bool Potential(JsonElement value, out float amount)
    {
        amount = 0f;
        return value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out amount) &&
            amount is >= 0f and <= float.MaxValue;
    }

    // A save already owns its open deposits. Rebuild only the unopened part of
    // the scenario table, so losing a mine or editing a border never renews it.
    internal static Districts Prepare(Campaign world, LateModernEra era,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written = null)
    {
        if (!era.Continuous || world.ScenarioFlags?.Contains(ScenarioWorld.OpensResourceDistricts) != true) return null;
        var profiles = new Dictionary<string, Dictionary<Commodity, float>>(StringComparer.OrdinalIgnoreCase);
        var initial = ReadProfiles(profiles);
        if (profiles.Count == 0) return null;
        var plan = new Districts(profiles, initial);
        var available = plan.TakeOpen(era);
        if (written != null) Place(world, written, available);
        if (!plan.Pending) return null;
        plan.Protect(written ?? HistoryDataLoader.StatedRegions(world));
        return plan;
    }

    // An empty override may cancel either the entire inherited plan or one region.
    internal static void MergeMarkets(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("market_potential", out var table)) return;
        if (table.ValueKind != JsonValueKind.Object) return;
        if (!table.EnumerateObject().Any()) profiles.Clear();
        foreach (var row in table.EnumerateObject()) MergeDistrict(profiles, row);
    }

    private static void MergeDistrict(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonProperty row)
    {
        if (row.Value.ValueKind != JsonValueKind.Object) return;
        if (!row.Value.EnumerateObject().Any()) profiles.Remove(row.Name);
        else Merge(profiles, row);
    }

    internal sealed class Districts
    {
        private readonly List<(string Region, Commodity Good, float Value)> _pending = new();
        private readonly Dictionary<int, HistoryDataLoader.RegionFigures> _protected = new();
        internal bool Pending => _pending.Count != 0;

        internal Districts(Dictionary<string, Dictionary<Commodity, float>> profiles,
            Dictionary<string, Dictionary<Commodity, float>> initial)
        {
            foreach (var (id, fields) in profiles)
                Reserve(id, fields, initial.GetValueOrDefault(id));
        }

        private void Reserve(string id, Dictionary<Commodity, float> fields, Dictionary<Commodity, float> initial)
        {
            foreach (var (good, amount) in fields)
                if (amount > 0 && initial?.ContainsKey(good) != true)
                    _pending.Add((id, good, amount));
        }

        internal void Protect(IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
        {
            foreach (var (index, figures) in written)
                if (figures.Resources != null) _protected[index] = figures;
        }

        internal Dictionary<string, Dictionary<Commodity, float>> TakeOpen(LateModernEra era)
        {
            var open = new Dictionary<string, Dictionary<Commodity, float>>(StringComparer.OrdinalIgnoreCase);
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var (region, good, amount) = _pending[i];
                if (!HistoricalMarkets.Traded(era, good)) continue;
                Region(open, region)[good] = amount;
                _pending.RemoveAt(i);
            }
            return open;
        }

        // The clock is monotone. The market already scales output by the
        // transition share. Allocate the district once, at the first positive step.
        internal void Advance(Campaign world, float previousShare)
        {
            if (!Pending) return;
            if (previousShare > 0 || world.HistoricalEra.Transition <= 0) return;
            Place(world, _protected, TakeOpen(world.HistoricalEra));
        }
    }
}
