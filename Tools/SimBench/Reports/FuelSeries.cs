using System;
using System.Diagnostics;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Use the same clock and checkpoints with and without the K01 observer.</summary>
internal static class FuelSeries
{
    [SimBenchReport("--fuel-control", SimBenchPhase.PostOpening, Order = 9430,
        Description = "K01 control without the fuel observer. Compare FUEL_CHECK rows with --fuel-trace <new-directory>.")]
    public static int Control(SimBenchContext ctx) => Advance(ctx, null);

    internal static int Advance(SimBenchContext ctx, Action<Campaign> observe)
    {
        var world = ctx.Campaign;
        if (world.ProvinceMap is null || world.ElapsedDays != 0 || ctx.Days <= 0)
        {
            Console.Error.WriteLine("K01 needs a fresh mapped campaign and a positive number of days.");
            return 2;
        }
        var timer = Stopwatch.StartNew();
        world.IsPaused = false;
        for (var day = 0; day <= ctx.Days; day++)
        {
            if (day != 0) world.TickDay();
            if (world.ElapsedDays != day || !string.IsNullOrEmpty(world.SimulationFault))
            {
                Console.Error.WriteLine($"FUEL_STOP expected={day} actual={world.ElapsedDays} fault={world.SimulationFault}");
                return 1;
            }
            observe?.Invoke(world);
            if (day % 365 == 0 || day == ctx.Days)
            {
                Console.WriteLine($"FUEL_CHECK seed={world.Seed} day={day} fp={CampaignFingerprint.Of(world):X16} rng={world.Random.State}");
                Console.WriteLine($"FUEL_TIME day={day} ms={timer.ElapsedMilliseconds} market={world.TradeRoutesDay}");
            }
        }
        return 0;
    }
}
