using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// `--front-coverage [every]`: whether every country at war has its fronts along the whole of
/// its contact with everybody it is fighting (FrontCoverageAudit), sampled every few days over
/// the run. It prints the share of (province, enemy) pairs a war front covers, the share whose
/// war has a division of the country serving it, and the stretches left uncovered with the
/// enemies they face. A gap is "pending" when some war is marked moved, so the next step redraws
/// every front before the staff looks; "stale" when nothing will redraw it until the periodic
/// redraw - for those it says when the ground on either side last changed hands. It reads the
/// campaign and writes nothing into it.
/// </summary>
internal static class FrontCoverageReport
{
    [SimBenchReport("--front-coverage", SimBenchPhase.PostOpening, Order = 1428,
        Description = "Share of each warring country's contact with its enemies its fronts cover, every K days")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        var every = Math.Max(1, ctx.IntArg("--front-coverage", 5));
        campaign.IsPaused = false;
        var clock = new Stopwatch();
        long pairs = 0, covered = 0, manned = 0, mannable = 0, stale = 0, pending = 0, unfiled = 0;
        var samples = 0;
        var worst = new Dictionary<string, (int Samples, int Provinces, string Example)>();
        var tickMs = 0.0;
        var control = campaign.ProvinceController;
        var previous = control is null ? Array.Empty<ushort>() : (ushort[])control.Clone();
        var changedDay = new int[previous.Length];
        Array.Fill(changedDay, -1);
        var traced = 0;
        for (var day = 1; day <= ctx.Days; day++)
        {
            clock.Restart();
            campaign.TickDay();
            tickMs += clock.Elapsed.TotalMilliseconds;
            control = campaign.ProvinceController;
            if (control is not null && control.Length == previous.Length)
                for (var p = 1; p < control.Length; p++)
                    if (control[p] != previous[p]) { changedDay[p] = campaign.ElapsedDays; previous[p] = control[p]; }
            if (day % every != 0 && day != ctx.Days) continue;
            var result = FrontCoverageAudit.Measure(campaign);
            samples++;
            pairs += result.Pairs;
            covered += result.WarPairs;
            manned += result.MannedPairs;
            mannable += result.MannablePairs;
            stale += result.StalePairs;
            pending += result.PendingPairs;
            unfiled += result.UnfiledPairs;
            var gaps = result.Countries.SelectMany(row => row.WarGaps).ToList();
            if (day == ctx.Days)
                foreach (var row in result.Countries.Where(row => row.FieldDivisions > 0 && row.MannedPairs < row.Pairs))
                {
                    var nation = campaign.NationById(row.NationId);
                    var wars = Warfare.LiveWars(campaign).Where(w => !w.Ended && w.Involves(row.NationId)).ToList();
                    Console.WriteLine($"    unmanned {row.Tag}: {row.Pairs - row.MannedPairs}/{row.Pairs} pairs, {row.FieldDivisions} field division(s); " +
                                      string.Join("; ", wars.Select(w => $"{WarNames.Of(campaign, w)}: " +
                                          $"{campaign.Armies.Count(a => a.NationId == row.NationId && a.AssignedWarId == w.Id && a.TemplateId != MilitiaCore.TemplateId)} serving, " +
                                          $"{w.FriendlyFrontSet(row.NationId).Count(p => campaign.ProvinceController[p] == (ushort)nation.MapIndex)} own posts")) +
                                      $"; orders {string.Join(" ", campaign.Armies.Where(a => a.NationId == row.NationId && a.TemplateId != MilitiaCore.TemplateId).GroupBy(a => a.OrderKind).Select(g => $"{g.Key}x{g.Count()}"))}" +
                                      $"{(nation.IsHuman ? " (human)" : "")}");
                }
            Console.WriteLine($"  day {day,4}: {Warfare.LiveWars(campaign).Count(w => !w.Ended),3} wars, {result.Countries.Count,3} countries, " +
                              $"{result.Pairs,5} contact pairs, war fronts cover {result.WarShare,7:P2}, manned {result.MannedShare,7:P2}, " +
                              $"{gaps.Count} uncovered stretch(es) ({result.PendingPairs} pending, {result.StalePairs} stale, " +
                              $"{result.UnfiledPairs} on another war's front)");
            foreach (var gap in gaps)
            {
                var key = $"{campaign.NationById(gap.NationId)?.Tag} vs {string.Join("+", gap.Enemies.Select(id => campaign.NationById(id)?.Tag))}";
                var before = worst.GetValueOrDefault(key);
                worst[key] = (before.Samples + 1, before.Provinces + gap.Provinces.Count,
                    before.Example ?? $"day {day}: {FrontCoverageAudit.Describe(campaign, gap)}");
                if (result.RedrawPending || traced >= 12) continue;
                traced++;
                var p = gap.Provinces[0];
                var lastFront = Warfare.LiveWars(campaign).Where(w => !w.Ended).Select(w => w.LastFrontDay).DefaultIfEmpty(-1).Max();
                var around = campaign.ProvinceMap.Neighbors[p].Where(n => n < changedDay.Length && changedDay[n] >= 0)
                    .Select(n => $"#{n}@{changedDay[n]}{(campaign.Wars.Any(w => w.OriginalController.ContainsKey(n)) ? "w" : "")}");
                Console.WriteLine($"    stale {FrontCoverageAudit.Describe(campaign, gap)}; fronts last drawn day {lastFront}; " +
                                  $"#{p} changed {(changedDay[p] >= 0 ? "day " + changedDay[p] : "never")}" +
                                  $"{(campaign.Wars.Any(w => w.OriginalController.ContainsKey(p)) ? " (war capture)" : "")}; neighbours changed: " +
                                  string.Join(" ", around));
            }
        }
        Console.WriteLine($"FRONT_COVERAGE samples={samples} pairs={pairs} covered={covered} ({(pairs == 0 ? 1 : covered / (double)pairs):P3}) " +
                          $"manned={manned}/{mannable} ({(mannable == 0 ? 1 : manned / (double)mannable):P3}) pending={pending} stale={stale} " +
                          $"unfiled={unfiled} ms_per_day={tickMs / Math.Max(1, ctx.Days):0.0}");
        foreach (var (key, value) in worst.OrderByDescending(pair => pair.Value.Provinces).Take(20))
            Console.WriteLine($"  uncovered {key}: in {value.Samples} sample(s), {value.Provinces} province-sample(s); first {value.Example}");
        return 0;
    }
}
