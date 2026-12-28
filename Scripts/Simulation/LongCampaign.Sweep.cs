using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class LongCampaign
{
    /// <summary>Once every LongCampaignSweepDays, after the weekly dormancy sweep: see <see cref="Run"/>.</summary>
    public static void Sweep(Campaign c)
    {
        if (PrepareSweep(c)) Run(c);
    }

    // Ordinary days wake returnees but need no iterator or retirement tables.
    internal static IEnumerable<int> SweepStages(Campaign c)
    {
        using (SimProfiler.Measure("long campaign"))
            return PrepareSweep(c) ? RunStages(c, new Report(), scheduled: true) : Array.Empty<int>();
    }

    private static bool PrepareSweep(Campaign c)
    {
        if (c is null) return false;
        // Every day, whatever the defines say: a retired country something has brought back is a
        // country again (a save may carry records from a campaign that had the diet on).
        c.WakeTheReturned();
        GiveQuotes(c);
        if (c.Defines is not { LongCampaignEnabled: true } rules) return false;
        var every = Math.Max(7, rules.LongCampaignSweepDays / 7 * 7);
        return c.ElapsedDays > 0 && c.ElapsedDays % every == 0;
    }

    /// <summary>
    /// The sweep itself, whatever the day. Deterministic: it reads only the campaign, walks every
    /// list in its own order, and leaves the sleeping-relation table laid out as a load of the
    /// same world would lay it - so a host that swept and a guest that loaded its save hold the
    /// same tables in the same order.
    /// </summary>
    public static Report Run(Campaign c)
    {
        var report = _last = new Report();
        if (c is null) return report;
        foreach (var _ in RunStages(c, report, scheduled: false)) { }
        return report;
    }

    private static IEnumerable<int> RunStages(Campaign c, Report report, bool scheduled)
    {
        // Keep retirement, estate transfers and relation removal atomic. Never
        // carry a thread-local list, flag array or enumerator across a pause.
        using (scheduled ? SimProfiler.Measure("long campaign") : default)
        {
            _last = report;
            RetireCountries(c, report);
            DropRelations(c, report);
        }
        yield return 0;

        // A second campaign may have run on this thread in between.
        using (scheduled ? SimProfiler.Measure("long campaign") : default)
        {
            _last = report;
            PrunePublicImages(c, report);
        }
        yield return 0;

        using (scheduled ? SimProfiler.Measure("long campaign") : default)
        {
            _last = report;
            TrimEndedWars(c, report);
            // Thin against fixed spans on the usual monthly boundary, also
            // covering campaigns begun before the landless were sampled monthly.
            c.History.ThinAll(c);
            if (report.Retired > 0 || report.RelationsDropped + report.EmptyRelationsDropped > 0)
                DiagnosticLogs.Write("simulation", $"LONG_CAMPAIGN day={c.ElapsedDays} {report}");
        }
    }

    private static void RetireCountries(Campaign c, Report report)
    {
        var rules = c.Defines;
        var count = c.Nations.Count;
        var today = c.ElapsedDays;
        // Whoever came back since the list was last read is awake before anything is decided.
        c.RefreshActiveNations();

        var candidate = Flags(ref _candidate, count);
        var busy = Flags(ref _busy, count);
        var any = false;
        for (var id = 0; id < count; id++)
        {
            var n = c.Nations[id];
            if (n.RetiredDay >= 0) continue;
            if (Gone(c, n)) { candidate[id] = true; any = true; }
            // Not gone after all: the clock starts again the next time it is.
            else n.GoneSinceDay = -1;
        }

        var retiring = _retiring ??= new List<Nation>();
        retiring.Clear();
        if (any && rules.RetireDeadAfterDays > 0)
        {
            for (var id = 0; id < count; id++)
                if (candidate[id] && c.Nations[id].GoneSinceDay < 0)
                    c.Nations[id].GoneSinceDay = Math.Clamp(GoneDay(c, c.Nations[id]), 0, today);
            MarkBusy(c, candidate, busy);
            for (var id = 0; id < count; id++)
            {
                if (!candidate[id]) continue;
                var n = c.Nations[id];
                report.Gone++;
                if (busy[id]) report.Busy++;
                else if (today - n.GoneSinceDay >= rules.RetireDeadAfterDays) retiring.Add(n);
                else report.Waiting++;
            }
        }

        var retiredNow = Flags(ref _retiredNow, count);
        if (retiring.Count > 0)
        {
            var keys = _imageKeys ??= new HashSet<string>(StringComparer.Ordinal);
            keys.Clear();
            foreach (var n in retiring)
            {
                retiredNow[n.Id] = true;
                keys.Add(SocialMemory.NationKey(n));
            }
            // The estate first: an organisation wound up hands its fund back through the members'
            // books, and those books are what Retire then closes.
            StrikeEstates(c, retiredNow, report);
            foreach (var n in retiring) Retire(c, n, report);
            // What the living think of them goes with them: nothing asks about a country nothing
            // can deal with, and one that returns is judged as it is then.
            var activeForKeys = c.ActiveNations;
            for (var ai = 0; ai < activeForKeys.Count; ai++)
            {
                var audience = activeForKeys[ai];
                if (audience.PublicImages.Count == 0) continue;
                foreach (var key in keys)
                    if (audience.PublicImages.Remove(key)) report.ImagesDropped++;
            }
            retiring.Clear();
            keys.Clear();
            c.RetirementRevision++;
            c.RefreshActiveNations();
            c.MarkStrategicChange();
        }
    }
}
