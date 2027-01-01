// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>A landing is news immediately. Sustained loss of inhabited ground can shake the whole country.</summary>
internal readonly struct MainlandPressure
{
    internal const string Prefix = "mr_pressure/";
    private const string Shock = "mainland_regime_shock";
    private const int UnitsPerDay = 10;
    private const int Days = 7;
    private const int Week = Days * UnitsPerDay;
    private const double FullShare = 0.05;

    private readonly Campaign _world;
    private readonly Nation _holder;
    private readonly Nation _rival;

    internal MainlandPressure(Campaign world, Nation holder, Nation rival)
    {
        _world = world;
        _holder = holder;
        _rival = rival;
    }

    // Reclamation runs after the daily modifier pass. An expiry tomorrow keeps the immediate
    // political signal and today's army checks, without paying a countrywide weekly drift.
    internal void Bridgehead() => EnsureDays(1);

    internal void Review(int war, Dictionary<int, int> occupied)
    {
        int dose = DailyUnits(occupied);
        if (dose > 0 && Earn(war, dose)) EnsureDays(Days + 1);
    }

    // Start at a local majority and scale continuously to the entire region. Count its
    // residents once, independent of how many tiny provinces the map author cut there.
    internal int DailyUnits(Dictionary<int, int> occupied)
    {
        if (_rival.Population <= 0) return 0;
        var areas = SeparateLandArea.For(_world.ProvinceMap);
        double exposed = 0;
        foreach (var state in _world.StatesOf(_rival))
            if (state.Population > 0 && occupied.ContainsKey(state.MapIndex))
                exposed += state.Population * Loss(state.MapIndex, areas);
        return Units(exposed / _rival.Population);
    }

    private double Loss(int region, long[] areas)
    {
        var map = _world.ProvinceMap;
        long whole = 0, held = 0;
        foreach (int p in map.ProvincesOfState(region))
        {
            if (map.IsWater(p) || map.ProvinceToNation[p] != _rival.MapIndex) continue;
            // Small custom boards have no spherical scale. Give each land province a vote.
            long weight = Math.Max(1L, areas[p]);
            whole += weight;
            if (_world.ProvinceController[p] == _holder.MapIndex) held += weight;
        }
        return Exposure(held, whole);
    }

    internal static double Exposure(long held, long whole) =>
        whole <= 0 ? 0 : Math.Clamp(2.0 * held / whole - 1.0, 0, 1);

    internal static int Units(double share) =>
        (int)Math.Clamp(share * (UnitsPerDay / FullShare), 0, UnitsPerDay);

    // Reuse the saved decision clocks. Keep the last credited day and an offset from it in
    // tenths of a full day. A missing day cancels a full day's credit. Even a capture on
    // every other day therefore cannot pay a week. Old, dormant keys carry no credit.
    internal bool Earn(int war, int units)
    {
        int day = _world.ElapsedDays;
        string key = FormattableString.Invariant($"{Prefix}{war}/{_holder.Id}");
        var clocks = _rival.DecisionAvailableDay;
        int last = clocks.GetValueOrDefault(key, -1);
        if (last >= day || units <= 0) return false;
        string balance = key + "/held";
        long missed = (long)day - last - 1;
        long recorded = last < 0 ? 0 : (long)clocks.GetValueOrDefault(balance) - last;
        int carry = (int)Math.Clamp(recorded - UnitsPerDay * missed, 0L, Week - 1L);
        int next = carry + Math.Min(units, UnitsPerDay);
        clocks[key] = day;
        clocks[balance] = day + next % Week;
        return next >= Week;
    }

    private void EnsureDays(int days)
    {
        // Do not truncate an older grant, a scripted spirit or pressure earned in another war.
        foreach (var active in _rival.Modifiers)
            if (string.Equals(active.Id, Shock, StringComparison.OrdinalIgnoreCase) &&
                active.DaysRemaining(_world.ElapsedDays) >= days)
                return;
        ModifierSystem.Grant(_world, _rival, Shock, days);
    }
}
