using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// `--aging [days]`: does a day cost more in year ten than in year one, and what grew?
///
/// A thousand-year campaign is only playable if a day's cost does not climb with the calendar.
/// Two things make it climb: a pass whose work grows with history (it walks every war ever
/// fought, every memory ever made), and a collection that is appended to and never pruned. This
/// measures both, year by year: each pass's time and garbage per day against its first year, and
/// every collection held by the campaign, by its countries and by their relations, found by
/// reflection so a list nobody thought to name is still counted.
/// </summary>
internal static class AgingReport
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static int Run(Campaign c, int days, CoupsAndCommandersWatch watch = null)
    {
        c.IsPaused = false;
        PrintMemory(c, 0, saveSize: true);
        Dictionary<string, (double Ms, long Bytes)> firstYear = null;
        var firstSizes = Sizes(c);
        Console.WriteLine($"Aging: {days} day(s), step {c.TickHours}h.");
        var startedDay = c.ElapsedDays;
        var yearStart = 0;
        var nextYear = 365;
        SimProfiler.Reset();
        var gc0 = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var allocated = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        double worst = 0;
        while (c.ElapsedDays - startedDay < days)
        {
            var dayClock = Stopwatch.GetTimestamp();
            if (!SimulationReportProgress.TickDay(c, out var failure))
            { Console.WriteLine("AGING_FAIL " + failure); return 1; }
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(dayClock).TotalMilliseconds);
            watch?.Day(c);
            var day = c.ElapsedDays - startedDay;
            if (day < nextYear && day < days) continue;

            var span = day - yearStart;
            var passes = SimProfiler.All.ToDictionary(s => s.Name, s => (s.TotalMilliseconds / span, s.AllocatedBytes / span));
            firstYear ??= passes;
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            Console.WriteLine($"YEAR to day {day}: {clock.Elapsed.TotalMilliseconds / span:0.0} ms/day, worst day {worst:0} ms, " +
                              $"{bytes / 1024.0 / span:N0} kB/day, GC {GC.CollectionCount(0) - gc0.Item1}/{GC.CollectionCount(1) - gc0.Item2}/{GC.CollectionCount(2) - gc0.Item3}, " +
                              $"heap {GC.GetTotalMemory(false) / 1048576.0:N0} MB, countries {c.Nations.Count}, wars {c.Wars.Count(w => !w.Ended)}/{c.Wars.Count}");
            // Only the top level of the profile: nested scopes are indented and already inside a parent.
            var grown = passes.Where(p => !p.Key.StartsWith(" ", StringComparison.Ordinal))
                .Select(p => (Name: p.Key, Now: p.Value, Then: firstYear.GetValueOrDefault(p.Key)))
                .OrderByDescending(x => x.Now.Item1 - x.Then.Ms).Take(10);
            Console.WriteLine("  passes, ms/day now (year one) kB/day: " + string.Join("; ", grown.Select(x =>
                $"{x.Name.Trim()} {x.Now.Item1:0.0} ({x.Then.Ms:0.0}) {x.Now.Item2 / 1024.0:N0}")));
            var sizes = Sizes(c);
            var growers = sizes.Select(p => (p.Key, Now: p.Value, Then: firstSizes.GetValueOrDefault(p.Key)))
                .Where(x => x.Now > x.Then + 50 && x.Now > x.Then * 1.5)
                .OrderByDescending(x => x.Now - x.Then).Take(14);
            var nested = passes.Where(p => p.Key.StartsWith(" ", StringComparison.Ordinal))
                .Select(p => (Name: p.Key, Now: p.Value, Then: firstYear.GetValueOrDefault(p.Key)))
                .OrderByDescending(x => x.Now.Item1 - x.Then.Ms).Take(10);
            Console.WriteLine("  inner scopes grown: " + string.Join("; ", nested.Select(x =>
                $"{x.Name.Trim()} {x.Now.Item1:0.0} ({x.Then.Ms:0.0})")));
            Console.WriteLine("  collections grown since day 0: " + string.Join("; ", growers.Select(x => $"{x.Key} {x.Then:N0}->{x.Now:N0}")));

            // DOF_AGING_CSV=<file>: every pass and every collection, every year, so a stage that
            // grows slowly but is not among the ten fastest growers is still seen.
            if (Environment.GetEnvironmentVariable("DOF_AGING_CSV") is { Length: > 0 } csv)
            {
                var fresh = !System.IO.File.Exists(csv);
                using var writer = new System.IO.StreamWriter(csv, append: true);
                if (fresh) writer.WriteLine("kind,day_from,day_to,name,ms_per_day,kb_per_day,runs_per_day,count");
                var world = startedDay + day;
                writer.WriteLine(FormattableString.Invariant(
                    $"day,{startedDay + yearStart},{world},\"(whole day)\",{clock.Elapsed.TotalMilliseconds / span:0.###},{bytes / 1024.0 / span:0.#},0,0"));
                foreach (var sample in SimProfiler.All.OrderByDescending(s => s.TotalMilliseconds))
                    writer.WriteLine(FormattableString.Invariant(
                        $"pass,{startedDay + yearStart},{world},\"{sample.Name.Replace("\"", "'")}\",{sample.TotalMilliseconds / span:0.###},{sample.AllocatedBytes / 1024.0 / span:0.#},{(double)sample.Runs / span:0.##},0"));
                foreach (var size in sizes.OrderByDescending(p => p.Value))
                    writer.WriteLine(FormattableString.Invariant(
                        $"size,{startedDay + yearStart},{world},\"{size.Key}\",0,0,0,{size.Value}"));
            }

            if (Environment.GetEnvironmentVariable("DOF_AGING_SAVES") is { Length: > 0 } folder)
            {
                System.IO.Directory.CreateDirectory(folder);
                SaveSystem.Save(folder, $"aged_{day / 365}y", c, "bench");
            }
            // After the year's figures are taken and before the next year's clock starts: a full
            // collection and a save cost time that belongs to no simulated day.
            var year = day / 365;
            PrintMemory(c, day, saveSize: year is 1 or 10 or 20 or 30 || day >= days);
            SimProfiler.Reset();
            yearStart = day;
            nextYear = (day / 365 + 1) * 365;
            worst = 0;
            gc0 = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            allocated = GC.GetTotalAllocatedBytes(true);
            clock.Restart();
        }
        watch?.Finish(c);
        Console.WriteLine("AGING_FINGERPRINT " + CampaignFingerprint.Of(c));
        return 0;
    }

    /// <summary>
    /// `AGING_MEMORY`: what the run holds rather than what it churns (step E0 of
    /// docs/ERAS_AND_CHARACTERS_DESIGN_RU.md, measured in docs/ERAS_BASELINES_RU.md): the managed heap
    /// after a full collection, the process's resident memory, the history ledger (the journal the
    /// diet of step D1 thins), the chronicle, and on the named years the size of a save.
    /// </summary>
    private static void PrintMemory(Campaign c, int day, bool saveSize)
    {
        var heap = GC.GetTotalMemory(forceFullCollection: true);
        var (series, samples) = c.History.Size();
        var saveKb = -1L;
        if (saveSize)
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dof-aging-" + Environment.ProcessId);
            try
            {
                System.IO.Directory.CreateDirectory(folder);
                SaveSystem.Save(folder, "aging_probe", c, "bench");
                var file = System.IO.Path.Combine(folder, "aging_probe" + SaveSystem.Extension);
                if (System.IO.File.Exists(file)) saveKb = new System.IO.FileInfo(file).Length / 1024;
            }
            catch (Exception error) { Console.WriteLine("AGING_SAVE_FAIL " + error.Message); }
            finally
            {
                try { System.IO.Directory.Delete(folder, true); } catch { /* scratch only */ }
            }
        }
        Console.WriteLine(
            FormattableString.Invariant($"AGING_MEMORY day={day} year={day / 365.0:0.0} heap_mb={heap / 1048576.0:0.0} ") +
            FormattableString.Invariant($"working_set_mb={Environment.WorkingSet / 1048576.0:0.0} ledger_series={series} ledger_samples={samples} ") +
            FormattableString.Invariant($"chronicle={c.Chronicle.Entries.Count} nations={c.Nations.Count} retired={c.RetiredNations} ") +
            FormattableString.Invariant($"relations={c.Relations.Count + c.DormantRelations.Count} wars={c.Wars.Count} battles={c.Battles.Count} ") +
            FormattableString.Invariant($"save_kb={saveKb}"));
    }

    /// <summary>Every collection on the campaign, and summed over every country and relation, by field name.</summary>
    private static Dictionary<string, long> Sizes(Campaign c)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        Count(c, "Campaign.", sizes);
        foreach (var nation in c.Nations) Count(nation, "Nation.", sizes);
        foreach (var relation in Relations(c)) Count(relation, "Relation.", sizes);
        foreach (var war in c.Wars) Count(war, "War.", sizes);
        foreach (var state in c.States) Count(state, "State.", sizes);
        return sizes;
    }

    private static IEnumerable<object> Relations(Campaign c)
    {
        var field = typeof(Campaign).GetField("Relations", Fields) ?? (MemberInfo)null as FieldInfo;
        var value = field?.GetValue(c) ?? typeof(Campaign).GetProperty("Relations", Fields)?.GetValue(c);
        if (value is IDictionary dictionary) foreach (var item in dictionary.Values) yield return item;
        else if (value is IEnumerable list) foreach (var item in list) yield return item;
    }

    private static readonly Dictionary<Type, FieldInfo[]> Collections = new();

    private static void Count(object owner, string prefix, Dictionary<string, long> sizes)
    {
        if (owner is null) return;
        var type = owner.GetType();
        if (!Collections.TryGetValue(type, out var fields))
        {
            fields = type.GetFields(Fields).Where(f => typeof(ICollection).IsAssignableFrom(f.FieldType) ||
                f.FieldType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyCollection<>)))
                .Where(f => f.FieldType != typeof(string)).ToArray();
            Collections[type] = fields;
        }
        foreach (var field in fields)
        {
            var value = field.GetValue(owner);
            var count = value switch
            {
                ICollection collection => collection.Count,
                null => 0,
                _ => value.GetType().GetProperty("Count")?.GetValue(value) is int n ? n : 0
            };
            var key = prefix + field.Name.TrimStart('<').Split('>')[0];
            sizes[key] = sizes.GetValueOrDefault(key) + count;
        }
    }
}
