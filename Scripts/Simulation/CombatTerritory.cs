using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// Captures, liberation and occupation accounting. Battle resolution calls these
// only after deciding the outcome; this file does not select targets or orders.
public static partial class Warfare
{
    /// <summary>
    /// Who a province taken in battle is handed to: the winner, unless it is winning back
    /// somebody else's ground.
    ///
    /// A province retaken from the enemy used to become the property of whoever's division
    /// walked in. Brazil fighting beside Austria against an army that had overrun it ended
    /// the war holding Lower Austria, and a status-quo peace - each side keeps what it holds -
    /// then made that permanent: Brazil owned Vienna, Italy owned Bohemia, South Korea owned
    /// Mongolia, every one of them land its own ally had been fighting to keep. Ground that
    /// belongs to a country the winner is not at war with goes back to that country the day
    /// it is freed; the winner's own troops still stand on it, as guests.
    /// </summary>
    internal static ushort Liberator(Campaign campaign, int provinceId, Nation winner)
    {
        var owner = campaign.ProvinceMap.ProvinceToNation[provinceId];
        if (owner == 0 || owner == winner.MapIndex) return (ushort)winner.MapIndex;
        var owning = NavalOperations.NationAt(campaign, owner);
        if (owning is null || owning.Population <= 0 || CampaignDiplomacy.AtWar(campaign, winner.Id, owning.Id))
            return (ushort)winner.MapIndex;
        return owner;
    }

    private static readonly float ContinuousFrontWeight = EraNormsState.EvaluateAtYear(1914).FrontSpreadWeight;

    private static bool UsesContinuousFront(Campaign campaign)
    {
        var year = campaign.Date.Year;
        var norms = campaign.EraNorms.Active
            ? campaign.EraNorms.EvaluateCurrent(year, campaign.ElapsedDays)
            : EraNormsState.EvaluateAtYear(year);
        return norms.FrontSpreadWeight >= ContinuousFrontWeight;
    }

    // Keep an allied front continuous as it advances from its own or occupied ground.
    // Legal liberation of the destination always takes priority. Access alone is not
    // participation in this war, and a landing has no neighbouring source province.
    private static ushort FrontController(Campaign campaign, StrategicWar war, int source, int target, Nation winner)
    {
        var map = campaign.ProvinceMap;
        var liberated = Liberator(campaign, target, winner);
        if (liberated != winner.MapIndex || map.ProvinceToNation[target] == winner.MapIndex ||
            source == target || source <= 0 || source > map.ProvinceCount || map.IsWater(source))
            return liberated;

        bool IsPartner(ushort index) =>
            index != 0 && index != winner.MapIndex &&
            campaign.NationsByMapIndex().TryGetValue(index, out var partner) &&
            WarCoalition.SameSide(war, winner.Id, partner.Id) &&
            !MilitaryAccess.Hostile(campaign, winner.Id, partner.Id);

        var controller = campaign.ProvinceController[source];
        if (IsPartner(controller)) return controller;
        var owner = map.ProvinceToNation[source];
        return owner != controller && IsPartner(owner) ? owner : liberated;
    }

    private static bool Capture(Campaign campaign, StrategicWar war, int provinceId, int winnerId,
        IReadOnlyCollection<Army> advancing, IReadOnlyCollection<Army> retreating, string how, out ushort frontController)
    {
        frontController = 0;
        // Taking a province moves whoever took it, so the province index no longer
        // describes where everyone is standing.
        MarkIndexStale(campaign);
        // A battle keeps its original representative for its history, but that country
        // may have withdrawn all its units. An ally that actually occupies the ground
        // takes it (or liberates its owner); a support-only representative cannot annex it.
        var continuous = UsesContinuousFront(campaign);
        Army firstOccupier = null, representative = null;
        foreach (var army in advancing)
        {
            if (army.SupportOnly) continue;
            // Stable across coalition join order. Older eras retain first-arrival order.
            if (firstOccupier is null || continuous && army.Id < firstOccupier.Id) firstOccupier = army;
            if (army.NationId == winnerId && (representative is null || army.Id < representative.Id))
                representative = army;
        }
        var occupier = representative ?? firstOccupier;
        if (occupier is not null) winnerId = occupier.NationId;
        var winner = campaign.NationById(winnerId);
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (winner is null || topology is null || controllers is null ||
            provinceId <= 0 || provinceId > topology.ProvinceCount || provinceId >= controllers.Length) return false;
        var occupying = occupier is not null;
        if (occupying)
        {
            Tally(war.Id, "capture: " + how);
            war.OriginalController.TryAdd(provinceId, controllers[provinceId]);
            var controller = continuous
                ? FrontController(campaign, war, occupier.ProvinceId, provinceId, winner)
                : Liberator(campaign, provinceId, winner);
            if (!campaign.SetProvinceController(provinceId, controller)) return false;
            if (continuous) frontController = controller;
            war.FrontDirty = true;
        }
        war.UnopposedProgress.Remove(provinceId);
        var center = topology.CenterOf(provinceId);
        foreach (var army in advancing)
        {
            if (army.SupportOnly)
            {
                // It was ordered to help win the fight, not to take the ground. It keeps
                // its position, and with it whatever it had dug - which is the entire
                // reason a player gives this order instead of an ordinary attack.
                army.SupportOnly = false;
                army.OrderProvinceId = -1;
                army.OrderStateMapIndex = -1;
                army.DirectOrder = false;
                army.PlanActive = false;
                army.OrderKind = ArmyOrder.Manual;
                army.AssignedWarId = -1;
                army.Route.Clear();
                army.MoveProgress = 0f;
                army.PlannedRoute.Clear();
                continue;
            }
            army.ProvinceId = provinceId;
            army.StateMapIndex = topology.ProvinceToState[provinceId];
            army.Latitude = center.Latitude;
            army.Longitude = center.Longitude;
            army.Route.Clear();
            army.MoveProgress = 0f;
            if (army.PlannedRoute.Count > 0 && army.PlannedRoute[0] == provinceId)
            {
                army.PlannedRoute.RemoveAt(0);
                army.OrderStepsCompleted++;
            }
            else if (army.PlannedRoute.Count > 0)
            {
                // A battle can be resolved by another formation first. Drop the stale
                // corridor; it will be rebuilt from this new position on the next advance.
                army.PlannedRoute.Clear();
            }
            army.Entrenchment = 0f;
            army.ReadyDay = campaign.ElapsedDays + campaign.Defines.RestAfterCaptureDays;
            if (army.OrderProvinceId == provinceId)
            {
                var objectiveLine = BattlePlanning.LineFor(campaign, army);
                if (!army.DirectOrder && objectiveLine is { Kind: FrontLineKind.Offensive } && objectiveLine.Objectives.Count > 0)
                {
                    // Capturing an objective must not undo a pause requested during combat.
                    army.PlanActive &= OffensivePlanning.HasNextPhase(objectiveLine);
                    army.PlannedRoute.Clear();
                    continue;
                }
                // A direct RMB attack ends in the selected province instead of
                // silently turning into a perpetual autonomous offensive.
                army.OrderKind = ArmyOrder.Manual;
                army.DirectOrder = false;
                army.AssignedWarId = -1;
                army.OrderProvinceId = -1;
                army.OrderStateMapIndex = -1;
                army.ObjectiveStateMapIndex = -1;
                army.PlanActive = false;
                army.PlannedRoute.Clear();
            }
        }
        foreach (var army in retreating)
        {
            var retreat = WarCoalition.SpreadRetreatProvince(campaign, war, army, provinceId, beaten: true,
                slipAway: true, out var slipped);

            // Nowhere to go. It was left standing in the province it had just lost, inside
            // ground the enemy now holds, and the code said as much in a diagnostic marked
            // as a known defect. What has happened to a formation beaten out of its last
            // position with no friendly ground behind it is that it surrendered, and that is
            // now what happens to it - through the same path attrition uses, so it is
            // counted and reported rather than quietly left in place.
            if (retreat <= 0)
            {
                // Unless it is a rising's formation among its own people with no way past the
                // enemy either. That one has somewhere to go that is not on the map: home
                // (Partisans.TryGoToGround).
                if (Partisans.TryGoToGround(campaign, war, army, provinceId)) continue;
                DiagnosticLogs.Write("simulation", $"SURRENDER army={army.Id} nation={army.NationId} province={provinceId} war={war.Id} reason=no_line_of_retreat");
                WarLosses.Surrender(campaign, army);
                Attrition.Destroy(campaign, army, "destroyed: cut off with no line of retreat");
                continue;
            }
            DiagnosticLogs.Write("simulation", $"RETREAT army={army.Id} nation={army.NationId} from={provinceId} to={retreat} ready_day={campaign.ElapsedDays + campaign.Defines.RestAfterRetreatDays}");
            if (slipped) Partisans.SlippedAway(campaign, army, provinceId, retreat);
            FallBack(campaign, war, army, retreat);
        }
        return occupying;
    }

    private static void FallBack(Campaign campaign, StrategicWar war, Army army, int retreat)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        var fallback = topology.CenterOf(retreat);
        army.ProvinceId = retreat;
        army.StateMapIndex = topology.ProvinceToState[retreat];
        army.Latitude = fallback.Latitude;
        army.Longitude = fallback.Longitude;
        // A formation can be caught defending while it has a direct attack
        // in progress. The old attack belongs to the position it just lost.
        // A separate post-battle order must resume from the retreat tile.
        var oldTarget = army.PlannedRoute.Count > 0 ? army.PlannedRoute[^1] : army.OrderProvinceId;
        var oldAttack = army.DirectOrder && (army.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead ||
            army.OrderKind == ArmyOrder.Manual && oldTarget > 0 && oldTarget < controllers.Length &&
            WarCoalition.HostileController(campaign, war, army.NationId, controllers[oldTarget]));
        army.Route.Clear();
        army.PlannedRoute.Clear();
        army.MoveProgress = 0f;
        army.Entrenchment = 0f;
        army.ReadyDay = Math.Max(army.ReadyDay, campaign.ElapsedDays + campaign.Defines.RestAfterRetreatDays);
        var friendly = WarCoalition.FriendlyController(campaign, war, army.NationId, controllers[retreat]);
        if (!friendly) army.CutOff = true;
        if (!friendly || oldAttack)
        {
            army.BreakingOut = false;
            army.DirectOrder = false;
            army.PlanActive = false;
            army.SupportOnly = false;
            army.OrderRouteSteps = 0;
            army.OrderStepsCompleted = 0;
            army.OrderKind = ArmyOrder.Manual;
            army.OrderProvinceId = -1;
            army.OrderStateMapIndex = -1;
            army.ObjectiveStateMapIndex = -1;
        }
    }

    // A formation can lose its own province during an assault elsewhere.
    // Once spent, it takes the same way out as a defeated garrison. Letting
    // it start another battle every hour wore down fresh units with zero fire.
    private static bool RecoverFromHostileGround(Campaign campaign, StrategicWar war, Army army)
    {
        if (army.Organisation > MathF.Max(0f, campaign.Defines.BattleBreakOrganisation)) return false;
        int from = army.ProvinceId;
        int retreat = WarCoalition.SpreadRetreatProvince(campaign, war, army, from,
            beaten: true, slipAway: true, out bool slipped);
        if (retreat > 0)
        {
            if (slipped) Partisans.SlippedAway(campaign, army, from, retreat);
            FallBack(campaign, war, army, retreat);
            return true;
        }
        if (army.Organisation > float.Epsilon) return false;
        if (Partisans.TryGoToGround(campaign, war, army, from)) return true;
        WarLosses.Surrender(campaign, army);
        Attrition.Destroy(campaign, army, "destroyed: zero morale stranded on enemy ground");
        return true;
    }

    private static void SecureOccupation(Campaign campaign)
    {
        var controllers = campaign.ProvinceController;
        var occupation = campaign.ProvinceOccupation;
        if (controllers is null || occupation is null) return;
        // The garrison is whoever is standing in the province. Asking that with a Where
        // over the whole army list, once per occupied province per day, was a thousand
        // occupied provinces times fourteen hundred divisions - and it made securing
        // occupations the single slowest thing the simulation did.
        EnsureIndexed(campaign);
        var live = LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended) continue;
            foreach (var pair in war.OriginalController)
            {
                var province = pair.Key;
                if (controllers[province] == pair.Value) { occupation[province] = 0f; continue; }
                var garrison = 0f;
                foreach (var army in InProvince(province))
                    if (!army.InBattle) garrison += army.Power;
                // A rate, so it takes the step's share of a day. Without this a province was
                // occupied twenty-four times faster at an hourly step than at a daily one.
                occupation[province] = M.Clamp01(occupation[province] +
                    campaign.Defines.OccupationDailyProgress * campaign.TickScale *
                    M.Clamp(garrison / 3f, 0.25f, 1f));
            }
        }
    }

    private static void UpdateWarMetrics(Campaign campaign, StrategicWar war)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        var attacker = campaign.NationById(war.AttackerId);
        var defender = campaign.NationById(war.DefenderId);
        if (topology is null || controllers is null || attacker is null || defender is null) return;
        var homeProvinces = UseArmyIndex(campaign).HomeProvinces;
        // Ground taken by anybody on a side counts for that side. Scoring the two leaders
        // alone meant an ally could occupy half a country and the war score would not move,
        // which is a coalition war that does not know it is one.
        var attackerHome = 0;
        var defenderHome = 0;
        var attackerOccupied = 0;
        var defenderOccupied = 0;
        foreach (var attackingId in war.Side(true))
        {
            if (campaign.NationById(attackingId) is not { } member) continue;
            var map = (ushort)member.MapIndex;
            attackerHome += homeProvinces.GetValueOrDefault(map);
            foreach (var defendingId in war.Side(false))
                if (campaign.NationById(defendingId) is { } foe)
                    attackerOccupied += Occupied(campaign, map, (ushort)foe.MapIndex);
        }
        foreach (var defendingId in war.Side(false))
        {
            if (campaign.NationById(defendingId) is not { } member) continue;
            var map = (ushort)member.MapIndex;
            defenderHome += homeProvinces.GetValueOrDefault(map);
            foreach (var attackingId in war.Side(true))
                if (campaign.NationById(attackingId) is { } foe)
                    defenderOccupied += Occupied(campaign, map, (ushort)foe.MapIndex);
        }
        var attackerOccupiedShare = attackerHome == 0 ? 0f : (float)attackerOccupied / attackerHome;
        var defenderOccupiedShare = defenderHome == 0 ? 0f : (float)defenderOccupied / defenderHome;
        var attackerLossBurden = war.AttackerLosses / MathF.Max(50_000f, attacker.Population * 0.035f);
        var defenderLossBurden = war.DefenderLosses / MathF.Max(50_000f, defender.Population * 0.035f);
        war.AttackerWarSupport = M.Clamp01(attacker.WarSupport - attackerLossBurden * 0.52f - attackerOccupiedShare * 0.58f);
        war.DefenderWarSupport = M.Clamp01(defender.WarSupport - defenderLossBurden * 0.52f - defenderOccupiedShare * 0.58f);

        // The score itself: occupation by worth, the capitals, the armies, the battles, the
        // war goal, the momentum and the home front, and collapse (WarScoring).
        WarScoring.Update(campaign, war);
    }

}
