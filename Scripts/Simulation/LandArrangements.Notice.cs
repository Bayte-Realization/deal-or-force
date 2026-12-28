// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class LandArrangementSystem
{
    internal static int NoticeDays(Campaign c) => Math.Max(7, c.Defines.LeaseGraceDays);

    public static string AgreementScope(Campaign c, LandArrangement a)
    {
        if (a is null || a.Regions.Count < 2) return "";
        var count = a.Regions.Distinct().Count();
        return count > 1 ? Loc.Format("lease.scope", count, RegionNames(c, a)) : "";
    }

    public static string ExitPreview(Campaign c, LandArrangement a, string action, ScenarioState region)
    {
        if (a is not { Kind: Lease }) return "";
        var preview = action switch
        {
            "end_lease" => OwnerNotice(c),
            "withdraw" => Loc.Format("lease.exit_now", c.NationById(a.OwnerId)?.DisplayName ?? "?"),
            "stay" => Loc.Get("lease.exit_stay"),
            "send_troops" when a.Regions.Count > 1 => Loc.Format("lease.exit_split", region.DisplayName),
            _ => ""
        };
        return PortCourt.AffectedByExit(c, a, action) ? preview + " " + Loc.Get("port_court.exit") : preview;
    }

    private static string OwnerNotice(Campaign c)
    {
        int days = NoticeDays(c);
        var date = DateOfDay(c, c.ElapsedDays + days);
        var notice = Loc.Format("lease.exit_owner", days, date);
        if (OpinionCatalog.Find("ended_our_lease") is not { Opinion: not 0 } effect) return notice;
        var delta = effect.Opinion.ToString("+0.##;-0.##;0");
        if (effect.Decays && effect.Days > 0 && effect.Days % 365 == 0)
        {
            int years = effect.Days / 365;
            return notice + " " + Loc.Format(Plural.Key("lease.decay_years", years), delta, years);
        }
        return notice + " " + Loc.Format(effect.Decays ? "lease.exit_decays" : "lease.exit_opinion", delta, effect.Days);
    }
}
