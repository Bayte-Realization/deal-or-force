// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Compare the same coast with and without a single order. All ordinary calendar systems run.</summary>
internal static class NavalLedgerReport
{
    [SimBenchReport("--yard-ledger", SimBenchPhase.PostOpening, Order = 396,
        Description = "TAG [hulls] [posture] | Follow a naval order and national finances in a full campaign. Zero hulls is the control.")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var tag = ctx.Arg("--yard-ledger");
        int amount = OrderSize(ctx);
        if (amount < 0 || ctx.Days < 0) return Error("hulls and days must be non-negative integers");
        if (!ctx.Mapped || string.IsNullOrEmpty(tag)) return Error("supply a map and country tag");
        var n = c.NationByTag(tag);
        if (n == null) return Error("country not in campaign");
        c.ConfigureSinglePlayer(n.Id);
        if (!ReadPosture(ctx, out var posture)) return Error("unknown mobilisation mode");
        if (!Commission(c, n, amount, posture)) return 1;
        return Follow(c, n, ctx.Days);
    }

    private static int OrderSize(SimBenchContext ctx) =>
        IsParameter(ctx.Arg("--yard-ledger", 2)) ? ctx.IntArg("--yard-ledger", -1, 2) : 0;

    private static bool ReadPosture(SimBenchContext ctx, out MobilisationMode posture)
    {
        var mode = ctx.Arg("--yard-ledger", 3);
        posture = MobilisationMode.Standard;
        if (!IsParameter(mode)) return true;
        return Enum.TryParse(mode, true, out posture) && Enum.IsDefined(posture);
    }

    private static bool IsParameter(string input) => input != null && !input.StartsWith("--", StringComparison.Ordinal);

    private static bool Commission(Campaign c, Nation n, int amount, MobilisationMode posture)
    {
        if (amount == 0) return true;
        var order = new CommissionNewFleetCommand { IssuerId = n.Id, ProvinceId = -1, Hulls = amount, Mode = posture };
        var before = n.Treasury;
        var estimate = FleetQuote.For(c, n, order);
        c.Commands.Enqueue(order);
        c.Commands.ApplyAll(c);
        if (order.Refusal.Length > 0) { Error(order.Refusal); return false; }
        Console.WriteLine(FormattableString.Invariant(
            $"YARD_ORDER {n.Tag} ships={amount} treasury={before:R} advance={estimate.Advance:R} total={estimate.Total:R} mode={posture}"));
        return true;
    }

    private static int Follow(Campaign c, Nation n, int days)
    {
        var start = c.ElapsedDays;
        var initial = Hulls(c, n);
        var first = -1;
        var held = 0;
        Print(c, n, 0);
        c.IsPaused = false;
        for (var i = 1; i <= days; ++i)
        {
            if (n.Treasury < Shipbuilding.DailyCost(c, n)) held++;
            c.TickDay();
            if (c.ElapsedDays != start + i) return Error($"clock stopped on {i} {c.SimulationFault}");
            if (first < 0 && Hulls(c, n) > initial) first = i;
            if (Checkpoint(i, days, first)) Print(c, n, i);
        }
        if (NumericIntegrity.FirstLiveIssue(c) is { } problem) return Error(problem);
        Console.WriteLine($"YARD_END {n.Tag} days={days} first_net_increase={first} mornings_short={held} fingerprint={CampaignFingerprint.Of(c)}");
        return 0;
    }

    private static bool Checkpoint(int day, int last, int firstGrowth)
    {
        if (day == firstGrowth) return true;
        return day % 30 == 0 || day == last;
    }

    private static int Hulls(Campaign c, Nation n) => c.Fleets.Where(f => f.NationId == n.Id).Sum(f => f.Hulls);

    private static void Print(Campaign c, Nation n, int day)
    {
        var water = c.Fleets.Where(f => f.Hulls > 0).ToArray();
        int flags = water.Select(f => f.NationId).Distinct().Count();
        int queue = water.Where(f => f.NationId == n.Id).Sum(f => f.HullsOrdered);
        Console.WriteLine(FormattableString.Invariant(
            $"YARD_DAY {day} {n.Tag} cash={n.Treasury:R} gdp={n.Gdp:R} debt={n.PublicDebt:R} afloat={Hulls(c,n)} building={queue} navies={flags} ships={water.Sum(f => f.Hulls)} orders={water.Sum(f => f.HullsOrdered)} armies={c.Armies.Count}"));
    }

    private static int Error(string reason)
    {
        Console.WriteLine("YARD_FAIL " + reason);
        return 1;
    }
}
