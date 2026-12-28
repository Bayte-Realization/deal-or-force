// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class MilitarySeatReport
{
    private bool FrontLog { get; init; }
    private int CounterDay { get; init; }
    private int[] _home;
    private bool[] _lost;
    private int _held, _low, _lowDay;
    private long _force, _lowForce;
    private int _sorties;
    private bool _emptyFront;

    private Army[] ArmyToday() => _game.Armies.Where(a => a.NationId == _seat.Id && a.Personnel > 0).ToArray();

    // PlanActive defaults to true even for manual or defensive orders.
    // Only an executing offensive plan reserves a unit or target.
    private static bool ExecutingAttack(Army unit) =>
        unit.PlanActive && unit.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead;

    // Only the player's own territory and units guide these orders. The
    // observer records losses separately. It never feeds the choice of target.
    private void Rally()
    {
        if (_held == _home.Length) return;
        var units = ArmyToday();
        foreach (var target in _home)
        {
            if (_game.ProvinceController[target] != _other.MapIndex ||
                units.Any(u => ExecutingAttack(u) && u.OrderProvinceId == target)) continue;
            var adjacent = _game.ProvinceMap.LandNeighbors[target];
            var next = units.Where(u => adjacent.Contains(u.ProvinceId) && u.Organisation > .6f &&
                    u.ReadyDay <= _game.ElapsedDays && !u.InBattle && !u.IsMoving && !ExecutingAttack(u))
                .OrderByDescending(u => units.Count(t => t.ProvinceId == u.ProvinceId))
                .ThenByDescending(u => u.Personnel).ThenBy(u => u.Id).FirstOrDefault();
            if (next is null) continue;
            new SetArmyStanceCommand { IssuerId = _seat.Id, ArmyId = next.Id, Stance = ArmyStance.Balanced }.Apply(_game);
            var order = new MoveArmyCommand { IssuerId = _seat.Id, ArmyId = next.Id, TargetProvinceId = target };
            order.Apply(_game);
            if (order.Result == ArmyMoveResult.AttackIssued) _sorties++;
            Console.WriteLine($"RALLY day={_game.ElapsedDays} target={target} unit={next.Id} result={order.Result}");
        }
    }

    private void ObserveFront()
    {
        if (_home is null)
        {
            _home = Enumerable.Range(1, _game.ProvinceMap.ProvinceCount)
                .Where(p => _initialOwners[p] == _seat.MapIndex && _initial[p] == _seat.MapIndex &&
                    !_game.ProvinceMap.IsWater(p)).ToArray();
            _lost = new bool[_home.Length];
            _low = _held = _home.Length;
            _lowForce = _force = ArmyToday().Sum(u => (long)u.Personnel);
        }
        int held = 0;
        for (int i = 0; i < _home.Length; i++)
            if (_game.ProvinceController[_home[i]] == _seat.MapIndex) held++;
            else _lost[i] = true;
        if (held < _low) { _low = held; _lowDay = _game.ElapsedDays; }
        long soldiers = 0;
        foreach (var u in _game.Armies)
            if (u.NationId == _seat.Id && u.Personnel > 0) soldiers += u.Personnel;
        _lowForce = Math.Min(_lowForce, soldiers);
        var changed = held != _held;
        _held = held;
        if (_war is null || _war.Ended) return;
        if (_war.PendingOfferDay == _game.ElapsedDays && PeaceOffers.AwaitingAnswer(_war, _seat.Id))
        {
            // The menu field can still contain an older term when a written demand arrives.
            var terms = _war.PendingOfferIsWritten
                ? $"Written unconditional={_war.PendingOffer?.Unconditional} provinces={_war.PendingOffer?.Provinces?.Count}"
                : _war.PendingOfferTerms.ToString();
            Console.WriteLine($"INCOMING day={_game.ElapsedDays} war={_war.Id} from={_game.NationById(_war.PendingOfferFromId)?.Tag} " +
                $"terms={terms} expires={_war.PendingOfferExpiresDay} answer=none");
        }
        var empty = _held == 0 && soldiers == 0;
        bool report = changed || _game.ElapsedDays % 30 == 0;
        if (empty && (!_emptyFront || report)) DescribeEmptyFront();
        _emptyFront = empty;
        if (!report) return;
        var state = FieldVictory.Read(_game, _war, _seat.Id);
        Console.WriteLine($"FRONT day={_game.ElapsedDays} controlled={_held} force={soldiers} wins={state.Wins} " +
            $"battles={state.Fought} losses={state.OwnLosses:F0} enemy={state.EnemyLosses:F0} barrier={state.Barrier}");
    }

    // FRONT counts starting provinces still held and personnel in the field.
    // Losing both need not end a war or remove the country from the map.
    private void DescribeEmptyFront()
    {
        var map = _game.ProvinceMap;
        int owned = 0, controlled = 0;
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.IsWater(p)) continue;
            if (map.ProvinceToNation[p] == _seat.MapIndex) owned++;
            if (_game.ProvinceController[p] == _seat.MapIndex) controlled++;
        }
        int wars = _game.Wars.Count(w => !w.Ended && w.Involves(_seat.Id));
        int partners = (_war.IsAttacking(_seat.Id) ? _war.AttackerAllies : _war.DefenderAllies).Count;
        Console.WriteLine($"FRONT_DETAIL day={_game.ElapsedDays} war={_war.Id} live={Warfare.LiveWars(_game).Contains(_war)} " +
            $"owned={owned} controlledAnywhere={controlled} states={_game.StatesOf(_seat).Length} wars={wars} partners={partners} " +
            $"hidden={Partisans.Hidden(_seat):F0} detachments={Partisans.DetachmentsInHiding(_game, _seat)} " +
            $"occupiedByEnemySide={PeaceNegotiation.IsTotallyOccupiedInWar(_game, _war, _seat)} " +
            $"pending={PeaceOffers.AwaitingAnswer(_war, _seat.Id)}");
    }

    private void HomeReport(string phase)
    {
        if (_home is null) return;
        int back = 0;
        for (int i = 0; i < _home.Length; i++)
            if (_lost[i] && _game.ProvinceController[_home[i]] == _seat.MapIndex &&
                _game.ProvinceMap.ProvinceToNation[_home[i]] == _seat.MapIndex) back++;
        Console.WriteLine($"{phase} day={_game.ElapsedDays} home={_home.Length} low={_low} lowDay={_lowDay} " +
            $"lost={_lost.Count(x => x)} recovered={back} preTreaty={_held} " +
            $"startForce={_force} minForce={_lowForce} attacks={_sorties}");
    }
}
