using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;

internal static class TradeSessionReleaseTests
{
    [TestSuite("--trade-session-only", Order = 3269, IncludeInDefaultRun = false,
        Description = "A live trade valuation worker must not root the previous campaign.")]
    public static void Run()
    {
        foreach (var route in new[] { "single", "rank", "best", "exception" })
        {
            // Collect on the same thread, without starting a second world to
            // overwrite its last trade snapshot. No game code forces GC.
            var former = ScoreAndLeave(route);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (former.IsAlive) throw new InvalidOperationException("Trade worker retained " + route);
            Console.WriteLine("PASS former trade campaign released " + route);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ScoreAndLeave(string route)
    {
        var world = new Campaign(31);
        var a = new Nation { Id = 0, MapIndex = 51, Tag = "TTA", Population = 1000000, Gdp = 100f };
        var b = new Nation { Id = 1, MapIndex = 52, Tag = "TTB", Population = 1000000, Gdp = 100f };
        world.Nations.Add(a);
        world.Nations.Add(b);
        var term = new TradeTerms { CutA = 0.1f, CutB = 0.2f };
        var candidates = new List<TradeTerms> { term };
        var owned = TradeTermsValue.Read(world, a, b);
        var expected = TradeTermsValue.Value(owned, term);
        switch (route)
        {
            case "single":
                if (TradeTermsValue.For(world, a, b, term) != expected)
                    throw new InvalidOperationException("Reusable and caller-owned quote disagree.");
                break;
            case "rank":
                _ = TradeTermsComposer.Ranked(world, a, b, candidates);
                break;
            case "best":
                _ = TradeTermsComposer.BestFor(world, a, b, candidates);
                break;
            case "exception":
                try
                {
                    using var pair = new TradeTermsValue.ScratchPair(world, a, b);
                    throw new OperationCanceledException();
                }
                catch (OperationCanceledException) { }
                break;
        }
        if (TradeTermsValue.Value(owned, term) != expected)
            throw new InvalidOperationException("Cleared a caller-owned view.");
        return new WeakReference(world);
    }
}
