using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>At peace, free AI/delegated formations abroad or stranded on isolated enclaves return home.
    /// Explicit deployments, drawn-line garrisons and volunteers keep their duties.</summary>
    public bool ArmyHomecomingEnabled { get; set; } = true;
}

public enum ReturnHomeOutcome
{
    Rejected,
    AlreadyHome,
    MarchingHome,
    Repatriated
}

public readonly record struct ReturnHomeAssessment(
    bool CanReturn,
    bool UsesLandMarch,
    int DestinationProvinceId,
    int RestDays,
    string Refusal);

/// <summary>
/// Brings a formation standing abroad or stranded on an isolated enclave/island back to the
/// capital-connected homeland. Uses an ordinary land march whenever a legal corridor exists;
/// repatriates with regrouping transit only when no land route exists and no wartime enemy
/// encircles the formation. Player and AI use the same command.
/// </summary>
public sealed class ReturnArmyHomeCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int ArmyId { get; init; }

    public ReturnHomeOutcome Outcome { get; private set; }
    public int DestinationProvinceId { get; private set; }
    public int RestDays { get; private set; }
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        Outcome = ReturnHomeOutcome.Rejected;
        DestinationProvinceId = 0;
        RestDays = 0;
        Refusal = "";
        if (campaign is null || !MechanicFeatures.Allows(campaign, this)) return;
        var army = campaign.Armies.Find(candidate => candidate.Id == ArmyId);
        if (army is null || army.NationId != IssuerId)
        {
            Refusal = "This formation does not answer to you.";
            return;
        }
        var assessment = ArmyHomecoming.AssessReturn(campaign, army);
        DestinationProvinceId = assessment.DestinationProvinceId;
        RestDays = assessment.RestDays;
        if (!assessment.CanReturn)
        {
            Outcome = assessment.Refusal == ArmyHomecoming.RefusalAlreadyHome
                ? ReturnHomeOutcome.AlreadyHome
                : ReturnHomeOutcome.Rejected;
            Refusal = assessment.Refusal;
            return;
        }
        if (assessment.UsesLandMarch)
        {
            var move = new MoveArmyCommand
            {
                IssuerId = IssuerId,
                ArmyId = ArmyId,
                TargetProvinceId = assessment.DestinationProvinceId
            };
            move.Apply(campaign);
            if (move.Result == ArmyMoveResult.Issued)
            {
                Outcome = ReturnHomeOutcome.MarchingHome;
                return;
            }
            Refusal = "No route home.";
            return;
        }

        // Stranded outside the homeland with no legal corridor and no wartime encirclement:
        // repatriate to the nearest capital-connected homeland province with regrouping rest.
        var map = campaign.ProvinceMap;
        var nation = campaign.NationById(army.NationId);
        if (map is null || nation is null || assessment.DestinationProvinceId <= 0) return;
        BattleMovementOrders.Clear(army);
        MilitaryAccess.Provision(army);
        army.Route.Clear();
        army.PlannedRoute.Clear();
        army.MoveProgress = 0f;
        army.OrderProvinceId = army.OrderStateMapIndex = army.ObjectiveStateMapIndex = -1;
        army.AssignedWarId = army.FrontLineId = -1;
        army.RedeployTarget = -1;
        army.DirectOrder = army.SupportOnly = army.PlanActive = false;
        army.OrderKind = ArmyOrder.Manual;
        army.OrderRouteSteps = army.OrderStepsCompleted = 0;
        foreach (var line in campaign.FrontLines) line.Posts.Remove(army.Id);
        army.BattleId = -1;
        army.ProvinceId = assessment.DestinationProvinceId;
        army.StateMapIndex = map.ProvinceToState[assessment.DestinationProvinceId];
        (army.Latitude, army.Longitude) = map.CenterOf(assessment.DestinationProvinceId);
        army.Entrenchment = army.Planning = 0f;
        army.ReadyDay = Math.Max(army.ReadyDay, campaign.ElapsedDays + Math.Max(1, assessment.RestDays));
        Outcome = ReturnHomeOutcome.Repatriated;
        DiagnosticLogs.Write("orders",
            $"RETURN_HOME army={army.Id} nation={nation.Tag} province={assessment.DestinationProvinceId} rest_until={army.ReadyDay}");
        campaign.MarkStrategicChange();
    }
}

public static class ArmyHomecoming
{
    public const string RefusalAlreadyHome = "Already on land connected to the capital.";
    public const string RefusalInBattle = "Leave battle before returning home.";
    public const string RefusalAtSea = "Formation is already at sea.";
    public const string RefusalVolunteers = "Volunteer divisions return when the war ends.";
    public const string RefusalNoHomeland = "No homeland province under our control.";
    public const string RefusalEncircled = "Encircled by an enemy at war: break out or relieve the pocket.";

    // Per-review scratch, not campaign state: reused, cleared even after a failed search.
    private static readonly List<int> Frontier = new();
    private static readonly HashSet<int> Seen = new();
    private static readonly Dictionary<int, int> Destinations = new();

    /// <summary>Pure preview of whether a formation can march or repatriate back to its capital-connected homeland.</summary>
    public static ReturnHomeAssessment AssessReturn(Campaign c, Army army)
    {
        if (c is null || army is null) return new(false, false, 0, 0, RefusalNoHomeland);
        if (army.InBattle) return new(false, false, 0, 0, RefusalInBattle);
        if (army.EmbarkedFleetId >= 0) return new(false, false, 0, 0, RefusalAtSea);
        if (army.LentById >= 0) return new(false, false, 0, 0, RefusalVolunteers);
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        var nation = c.NationById(army.NationId);
        if (map is null || controls is null || nation is null ||
            army.ProvinceId <= 0 || army.ProvinceId > map.ProvinceCount || army.ProvinceId >= controls.Length)
            return new(false, false, 0, 0, RefusalNoHomeland);

        var homeland = MilitaryAccess.HomelandProvinces(c, nation);
        if (homeland.Count == 0) return new(false, false, 0, 0, RefusalNoHomeland);
        if (homeland.Contains(army.ProvinceId)) return new(false, false, army.ProvinceId, 0, RefusalAlreadyHome);

        var destination = MilitaryAccess.NearestProvince(map, army.ProvinceId, homeland, out var distDeg);
        if (destination <= 0) return new(false, false, 0, 0, RefusalNoHomeland);

        // If a legal land corridor already exists, prefer a real march along it.
        if (!MilitaryAccess.MustReturn(c, army))
        {
            var route = MilitaryAccess.Route(c, nation.Id, army.ProvinceId, destination, controls);
            if (route.Length > 0)
                return new(true, true, destination, 0, "");
        }

        // No legal land route: never permit escaping a real wartime encirclement.
        if (IsBlockedByWartimeEnemy(c, nation, army.ProvinceId))
            return new(false, false, destination, 0, RefusalEncircled);

        var minRest = Math.Max(1, c.Defines.MilitaryRepatriationRestDays);
        var travelRest = (int)MathF.Ceiling(distDeg / 3f);
        var restDays = Math.Clamp(Math.Max(minRest, travelRest), minRest, 14);
        return new(true, false, destination, restDays, "");
    }

    internal static bool IsBlockedByWartimeEnemy(Campaign c, Nation nation, int originProvinceId)
    {
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        var byMap = c.NationsByMapIndex();
        var standingCode = controls[originProvinceId];
        if (standingCode != 0 && standingCode != nation.MapIndex &&
            byMap.TryGetValue(standingCode, out var standingHost) &&
            MilitaryAccess.Hostile(c, nation.Id, standingHost.Id))
            return true;

        var allowed = MilitaryAccess.Controllers(c, nation.Id);
        var queue = new Queue<int>();
        var visited = new HashSet<int> { originProvinceId };
        queue.Enqueue(originProvinceId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in map.Neighbors[cur])
            {
                if (next <= 0 || next >= controls.Length || map.IsWater(next)) continue;
                var code = controls[next];
                if (code != 0 && code != nation.MapIndex &&
                    byMap.TryGetValue(code, out var host) &&
                    MilitaryAccess.Hostile(c, nation.Id, host.Id))
                    return true;
                if (allowed.Contains(code) && visited.Add(next))
                    queue.Enqueue(next);
            }
        }
        return false;
    }

    internal static bool NeedsReturns(Campaign c, Nation nation, List<Army> free)
    {
        if (!c.Defines.ArmyHomecomingEnabled || free.Count == 0) return false;
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        for (var i = 0; i < free.Count; i++)
        {
            var army = free[i];
            if (army.LentById < 0 && army.ReadyDay <= c.ElapsedDays &&
                army.ProvinceId > 0 && army.ProvinceId <= map.ProvinceCount && army.ProvinceId < controls.Length &&
                (controls[army.ProvinceId] != nation.MapIndex || StarvingAndCutOff(army)))
                return true;
        }
        return false;
    }

    // Do not pull supplied peacetime garrisons off overseas territories (e.g., Kaliningrad or islands);
    // only automatically evacuate an own-territory enclave once supply has actually failed.
    private static bool StarvingAndCutOff(Army army) =>
        army.CutOff && army.DaysCutOff >= 10 && army.SupplyLevel < 0.5f;

    internal static IEnumerable<int> OrderReturnsStages(Campaign c, Nation nation, List<Army> free, int budget)
    {
        if (!c.Defines.ArmyHomecomingEnabled || budget <= 0) yield break;
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        HashSet<ushort> allowed = null;
        HashSet<int> homeland = null;
        Destinations.Clear();
        var moves = 0;
        for (var index = 0; index < free.Count && moves < budget; index++)
        {
            var army = free[index];
            if (army.LentById >= 0 || army.ReadyDay > c.ElapsedDays ||
                army.ProvinceId <= 0 || army.ProvinceId > map.ProvinceCount || army.ProvinceId >= controls.Length)
                continue;
            var onForeign = controls[army.ProvinceId] != nation.MapIndex;
            if (!onForeign && !StarvingAndCutOff(army)) continue;

            if (onForeign)
            {
                allowed ??= MilitaryAccess.Controllers(c, nation.Id);
                if (!allowed.Contains(controls[army.ProvinceId])) continue; // MilitaryAccess.Tick handles trespassing
                if (!Destinations.TryGetValue(army.ProvinceId, out var destination))
                {
                    Destinations[army.ProvinceId] = destination = FindHome(c, nation, army.ProvinceId, allowed);
                    if (destination <= 0) { yield return 0; }
                }
                if (destination > 0)
                {
                    var order = new MoveArmyCommand { IssuerId = nation.Id, ArmyId = army.Id, TargetProvinceId = destination };
                    order.Apply(c);
                    if (order.Result != ArmyMoveResult.Issued) { yield return 0; continue; }
                    army.DirectOrder = false;
                    free.RemoveAt(index--);
                    moves++;
                    yield return 1;
                    continue;
                }
                // A supplied guest with permission to stay can await a land
                // corridor. As on an island at home, compulsory evacuation by
                // the weekly staff is only for a sustained supply failure.
                // An explicit return and revoked access have their own rules.
                if (!StarvingAndCutOff(army)) continue;
            }

            // Cut off on an isolated enclave/island or foreign ground without a land corridor at peace:
            // use the same ReturnArmyHomeCommand available to players.
            homeland ??= MilitaryAccess.HomelandProvinces(c, nation);
            if (homeland.Count == 0 || homeland.Contains(army.ProvinceId)) continue;
            var homeOrder = new ReturnArmyHomeCommand { IssuerId = nation.Id, ArmyId = army.Id };
            homeOrder.Apply(c);
            if (homeOrder.Outcome is not (ReturnHomeOutcome.MarchingHome or ReturnHomeOutcome.Repatriated))
            {
                yield return 0;
                continue;
            }
            army.DirectOrder = false;
            free.RemoveAt(index--);
            moves++;
            yield return 1;
        }
    }

    private static int FindHome(Campaign c, Nation nation, int origin, HashSet<ushort> allowed)
    {
        Frontier.Clear(); Seen.Clear();
        Frontier.Add(origin); Seen.Add(origin);
        for (var read = 0; read < Frontier.Count; read++)
        {
            var current = Frontier[read];
            if (c.ProvinceController[current] == nation.MapIndex &&
                c.ProvinceMap.ProvinceToNation[current] == nation.MapIndex) return current;
            foreach (var next in c.ProvinceMap.Neighbors[current])
            {
                if (next <= 0 || next >= c.ProvinceController.Length || c.ProvinceMap.IsWater(next) ||
                    !allowed.Contains(c.ProvinceController[next]) || !Seen.Add(next)) continue;
                Frontier.Add(next);
            }
        }
        return 0;
    }
}
