// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static class MilitaryOperations
{
    /// <summary>
    /// Bench hook for the isolation harness: when set, fires once per march increment for
    /// the formation named by <see cref="MarchProbeArmyId"/> with every factor of the
    /// step's speed, so a two-campaign divergence names the multiplier that parted rather
    /// than only the progress it left behind. Null in the game; allocation only while armed.
    /// </summary>
    internal static Action<Campaign, Army, string> MarchProbe { get; set; }
    internal static int MarchProbeArmyId = -1;

    /// <summary>
    /// What a country's formations all share in the march loop: its organisation recovery and
    /// entrenchment modifiers, and its alert's readiness multiplier.
    ///
    /// The loop asked for these once per formation per hour. On a save from 2050 (2,062
    /// formations, 336 steps in fourteen days) the readiness multiplier - a feature switch
    /// read by name, the deterrent tier asked twice with the research bonus under it - was
    /// about 210 ns a formation and the two modifier sums another 85: close to half of the
    /// whole "military" pass, 438 ms over those fourteen days. They are properties of the
    /// country, so each answer is kept per country, for exactly as long as it can be shown to
    /// be the answer the question would give.
    ///
    /// The three modifiers are kept while the country's sums are the sums they were read from:
    /// the same country object, the same table, the same build of it
    /// (<see cref="Nation.ModifierTotalsVersion"/>), and not marked for rebuilding. Anything
    /// else asks NationalModifiers again, which rebuilds exactly when it always did.
    ///
    /// The readiness multiplier has no such token - it reads a feature switch, the world's
    /// alert, the country's posture, its tag and its technologies - so it is kept for one
    /// batch only, and the switch, which is one answer for every country, is asked once in
    /// it. An entry counts only if it carries the current stamp, and the stamp moves on every
    /// time the loop comes back from a yield (a frame may have passed, and with it an order)
    /// and after every formation that resumed a battle order or had its march halted: the two
    /// places the loop issues a command, which is code that is not about the formation alone.
    /// Between those the loop only reads the map, returns wounded, hands out replacements and
    /// moves the formation along its route, none of which touches the alert, a posture, a
    /// deterrent or a feature switch. Formations of one country are scattered through the
    /// list, so a batch of 256 still asks for most of its countries; the modifiers can be reused across batches.
    ///
    /// Per campaign, never saved.
    /// </summary>
    private sealed class NationFactors
    {
        // The weighting pass yields before the first payment. Other campaigns
        // can take their own turn on this thread without changing that allocation.
        public readonly ScratchFloatMap ReinforcementWeights = new();

        private Nation[] _owner = Array.Empty<Nation>();
        private Dictionary<string, float>[] _totals = Array.Empty<Dictionary<string, float>>();
        private int[] _version = Array.Empty<int>();
        public float[] Recovery = Array.Empty<float>();
        public float[] Entrenchment = Array.Empty<float>();
        public float[] ArmySpeed = Array.Empty<float>();

        private Passage[] _passage = Array.Empty<Passage>();
        private int _stamp = 1;
        private int[] _stamps = Array.Empty<int>();
        private float[] _readiness = Array.Empty<float>();
        // Whether the alert ladder is switched on, asked once a batch: 0 not asked, 1 on, 2 off.
        private int _ladder;
        private string _templateId;
        private float _templateSpeed;
        private IEnumerable<UnitTypeDefinition> _templates;

        // A column often marches under a single template. Overrides replace
        // UnitTypeCatalog.All, even when they change only one speed.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float TemplateSpeed(string templateId)
        {
            var templates = UnitTypeCatalog.All;
            if (ReferenceEquals(_templates, templates) && ReferenceEquals(_templateId, templateId))
                return _templateSpeed;
            _templateSpeed = UnitTypeCatalog.Get(templateId).Speed;
            _templateId = templateId;
            _templates = templates is UnitTypeDefinition[] { Length: > 0 } ? templates : null;
            return _templateSpeed;
        }

        /// <summary>Expire readiness and foreign passage decisions together before the next batch.</summary>
        public void Close(int nations)
        {
            _ladder = 0;
            _templates = null;
            _templateId = null;
            if (_stamps.Length < nations)
            {
                _passage = new Passage[nations];
                _owner = new Nation[nations];
                _totals = new Dictionary<string, float>[nations];
                _version = new int[nations];
                Recovery = new float[nations];
                Entrenchment = new float[nations];
                ArmySpeed = new float[nations];
                _stamps = new int[nations];
                _readiness = new float[nations];
                _stamp = 1;
                return;
            }
            if (_stamp == int.MaxValue)
            {
                Array.Clear(_stamps);
                Array.Clear(_passage);
                _stamp = 0;
            }
            _stamp++;
        }

        /// <summary>
        /// The country's row with modifiers as NationalModifiers would give them now;
        /// -1 for a formation whose country is not in the list, which asks the long way.
        /// </summary>
        public int Row(Campaign campaign, int nationId)
        {
            if ((uint)nationId >= (uint)_stamps.Length) return -1;
            var nation = campaign.NationById(nationId);
            if (nation is null) return -1;
            if (!ModifiersCurrent(nation, nationId))
            {
                Recovery[nationId] = NationalModifiers.Factor(nation, "organisation_recovery");
                Entrenchment[nationId] = NationalModifiers.Factor(nation, "entrenchment_speed");
                ArmySpeed[nationId] = NationalModifiers.Factor(nation, "army_speed");
                _owner[nationId] = nation;
                _totals[nationId] = nation.ModifierTotals;
                _version[nationId] = nation.ModifierTotalsVersion;
            }
            return nationId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool ModifiersCurrent(Nation nation, int id)
        {
            var totals = nation.ModifierTotals;
            if (totals is null || !ReferenceEquals(_totals[id], totals)) return false;
            if (!ReferenceEquals(_owner[id], nation) || _version[id] != nation.ModifierTotalsVersion) return false;
            return !System.Threading.Volatile.Read(ref nation.ModifierTotalsDirty);
        }

        // Between yields and orders a foreign country's access decision
        // depends on the guest, the controller and (for marching) the war.
        // Never reuse a permission across a command or a diagnostic callback.
        private struct Passage
        {
            public (int Stamp, ushort Host) ReturnKey;
            public (int Stamp, ushort Host, int War) MarchKey;
            public bool MustReturn, MayMarch;
        }

        public bool MustReturn(Campaign campaign, Army army, ushort host)
        {
            if ((uint)army.NationId >= (uint)_passage.Length || MarchProbe is not null)
                return MilitaryAccess.MustReturn(campaign, army);
            ref var row = ref _passage[army.NationId];
            var key = (_stamp, host);
            if (row.ReturnKey != key)
            {
                row.MustReturn = MilitaryAccess.MustReturn(campaign, army);
                row.ReturnKey = key;
            }
            return row.MustReturn;
        }

        public bool MayMarch(Campaign campaign, Army army, ushort host)
        {
            if ((uint)army.NationId >= (uint)_passage.Length || MarchProbe is not null)
                return Friendly(campaign, army, host);
            ref var row = ref _passage[army.NationId];
            var key = (_stamp, host, army.AssignedWarId);
            if (row.MarchKey != key)
            {
                row.MayMarch = Friendly(campaign, army, host);
                row.MarchKey = key;
            }
            return row.MayMarch;
        }

        private static bool Friendly(Campaign campaign, Army army, ushort host) =>
            WarCoalition.FriendlyController(campaign, WarCoalition.AssignedWar(campaign, army), army.NationId, host);

        /// <summary>The readiness multiplier of the country in this row, asked once a batch.</summary>
        public float Readiness(Campaign campaign, int row)
        {
            if (_stamps[row] != _stamp)
            {
                if (_ladder == 0) _ladder = DefconSystem.Enabled(campaign) ? 1 : 2;
                _readiness[row] = _ladder == 1 ? DefconSystem.ReadinessRecoveryWhenEnabled(campaign, row) : 1f;
                _stamps[row] = _stamp;
            }
            return _readiness[row];
        }
    }

    private static readonly ConditionalWeakTable<Campaign, NationFactors> StepFactors = new();

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>One step, with the same command boundaries as the smoothed campaign.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(MilitaryOperations))) yield break;
        if (campaign.FrontLines.Count > 0) OffensivePlanning.Tick(campaign);
        var step = new MarchStep(campaign);
        yield return 0;

        step.BeginMovement();
        while (step.AdvanceBatch()) yield return 0;
    }

    private static bool WeighReplacements(Campaign campaign, ScratchFloatMap weights)
    {
        weights.BeginPass(campaign.Nations.Count);
        bool requested = false;
        foreach (var army in CollectionsMarshal.AsSpan(campaign.Armies))
        {
            if (!CanTakeReplacements(army)) continue;
            requested = true;
            weights.Add(army.NationId, ReinforcementDoctrine.Weight(army.ReinforcementPriority));
        }
        return requested;
    }

    private struct MarchStep
    {
        private const int BatchSize = 256;
        private readonly Campaign _campaign;
        private readonly ProvinceTopology _map;
        private readonly NationFactors _factors;
        private readonly Defines _defines;
        private readonly bool _hasRequests;
        private float _scale;
        private bool _weirdRoute, _allowRest;
        private int _next;

        public MarchStep(Campaign campaign)
        {
            _campaign = campaign;
            _map = campaign.ProvinceMap;
            _factors = StepFactors.GetOrCreateValue(campaign);
            _defines = campaign.Defines;
            _hasRequests = WeighReplacements(campaign, _factors.ReinforcementWeights);
        }

        // Tick speed and the route override become fixed after the first pause.
        public void BeginMovement()
        {
            _scale = _campaign.TickScale;
            _weirdRoute = _campaign.Curse == WorldCurses.WeirdRoute;
            _allowRest = !_weirdRoute && _defines.OrganisationRecoveryPerDay >= 0f && _defines.EntrenchmentPerDay >= 0f;
        }

        public bool AdvanceBatch()
        {
            // The first pause is BEFORE formation 256, then before 512, etc.
            // Refresh the controllers on resume. Commands can also resize the
            // army list, so no span over that list survives a movement order.
            _factors.Close(_campaign.Nations.Count);
            var controls = _campaign.ProvinceController;
            var armies = _campaign.Armies;
            int stop = _next == 0 ? BatchSize - 1 : _next + BatchSize;
            for (int i = _next; i < armies.Count; i++)
            {
                if (i == stop)
                {
                    _next = i;
                    return true;
                }
                Visit(armies[i], controls);
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Visit(Army army, ushort[] controls)
        {
            army.LastReinforced = 0f;
            if (army.InBattle)
            {
                TendBattle(army);
                return;
            }

            var nation = _campaign.NationById(army.NationId);
            if (MustReturn(army, nation, controls))
            {
                MilitaryAccess.Provision(army);
                return;
            }
            if (CanRest(army)) return;

            int row = Reorganize(army, nation);
            if (army.CutOff) LogisticsSystem.HoldCauldron(_campaign, army);
            FollowOrders(army, nation, controls, row);
        }

        private void TendBattle(Army army)
        {
            if (army.Recovering > 0f) ReturnWounded(_campaign, army);
            if (army.CutOff) LogisticsSystem.HoldCauldron(_campaign, army);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MustReturn(Army army, Nation nation, ushort[] controls)
        {
            int province = army.ProvinceId;
            if (controls is null || (uint)province >= (uint)controls.Length) return false;
            ushort host = controls[province];
            if (host == 0) return false;
            if (nation is null || host == nation.MapIndex) return false;
            return ReturnFromHost(army, controls, host);
        }

        private bool ReturnFromHost(Army army, ushort[] controls, ushort host)
        {
            if (_weirdRoute || army.EmbarkedFleetId >= 0) return false;
            if (_map is null) return false;
            if (army.ProvinceId <= 0 || army.ProvinceId > _map.ProvinceCount) return false;
            // A replacement topology between yields may have a different host.
            if (!ReferenceEquals(_map, _campaign.ProvinceMap) || !ReferenceEquals(controls, _campaign.ProvinceController))
                return MilitaryAccess.MustReturn(_campaign, army);
            return _factors.MustReturn(_campaign, army, host);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool CanRest(Army army) =>
            _allowRest && army.AssignedWarId < 0 && army.Route.Count == 0 &&
            army.EmbarkedFleetId < 0 && army.PostBattleWaypoints.Count == 0 && FullyRecovered(army);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool FullyRecovered(Army army) =>
            !army.CutOff && army.Recovering <= 0f && army.Organisation >= 1f && army.Entrenchment >= 1f &&
            (!_hasRequests || !CanTakeReplacements(army));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Reorganize(Army army, Nation nation)
        {
            if (army.Recovering > 0f) ReturnWounded(_campaign, army);
            int row = -1;
            if (army.Organisation < 1f || army.CutOff || _defines.OrganisationRecoveryPerDay < 0f)
            {
                row = _factors.Row(_campaign, army.NationId);
                Recover(army, nation, row);
            }
            // Wounded may have filled the last gap since the weighting pass.
            if (CanTakeReplacements(army))
                Reinforce(nation, army, _factors.ReinforcementWeights.GetOrDefault(army.NationId, 1f));
            return row;
        }

        private void Recover(Army army, Nation nation, int row)
        {
            float recovery = _defines.OrganisationRecoveryPerDay * _scale *
                MilitaryDoctrine.Recovery(army.Stance) *
                M.Clamp(0.20f + army.SupplyLevel * 0.80f, 0.15f, 1f) *
                (row >= 0 ? _factors.Recovery[row] : NationalModifiers.Factor(nation, "organisation_recovery")) *
                (row >= 0 ? _factors.Readiness(_campaign, row)
                    : DefconSystem.ReadinessRecoveryMultiplier(_campaign, army.NationId));
            if (army.OrderKind == ArmyOrder.ReserveFront) recovery *= 1.25f;
            if (army.CutOff)
                recovery *= army.PocketStores > 0f ? _defines.PocketRecoveryWithStores : _defines.PocketRecoveryHungry;
            army.Organisation = M.Clamp01(army.Organisation + recovery);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void FollowOrders(Army army, Nation nation, ushort[] controls, int row)
        {
            if (army.PostBattleWaypoints.Count > 0)
            {
                // A regrouping formation cannot start its old route either.
                if (army.ReadyDay > _campaign.ElapsedDays) return;
                BattleMovementOrders.Resume(_campaign, army);
                _factors.Close(_campaign.Nations.Count);
                row = -1;
            }

            if (_map is null || army.Route.Count == 0) Hold(army, nation, row);
            else March(army, nation, row, controls ?? _map.ProvinceToNation);
        }

        private void Hold(Army army, Nation nation, int row)
        {
            if (army.InBattle) return;
            if (army.Entrenchment < 1f || _defines.EntrenchmentPerDay < 0f) DigIn(army, nation, row);
            if (!CanPlan(army)) return;
            if (army.Planning < 1f || _defines.PlanningGainPerDay < 0f)
                army.Planning = M.Clamp01(army.Planning + _defines.PlanningGainPerDay * _scale *
                    MilitaryDoctrine.Planning(army.Stance));
        }

        private void DigIn(Army army, Nation nation, int row)
        {
            if (row < 0) row = _factors.Row(_campaign, army.NationId);
            army.Entrenchment = M.Clamp01(army.Entrenchment + _defines.EntrenchmentPerDay * _scale *
                MilitaryDoctrine.Entrenchment(army.Stance) *
                (row >= 0 ? _factors.Entrenchment[row] : NationalModifiers.Factor(nation, "entrenchment_speed")));
        }

        private static bool CanPlan(Army army) =>
            army.AssignedWarId >= 0 && army.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead;

        private void March(Army army, Nation nation, int row, ushort[] controllers)
        {
            float speed = _factors.TemplateSpeed(army.TemplateId);
            int next = army.Route[0];
            if (!MayEnter(army, nation, next, controllers))
            {
                StepBlocked(army, nation, next, controllers);
                _factors.Close(_campaign.Nations.Count);
                return;
            }
            if (Warfare.WaitingToRejoin(_campaign, army, next)) return;
            if (_map.IsCrossingEnd(army.ProvinceId) &&
                LandCrossings.StepClosed(_campaign, army.NationId, army.ProvinceId, next)) return;

            Progress(army, nation, row, next, speed);
            if (army.MoveProgress < 1f) return;
            Arrive(army);
        }

        private bool MayEnter(Army army, Nation nation, int next, ushort[] controllers)
        {
            if (nation is null) return false;
            if (next <= 0 || next > _map.ProvinceCount) return false;
            ushort host = controllers[next];
            return host == nation.MapIndex || _factors.MayMarch(_campaign, army, host);
        }

        private void Progress(Army army, Nation nation, int row, int next, float speed)
        {
            var crossingStrength = _map.RiverCrossingStrength(army.ProvinceId, next);
            var riverMovement = M.Lerp(1f, _defines.RiverMovementMultiplier, crossingStrength) *
                LandCrossings.MarchMultiplier(_campaign, army.ProvinceId, next);
            var marchSupply = M.Clamp(army.SupplyLevel, _defines.MarchSupplyFloor, 1f);
            var cutOffSlow = army.CutOff && army.DaysCutOff > 3 ? (army.DaysCutOff >= 10 ? 0.20f : 0.35f) : 1f;
            var terrainSpeed = _map.TerrainAt(next).MovementSpeed;
            var redeploySpeed = StrategicRedeployment.DayOf(_campaign, army);
            if (row < 0) row = _factors.Row(_campaign, army.NationId);
            var nationSpeed = row >= 0 ? _factors.ArmySpeed[row] : NationalModifiers.Factor(nation, "army_speed");
            var roadSpeed = MovementPace.Roads(_campaign, next);
            var doctrineSpeed = MilitaryDoctrine.Movement(army.Stance, _defines);
            army.MoveProgress += _defines.MarchProgressPerDay * _scale * speed *
                doctrineSpeed * marchSupply * riverMovement * cutOffSlow *
                terrainSpeed * redeploySpeed * nationSpeed * roadSpeed;
            if (MarchProbe is { } probe && army.Id == MarchProbeArmyId)
                probe(_campaign, army,
                    $"spd={speed:R}|doc={doctrineSpeed:R}|" +
                    $"sup={marchSupply:R}|riv={riverMovement:R}|cut={cutOffSlow:R}|ter={terrainSpeed:R}|" +
                    $"red={redeploySpeed:R}|nat={nationSpeed:R}|road={roadSpeed:R}|mv={army.MoveProgress:R}");
        }

        private void Arrive(Army army)
        {
            army.MoveProgress -= 1f;
            army.ProvinceId = army.Route[0];
            army.Route.RemoveAt(0);
            if (army.PlannedRoute.Count > 0 && army.PlannedRoute[0] == army.ProvinceId)
                army.PlannedRoute.RemoveAt(0);
            army.OrderStepsCompleted++;
            army.StateMapIndex = _map.ProvinceToState[army.ProvinceId];
            (army.Latitude, army.Longitude) = _map.CenterOf(army.ProvinceId);
            army.Entrenchment *= _defines.EntrenchmentKeptMovingWithinOwnLines;
            army.Planning = M.Clamp01(army.Planning - _defines.PlanningLossPerProvince);
            if (army.Route.Count == 0) EndFriendlyLeg(army);
        }

        private static void EndFriendlyLeg(Army army)
        {
            // Retain a direct attack's hostile objective at its staging province.
            if (army.OrderKind == ArmyOrder.Manual || (army.DirectOrder && army.OrderProvinceId == army.ProvinceId))
            {
                army.OrderProvinceId = -1;
                army.OrderStateMapIndex = -1;
                army.DirectOrder = false;
                army.OrderKind = ArmyOrder.Manual;
                army.AssignedWarId = -1;
                army.PlanActive = false;
                army.PlannedRoute.Clear();
            }
            army.MoveProgress = 0f;
        }

        // A staging step can turn hostile after the order. A direct attack can
        // hand the step to combat while keeping the player's planned route.
        private void StepBlocked(Army army, Nation nation, int next, ushort[] controllers)
        {
            var war = CrossingWar(nation, next, controllers);
            if (army.DirectOrder && army.OrderProvinceId > 0 && war is not null)
            {
                army.Route.Clear();
                army.MoveProgress = 0f;
                army.OrderKind = ArmyOrder.Spearhead;
                army.AssignedWarId = war.Id;
                army.PlanActive = true;
                return;
            }

            new HaltArmyCommand { IssuerId = army.NationId, ArmyId = army.Id }.Apply(_campaign);
            army.Route.Clear();
            army.PlannedRoute.Clear();
            army.OrderProvinceId = -1;
            army.OrderStateMapIndex = -1;
            army.MoveProgress = 0f;
            army.LastMoveResult = ArmyMoveResult.RouteInterrupted;
            army.LastMoveResultDay = _campaign.ElapsedDays;
        }

        private StrategicWar CrossingWar(Nation nation, int next, ushort[] controllers)
        {
            if (next <= 0 || next > _map.ProvinceCount) return null;
            var blockingNation = _campaign.NationByMapIndex(controllers[next]);
            if (nation is null || blockingNation is null) return null;
            var openWars = Warfare.OpenWars(_campaign);
            for (int i = 0; i < openWars.Count; i++)
            {
                var war = openWars[i];
                if (!war.Ended && war.Opposes(nation.Id, blockingNation.Id)) return war;
            }
            return null;
        }
    }

    /// <summary>
    /// Walk the day's share of a formation's wounded back into its ranks. This is not the
    /// national replacement pipeline and is not rationed by it: these people are already
    /// in the division's own aid posts, so all it takes is that the division is being
    /// supplied at all. A formation cut off keeps its wounded and gets none of them back.
    /// </summary>
    private static void ReturnWounded(Campaign campaign, Army army)
    {
        if (army.Divisions <= 0f) return;
        if (army.SupplyLevel < campaign.Defines.WoundedReturnMinimumSupply)
        {
            // Untreated, they stop being wounded and start being losses - and on the war's
            // books they stop being wounded and start being dead.
            var died = army.Recovering * campaign.Defines.WoundedLostWhenUnsuppliedPerDay * campaign.TickScale;
            army.Recovering -= died;
            WarLosses.DiedOfWounds(WarLosses.WarOf(campaign, army), army.NationId, died);
            return;
        }
        var capacity = army.Divisions * MilitaryBootstrap.DivisionSize;
        var healed = MathF.Min(army.Recovering, army.Recovering * campaign.Defines.WoundedReturnPerDay * campaign.TickScale);
        var returning = MathF.Min(healed, MathF.Max(0f, capacity * (1f - army.Strength)));
        if (army.SowingLeave > 0)
            returning = MathF.Min(returning, army.MaxPersonnel - army.Personnel - army.SowingLeave);
        if (returning <= 0f) return;
        var admitted = JoinRanks(army, returning);
        if (admitted < returning)
        {
            // ServicePool counts loaned troops and their wounded against the lender.
            // Contractors have no national pool. A pocket cannot send anybody home.
            int owner = army.LentById >= 0 ? army.LentById : army.NationId;
            if (!army.CutOff && army.ContractUntilDay < 0 && campaign.NationById(owner) is { } nation)
                nation.ManpowerReserve += returning - admitted;
            else
                returning = admitted;
        }
        army.Recovering -= returning;
        army.Strength = M.Clamp01(army.Strength + admitted / MathF.Max(1f, capacity));
    }

    // Combat strength uses division equivalents. A formation's actual establishment
    // can differ, and older saves may already have more people than it can take.
    private static float JoinRanks(Army army, float available)
    {
        if (army.Personnel >= army.MaxPersonnel) return 0f;
        int room = army.MaxPersonnel - army.Personnel;
        if (available >= room)
        {
            army.Personnel = army.MaxPersonnel;
            return room;
        }
        army.Personnel += (int)MathF.Round(available);
        return available;
    }

    /// <summary>
    /// Whether a formation is in a state to receive replacements at all. The weighting and
    /// the payout have to agree on this, or capacity is allotted where it cannot be spent.
    /// A formation in a pocket takes none: it may be fed from the stores where it stands
    /// (StrandedGarrisons), which keeps its supply up, but no draft reaches it through the ring.
    /// </summary>
    private static bool CanTakeReplacements(Army army) =>
        army.Strength < 0.9999f && !army.InBattle && !army.CutOff && army.Divisions > 0f && army.SupplyLevel >= 0.22f &&
        (army.SowingLeave == 0 || army.ReplacementRoom >= 1f);

    private static void Reinforce(Nation nation, Army army, float totalWeight)
    {
        if (nation is null) return;
        if (nation.ManpowerReserve < 1f || nation.ReinforcementCapacity < 1f) return;
        var capacity = army.Divisions * MilitaryBootstrap.DivisionSize;
        var need = capacity * (1f - army.Strength);
        if (army.SowingLeave > 0) need = MathF.Min(need, MathF.Floor(army.ReplacementRoom));
        var dailyShare = nation.ReinforcementCapacity * ReinforcementDoctrine.Weight(army.ReinforcementPriority) /
                         MathF.Max(0.1f, totalWeight);
        // Men are not equipment. A division refills with people, rifles, shells and boots,
        // and only the people half of that comes out of the manpower reserve: the rest
        // comes out of the arms on the national market. A country that makes none and buys
        // none still sends men - at half the rate of a supplied one, which is a shortage a
        // war industry can answer and a country can survive, where a fifth was not: the
        // front it bought was one that churned its own orders, and the divisions walked
        // about it more than they held it.
        var arms = nation.Market.TryGetValue(Commodity.Arms, out var armsQuote) ? armsQuote.Satisfaction : 1f;
        var equipment = 0.50f + 0.50f * M.Clamp01(arms);
        var people = MathF.Min(need, MathF.Min(nation.ManpowerReserve,
            dailyShare * M.Clamp(army.SupplyLevel, 0.15f, 1f) * equipment));
        if (people <= 0f) return;
        army.Strength = M.Clamp01(army.Strength + people /
            MathF.Max(1f, capacity));
        // Preserve the work rate, but charge only for replacements that fit.
        people = JoinRanks(army, people);
        army.Cohesion = M.Clamp01(army.Cohesion + people / MathF.Max(1f, army.MaxPersonnel) * 0.08f);
        army.LastReinforced = people;
        nation.ManpowerReserve -= people;
        nation.ReinforcedLastWeek += people;
    }
}
