// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal sealed partial class NativeAllianceReview
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ShiftRules
    {
        internal int Day, Cooldown, Observer;
        internal float Threshold, AllianceOpinion;

        internal ShiftRules(Campaign c)
        {
            Day = c.ElapsedDays;
            Cooldown = c.Defines.AllyRivalShiftCooldownDays;
            Observer = c.ObserverMode ? 1 : 0;
            Threshold = c.Defines.AiRivalryThreshold;
            AllianceOpinion = OpinionCatalog.Find("alliance")?.Opinion ?? 34f;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Partnership
    {
        private const uint Forbidden = 1 << 8, Ineligible = 1 << 9, Pending = 1 << 10;
        private const uint Abandoned = 1 << 11, Withdrawn = 1 << 12, LostA = 1 << 13, LostB = 1 << 14;
        private const uint TookLand = 1 << 15, AllianceReason = 1 << 16, Guaranteed = 1 << 17;
        private const uint InwardA = 1 << 18, OutwardA = 1 << 19, InwardB = 1 << 20, OutwardB = 1 << 21;

        private Pair _pair;
        private int _last, _brokenBy;
        private float _opinion, _politics, _realignment;

        internal bool Read(Campaign c, DiplomaticRelation relation)
        {
            this = default;
            if (!_pair.Read(c, relation, out var a, out var b)) return false;
            _last = relation.RivalShiftDay;
            _brokenBy = relation.GuaranteeBrokenBy;
            if (relation.Stance == DiplomaticStance.Allied) _pair.Flags |= Allied;
            if (AllyRivalShift.ActiveGuarantee(relation, relation.A)) _pair.Flags |= ProtectsA;
            if (AllyRivalShift.ActiveGuarantee(relation, relation.B)) _pair.Flags |= ProtectsB;
            if (a.Population > 0) _pair.Flags |= LivingA;
            if (b.Population > 0) _pair.Flags |= LivingB;

            // Even a country unable to change its own course can still be
            // under someone else's protection. Keep those edges in the graph.
            if (relation.Stance is DiplomaticStance.AtWar or DiplomaticStance.Rival or DiplomaticStance.Truce)
            {
                _pair.Flags |= Forbidden;
                return true;
            }
            if (AllyRivalShift.Pending(c, relation))
            {
                _pair.Flags |= Pending;
                return true;
            }
            if (AllyRivalShift.FreshAbandoned(c, relation)) _pair.Flags |= Abandoned;
            if (a.Movement is not null || b.Movement is not null || a.IsSubject || b.IsSubject)
                _pair.Flags |= Ineligible;
            else if (a.Population > 0 && b.Population > 0)
                ReadCauses(c, relation, a, b);
            return true;
        }

        private void ReadCauses(Campaign c, DiplomaticRelation relation, Nation a, Nation b)
        {
            if (OpinionSystem.Has(relation, "withdrew_guarantee")) _pair.Flags |= Withdrawn;
            if (OpinionSystem.Has(relation, "took_our_land")) _pair.Flags |= TookLand;
            if (OpinionSystem.Has(relation, "alliance")) _pair.Flags |= AllianceReason;
            if (OpinionSystem.Has(relation, "guaranteed_us")) _pair.Flags |= Guaranteed;
            if (c.States.Count > 0)
            {
                if (LostLands.HasAllianceDispute(c, a, b)) _pair.Flags |= LostA;
                if (LostLands.HasAllianceDispute(c, b, a)) _pair.Flags |= LostB;
            }
            _pair.Flags |= Course(a, InwardA, OutwardA) | Course(b, InwardB, OutwardB);
            _opinion = relation.Opinion;
            _politics = PoliticsCore.IdeologicalDistance(a, b);
            if (c.ElapsedDays >= 730) _realignment = GeopoliticalCycle.BilateralRealignmentBias(c, a, b);
        }

        private static uint Course(Nation n, uint inward, uint outward) => n.NationalCourse.Dominant switch
        {
            "isolationism" or "armed_neutrality" => inward,
            "global_integration" or "interventionism" => outward,
            _ => 0
        };
    }

    internal enum Cause { None, Guarantee, Friend, Land, Opinion }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Shift
    {
        internal int Row;
        internal Cause Cause;
        internal int Actor;
    }

    private Partnership[] _partnerships = Array.Empty<Partnership>();
    private Shift[] _shifts = Array.Empty<Shift>();
    internal Shift ShiftAt(int position) => _shifts[position];

    internal int PlanShifts(Campaign world, List<DiplomaticRelation> candidates)
    {
        const KernelId id = KernelId.AllianceShifts;
        int n = candidates.Count;
        if (n == 0) return 0;
        if (!Resolve(Shifts, out var address)) return -1;

        long pack = KernelTelemetry.Begin();
        if (!PackPartnerships(world, candidates))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, n);
            return -1;
        }
        var rules = new ShiftRules(world);
        KernelTelemetry.EndPack(id, pack);
        long timer = KernelTelemetry.Begin();
        int due = Execute(address, rules, _partnerships, _shifts, world.Nations.Count, n);
        if (!ValidShifts(due, candidates))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, n);
            return -1;
        }
        KernelTelemetry.RecordSuccess(id, timer, n);
        return due;
    }

    private bool PackPartnerships(Campaign world, List<DiplomaticRelation> candidates)
    {
        if (!Prepare(Warfare.LiveWars(world), world.Nations.Count, candidates.Count)) return false;
        Fit(ref _partnerships, candidates.Count);
        Fit(ref _shifts, candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
            if (!_partnerships[i].Read(world, candidates[i])) return false;
        return true;
    }

    private bool ValidShifts(int due, List<DiplomaticRelation> candidates)
    {
        if ((uint)due > (uint)candidates.Count) return false;
        for (int i = 0; i < due; i++)
        {
            ref readonly var result = ref _shifts[i];
            if ((uint)result.Row >= (uint)candidates.Count || (uint)result.Cause > (uint)Cause.Opinion) return false;
            if (result.Cause == Cause.None) continue;
            var pair = candidates[result.Row];
            if (result.Actor != pair.A && result.Actor != pair.B) return false;
        }
        return true;
    }
}
