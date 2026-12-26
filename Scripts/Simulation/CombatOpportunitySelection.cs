using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Let a ready autonomous advance use a visible, unopposed opening
    /// without waiting for the preparation needed by a defended assault.</summary>
    public bool AiStartsUnopposedAdvance { get; set; } = true;

    /// <summary>
    /// The war score (for the defender) from which a defending country advances into the
    /// attacker's own ground rather than only taking back its own.
    /// </summary>
    public float AiDefenderInvadesFromScore { get; set; } = 15f;

    /// <summary>
    /// Whether the rule above holds a defending country only while the enemy stands on some of
    /// its own ground - or, for a formation standing in a partner's country, on the partner's.
    /// On, an ally whose land nobody has touched advances into the enemy's empty provinces by
    /// the ordinary cover rule, as an attacker would, and an expeditionary corps retakes the
    /// partner's ground before it invades. Off, every country on the defending side is held to
    /// its own ground alone until the war is won, allies included.
    /// </summary>
    public bool AiDefenderFenceNeedsLostGround { get; set; } = true;
}

// Target selection and local cover share the same indexed army view as combat.
// Scratch is reused by the single-threaded simulation; no campaign state lives here.
public static partial class Warfare
{
    private sealed class SelectionScratch
    {
        public readonly List<int> Candidates = new();
        public readonly List<int> Neighbours = new();
        public readonly GenerationalStampSet CoverSeen = new();
        public List<int> CoverRing = new();
        public List<int> CoverNext = new();
        public readonly HashSet<ushort> OpeningEnemyMaps = new();
    }

    [ThreadStatic] private static SelectionScratch _selectionScratch;
    private static SelectionScratch UseSelectionScratch() => _selectionScratch ??= new SelectionScratch();

    internal static bool CanStartOpenAdvance(Campaign c, StrategicWar war, Army army,
        HashSet<ushort> prebuiltEnemyMaps = null)
        => army is not null && army.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead &&
            OpenAdvanceTarget(c, war, army, prebuiltEnemyMaps) > 0;

    // An emergency reserve must pass exactly the same visibility, readiness and
    // local cover rules as a planned advance; a direct move is not an AI loophole.
    internal static int ReserveOpening(Campaign c, StrategicWar war, Army army) =>
        army is not null && war is not null && army.OrderKind is ArmyOrder.Manual or ArmyOrder.ReserveFront &&
        army.FrontLineId < 0 && (army.AssignedWarId < 0 || army.AssignedWarId == war.Id)
            ? OpenAdvanceTarget(c, war, army) : -1;

    private static int OpenAdvanceTarget(Campaign c, StrategicWar war, Army army,
        HashSet<ushort> prebuiltEnemyMaps = null)
    {
        if (c?.ProvinceMap is null || c.ProvinceController is null || army is null || war is null || war.Ended ||
            !c.Defines.AiStartsUnopposedAdvance || !war.Involves(army.NationId) ||
            army.DirectOrder || army.SupportOnly || army.InBattle || army.IsMoving || army.EmbarkedFleetId >= 0 ||
            army.ProvinceId <= 0 || army.ProvinceId > c.ProvinceMap.ProvinceCount) return -1;
        // Assess the proposed active plan with the same value-only F# rule as a
        // real assault. This neither unpauses it nor duplicates strict/disabled
        // floors, nonfinite handling and recovery semantics in another predicate.
        var readiness = Rules.AssaultRules.Assess(true, true, true, true, false,
            army.ReadyDay, c.ElapsedDays, army.Organisation, army.SupplyLevel,
            c.Defines.AutonomousAssaultMinimumOrganisation, c.Defines.AutonomousAssaultMinimumSupply);
        if (!readiness.Ready) return -1;
        EnsureIndexed(c);
        var enemyMaps = prebuiltEnemyMaps;
        if (enemyMaps is null)
        {
            enemyMaps = UseSelectionScratch().OpeningEnemyMaps;
            enemyMaps.Clear();
            WarCoalition.FillControllers(c, war, !war.IsAttacking(army.NationId), enemyMaps);
        }
        // Ask the same selector and cover rule the advance will actually use, not
        // a second optimistic forecast. No arbitrary enemy targets or hidden armies.
        var target = ChooseAssaultTarget(c, c.ProvinceMap, war, army, c.ProvinceController, enemyMaps);
        if (!VisibleOpening(c, war, army, target)) return -1;
        return CoverRefuses(c, c.ProvinceMap, war, army, target) ? -1 : target;
    }

    private static bool VisibleOpening(Campaign c, StrategicWar war, Army army, int target)
    {
        if (target <= 0 || !CampaignIntel.CanSeeProvince(c, army.NationId, target)) return false;
        foreach (var defender in InProvince(target))
            if (war.Opposes(army.NationId, defender.NationId) && defender.Divisions >= .1f) return false;
        return true;
    }

    // Before continuous fronts, a contested cell can win the general ranking
    // and then fail the early-start check, hiding an available empty neighbour.
    // Filter only within the existing legal choices. Both the probe and the
    // actual simulation step must agree, including after the plan is activated.
    private static void PreferEarlyOpenCells(Campaign c, StrategicWar war, Army army, List<int> cells)
    {
        if (!c.Defines.AiStartsUnopposedAdvance || army.SupportOnly ||
            army.OrderKind is not (ArmyOrder.AdvanceFront or ArmyOrder.Spearhead) ||
            (!c.EraNorms.Active && c.Date.Year >= 1914) || UsesContinuousFront(c) ||
            c.NationById(army.NationId) is not { } nation || !Delegation.RunByAi(nation, Delegation.Command) ||
            !(army.Planning < AiStrategyCatalog.Resolve(c, war, nation).ExecutePlanningThreshold)) return;
        int kept = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            int cell = cells[i];
            if (!c.ProvinceMap.IsWater(cell) && VisibleOpening(c, war, army, cell)) cells[kept++] = cell;
        }
        if (kept > 0 && kept < cells.Count) cells.RemoveRange(kept, cells.Count - kept);
    }

    private static void EnsureCoverCache(Campaign c, StrategicWar war)
    {
        var index = UseArmyIndex(c);
        if (index.CoverStep == c.ElapsedHours &&
            index.CoverWarId == war.Id && index.CoverMapRevision == c.MapRevision) return;
        index.CoverCache.Clear();
        index.CoverStep = c.ElapsedHours;
        index.CoverWarId = war.Id;
        index.CoverMapRevision = c.MapRevision;
    }

    internal static void InvalidateCoverCache(Campaign c)
    {
        if (IndexOf(c) is { } index) index.CoverMapRevision = -1;
    }

    private static int ChooseAssaultTarget(Campaign campaign, ProvinceTopology topology,
        StrategicWar war, Army army, ushort[] controllers, HashSet<ushort> enemyMaps)
    {
        var scratch = UseSelectionScratch();
        var candidates = scratch.Candidates;
        var neighbours = scratch.Neighbours;
        candidates.Clear();
        if (army is null || topology?.Neighbors is null || controllers is null || enemyMaps is null) return -1;
        if (army.ProvinceId < 0 || army.ProvinceId >= topology.Neighbors.Length) return -1;
        var armyNeighbors = topology.Neighbors[army.ProvinceId];
        if (armyNeighbors is null) return -1;
        // The far shore of a strait is a neighbour like any other - unless it is reached by a
        // ferry and an enemy fleet commands the water, when there is no way to send the assault.
        var atCrossing = topology.IsCrossingEnd(army.ProvinceId);
        var ctrlLen = controllers.Length;
        ushort singleEnemy = 0;
        var hasSingleEnemy = enemyMaps.Count == 1;
        if (hasSingleEnemy)
            foreach (var map in enemyMaps) { singleEnemy = map; break; }
        for (var i = 0; i < armyNeighbors.Length; i++)
        {
            var province = armyNeighbors[i];
            if ((uint)province < (uint)ctrlLen &&
                (hasSingleEnemy ? controllers[province] == singleEnemy : enemyMaps.Contains(controllers[province])) &&
                !(atCrossing && LandCrossings.StepClosed(campaign, army.NationId, army.ProvinceId, province)))
                candidates.Add(province);
        }
        if (candidates.Count == 0) return -1;
        // A defender takes back its own before it invades. Until it is clearly winning, a
        // country fighting off an attack advances only onto its own ground - occupied, or its
        // own by right - and not into the attacker's: Ukraine sent half its army into Russia
        // proper, out of its trenches, and lost the whole front to the first counter-blow.
        //
        // ...and only a country that has something of its own to take back. The rule was read
        // for every country on the defending side, so the allies who answered the call - whose
        // own land nobody had touched - had every target struck off and nothing left: Poland,
        // Lithuania, Latvia and Estonia in Ukraine's war stood twenty divisions deep on the
        // Belarusian border for half a year, ordered to advance, beside provinces with nobody
        // in them, and took none of them (0 of 7 empty provinces on the Lithuanian border in
        // 180 days). Those allies now advance by the same cover rule as everybody else.
        //
        // An ally standing in a partner's country that has lost ground is that partner's
        // defence, and takes back the partner's ground - or its own - before it invades: the
        // American corps on the Ukrainian front was fenced to American soil, so it could not
        // even retake an empty Ukrainian district, and lifting the fence for it alone sent it
        // from Ukraine into Russia proper, the very move this rule was written against.
        if (!war.IsAttacking(army.NationId) && !army.DirectOrder &&
            -war.WarScore < campaign.Defines.AiDefenderInvadesFromScore &&
            campaign.NationById(army.NationId) is { } holder)
        {
            var guarded = campaign.Defines.AiDefenderFenceNeedsLostGround ? Host(campaign, topology, war, army, holder) : null;
            var allowed = 0;
            for (var index = 0; index < candidates.Count; index++)
            {
                var province = candidates[index];
                if (OwnGround(campaign, topology, holder, province) ||
                    guarded is not null && OwnGround(campaign, topology, guarded, province)) allowed++;
            }
            if (allowed < candidates.Count &&
                (GroundToTakeBack(campaign, topology, war, holder, controllers, enemyMaps) ||
                 guarded is not null && GroundToTakeBack(campaign, topology, war, guarded, controllers, enemyMaps)))
            {
                var kept = 0;
                for (var index = 0; index < candidates.Count; index++)
                {
                    var province = candidates[index];
                    if (OwnGround(campaign, topology, holder, province) ||
                        guarded is not null && OwnGround(campaign, topology, guarded, province)) candidates[kept++] = province;
                }
                candidates.RemoveRange(kept, candidates.Count - kept);
                if (candidates.Count == 0) return -1;
            }
        }
        neighbours.Clear();
        neighbours.AddRange(candidates);
        var pinned = 0;
        if (army.PlannedRoute.Count > 0 && candidates.Contains(army.PlannedRoute[0]))
        {
            var nextPlannedProvince = army.PlannedRoute[0];
            candidates.Clear();
            candidates.Add(nextPlannedProvince);
            pinned = nextPlannedProvince;
        }
        if (army.OrderProvinceId > 0 && candidates.Contains(army.OrderProvinceId))
        {
            candidates.Clear();
            candidates.Add(army.OrderProvinceId);
            pinned = army.OrderProvinceId;
        }
        if (army.OrderKind == ArmyOrder.Spearhead && army.ObjectiveStateMapIndex >= 0)
        {
            // Compacted in place, by index: writing through a list's indexer counts as
            // modifying it, so a foreach over the same list would throw.
            var kept = 0;
            for (var index = 0; index < candidates.Count; index++)
            {
                var province = candidates[index];
                if (topology.ProvinceToState[province] == army.ObjectiveStateMapIndex)
                    candidates[kept++] = province;
            }
            if (kept > 0) candidates.RemoveRange(kept, candidates.Count - kept);
        }
        // A pin that the country cannot take today must not fence the army inside itself.
        // An advance whose objective was refused for cover used to keep that objective as
        // its one candidate for good: the pin was re-chosen, refused again, and the sectors
        // beside it were never re-read - the confirmed shape of the advance deadlock
        // (COD-C01: objective 280 pinned, covered, re-picked, while 317/329 went unchecked).
        // So a pin that has stood for at least an order-settle interval is set aside for this
        // pass and every sector is scored again; the pin comes back on its own the day its
        // cover lifts, because the narrowing that made it is still here. A pin issued today -
        // by a player's RMB or a fresh plan - keeps the old strictness: the order is new, and
        // the measure that produced the cover rule was of standing fronts, not fresh aims.
        if (pinned > 0 && candidates.Count == 1 && candidates[0] == pinned && !army.DirectOrder &&
            campaign.ElapsedDays - army.OrderIssuedDay >= campaign.Defines.OrderSettleDays &&
            CoverRefuses(campaign, topology, war, army, pinned))
        {
            candidates.Clear();
            foreach (var province in neighbours)
            {
                if (province == pinned) continue;
                if (army.OrderKind == ArmyOrder.Spearhead && army.ObjectiveStateMapIndex >= 0 &&
                    topology.ProvinceToState[province] != army.ObjectiveStateMapIndex) continue;
                candidates.Add(province);
            }
            if (candidates.Count == 0) candidates.Add(pinned);
        }
        // Never pick a cover-refused empty gap over a neighbor the army can actually march into
        // or fight for: an empty province has observedResistance == 0, so without filtering
        // cover-refused candidates first it wins the lowest score and CombatCore silently drops
        // the whole step, deadlocking the front forever.
        if (!army.DirectOrder && candidates.Count > 1)
        {
            var playable = 0;
            for (var ci = 0; ci < candidates.Count; ci++)
            {
                if (!CoverRefuses(campaign, topology, war, army, candidates[ci]))
                    candidates[playable++] = candidates[ci];
            }
            if (playable > 0 && playable < candidates.Count)
                candidates.RemoveRange(playable, candidates.Count - playable);
            if (playable > 1) PreferEarlyOpenCells(campaign, war, army, candidates);
        }
        // Every eligibility, visibility-of-openings, cover and pinned-order
        // rule has already run. A single legal sector wins every score, so
        // it needs no reconnaissance map or terrain comparison.
        if (candidates.Count == 1) return candidates[0];
        // The front AI probes weak sectors and prefers dry crossings. Spearheads
        // accept more terrain risk, while regular advances strongly avoid
        // needlessly attacking across a defended river line. Picking the best of a
        // handful of neighbours by hand rather than by OrderBy().First() is the same
        // choice - lowest score, ties to the lower province id - without the sorter,
        // the key buffer and the enumerator that went with it every single time.
        var terrainWeight = army.OrderKind == ArmyOrder.Spearhead ? 0.38f : 1f;
        var activeBattles = EnsureActiveBattles(campaign);
        var target = -1;
        var bestScore = 0f;
        ProvinceVision armyVision = null;
        var visionLoaded = false;
        var viewerId = army.NationId;
        for (var ci = 0; ci < candidates.Count; ci++)
        {
            var province = candidates[ci];
            // Player battle plans and AI orders use the same reconnaissance. Deep
            // hidden formations must not influence which sector the planner probes.
            var observedResistance = 0f;
            var observedEntrenchment = 0f;
            var defenders = InProvince(province);
            for (var di = 0; di < defenders.Count; di++)
            {
                var defender = defenders[di];
                if (!war.Opposes(viewerId, defender.NationId)) continue;
                var visible = CampaignIntel.CanInspect(viewerId, defender.NationId);
                if (!visible)
                {
                    if (!visionLoaded)
                    {
                        armyVision = CampaignIntel.Vision(campaign, viewerId);
                        visionLoaded = true;
                    }
                    visible = armyVision is not null &&
                        (armyVision.Sees(defender.ProvinceId) || armyVision.CombatContacts.Contains(defender.Id));
                }
                if (visible)
                {
                    observedResistance += defender.Power;
                    observedEntrenchment += defender.Entrenchment * M.Max(0f, defender.Divisions);
                }
            }
            // Weighted, not divided. Dividing the enemy's strength by your own makes
            // resistance dominate the score by an order of magnitude over everything
            // else, so every formation on the front picks the single weakest sector and
            // the front concentrates itself into a breakthrough. The weight keeps the
            // preference a preference: probe the weak spot, avoid throwing regular
            // infantry against mountain/urban fortifications or deep entrenchments
            // when an open or unentrenched sector is available beside it.
            var terrainPenalty = (1f - M.Clamp01(topology.TerrainAt(province).Attack)) * terrainWeight * 0.35f;
            var multiAxisBonus = activeBattles.ContainsKey((war.Id, province)) ? -0.18f : 0f;
            var pocketBonus = 0f;
            var enemyNeighbors = 0;
            var pNeighbors = topology.Neighbors[province];
            for (var ni = 0; ni < pNeighbors.Length; ni++)
            {
                var adj = pNeighbors[ni];
                if (adj > 0 && adj < ctrlLen &&
                    (hasSingleEnemy ? controllers[adj] == singleEnemy : enemyMaps.Contains(controllers[adj])) &&
                    !topology.IsWater(adj))
                    enemyNeighbors++;
            }
            if (enemyNeighbors <= 1) pocketBonus = -0.22f;

            // A strait is weighed like a river, by what it takes off the attack: where there is
            // a sector to assault by land, the staff takes it before the bridge.
            var score = topology.RiverCrossingStrength(army.ProvinceId, province) * terrainWeight +
                (atCrossing ? LandCrossings.AssaultAversion(campaign, army.ProvinceId, province) * terrainWeight : 0f) +
                terrainPenalty +
                observedResistance * 0.018f +
                observedEntrenchment * 0.008f * terrainWeight +
                multiAxisBonus + pocketBonus -
                StrategicExclaves.Importance(campaign, province) * M.Clamp(campaign.Defines.ExclaveAssaultWeight, 0f, 1f);
            if (target >= 0 && (score > bestScore || (score == bestScore && province > target))) continue;
            bestScore = score;
            target = province;
        }
        return target;
    }

    /// <summary>
    /// Whether the other side of this war stands on any of a defending country's own ground -
    /// the ground the take-back-first rule is about. Read off the enemy's half of the front,
    /// where an occupation meets the country, and only provinces the enemy still controls:
    /// the front is redrawn every few days and may still list one retaken since. Kept for
    /// one simulation step per war and country, so every formation of the country asks once.
    /// With <see cref="Defines.AiDefenderFenceNeedsLostGround"/> off, every defender is held
    /// to its own ground as before.
    /// </summary>
    private static bool GroundToTakeBack(Campaign campaign, ProvinceTopology topology, StrategicWar war,
        Nation holder, ushort[] controllers, HashSet<ushort> enemyMaps)
    {
        if (!campaign.Defines.AiDefenderFenceNeedsLostGround) return true;
        var index = UseArmyIndex(campaign);
        if (index.LostGroundStep != campaign.ElapsedHours || index.LostGroundRevision != campaign.MapRevision)
        {
            index.LostGround.Clear();
            index.LostGroundStep = campaign.ElapsedHours;
            index.LostGroundRevision = campaign.MapRevision;
        }
        var key = ((long)war.Id << 32) | (uint)holder.Id;
        if (index.LostGround.TryGetValue(key, out var known)) return known;
        var enemyFront = war.IsAttacking(holder.Id) ? war.DefenderFront : war.AttackerFront;
        var lost = false;
        foreach (var province in enemyFront)
        {
            if (province <= 0 || province >= controllers.Length || !enemyMaps.Contains(controllers[province])) continue;
            if (!OwnGround(campaign, topology, holder, province)) continue;
            lost = true;
            break;
        }
        index.LostGround[key] = lost;
        return lost;
    }

    /// <summary>
    /// The partner a formation is standing in: the country that owns the province, when that is
    /// another country on the formation's side of this war. Null on its own soil, on the enemy's,
    /// and on a bystander's.
    /// </summary>
    private static Nation Host(Campaign campaign, ProvinceTopology topology, StrategicWar war, Army army, Nation holder)
    {
        if (army.ProvinceId <= 0 || army.ProvinceId >= topology.ProvinceToNation.Length) return null;
        var owner = topology.ProvinceToNation[army.ProvinceId];
        if (owner == 0 || owner == holder.MapIndex) return null;
        var host = campaign.NationByMapIndex(owner);
        return host is not null && host.Id != holder.Id && WarCoalition.SameSide(war, host.Id, holder.Id) ? host : null;
    }

    /// <summary>Whether a province is a country's own ground: held on the map as its own, or its core.</summary>
    private static bool OwnGround(Campaign campaign, ProvinceTopology topology, Nation nation, int province)
    {
        if (topology.ProvinceToNation[province] == nation.MapIndex) return true;
        var state = campaign.StateByMapIndex(topology.ProvinceToState[province]);
        if (state is null) return false;
        var coreTags = state.CoreTags;
        for (var i = 0; i < coreTags.Count; i++)
            if (string.Equals(coreTags[i], nation.Tag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// The one refusal an autonomous advance meets: a province empty of defenders but so
    /// outmatched by the enemy within reach that walking in is dying in a gap, not probing
    /// one. Selection asks it of a pinned target before letting the pin fence the army in;
    /// <see cref="CombatCore"/> asks it again of whichever target was chosen, and stays the
    /// authority - this is the same rule read twice, not a second one. A direct order is
    /// refused by neither.
    /// </summary>
    private static bool CoverRefuses(Campaign campaign, ProvinceTopology topology,
        StrategicWar war, Army army, int target)
    {
        if (army.DirectOrder) return false;
        foreach (var other in InProvince(target))
            if (war.Opposes(army.NationId, other.NationId) && other.Divisions >= 0.1f) return false;
        var coveringPower = 0f;
        var covering = 0f;
        Cover(campaign, topology, target, war, army.NationId, ref coveringPower, ref covering);
        var urgent = war.IsDefending(army.NationId) && (war.DefenderOccupiedValue > 0.005f || war.WarScore < -2f);
        var advantage = urgent ? campaign.Defines.GapExploitAdvantage * 2.0f : campaign.Defines.GapExploitAdvantage;
        return coveringPower > PushingOn(campaign, topology, war, army, target) * advantage;
    }

    /// <summary>
    /// The force pushing on a gap: every ready advancing division of the country standing beside
    /// it, not the one division asking. Cover is a wall to a force smaller than what covers the
    /// gap - and the force was taken to be each division alone, so a whole front of them stood
    /// in front of a thinly covered line indefinitely, every one of them outmatched on its own:
    /// thirty-two Colombian divisions spent two years at their posts on the Panamanian border
    /// against one. Counting them together halved the advancing divisions that stood at their
    /// posts all war (343 to 159 over sixteen seeds) and did not move the Ukrainian front
    /// (24 seeds, z -0.2): a real line is covered by more than the divisions facing each gap.
    /// </summary>
    private static float PushingOn(Campaign campaign, ProvinceTopology topology, StrategicWar war, Army army, int target)
    {
        if (target < 0 || topology?.Neighbors is null || target >= topology.Neighbors.Length) return army?.Power ?? 0f;
        var power = 0f;
        var neighbors = topology.Neighbors[target];
        if (neighbors is not null)
        foreach (var province in neighbors)
            foreach (var other in InProvince(province))
            {
                if (!WarCoalition.SameSide(war, other.NationId, army.NationId) || other.InBattle || other.IsMoving) continue;
                if (other.ReadyDay > campaign.ElapsedDays) continue;
                if (other.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead)
                    power += other.Power;
                else if (other.OrderKind is ArmyOrder.DefendFront)
                    power += other.Power * 0.75f;
                else if (other.OrderKind is ArmyOrder.ReserveFront)
                    power += other.Power * 0.5f;
            }
        return MathF.Max(power, army.Power);
    }

    /// <summary>
    /// Weigh everything the enemy has within reach of one province. Formations touching it
    /// count in full; each further ring counts for less, out to the radius a division is
    /// taken to hold. The tally is fractional because a division two provinces away is a
    /// fraction of a division's worth of resistance, not none and not all of it.
    /// </summary>
    private static void Cover(Campaign campaign, ProvinceTopology topology,
        int target, StrategicWar war, int advancingNationId, ref float coveringPower, ref float covering)
    {
        EnsureCoverCache(campaign, war);
        var coverCache = UseArmyIndex(campaign).CoverCache;
        var sideBit = war.IsAttacking(advancingNationId) ? 1L : 0L;
        var cacheKey = ((long)target << 1) | sideBit;
        if (coverCache.TryGetValue(cacheKey, out var cached))
        {
            coveringPower += cached.Power;
            covering += cached.Weight;
            return;
        }
        var radius = Math.Max(1, campaign.Defines.FrontCoverageRadius);
        var falloff = M.Clamp01(campaign.Defines.FrontCoverageFalloff);
        var scratch = UseSelectionScratch();
        var seen = scratch.CoverSeen;
        var ring = scratch.CoverRing;
        var next = scratch.CoverNext;
        seen.EnsureCapacity(topology.ProvinceCount);
        seen.Clear();
        seen.Add(target);
        ring.Clear();
        ring.Add(target);
        next.Clear();
        var weight = 1f;
        var localPower = 0f;
        var localCovering = 0f;
        for (var hop = 0; hop < radius; hop++)
        {
            next.Clear();
            foreach (var province in ring)
            {
                if (province < 0 || province >= topology.Neighbors.Length) continue;
                var neighbors = topology.Neighbors[province];
                if (neighbors is null) continue;
                foreach (var neighbour in neighbors)
                {
                    if (!seen.Add(neighbour)) continue;
                    next.Add(neighbour);
                    foreach (var other in InProvince(neighbour))
                    {
                        if (!war.Opposes(advancingNationId, other.NationId) || other.Divisions < 0.1f) continue;
                        localPower += M.Max(other.Power,
                            other.Presence * campaign.Defines.CoveringPresenceFloor) * weight;
                        localCovering += weight;
                    }
                }
            }
            (ring, next) = (next, ring);
            weight *= falloff;
        }
        scratch.CoverRing = ring;
        scratch.CoverNext = next;
        coverCache[cacheKey] = (localPower, localCovering);
        coveringPower += localPower;
        covering += localCovering;
    }

}
