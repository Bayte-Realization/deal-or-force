using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>One uninterrupted calendar run. Only a verified checkpoint advances last-safe.txt.</summary>
internal static class LongCampaignWatchReport
{
    [SimBenchReport("--long-campaign-watch", SimBenchPhase.PreWarm,
        Description = "DAYS SEED --scenario ID --watch-save-dir DIR [--watch-save-years N] [--watch-end-year YYYY] [--watch-fiscal] [--watch-ahead 1..28]")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var completed = 0;
        var elapsed = Stopwatch.StartNew();
        try
        {
            if (!int.TryParse(ctx.Args[0], out var days) || days < 1 || days != ctx.Days ||
                ctx.Has("--load") || ctx.Has("--warm") || ctx.Has("--calendar") || ctx.Has("--split-regions") ||
                c.ElapsedDays != 0 || c.ScenarioId != ctx.Arg("--scenario"))
                throw new ArgumentException("Supply positive DAYS and a fresh --scenario, without date, load, split or warm overrides.");
            CheckWorld(ctx);
            var continuation = new CheckpointContinuation(ctx);
            var start = Calendar(c);
            var target = start.AddDays(days);
            var interval = ctx.Has("--watch-save-years") ? ctx.IntArg("--watch-save-years", 0) : 10;
            if (interval < 1 || string.IsNullOrWhiteSpace(ctx.Arg("--watch-save-dir")) ||
                ctx.Arg("--watch-save-dir").StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Specify --watch-save-dir DIR and a positive --watch-save-years interval.");
            if (ctx.Has("--watch-end-year") && (!int.TryParse(ctx.Arg("--watch-end-year"), out var year) ||
                target != new HistoricalDate(year, 1, 1)))
                throw new ArgumentException($"Requested {days} days from {start} end at {target}, expected 1 January of --watch-end-year.");

            var folder = Path.GetFullPath(ctx.Arg("--watch-save-dir"));
            Directory.CreateDirectory(folder);
            if (Directory.EnumerateFileSystemEntries(folder).Any())
                throw new IOException("Use a new checkpoint directory to protect previous runs: " + folder);
            using var guard = new FileStream(Path.Combine(folder, "watch.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            Console.WriteLine($"WATCH_BEGIN scenario={c.ScenarioId} history={c.HistoryFolder} seed={c.Seed} start={start} target={target} days={days} tick_h={c.TickHours} map={c.MapId} provinces={c.ProvinceMap.ProvinceCount} edges={c.ProvinceMap.EdgeCount} save_years={interval} dir={folder}");

            c.IsPaused = false;
            var tick = new Stopwatch();
            var sampled = 0;
            var checkpoints = 0;
            var worstMs = 0.0;
            var worstDay = 0;
            // Observe scripted choices without spending political points or forcing an AI turn.
            var observe = ctx.Has("--watch-mandates");
            var fiscal = ctx.Has("--watch-fiscal");
            var decisions = new System.Collections.Generic.HashSet<(int, string, int)>();
            var reviews = new System.Collections.Generic.HashSet<(int, int)>();
            for (;;)
            {
                var final = completed == days;
                if (observe && (completed % 7 == 0 || final))
                    foreach (var nation in c.Nations)
                    {
                        foreach (var pair in nation.DecisionAvailableDay)
                        {
                            if (!pair.Key.StartsWith("h", StringComparison.Ordinal) ||
                                DecisionCatalog.Find(pair.Key) is not { Chapter: not null } chapter ||
                                !decisions.Add((nation.Id, pair.Key, pair.Value))) continue;
                            Console.WriteLine($"WATCH_DECISION day={pair.Value - chapter.CooldownDays} country={nation.Tag} id={pair.Key}");
                        }
                        if (nation.DomesticCrisis is { ResponseId: "institutional_review" } crisis &&
                            crisis.ResponseUntilDay > completed && reviews.Add((nation.Id, crisis.ResponseUntilDay)))
                            Console.WriteLine($"WATCH_REVIEW seen={completed} country={nation.Tag} until={crisis.ResponseUntilDay} stability={nation.Stability:F4} governance={nation.StabilityGovernance:F4}");
                    }
                var newYear = c.Date.Month == 1 && c.Date.Day == 1;
                if (completed == 0 || newYear || final)
                {
                    if (completed > 0) CheckWorld(ctx);
                    var span = completed - sampled;
                    var speed = span == 0 ? 0 : tick.Elapsed.TotalMilliseconds / span;
                    var people = c.States.Sum(s => (long)s.Population);
                    Console.WriteLine($"WATCH_SAMPLE scenario={c.ScenarioId} date={Calendar(c)} day={completed}/{days} era={c.HistoricalEra?.Id ?? "-"} interval_days={span} tick_ms_day={speed:F3} max_ms={worstMs:F2} max_day={worstDay} wall_s={elapsed.Elapsed.TotalSeconds:F1} countries={c.Nations.Count} active={c.ActiveNations.Count} states={c.States.Count} people={people} gdp={c.Nations.Sum(n => (double)n.Gdp):F3} treasury={c.Nations.Sum(n => (double)n.Treasury):F3} debt={c.Nations.Sum(n => (double)n.PublicDebt):F3} wars={c.Wars.Count(w => !w.Ended)} armies={c.Armies.Count} construction={c.Construction.Count} rng={c.Random.State} heap_mb={GC.GetTotalMemory(false) / 1048576.0:F1}");
                    if (fiscal) PrintFiscal(c, completed, days);
                    Console.Out.Flush();
                    if (completed == 0 || final || (c.Date.Year - start.Year) % interval == 0)
                    {
                        Checkpoint(c, folder, checkpoints % 2 == 0 ? "watch_a" : "watch_b", continuation);
                        checkpoints++;
                    }
                    if (final) break;
                    sampled = completed;
                    worstMs = 0;
                    tick.Reset();
                }

                var before = tick.ElapsedTicks;
                tick.Start();
                if (!SimulationReportProgress.TickDay(c, out var failure))
                    throw new InvalidDataException(failure);
                tick.Stop();
                if (c.ElapsedDays != completed + 1 || Calendar(c) != start.AddDays(completed + 1))
                    throw new InvalidDataException($"Clock mismatch, expected day {completed + 1} at {start.AddDays(completed + 1)}.");
                completed++;
                continuation.Compare(c);
                var ms = (tick.ElapsedTicks - before) * 1000.0 / Stopwatch.Frequency;
                if (ms > worstMs) { worstMs = ms; worstDay = completed; }
            }
            if (completed != days || Calendar(c) != target || c.ElapsedDays != days)
                throw new InvalidDataException("Incomplete campaign.");
            continuation.Finish(ctx);
            Console.WriteLine($"WATCH_PASS scenario={c.ScenarioId} days={completed}/{days} start={start} date={target} checkpoints={checkpoints} wall_s={elapsed.Elapsed.TotalSeconds:F1}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"WATCH_FAIL scenario={c.ScenarioId} seed={c.Seed} completed={completed}/{ctx.Days} observed_day={c.ElapsedDays} date={Calendar(c)} hour={c.Date.Hour} paused={c.IsPaused} rng={c.Random.State} fault={c.SimulationFault} wall_s={elapsed.Elapsed.TotalSeconds:F1} error={ex}");
            return 1;
        }
    }

    private static HistoricalDate Calendar(Campaign c) => new(c.Date.Year, c.Date.Month, c.Date.Day);

    // Same province ownership rule as Campaign.HasOwnedLand, with a private
    // set so sampling cannot populate or invalidate the campaign's caches.
    // Landed movements are a subset of landed. All fiscal sums use owners.
    private static void PrintFiscal(Campaign c, int completed, int days)
    {
        var owners = new System.Collections.Generic.HashSet<int>();
        var map = c.ProvinceMap;
        for (int p = 1; p <= map.ProvinceCount; p++)
            if (map.ProvinceToNation[p] > 0) owners.Add(map.ProvinceToNation[p]);

        int landed = 0, movementLanded = 0, movementLandless = 0, otherLandless = 0;
        int arrears = 0, interest = 0, spending = 0, low = 0;
        long population = 0, arrearsPopulation = 0, lowPopulation = 0;
        double gdp = 0, treasury = 0, debt = 0, stability = 0, weighted = 0, gross = 0, employedMillions = 0;
        double labourMillions = 0, nonBuildingJobsMillions = 0;
        int inferredJobRegions = 0;
        bool householdPositions = c.HouseholdStaffingEnabled && c.Defines.HouseholdDynamicsEnabled;
        foreach (var state in c.States)
        {
            if (!owners.Contains(state.NationMapIndex)) continue;
            if (!householdPositions)
            {
                employedMillions += c.HouseholdStaffingEnabled ? MarketSystem.WorkersAvailable(state)
                    : MarketSystem.LegacyWorkersAvailable(state);
                continue;
            }
            var staff = MarketSystem.StaffRegion(c, state);
            employedMillions += staff.Employed;
            labourMillions += staff.Labour;
            if (state.NonBuildingJobs >= 0f) nonBuildingJobsMillions += state.NonBuildingJobs;
            else if (state.Population > 0)
            {
                // Before the first household review, StaffRegion infers the
                // opening stock from employment minus installed shifts.
                nonBuildingJobsMillions += staff.OutsideJobs;
                inferredJobRegions++;
            }
        }
        string positions = householdPositions
            ? string.Create(CultureInfo.InvariantCulture,
                $"labour_millions={labourMillions:F6} nonbuilding_jobs_millions={nonBuildingJobsMillions:F6} nonbuilding_inferred_regions={inferredJobRegions}")
            : "labour_millions=- nonbuilding_jobs_millions=- nonbuilding_inferred_regions=-";
        foreach (var n in c.Nations)
        {
            if (!owners.Contains(n.MapIndex))
            {
                if (n.Movement is not null) movementLandless++;
                else otherLandless++;
                continue;
            }
            landed++;
            if (n.Movement is not null) movementLanded++;
            population += n.Population;
            gdp += n.Gdp;
            gross += n.GrossOutput;
            treasury += n.Treasury;
            debt += n.PublicDebt;
            stability += n.Stability;
            weighted += (double)n.Stability * n.Population;
            // Interest and spending arrears overlap. Count each owner once.
            if (n.DebtArrears > 0) interest++;
            if (n.PaymentArrears > 0) spending++;
            if (n.DebtArrears > 0 || n.PaymentArrears > 0)
            {
                arrears++;
                arrearsPopulation += n.Population;
            }
            if (n.Stability < .20f)
            {
                low++;
                lowPopulation += n.Population;
            }
        }

        // Stability is a fraction in [0,1]. An empty denominator has no mean.
        static string Mean(double sum, long count) => count == 0 ? "-" :
            (sum / count).ToString("F6", CultureInfo.InvariantCulture);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"WATCH_FISCAL scenario={c.ScenarioId} seed={c.Seed} date={Calendar(c)} day={completed}/{days} " +
            $"landed={landed} movement_landed={movementLanded} movement_landless={movementLandless} other_landless={otherLandless} " +
            $"population={population} gdp={gdp:F6} treasury={treasury:F6} debt={debt:F6} workers_millions={employedMillions:F6} weekly_output={gross:F6} " +
            $"arrears={arrears} arrears_population={arrearsPopulation} interest_arrears={interest} spending_arrears={spending} " +
            $"low_stability={low} low_stability_population={lowPopulation} " +
            $"stability_unweighted={Mean(stability, landed)} stability_weighted={Mean(weighted, population)} {positions}"));
    }

    internal static void CheckWorld(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (!string.IsNullOrEmpty(c.SimulationFault)) throw new InvalidDataException(c.SimulationFault);
        if (!ctx.Mapped || c.ProvinceMap is null || c.ProvinceMap.ProvinceCount <= 0 ||
            c.ProvinceMap.EdgeCount <= 0 || c.ProvinceController?.Length != c.ProvinceMap.ProvinceCount + 1 ||
            c.ProvinceOccupation?.Length != c.ProvinceMap.ProvinceCount + 1 || c.States.Count == 0 || c.Nations.Count == 0)
            throw new InvalidDataException("A complete attached province map and inhabited world are mandatory.");
        if (NumericIntegrity.FirstLiveIssue(c) is { } issue)
            throw new InvalidDataException("Numeric integrity: " + issue);
        foreach (var n in c.Nations)
            if (n.Population < 0 || n.Gdp < 0 || n.Stability is < 0 or > 1)
                throw new InvalidDataException($"Invalid country {n.Tag}: pop={n.Population} gdp={n.Gdp} stability={n.Stability}.");
        foreach (var s in c.States)
            if (s.Population < 0 || !float.IsFinite(s.Radicalism) || !float.IsFinite(s.StandardOfLiving) || s.Radicalism is < 0 or > 1 || s.StandardOfLiving is < 0 or > 1)
                throw new InvalidDataException($"Invalid region {s.Id}: pop={s.Population} radicalism={s.Radicalism} living={s.StandardOfLiving}.");
    }

    internal static string Signature(Campaign c) =>
        $"{c.ScenarioId}/{c.Seed}/{Calendar(c).DayNumber}/{c.Date.Hour}/{c.ElapsedDays}/{c.MapId}/{c.ProvinceMap.ProvinceCount}/{c.HistoricalEra?.Id}/{c.Random.State}/{CampaignFingerprint.Of(c):X16}";

    private static void Checkpoint(Campaign c, string folder, string slot, CheckpointContinuation continuation)
    {
        var clock = Stopwatch.StartNew();
        var expected = Signature(c);
        Console.WriteLine($"WATCH_SAVE slot={slot} expected={expected}");
        SaveSystem.Save(folder, slot, c, "");
        var saveMs = clock.ElapsedMilliseconds;
        if (Signature(c) != expected || c.IsPaused || !string.IsNullOrEmpty(c.SimulationFault))
            throw new InvalidDataException("Saving changed the live campaign.");

        // Loading can switch process-wide map and content catalogs. Never do that in the ticking process.
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("No SimBench executable.");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(LongCampaignWatchReport).Assembly.Location);
        foreach (var arg in new[] { "1", c.Seed.ToString(CultureInfo.InvariantCulture), "--scenario", c.ScenarioId,
                     "--load", folder, slot, "--watch-verify-checkpoint", expected })
            info.ArgumentList.Add(arg);
        if (continuation.Days > 0)
        {
            info.ArgumentList.Add(CheckpointContinuation.Flag);
            info.ArgumentList.Add(continuation.Days.ToString(CultureInfo.InvariantCulture));
        }
        using var verifier = Process.Start(info) ?? throw new IOException("Could not start checkpoint verifier.");
        var stdout = verifier.StandardOutput.ReadToEndAsync();
        var stderr = verifier.StandardError.ReadToEndAsync();
        if (!verifier.WaitForExit(600_000))
        {
            verifier.Kill();
            throw new TimeoutException("Checkpoint verifier exceeded 10 minutes.");
        }
        var details = stdout.GetAwaiter().GetResult();
        var errors = stderr.GetAwaiter().GetResult();
        foreach (var line in details.Split('\n'))
            if (line.StartsWith("WATCH_LOAD ", StringComparison.Ordinal)) Console.WriteLine(line.TrimEnd());
        if (errors.Length > 0) Console.Error.WriteLine(errors);
        if (verifier.ExitCode == 0 && !details.Contains("equal=True", StringComparison.Ordinal))
            throw new InvalidDataException("Checkpoint verifier returned no successful comparison.");
        if (verifier.ExitCode != 0) throw new InvalidDataException($"Checkpoint verification exited {verifier.ExitCode}.");
        continuation.ReadReply(details, c.ElapsedDays);
        var pointer = Path.Combine(folder, "last-safe.txt");
        File.WriteAllText(pointer + ".new", $"{slot}{Environment.NewLine}{expected}{Environment.NewLine}");
        File.Move(pointer + ".new", pointer, true);
        Console.WriteLine($"WATCH_SAFE day={c.ElapsedDays} date={Calendar(c)} slot={slot} bytes={new FileInfo(Path.Combine(folder, slot + SaveSystem.Extension)).Length} save_ms={saveMs} total_ms={clock.ElapsedMilliseconds} signature={expected}");
        Console.Out.Flush();
    }

    [SimBenchReport("--watch-verify-checkpoint", SimBenchPhase.PreWarm, Description = "Check a watch save in an isolated SimBench process")]
    public static int Verify(SimBenchContext ctx)
    {
        if (!ctx.Has("--load")) return 2;
        CheckWorld(ctx);
        var actual = Signature(ctx.Campaign);
        var expected = ctx.Arg("--watch-verify-checkpoint");
        Console.WriteLine($"WATCH_LOAD expected={expected} actual={actual} equal={actual == expected}");
        if (actual != expected) return 1;
        new CheckpointContinuation(ctx).WriteReply(ctx);
        return 0;
    }
}
