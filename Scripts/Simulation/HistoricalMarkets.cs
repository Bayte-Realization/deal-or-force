using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

// Read the actual stage, not the bookmark or the displayed year. Later finance
// opens in the same campaign without rewriting its budget or saved orders.
internal static class HistoricalFinance
{
    public static bool UsesMint(Campaign campaign) => campaign?.HistoricalEra is
        { Continuous: true, Id: "confessional" or "absolutism" or "revolutions" };

    public static bool UsesEarlyBudget(Campaign campaign) =>
        campaign?.HistoricalEra is { Continuous: true } era && EarlyBudgetStage(era.Id);

    // The history editor has a manifest, no running world. Match HistoricalStart
    // without constructing a campaign or advancing the active campaign's clock.
    internal static bool OpensWithEarlyBudget(ScenarioManifest source) =>
        source.EraSet == EraSets.DefaultSetId && source.Flags.GetValueOrDefault(ScenarioWorld.AuthoritativeProvinces)
        && EarlyBudgetStage(source.Era);

    private static bool EarlyBudgetStage(string id) =>
        id is "confessional" or "absolutism" or "revolutions" or "industrial" or "imperialism" or "total_war";

    public static string BankTab(Campaign campaign) => UsesMint(campaign) ? "mint.title" : "shell.tab_cbank";
}

/// <summary>As a new market opens, demand moves gradually from the earlier
/// basket. The transfer preserves base-price spending, never creates output
/// for the substitute, and applies before imports and shortage calculations.</summary>
internal static class HistoricalMarkets
{
    // History copied into a mod has its own folder, but the same starting
    // monetary unit. A later era transition does not redenominate contracts.
    internal static bool UsesHistoricalUnits(Campaign campaign) =>
        campaign?.IdentityFolder is "1619" or "1854" && campaign.HistoricalEra is { Continuous: true };

    // Historical starts have a physical basket priced in the catalogue's units,
    // but their budgets and debt are denominated in the scenario's GDP units.
    // Keep that conversion throughout the campaign, including after an era change.
    internal static float TreasuryScale(Campaign campaign, Nation nation) =>
        campaign.HistoricalEra is { Continuous: true } && nation.OutputScale > 0f
            ? nation.OutputScale : 1f;

    private readonly record struct Change(string Good, string Start, string Substitute, float Share);
    private readonly record struct Shift(Commodity Good, int Start, Commodity Substitute, float Value);
    private static readonly Dictionary<string, Change> Rules = new(StringComparer.OrdinalIgnoreCase);
    private static volatile CommodityCatalog.SnapshotData _catalogue;
    private static Shift[] _schedule = Array.Empty<Shift>();
    private static int _lastOpening = -1;

    // A combined operation and its input bills open together. The ordinary
    // historical projection runs only after the regional GDP has been recorded.
    internal static bool FullyOpen(LateModernEra era)
    {
        var catalogue = CommodityCatalog.Snapshot;
        if (!ReferenceEquals(catalogue, _catalogue)) Compile(catalogue);
        return _lastOpening < 0 || OpenShare(era, _lastOpening) >= 1f;
    }

    // Screens can open before an old save has cleared its first market in this version.
    // Keep saved prices intact. A hidden watch resumes when the good starts trading.
    internal static IEnumerable<MarketQuote> Quotes(Campaign world, Nation owner)
    {
        var quotes = owner.Market.Values;
        var era = world?.HistoricalEra;
        if (era is not { Continuous: true } || FullyOpen(era)) return quotes;
        return quotes.Where(q => Traded(era, q.Commodity));
    }

    internal static IEnumerable<MarketQuote> Shortages(Campaign world, Nation owner, float threshold) =>
        Quotes(world, owner).Where(q => q.Demand > .001f && float.IsFinite(q.Satisfaction) && q.Satisfaction < threshold);

    internal static bool Traded(LateModernEra era, Commodity good)
    {
        if (era is not { Continuous: true } || FullyOpen(era)) return true;
        foreach (var shift in _schedule)
            if (shift.Good == good) return OpenShare(era, shift.Start) > 0;
        return true;
    }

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
        // Market workers can arrive together when priming a historical world.
        // Publish only a complete schedule and threshold before its cache key.
        var schedule = BuildSchedule();
        int lastOpening = -1;
        foreach (var shift in schedule) lastOpening = Math.Max(lastOpening, shift.Start);
        _schedule = schedule;
        _lastOpening = lastOpening;
        _catalogue = catalogue;
    }

    private static Shift[] BuildSchedule()
    {
        var shifts = new List<Shift>(Rules.Count);
        var ladder = EraSets.LadderOf(EraSets.DefaultSetId);
        if (ladder is null) return Array.Empty<Shift>();
        foreach (var rule in Rules.Values)
        {
            int index = EraSets.IndexOf(ladder, rule.Start);
            if (index < 0 || !CommodityCatalog.TryParse(rule.Good, out var good) ||
                !CommodityCatalog.TryParse(rule.Substitute, out var earlier) ||
                Rules.ContainsKey(rule.Substitute) || good == earlier) continue;
            float relative = CommodityCatalog.Get(good).BasePrice / CommodityCatalog.Get(earlier).BasePrice;
            if (float.IsFinite(relative) && relative > 0) shifts.Add(new(good, index, earlier, relative * rule.Share));
        }
        return shifts.ToArray();
    }

    private static float OpenShare(LateModernEra era, int start) =>
        era.Clock.Index < start ? 0f : era.Clock.Index > start ? 1f : era.Transition;

    // A line cannot trade a closed good, even when its old stock remains.
    // The part of an input that is not open follows the same earlier bill as Apply.
    internal static float LineMarket(LateModernEra era, Commodity good, out Commodity? substitute)
    {
        substitute = null;
        if (era is not { Continuous: true } || FullyOpen(era)) return 1f;
        foreach (var item in _schedule)
        {
            if (item.Good != good) continue;
            var open = OpenShare(era, item.Start);
            if (open < 1f && item.Value > 0f) substitute = item.Substitute;
            return open;
        }
        return 1f;
    }

    // Value one original unit after the same transfer as Apply. Current
    // prices would make the next material order depend on its own scarcity.
    internal static float OpeningBasePrice(LateModernEra era, Commodity good, float price)
    {
        foreach (var shift in _schedule)
        {
            if (shift.Good != good) continue;
            var open = OpenShare(era, shift.Start);
            if (open >= 1f) break;
            var earlier = CommodityCatalog.Get(shift.Substitute).BasePrice;
            return open * price + (1f - open) * shift.Value * earlier;
        }
        return price;
    }

    // A marginal construction order sees the same open share as Apply. Work
    // exclusively on caller-owned scratch lists, never on a live market quote.
    internal static float Project(LateModernEra era, Nation nation, float gross,
        List<(Commodity Good, float Amount)> makes, List<(Commodity Good, float Amount)> uses,
        List<Commodity> needs, bool unfiltered = false)
    {
        var shifts = ReferenceEquals(CommodityCatalog.Snapshot, _catalogue) ? _schedule : BuildSchedule();
        foreach (var shift in shifts)
        {
            float open = OpenShare(era, shift.Start);
            if (open >= 1f || !nation.Market.TryGetValue(shift.Good, out var quote) ||
                !nation.Market.ContainsKey(shift.Substitute)) continue;
            // Substitute demand carries some spending. It never creates substitute output.
            gross -= Scale(makes, shift.Good, open) * MathF.Max(0f, quote.Price);
            var redirected = Scale(uses, shift.Good, open) * shift.Value;
            if (redirected != 0f) Add(uses, shift.Substitute, redirected);
            if (!needs.Contains(shift.Good)) continue;
            if (open <= 0f) needs.Remove(shift.Good);
            if (shift.Value > 0f && !needs.Contains(shift.Substitute)) needs.Add(shift.Substitute);
        }
        if (unfiltered) return MathF.Max(0f, gross);
        makes.RemoveAll(item => item.Amount <= 0.005f);
        uses.RemoveAll(item => item.Amount <= 0.005f);
        makes.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        uses.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        for (var i = needs.Count - 1; i >= 0; i--)
            foreach (var item in uses)
                if (item.Good == needs[i]) { needs.RemoveAt(i); break; }
        return MathF.Max(0f, gross);

        static float Scale(List<(Commodity Good, float Amount)> entries, Commodity good, float share)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var old = entries[i];
                if (old.Good != good) continue;
                entries[i] = (good, old.Amount * share);
                return old.Amount * (1f - share);
            }
            return 0f;
        }

        static void Add(List<(Commodity Good, float Amount)> entries, Commodity good, float amount)
        {
            for (var i = 0; i < entries.Count; i++)
                if (entries[i].Good == good)
                {
                    entries[i] = (good, entries[i].Amount + amount);
                    return;
                }
            entries.Add((good, amount));
        }
    }

    // Apply the same opening curve to new orders. Substitution already takes place
    // in the market below. Do not invent a depot for a market-only good such as Energy.
    internal static void AdjustRecruitmentBill(LateModernEra era, Dictionary<string, float> bill)
    {
        var catalogue = CommodityCatalog.Snapshot;
        if (!ReferenceEquals(catalogue, _catalogue)) Compile(catalogue);
        foreach (var shift in _schedule)
        {
            var id = CommodityCatalog.IdOf(shift.Good);
            if (!bill.TryGetValue(id, out var units)) continue;
            var open = OpenShare(era, shift.Start);
            if (open >= 1f) continue;
            var needed = StableMath.Round(units * open, 2);
            if (needed > 0f) bill[id] = needed;
            else bill.Remove(id);
        }
    }

    internal static void Apply(LateModernEra era, IReadOnlyList<Nation> active, int start, int end,
        CommodityCatalog.SnapshotData catalogue)
    {
        if (!ReferenceEquals(catalogue, _catalogue)) Compile(catalogue);
        foreach (var shift in _schedule)
        {
            float open = OpenShare(era, shift.Start);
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
