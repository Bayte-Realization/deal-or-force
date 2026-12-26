using System;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    private static readonly StandingReason BorderReason = new("shared_border", 1);
    private static readonly StandingReason AllianceReason = new("alliance", 2);
    private static readonly StandingReason FaithReason = new("shared_state_faith", 4);
    private static readonly StandingReason FearReason = new("fear_of_strength", 8);

    internal static int ComputeStandingMultiMask() =>
        BorderReason.StackBit | AllianceReason.StackBit | FaithReason.StackBit | FearReason.StackBit;

    // A mod can make a standing condition stack. Re-read the catalog when
    // no worker snapshot of those four declarations has been prepared.
    private readonly record struct StandingReason(string Id, int Bit)
    {
        internal int StackBit => OpinionCatalog.TryFind(Id, out var item) && item.MaxStacks > 1 ? Bit : 0;

        internal bool Is(string id) => string.Equals(Id, id, StringComparison.OrdinalIgnoreCase);

        internal bool Changes(OpinionReason held, bool present, int mask, float scale = 1f)
        {
            if (!present) return held is not null;
            if (held is null || held.Scale != scale) return true;
            return mask < 0 ? StackBit != 0 : (mask & Bit) != 0;
        }

        internal void Set(Campaign campaign, DiplomaticRelation relation, OpinionReason held, bool present)
        {
            if (present) OpinionSystem.RememberStanding(campaign, relation, Id, 1f, held);
            else if (held is not null) OpinionSystem.Forget(campaign, relation, Id, settle: false);
        }
    }

    private struct WeeklyReasons
    {
        internal OpinionReason Border, Alliance, Faith, Fear;
        internal bool TimeSensitive;

        // Both the native precheck and its managed counterpart take the
        // first reason of each kind. Commit reads the current list again.
        internal static WeeklyReasons Read(DiplomaticRelation relation, int? day = null)
        {
            WeeklyReasons held = default;
            var reasons = relation.Reasons;
            // A reverse walk leaves the earliest duplicate in each slot.
            for (int i = reasons.Count - 1; i >= 0; i--)
            {
                var reason = reasons[i];
                held.ReadStanding(reason);
                if (day.HasValue && !held.TimeSensitive)
                    held.TimeSensitive = ChangesWithTime(reason, day.Value);
            }
            return held;
        }

        private void ReadStanding(OpinionReason reason)
        {
            string id = reason.Id;
            if (BorderReason.Is(id)) Border = reason;
            else if (AllianceReason.Is(id)) Alliance = reason;
            else if (FaithReason.Is(id)) Faith = reason;
            else if (FearReason.Is(id)) Fear = reason;
        }

        private static bool ChangesWithTime(OpinionReason reason, int day)
        {
            if (reason.ExpiresDay <= 0 || !OpinionCatalog.TryFind(reason.Id, out var definition)) return false;
            return reason.ExpiresDay <= day || definition is { Decays: true, Days: > 0 };
        }

        internal readonly bool StandingChanged(DiplomaticRelation relation, bool borders, bool faith, int mask) =>
            BorderReason.Changes(Border, borders, mask) ||
            AllianceReason.Changes(Alliance, relation.Stance == DiplomaticStance.Allied, mask) ||
            FaithReason.Changes(Faith, faith, mask);

        internal readonly bool FearChanged(float strength, float fear, int mask) =>
            fear > 0.05f ? FearReason.Changes(Fear, true, mask, fear) : strength >= 0.95f && Fear is not null;

        internal readonly void ApplyBorderAndAlliance(Campaign world, DiplomaticRelation relation, bool borders)
        {
            BorderReason.Set(world, relation, Border, borders);
            AllianceReason.Set(world, relation, Alliance, relation.Stance == DiplomaticStance.Allied);
        }

        internal readonly void ApplyFaith(Campaign world, DiplomaticRelation relation, bool faith) =>
            FaithReason.Set(world, relation, Faith, faith);

        internal readonly void ApplyFear(Campaign world, DiplomaticRelation relation,
            in WeeklyPairPrecheck pre, (float Strength, float Fear) assessment)
        {
            var (strength, fear) = assessment;
            bool tooDistant = !pre.Borders && !pre.Awake && fear < 0.25f;
            if (fear > 0.05f && !tooDistant)
            {
                OpinionSystem.RememberStanding(world, relation, FearReason.Id, fear, Fear);
                return;
            }
            if (Fear is null) return;
            if (strength >= 0.95f || tooDistant)
                OpinionSystem.Forget(world, relation, FearReason.Id, settle: false);
        }
    }
}
