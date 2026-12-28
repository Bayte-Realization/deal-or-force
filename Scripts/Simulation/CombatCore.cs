using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How far one side's day of fighting may run above or below what its numbers say, as a
    /// share: the fortunes of war. 0.18 lets a lucky day hit about a fifth harder and a bad one
    /// a fifth softer, rarely both at once; zero makes every battle a sum, as it was.
    /// </summary>
    public float CombatFortune { get; set; } = 0.18f;

    /// <summary>
    /// The fortune of a whole battle for one side, 1 ± this, triangular, rolled once when it
    /// begins: the weather that holds, the commander who reads the ground, the bridge that was
    /// not blown. A day's fortune averages out over a battle of twenty days; this does not, and
    /// it is what lets an outnumbered side win a battle it should have lost.
    /// </summary>
    public float CombatBattleFortune { get; set; } = 0.22f;

    /// <summary>The share of battles that turn on one decisive moment - a brilliant stroke or a blunder.</summary>
    public float CombatDecisiveChance { get; set; } = 0.06f;

    /// <summary>How far that moment swings the side it falls to, up or down.</summary>
    public float CombatDecisiveSwing { get; set; } = 0.35f;
}

public static partial class Warfare
{
    /// <summary>
    /// How land battles have ended this session, by outcome. Not campaign state and not
    /// saved - it exists so the bench and the console can answer "is the defence holding?"
    /// with a number instead of an impression.
    /// </summary>
    [ThreadStatic] private static Dictionary<string, int> _outcomeTally;
    public static Dictionary<string, int> OutcomeTally => _outcomeTally ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The same tally split by war. The worldwide one turned out to be no use for judging
    /// any single front: with a hundred and forty wars running, most of them between small
    /// states with no divisions at all, it says far more about how the rest of the world
    /// fights than about the front anybody is looking at.
    /// </summary>
    [ThreadStatic] private static Dictionary<int, Dictionary<string, int>> _outcomeTallyByWar;
    public static Dictionary<int, Dictionary<string, int>> OutcomeTallyByWar => _outcomeTallyByWar ??= new();

    private static void Tally(int warId, string outcome)
    {
        OutcomeTally[outcome] = OutcomeTally.GetValueOrDefault(outcome) + 1;
        if (!OutcomeTallyByWar.TryGetValue(warId, out var perWar))
            OutcomeTallyByWar[warId] = perWar = new Dictionary<string, int>(StringComparer.Ordinal);
        perWar[outcome] = perWar.GetValueOrDefault(outcome) + 1;
    }

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>
    /// The same passes in the same order as <see cref="Tick"/>, yielding between wars so a
    /// frame can stop inside the step's heaviest pass rather than after all of it. Order is
    /// unchanged; only the frame boundary moves.
    /// </summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(Warfare))) yield break;
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (topology is null || controllers is null) yield break;
        if (campaign.StepOpensNewDay) ReconcileBattleAssignments(campaign);

        // RebuildFronts redraws every front in the world, so asking for it from inside the
        // per-war loop walked the whole map once per stale war. With one scripted war that
        // was one pass; with seventy it was seventy, and it made warfare the most expensive
        // system in the simulation. Decide once whether the map needs redrawing, redraw it
        // once, and then let each war do its own follow-up.
        var warBoard = ArmyIndexes.GetOrCreateValue(campaign);
        var stale = warBoard.Stale;
        var moved = warBoard.Moved;
        stale.Clear();
        var live = LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended) continue;
            if (war.FrontDirty || war.LastFrontDay < 0 || campaign.ElapsedDays - war.LastFrontDay >= 5)
                stale.Add(war);
        }

        // Ground that changed hands without a capture - a peace in another war, a rising, a
        // transfer - marks no war moved, and the front facing it waited for the five-day redraw.
        // Once a day, before the staff's daily look, the fronts are redrawn if the map or the
        // list of belligerents moved under them. Only the drawing: no war is told it was looked
        // at, so the follow-ups below keep to the wars that moved and to their five days.
        if (stale.Count == 0 && campaign.StepOpensNewDay && campaign.Defines.FrontsFollowTheMap && FrontsBehind(campaign))
        {
            using (SimProfiler.Measure("    fr:redraw")) DrawFronts(campaign, stamp: false);
            yield return 0;
        }

        if (stale.Count > 0)
        {
            moved.Clear();
            // Redrawing one front also redraws every other front. Only the wars
            // receiving their follow-ups below restart the five-day clock.
            foreach (var war in stale)
            {
                if (war.FrontDirty) moved.Add(war.Id);
                war.FrontDirty = false;
                war.LastFrontDay = campaign.ElapsedDays;
            }
            using (SimProfiler.Measure("    fr:rebuild")) RebuildFronts(campaign);
            yield return 0;
            using (SimProfiler.Measure("    fr:census")) MeasureOccupation(campaign);
            yield return 0;
            foreach (var war in stale)
            {
                using (SimProfiler.Measure("    fr:metrics")) UpdateWarMetrics(campaign, war);
                if (Campaign.StageOverdue()) yield return 0;
            }
            yield return 0;
            foreach (var war in stale)
            {
                using var refresh = FrontPlanner.RefreshAssignmentStages(campaign, war).GetEnumerator();
                while (true)
                {
                    bool more;
                    using (SimProfiler.Measure("    fr:refresh")) more = refresh.MoveNext();
                    if (!more) break;
                    yield return 0;
                }
                if (Campaign.StageOverdue()) yield return 0;
            }
            yield return 0;
            foreach (var war in stale)
            {
                bool needsStaff;
                using (SimProfiler.Measure("    fr:reassign"))
                    needsStaff = moved.Contains(war.Id) || FrontPlanner.NeedsEmergencyStaff(campaign, war);
                if (needsStaff)
                {
                    using var assign = FrontPlanner.ReassignAiStages(campaign, war).GetEnumerator();
                    while (true)
                    {
                        bool more;
                        using (SimProfiler.Measure("    fr:reassign")) more = assign.MoveNext();
                        if (!more) break;
                        yield return 0;
                    }
                }
                if (Campaign.StageOverdue()) yield return 0;
            }
        }
        yield return 0;

        // The staff keeps each front covered: every post held before any post is held twice.
        // Once a day for every front, and at once for a front that has just moved, because a
        // line that changed this hour has holes in it this hour.
        if (campaign.StepOpensNewDay)
        {
            using (var stages = FrontManager.TickStages(campaign).GetEnumerator())
            {
                while (true)
                {
                    bool hasNext;
                    using (SimProfiler.Measure("  war:staff"))
                        hasNext = stages.MoveNext();
                    if (!hasNext) break;
                    yield return 0;
                }
            }
            using (var stages = ThreatPosture.TickStages(campaign).GetEnumerator())
            {
                while (true)
                {
                    bool hasNext;
                    using (SimProfiler.Measure("  war:staff"))
                    using (SimProfiler.Measure("  war:posture"))
                        hasNext = stages.MoveNext();
                    if (!hasNext) break;
                    yield return 0;
                }
            }
            using (var stages = ArmyDisposition.TickStages(campaign).GetEnumerator())
            {
                while (true)
                {
                    bool hasNext;
                    using (SimProfiler.Measure("  war:staff"))
                    using (SimProfiler.Measure("  war:disposition"))
                        hasNext = stages.MoveNext();
                    if (!hasNext) break;
                    yield return 0;
                }
            }
        }
        else
        {
            for (var wi = 0; wi < stale.Count; wi++)
            {
                var war = stale[wi];
                if (!moved.Contains(war.Id)) continue;
                using (SimProfiler.Measure("  war:staff"))
                    FrontManager.Balance(campaign, war);
                yield return 0;
            }
        }

        // Two indexes, built once. ResolveAdvances used to walk every division in the world
        // for every war - seventy wars against fourteen hundred divisions - and then walk
        // them again for each province it was weighing up. Both questions are lookups now.
        using (SimProfiler.Measure("  war:index"))
        {
            IndexArmies(campaign);
            IndexWars(campaign);
        }

        // One war at a time with a frame boundary between them: a front-heavy war used to
        // land its whole advance resolution - routing, targets, cover - in a single frame.
        var advancing = AdvanceWars(campaign);
        for (var index = 0; index < advancing.Count; index++)
        {
            var war = advancing[index];
            if (war.Ended) { yield return 0; continue; }
            // A capture in the preceding war invalidates province/war indexes.
            // Refresh BEFORE obtaining its formation list: rebuilding that list
            // from inside the opportunity predicate would mutate an active foreach.
            EnsureIndexed(campaign);
            using (SimProfiler.Measure("  war:advances"))
            using (SimProfiler.Measure("    adv:execution")) FrontPlanner.UpdateAiExecution(campaign, war, InWar(war.Id));
            // Keep the cursor in this pass. A second iterator for every war
            // allocated even when all its advancing formations were pinned.
            var formations = InWar(war.Id);
            int cursor = FirstReadyAdvance(formations, campaign.ElapsedDays);
            if (cursor >= 0 && campaign.ProvinceMap is { } advanceMap && campaign.ProvinceController is { } advanceControllers)
            {
                ArmyIndex sides = null;
                do
                {
                    using (SimProfiler.Measure("  war:advances"))
                    using (SimProfiler.Measure("    adv:resolve"))
                    {
                        if (sides is null)
                        {
                            UseBattleBuckets(campaign);
                            IndexSideMaps(campaign, war);
                            sides = IndexOf(campaign);
                        }
                        cursor = ResolveAdvancesChunk(campaign, advanceMap, advanceControllers, war, sides, formations, cursor);
                    }
                    if (cursor >= 0) yield return 0;
                }
                while (cursor >= 0 && cursor < formations.Count);
            }
            yield return 0;
        }

        // Resolve battle rounds once per day.
        if (campaign.StepOpensNewDay)
        {
            using var battles = ResolveBattlesStages(campaign).GetEnumerator();
            while (true)
            {
                bool more;
                using (SimProfiler.Measure("  war:battles")) more = battles.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
        else
        {
            using (SimProfiler.Measure("  war:battles")) { }
        }
        using (SimProfiler.Measure("  war:occupancy")) ResolveHostileProvinceOccupancy(campaign);
        using (SimProfiler.Measure("  war:occupation")) SecureOccupation(campaign);
        campaign.Battles.RemoveAll(battle => battle.Ended && campaign.ElapsedDays - battle.StartedDay > 30);
        ForgetEndedBattleNations(campaign);
    }

    private static void ResolveHostileProvinceOccupancy(Campaign campaign)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (topology is null || controllers is null || campaign.Armies.Count == 0) return;
        UseBattleBuckets(campaign);
        EnsureIndexed(campaign);
        for (var i = campaign.Armies.Count - 1; i >= 0; i--)
        {
            if (i >= campaign.Armies.Count) continue;
            var army = campaign.Armies[i];
            if (army.InBattle || army.EmbarkedFleetId >= 0 || army.ProvinceId <= 0 ||
                army.ProvinceId >= controllers.Length || army.Divisions <= 0f) continue;
            var armyNation = campaign.NationById(army.NationId);
            if (armyNation is null) continue;
            var controller = controllers[army.ProvinceId];
            if (controller == 0 || controller == armyNation.MapIndex) continue;
            var war = WarCoalition.FindWarAgainstController(campaign, army.NationId, controller);
            if (war is null) continue;
            if (RecoverFromHostileGround(campaign, war, army))
            {
                MarkIndexStale(campaign);
                EnsureIndexed(campaign);
                continue;
            }
            Present.Clear();
            foreach (var other in InProvince(army.ProvinceId))
                if (other.Id != army.Id && other.Divisions > 0f && other.NationId != army.NationId &&
                    (war.Opposes(army.NationId, other.NationId) || MilitaryAccess.Hostile(campaign, army.NationId, other.NationId)))
                    Present.Add(other);
            if (Present.Count > 0)
            {
                EngagePresent(campaign, war, army.ProvinceId, army);
                continue;
            }
            if (army.SupportOnly) continue;
            var province = army.ProvinceId;
            SingleAdvancing[0] = army;
            CaptureVerified(campaign, war, province, army.NationId, SingleAdvancing, Array.Empty<Army>(), "secured enemy-controlled province");
            SingleAdvancing[0] = null;
            EnsureIndexed(campaign);
        }
    }

    private static void EngagePresent(Campaign campaign, StrategicWar war, int provinceId, Army army)
    {
        var activeBattles = EnsureActiveBattles(campaign);
        if (!activeBattles.TryGetValue((war.Id, provinceId), out var battle))
        {
            if (!FormGarrison(campaign, provinceId, Present)) return;
            battle = new LandBattle { Id = campaign.NextBattleId++, WarId = war.Id, ProvinceId = provinceId,
                AttackerId = army.NationId, DefenderId = Present[0].NationId, StartedDay = campaign.ElapsedDays };
            campaign.Battles.Add(battle);
            activeBattles[(war.Id, provinceId)] = battle;
            UseArmyIndex(campaign).ActiveBattlesCount = campaign.Battles.Count;
            foreach (var defending in Present) Join(battle, defending, false);
        }
        Join(battle, army, true);
        MarkIndexStale(campaign);
        EnsureIndexed(campaign);
    }

    private static bool CaptureVerified(Campaign campaign, StrategicWar war, int provinceId, int winnerId,
        IReadOnlyCollection<Army> advancing, IReadOnlyCollection<Army> retreating, string how)
    {
        var captured = Capture(campaign, war, provinceId, winnerId, advancing, retreating, how, out var frontController);
        if (!captured) return false;
        var winner = campaign.NationById(winnerId);
        var controllers = campaign.ProvinceController;
        if (winner is null || controllers is null || provinceId <= 0 || provinceId >= controllers.Length) return true;
        var current = controllers[provinceId];
        // A restored owner need not grant transit, and the battle's representative
        // may only have provided support. Respect the controller chosen at entry.
        if (frontController != 0 && current == frontController) return true;
        if (current != (ushort)winner.MapIndex && !WarCoalition.FriendlyController(campaign, war, winnerId, current))
        {
            campaign.SetProvinceController(provinceId, (ushort)winner.MapIndex);
            war.FrontDirty = true;
            if (campaign.ProvinceOccupation is { } occ && provinceId < occ.Length) occ[provinceId] = 0f;
        }
        return true;
    }

    private static bool TryFindAlternateWarTarget(Campaign campaign, ProvinceTopology topology, ushort[] controllers,
        Army army, StrategicWar currentWar, out StrategicWar altWar, out int altTarget)
    {
        altWar = null;
        altTarget = -1;
        if (army.ProvinceId <= 0 || army.ProvinceId >= topology.Neighbors.Length) return false;
        var atCrossing = topology.IsCrossingEnd(army.ProvinceId);
        foreach (var nb in topology.Neighbors[army.ProvinceId])
        {
            if (nb <= 0 || nb >= controllers.Length || topology.IsWater(nb)) continue;
            if (atCrossing && LandCrossings.StepClosed(campaign, army.NationId, army.ProvinceId, nb)) continue;
            var candidate = WarCoalition.FindWarAgainstController(campaign, army.NationId, controllers[nb]);
            if (candidate is null || candidate.Id == currentWar.Id) continue;
            altWar = candidate;
            altTarget = nb;
            return true;
        }
        return false;
    }

    private static readonly List<Army> NoArmies = new();

    private static List<Army> InWar(int warId) =>
        ActiveIndex is not null && ActiveIndex.ByWar.TryGetValue(warId, out var list) ? list : NoArmies;

    private static bool ReadyForAdvance(Army army, int today) =>
        army.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead &&
        army.PlanActive && !army.InBattle && !army.IsMoving && army.ReadyDay <= today;

    private static int FirstReadyAdvance(List<Army> formations, int today)
    {
        for (int i = 0; i < formations.Count; i++)
            if (ReadyForAdvance(formations[i], today)) return i;
        return -1;
    }

    /// <summary>Everyone the active campaign's index has standing in this province, in the order the world lists them.</summary>
    private static List<Army> InProvince(int province)
    {
        var slots = ActiveIndex?.ByProvince;
        return slots is not null && province > 0 && province < slots.Length && slots[province] is { } here ? here : NoArmies;
    }

    private static void FillById(ArmyIndex index)
    {
        if (!index.ByIdStale) return;
        index.ById.Clear();
        foreach (var army in index.IndexedArmies) index.ById[army.Id] = army;
        index.ByIdStale = false;
    }

    private static Dictionary<int, Army> ArmiesById()
    {
        if (ActiveIndex is null) return NoArmyById;
        FillById(ActiveIndex);
        return ActiveIndex.ById;
    }

    // Recheck each formation when reached. An earlier capture or a command
    // between slices may have changed its order, readiness or position.
    private static int ResolveAdvancesChunk(Campaign campaign, ProvinceTopology topology, ushort[] controllers,
        StrategicWar war, ArmyIndex sides, List<Army> formations, int cursor)
    {
        var seenInChunk = 0;
        for (; cursor < formations.Count; cursor++)
        {
            var army = formations[cursor];
            if (!ReadyForAdvance(army, campaign.ElapsedDays)) continue;
            if ((++seenInChunk & 15) == 0 && Campaign.StageOverdue()) return cursor;
            ResolveSingleAdvance(campaign, topology, controllers, war, sides.AttackerMaps, sides.DefenderMaps, army);
        }
        return -1;
    }

    private static void ResolveSingleAdvance(Campaign campaign, ProvinceTopology topology, ushort[] controllers,
        StrategicWar war, HashSet<ushort> attackerMaps, HashSet<ushort> defenderMaps, Army army)
    {
            if (!war.Involves(army.NationId)) return;
            var armyNation = campaign.NationById(army.NationId);
            if (armyNation is null || army.ProvinceId <= 0) return;
            if (army.ProvinceId < controllers.Length)
            {
                var standingOn = controllers[army.ProvinceId];
                if (standingOn != 0 && standingOn != armyNation.MapIndex && MilitaryAccess.MustReturn(campaign, army))
                    return;
            }
            else if (MilitaryAccess.MustReturn(campaign, army))
                return;
            var heldBack = StaffReasons.SupplyHoldsAttack(campaign, army);

            var enemyMaps = war.IsAttacking(army.NationId) ? defenderMaps : attackerMaps;
            var friendlyMaps = war.IsAttacking(army.NationId) ? attackerMaps : defenderMaps;
            var enemyId = war.EnemyLeaderOf(army.NationId);
            var enemy = campaign.NationById(enemyId);
            if (enemy is null || army.ProvinceId <= 0) return;
            bool routed;
            using (SimProfiler.Measure("      adv:route"))
                routed = !heldBack && PrepareOperationalRoute(campaign, war, army, controllers, friendlyMaps);
            if (routed) return;
            var target = ChooseAssaultTarget(campaign, topology, war, army, controllers, enemyMaps);
            if (target < 0 && TryFindAlternateWarTarget(campaign, topology, controllers, army, war, out var altWar, out var altTarget))
            {
                war = altWar;
                target = altTarget;
            }
            if (target < 0) return;
            Present.Clear();
            foreach (var other in InProvince(target))
                if (war.Opposes(army.NationId, other.NationId) && other.Divisions >= 0.1f) Present.Add(other);
            if (heldBack && Present.Count > 0) return;

            if (Present.Count == 0)
            {
                if (army.SupportOnly) return;
                var riverAdvance = WaterConditions.MovementMultiplier(campaign, army.ProvinceId, target) *
                    LandCrossings.MarchMultiplier(campaign, army.ProvinceId, target);
                var coveringPower = 0f;
                var covering = 0f;
                Cover(campaign, topology, target, war, army.NationId, ref coveringPower, ref covering);
                var ordered = army.DirectOrder;
                var urgent = war.IsDefending(army.NationId) && (war.DefenderOccupiedValue > 0.005f || war.WarScore < -2f);
                var advantage = urgent ? campaign.Defines.GapExploitAdvantage * 2.0f : campaign.Defines.GapExploitAdvantage;
                if (!ordered && coveringPower > PushingOn(campaign, topology, war, army, target) * advantage) return;
                var contested = 1f / (1f + covering * campaign.Defines.ZoneOfControlResistance);
                if (ordered) contested = M.Max(contested, campaign.Defines.OrderedAdvanceFloor);
                var open = covering <= 0f;
                var pace = open
                    ? MathF.Max(campaign.Defines.UnopposedCapturePerDay, campaign.Defines.OpenCountryCapturePerDay)
                    : campaign.Defines.UnopposedCapturePerDay;
                if (ordered) pace = MathF.Max(pace, campaign.Defines.OrderedCapturePerDay);
                var supplyFloor = open
                    ? MathF.Max(campaign.Defines.MarchSupplyFloor, campaign.Defines.OpenCountrySupplyFloor)
                    : campaign.Defines.MarchSupplyFloor;
                if (ordered) supplyFloor = MathF.Max(supplyFloor, campaign.Defines.OrderedCaptureSupplyFloor);
                army.MoveProgress += pace * campaign.TickScale *
                    UnitTypeCatalog.Get(army.TemplateId).Speed * Researched(campaign, army, "army_speed") *
                    MilitaryDoctrine.Movement(army.Stance, campaign.Defines) *
                    M.Clamp(army.SupplyLevel, supplyFloor, 1f) *
                    topology.TerrainAt(target).MovementSpeed * riverAdvance * contested * MovementPace.Roads(campaign, target);
                war.UnopposedProgress[target] = MathF.Max(war.UnopposedProgress.GetValueOrDefault(target), army.MoveProgress);
                if (army.MoveProgress >= 1f)
                {
                    SingleAdvancing[0] = army;
                    CaptureVerified(campaign, war, target, army.NationId, SingleAdvancing, Array.Empty<Army>(), "walked into a gap");
                    SingleAdvancing[0] = null;
                }
                return;
            }

            if (!AssaultReadiness.Assess(campaign, army).Ready) return;

            var activeBattles = EnsureActiveBattles(campaign);
            activeBattles.TryGetValue((war.Id, target), out var battle);
            if (battle is null)
            {
                if (!FormGarrison(campaign, target, Present)) return;
                battle = new LandBattle
                {
                    Id = campaign.NextBattleId++,
                    WarId = war.Id,
                    ProvinceId = target,
                    AttackerId = army.NationId,
                    DefenderId = Present[0].NationId,
                    StartedDay = campaign.ElapsedDays,
                    RiverCrossingStrength = topology.RiverCrossingStrength(army.ProvinceId, target)
                };
                campaign.Battles.Add(battle);
                activeBattles[(war.Id, target)] = battle;
                UseArmyIndex(campaign).ActiveBattlesCount = campaign.Battles.Count;
                foreach (var defending in Present) Join(battle, defending, false);
            }
            Join(battle, army, true);
    }

    /// <summary>
    /// An army has just come off a ship onto somebody else's beach. An undefended coast
    /// changes hands; a defended one is a battle, fought by the ordinary combat model with
    /// the landing party as the attacker - which is the point, because an amphibious
    /// assault should be a fight a player already knows how to read.
    /// </summary>
    public static string LandInvasion(Campaign campaign, StrategicWar war, int provinceId,
        IReadOnlyList<Army> landed)
    {
        if (landed.Count == 0) return "nothing came ashore";
        var controllers = campaign.ProvinceController;
        if (controllers is null) return "no map";

        UseBattleBuckets(campaign);
        EnsureIndexed(campaign);
        var invaderId = landed[0].NationId;

        DefendingSide.Clear();
        foreach (var army in InProvince(provinceId))
            if (war.Opposes(invaderId, army.NationId) && army.Divisions >= 0.1f) DefendingSide.Add(army);

        if (DefendingSide.Count == 0)
        {
            Capture(campaign, war, provinceId, invaderId, landed, Array.Empty<Army>(), "came ashore unopposed", out _);
            return $"{landed.Count:N0} formation(s) landed against no opposition and took the province";
        }

        var activeBattles = EnsureActiveBattles(campaign);
        activeBattles.TryGetValue((war.Id, provinceId), out var battle);
        if (battle is null)
        {
            if (!FormGarrison(campaign, provinceId, DefendingSide))
                return $"{landed.Count:N0} formation(s) landed on a shore already in battle";
            battle = new LandBattle
            {
                Id = campaign.NextBattleId++,
                WarId = war.Id,
                ProvinceId = provinceId,
                AttackerId = invaderId,
                DefenderId = DefendingSide[0].NationId,
                StartedDay = campaign.ElapsedDays
            };
            campaign.Battles.Add(battle);
            activeBattles[(war.Id, provinceId)] = battle;
            UseArmyIndex(campaign).ActiveBattlesCount = campaign.Battles.Count;
            foreach (var defending in DefendingSide) Join(battle, defending, false);
        }
        foreach (var army in landed) Join(battle, army, true);
        MarkIndexStale(campaign);
        return $"{landed.Count:N0} formation(s) landed into a contested beach";
    }

    /// <summary>One side's fortune for today's fighting: the day's, 1 ± Defines.CombatFortune, triangular, times the battle's; from the seed.</summary>
    private static float Fortune(Campaign campaign, LandBattle battle, int side)
    {
        // The day's rolls change daily; the battle's (Defines.CombatBattleFortune) and its one
        // decisive moment (CombatDecisiveChance) are rolled on the day it began. The formula is
        // WarRhythm's.
        var defines = campaign.Defines;
        var day0 = Escalation.Roll(campaign.Seed, battle.Id, side, campaign.ElapsedDays, 0x6F7);
        var day1 = Escalation.Roll(campaign.Seed, battle.Id, side, campaign.ElapsedDays, 0x6F8);
        var b0 = Escalation.Roll(campaign.Seed, battle.Id, side, battle.StartedDay, 0x6F9);
        var b1 = Escalation.Roll(campaign.Seed, battle.Id, side, battle.StartedDay, 0x6FA);
        var b2 = Escalation.Roll(campaign.Seed, battle.Id, side, battle.StartedDay, 0x6FB);
        var b3 = Escalation.Roll(campaign.Seed, battle.Id, side, battle.StartedDay, 0x6FC);
        return WarRhythm.Fortune(defines.CombatFortune, day0, day1,
            defines.CombatBattleFortune, b0, b1,
            defines.CombatDecisiveChance, b2, defines.CombatDecisiveSwing, b3);
    }

}
