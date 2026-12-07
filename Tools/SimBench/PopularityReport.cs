using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// The popularity of ideologies over a run (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.1 and I.9):
/// what the Parties pass costs a day and leaves as garbage, how the shares spread across countries,
/// how far they move in the run, how far they stand from the old instantaneous shares, and whether
/// the drivers and the chronicle's pushes do anything at all. Distributions, not means: a mechanic
/// with one outcome looks exactly like a working mechanic in a log.
/// </summary>
internal static class PopularityReport
{
    [SimBenchReport("--popularity", SimBenchPhase.PostOpening, Order = 397,
        Description = "Tick N days; print the cost of the Parties pass and the spread of the popularity of ideologies across countries and over the run")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var days = ctx.IntArg("--popularity", 365);
        c.IsPaused = false;
        // A week first: each country is filled by its first review, on its own day of the week.
        for (var day = 0; day < 7; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("POPULARITY FAIL " + c.SimulationFault); return 1; }
        }
        var ids = c.PartyIdeologyOrder ?? Array.Empty<string>();
        var start = Snapshot(c);
        var startShares = c.ActiveNations.Where(Counted).ToDictionary(n => n.Id, n => InstantShares(c, n, ids));
        var shocksBefore = PartyPolitics.ShocksApplied;
        PartyPolitics.ResetShockTallies();
        SimProfiler.Reset();
        var allocatedBefore = SimProfiler.All.FirstOrDefault(s => s.Name == "parties")?.AllocatedBytes ?? 0;
        Console.WriteLine($"POPULARITY start day {c.ElapsedDays}: {start.Count} countries, {ids.Length} ideologies ({string.Join(" ", ids)})");
        // The pass's own line of each day's profile: the median is the budget's measure (I.9), because
        // the first pass after a border moved pays for the shared indexes the next one would have paid.
        var dayMs = new List<float>(days);
        var dayBytes = new List<float>(days);
        var dayOf = new List<int>(days);
        double lastMs = 0;
        long lastBytes = 0;
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("POPULARITY FAIL " + c.SimulationFault); return 1; }
            if (SimProfiler.All.FirstOrDefault(s => s.Name == "parties") is { } today)
            {
                dayMs.Add((float)(today.TotalMilliseconds - lastMs));
                dayBytes.Add(today.AllocatedBytes - lastBytes);
                dayOf.Add(c.ElapsedDays);
                lastMs = today.TotalMilliseconds;
                lastBytes = today.AllocatedBytes;
            }
            if (day % 90 == 0 || day == days)
            {
                var now = Snapshot(c);
                var moved = now.Where(p => start.ContainsKey(p.Key)).Select(p => Distance(start[p.Key], p.Value)).ToList();
                Console.WriteLine($"POPULARITY day +{day}: moved from the start (half L1) {Bands(moved)}");
            }
        }
        var sample = SimProfiler.All.FirstOrDefault(s => s.Name == "parties");
        var ms = sample?.TotalMilliseconds ?? 0;
        var bytes = (sample?.AllocatedBytes ?? 0) - allocatedBefore;
        Console.WriteLine($"POPULARITY_COST days={days} parties_ms={ms:0.0} mean_ms_per_day={ms / Math.Max(1, days):0.0000} " +
                          $"alloc_bytes={bytes:N0} mean_bytes_per_day={bytes / (double)Math.Max(1, days):0} runs={sample?.Runs ?? 0}");
        Console.WriteLine($"POPULARITY_COST per day: ms {Bands(dayMs, digits: 4)}; bytes {Bands(dayBytes, digits: 0)}");
        // By the day of the week: each weekday reviews its own seventh of the countries, so a weekday
        // that is dear every week is its countries' size, and dear days spread over all seven are not.
        var interval = Math.Max(1, c.Defines.PopularityReviewDays);
        for (var w = 0; w < interval; w++)
        {
            var weekday = dayMs.Where((_, i) => dayOf[i] % interval == w).ToList();
            var regions = c.ActiveNations.Where(n => Counted(n) && (w + n.Id) % interval == 0).Sum(n => c.StatesOf(n).Length);
            Console.WriteLine($"POPULARITY_COST weekday {w}: {regions} regions today; ms {Bands(weekday, digits: 4)}");
        }
        if (SimProfiler.All.FirstOrDefault(s => s.Name == "political mood") is { } mood)
            Console.WriteLine($"POPULARITY_COST beside it: political mood ms_per_day={mood.TotalMilliseconds / Math.Max(1, days):0.0000} " +
                              $"bytes_per_day={mood.AllocatedBytes / (double)Math.Max(1, days):0}");
        Isolated(c);

        var end = Snapshot(c);
        var counted = end.Keys.Where(start.ContainsKey).OrderBy(id => id).ToList();
        Console.WriteLine($"POPULARITY countries reviewed at both ends: {counted.Count}; chronicle pushes landed: {PartyPolitics.ShocksApplied - shocksBefore}");
        // Where each answer of the data went: an answer whose pushes all fall on a movement (which
        // has no popularity) names a side that can never land, and looks fine in every other line.
        var tallies = PartyPolitics.ShockTallies();
        foreach (var t in tallies.OrderBy(t => t.Key, StringComparer.Ordinal).ThenBy(t => t.Ideology, StringComparer.Ordinal))
        {
            var mark = t.Landed == 0 && t.OnMovement > 0 ? "  NEVER_LANDS" : "";
            Console.WriteLine($"POPULARITY_SHOCK {t.Key,-30} {t.Ideology,-18} {t.Amount.ToString("0.000", CultureInfo.InvariantCulture)}: " +
                              $"landed {t.Landed}, on a movement {t.OnMovement}, on no reviewed country {t.Unreviewed}{mark}");
        }
        var silent = tallies.Where(t => t.Landed + t.OnMovement + t.Unreviewed == 0).Select(t => $"{t.Ideology}:{t.Key}").ToList();
        var lost = tallies.Where(t => t.Landed == 0 && t.OnMovement > 0).Select(t => $"{t.Ideology}:{t.Key}").ToList();
        Console.WriteLine($"POPULARITY_SHOCKS answers that landed: {tallies.Count(t => t.Landed > 0)} of {tallies.Count}; " +
                          $"only on movements: {lost.Count} ({string.Join(" ", lost)}); no line of the kind in the run: {silent.Count} ({string.Join(" ", silent)})");

        // Across countries, at the end: each ideology's share, and its change over the run.
        for (var i = 0; i < ids.Length; i++)
        {
            var shares = counted.Select(id => end[id][i]).ToList();
            var change = counted.Select(id => end[id][i] - start[id][i]).ToList();
            var leaders = counted.Count(id => Leader(end[id]) == i);
            var leadersBefore = counted.Count(id => Leader(start[id]) == i);
            Console.WriteLine($"POPULARITY_IDEOLOGY {ids[i],-18} share {Bands(shares)} | change {Bands(change, signed: true)} | leads {leadersBefore}->{leaders}");
        }
        var effective = counted.Select(id => 1f / end[id].Sum(p => p * p)).ToList();
        Console.WriteLine($"POPULARITY_EFFECTIVE number of ideologies (1/sum P^2) across countries: start {Bands(counted.Select(id => 1f / start[id].Sum(p => p * p)).ToList())} end {Bands(effective)}");
        var moves = counted.Select(id => Distance(start[id], end[id])).ToList();
        var leaderChanged = counted.Count(id => Leader(start[id]) != Leader(end[id]));
        Console.WriteLine($"POPULARITY_YEAR moved (half L1) {Bands(moves)}; leading ideology changed in {leaderChanged} of {counted.Count}");
        var fromShares = counted.Select(id => Distance(InstantShares(c, c.NationById(id), ids), end[id])).ToList();
        var startFromShares = counted.Select(id => Distance(startShares[id], start[id])).ToList();
        Console.WriteLine($"POPULARITY_VS_SHARES distance from PoliticalMood.Shares (half L1): start {Bands(startFromShares)} end {Bands(fromShares)}");

        // The drivers: each value across countries, how often each ideology's drivers push, and the
        // correlation across countries of an ideology's push with how far it stands above the old share.
        var extra = (ctx.Arg("--popularity-values") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var value in PartyPolitics.DriverValues.Concat(extra).Distinct())
        {
            var read = counted.Select(id => ScriptedValues.TryRead(c, c.NationById(id), value, out var v) ? v : float.NaN).Where(float.IsFinite).ToList();
            Console.WriteLine($"POPULARITY_VALUE {value,-20} {Bands(read)}");
        }
        var plainAim = counted.ToDictionary(id => id, id => PartyPolitics.AimOf(c, c.NationById(id), drivers: false));
        var bentAim = counted.ToDictionary(id => id, id => PartyPolitics.AimOf(c, c.NationById(id)));
        for (var i = 0; i < ids.Length; i++)
        {
            var ideology = IdeologyCatalog.Of(ids[i]);
            if (ideology.Drivers.Count == 0) continue;
            var pushes = counted.Select(id => Push(c, c.NationById(id), ideology)).ToList();
            var above = counted.Select(id => end[id][i] - InstantShares(c, c.NationById(id), ids)[i]).ToList();
            // How far the kept share stands above what the regions alone call for, as a log ratio:
            // where the drivers work, the countries they push stand higher.
            var lifted = counted.Select(id => plainAim[id][i] > 0f ? MathF.Log(end[id][i] / plainAim[id][i]) : 0f).ToList();
            // What the drivers of all ideologies together leave this one, after the shares are scaled
            // back to one: a push every ideology gets lifts none of them.
            var intended = counted.Select(id => plainAim[id][i] > 0f ? MathF.Log(bentAim[id][i] / plainAim[id][i]) : 0f).ToList();
            var active = pushes.Count(p => p != 0f);
            Console.WriteLine($"POPULARITY_DRIVER {ids[i],-18} pushing in {active} of {counted.Count}; push {Bands(pushes, signed: true)}; " +
                              $"r(push, ln(share / aim without drivers)) = {Correlation(pushes, lifted):0.00}; " +
                              $"r(net lift the drivers aim at, lift kept) = {Correlation(intended, lifted):0.00}; r(push, share - old share) = {Correlation(pushes, above):0.00}");
        }
        // `--popularity-probe <ideology>`: the countries behind one ideology's driver line.
        if (ctx.Arg("--popularity-probe") is { } probe && Array.FindIndex(ids, id => id == probe) is var at and >= 0)
        {
            var ideology = IdeologyCatalog.Of(probe);
            foreach (var id in counted.OrderByDescending(id => Push(c, c.NationById(id), ideology)).Take(12))
            {
                var n = c.NationById(id);
                var plain = PartyPolitics.AimOf(c, n, drivers: false)[at];
                var bent = PartyPolitics.AimOf(c, n)[at];
                Console.WriteLine($"POPULARITY_PROBE {n.Tag} push {Push(c, n, ideology):0.000} share {end[id][at]:0.000} aim {bent:0.000} aim-without-drivers {plain:0.000} " +
                                  $"start {start[id][at]:0.000} pushes of all: {string.Join(" ", ids.Select(x => Push(c, n, IdeologyCatalog.Of(x)).ToString("0.00", CultureInfo.InvariantCulture)))}");
            }
        }
        return 0;
    }

    /// <summary>
    /// The pass alone, on a world that stands still: 28 more days of reviews with nothing else
    /// running, so the caches every pass shares (the active list, the regions of a country, the
    /// live wars) are warm and what is left is this pass's own time and garbage. Popularity is put
    /// back afterwards, so the rest of the report reads the run as it was.
    /// </summary>
    private static void Isolated(Campaign c)
    {
        var kept = new Dictionary<int, (float[] P, float[] S, int Day)>();
        foreach (var n in c.Nations)
            if (n.Parties is { Initialized: true } s) kept[n.Id] = ((float[])s.Popularity.Clone(), (float[])s.Shock.Clone(), s.LastReviewDay);
        var hours = typeof(Campaign).GetProperty("ElapsedHours", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!;
        var day0 = c.ElapsedDays;
        PartyPolitics.Tick(c); // a warm-up day, then the measured ones
        long bytes = 0;
        var clock = new System.Diagnostics.Stopwatch();
        const int Days = 28;
        for (var d = 1; d <= Days; d++)
        {
            hours.SetValue(c, (long)(day0 + d) * 24L);
            var before = GC.GetAllocatedBytesForCurrentThread();
            clock.Start();
            PartyPolitics.Tick(c);
            clock.Stop();
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        hours.SetValue(c, (long)day0 * 24L);
        foreach (var n in c.Nations)
            if (kept.TryGetValue(n.Id, out var k))
            { n.Parties.Popularity = k.P; n.Parties.Shock = k.S; n.Parties.LastReviewDay = k.Day; }
        Console.WriteLine($"POPULARITY_COST the pass alone over {Days} still days: ms_per_day={clock.Elapsed.TotalMilliseconds / Days:0.0000} " +
                          $"bytes_per_day={bytes / (double)Days:0}");
    }

    private static bool Counted(Nation n) => n.Population > 0 && n.Movement is null;

    private static Dictionary<int, float[]> Snapshot(Campaign c)
    {
        var map = new Dictionary<int, float[]>();
        foreach (var n in c.ActiveNations)
            if (Counted(n) && n.Parties is { Initialized: true, Popularity: { } p }) map[n.Id] = (float[])p.Clone();
        return map;
    }

    private static float[] InstantShares(Campaign c, Nation n, string[] ids)
    {
        var shares = new float[ids.Length];
        foreach (var share in PoliticalMood.Shares(c, n))
        {
            var index = Array.FindIndex(ids, id => string.Equals(id, share.Ideology, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) shares[index] = share.Share;
        }
        return shares;
    }

    private static float Push(Campaign c, Nation n, IdeologyDefinition ideology)
    {
        var push = 0f;
        foreach (var rule in ideology.Drivers)
        {
            var value = ScriptedValues.TryRead(c, n, rule.Value, out var v) ? v : 0f;
            var x = rule.Below ? rule.Line - value : value - rule.Line;
            push += rule.Push * Math.Clamp(x / rule.Span, 0f, 1f);
        }
        return push;
    }

    private static int Leader(float[] p)
    {
        var best = 0;
        for (var i = 1; i < p.Length; i++) if (p[i] > p[best]) best = i;
        return best;
    }

    private static float Distance(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) sum += Math.Abs(a[i] - b[i]);
        return sum / 2f;
    }

    private static double Correlation(IReadOnlyList<float> x, IReadOnlyList<float> y)
    {
        var n = Math.Min(x.Count, y.Count);
        if (n < 3) return double.NaN;
        double mx = x.Take(n).Average(), my = y.Take(n).Average(), sxy = 0, sxx = 0, syy = 0;
        for (var i = 0; i < n; i++) { sxy += (x[i] - mx) * (y[i] - my); sxx += (x[i] - mx) * (x[i] - mx); syy += (y[i] - my) * (y[i] - my); }
        return sxx > 0 && syy > 0 ? sxy / Math.Sqrt(sxx * syy) : double.NaN;
    }

    private static string Bands(IReadOnlyCollection<float> values, bool signed = false, int digits = 3)
    {
        if (values.Count == 0) return "(none)";
        var sorted = values.OrderBy(v => v).ToArray();
        float At(double q) => sorted[(int)Math.Round(q * (sorted.Length - 1))];
        var shape = digits == 0 ? "0" : "0." + new string('0', digits);
        string F(float v) => v.ToString(signed ? $"+{shape};-{shape};{shape}" : shape, CultureInfo.InvariantCulture);
        return $"min {F(sorted[0])} p10 {F(At(.1))} p50 {F(At(.5))} p90 {F(At(.9))} max {F(sorted[^1])}";
    }
}
