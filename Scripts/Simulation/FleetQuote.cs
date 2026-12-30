// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>A new squadron hires its first hulls now and pays for the rest as the yards work.</summary>
public readonly record struct FleetQuote
{
    public int Harbour { get; init; }
    public int Ready { get; init; }
    public int Ordered { get; init; }
    public YardRate Rate { get; init; }
    public float Advance { get; init; }
    private double WorkPrice => (double)Rate.UnitCost * Ordered;
    public float Remaining => YardSettlement.Funds(WorkPrice);
    public float Total => YardSettlement.Funds(Advance + WorkPrice);
    public float CashNow { get; init; }
    public float DueLater(Nation n) => YardSettlement.Funds(WorkPrice - YardSettlement.For(n, Advance).Change);
    public float Funding(Nation n) => YardSettlement.Funds(Advance + WorkPrice - n.YardPrepaid);
    private float Required(Nation n) => YardSettlement.Funds(Advance - n.YardPrepaid);
    public float Shortfall(Nation n) => MathF.Max(0, Required(n) - n.Treasury);
    public float DailyLimit() => Rate.Daily(Ordered);
    public float StabilityCost { get; init; }
    internal CharterOffer Charter { get; init; }
    internal int InitialBerth => Ready > 0 ? Harbour : -1;
    internal bool FirstHullPending { get; init; }
    public int ReadyInReserve => Charter.Available;
    public int ReserveWaitDays => Charter.Wait;

    // Only the countdown and bookkeeping can advance without changing the sale.
    public bool SameTerms(FleetQuote other) => this == (other with { Charter = Charter });

    public string Refusal(Nation nation)
    {
        if (Harbour <= 0) return Loc.Get("No controlled coastal harbour available to commission a new fleet.");
        if (FirstHullPending) return Loc.Get("yards.pending");
        if (Ordered > 0 && Rate.Slipways <= 0)
            return Loc.Get("Your country has no naval yards. Build a shipyard on the coast first.");
        return Shortfall(nation) > 0
            ? Loc.Format("Requires {0} in treasury to commission a new squadron.", Fmt.Money(Required(nation)))
            : NavalMobilisation.Refusal(nation, StabilityCost);
    }

    public static FleetQuote For(Campaign c, Nation n, CommissionNewFleetCommand order)
    {
        var emergency = order.Mode == MobilisationMode.TotalMobilisation;
        var charter = CharterOffer.For(c, n, emergency ? Math.Max(1, order.Hulls / 2) : 1);
        var ready = charter.Ready;
        float advance = ShipPrices.HullCost(c) * ready * (emergency ? 1.5f : 1.15f);
        return new FleetQuote
        {
            Harbour = HarbourFor(c, n, order.ProvinceId),
            Charter = charter,
            FirstHullPending = ready == 0 && CharterOffer.Waiting(c, n),
            Ready = ready, Ordered = order.Hulls - ready,
            Rate = YardRate.Today(c, n, order.Mode, ready),
            Advance = advance,
            CashNow = YardSettlement.For(n, advance).Cash,
            StabilityCost = NavalMobilisation.Cost(order.Mode, order.Hulls)
        };
    }

    private static int HarbourFor(Campaign campaign, Nation nation, int requested)
    {
        if (requested > 0) return OwnPort(campaign, nation, requested) ? requested : -1;
        foreach (var coast in Harbours(campaign, nation)) return coast;
        return -1;
    }

    internal static IEnumerable<int> Harbours(Campaign c, Nation n)
    {
        if (c.ProvinceMap == null) yield break;
        foreach (var coast in SeaLanes.CoastalProvinces(c.ProvinceMap))
            if (OwnPort(c, n, coast)) yield return coast;
    }

    internal static bool OwnPort(Campaign c, Nation n, int province)
    {
        return province > 0 && Holds(c.ProvinceController, province, n.MapIndex)
            && Holds(c.ProvinceMap?.ProvinceToNation, province, n.MapIndex)
            && SeaLanes.HarbourOf(c.ProvinceMap, province) >= 0;
    }

    private static bool Holds(ushort[] owners, int province, int country) =>
        owners != null && province < owners.Length && owners[province] == country;
}

/// <summary>One pass per country, in fleet priority order. Fractional dock time belongs to one queue only.</summary>
internal struct YardShift
{
    private float _used;
    public double Cost { get; private set; }

    internal float Reserve(Campaign c, Nation n, Fleet fleet)
    {
        if (!FleetRebuilding.CanWork(c, n, fleet)) return 0f;
        return Reserve(fleet, YardRate.Today(c, n, fleet.HullOrderMode));
    }

    private float Reserve(Fleet fleet, YardRate rate)
    {
        if (_used >= 1f || rate.Slipways <= 0f) return 0f;
        var work = MathF.Min(fleet.HullsOrdered, rate.Slipways * (1f - _used));
        _used += work / rate.Slipways;
        var daily = work / rate.Days;
        var progress = YardCompletion.BillableWork(fleet.HullProgress, daily);
        // Bill precisely the change in stored progress, including the last fraction
        // and any work carried forward across a launch. Today's unit price still applies.
        float built = fleet.HullProgress;
        float step = MathF.Min(progress, MathF.Max(0f, fleet.HullsOrdered - built));
        float end = MathF.Min(fleet.HullsOrdered, built + step);
        Cost += Math.Max(0d, (double)end - built) * rate.UnitCost;
        return step;
    }

    internal static (double Cost, float Progress) Forecast(Campaign c, Nation n, List<Fleet> queue, Fleet until = null)
    {
        var shift = new YardShift();
        foreach (var fleet in queue)
        {
            if (!HasWork(fleet, n)) continue;
            var progress = shift.Reserve(c, n, fleet);
            if (fleet == until) return (shift.Cost, progress);
        }
        return (shift.Cost, 0f);
    }

    private static bool HasWork(Fleet fleet, Nation n) =>
        fleet.NationId == n.Id && fleet.HullsOrdered > 0;
}
