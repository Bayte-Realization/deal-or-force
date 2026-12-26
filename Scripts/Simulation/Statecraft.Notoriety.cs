using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class Statecraft
{
    internal const int NotorietySlice = 512;
    private static readonly ConditionalWeakTable<Campaign, NotorietyReview> NotorietyReviews = new();

    // Existing relations only. A country nobody has dealt with has no opinion
    // to revise. The first country wins a tie in notoriety, as in old saves.
    internal readonly record struct Witness(DiplomaticRelation Relation, Nation Actor, Nation Observer, float Notoriety)
    {
        internal void Apply(Campaign world, InternationalOrganizations.DefenceView defence)
        {
            if (Notoriety < 8f)
            {
                OpinionSystem.Forget(world, Relation, "notoriety");
                return;
            }
            float concern = OpinionWitnesses.Concern(world, Observer, Actor, null, 0f, Relation, defence);
            float scale = M.Clamp(Notoriety / 60f, 0.1f, 1.5f) * MathF.Min(1f, concern);
            if (scale < world.Defines.WitnessThreshold) OpinionSystem.Forget(world, Relation, "notoriety");
            else OpinionSystem.Remember(world, Relation, "notoriety", scale);
        }
    }

    private sealed class NotorietyReview(Campaign world)
    {
        private bool[] _notorious = Array.Empty<bool>();
        private bool _any;
        private int _week;
        private Witness[] _due;
        private int _count;
        private NativeOpinionReview.Notoriety _projection;

        // Membership in this week's review is fixed before the first yield.
        // On resumption, re-read each country's actual standing and treaties.
        private void ResetMembership()
        {
            int largest = 0;
            foreach (var n in world.Nations)
                if (n.Id > largest && n.Id < 1_048_576) largest = n.Id;
            if (_notorious.Length <= largest) _notorious = new bool[Math.Max(largest + 64, 512)];
            else Array.Clear(_notorious, 0, largest + 1);
        }

        internal void Begin()
        {
            ResetMembership();
            _any = false;
            foreach (var n in world.Nations)
            {
                if (!(n.Notoriety >= 8f) || (uint)n.Id >= (uint)_notorious.Length) continue;
                _notorious[n.Id] = true;
                _any = true;
            }
            _week = Math.Max(0, world.ElapsedDays / 7);
            _count = 0;
        }

        internal InternationalOrganizations.DefenceView Defence() =>
            _any ? new InternationalOrganizations.DefenceView(world) : default;

        private bool Listed(int id) => (uint)id < (uint)_notorious.Length && _notorious[id];

        private bool InReview(DiplomaticRelation relation) =>
            _any && (Listed(relation.A) || Listed(relation.B));

        internal void Consider(DiplomaticRelation relation, AiStatecraft.DiplomaticLodSnapshot lod)
        {
            bool listed = InReview(relation);
            if (!listed && !Held(relation)) return;
            var a = world.NationById(relation.A);
            var b = world.NationById(relation.B);
            if (a is null || b is null) return;
            if (listed && !Due(a, b, relation, lod)) return;
            Enqueue(relation, a, b, listed);
        }

        private void Enqueue(DiplomaticRelation relation, Nation a, Nation b, bool listed)
        {
            float worst = listed ? MathF.Max(a.Notoriety, b.Notoriety) : 0f;
            _due ??= new Witness[NotorietySlice];
            _due[_count++] = a.Notoriety >= b.Notoriety
                ? new Witness(relation, a, b, worst) : new Witness(relation, b, a, worst);
        }

        private static bool Held(DiplomaticRelation relation) =>
            relation.Reasons.Count > 0 && OpinionSystem.Has(relation, "notoriety");

        private bool Due(Nation a, Nation b, DiplomaticRelation relation, AiStatecraft.DiplomaticLodSnapshot lod)
        {
            if (a.Notoriety < 8f && b.Notoriety < 8f) return Held(relation);
            return AiStatecraft.IsBackgroundSlotDueForWeek(_week, relation.A, relation.B) ||
                   AiStatecraft.IsActiveDiplomacyTier(world, a, b, relation, false, false, lod);
        }

        internal void Commit(InternationalOrganizations.DefenceView defence)
        {
            if (_count == 0) return;
            var due = _due.AsSpan(0, _count);
            if (!TryProject(defence, due))
                foreach (ref readonly var item in due) item.Apply(world, defence);
            due.Clear();
            _count = 0;
        }

        private bool TryProject(InternationalOrganizations.DefenceView defence, ReadOnlySpan<Witness> due)
        {
            if (due.Length < 12) return false;
            if (_projection is null && !NativeOpinionReview.Notoriety.Enabled) return false;
            _projection ??= new NativeOpinionReview.Notoriety();
            return _projection.TryProject(world, defence, due);
        }
    }

    /// <summary>Review the bystander's concern, from direct neighbours to
    /// distant rivals. Never move a settlement across a simulation yield.</summary>
    internal static IEnumerable<int> RememberNotorietyStages(Campaign campaign)
    {
        var review = NotorietyReviews.GetValue(campaign, static world => new NotorietyReview(world));
        review.Begin();
        var lod = AiStatecraft.AcquireDiplomaticLod(campaign);
        using var rows = campaign.Relations.Values.GetEnumerator();
        while (true)
        {
            int seen = 0;
            using (SimProfiler.Measure("  dip:notoriety"))
            {
                var defence = review.Defence();
                while (seen < NotorietySlice && rows.MoveNext())
                {
                    review.Consider(rows.Current, lod);
                    seen++;
                }
                review.Commit(defence);
            }
            if (seen < NotorietySlice) yield break;
            yield return 0;
            lod = AiStatecraft.AcquireDiplomaticLod(campaign);
        }
    }
}
