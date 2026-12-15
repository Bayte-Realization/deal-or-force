using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>As a new market opens, demand moves gradually from the earlier
/// basket. The transfer preserves base-price spending, never creates output
/// for the substitute, and applies before imports and shortage calculations.</summary>
internal static class HistoricalMarkets
{
    private readonly record struct Change(string Good, string Start, string Substitute, float Share);
    private readonly record struct Shift(Commodity Good, int Start, Commodity Substitute, float Value);
    private static readonly Dictionary<string, Change> Rules = new(StringComparer.OrdinalIgnoreCase);
    private static CommodityCatalog.SnapshotData _catalogue;
    private static Shift[] _schedule = Array.Empty<Shift>();

    internal static void Clear()
    {
        Rules.Clear();
        _catalogue = null;
        _schedule = Array.Empty<Shift>();
    }

    internal static void Merge(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("market_opening", out var table) ||
            table.ValueKind != JsonValueKind.Object) return;
        foreach (var item in table.EnumerateObject())
        {
            _catalogue = null;
            var value = item.Value;
            if (value.ValueKind == JsonValueKind.Null) { Rules.Remove(item.Name); continue; }
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("era", out var era) || era.ValueKind != JsonValueKind.String ||
                !value.TryGetProperty("earlier", out var earlier) || earlier.ValueKind != JsonValueKind.String ||
                !value.TryGetProperty("share", out var fraction) || fraction.ValueKind != JsonValueKind.Number ||
                !fraction.TryGetSingle(out var share) || !(share >= 0 && share <= 1))
            {
                errors?.Add("Invalid historical market entry for " + item.Name);
                continue;
            }
            Rules[item.Name] = new(item.Name, era.GetString(), earlier.GetString(), share);
        }
    }

    private static void Compile(CommodityCatalog.SnapshotData catalogue)
    {
        var shifts = new List<Shift>(Rules.Count);
        var ladder = EraSets.LadderOf(EraSets.DefaultSetId);
        if (ladder is null) return;
        foreach (var rule in Rules.Values)
        {
            int index = EraSets.IndexOf(ladder, rule.Start);
            if (index < 0 || !CommodityCatalog.TryParse(rule.Good, out var good) ||
                !CommodityCatalog.TryParse(rule.Substitute, out var earlier) ||
                Rules.ContainsKey(rule.Substitute) || good == earlier) continue;
            float relative = CommodityCatalog.Get(good).BasePrice / CommodityCatalog.Get(earlier).BasePrice;
            if (float.IsFinite(relative) && relative > 0) shifts.Add(new(good, index, earlier, relative * rule.Share));
        }
        _schedule = shifts.ToArray();
        _catalogue = catalogue;
    }

    internal static void Apply(LateModernEra era, IReadOnlyList<Nation> active, int start, int end,
        CommodityCatalog.SnapshotData catalogue)
    {
        if (!ReferenceEquals(catalogue, _catalogue)) Compile(catalogue);
        foreach (var shift in _schedule)
        {
            float open = era.Clock.Index < shift.Start ? 0 :
                era.Clock.Index > shift.Start ? 1 : era.Transition;
            if (open >= 1) continue;
            for (int i = start; i < end; i++)
            {
                var market = active[i].Market;
                if (!market.TryGetValue(shift.Good, out var quote) ||
                    !market.TryGetValue(shift.Substitute, out var earlier)) continue;
                earlier.Demand += quote.Demand * ((1 - open) * shift.Value);
                quote.Demand *= open;
                quote.Production *= open;
            }
        }
    }
}
