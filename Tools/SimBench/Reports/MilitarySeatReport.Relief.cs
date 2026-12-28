// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class MilitarySeatReport
{
    // Optional player orders for Mobilise. Choose the post from the opening
    // borders and our own roster. The campaign quotes and executes each move.
    private bool LegalRelief { get; init; }
    private int _reliefPost;
    private int _reviewReliefDay = -1;

    private void PrepareRelief()
    {
        var map = _game.ProvinceMap;
        var border = _home.Where(p => map.LandNeighbors[p].Any(q => _initial[q] == _other.MapIndex)).ToHashSet();
        if (border.Count == 0) return;
        var units = ArmyToday();
        var people = units.GroupBy(a => a.ProvinceId).ToDictionary(g => g.Key, g => g.Sum(a => (long)a.Personnel));
        int WeakPost() => border.OrderBy(p => people.GetValueOrDefault(p)).ThenBy(p => p).First();
        _reliefPost = WeakPost();
        foreach (var unit in units.Where(a => a.TemplateId == "line_infantry" && _home.Contains(a.ProvinceId) &&
                     !border.Contains(a.ProvinceId) && !a.InBattle && !a.IsMoving)
                     .OrderByDescending(a => a.Personnel).ThenBy(a => a.Id).Take(2))
        {
            int target = WeakPost();
            int origin = unit.ProvinceId;
            var quote = Expeditions.Quote(_game, unit, target);
            var funds = _seat.Treasury;
            var order = new ExpeditionCommand
            {
                IssuerId = _seat.Id, ArmyId = unit.Id, Action = Expeditions.Airlift, TargetId = target
            };
            _game.Commands.Enqueue(order);
            _game.Commands.ApplyAll(_game);
            if (order.Done) people[target] = people.GetValueOrDefault(target) + unit.Personnel;
            Console.WriteLine($"LIFT day={_game.ElapsedDays} unit={unit.Id} men={unit.Personnel} from={origin} to={target} " +
                $"days={quote.Days} cost={quote.Cost:F7} funds={funds:F7}->{_seat.Treasury:F7} completed={order.Done} available={unit.ReadyDay}");
        }
    }

    private void RelievePost()
    {
        if (_game.ElapsedDays == 0) PrepareRelief();
        if (_reliefPost <= 0 || _war is not { Ended: false }) return;
        if (_reviewReliefDay < 0)
        {
            if (FieldVictory.Read(_game, _war, _seat.Id).HomeWins >= 2)
                _reviewReliefDay = _game.ElapsedDays + 1;
            return;
        }
        if (_game.ElapsedDays < _reviewReliefDay || _game.ProvinceController[_reliefPost] != _seat.MapIndex) return;
        var units = ArmyToday();
        var defenders = units.Where(a => a.ProvinceId == _reliefPost).ToArray();
        if (defenders.Length == 0 || defenders.Average(a => a.Organisation) >= .55f) return;
        var adjacent = _game.ProvinceMap.LandNeighbors[_reliefPost];
        var reserve = units.Where(a => adjacent.Contains(a.ProvinceId) && _game.ProvinceController[a.ProvinceId] == _seat.MapIndex &&
            !a.InBattle && !a.IsMoving && a.ReadyDay <= _game.ElapsedDays).ToArray();
        if (reserve.Length < 4) return;
        var ready = reserve.Where(a => a.TemplateId == "line_infantry" && a.Organisation >= .8f && a.SupplyLevel >= .65f)
            .OrderByDescending(a => a.Personnel).ThenBy(a => a.Id).Take(2).ToArray();
        if (ready.Length < 2) return;
        foreach (var unit in ready)
        {
            var move = new MoveArmyCommand { IssuerId = _seat.Id, ArmyId = unit.Id, TargetProvinceId = _reliefPost };
            _game.Commands.Enqueue(move);
            _game.Commands.ApplyAll(_game);
            Console.WriteLine($"RELIEF day={_game.ElapsedDays} defenders={defenders.Length} org={defenders.Average(a => a.Organisation):F3} " +
                $"unit={unit.Id} men={unit.Personnel} to={_reliefPost} result={move.Result}");
        }
        _reliefPost = 0;
    }

    private void ReliefReport()
    {
        var retained = _home.Count(p => _game.ProvinceMap.ProvinceToNation[p] == _seat.MapIndex &&
            _game.ProvinceController[p] == _seat.MapIndex);
        Console.WriteLine($"LEGAL_HOME day={_game.ElapsedDays} retained={retained} initial={_home.Length} hash={CampaignFingerprint.Of(_game)}");
    }
}
