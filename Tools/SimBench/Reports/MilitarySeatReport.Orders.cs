using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

namespace DealOrForce.Tools;

internal sealed partial class MilitarySeatReport
{
    private bool Recruiting => _profile is Profile.Recruit or Profile.Advance;
    private bool Manual => _profile is Profile.Defend or Profile.Reserve or Profile.Mobilise or Profile.Rally;

    private void Configure()
    {
        ConfigureDelegation();
        if (Manual) new AdoptStrategicDoctrineCommand { IssuerId = _seat.Id, DoctrineId = "homeland_defence" }.Apply(_game);
        switch (_profile)
        {
            case Profile.Mobilise:
                new SetMilitarySpendingCommand { IssuerId = _seat.Id, Value = .15f }.Apply(_game);
                break;
            case Profile.Reserve:
                Raise();
                break;
            case Profile.Advance:
            case Profile.Recruit:
                BatchActionUndo.ExecuteEverywhereRecruitment(_game, _seat, null, "mechanized_corps",
                    MobilisationMode.Standard, 4, isQuarter: true);
                break;
        }
    }

    private void ConfigureDelegation()
    {
        if (Recruiting) Delegate(Delegation.Army, false);
        if (Recruiting || _profile is Profile.Auto or Profile.Ally)
            Delegate(Delegation.Command, _profile != Profile.Advance);
        if (_profile is not (Profile.Reserve or Profile.Mobilise or Profile.Rally)) Delegate(Delegation.Navy, true);
    }

    private void Delegate(string portfolio, bool value) =>
        new SetDelegationCommand { IssuerId = _seat.Id, Portfolio = portfolio, Delegated = value }.Apply(_game);

    private void Raise()
    {
        foreach (var mode in new[] { MobilisationMode.TotalMobilisation, MobilisationMode.RapidCallUp, MobilisationMode.Standard })
        {
            var order = new RaiseArmyCommand
            {
                IssuerId = _seat.Id, StateMapIndex = _seat.CapitalStateMapIndex, TemplateId = "line_infantry",
                Mode = mode, AllowDeficit = true
            };
            order.Apply(_game);
            if (order.FailureReason.Length == 0) return;
        }
    }

    // Use the ordinary campaign command for every action. A movement cannot
    // declare a state war or queue state recruitment until it gains land.
    private bool TryMovementStart()
    {
        if (!_seat.Landless) return true;
        var definition = Movements.DefinitionOf(_seat);
        if (definition is null || _game.ElapsedDays % 7 != 0) return false;
        var region = definition.Homeland.Select(id => Movements.StateById(_game, id))
            .FirstOrDefault(s => s is not null && MovementReach.CanClaimTerritory(_game, _seat, s));
        if (region is null) return false;
        TryMovementAction(region);
        return !_seat.Landless;
    }

    private void TryMovementAction(ScenarioState region)
    {
        foreach (var action in new[] { "rise", "services", "campaign", "fundraise" })
        {
            int place = action == "fundraise" ? -1 : region.MapIndex;
            if (!MovementActions.CanDo(_game, _seat, action, place, -1)) continue;
            new MovementActionCommand { IssuerId = _seat.Id, StateMapIndex = place, Action = action }.Apply(_game);
            Console.WriteLine($"MOVEMENT day={_game.ElapsedDays} action={action} landed={!_seat.Landless}");
            break;
        }
    }

    private bool CanTakeFrontOrder(Army unit) =>
        unit.NationId == _seat.Id && unit.TemplateId != "militia" && !unit.SupportOnly && !unit.InBattle;

    private bool ReadyToAdvance(Army unit) =>
        CanTakeFrontOrder(unit) && unit.Personnel > 0 && unit.ReadyDay <= _game.ElapsedDays && unit.Organisation > .4f;

    // Keep Recruit's opening and war goal. The player runs the advance through
    // normal line orders, using only the readiness of their own formations.
    private void AdvanceFront()
    {
        if (_war is not { Ended: false } || (_game.ElapsedDays - _war.StartedDay) % 7 != 0) return;
        foreach (var unit in _game.Armies.Where(ReadyToAdvance).OrderBy(a => a.Id))
            AdvanceUnit(unit);
    }

    private void AdvanceUnit(Army unit)
    {
        if (_orders.Add(unit.Id) || unit.OrderKind != ArmyOrder.AdvanceFront)
        {
            new SetArmyStanceCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Stance = ArmyStance.Aggressive }.Apply(_game);
            new SetArmyOrderCommand
            {
                IssuerId = _seat.Id, ArmyId = unit.Id, WarId = _war.Id, Order = ArmyOrder.AdvanceFront
            }.Apply(_game);
        }
        if (!unit.PlanActive)
            new SetArmyPlanExecutionCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Active = true }.Apply(_game);
    }

    private void Orders()
    {
        if (_profile == Profile.Advance)
        {
            AdvanceFront();
            return;
        }
        if (!Manual) return;

        PrepareDefence();
        if (_war is not { Ended: false }) return;
        if (_game.ElapsedDays % 7 == 0) WeeklyOrders();
        if (_profile == Profile.Defend) DefendFront();
    }

    // Stance and plan execution are set once for each arrival, including before war.
    private void PrepareDefence()
    {
        foreach (var unit in _game.Armies)
        {
            if (unit.NationId != _seat.Id || !_stance.Add(unit.Id)) continue;
            new SetArmyStanceCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Stance = ArmyStance.LastStand }.Apply(_game);
            if (_profile != Profile.Rally)
                new SetArmyReinforcementPriorityCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Priority = ReinforcementPriority.High }.Apply(_game);
            new SetArmyPlanExecutionCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Active = false }.Apply(_game);
        }
    }

    private void WeeklyOrders()
    {
        if (_profile == Profile.Rally)
        {
            if (_game.ElapsedDays >= CounterDay) Rally();
            return;
        }
        const string mobilisation = "emergency_mobilisation";
        if (DecisionCatalog.Find(mobilisation) is not { } decision) return;
        if (DecisionCatalog.IsBlocked(_game, _seat, decision)) return;
        new TakeDecisionCommand { IssuerId = _seat.Id, DecisionId = mobilisation }.Apply(_game);
    }

    private void DefendFront()
    {
        foreach (var unit in _game.Armies)
        {
            if (!CanTakeFrontOrder(unit) || !_orders.Add(unit.Id)) continue;
            new SetArmyOrderCommand { IssuerId = _seat.Id, ArmyId = unit.Id, Order = ArmyOrder.DefendFront }.Apply(_game);
        }
    }

    private void Declare()
    {
        if (!CampaignDiplomacy.CanDeclareWar(_game, _seat.Id, _other.Id, out var reason, onOwnInitiative: true))
        {
            Console.WriteLine("DECLINED " + reason);
            return;
        }
        var calls = _profile == Profile.Ally ? Allies() : Array.Empty<int>();
        var goal = Recruiting ? Claim() : -1;
        new DeclareWarCampaignCommand
        {
            IssuerId = _seat.Id, TargetId = _other.Id, ClaimedStateMapIndex = goal, InvitedNationIds = calls
        }.Apply(_game);
        Console.WriteLine($"DECLARE day={_game.ElapsedDays} goal={goal} invitations={calls.Length}");
    }

    private int[] Allies() => WarDeclarationPlanning.Preview(_game, _seat.Id, _other.Id).Support
        .Where(o => !o.Defending && !o.Automatic && o.CanInvite && !o.HumanDecision && o.ExpectedJoin && o.Role == "Ally")
        .Where(o => CampaignDiplomacy.Peek(_game, o.NationId, _seat.Id)?.Stance == DiplomaticStance.Allied)
        .Select(o => o.NationId).ToArray();

    private int Claim()
    {
        var map = _game.ProvinceMap;
        var coast = SeaLanes.CoastalProvinces(map).ToHashSet();
        var bases = coast.Where(p => _game.ProvinceController[p] == _seat.MapIndex).ToArray();
        bool Adjacent(int p) => map.LandNeighbors[p].Any(n => _game.ProvinceController[n] == _seat.MapIndex);
        var candidates = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => map.ProvinceToNation[p] == _other.MapIndex && _game.ProvinceController[p] == _other.MapIndex)
            .GroupBy(p => map.ProvinceToState[p])
            .Select(g => new
            {
                Id = (int)g.Key, Border = (double)g.Count(Adjacent) / g.Count(),
                Sea = g.Where(coast.Contains).SelectMany(p => bases.Select(b => Distance(b, p))).DefaultIfEmpty(int.MaxValue).Min()
            });
        return candidates.Where(x => x.Border > 0 || x.Sea != int.MaxValue)
            .OrderByDescending(x => x.Border).ThenBy(x => x.Sea).ThenBy(x => x.Id).FirstOrDefault()?.Id ?? -1;
    }

    private int Distance(int a, int b)
    {
        var map = _game.ProvinceMap;
        int lhs = map.ProvinceCenterCell[a], rhs = map.ProvinceCenterCell[b];
        int x = Math.Abs(lhs % map.Width - rhs % map.Width);
        x = Math.Min(x, map.Width - x);
        int y = lhs / map.Width - rhs / map.Width;
        return x * x + y * y;
    }
}
