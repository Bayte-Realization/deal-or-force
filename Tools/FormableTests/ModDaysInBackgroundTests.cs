using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using DealOrForce.Simulation;

/// <summary>
/// A compiled mod's day while the world runs on the background thread. Until 2 December any mod with
/// code kept the world on the main thread, because the step event that carried the mods' day waits for
/// the main thread there and a fast clock folds several steps into one. The day now rides
/// <see cref="Campaign.SimulationStepHook"/>: every day once, in order, on the simulation thread,
/// inside its write window.
/// </summary>
static class ModDaysInBackgroundTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL mod days in background: " + label);
        Console.WriteLine("PASS mod days in background: " + label);
    }

    [TestSuite("--mod-days-background-only", IncludeInDefaultRun = true,
        Description = "Mods' day hook with the world on the background thread: every day once, in order, on the simulation thread, inside its write window.")]
    public static void Run()
    {
        MainThreadKeepsTheEvent();
        BackgroundGivesEveryDayOnce();
    }

    private static void MainThreadKeepsTheEvent()
    {
        var campaign = Campaign.CreateBootstrap(98864);
        var hooked = 0;
        var events = 0;
        campaign.SimulationStepHook = _ => hooked++;
        campaign.StepCompleted += _ => events++;
        campaign.IsPaused = false;
        campaign.Defines.HoursPerTick = 24;
        for (var day = 0; day < 3; day++) campaign.TickDay();
        Check(events >= 3 && hooked == 0, $"stepping on the main thread still raises the event, and the simulation hook stays quiet ({events}, {hooked})");
    }

    private static void BackgroundGivesEveryDayOnce()
    {
        var campaign = Campaign.CreateBootstrap(98863);
        campaign.IsPaused = true;
        campaign.Speed = 1;
        var mainThread = Environment.CurrentManagedThreadId;
        var days = new List<int>();
        var hookThreads = new HashSet<int>();
        var outsideWindow = 0;
        campaign.SimulationStepHook = c =>
        {
            if (!c.StepOpensNewDay) return;
            lock (days)
            {
                days.Add(c.ElapsedDays);
                hookThreads.Add(Environment.CurrentManagedThreadId);
                if (!c.AccessGate.IsWriterHeldByCurrentThread) outsideWindow++;
            }
        };
        // A step finished on the main thread (a save, an order, the stop) still comes as the event: count it too.
        campaign.StepCompleted += c => { if (c.StepOpensNewDay) lock (days) days.Add(c.ElapsedDays); };

        using var runner = new BackgroundSimRunner { MobilePacing = false, MinSpeed5DayIntervalMs = 0.0 };
        runner.Start(campaign);
        Exception fault = null;
        try
        {
            runner.SetDesiredClockState(paused: false, speed: 8);
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 60_000)
            {
                int count;
                lock (days) count = days.Count;
                if (count >= 25) break;
                Thread.Sleep(10);
            }
            runner.SetDesiredClockState(paused: true, speed: 3);
            runner.DrainMainThreadUpdates(out _, out _, out _, out fault);
        }
        finally { runner.Stop(); }

        Check(fault is null, "the world ran without a fault: " + (fault?.Message ?? "none"));
        int[] seen;
        lock (days) seen = days.ToArray();
        Check(seen.Length >= 25, $"the mods heard the days while the world ran in the background ({seen.Length})");
        Check(seen.SequenceEqual(Enumerable.Range(seen[0], seen.Length)), "every day once, in order, none folded into the next");
        // The clock can stop halfway through a step. Such a step has already moved the date (the first
        // stage does that) and is heard when it finishes, like the step event always was; so the last
        // day heard is the world's day, or the one before it while a step is still in flight.
        var midStep = campaign.MidStep;
        Check(seen[^1] == campaign.ElapsedDays || (midStep && seen[^1] == campaign.ElapsedDays - 1),
            $"up to the day the world stopped on ({seen[^1]} of {campaign.ElapsedDays}, step in flight: {midStep})");
        if (midStep)
        {
            // The runner has stopped, so the finished step comes as the event, which the test also counts.
            var pending = campaign.ElapsedDays;
            campaign.FinishStep();
            bool heard;
            lock (days) heard = days.Count(d => d == pending) == 1;
            Check(heard, "and the step left in flight is heard, once, when it finishes");
        }
        Check(hookThreads.Count == 1 && !hookThreads.Contains(mainThread), "on the simulation thread, not the main one");
        Check(outsideWindow == 0, "inside the simulation's write window, where nothing else reads the world");
    }
}
