using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// The parties over a run (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.2-I.3.3 and I.9, step 5):
/// how many parties countries hold and how many count (1 / Σ S²) by party system, how often parties
/// are founded, split, merge and dissolve each year, how the names spread, what the pass costs a day
/// and what the parties add to a save. Distributions, not means: a mechanic with one outcome looks
/// exactly like a working mechanic in a log.
/// </summary>
internal static class PartiesReport
{
    [SimBenchReport("--parties", SimBenchPhase.PostOpening, Order = 398,
        Description = "Tick N days; print the parties' numbers by party system every 90 days, their foundings, splits, mergers and dissolutions a year, the cost of the Parties pass and the parties' share of a save")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var days = ctx.IntArg("--parties", 365);
        c.IsPaused = false;
        for (var day = 0; day < 7; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("PARTIES FAIL " + c.SimulationFault); return 1; }
        }
        Console.WriteLine($"PARTIES start day {c.ElapsedDays}, seed {ctx.Seed}");
        Slice(c, 0);
        var kinds = Enum.GetValues<PartyPolitics.PartyEvent>();
        var yearStart = (long[])PartyPolitics.Events.Clone();
        var runStart = (long[])PartyPolitics.Events.Clone();
        var perYear = new List<long[]>();
        SimProfiler.Reset();
        var dayMs = new List<float>(days);
        var dayBytes = new List<float>(days);
        double lastMs = 0;
        long lastBytes = 0;
        var bad = new List<string>();
        var startCountries = Counted(c).Select(n => n.Id).ToHashSet();
        var elections = new ElectionWatch(c);
        var namesSeen = new HashSet<string>(StringComparer.Ordinal);
        var templatesSeen = new HashSet<string>(StringComparer.Ordinal);
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("PARTIES FAIL " + c.SimulationFault); return 1; }
            if (SimProfiler.All.FirstOrDefault(s => s.Name == "parties") is { } today)
            {
                dayMs.Add((float)(today.TotalMilliseconds - lastMs));
                dayBytes.Add(today.AllocatedBytes - lastBytes);
                lastMs = today.TotalMilliseconds;
                lastBytes = today.AllocatedBytes;
            }
            if (day % 30 == 0) Invariants(c, day, bad);
            elections.Observe(c, day, bad);
            foreach (var n in Counted(c))
                foreach (var p in n.Parties.Parties)
                {
                    namesSeen.Add(p.NameKey);
                    if (p.Template.Length > 0) templatesSeen.Add(p.Template);
                }
            if (day % 90 == 0 || day == days) Slice(c, day);
            if (day % 365 == 0 || day == days)
            {
                var now = (long[])PartyPolitics.Events.Clone();
                var delta = now.Zip(yearStart, (a, b) => a - b).ToArray();
                perYear.Add(delta);
                var span = day % 365 == 0 ? 365 : day % 365;
                Console.WriteLine($"PARTIES year {perYear.Count} ({span} days): " +
                                  string.Join(", ", kinds.Select(k => $"{k} {delta[(int)k]}")) + "; " + LifeShares(delta));
                elections.Year(perYear.Count, delta);
                yearStart = now;
            }
        }
        var total = PartyPolitics.Events.Zip(runStart, (a, b) => a - b).ToArray();
        long life = total[(int)PartyPolitics.PartyEvent.Founded] + total[(int)PartyPolitics.PartyEvent.Split] +
                    total[(int)PartyPolitics.PartyEvent.Merged] + total[(int)PartyPolitics.PartyEvent.Dissolved];
        var years = days / 365.0;
        Console.WriteLine($"PARTIES_LIFE days={days} " + string.Join(" ", kinds.Select(k =>
            $"{k.ToString().ToLowerInvariant()}={total[(int)k]} ({total[(int)k] / Math.Max(1e-9, years):0.0}/yr)")));
        var shares = new[] { PartyPolitics.PartyEvent.Founded, PartyPolitics.PartyEvent.Split, PartyPolitics.PartyEvent.Merged, PartyPolitics.PartyEvent.Dissolved }
            .Select(k => (k, share: life > 0 ? total[(int)k] / (double)life : 0)).ToList();
        Console.WriteLine("PARTIES_LIFE shares of the four lives: " + string.Join(", ", shares.Select(s => $"{s.k} {s.share:0.00}")) +
                          (shares.All(s => s.share > 0 && s.share <= 0.5) ? " (each > 0 and none over half)" : " (OUT OF BAND: a kind is absent or over half)"));
        // I.9.6: every kind each year and none over half of the year's events.
        var yearsOut = perYear.Select((delta, index) => (delta, index)).Where(y => !LifeInBand(y.delta)).Select(y => y.index + 1).ToList();
        Console.WriteLine($"PARTIES_LIFE years in band: {perYear.Count - yearsOut.Count} of {perYear.Count}" +
                          (yearsOut.Count == 0 ? "" : " (out: year " + string.Join(", ", yearsOut) + ")"));
        elections.Print(c, total, years);
        Console.WriteLine($"PARTIES names: {namesSeen.Count} distinct names borne, {templatesSeen.Count} templates used ({string.Join(" ", templatesSeen.OrderBy(t => t))})");
        Console.WriteLine($"PARTIES invariants every 30 days: {(bad.Count == 0 ? "all held" : bad.Count + " broken: " + string.Join(" | ", bad.Take(6)))}");
        var sample = SimProfiler.All.FirstOrDefault(s => s.Name == "parties");
        Console.WriteLine($"PARTIES_COST days={days} mean_ms_per_day={(sample?.TotalMilliseconds ?? 0) / Math.Max(1, days):0.0000} " +
                          $"per day: ms {Bands(dayMs, 4)}; bytes {Bands(dayBytes, 0)}");
        SaveSize(c);
        return bad.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Elections from parties (step 6, I.3.4 and I.9.6): how many a year, how often the ruling party
    /// lost, how big the governments were, how often a multi-party country's course and its ruling
    /// party changed, and every day the government's own invariants - seats that sum to one, a course
    /// a party in government holds, a majority or a minority it knows about.
    /// </summary>
    private sealed class ElectionWatch
    {
        private readonly long[] sizes = (long[])PartyPolitics.GovernmentSizes.Clone();
        private readonly Dictionary<int, string> course = new();
        private readonly Dictionary<int, string> ruling = new();
        private readonly Dictionary<int, int> courseChanges = new();
        private readonly Dictionary<int, int> rulingChanges = new();
        private static readonly PartyPolitics.PartyEvent[] Kinds =
        {
            PartyPolitics.PartyEvent.Election, PartyPolitics.PartyEvent.ElectionLost, PartyPolitics.PartyEvent.Government,
            PartyPolitics.PartyEvent.Coalition, PartyPolitics.PartyEvent.Minority, PartyPolitics.PartyEvent.CourseChanged,
            PartyPolitics.PartyEvent.PartnerLeft, PartyPolitics.PartyEvent.SnapElection
        };

        public ElectionWatch(Campaign c)
        {
            foreach (var n in Multi(c))
            {
                course[n.Id] = n.Ideology;
                ruling[n.Id] = PartyPolitics.RulingOf(n)?.Id ?? "";
                courseChanges[n.Id] = 0;
                rulingChanges[n.Id] = 0;
            }
        }

        private static IEnumerable<Nation> Multi(Campaign c) =>
            Counted(c).Where(n => PoliticsCore.GovernmentOf(n).PartySystem == PartySystemKind.Multi);

        public void Observe(Campaign c, int day, List<string> bad)
        {
            foreach (var n in Multi(c))
            {
                var now = PartyPolitics.RulingOf(n)?.Id ?? "";
                if (course.TryGetValue(n.Id, out var was) && was != n.Ideology) courseChanges[n.Id] = courseChanges.GetValueOrDefault(n.Id) + 1;
                if (ruling.TryGetValue(n.Id, out var before) && before != now) rulingChanges[n.Id] = rulingChanges.GetValueOrDefault(n.Id) + 1;
                course[n.Id] = n.Ideology;
                ruling[n.Id] = now;
                if (day % 30 != 0 || !c.Defines.PartyElections) continue;
                var s = n.Parties;
                var parties = s.Parties;
                var seats = parties.Sum(p => (double)p.Seats);
                if (seats > 0 && Math.Abs(seats - 1) > 1e-3) bad.Add($"day {day} {n.Tag}: seats sum {seats:0.0000}");
                var government = parties.Where(p => p.Role is PartyRole.Ruling or PartyRole.Partner).Sum(p => (double)p.Seats);
                if (seats > 0 && government <= 0.5 && !s.Minority && s.CoalitionDeadlineDay < 0) bad.Add($"day {day} {n.Tag}: government {government:0.00} of the seats, no minority, no deadline");
                if (!parties.Any(p => p.Role is PartyRole.Ruling or PartyRole.Partner && p.Ideology == n.Ideology)) bad.Add($"day {day} {n.Tag}: course {n.Ideology} held by no party in government");
                if (parties.Any(p => p.Role == PartyRole.Partner && p.Status != PartyStatus.Legal)) bad.Add($"day {day} {n.Tag}: a partner that is not legal");
            }
        }

        public void Year(int year, long[] delta) =>
            Console.WriteLine($"ELECTIONS year {year}: " + string.Join(", ", Kinds.Select(k => $"{k} {delta[(int)k]}")) +
                              $"; ruling party lost {Share(delta[(int)PartyPolitics.PartyEvent.ElectionLost], delta[(int)PartyPolitics.PartyEvent.Election])}");

        public void Print(Campaign c, long[] total, double years)
        {
            long T(PartyPolitics.PartyEvent k) => total[(int)k];
            Console.WriteLine($"ELECTIONS_SUMMARY years={years:0.00} " + string.Join(" ", Kinds.Select(k =>
                $"{k.ToString().ToLowerInvariant()}={T(k)} ({T(k) / Math.Max(1e-9, years):0.0}/yr)")));
            Console.WriteLine($"ELECTIONS_SUMMARY ruling party lost {Share(T(PartyPolitics.PartyEvent.ElectionLost), T(PartyPolitics.PartyEvent.Election))} of elections " +
                              $"(won {Share(T(PartyPolitics.PartyEvent.Election) - T(PartyPolitics.PartyEvent.ElectionLost), T(PartyPolitics.PartyEvent.Election))}); " +
                              $"governments with partners {Share(T(PartyPolitics.PartyEvent.Coalition), T(PartyPolitics.PartyEvent.Government))}, " +
                              $"minority {Share(T(PartyPolitics.PartyEvent.Minority), T(PartyPolitics.PartyEvent.Government))}");
            var now = PartyPolitics.GovernmentSizes;
            Console.WriteLine("ELECTIONS_SUMMARY parties in a government put together: " +
                              string.Join(" ", Enumerable.Range(1, now.Length - 1).Select(k => $"{k}:{now[k] - sizes[k]}")));
            var counts = courseChanges.Values.Select(v => (float)v).ToList();
            var rulers = rulingChanges.Values.Select(v => (float)v).ToList();
            Console.WriteLine($"ELECTIONS_SUMMARY multi-party countries {counts.Count}: course changes per country {Bands(counts, 0)}, " +
                              $"none {counts.Count(v => v == 0)} ({Share(counts.Count(v => v == 0), counts.Count)}); " +
                              $"ruling party changes per country {Bands(rulers, 0)}, none {rulers.Count(v => v == 0)}");
            var seated = Multi(c).Where(n => n.Parties.Parties.Any(p => p.Seats > 0)).ToList();
            var share = seated.Select(n => (float)n.Parties.Parties.Where(p => p.Role is PartyRole.Ruling or PartyRole.Partner).Sum(p => p.Seats)).ToList();
            Console.WriteLine($"ELECTIONS_SUMMARY at the end: {seated.Count} seated countries, government seats {Bands(share, 2)}, " +
                              $"minority {seated.Count(n => n.Parties.Minority)}, seeking a partner {seated.Count(n => n.Parties.CoalitionDeadlineDay >= 0)}, " +
                              $"partners {seated.Sum(n => n.Parties.Parties.Count(p => p.Role == PartyRole.Partner))} " +
                              $"({seated.Sum(n => n.Parties.Parties.Count(p => p.Role == PartyRole.Partner && p.PromiseId.Length > 0))} on a promise); " +
                              $"courses not the ruling party's {seated.Count(n => PartyPolitics.RulingOf(n)?.Ideology != n.Ideology)}");
        }

        private static string Share(long part, long whole) => whole > 0 ? (part / (double)whole).ToString("0.00", CultureInfo.InvariantCulture) : "-";
    }

    private static readonly PartyPolitics.PartyEvent[] Lives =
        { PartyPolitics.PartyEvent.Founded, PartyPolitics.PartyEvent.Split, PartyPolitics.PartyEvent.Merged, PartyPolitics.PartyEvent.Dissolved };

    private static bool LifeInBand(long[] delta)
    {
        var all = Lives.Sum(k => delta[(int)k]);
        return all > 0 && Lives.All(k => delta[(int)k] > 0 && delta[(int)k] <= 0.5 * all);
    }

    private static string LifeShares(long[] delta)
    {
        var all = Lives.Sum(k => delta[(int)k]);
        return "shares " + string.Join(" ", Lives.Select(k => $"{k} {(all > 0 ? delta[(int)k] / (double)all : 0):0.00}")) +
               (LifeInBand(delta) ? " (in band)" : " (OUT OF BAND)");
    }

    private static IEnumerable<Nation> Counted(Campaign c) =>
        c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null && n.Parties is { Initialized: true, Parties.Count: > 0 });

    private static void Slice(Campaign c, int day)
    {
        var bySystem = new Dictionary<PartySystemKind, (List<float> Count, List<float> Effective, List<float> Ruling, List<float> Represented)>();
        var leading = new Dictionary<PartySystemKind, int>();
        var underground = 0;
        var all = 0;
        foreach (var n in Counted(c))
        {
            var kind = PoliticsCore.GovernmentOf(n).PartySystem;
            if (!bySystem.TryGetValue(kind, out var lists)) bySystem[kind] = lists = (new(), new(), new(), new());
            var parties = n.Parties.Parties;
            // Shares of those who follow a party, as an election would count them.
            var represented = parties.Sum(p => (double)p.Support);
            var squares = represented > 0 ? parties.Sum(p => p.Support / represented * (p.Support / represented)) : 0;
            lists.Count.Add(parties.Count);
            lists.Effective.Add(squares > 0 ? (float)(1.0 / squares) : 0f);
            lists.Ruling.Add(represented > 0 ? (float)(parties.Where(p => p.Role == PartyRole.Ruling).Sum(p => p.Support) / represented) : 0f);
            lists.Represented.Add((float)represented);
            if (parties.Count > 0 && parties.OrderByDescending(p => p.Support).First().Role == PartyRole.Ruling)
                leading[kind] = leading.GetValueOrDefault(kind) + 1;
            underground += parties.Count(p => p.Status != PartyStatus.Legal);
            all += parties.Count;
        }
        foreach (var (kind, lists) in bySystem.OrderBy(p => p.Key))
            Console.WriteLine($"PARTIES day +{day} {kind,-6} {lists.Count.Count,3} countries: parties {Bands(lists.Count, 0)}; " +
                              $"effective 1/ΣS² {Bands(lists.Effective, 2)}; ruling share of the represented {Bands(lists.Ruling, 2)}; represented ΣS {Bands(lists.Represented, 2)}; " +
                              $"ruling largest in {leading.GetValueOrDefault(kind)} of {lists.Count.Count}");
        Console.WriteLine($"PARTIES day +{day}: {all} parties, {underground} underground or banned");
        // What the lives wait on: cohesion (splits under SplitCohesion, with support over SplitSupport),
        // small legal parties (mergers under MergeSupport), and whether the party in power leads.
        var every = Counted(c).SelectMany(n => n.Parties.Parties).ToList();
        var d = c.Defines;
        var countries = Counted(c).ToList();
        var leads = countries.Count(n => n.Parties.Parties.OrderByDescending(p => p.Support).First().Role == PartyRole.Ruling);
        Console.WriteLine($"PARTIES day +{day}: cohesion {Bands(every.Select(p => p.Cohesion).ToList(), 2)}; " +
                          $"{every.Count(p => p.Cohesion < d.SplitCohesion)} under {d.SplitCohesion} ({every.Count(p => p.Cohesion < d.SplitCohesion && p.Support > d.SplitSupport)} of them over {d.SplitSupport:0%}); " +
                          $"{every.Count(p => p.Status == PartyStatus.Legal && p.Role != PartyRole.Ruling && p.Support < d.MergeSupport)} legal parties out of power under {d.MergeSupport:0%}; " +
                          $"organisation {Bands(every.Select(p => p.Organisation).ToList(), 2)}; the ruling party leads in {leads} of {countries.Count}");
    }

    private static void Invariants(Campaign c, int day, List<string> bad)
    {
        foreach (var n in Counted(c))
        {
            var s = n.Parties;
            var parties = s.Parties;
            var cap = Math.Min(c.Defines.PartyMaximum, PoliticsCore.GovernmentOf(n).MaxParties);
            var sum = parties.Sum(p => (double)p.Support);
            var rulers = parties.Count(p => p.Role == PartyRole.Ruling);
            if (parties.Count > Math.Max(1, cap)) bad.Add($"day {day} {n.Tag}: {parties.Count} parties over {cap}");
            if (rulers != 1) bad.Add($"day {day} {n.Tag}: {rulers} ruling parties");
            if (Math.Abs(sum + s.Unrepresented - 1) > 1e-3) bad.Add($"day {day} {n.Tag}: ΣS {sum:0.0000} + nobody {s.Unrepresented:0.0000} ≠ 1");
            if (!string.Equals(s.GoverningIdeology, n.Ideology, StringComparison.Ordinal)) bad.Add($"day {day} {n.Tag}: governing {s.GoverningIdeology} ≠ {n.Ideology}");
            if (parties.Any(p => p.Role == PartyRole.Wing)) bad.Add($"day {day} {n.Tag}: a wing before step 8a");
        }
    }

    /// <summary>The save with and without the parties' lists: what step 5 adds to a file on disk (compressed as the game writes it).</summary>
    private static void SaveSize(Campaign c)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-parties-size-" + Guid.NewGuid().ToString("N"));
        try
        {
            long Size(string slot)
            {
                SaveSystem.Save(folder, slot, c, "bench");
                return Directory.EnumerateFiles(folder, slot + "*").Sum(f => new FileInfo(f).Length);
            }
            var with = Size("with");
            var stash = new Dictionary<int, List<Party>>();
            foreach (var n in c.Nations.Where(n => n.Parties?.Parties is { Count: > 0 }))
            {
                stash[n.Id] = n.Parties.Parties;
                n.Parties.Parties = new List<Party>();
            }
            var without = Size("without");
            foreach (var (id, list) in stash) c.NationById(id).Parties.Parties = list;
            var count = stash.Values.Sum(l => l.Count);
            Console.WriteLine($"PARTIES_SAVE with {with:N0} bytes, without the parties {without:N0}: +{with - without:N0} bytes " +
                              $"({(with - without) / (double)Math.Max(1, without):0.0%}) for {count} parties in {stash.Count} countries");
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static string Bands(IReadOnlyCollection<float> values, int digits)
    {
        if (values.Count == 0) return "(none)";
        var sorted = values.OrderBy(v => v).ToArray();
        float At(double q) => sorted[(int)Math.Round(q * (sorted.Length - 1))];
        var shape = digits == 0 ? "0" : "0." + new string('0', digits);
        string F(float v) => v.ToString(shape, CultureInfo.InvariantCulture);
        return $"min {F(sorted[0])} p10 {F(At(.1))} p50 {F(At(.5))} p90 {F(At(.9))} max {F(sorted[^1])}";
    }
}
