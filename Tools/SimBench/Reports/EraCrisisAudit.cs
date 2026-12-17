using System;
using System.Collections.Generic;
using System.IO;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Follows the same landed countries and TroublesDays flag as EraAudit.MeasureEconomy.
/// SecularCycle only increments that counter during low weeks. Measure elapsed days
/// separately, including the intervening weeks before recovery. The opening state
/// may already be in crisis, so its duration is a lower bound.
/// </summary>
internal sealed class EraCrisisAudit
{
    internal sealed class Episode(Nation n, int day, bool initial)
    {
        public readonly int NationId = n.Id;
        public readonly string Tag = n.Tag;
        public readonly int StartDay = day;
        public readonly bool Initial = initial;
        public readonly long StartPopulation = Math.Max(0L, n.Population);
        public int LastActiveDay;
        public long LastPopulation;
        public float MinStability = n.Stability;
        public int? FirstAtOrBelow10;
        public int? EndDay;
        public string Outcome = "open";
        // Same convention as _country_periods.csv. The exit day is exclusive.
        public int ObservedDays => (EndDay ?? LastActiveDay) - StartDay;
    }

    private readonly Dictionary<int, Episode> _active = new();
    private readonly List<Episode> _episodes = new();
    private readonly List<string> _snapshots = new();
    private readonly int _openingDay;
    private int _initial, _recoveries, _disappearances, _deep, _deepRecoveries;

    public EraCrisisAudit(Campaign campaign)
    {
        _openingDay = campaign.ElapsedDays;
        Observe(campaign);
        Capture(campaign);
    }

    public void Observe(Campaign campaign)
    {
        int day = campaign.ElapsedDays;
        foreach (var n in campaign.Nations)
        {
            if (n.Movement is not null) continue;
            if (n.TroublesDays <= 0)
            {
                if (!_active.ContainsKey(n.Id) || !campaign.HasOwnedLand(n)) continue;
                _active.Remove(n.Id, out var recovered);
                recovered.EndDay = day;
                recovered.Outcome = "recovered";
                _recoveries++;
                if (recovered.FirstAtOrBelow10.HasValue) _deepRecoveries++;
                continue;
            }
            if (!campaign.HasOwnedLand(n)) continue;
            if (!_active.TryGetValue(n.Id, out var episode))
            {
                episode = new Episode(n, day, day == _openingDay);
                _active.Add(n.Id, episode);
                _episodes.Add(episode);
                if (episode.Initial) _initial++;
            }
            episode.LastActiveDay = day;
            episode.LastPopulation = Math.Max(0L, n.Population);
            episode.MinStability = Math.Min(episode.MinStability, n.Stability);
            if (n.Stability <= 0.10f && !episode.FirstAtOrBelow10.HasValue)
            {
                episode.FirstAtOrBelow10 = day;
                _deep++;
            }
        }

        // Losing the last province or ceasing to exist is not a recovery. A
        // restoration, even with the same national ID, starts a new observation.
        foreach (var (id, episode) in _active)
        {
            if (episode.LastActiveDay == day) continue;
            episode.EndDay = day;
            episode.Outcome = "disappeared";
            _active.Remove(id);
            _disappearances++;
        }
    }

    public void Capture(Campaign campaign)
    {
        long world = 0, affected = 0, prolongedPopulation = 0;
        int prolonged = 0, longest = 0;
        foreach (var n in campaign.Nations)
            if (n.Movement is null && campaign.HasOwnedLand(n)) world += Math.Max(0L, n.Population);
        foreach (var episode in _active.Values)
        {
            affected += episode.LastPopulation;
            longest = Math.Max(longest, episode.ObservedDays);
            if (episode.ObservedDays <= 730) continue;
            prolonged++;
            prolongedPopulation += episode.LastPopulation;
        }
        _snapshots.Add(FormattableString.Invariant(
            $"{campaign.Date.Year},{campaign.ElapsedDays},{world},{_active.Count},{affected},{prolonged},{prolongedPopulation},{longest},{_initial},{_episodes.Count - _initial},{_recoveries},{_disappearances},{_deep},{_deepRecoveries}"));
    }

    public void Write(string prefix, int seed)
    {
        using var yearly = new StreamWriter(prefix + "_crises_yearly.csv");
        yearly.WriteLine("seed,year,day,world_population,troubles_countries,troubles_population,over_730d_countries,over_730d_population,longest_open_days,initial_episodes,entries_total,recoveries_total,disappearances_total,at_or_below_10pct_total,recoveries_from_10pct_or_less_total");
        foreach (var snapshot in _snapshots) yearly.WriteLine(FormattableString.Invariant($"{seed},{snapshot}"));

        using var episodes = new StreamWriter(prefix + "_crisis_episodes.csv");
        episodes.WriteLine("seed,nation_id,tag,start_kind,start_day,end_day,observed_days,outcome,start_population,last_active_population,min_stability,first_at_or_below_10pct_day,days_from_10pct_to_recovery");
        foreach (var e in _episodes)
        {
            int? recoveryDays = e.Outcome == "recovered" ? e.EndDay - e.FirstAtOrBelow10 : null;
            episodes.WriteLine(FormattableString.Invariant(
                $"{seed},{e.NationId},{EraAudit.CsvEscape(e.Tag)},{(e.Initial ? "initial" : "entry")},{e.StartDay},{e.EndDay},{e.ObservedDays},{e.Outcome},{e.StartPopulation},{e.LastPopulation},{e.MinStability:R},{e.FirstAtOrBelow10},{recoveryDays}"));
        }
    }
}
