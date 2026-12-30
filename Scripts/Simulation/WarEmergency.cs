using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Whether a country in an existential war gets the emergency staff pass.</summary>
    public bool WarEmergencyEnabled { get; set; } = true;

    /// <summary>How much of a country's own ground must be occupied before the war is existential.</summary>
    public float WarEmergencyCriticalShare { get; set; } = 0.05f;

    /// <summary>Divisions the emergency staff may re-post into empty posts in one day.</summary>
    public int WarEmergencyReinforcementsPerDay { get; set; } = 2;

    /// <summary>Emergency formations a country may queue in one day when its line is short.</summary>
    public int WarEmergencyRaisesPerDay { get; set; } = 1;

    /// <summary>Whether a reserve with no other duty takes an empty enemy province beside a mended line.</summary>
    public bool WarEmergencyRushesGaps { get; set; } = true;

    /// <summary>Whether a threatened region's own militia is put on an open post.</summary>
    public bool WarEmergencyRaisesMilitia { get; set; } = true;
}

/// <summary>
/// The last line between a country and a map that has stopped moving.
///
/// The ordinary front planner is deliberately conservative: it distributes a finite army,
/// leaves marches alone for a few days and does not invent troops. That is right for a
/// border quarrel and wrong for a war for existence, where an unheld province next to an
/// enemy is not a scheduling preference. This pass is the exception, and it stays inside
/// the same commands: it re-posts existing formations, takes an undefended enemy province
/// with a formation already in the theatre, and queues an emergency formation through
/// <see cref="RaiseArmyCommand"/> with the same manpower, training and debt rules.
///
/// It runs only for countries the computer commands (or whose field command was delegated)
/// when a held line is threatened. It writes no save state and creates nothing by
/// itself; every effect is a normal command, so replay and network authority see it.
/// </summary>
public static class WarEmergency
{
    public static int Reinforced { get; private set; }
    public static int Rushed { get; private set; }
    public static int Raised { get; private set; }

    /// <summary>Wars this pass has entered. An ended war is not one of them.</summary>
    public static int WarsWalked { get; private set; }

    /// <summary>The last war this pass entered, or -1 before the first.</summary>
    public static int LastWarId { get; private set; } = -1;

    private static readonly List<int> Posts = new();
    private static readonly List<Army> Candidates = new();
    private static readonly HashSet<long> Seen = new();
    private static readonly HashSet<int> MilitiaToday = new();
    private static readonly HashSet<int> RaisedToday = new();
    private static readonly HashSet<int> Held = new();
    private static readonly HashSet<int> RepostedToday = new();
    private static readonly Dictionary<int, int> ReinforcedToday = new();
    private static readonly List<StrategicWar> Visiting = new();

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same daily emergency pass, yielded between wars.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (campaign?.ProvinceMap is null || campaign.ProvinceController is null ||
            !campaign.Defines.WarEmergencyEnabled || !campaign.StepOpensNewDay) yield break;
        Seen.Clear();
        MilitiaToday.Clear();
        RaisedToday.Clear();
        RepostedToday.Clear();
        ReinforcedToday.Clear();
        var ticked = 0;
        // The archive keeps every war ever fought. A hole in a line belongs to a war that
        // is still going, so a day that opens neither a war nor a peace visits that list
        // and does not walk the record. The copy is the wars this pass will reach: posting
        // a reserve must not drop one the pass has not come to.
        Visiting.Clear();
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war is null || war.Ended) continue;
            Visiting.Add(war);
        }
        for (var index = 0; index < Visiting.Count; index++)
        {
            var war = Visiting[index];
            if (war is null || war.Ended) continue;
            WarsWalked++;
            LastWarId = war.Id;
            if (++ticked % 4 == 0 || Campaign.StageOverdue()) yield return 0;
            // A limited border war does not need a general mobilisation, but the emergency
            // triggers below are still about holes and occupied ground; a limited war with
            // its line held never reaches the branch that acts.
            for (var side = 0; side < 2; side++)
            foreach (var nationId in war.Side(side == 0))
            {
                var key = ((long)war.Id << 32) | (uint)nationId;
                if (!Seen.Add(key)) continue;
                var nation = campaign.NationById(nationId);
                if (nation is null || nation.Population <= 0 || nation.Landless) continue;
                if (nation.IsHuman && !Delegation.Holds(nation, Delegation.Command)) continue;
                Review(campaign, nation, war);
            }
        }
        Visiting.Clear();
    }

    private static void Review(Campaign campaign, Nation nation, StrategicWar war)
    {
        Posts.Clear();
        foreach (var province in Warfare.PostingFront(campaign, war, nation.Id))
            if (province > 0 && province < campaign.ProvinceController.Length &&
                campaign.ProvinceController[province] == (ushort)nation.MapIndex)
                Posts.Add(province);
        if (Posts.Count == 0) return;
        Held.Clear();
        foreach (var army in campaign.Armies)
        {
            if (army.NationId != nation.Id || army.Divisions < .1f || army.EmbarkedFleetId >= 0) continue;
            if (army.ProvinceId > 0) Held.Add(army.ProvinceId);
            if (army.OrderProvinceId > 0 && army.IsMoving && army.Route[^1] == army.OrderProvinceId)
                Held.Add(army.OrderProvinceId);
        }
        var occupied = war.IsAttacking(nation.Id) ? war.AttackerOccupiedValue : war.DefenderOccupiedValue;
        var unheld = 0;
        for (var pi = 0; pi < Posts.Count; pi++)
            if (!Held.Contains(Posts[pi])) unheld++;
        var capitalLost = nation.CapitalProvinceId > 0 &&
            nation.CapitalProvinceId < campaign.ProvinceController.Length &&
            campaign.ProvinceController[nation.CapitalProvinceId] != (ushort)nation.MapIndex;
        // An open post is an emergency for the side defending against the war, not for the
        // one that started it: an attacker's long front always has empty posts, and reading
        // them as a war for existence had Russia raising a division a day on credit and
        // walking into every empty province from the first week. Lost ground and a lost
        // capital are an emergency for anybody.
        var threatened = capitalLost || occupied >= campaign.Defines.WarEmergencyCriticalShare ||
                         unheld > 0 && war.IsDefending(nation.Id);
        if (!threatened) return;

        if (unheld > 0)
            Reinforce(campaign, nation, war, Math.Max(0, campaign.Defines.WarEmergencyReinforcementsPerDay -
                ReinforcedToday.GetValueOrDefault(nation.Id)));
        unheld = 0;
        for (var pi = 0; pi < Posts.Count; pi++)
            if (!Held.Contains(Posts[pi])) unheld++;
        // A hole can be closed by taking the empty ground on the other side of it. This is
        // deliberately after the line is mended: an army that leaves a hole to chase a farm
        // has not helped. Only formations with no other front duty are used.
        if (unheld == 0 && campaign.Defines.WarEmergencyRushesGaps)
            Rushed += RushGap(campaign, nation, war);
        if (unheld > 0 || Posts.Count > CountField(campaign, nation))
            Raised += RaiseEmergency(campaign, nation);
        // A country whose regular reserve and recruiting queue are both empty can still
        // put the people who live on the threatened ground under arms. This is the same
        // local militia the daily pass raises; it costs no manpower and is not a field
        // division, but it is a formation already standing where the hole is.
        if (unheld > 0 && campaign.Defines.WarEmergencyRaisesMilitia)
            Raised += EmergencyMilitia(campaign, nation, war);
    }

    [ThreadStatic] private static List<int> _unheldPostsScratch;
    [ThreadStatic] private static List<Army> _rushArmiesScratch;

    private static int Reinforce(Campaign campaign, Nation nation, StrategicWar war, int budget)
    {
        var used = 0;
        var posts = _unheldPostsScratch ??= new List<int>();
        posts.Clear();
        for (var pi = 0; pi < Posts.Count; pi++)
        {
            var province = Posts[pi];
            if (!Held.Contains(province)) posts.Add(province);
        }
        posts.Sort();
        var allArmies = campaign.Armies;
        for (var pi = 0; pi < posts.Count; pi++)
        {
            var post = posts[pi];
            if (used >= budget) break;
            Army target = null;
            var bestMilitia = int.MaxValue;
            var bestPriority = int.MaxValue;
            var bestDistance = float.MaxValue;
            for (var ai = 0; ai < allArmies.Count; ai++)
            {
                var army = allArmies[ai];
                if (army.NationId != nation.Id || army.InBattle || army.IsMoving || army.SupportOnly ||
                    army.EmbarkedFleetId >= 0 || army.ProvinceId <= 0 || army.DirectOrder ||
                    RepostedToday.Contains(army.Id) || army.FrontLineId >= 0 ||
                    army.OrderKind is not (ArmyOrder.Manual or ArmyOrder.ReserveFront) ||
                    (army.TemplateId == MilitiaCore.TemplateId &&
                     (army.AssignedWarId >= 0 || army.FrontLineId >= 0 || army.OrderKind != ArmyOrder.Manual)) ||
                    army.Organisation < 0.15f || army.SupplyLevel < 0.15f) continue;
                // A division already attacking another war is not a reserve; a formation
                // standing in reserve or belonging to no war is exactly what is needed.
                if (army.AssignedWarId >= 0 && army.AssignedWarId != war.Id) continue;

                var militiaRank = army.TemplateId == MilitiaCore.TemplateId ? 1 : 0;
                if (militiaRank > bestMilitia) continue;
                var priority = army.AssignedWarId == war.Id && army.OrderKind == ArmyOrder.ReserveFront ? 0 :
                    army.AssignedWarId < 0 ? 1 : 2;
                if (militiaRank == bestMilitia && priority > bestPriority) continue;
                var distance = Distance(campaign, army.ProvinceId, post);
                if (militiaRank == bestMilitia && priority == bestPriority)
                {
                    if (distance > bestDistance) continue;
                    if (distance == bestDistance && target is not null && army.Id >= target.Id) continue;
                }
                target = army;
                bestMilitia = militiaRank;
                bestPriority = priority;
                bestDistance = distance;
            }
            if (target is null) break;
            new SetArmyOrderCommand
            {
                IssuerId = nation.Id, ArmyId = target.Id, WarId = war.Id,
                Order = ArmyOrder.DefendFront, PreferredProvinceId = post
            }.Apply(campaign);
            if (target.AssignedWarId != war.Id) continue;
            RepostedToday.Add(target.Id);
            if (target.ProvinceId != target.OrderProvinceId &&
                (!target.IsMoving || target.Route[^1] != target.OrderProvinceId)) continue;
            Held.Add(target.OrderProvinceId);
            used++;
            Reinforced++;
        }
        ReinforcedToday[nation.Id] = ReinforcedToday.GetValueOrDefault(nation.Id) + used;
        return used;
    }

    /// <summary>Take one undefended enemy province beside this front with a reserve already there.</summary>
    private static int RushGap(Campaign campaign, Nation nation, StrategicWar war)
    {
        var candidates = _rushArmiesScratch ??= new List<Army>();
        candidates.Clear();
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            if (army.NationId != nation.Id || army.TemplateId == MilitiaCore.TemplateId ||
                RepostedToday.Contains(army.Id)) continue;
            candidates.Add(army);
        }
        if (candidates.Count == 0) return 0;
        if (candidates.Count > 1)
            candidates.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        for (var i = 0; i < candidates.Count; i++)
        {
            var army = candidates[i];
            var next = Warfare.ReserveOpening(campaign, war, army);
            if (next <= 0) continue;
            var command = new MoveArmyCommand
            {
                IssuerId = nation.Id, ArmyId = army.Id, TargetProvinceId = next
            };
            command.Apply(campaign);
            if (command.Result is ArmyMoveResult.AttackIssued or ArmyMoveResult.Issued or
                ArmyMoveResult.QueuedAfterBattle) return 1;
        }
        return 0;
    }

    /// <summary>
    /// The last resort: a country that cannot raise one more division puts the people of a
    /// threatened region under arms on that region's own part of the line.
    /// </summary>
    private static int EmergencyMilitia(Campaign campaign, Nation nation, StrategicWar war)
    {
        if (!campaign.FeatureEnabled("militia") || !MilitiaToday.Add(nation.Id)) return 0;
        if (nation.ManpowerReserve >= MilitaryBootstrap.DivisionSize) return 0;
        var weights = MilitiaCore.Weights;
        var topology = campaign.ProvinceMap;
        var standing = 0;
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            if (army.NationId == nation.Id && army.TemplateId == MilitiaCore.TemplateId) standing++;
        }
        foreach (var post in Posts)
        {
            if (post <= 0 || Held.Contains(post)) continue;
            var region = topology.ProvinceToState[post];
            var (local, here) = RegionalGuard(campaign, nation.Id, region);
            if (local is null)
            {
                // Match the daily muster. Limits stop new formations, never the
                // use of a guard already serving here, even in an older save.
                if (standing >= weights.PerCountry || here >= weights.PerRegion) continue;
                var state = campaign.StatesOf(nation).FirstOrDefault(candidate => candidate.MapIndex == region);
                if (state is null || state.Population < Math.Max(1f, weights.PopulationPerFormation) ||
                    RecruitmentSystem.DeploymentProvince(campaign, nation.Id, state.MapIndex) <= 0 ||
                    !MilitiaCore.Found(campaign, nation, state)) continue;
                local = campaign.Armies.LastOrDefault(army => army.NationId == nation.Id &&
                    army.TemplateId == MilitiaCore.TemplateId && army.ProvinceId > 0);
                if (local is null) return 0;
            }
            new SetArmyOrderCommand
            {
                IssuerId = nation.Id, ArmyId = local.Id, WarId = war.Id,
                Order = ArmyOrder.DefendFront, PreferredProvinceId = post
            }.Apply(campaign);
            return 1;
        }
        return 0;
    }

    private static (Army Idle, int Count) RegionalGuard(Campaign campaign, int nationId, int region)
    {
        Army idle = null;
        int count = 0;
        foreach (var army in campaign.Armies)
        {
            if (!LocalMilitia(army, nationId, region)) continue;
            count++;
            if (!AvailableGuard(army)) continue;
            if (idle is null || army.Id < idle.Id) idle = army;
        }
        return (idle, count);
    }

    private static bool LocalMilitia(Army army, int nationId, int region) =>
        army.NationId == nationId && army.StateMapIndex == region && army.TemplateId == MilitiaCore.TemplateId;

    private static bool AvailableGuard(Army army) =>
        army.ProvinceId > 0 && army.AssignedWarId < 0 && army.FrontLineId < 0 &&
        !army.DirectOrder && !army.InBattle && army.OrderKind == ArmyOrder.Manual;

    private static int RaiseEmergency(Campaign campaign, Nation nation)
    {
        if (RaisedToday.Contains(nation.Id) || !Delegation.ComputerRuns(nation, Delegation.Army)) return 0;
        var staffTemplate = HistoricalInfantry.Current(campaign);
        if (nation.ManpowerReserve < staffTemplate.RecruitmentPersonnel) return 0;
        var home = EmergencyHome(campaign, nation);
        if (home < 0) return 0;
        var budget = Math.Max(0, campaign.Defines.WarEmergencyRaisesPerDay);
        var raised = 0;
        for (var index = 0; index < budget; index++)
        {
            if (nation.ManpowerReserve < staffTemplate.RecruitmentPersonnel) break;
            // An emergency raises the men a country can spare, not the ones that refill its line.
            if (!WarWeariness.MayRaise(campaign, nation)) break;
            var command = new RaiseArmyCommand
            {
                IssuerId = nation.Id, StateMapIndex = home, TemplateId = staffTemplate.Id, Divisions = 1f,
                // Delegated field command does not authorise borrowing for a player.
                AllowDeficit = !nation.IsHuman
            };
            var queued = campaign.Recruitment.Count;
            command.Apply(campaign);
            if (campaign.Recruitment.Count == queued) break;
            raised++;
        }
        if (raised > 0) RaisedToday.Add(nation.Id);
        return raised;
    }

    private static int EmergencyHome(Campaign campaign, Nation nation)
    {
        var best = -1;
        var people = 0L;
        foreach (var state in campaign.States)
        {
            if (state.NationMapIndex != nation.MapIndex || state.Population <= people) continue;
            if (RecruitmentSystem.DeploymentProvince(campaign, nation.Id, state.MapIndex) <= 0) continue;
            people = state.Population;
            best = state.MapIndex;
        }
        return best;
    }

    private static int CountField(Campaign campaign, Nation nation) =>
        campaign.Armies.Count(army => army.NationId == nation.Id && army.TemplateId != MilitiaCore.TemplateId &&
            army.ProvinceId > 0 && !army.InBattle);

    private static float Distance(Campaign campaign, int from, int to)
    {
        var a = campaign.ProvinceMap.CenterOf(from);
        var b = campaign.ProvinceMap.CenterOf(to);
        return NavalOperations.Distance(a.Latitude, a.Longitude, b.Latitude, b.Longitude);
    }
}
