// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Text;

namespace DealOrForce.Simulation;

/// <summary>Actual changes between two economic settlements of the same country.</summary>
internal sealed class WarSupportReview
{
    // One transient record per human country's book. Looking at another seat does
    // not close the period. After loading, only a new complete interval qualifies.
    private static readonly ConditionalWeakTable<Breakdown, WarSupportReview> Books = new();
    private readonly Breakdown.Entry[] _parts = new Breakdown.Entry[3];
    private int _day = -1, _payments, _closedDays;
    private float _opening;
    private double _national;
    private bool _upper, _lower, _closedUpper, _closedLower;

    private void CheckBounds(float before, float requested)
    {
        // Use the rounded float sum that actually goes into Clamp01.
        var sum = before + requested;
        _upper |= sum > 1f;
        _lower |= sum < 0f;
    }

    internal static void RecordDay(Nation nation, float before, float requested)
    {
        if (!Books.TryGetValue(nation.WarSupportDrivers, out var book)) return;
        book._payments++;
        book._national += (double)nation.WarSupport - before;
        book.CheckBounds(before, requested);
    }

    internal static void Close(Campaign c, Nation nation, float requested, float after)
    {
        var drivers = nation.WarSupportDrivers;
        var book = Books.GetValue(drivers, static _ => new WarSupportReview());
        int days = c.ElapsedDays - book._day;
        book._closedDays = 0;
        if (book._day >= 0 && days == Math.Max(1, c.Defines.EconomyTickDays) &&
            (book._payments == days ||
             (book._payments == 0 && !MechanicFeatures.SystemEnabled(c, nameof(NationalModifiers)))))
        {
            book.CheckBounds(nation.WarSupport, requested);
            book._closedDays = days;
            book._closedUpper = book._upper;
            book._closedLower = book._lower;
            // Each contribution already includes its own clamp. Only the residual
            // can come from incidents, orders and other changes between reviews.
            double other = (double)nation.WarSupport - book._opening - book._national;
            book._parts[0] = new("National modifiers", (float)book._national);
            book._parts[1] = new("Cabinet and politics", after - nation.WarSupport);
            book._parts[2] = new("Other changes", (float)other);
            drivers.Restore("War support change", "share", after - book._opening, book._parts);
        }
        else drivers.Begin("War support change", "share");
        book._day = c.ElapsedDays;
        book._opening = after;
        book._payments = 0;
        book._national = 0;
        book._upper = book._lower = false;
    }

    private static string Points(float value)
    {
        var magnitude = Math.Abs((double)value * 100).ToString("0.###", Loc.Culture);
        if (magnitude == "0" && value != 0f)
            return Loc.Format(value > 0f ? "Gain below {0}" : "Loss below {0}",
                Loc.Format("fmt.points", .001.ToString("0.000", Loc.Culture)));
        return Loc.Format("fmt.points", (value > 0f ? "+" : value < 0f ? "−" : "") + magnitude);
    }

    internal static string Describe(Campaign c, Nation nation, bool atWar)
    {
        var status = Loc.Get(atWar ? "At war. Mobilization can reduce births."
            : "At peace. No birth penalty for family separation.");
        if (!c.IsHumanControlled(nation) || !nation.IsPlayer || !ReferenceEquals(c.Player, nation)) return status;

        var drivers = nation.WarSupportDrivers;
        if (drivers is null || !Books.TryGetValue(drivers, out var book) || book._closedDays == 0 ||
            c.ElapsedDays < book._day || c.ElapsedDays - book._day >= book._closedDays)
            return status + "\n" + Loc.Get("Waiting for a full review period.");

        var text = new StringBuilder(status);
        text.Append('\n').Append(Loc.Format("Last review ({0} d)  {1}", book._closedDays, Points(drivers.Total)));
        foreach (var part in drivers.Entries)
            if (part.Value != 0f) text.Append('\n').Append(Loc.Get(part.Source)).Append("  ").Append(Points(part.Value));
        if (book._closedUpper) text.Append('\n').Append(Loc.Get("Gains capped at 100%."));
        if (book._closedLower) text.Append('\n').Append(Loc.Get("Losses capped at 0%."));
        return text.ToString();
    }
}
