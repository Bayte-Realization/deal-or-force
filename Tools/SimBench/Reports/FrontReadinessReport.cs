using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class BenchChecks
{
    [SimBenchReport("--front-readiness", SimBenchPhase.AfterMap, Order = 295,
        Description = "Check losses and the field army after [days], or inspect a --load snapshot. --front-tag TAG traces a stack. --drawn-only checks a painted defence.")]
    public static int RunFrontReadiness(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (!ctx.Mapped || c.SimulationFault.Length > 0) return 2;
        var days = ctx.Has("--load") ? 0 : ctx.Days;
        var drawn = ctx.Has("--drawn-only");
        var tag = ctx.Arg("--front-tag");
        var last = new Dictionary<int, (int Post, int Day)>();
        var losses = new FormationLossWindow(c);
        if (days > 0) c.IsPaused = false;
        using (losses)
        for (var day = 0; day < days; day++)
        {
            c.TickDay();
            if (c.SimulationFault.Length > 0) { Console.WriteLine(c.SimulationFault); return 2; }
            if (drawn || tag is null || c.NationByTag(tag) is not { } nation) continue;
            foreach (var a in c.Armies)
                if (a.NationId == nation.Id && (!last.TryGetValue(a.Id, out var before) || before.Post != a.ProvinceId))
                    last[a.Id] = (a.ProvinceId, c.ElapsedDays);
        }
        Console.WriteLine($"FRONT_WORLD day={c.ElapsedDays} map={c.MapId} fingerprint={CampaignFingerprint.Of(c)}");
        if (drawn) return Check("a drawn line is held where it is pressed", ADrawnLineIsHeldWhereItIsPressed(c, trace: true));
        if (tag is not null)
        {
            if (c.NationByTag(tag) is not { } nation) { Console.WriteLine($"Unknown country {tag}"); return 2; }
            TraceFrontStack(c, nation, last);
        }
        var failures = Check("an army at war holds a line rather than a province", ArmiesHoldLinesRatherThanProvinces(c));
        if (days > 0) failures += Check("a war costs formations and an army replaces them", WarCostsFormations(c, days, losses));
        return failures;
    }

    private static void TraceFrontStack(Campaign c, Nation nation, Dictionary<int, (int Post, int Day)> last)
    {
        var controls = c.ProvinceController;
        var map = c.ProvinceMap;
        var allowed = MilitaryAccess.Controllers(c, nation.Id);
        var field = c.Armies.Where(a => a.NationId == nation.Id && a.TemplateId != MilitiaCore.TemplateId &&
            a.OrderKind != ArmyOrder.Manual && a.ProvinceId > 0).ToArray();
        var stack = field.Where(a => !a.InBattle && (a.Route.Count == 0 || a.OrderProvinceId <= 0 ||
            a.OrderProvinceId == a.ProvinceId)).GroupBy(a => a.ProvinceId)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key).FirstOrDefault();
        if (stack is null) { Console.WriteLine($"FRONT_STACK {nation.Tag} none"); return; }
        var post = stack.Key;
        Console.WriteLine($"FRONT_STACK {nation.Tag} post={post} state={map.ProvinceToState[post]} " +
            $"controller={controls[post]} count={stack.Count()}/{field.Length} " +
            $"neighbours={string.Join(',', map.Neighbors[post].Select(n => $"{n}/{controls[n]}"))}");
        foreach (var w in c.Wars.Where(w => !w.Ended && w.Involves(nation.Id)))
        {
            var front = w.FriendlyFront(nation.Id);
            var reachable = front.Where(p => p == post || map.FindOperationalRoute(post, p, allowed, controls).Length > 0).ToArray();
            Console.WriteLine($"FRONT_WAR id={w.Id} reachable={reachable.Length}/{front.Count} " +
                $"vacant={reachable.Count(p => field.All(a => a.ProvinceId != p))} here={front.Contains(post)}");
        }
        foreach (var fleet in c.Fleets.Where(f => f.NationId == nation.Id && f.Hulls > 0)
                     .OrderByDescending(f => f.Hulls).ThenBy(f => f.Id).Take(6))
        {
            var port = fleet.HomeProvinceId;
            if (port <= 0 || port > map.ProvinceCount) continue;
            Console.WriteLine($"FRONT_FLEET id={fleet.Id} home={port} berth={fleet.BerthProvinceId} " +
                $"mission={fleet.Mission} sailing={fleet.HasOrder} loaded={NavalInvasion.CarriedDivisions(c, fleet):F2}/" +
                $"{NavalInvasion.Capacity(c, fleet):F2} road={map.FindOperationalRoute(post, port, allowed, controls).Length} " +
                $"atPort={c.Armies.Count(a => a.NationId == nation.Id && a.ProvinceId == port)} " +
                $"onWay={c.Armies.Count(a => a.NationId == nation.Id && a.Route.Count > 0 && a.Route[^1] == port)}");
        }
        foreach (var a in stack)
        {
            var target = a.OrderProvinceId;
            var valid = target > 0 && target <= map.ProvinceCount;
            var friendly = valid ? map.FindOperationalRoute(post, target, allowed, controls).Length : 0;
            var offensive = valid ? WarCoalition.OperationalRoute(c, WarCoalition.AssignedWar(c, a),
                nation.Id, post, target, controls).Length : 0;
            var days = last.TryGetValue(a.Id, out var prev) ? c.ElapsedDays - prev.Day : -1;
            Console.WriteLine($"FRONT_ARMY id={a.Id} stood={days} order={a.OrderKind} goal={target} " +
                $"owner={(valid ? controls[target] : 0)} war={a.AssignedWarId} line={a.FrontLineId} " +
                $"issued={a.OrderIssuedDay} ready={a.ReadyDay} direct={a.DirectOrder} plan={a.PlanActive} " +
                $"route={a.Route.Count}/{a.PlannedRoute.Count} legal={friendly}/{offensive} " +
                $"move={a.LastMoveResult}@{a.LastMoveResultDay} power={a.Power:F2} supply={a.SupplyLevel:F2} org={a.Organisation:F2}");
        }
    }

    // A unit being sent somewhere else, a passenger, or the line being measured
    // cannot count as an existing garrison. An engaged defender is still there.
    private static int RetainedDefenders(Campaign c, Nation nation, DrawnFrontLine line, int post) =>
        c.Armies.Count(a => a.NationId == nation.Id && a.ProvinceId == post && a.EmbarkedFleetId < 0 &&
            a.Divisions >= .1f && a.Strength > c.Defines.DivisionBrokenStrength && !line.ArmyIds.Contains(a.Id) &&
            (a.InBattle || a.Route.Count == 0 && a.PlannedRoute.Count == 0));

    private static void TraceDrawnDefence(Campaign c, Nation nation, DrawnFrontLine line, IReadOnlyList<int> ordered)
    {
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        var allowed = MilitaryAccess.Controllers(c, nation.Id);
        var garrison = c.Armies.Where(a => line.ArmyIds.Contains(a.Id)).ToList();
        Console.WriteLine($"DRAWN_LINE {nation.Tag} posts={ordered.Count} armies={garrison.Count} cohesion={line.Cohesion}");
        foreach (var p in ordered)
        {
            var edges = map.Neighbors[p];
            var hostile = edges.Where(n => !map.IsWater(n) && WarCoalition.IsHostileControllerAnyWar(c, nation.Id, controls[n])).ToArray();
            var reach = garrison.Count(a => a.ProvinceId == p || a.ProvinceId > 0 &&
                map.FindOperationalRoute(a.ProvinceId, p, allowed, controls).Length > 0);
            var held = c.Armies.Where(a => a.NationId == nation.Id && a.ProvinceId == p).ToArray();
            var enemy = c.Armies.Where(a => hostile.Contains(a.ProvinceId) && MilitaryAccess.Hostile(c, nation.Id, a.NationId));
            Console.WriteLine($"DRAWN_POST id={p} foreign={edges.Count(n => controls[n] != nation.MapIndex)} " +
                $"water={edges.Count(n => map.IsWater(n))} hostile={hostile.Length} reach={reach} " +
                $"enemyPower={enemy.Sum(a => a.Power):F2} standing={held.Length} standingPower={held.Sum(a => a.Power):F2} " +
                $"retained={RetainedDefenders(c, nation, line, p)} posted={line.Assignment.Count(pair => pair.Value == p)} " +
                $"rivers={string.Join(',', hostile.Select(n => map.RiverCrossingStrength(p, n).ToString("F2")))}");
        }
    }
}

/// <summary>Listen only to losses in the campaign and days being checked, before unrelated probes run.</summary>
internal sealed class FormationLossWindow : IDisposable
{
    private readonly Campaign _world;
    private readonly HashSet<int> _nations = new();

    public int Field { get; private set; }
    public int Encircled { get; private set; }
    public int CutOff { get; private set; }
    public int Total => Field + Encircled + CutOff;
    public int Countries => _nations.Count;

    public FormationLossWindow(Campaign world)
    {
        _world = world;
        Attrition.Witness += Observe;
    }

    private void Observe(Campaign world, Army army, string reason, bool lost)
    {
        if (!ReferenceEquals(world, _world) || !lost) return;
        switch (reason)
        {
            case "destroyed: broken in the field": Field++; break;
            case Attrition.BrokenInAPocket:
            case "destroyed: zero morale in pocket": Encircled++; break;
            case "destroyed: zero morale stranded on enemy ground":
            case "destroyed: cut off with no line of retreat": CutOff++; break;
            default: return;
        }
        _nations.Add(army.NationId);
    }

    public void Dispose() => Attrition.Witness -= Observe;
}
