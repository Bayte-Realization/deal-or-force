using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;
using Native = DealOrForce.Simulation.Kernels.NativeDiplomacyKernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    private sealed class CirclePrecheckScratch
    {
        public Native.AiDipPrecheckPair[] Pairs = new Native.AiDipPrecheckPair[128];
        public Native.AiDipPrecheckOut[] Outputs = new Native.AiDipPrecheckOut[128];
        public int[] OrigIndices = new int[128];

        public void EnsureCapacity(int needed)
        {
            if (needed <= Pairs.Length) return;
            var cap = Pairs.Length * 2;
            if (cap < needed) cap = needed;
            Pairs = new Native.AiDipPrecheckPair[cap];
            Outputs = new Native.AiDipPrecheckOut[cap];
            OrigIndices = new int[cap];
        }
    }

    [ThreadStatic]
    private static CirclePrecheckScratch _circlePrecheckScratch;

    internal readonly record struct CircleContext(Campaign World, WeeklyScanMemory Memory,
        WeeklyPolicy Rules, DiplomaticLodSnapshot Lod)
    {
        internal AiDiplomacyScanTable Scan { get; init; }
    }

    internal readonly record struct CircleActor(Nation Country, IReadOnlyCollection<int> Neighbours,
        float Strength, int Cadence)
    {
        internal bool Borders(int mapIndex) =>
            Neighbours is HashSet<int> set ? set.Contains(mapIndex) : Neighbours.Contains(mapIndex);
    }

    /// <summary>Commit sees one result per original entry, including skipped
    /// and managed-only pairs. Only due non-war pairs need the native scorer.</summary>
    internal static void PrecheckWeeklyCircleBatch(in CircleContext context, in CircleActor actor,
        List<Nation> circle, Span<WeeklyPairPrecheck> output)
    {
        if (circle.Count == 0) return;
        var batch = new CircleBatch(context, actor, CollectionsMarshal.AsSpan(circle), output);
        batch.Review();
    }

    private ref struct CircleBatch
    {
        private readonly CircleContext _context;
        private readonly CircleActor _actor;
        private readonly ReadOnlySpan<Nation> _circle;
        private readonly Span<WeeklyPairPrecheck> _output;
        private readonly bool _respectCalm;
        private readonly TerritorialDisputeIndex _disputes;
        private readonly bool _useDisputes;
        private readonly bool _hasImages;
        private readonly bool _hasNetworks;
        private CirclePrecheckScratch _scratch;
        private int _count;
        private bool _checkFriendly;

        private Campaign World => _context.World;
        private AiDiplomacyScanTable Scan => _context.Scan;
        private Nation Actor => _actor.Country;

        internal CircleBatch(in CircleContext context, in CircleActor actor, ReadOnlySpan<Nation> circle,
            Span<WeeklyPairPrecheck> output)
        {
            _context = context;
            _actor = actor;
            _circle = circle;
            _output = output;
            if (context.Scan?.CanScore(actor.Country.Id) != true) return;
            _scratch = _circlePrecheckScratch ??= new CirclePrecheckScratch();
            _scratch.EnsureCapacity(circle.Length);
            _respectCalm = context.Lod is not null || TablesOf(context.World).InStatecraftTick;
            _disputes = context.World.Caches.TerritorialDisputes;
            _useDisputes = _disputes.IsActiveFor(context.World);
            _hasImages = context.Scan.ImagesOn && actor.Country.PublicImages.Count > 0;
            _hasNetworks = context.Rules.IntelligenceOn && actor.Country.IntelNetworks.Count > 0;
        }

        internal void Review()
        {
            long start = KernelTelemetry.Begin();
            for (int i = 0; i < _circle.Length; i++)
            {
                var partner = _circle[i];
                if (partner is null || partner.Id == Actor.Id)
                    _output[i] = new WeeklyPairPrecheck { Unchanged = true };
                else if (_scratch is null)
                    _output[i] = Single(partner, _actor.Borders(partner.MapIndex));
                else
                    Select(i, partner);
            }
            if (_scratch is null) return;
            KernelTelemetry.EndPack(KernelId.DipAiPrecheck, start);
            if (_count == 0) return;
            if (TryScore()) Apply();
            else Replay();
        }

        private WeeklyPairPrecheck Single(Nation partner, bool borders) =>
            PrecheckWeeklyPair(World, _context.Memory, Actor, partner, borders, _actor.Strength,
                _context.Rules.IdentityOn, _context.Rules.IntelligenceOn, _context.Rules.StandingMultiMask,
                _context.Lod, _actor.Cadence);

        private void Select(int index, Nation partner)
        {
            bool borders = _actor.Borders(partner.MapIndex);
            var relation = CampaignDiplomacy.Peek(World, Actor.Id, partner.Id, out bool awake);
            ref var output = ref _output[index];
            output = new WeeklyPairPrecheck { Peeked = relation, Awake = awake, Borders = borders };
            if (!IsPairDueThisCycle(World, Actor, partner, relation, true, borders,
                    _respectCalm, _context.Lod, _actor.Cadence))
            {
                output.Unchanged = true;
                output.SkipFriendly = WorkerCanDefer(World, relation, _actor.Cadence);
                return;
            }

            var review = new WeeklyReview(World, Actor, partner, _actor.Strength, _context.Rules.IdentityOn);
            bool matches = review.Matches(_context.Memory, relation, borders, out var stamp);
            if (relation is { Stance: DiplomaticStance.AtWar })
            {
                output.Unchanged = matches;
                return;
            }
            if (!Scan.CanScore(partner.Id))
            {
                output = Single(partner, borders);
                return;
            }
            _scratch.OrigIndices[_count] = index;
            _scratch.Pairs[_count++] = Pack(partner, output, stamp, matches);
        }

        private Native.AiDipPrecheckPair Pack(Nation partner, in WeeklyPairPrecheck output,
            in WeeklyStamp stamp, bool matches)
        {
            var row = new Native.AiDipPrecheckPair
            {
                OtherId = (uint)partner.Id, PairFlags = RelationFlags(output),
                OtherAssessedDay = partner.AssessedDay, OtherAssessedStrength = partner.AssessedStrength,
                IntelNetwork = _hasNetworks ? Actor.IntelNetworks.GetValueOrDefault(partner.Id) : 0f,
                Opinion = output.Peeked?.Opinion ?? 0f,
                StampPolitics = stamp.Politics, StampIdentity = stamp.Identity, StampSocial = stamp.Social,
                StampClaims = stamp.Claims, StampGeopolitics = stamp.Geopolitics
            };
            if (matches) PackStanding(output.Peeked, stamp.Sway, ref row);

            bool additives = !Actor.IsHuman && !partner.IsHuman;
            if (additives) row.PairFlags |= Native.AiDipPfWantAdditives;
            if (matches || additives) PackAdditives(partner, ref row);
            return row;
        }

        private readonly uint RelationFlags(in WeeklyPairPrecheck output)
        {
            uint flags = output.Borders ? Native.AiDipPfBorders : 0u;
            if (output.Awake) flags |= Native.AiDipPfAwake;
            if (output.Peeked is not { } relation) return flags;
            flags |= Native.AiDipPfHasRelation;
            if (relation.Stance == DiplomaticStance.Allied) flags |= Native.AiDipPfIsAllied;
            if (relation.Stance == DiplomaticStance.Truce && _context.World.ElapsedDays >= relation.TruceUntil)
                flags |= Native.AiDipPfTruceExpired;
            return flags;
        }

        private void PackStanding(DiplomaticRelation relation, float sway, ref Native.AiDipPrecheckPair row)
        {
            row.PairFlags |= Native.AiDipPfStampMatches;
            var held = WeeklyReasons.Read(relation, World.ElapsedDays);
            row.HeldBorderScale = Scale(held.Border, Native.AiDipPfHeldBorder, ref row.PairFlags);
            row.HeldAllianceScale = Scale(held.Alliance, Native.AiDipPfHeldAlliance, ref row.PairFlags);
            row.HeldFaithScale = Scale(held.Faith, Native.AiDipPfHeldFaith, ref row.PairFlags);
            row.HeldFearScale = Scale(held.Fear, Native.AiDipPfHeldFear, ref row.PairFlags);
            if (held.TimeSensitive) row.PairFlags |= Native.AiDipPfAnyDecayExpiry;
            if (sway != ForeignSway.OpinionTerm(relation)) row.PairFlags |= Native.AiDipPfSwayChanged;
            if (WorkerCanDefer(World, relation, _actor.Cadence))
                PackFriendly(relation, (int)row.OtherId, ref row);
        }

        private static float Scale(OpinionReason reason, uint bit, ref uint flags)
        {
            if (reason is null) return 0f;
            flags |= bit;
            return reason.Scale;
        }

        private void PackFriendly(DiplomaticRelation relation, int partner, ref Native.AiDipPrecheckPair row)
        {
            _checkFriendly = true;
            row.PairFlags |= Native.AiDipPfCheckFriendly;
            // Non-negative opinions always pass the native predicate.
            if (relation.Opinion >= 0f) return;
            if (relation.EmbargoBy(Actor.Id)) row.PairFlags |= Native.AiDipPfEmbargoByUs;
            if (DiplomaticOutreach.Of(relation, Actor.Id) is not null) row.PairFlags |= Native.AiDipPfHasMission;
            if (Actor.TradePartners.Count > 0) row.TradeDep = Actor.TradeDependenceOn(partner);
        }

        private void PackAdditives(Nation partner, ref Native.AiDipPrecheckPair row)
        {
            if (_hasImages) row.EsteemAb = SocialMemory.EsteemOf(Actor, partner);
            if (Scan.ImagesOn && partner.PublicImages.Count > 0) row.EsteemBa = SocialMemory.EsteemOf(partner, Actor);
            var (left, right) = Actor.Id < partner.Id ? (Actor, partner) : (partner, Actor);
            OpinionSystem.ClaimTerms(World, left, right, _disputes, _useDisputes,
                out row.ClaimLeft, out row.ClaimRight, out row.ClaimBonus);
        }

        private bool TryScore()
        {
            var actor = new Native.AiDipActor
            {
                ActorId = (uint)Actor.Id, MyStrength = _actor.Strength,
                Sociability = _checkFriendly ? AiStrategyCatalog.Of(World, Actor).Sociability : 1f,
                Treasury = Actor.Treasury, PoliticalPoints = Actor.PoliticalPoints,
            };
            return Native.TryNativeAiPrecheckBatch(in Scan.Policy, in actor,
                Scan.Countries.AsSpan(0, Scan.Slots), _scratch.Pairs.AsSpan(0, _count),
                _scratch.Outputs.AsSpan(0, _count));
        }

        private void Replay()
        {
            for (int i = 0; i < _count; i++)
            {
                int index = _scratch.OrigIndices[i];
                _output[index] = Single(_circle[index], _output[index].Borders);
            }
        }

        private void Apply()
        {
            var timer = KernelTelemetry.Begin();
            for (int i = 0; i < _count; i++)
            {
                ref readonly var result = ref _scratch.Outputs[i];
                ref var slot = ref _output[_scratch.OrigIndices[i]];
                uint flags = result.OutFlags;
                slot.Unchanged = (flags & Native.AiDipOutUnchanged) != 0;
                slot.Faith = (flags & Native.AiDipOutFaith) != 0;
                slot.AssessmentDue = (flags & Native.AiDipOutAssessmentDue) != 0;
                slot.SkipFriendly = (flags & Native.AiDipOutSkipFriendly) != 0;
                slot.HasComputed = (flags & Native.AiDipOutHasComputed) != 0;
                slot.Strength = result.Strength;
                slot.Fear = result.Fear;
                slot.HasAdditives = (flags & Native.AiDipOutHasAdditives) != 0;
                slot.Politics = result.Politics;
                slot.Identity = result.Identity;
                slot.Social = result.Social;
                slot.Claims = result.Claims;
                slot.Geopolitics = result.Geopolitics;
            }
            KernelTelemetry.EndApply(KernelId.DipAiPrecheck, timer);
        }
    }
}
