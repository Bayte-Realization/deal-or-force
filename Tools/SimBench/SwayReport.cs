using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Foreign sway over a run, step 9 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.3.2, II.9, II.10):
/// the passive base alone, before any programme. Every 90 days: how many countries have stakes and
/// presence, how the points spread between powers, which sources make them, how the largest holder
/// changes, the pair terms of opinion; at the end the passive bands and what the ForeignSway line of
/// the day's profile costs. Distributions, not means: a mechanic with one outcome looks exactly like
/// a working mechanic in a log.
/// </summary>
internal static class SwayReport
{
    private static readonly string[] SourceNames =
        { "trade", "mission", "organisations", "overlord", "aid", "proxy", "identity", "esteem" };

    [SimBenchReport("--sway", SimBenchPhase.PostOpening, Order = 399,
        Description = "Tick N days (default 3650); every 90 days print the spread of foreign sway's stakes, sources, thresholds and opinion terms; at the end the passive bands and the cost of the ForeignSway pass")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var days = ctx.IntArg("--sway", 3650);
        var every = Math.Max(1, ctx.IntArg("--sway-every", 90));
        c.IsPaused = false;
        Console.WriteLine($"SWAY seed {ctx.Seed}, {days} days, a snapshot every {every}; enabled {ForeignSway.Enabled(c)}; version {c.SwayVersion}");
        // The first day fills the world (II.8); its cost is the migration's, reported apart.
        SimProfiler.Reset();
        c.TickDay();
        if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("SWAY FAIL " + c.SimulationFault); return 1; }
        var fill = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway");
        Console.WriteLine($"SWAY_TIES day {c.ElapsedDays}: trade agreements {c.Relations.Values.Count(r => r.TradeAgreement)}, " +
                          $"missions {c.Relations.Values.Count(r => r.MissionByA != null || r.MissionByB != null)}, " +
                          $"proxy backings in force {c.Sponsorships.Count(s => !s.Ended)}, organisations {c.Organizations.Count(o => !o.Dissolved)}, " +
                          $"subjects {c.Nations.Count(n => n.IsSubject)}");
        Console.WriteLine($"SWAY_FILL day {c.ElapsedDays}: version {c.SwayVersion}, {fill?.TotalMilliseconds ?? 0:0.000} ms, {fill?.AllocatedBytes ?? 0:N0} bytes");
        var start = Holders(c);
        var previousStakes = Pairs(c);
        var firstSnapshot = Snapshot(c, 0, start, start, previousStakes, previousStakes);
        var snapshots = new List<Shot> { firstSnapshot };
        SimProfiler.Reset();
        var dayMs = new List<float>(days);
        var dayBytes = new List<float>(days);
        double lastMs = 0;
        long lastBytes = 0;
        var previousHolders = start;
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("SWAY FAIL " + c.SimulationFault); return 1; }
            if (SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway") is { } today)
            {
                dayMs.Add((float)(today.TotalMilliseconds - lastMs));
                dayBytes.Add(today.AllocatedBytes - lastBytes);
                lastMs = today.TotalMilliseconds;
                lastBytes = today.AllocatedBytes;
            }
            if (day % every != 0 && day != days) continue;
            var holders = Holders(c);
            var stakes = Pairs(c);
            snapshots.Add(Snapshot(c, day, start, previousHolders, previousStakes, stakes));
            previousHolders = holders;
            previousStakes = stakes;
        }

        var sample = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway");
        Console.WriteLine($"SWAY_COST days={days} ms={sample?.TotalMilliseconds ?? 0:0.0} mean_ms_per_day={(sample?.TotalMilliseconds ?? 0) / Math.Max(1, days):0.0000} " +
                          $"alloc_bytes={sample?.AllocatedBytes ?? 0:N0} mean_bytes_per_day={(sample?.AllocatedBytes ?? 0) / (double)Math.Max(1, days):0}");
        Console.WriteLine($"SWAY_COST per day: ms {Bands(dayMs, digits: 4)}; bytes {Bands(dayBytes, digits: 0)}");
        var median = dayMs.Count == 0 ? 0f : dayMs.OrderBy(v => v).ElementAt(dayMs.Count / 2);
        var steadyBytes = dayBytes.Count == 0 ? 0f : dayBytes.OrderBy(v => v).ElementAt(dayBytes.Count / 2);

        // The passive bands of step 9 (the design's II.10 bands with programmes come with step 10):
        // spread between powers and countries, the sources each doing something, turnover, the
        // invariants of a base without programmes, and the cost.
        var last = snapshots[^1];
        var all = snapshots.Skip(1).ToList();
        var creating = new[] { (int)SwaySource.TradeAgreement, (int)SwaySource.Mission, (int)SwaySource.Overlord, (int)SwaySource.Aid, (int)SwaySource.ProxySponsor };
        var endHolders = Holders(c);
        var both = endHolders.Keys.Where(start.ContainsKey).ToList();
        var holderChanged = both.Count == 0 ? 0f : both.Count(id => start[id] != endHolders[id]) / (float)both.Count;
        var bands = new List<(string Name, string Value, bool Ok)>
        {
            ("countries with a stake 50-100%", Pc(last.WithStake), last.WithStake is >= .5f and <= 1f),
            ("countries with someone's presence 20-90%", Pc(last.WithPresence), last.WithPresence is >= .2f and <= .9f),
            ("countries with presence of two powers or more >= 5%", Pc(last.MultiPresence), last.MultiPresence >= .05f),
            ("points of the two largest powers < 50% (every snapshot)", Pc(all.Max(s => s.TopTwoShare)), all.All(s => s.TopTwoShare < .5f)),
            ("largest stake held by one power in <= 25% of countries (every snapshot)", Pc(all.Max(s => s.TopHolderShare)), all.All(s => s.TopHolderShare <= .25f)),
            ("powers with presence somewhere >= 15", last.PowersWithPresence.ToString(CultureInfo.InvariantCulture), last.PowersWithPresence >= 15),
            ("each creating source in >= 0.5% of stakes, none in all (< 95%)",
                string.Join(" ", creating.Select(i => $"{SourceNames[i]} {Pc(last.SourceShare[i])}")),
                creating.All(i => last.SourceShare[i] >= .005f && last.SourceShare[i] < .95f)),
            ("largest holder changed over the run in >= 5% of countries held at both ends", $"{Pc(holderChanged)} of {both.Count}", holderChanged >= .05f),
            ("largest holder changes every 90 days (median >= 1 country)", Median(all.Select(s => (float)s.HolderChanged)).ToString("0", CultureInfo.InvariantCulture),
                Median(all.Select(s => (float)s.HolderChanged)) >= 1f),
            ("stakes entering and leaving each 90 days (median >= 1)",
                $"in {Median(all.Select(s => (float)s.Entered))} out {Median(all.Select(s => (float)s.Left))}",
                Median(all.Select(s => (float)s.Entered)) >= 1 && Median(all.Select(s => (float)s.Left)) >= 1),
            ("no weight or sphere from the passive base alone", $"weight {all.Max(s => s.Tiers[2])} sphere {all.Max(s => s.Tiers[3])}",
                all.All(s => s.Tiers[2] == 0 && s.Tiers[3] == 0)),
            ("at most 6 stakes and passive <= 25 everywhere", $"stakes {all.Max(s => s.MostStakes)} passive {all.Max(s => s.MostPassive):0.00}",
                all.All(s => s.MostStakes <= 6 && s.MostPassive <= 25.0001f)),
            ("ForeignSway line: median <= 0.15 ms a day", $"{median:0.0000} ms", median <= .15f),
            ("no steady garbage: median day <= 1 KB", $"{steadyBytes:0} bytes", steadyBytes <= 1024f)
        };
        foreach (var (name, value, ok) in bands)
            Console.WriteLine($"SWAY_BAND {(ok ? "PASS" : "MISS")} {name}: {value}");
        Console.WriteLine($"SWAY_BANDS seed {ctx.Seed}: {bands.Count(b => b.Ok)} of {bands.Count} held");
        return 0;
    }

    private sealed class Shot
    {
        public float WithStake, WithPresence, MultiPresence, TopTwoShare, TopHolderShare, HolderChangedSinceStart;
        public int PowersWithPresence, Entered, Left, MostStakes, HolderChanged;
        public float MostPassive;
        public int[] Tiers = new int[4];
        public float[] SourceShare = new float[ForeignSway.SourceCount];
    }

    private static Shot Snapshot(Campaign c, int day, Dictionary<int, int> start, Dictionary<int, int> previous,
        HashSet<long> previousStakes, HashSet<long> stakes)
    {
        var shot = new Shot();
        var countries = c.Nations.Where(n => ForeignSway.IsCountry(c, n)).ToList();
        var perCountry = new List<float>();
        var largest = new List<float>();
        var passive = new List<float>();
        var weekly = new List<float>();
        var points = new Dictionary<int, float>();
        var presence = new HashSet<int>();
        int withStake = 0, withPresence = 0, multi = 0;
        foreach (var n in countries)
        {
            var list = n.SwayStakes;
            var count = list?.Count ?? 0;
            perCountry.Add(count);
            shot.MostStakes = Math.Max(shot.MostStakes, count);
            if (count == 0) continue;
            withStake++;
            var present = 0;
            foreach (var s in list)
            {
                points[s.Actor] = points.GetValueOrDefault(s.Actor) + s.Stake;
                shot.Tiers[Math.Min((int)s.Tier, 3)]++;
                passive.Add(s.Passive);
                weekly.Add(s.WeeklyDelta);
                shot.MostPassive = MathF.Max(shot.MostPassive, s.Passive);
                if (s.Tier < 1) continue;
                present++;
                presence.Add(s.Actor);
            }
            if (present > 0) withPresence++;
            if (present > 1) multi++;
            largest.Add(ForeignSway.Largest(n).Stake);
        }
        var total = points.Values.Sum();
        var topTwo = points.Values.OrderByDescending(v => v).Take(2).Sum();
        shot.WithStake = countries.Count == 0 ? 0 : withStake / (float)countries.Count;
        shot.WithPresence = countries.Count == 0 ? 0 : withPresence / (float)countries.Count;
        shot.MultiPresence = countries.Count == 0 ? 0 : multi / (float)countries.Count;
        shot.TopTwoShare = total <= 0 ? 0 : topTwo / total;
        shot.PowersWithPresence = presence.Count;
        var census = ForeignSway.SourceCensus(c, out var counted);
        for (var i = 0; i < census.Length; i++) shot.SourceShare[i] = counted == 0 ? 0 : census[i] / (float)counted;
        var holders = Holders(c);
        var changed = holders.Count(h => start.TryGetValue(h.Key, out var was) && was != h.Value);
        var sinceLast = holders.Count(h => previous.TryGetValue(h.Key, out var was) && was != h.Value);
        shot.HolderChangedSinceStart = start.Count == 0 ? 0 : changed / (float)start.Count;
        shot.HolderChanged = sinceLast;
        var byHolder = holders.GroupBy(h => h.Value).Select(g => (Actor: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        shot.TopHolderShare = holders.Count == 0 || byHolder.Count == 0 ? 0f : byHolder[0].Count / (float)holders.Count;
        shot.Entered = stakes.Count(p => !previousStakes.Contains(p));
        shot.Left = previousStakes.Count(p => !stakes.Contains(p));
        var terms = c.Relations.Values.Where(r => r.SwayOpinion != 0f).Select(r => r.SwayOpinion).ToList();
        var leaders = points.OrderByDescending(p => p.Value).Take(5)
            .Select(p => $"{c.NationById(p.Key)?.Tag ?? "?"} {(total <= 0 ? 0 : p.Value / total):P1}");

        Console.WriteLine($"SWAY day +{day}: {countries.Count} countries; with a stake {Pc(shot.WithStake)}, with presence {Pc(shot.WithPresence)}, " +
                          $"with two powers present {Pc(shot.MultiPresence)}; powers present somewhere {shot.PowersWithPresence}; " +
                          $"tiers 0/1/2/3 {shot.Tiers[0]}/{shot.Tiers[1]}/{shot.Tiers[2]}/{shot.Tiers[3]}");
        Console.WriteLine($"SWAY_SPREAD day +{day}: stakes per country {Bands(perCountry, digits: 0)}; largest stake {Bands(largest, digits: 1)}; " +
                          $"passive {Bands(passive, digits: 1)}; weekly change {Bands(weekly, digits: 2, signed: true)}");
        Console.WriteLine($"SWAY_POWERS day +{day}: two largest hold {Pc(shot.TopTwoShare)} of {total:0} points; first five {string.Join(", ", leaders)}; " +
                          $"largest stake held most often by {(byHolder.Count == 0 ? "-" : c.NationById(byHolder[0].Actor)?.Tag)} in {Pc(shot.TopHolderShare)} of {holders.Count} countries");
        Console.WriteLine($"SWAY_SOURCES day +{day} ({counted} stakes): " +
                          string.Join(" ", SourceNames.Select((n, i) => $"{n} {Pc(shot.SourceShare[i])}")));
        Console.WriteLine($"SWAY_TURNOVER day +{day}: largest holder changed since the last snapshot in {sinceLast}, since the start in {changed} of {start.Count}; " +
                          $"stakes entered {shot.Entered}, left {shot.Left}");
        Console.WriteLine($"SWAY_OPINION day +{day}: {terms.Count} pairs with a term, {Bands(terms, digits: 2)}");
        return shot;
    }

    /// <summary>For each country with a stake, the power holding its largest.</summary>
    private static Dictionary<int, int> Holders(Campaign c)
    {
        var holders = new Dictionary<int, int>();
        foreach (var n in c.Nations)
            if (ForeignSway.IsCountry(c, n) && ForeignSway.Largest(n) is { } top) holders[n.Id] = top.Actor;
        return holders;
    }

    private static HashSet<long> Pairs(Campaign c)
    {
        var set = new HashSet<long>();
        foreach (var n in c.Nations)
            if (n?.SwayStakes is { } list)
                foreach (var s in list) set.Add(((long)n.Id << 32) | (uint)s.Actor);
        return set;
    }

    private static string Pc(float share) => (share * 100f).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length == 0 ? 0f : sorted[sorted.Length / 2];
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
