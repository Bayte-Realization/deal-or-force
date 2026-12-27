// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeAllianceReview
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rules
    {
        internal int Day, Interval, Grace, Rupture;
        internal float Response, Threshold;

        internal Rules(Campaign c)
        {
            var d = c.Defines;
            Day = c.ElapsedDays;
            Interval = Math.Max(1, d.AllianceReviewDays);
            Grace = d.AllianceGraceDays;
            Rupture = d.AllianceRuptureDays;
            Response = d.AllianceCohesionResponse;
            Threshold = d.AllianceRuptureCohesion;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Relationship
    {
        private const uint Refused = 1 << 8, Trade = 1 << 9, Pact = 1 << 10, Embargo = 1 << 11;
        private Pair _pair;
        private int _last, _since, _strained;
        private float _cohesion, _opinion, _trust, _politics, _notoriety, _overstretch;

        internal bool Read(Campaign c, DiplomaticRelation relation, in Rules rules)
        {
            this = default;
            if (!_pair.Read(c, relation, out var a, out var b)) return false;
            if (relation.Stance == DiplomaticStance.Rival)
            {
                _pair.Flags |= Rival;
                return true;
            }
            if (relation.Stance != DiplomaticStance.Allied) return false;
            _pair.Flags |= Allied;
            _last = relation.AllianceAssessmentDay;
            // Keep every ally in the graph. Only established, due alliances
            // need the two countries' live policy and election history.
            if (_last < 0 || rules.Day - _last < rules.Interval) return true;
            _since = relation.AllianceSinceDay;
            _strained = relation.AllianceStrainedDays;
            _cohesion = relation.AllianceCohesion;
            _opinion = relation.Opinion;
            _trust = PoliticalPolicies.ForeignTrust(c, a, b) + PoliticalPolicies.ForeignTrust(c, b, a);
            _politics = PoliticsCore.SettledDistance(c, a, b);
            _notoriety = MathF.Max(a.Notoriety, b.Notoriety);
            _overstretch = MathF.Max(a.ImperialOverstretch, b.ImperialOverstretch);
            if (OpinionSystem.Has(relation, "refused_a_call")) _pair.Flags |= Refused;
            if (relation.TradeAgreement) _pair.Flags |= Trade;
            if (relation.NonAggressionPact) _pair.Flags |= Pact;
            if (relation.EmbargoByA || relation.EmbargoByB) _pair.Flags |= Embargo;
            return true;
        }
    }

    internal enum Action { First = 1, Steady, Strained, Rupture }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Assessment
    {
        internal int Row;
        internal Action Action;
        internal float Cohesion;
        internal int StrainedDays;
    }

    private Relationship[] _relations = Array.Empty<Relationship>();
    private Assessment[] _assessments = Array.Empty<Assessment>();
    internal Assessment AssessmentAt(int position) => _assessments[position];

    internal int Assess(Campaign world, List<DiplomaticRelation> security)
    {
        const KernelId id = KernelId.AllianceReview;
        int n = security.Count;
        if (n == 0) return 0;
        if (!Resolve(Review, out var address)) return -1;

        long pack = KernelTelemetry.Begin();
        var rules = new Rules(world);
        if (!PackSecurity(world, security, rules))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, n);
            return -1;
        }
        KernelTelemetry.EndPack(id, pack);
        long timer = KernelTelemetry.Begin();
        int due = Execute(address, rules, _relations, _assessments, world.Nations.Count, n);
        if (!ValidAssessments(due, n))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, n);
            return -1;
        }
        KernelTelemetry.RecordSuccess(id, timer, n);
        return due;
    }

    private bool PackSecurity(Campaign world, List<DiplomaticRelation> security, in Rules rules)
    {
        if (!Prepare(Warfare.OpenWars(world), world.Nations.Count, security.Count)) return false;
        Fit(ref _relations, security.Count);
        Fit(ref _assessments, security.Count);
        for (int i = 0; i < security.Count; i++)
            if (!_relations[i].Read(world, security[i], rules)) return false;
        return true;
    }

    private bool ValidAssessments(int due, int count)
    {
        if ((uint)due > (uint)count) return false;
        for (int i = 0; i < due; i++)
        {
            ref readonly var result = ref _assessments[i];
            if ((uint)result.Row >= (uint)count || (uint)result.Action is < 1u or > 4u ||
                !float.IsFinite(result.Cohesion)) return false;
        }
        return true;
    }
}
