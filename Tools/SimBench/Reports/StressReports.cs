using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>
/// The engine at a thousand countries and more (docs/STRESS_1000_COUNTRIES_RU.md).
///
/// <c>--split-regions &lt;N|all&gt;</c> is a modifier: once the map is attached, regions are let go
/// of their countries one at a time until the world holds N countries with land, or until every
/// region that may be released is a country of its own. Each one goes through the release the
/// game itself offers a player (<see cref="CountryRelease.Release"/>, as an independent
/// state), so a new country gets what a released country gets: a tag, a name, a ruler, the
/// share of the parent's treasury and research, the defecting divisions, a capital. Which
/// region goes next is decided by a shuffle of the regions in map order with the campaign's own
/// random stream, so a seed gives the same world every time. Nothing here runs in the game.
///
/// <c>--stress [days] [warm]</c> measures what such a world costs: a warm-up, then the days
/// timed stage by stage (wall time; the simulation thread's processor time for the whole run),
/// the garbage, the collections, the peak heap, and a save written and read back.
/// </summary>
internal static class StressReports
{
    /// <summary>Countries that hold a province: what "the number of countries" means here.</summary>
    internal static int LivingCountries(Campaign campaign) =>
        campaign.Nations.Count(nation => campaign.HasOwnedLand(nation));

    /// <summary>Applies <c>--split-regions</c>; zero when absent or done.</summary>
    internal static int ApplySplit(SimBenchContext ctx)
    {
        var spec = ctx.Arg("--split-regions");
        if (spec is null) return 0;
        var campaign = ctx.Campaign;
        if (campaign.ProvinceMap is null)
        {
            Console.WriteLine("  --split-regions: the map is not attached; nothing to split.");
            return 2;
        }
        var all = string.Equals(spec, "all", StringComparison.OrdinalIgnoreCase);
        if (!all && (!int.TryParse(spec, out var wanted) || wanted <= 0))
        {
            Console.WriteLine("  --split-regions takes a number of countries or 'all'.");
            return 2;
        }
        var target = all ? int.MaxValue : int.Parse(spec);
        var clock = Stopwatch.StartNew();
        var living = LivingCountries(campaign);
        var before = living;

        // Every region in map order, then shuffled by the campaign's own stream (Fisher-Yates):
        // the same seed releases the same regions in the same order.
        var order = campaign.States.OrderBy(state => state.MapIndex).Select(state => state.MapIndex).ToList();
        for (var index = order.Count - 1; index > 0; index--)
        {
            var swap = campaign.Random.Range(0, index + 1);
            (order[index], order[swap]) = (order[swap], order[index]);
        }

        var released = 0;
        var refused = new Dictionary<string, int>(StringComparer.Ordinal);
        var slowest = 0.0;
        var step = Stopwatch.StartNew();
        // A parent that is a subject cannot release (CanRelease); its regions wait for a second
        // pass in case its overlord let it go meanwhile - it never does here, but the count says so.
        foreach (var mapIndex in order)
        {
            if (living >= target) break;
            var state = campaign.StateByMapIndex(mapIndex);
            if (state is null || state.Population <= 0 || LakeRegions.IsWaterState(state)) continue;
            var parent = campaign.NationByMapIndex(state.NationMapIndex);
            if (parent is null) continue;
            if (state.MapIndex == parent.CapitalStateMapIndex) continue;
            var options = new CountryRelease.ReleaseOptions { AsSubject = false };
            options.StateMapIndices.Add(state.MapIndex);
            if (!CountryRelease.CanRelease(campaign, parent, options, out var refusal))
            {
                refused[refusal] = refused.GetValueOrDefault(refusal) + 1;
                continue;
            }
            step.Restart();
            var born = CountryRelease.Release(campaign, parent, options, out var feedback);
            slowest = Math.Max(slowest, step.Elapsed.TotalMilliseconds);
            if (born is null)
            {
                refused[feedback] = refused.GetValueOrDefault(feedback) + 1;
                continue;
            }
            released++;
            living++;
            if (released % 250 == 0)
                Console.WriteLine($"  split: {released:N0} released, {living:N0} countries, {clock.Elapsed.TotalSeconds:0.0} s");
        }
        // Count again from the map rather than trusting the running tally.
        living = LivingCountries(campaign);
        Console.WriteLine($"SPLIT {spec}: {before:N0} -> {living:N0} countries with land ({campaign.Nations.Count:N0} nations in the list), " +
                          $"{released:N0} regions released in {clock.Elapsed.TotalSeconds:0.0} s (slowest release {slowest:0.0} ms)" +
                          (refused.Count == 0 ? "." : "; not released: " +
                              string.Join(", ", refused.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Value} \"{pair.Key}\""))));
        return 0;
    }

    [SimBenchReport("--stress", SimBenchPhase.PostOpening, Order = 1475,
        Description = "Scaling bench: --stress [days=90] [warm=10] [--stress-chunks D] [--stress-no-profiler] [--stress-require-map] [--kernel-telemetry | --kernel-telemetry-all]; with --split-regions N|all: ms/day by stage, CPU, GC, heap, save")]
    public static int RunStress(SimBenchContext ctx)
    {
        if (ctx.Has("--stress-require-map") && !ctx.Mapped)
        {
            Console.WriteLine("STRESS FAIL: province map unavailable. No timing sample was collected.");
            return 1;
        }
        var campaign = ctx.Campaign;
        var days = Math.Max(1, ctx.IntArg("--stress", 90));
        var warm = Math.Max(0, ctx.IntArg("--stress", 10, 2));
        campaign.IsPaused = false;
        Console.WriteLine($"STRESS world: {LivingCountries(campaign):N0} countries with land, {campaign.Nations.Count:N0} nations, " +
                          $"{campaign.States.Count:N0} regions, {campaign.Armies.Count:N0} divisions, {campaign.Relations.Count:N0} relations; " +
                          $"warm-up {warm} day(s), measured {days} day(s).");

        if (ctx.Has("--kernel-telemetry") || ctx.Has("--kernel-telemetry-all")) KernelTelemetry.Enabled = true;

        // A sampling profiler attached to the run (dotnet-trace) stops threads at the runtime's
        // safe points, and the profiler scopes are such points: with them on, a sixth of the
        // samples lands on SimProfiler's own Dispose. Off, the samples land on the loops.
        if (ctx.Has("--stress-no-profiler")) SimProfiler.Enabled = false;
        var warmClock = Stopwatch.StartNew();
        for (var day = 0; day < warm; day++) campaign.TickDay();
        Console.WriteLine($"STRESS warm-up: {warmClock.Elapsed.TotalMilliseconds / Math.Max(1, warm):0.0} ms a day.");

        SimProfiler.Reset();
        if (KernelTelemetry.Enabled) KernelTelemetry.Reset();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        var threadCpuBefore = BenchChecks.ThreadCpuMilliseconds();
        var processCpuBefore = Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds;
        var peakHeap = GC.GetTotalMemory(false);
        var until = campaign.ElapsedDays + days;
        // Lock waits: the runtime's own count of contended Monitor.Enter calls is free and always
        // printed; --stress-contention also listens to the runtime's contention events for how
        // long each wait lasted and on which thread (the listener costs a little per contention).
        var contentionsBefore = Monitor.LockContentionCount;
        using var contention = ctx.Has("--stress-contention") ? new ContentionListener(GetCurrentThreadId()) : null;
        var run = Stopwatch.StartNew();
        var dayClock = Stopwatch.StartNew();
        var dayTimes = new List<double>();
        while (campaign.ElapsedDays < until)
        {
            var day = campaign.ElapsedDays;
            campaign.Tick();
            peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(false));
            if (campaign.ElapsedDays != day)
            {
                dayTimes.Add(dayClock.Elapsed.TotalMilliseconds);
                dayClock.Restart();
            }
        }
        run.Stop();

        var wallMs = run.Elapsed.TotalMilliseconds;
        var threadCpu = BenchChecks.ThreadCpuMilliseconds() - threadCpuBefore;
        var processCpu = Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds - processCpuBefore;
        var allocated = GC.GetTotalAllocatedBytes(true) - allocatedBefore;
        var sortedDays = dayTimes.OrderBy(ms => ms).ToList();
        double DayAt(double share) => sortedDays.Count == 0 ? 0 : sortedDays[Math.Min(sortedDays.Count - 1, (int)(sortedDays.Count * share))];

        Console.WriteLine($"STRESSROW countries={LivingCountries(campaign)} nations={campaign.Nations.Count} days={days} " +
                          $"wall_ms_day={wallMs / days:0.00} thread_cpu_ms_day={threadCpu / days:0.00} process_cpu_ms_day={processCpu / days:0.00} " +
                          $"day_p50={DayAt(0.5):0.0} day_p95={DayAt(0.95):0.0} day_max={(sortedDays.Count > 0 ? sortedDays[^1] : 0):0.0} " +
                          $"alloc_mb_day={allocated / 1048576.0 / days:0.00} gen0={GC.CollectionCount(0) - gen0} gen1={GC.CollectionCount(1) - gen1} " +
                          $"gen2={GC.CollectionCount(2) - gen2} gc_pause_ms={(GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds:0.0} " +
                          $"peak_heap_mb={peakHeap / 1048576.0:0} wars_open={campaign.Wars.Count(war => !war.Ended)} divisions={campaign.Armies.Count} " +
                          $"relations={campaign.Relations.Count} fault={(campaign.SimulationFault.Length > 0 ? "yes" : "no")} " +
                          $"lock_contentions_day={(Monitor.LockContentionCount - contentionsBefore) / (double)days:0.0}");
        if (contention is not null)
        {
            // Runtime events reach a listener from a dispatch thread, a little late.
            System.Threading.Thread.Sleep(1500);
            contention.Stop();
            Console.WriteLine($"STRESSLOCK contentions={contention.Count} wait_ms_day={contention.WaitNs / 1e6 / days:0.00} " +
                              $"sim_thread_contentions={contention.SimCount} sim_thread_wait_ms_day={contention.SimWaitNs / 1e6 / days:0.00} " +
                              $"sim_thread_wait_share={100 * contention.SimWaitNs / 1e6 / Math.Max(1, wallMs):0.00}%");
        }

        // Every scope, per day: top-level names first (wall time and garbage; a few of them run
        // inside another, so they do not add up to the day), then the scopes inside them, which
        // is where a growing loop shows its name.
        var samples = SimProfiler.All.ToList();
        foreach (var sample in samples.Where(s => s.Name.Length > 0 && s.Name[0] != ' ')
                     .OrderByDescending(s => s.TotalMilliseconds))
            Console.WriteLine($"STRESSSTAGE {sample.Name} wall_ms_day={sample.TotalMilliseconds / days:0.000} " +
                              $"alloc_kb_day={sample.AllocatedBytes / 1024.0 / days:0.0} runs={sample.Runs}");
        foreach (var sample in samples.Where(s => s.Name.Length > 0 && s.Name[0] == ' ')
                     .OrderByDescending(s => s.TotalMilliseconds))
            Console.WriteLine($"STRESSSCOPE {sample.Name.Trim()} wall_ms_day={sample.TotalMilliseconds / days:0.000} " +
                              $"alloc_kb_day={sample.AllocatedBytes / 1024.0 / days:0.0} runs={sample.Runs}");

        // How long the simulation holds the world between two points where it can hand it over.
        // The game runs the day on its own thread and yields at the next stage boundary when the
        // map or a tap asks to read; with a budget of one millisecond each call below is that
        // wait: the budget plus the rest of the piece it could not cut.
        var chunkDays = ctx.IntArg("--stress-chunks", 0);
        if (chunkDays > 0)
        {
            var chunks = new List<double>();
            var chunkClock = Stopwatch.StartNew();
            var stopAt = campaign.ElapsedDays + chunkDays;
            // The date advances before the last day's passes. Keep timing
            // that step until it finishes under the same budget as the others.
            bool complete = true;
            while (campaign.ElapsedDays < stopAt || !complete)
            {
                chunkClock.Restart();
                complete = campaign.StepFor(1.0);
                chunks.Add(chunkClock.Elapsed.TotalMilliseconds);
                if (campaign.SimulationFault.Length > 0) throw new InvalidOperationException(campaign.SimulationFault);
            }
            chunks.Sort();
            double ChunkAt(double share) => chunks[Math.Min(chunks.Count - 1, (int)(chunks.Count * share))];
            Console.WriteLine($"STRESSCHUNK days={chunkDays} pieces={chunks.Count} p50={ChunkAt(0.5):0.00} p99={ChunkAt(0.99):0.00} " +
                              $"p999={ChunkAt(0.999):0.00} max={chunks[^1]:0.0} over8={chunks.Count(ms => ms > 8)} over16={chunks.Count(ms => ms > 16)} " +
                              $"over33={chunks.Count(ms => ms > 33.3)}");
        }

        if (KernelTelemetry.Enabled)
        {
            Console.Write(KernelTelemetry.FormatReport(measuredDays: days, includeIdle: ctx.Has("--kernel-telemetry-all")));
        }

        // The gate for changes that must not move the simulation: the world's hash after the run.
        if (ctx.Has("--stress-detail"))
        {
            Console.WriteLine($"STRESSNATIVE loaded={NativeKernelsLoader.IsAvailable} abi={NativeKernelsLoader.AbiVersion} " +
                $"simd={NativeKernelsLoader.SimdLevel} caps=0x{NativeKernelsLoader.Capabilities:X} path={NativeKernelsLoader.LoadedPath}");
            Console.WriteLine("STRESSDAYS " + string.Join(" ", dayTimes.Select(ms => ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))));
        }
        Console.WriteLine($"STRESSPRINT day={campaign.ElapsedDays} fingerprint={CampaignFingerprint.Of(campaign):X16} rng={campaign.Random.State}");
        if (ctx.Has("--stress-no-save")) return 0;

        // The save: written compressed as the game writes it, read back, and the map attached.
        var folder = ctx.Arg("--stress-save-dir") ?? Path.Combine(Path.GetTempPath(), "dof-stress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            campaign.Defines.SaveTextFormat = false;
            GC.Collect();
            var saveClock = Stopwatch.StartNew();
            SaveSystem.Save(folder, "stress", campaign, "bench");
            var saveMs = saveClock.Elapsed.TotalMilliseconds;
            var saveBytes = Directory.GetFiles(folder, "stress*").Where(file => !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Sum(file => new FileInfo(file).Length);
            GC.Collect();
            saveClock.Restart();
            var back = SaveSystem.Load(folder, "stress", "bench");
            var readMs = saveClock.Elapsed.TotalMilliseconds;
            if (back.Campaign is null)
            {
                Console.WriteLine("STRESSSAVE load failed: " + back.Warning);
                return 1;
            }
            saveClock.Restart();
            back.Campaign.AttachProvinceTopology(campaign.ProvinceMap.CloneForOverrides());
            var attachMs = saveClock.Elapsed.TotalMilliseconds;
            Console.WriteLine($"STRESSSAVE size_mb={saveBytes / 1048576.0:0.00} save_ms={saveMs:0} read_ms={readMs:0} attach_ms={attachMs:0} " +
                              $"load_ms={readMs + attachMs:0} countries_back={LivingCountries(back.Campaign)}");
        }
        finally
        {
            if (ctx.Arg("--stress-save-dir") is null) Directory.Delete(folder, true);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Console.WriteLine($"STRESSMEM live_heap_mb={GC.GetTotalMemory(true) / 1048576.0:0} peak_working_set_mb={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:0}");
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>
    /// Sums the runtime's ContentionStop events (keyword 0x4000): how many Monitor.Enter calls
    /// had to wait and for how long, all threads and the simulation thread alone.
    /// </summary>
    private sealed class ContentionListener : System.Diagnostics.Tracing.EventListener
    {
        private readonly ulong _simThread;
        private volatile bool _on = true;
        public long Count, SimCount;
        public double WaitNs, SimWaitNs;

        public ContentionListener(uint simThread) { _simThread = simThread; }

        public void Stop() => _on = false;

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Informational, (System.Diagnostics.Tracing.EventKeywords)0x4000);
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (!_on || e.EventName is null || !e.EventName.StartsWith("ContentionStop", StringComparison.Ordinal)) return;
            var at = e.PayloadNames?.IndexOf("DurationNs") ?? -1;
            var ns = at >= 0 ? Convert.ToDouble(e.Payload[at]) : 0;
            lock (this)
            {
                Count++;
                WaitNs += ns;
                if ((ulong)e.OSThreadId == _simThread) { SimCount++; SimWaitNs += ns; }
            }
        }
    }
}
