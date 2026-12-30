// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // Empty in old worlds. Pending deliveries survive an ordinary save and cannot
    // be reset by splitting, merging, changing port or scrapping the squadron.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public HullReserve CharteredHulls;
}

/// <summary>Ready civilian hulls already taken and the agreed rate of replacement.</summary>
public readonly record struct HullReserve
{
    public int Taken { get; init; }
    public int NextDay { get; init; }
    public int Interval { get; init; }
    public int Capacity { get; init; }

    internal HullReserve On(Campaign c)
    {
        int today = c.ElapsedDays;
        if (Taken <= 0 || Interval <= 0) return default;
        if (today < NextDay) return this;
        long returned = 1 + ((long)today - NextDay) / Interval;
        return returned >= Taken ? default :
            this with { Taken = Taken - (int)returned, NextDay = Day((long)NextDay + returned * Interval) };
    }

    private static int Day(long value) => (int)Math.Clamp(value, 0, int.MaxValue);

    internal HullReserve Draw(Campaign c, Nation n, int count)
    {
        if (count <= 0) return this;
        if (Taken > 0) return this with { Taken = Taken + count };
        var normal = Shipbuilding.Slipways(c, n);
        var days = MathF.Max(14f, Shipbuilding.BuildDays(c, n));
        int cadence = (int)Math.Clamp(MathF.Ceiling(days / MathF.Max(.01f, normal)), 1f, 1000000f);
        return new() { Taken = count, NextDay = Day((long)c.ElapsedDays + cadence),
            Interval = cadence, Capacity = Limit(c, n) };
    }

    internal int Limit(Campaign c, Nation n)
    {
        // Ships just hired add slipways. They cannot replenish their own source in the same cycle.
        var rapid = Shipbuilding.Slipways(c, n, MobilisationMode.RapidCallUp);
        int limit = Capacity > 0 ? Capacity : Shipbuilding.OrderLimit;
        return (int)Math.Clamp(MathF.Floor(rapid), 1f, limit);
    }

    internal int Wait(Campaign c, int capacity)
    {
        if (Taken < capacity) return 0;
        return Day((long)NextDay - c.ElapsedDays + (long)(Taken - capacity) * Interval);
    }
}

internal readonly record struct CharterOffer(int Available, int Ready, int Wait, HullReserve After)
{
    internal static CharterOffer For(Campaign c, Nation n, int requested)
    {
        // The same civilian supply that can be called up at the coast sets the initial pool.
        // Refill at the ordinary national rate, without rounding away a fractional yard.
        var reserve = n.CharteredHulls.On(c);
        int capacity = reserve.Limit(c, n);
        int available = Math.Max(0, capacity - reserve.Taken);
        int ready = Math.Min(available, requested);
        return new(available, ready, reserve.Wait(c, capacity), reserve.Draw(c, n, ready));
    }

    internal static bool Waiting(Campaign c, Nation n)
    {
        foreach (var f in c.Fleets)
            if (f.NationId == n.Id && f is { Hulls: 0, HullsLost: 0, HullsOrdered: > 0 }) return true;
        return false;
    }
}

public static partial class CampaignFingerprint
{
    private static void MixCharters(Nation nation, ref ulong hash)
    {
        var ledger = nation.CharteredHulls;
        if (ledger.Taken <= 0) return;
        MixText(ref hash, "chartered_hulls");
        Mix(ref hash, ledger.Taken);
        Mix(ref hash, ledger.NextDay);
        Mix(ref hash, ledger.Interval);
        Mix(ref hash, ledger.Capacity);
    }
}
