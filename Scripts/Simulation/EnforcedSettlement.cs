// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>One calculation for the occupation displayed before peace and the border actually signed.</summary>
internal sealed class EnforcedSettlement
{
    private readonly Campaign _world;
    private readonly StrategicWar _war;
    private readonly Nation _winner;
    private readonly Nation _surrendering;
    private readonly bool _goalOnly;
    private readonly List<int> _rejoined;
    private readonly HashSet<int> _recovered;
    private readonly List<(int Province, ushort Controller)> _withdrawals = new();
    private List<int> _grants = new();

    internal bool MinimumOnly { get; private set; }
    internal bool Indemnity { get; private set; }
    internal int WinnerIndex => _winner?.MapIndex ?? 0;
    internal IEnumerable<int> Transfers => _grants;
    internal IEnumerable<(int Province, ushort Controller)> Returns => _withdrawals;

    internal EnforcedSettlement(Campaign world, StrategicWar war, int proposer, PeaceTerms terms)
    {
        _world = world;
        _war = war;
        _goalOnly = terms == PeaceTerms.EnforceWarGoal;
        _winner = world.NationById(terms == PeaceTerms.Capitulate ? war.EnemyLeaderOf(proposer) : proposer);
        if (terms != PeaceTerms.Capitulate) return;

        _surrendering = world.NationById(proposer);
        _rejoined = Reintegration.CapitulationGround(world, war, _surrendering, _winner);
        if (_rejoined.Count == 0) return;
        _recovered = new HashSet<int>(_rejoined);
        if (PeaceAnnexation.KeepLastRegion(world, war, _recovered))
            _rejoined.RemoveAll(p => !_recovered.Contains(p));
    }

    private bool Keeps(int province) =>
        _winner is not null && _world.ProvinceController[province] == _winner.MapIndex &&
        _world.ProvinceOccupation[province] >= _world.Defines.OccupationSecureThreshold &&
        (!_goalOnly || _world.ProvinceMap.ProvinceToState[province] == _war.ClaimedStateMapIndex) &&
        PeaceNegotiation.EnemyGround(_world, _war, province, _winner.Id);

    private void Collect()
    {
        foreach (var (province, before) in _war.OriginalController)
        {
            if (_recovered?.Contains(province) == true || !PeaceOccupation.MaySettle(_world, _war, province)) continue;
            if (Keeps(province)) _grants.Add(province);
            else if (_world.ProvinceController[province] != before) _withdrawals.Add((province, before));
        }
    }

    internal void Preview()
    {
        Collect();
        if (_rejoined is { Count: > 0 })
        {
            // Capitulation can first reunite and split states. Only those recoveries
            // are certain until that new topology exists. Never promise a second award.
            MinimumOnly = _grants.Count > 0;
            if (MinimumOnly) _withdrawals.Clear();
            _grants = _rejoined;
            return;
        }
        PlanBorder();
        if (_surrendering is not null && _grants.Count == 0 && PeaceAnnexation.LimitedFrontier(_world, _war))
            Indemnity = true;
    }

    private void PlanBorder()
    {
        if (_grants.Count == 0) return;
        var settled = _world.SettleAfterWithdrawals(_war, _grants, _winner, _withdrawals, out var reserved);
        Indemnity = reserved && settled.Count == 0;
        var final = new HashSet<int>(settled);
        foreach (var p in _grants)
            if (!final.Contains(p)) _withdrawals.Add((p, _war.OriginalController[p]));
        _grants = settled;
    }

    internal void Sign()
    {
        // Preserve the order of the two historical transfers and the original
        // controller changes, including withdrawals later covered by rounding.
        if (_rejoined is { Count: > 0 })
        {
            foreach (var p in _rejoined) _world.SetProvinceController(p, (ushort)_winner.MapIndex);
            Transfer(_rejoined, conquest: false);
        }
        Collect();
        PlanBorder();
        foreach (var (p, before) in _withdrawals) _world.SetProvinceController(p, before);
        if (_grants.Count > 0)
        {
            Transfer(_grants, conquest: true);
            ApplyTerritorialShock();
        }
        Indemnity = _winner is not null && _war.AnnexedProvinces == 0 &&
            (_surrendering is not null || Indemnity) && PeaceAnnexation.LimitedFrontier(_world, _war);
        if (!Indemnity && _surrendering is not null && !_war.CivilConflict)
            AiStatecraft.ImposeAfterCapitulation(_world, _winner, _surrendering);
    }

    private void Transfer(List<int> provinces, bool conquest)
    {
        var people = PeaceTransfers.Before(_world, provinces);
        var created = StatePartition.Annex(_world, provinces, _winner, asConquest: conquest);
        PeaceTransfers.After(_world, people, _winner);
        if (!conquest)
        {
            _war.AnnexedProvinces = provinces.Count;
            _war.CreatedStates = created.Count;
            return;
        }
        _war.AnnexedProvinces += provinces.Count;
        _war.CreatedStates += created.Count;
    }

    private void ApplyTerritorialShock()
    {
        if (_war.CivilConflict || _world.NationById(_war.EnemyLeaderOf(_winner.Id)) is not { } defeated) return;
        NationalCourses.Shock(_world, defeated, 0.55f, "course.shock.territorial_loss");
        var states = _world.StatesOf(defeated);
        for (var i = 0; i < states.Length; i++)
            states[i].Radicalism = M.Clamp01(states[i].Radicalism + 0.06f);
    }
}

public sealed partial class Campaign
{
    // The border solver reads a coastal foothold *after* unsecured troops
    // have gone home. Only control and occupation change in that step. Keep
    // this temporary read view private. Never touch the live route log, call
    // a mutator on the view or return a shallow copy to a caller.
    internal List<int> SettleAfterWithdrawals(StrategicWar war, List<int> held, Nation holder,
        List<(int Province, ushort Controller)> withdrawals, out bool reserved)
    {
        if (withdrawals.Count == 0)
            return PeaceNegotiation.SettleOccupation(this, war, held, holder, out reserved);
        var view = (Campaign)MemberwiseClone();
        view.ProvinceController = (ushort[])ProvinceController.Clone();
        view.ProvinceOccupation = (float[])ProvinceOccupation.Clone();
        foreach (var (province, controller) in withdrawals)
        {
            view.ProvinceController[province] = controller;
            view.ProvinceOccupation[province] = 0f;
        }
        return PeaceNegotiation.SettleOccupation(view, war, held, holder, out reserved);
    }
}
