// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Finish only a rounding remainder. Include that work in today's bill.</summary>
internal static class YardCompletion
{
    // At most five millionths of a hull and less than 1/400 of today's work.
    private static double Margin(float daily) => Math.Min(.000005, daily * .0025);

    internal static float BillableWork(float built, float daily)
    {
        double end = (double)built + daily;
        double boundary = Math.Ceiling(end);
        double missing = boundary - end;
        double limit = Margin(daily);
        if (missing <= 0 || missing >= limit) return daily;
        // A very large yard may not represent a top-up as small as the allowed remainder.
        float charge = (float)(boundary - built);
        return charge - daily < limit ? charge : daily;
    }

    internal static int Days(float built, float daily)
    {
        if (!(daily > 0)) return -1;
        if (built + daily >= 1f) return 1;
        double left = 1d - built;
        double whole = Math.Floor(left / daily);
        double days = left - whole * daily < Margin(daily) ? whole : whole + 1;
        return (int)Math.Clamp(days, 1, int.MaxValue);
    }
}
