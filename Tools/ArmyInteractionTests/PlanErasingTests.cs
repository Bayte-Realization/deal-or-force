using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

static class PlanErasingTests
{
    private static void Check(bool ok, string label)
    { if (!ok) throw new Exception(label); Console.WriteLine("PASS erasing: " + label); }

    public static void Run()
    {
        var c = Campaign.CreateBootstrap(101);
        var own = c.NationByTag("POL"); var enemy = c.NationByTag("BLR");
        c.ConfigureSinglePlayer(own.Id);
        var a = c.Armies.First(x => x.NationId == own.Id);
        var b = c.Armies.Last(x => x.NationId == own.Id);
        var foreign = c.Armies.First(x => x.NationId == enemy.Id);
        var line = new DrawnFrontLine { Id = 8100, NationId = own.Id, Kind = FrontLineKind.Offensive, BorderNationId = enemy.Id };
        line.SourceProvinces.UnionWith(new[] { 1, 2 }); line.Provinces.Add(3); line.ObjectiveSequence.Add(3);
        line.ArmyIds.AddRange(new[] { a.Id, 999999, foreign.Id }); // b missing from stale roster
        line.Objectives[a.Id] = 3;
        c.FrontLines.Add(line);
        var untouched = new DrawnFrontLine { Id = 8101, NationId = enemy.Id, Kind = FrontLineKind.Defence };
        c.FrontLines.Add(untouched);
        foreach (var army in new[] { a, b })
        { army.FrontLineId = line.Id; army.Route.Add(1); army.PlannedRoute.Add(3); army.PlanActive = true;
          army.OrderKind = ArmyOrder.AdvanceFront; army.DirectOrder = true; army.ObjectiveStateMapIndex = 55; }
        a.BattleId = 890; var province = a.ProvinceId;
        new DeleteBattlePlanCommand { IssuerId = enemy.Id, FrontLineId = line.Id }.Apply(c);
        Check(c.FrontLines.Contains(line) && a.PlanActive, "foreign issuer cannot erase our plan");
        var command = new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = line.Id, ObjectiveOnly = true };
        Check(NetworkCommandCodec.TryEncode(command, out var name, out var json) &&
              NetworkCommandCodec.TryDecode(name, json, out var decoded) && decoded is DeleteBattlePlanCommand { ObjectiveOnly: true },
            "eraser command survives network codec");
        command.Apply(c);
        Check(c.FrontLines.Contains(line) && line.Kind == FrontLineKind.Defence && line.Provinces.SetEquals(new[] { 1, 2 }),
            "erase objective keeps original departure front and stable plan ID");
        Check(line.ObjectiveSequence.Count == 0 && line.Objectives.Count == 0 && line.SourceProvinces.Count == 0,
            "all offensive intent caches cleared");
        Check(line.ArmyIds.OrderBy(x => x).SequenceEqual(new[] { a.Id, b.Id }.OrderBy(x => x)),
            "stale dead/foreign roster repaired and missing current participant included");
        Check(new[] { a, b }.All(x => x.Route.Count == 0 && x.PlannedRoute.Count == 0 && !x.PlanActive && !x.DirectOrder && x.OrderKind == ArmyOrder.DefendFront),
            "offensive routes stop for every participant");
        Check(a.BattleId == 890 && a.ProvinceId == province, "erasing does not cancel a battle or teleport units");
        new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = untouched.Id }.Apply(c);
        Check(c.FrontLines.Contains(untouched), "foreign plans protected");
        new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = line.Id, ObjectiveOnly = true }.Apply(c);
        Check(c.FrontLines.Contains(line), "objective-only click on a non-offensive plan is harmless");
        new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = line.Id }.Apply(c);
        Check(!c.FrontLines.Contains(line) && new[] { a, b }.All(x => x.FrontLineId < 0 && x.OrderKind == ArmyOrder.Manual),
            "erase complete plan removes it and leaves units under manual control");
        new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = line.Id }.Apply(c);
        Check(c.FrontLines.Count == 1, "repeated deletion is idempotent and keeps unrelated plans");
        var ghost = new DrawnFrontLine { Id = 8102, NationId = own.Id }; ghost.ArmyIds.Add(999999); c.FrontLines.Add(ghost);
        new DeleteBattlePlanCommand { IssuerId = own.Id, FrontLineId = ghost.Id }.Apply(c);
        Check(!c.FrontLines.Contains(ghost), "orphaned plans can be deleted without surviving divisions");
        RemovalScopes();
    }

    private static void RemovalScopes()
    {
        var c = Campaign.CreateBootstrap(102);
        var own = c.NationByTag("POL");
        c.ConfigureSinglePlayer(own.Id);
        var pair = c.Armies.Where(a => a.NationId == own.Id).Take(2).ToArray();
        var group = new DrawnFrontLine { Id = 9011, NationId = own.Id };
        var other = new DrawnFrontLine { Id = 9012, NationId = own.Id };
        var foreign = new DrawnFrontLine { Id = 9013, NationId = c.NationByTag("BLR").Id };
        c.FrontLines.Clear();
        c.FrontLines.AddRange(new[] { other, foreign, group });
        foreach (var army in pair)
        {
            army.FrontLineId = group.Id;
            army.OrderKind = ArmyOrder.AdvanceFront;
            army.DirectOrder = false;
        }
        pair[1].DirectOrder = true;
        pair[1].OrderProvinceId = 123;
        pair[1].Route.Add(123);
        var selection = new[] { pair[0] };
        var request = new ArmyPlanRemoval(c, own, selection);
        Check(request.Country.Lines.SequenceEqual(new[] { 9011, 9012 }) &&
            request.Selected.Lines.SequenceEqual(new[] { 9011 }), "global scope includes empty home plans only");
        Check(request.Selected.Members.Length == 2 && request.Selected.OutsideSelection == 1 &&
            request.Selected.KeepOrders.SequenceEqual(new[] { pair[1].Id }),
            "preview counts shared plans from current assignments, preserving independent orders");
        Check(c.Commands.Count == 0 && !request.StillCurrent(c, pair, false), "a preview is inert and a new selection invalidates it");
        c.ObserverMode = true;
        Check(request.Submit(c, selection, true) != "" && c.Commands.Count == 0, "observer cannot send a stale order");
        c.ObserverMode = false;
        pair[1].FrontLineId = other.Id;
        Check(request.Submit(c, selection, false) != "" && c.Commands.Count == 0, "changed shared membership requires a fresh preview");
        pair[1].FrontLineId = group.Id;
        c.FrontLines[0] = new DrawnFrontLine { Id = 9012, NationId = own.Id };
        Check(request.Submit(c, selection, true) != "" && c.Commands.Count == 0, "redraw with a reused ID is not a confirmed plan");
        Check(request.Submit(c, selection, false) == "", "changing another front does not block clearing this one");
        c.Commands.ApplyAll(c);
        Check(pair.All(a => a.FrontLineId < 0) && pair[1].OrderProvinceId == 123 && pair[1].Route.Contains(123) &&
            pair[1].DirectOrder, "clearing a shared plan leaves independent movement intact");
        Check(c.FrontLines.Count == 2 && c.FrontLines.Contains(foreign), "unlinking never prunes empty lines across armies or nations");
        var all = new ArmyPlanRemoval(c, own, selection);
        Check(all.Selected.Lines.Length == 0 && all.Submit(c, selection, true) == "", "can clear all with a detached division selected");
        c.Commands.ApplyAll(c);
        Check(c.FrontLines.SequenceEqual(new[] { foreign }), "clear all removes exactly the current player's plans");
    }
}
