using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    /// <summary>
    /// One campaign's memory of the weekly diplomacy pass. A second campaign in the same
    /// process has its own: the stamp is not saved and is not part of the world.
    /// </summary>
    internal sealed class WeeklyScanMemory
    {
        internal int Walks;
        internal readonly Dictionary<long, WeeklyStamp> Stamps = new(PairKeyComparer.Instance);
    }

    internal struct WeeklyStamp
    {
        internal bool Borders;
        internal float Opinion;
        internal DiplomaticStance Stance;
        internal float Politics;
        internal float Identity;
        internal float Social;
        internal float Claims;
        internal float Geopolitics;
        internal float Sway;
    }

    static readonly ConditionalWeakTable<Campaign, WeeklyScanMemory> WeeklyScans = new();

    static WeeklyScanMemory WeeklyScanOf(Campaign campaign) =>
        WeeklyScans.GetValue(campaign, static _ => new WeeklyScanMemory());

    internal static int WeeklyPairWalks(Campaign campaign) =>
        campaign is not null && WeeklyScans.TryGetValue(campaign, out var memory) ? memory.Walks : 0;

    static long WeeklyPairKey(int a, int b)
    {
        var low = a < b ? a : b;
        var high = a < b ? b : a;
        return ((long)low << 32) | (uint)high;
    }

    /// <summary>
    /// The border, opinion and stance recorded at the last walk of this pair. A pair that
    /// has never been walked does not match.
    /// </summary>
    internal static bool SameWeeklyPair(Campaign campaign, int a, int b, bool borders, float opinion, DiplomaticStance stance)
    {
        if (campaign is null || !WeeklyScans.TryGetValue(campaign, out var memory)) return false;
        return memory.Stamps.TryGetValue(WeeklyPairKey(a, b), out var stamp) &&
               stamp.Borders == borders && stamp.Opinion == opinion && stamp.Stance == stance;
    }

    /// <summary>
    /// The weekly opinion pass for one pair. Returns true when the pair was walked.
    /// </summary>
    internal static bool ReviewWeeklyPair(Campaign campaign, Nation nation, Nation other, bool borders,
        float myStrength, bool identityOn, out DiplomaticRelation relation) =>
        ReviewWeeklyPair(campaign, WeeklyScanOf(campaign), nation, other, borders, myStrength, identityOn, out relation);

    internal struct WeeklyPairPrecheck
    {
        internal DiplomaticRelation Peeked;
        internal bool Awake;
        internal bool Borders;
        internal bool Unchanged;
        internal bool HasComputed;
        internal bool Faith;
        internal bool AssessmentDue;
        internal bool SkipFriendly;
        internal float Strength;
        internal float Fear;
        internal bool HasAdditives;
        internal float Politics;
        internal float Identity;
        internal float Social;
        internal float Claims;
        internal float Geopolitics;
    }

    internal static WeeklyPairPrecheck PrecheckWeeklyPair(Campaign campaign, WeeklyScanMemory memory,
        Nation nation, Nation other, bool borders, float myStrength, bool identityOn) =>
        PrecheckWeeklyPair(campaign, memory, nation, other, borders, myStrength, identityOn,
            campaign?.FeatureEnabled("intelligence") ?? false, -1);

    internal static WeeklyPairPrecheck PrecheckWeeklyPair(Campaign campaign, WeeklyScanMemory memory,
        Nation nation, Nation other, bool borders, float myStrength, bool identityOn,
        bool intelligenceOn, int standingMultiMask, DiplomaticLodSnapshot lod = null,
        int workerCadenceWeeks = 0)
    {
        var result = new WeeklyPairPrecheck { Borders = borders };
        var review = new WeeklyReview(campaign, nation, other, myStrength, identityOn);
        if (!review.Valid)
        {
            result.Unchanged = true;
            return result;
        }

        var relation = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id, out var awake);
        result.Peeked = relation;
        result.Awake = awake;
        bool due = IsPairDueThisCycle(campaign, nation, other, relation, bordersKnown: true, borders,
            respectStatecraftCalmCadence: lod is not null || TablesOf(campaign).InStatecraftTick,
            lodSnapshot: lod, workerCadenceWeeks: workerCadenceWeeks);
        if (!due)
        {
            result.Unchanged = true;
            result.SkipFriendly = WorkerCanDefer(campaign, relation, workerCadenceWeeks);
            return result;
        }

        if (!review.Matches(memory, relation, borders, out var stamp)) return result;
        result.Unchanged = relation.Stance == DiplomaticStance.AtWar ||
            !review.WouldWrite(stamp, intelligenceOn, standingMultiMask, ref result);
        // Any dirty pair is checked live after the worker batch joins.
        if (result.Unchanged && WorkerCanDefer(campaign, relation, workerCadenceWeeks))
            result.SkipFriendly = !review.Pair.FriendlyMoveCanWrite(relation, borders);
        return result;
    }

    private static bool WorkerCanDefer(Campaign campaign, DiplomaticRelation relation, int cadence) =>
        cadence > 0 && relation is { Stance: not DiplomaticStance.AtWar } &&
        relation.Opinion >= campaign.Defines.AiFriendshipThreshold;

    internal static bool CommitWeeklyPair(Campaign campaign, WeeklyScanMemory memory, Nation nation, Nation other,
        float myStrength, bool identityOn, in WeeklyPairPrecheck pre, out DiplomaticRelation relation)
    {
        relation = null;
        var review = new WeeklyReview(campaign, nation, other, myStrength, identityOn);
        if (!review.Valid) return false;
        if (pre.Unchanged)
        {
            relation = pre.Peeked;
            return false;
        }

        relation = pre.Awake ? pre.Peeked : CampaignDiplomacy.Get(campaign, nation.Id, other.Id);
        if (relation is null) return false;
        var stamp = relation.Stance == DiplomaticStance.AtWar
            ? review.Additives(relation)
            : review.Update(relation, pre);
        stamp.Borders = pre.Borders;
        stamp.Opinion = relation.Opinion;
        stamp.Stance = relation.Stance;
        stamp.Sway = ForeignSway.OpinionTerm(relation);
        memory.Stamps[WeeklyPairKey(nation.Id, other.Id)] = stamp;
        memory.Walks++;
        return true;
    }

    internal static bool ReviewWeeklyPair(Campaign campaign, WeeklyScanMemory memory, Nation nation, Nation other, bool borders,
        float myStrength, bool identityOn, out DiplomaticRelation relation)
    {
        var pre = PrecheckWeeklyPair(campaign, memory, nation, other, borders, myStrength, identityOn);
        return CommitWeeklyPair(campaign, memory, nation, other, myStrength, identityOn, pre, out relation);
    }

    // A worker can check the pair without refreshing intelligence. Only
    // the serial commit can change the assessment or the relation.
    private readonly record struct WeeklyReview(Campaign World, Nation Actor, Nation Partner,
        float MyStrength, bool IdentityOn)
    {
        internal DiplomaticPair Pair => new(World, Actor, Partner);
        internal bool Valid => Pair.Valid;

        internal bool Matches(WeeklyScanMemory memory, DiplomaticRelation relation, bool borders,
            out WeeklyStamp stamp)
        {
            stamp = default;
            if (relation is null || memory is null) return false;
            if (!memory.Stamps.TryGetValue(WeeklyPairKey(Actor.Id, Partner.Id), out stamp)) return false;
            return stamp.Borders == borders && stamp.Opinion == relation.Opinion && stamp.Stance == relation.Stance;
        }

        internal bool WouldWrite(in WeeklyStamp stamp, bool intelligenceOn,
            int multiMask, ref WeeklyPairPrecheck pre)
        {
            var relation = pre.Peeked;
            int day = World.ElapsedDays;
            if (relation.Stance == DiplomaticStance.Truce && day >= relation.TruceUntil) return true;
            bool faith = ShareFaith();
            bool assess = WeeklyAssessmentDue(World, Actor, Partner, intelligenceOn);
            var held = WeeklyReasons.Read(relation, day);
            if (held.StandingChanged(relation, pre.Borders, faith, multiMask)) return true;

            pre.Faith = faith;
            pre.HasComputed = true;
            pre.AssessmentDue = assess;
            if (assess) return true;
            (pre.Strength, pre.Fear) = Fear(relation, pre.Borders, refresh: false);
            if (held.FearChanged(pre.Strength, pre.Fear, multiMask)) return true;
            if (held.TimeSensitive || stamp.Sway != ForeignSway.OpinionTerm(relation)) return true;
            return AdditivesChanged(stamp, Additives(relation));
        }

        private bool ShareFaith() => IdentityOn && StateIdentity.ShareDeclaredFaith(Actor, Partner);

        private (float Strength, float Fear) Fear(DiplomaticRelation relation, bool borders, bool refresh)
        {
            float strength = CampaignIntel.EstimatedStrength(World, Actor.Id, Partner, refreshAssessment: refresh) /
                MyStrength;
            float reach = borders ? 1f : OpinionWitnesses.FearReach(World, Actor, Partner);
            if (relation.Stance == DiplomaticStance.Allied) reach *= 0.25f;
            return (strength, M.Clamp(strength - 1f, 0f, 2f) * reach);
        }

        internal WeeklyStamp Update(DiplomaticRelation relation, in WeeklyPairPrecheck pre)
        {
            var held = WeeklyReasons.Read(relation);
            held.ApplyBorderAndAlliance(World, relation, pre.Borders);
            held.ApplyFaith(World, relation, pre.HasComputed ? pre.Faith : ShareFaith());
            var assessment = pre.HasComputed && !pre.AssessmentDue
                ? (pre.Strength, pre.Fear)
                : Fear(relation, pre.Borders, refresh: true);
            held.ApplyFear(World, relation, pre, assessment);
            var resolved = Settle(relation, pre);
            CampaignDiplomacy.RefreshExpiredTruce(World, relation);
            return resolved;
        }

        private WeeklyStamp Settle(DiplomaticRelation relation, in WeeklyPairPrecheck pre)
        {
            bool explain = Actor.IsHuman || Partner.IsHuman;
            if (!explain && pre.HasAdditives)
            {
                OpinionSystem.SettleWithAdditives(World, relation, pre.Politics, pre.Identity, pre.Social,
                    pre.Claims, pre.Geopolitics);
                return new WeeklyStamp
                {
                    Politics = pre.Politics, Identity = pre.Identity, Social = pre.Social,
                    Claims = pre.Claims, Geopolitics = pre.Geopolitics
                };
            }
            WeeklyStamp result = default;
            OpinionSystem.Settle(World, relation, explain, out result.Politics, out result.Identity,
                out result.Social, out result.Claims, out result.Geopolitics);
            return result;
        }

        internal WeeklyStamp Additives(DiplomaticRelation relation)
        {
            var left = relation.A == Actor.Id ? Actor :
                relation.A == Partner.Id ? Partner : World.NationById(relation.A);
            var right = relation.B == Partner.Id ? Partner :
                relation.B == Actor.Id ? Actor : World.NationById(relation.B);
            var result = new WeeklyStamp
            {
                Politics = PoliticsCore.Affinity(World, left, right),
                Identity = StateIdentity.Affinity(World, left, right),
                Social = SocialMemory.OpinionEffect(World, left, right)
            };
            OpinionSystem.StandingClaimAndCycle(World, left, right, out result.Claims, out result.Geopolitics);
            return result;
        }

        private static bool AdditivesChanged(in WeeklyStamp previous, in WeeklyStamp next) =>
            previous.Politics != next.Politics || previous.Identity != next.Identity ||
            previous.Social != next.Social || previous.Claims != next.Claims ||
            previous.Geopolitics != next.Geopolitics;
    }

    static bool WeeklyAssessmentDue(Campaign campaign, Nation viewer, Nation target, bool intelligenceOn)
    {
        if (viewer is null || target is null || CampaignIntel.CanInspect(viewer.Id, target.Id)) return false;
        var network = intelligenceOn ? viewer.IntelNetworks.GetValueOrDefault(target.Id) : 0f;
        if (network >= campaign.Defines.IntelInspectStrength) return false;
        var every = System.Math.Max(1, campaign.Defines.IntelAssessmentDays);
        return target.AssessedDay < 0 || campaign.ElapsedDays < target.AssessedDay ||
               campaign.ElapsedDays - target.AssessedDay >= every;
    }
}
