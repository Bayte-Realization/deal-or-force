// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

/// <summary>One walk of the awake relations for consecutive stages of the
/// same step. Orders wait until the step ends. A rupture can change a stance
/// or withdraw protection, so the two reviews read the live fields separately.</summary>
internal sealed class AllianceReviewBatch(Campaign world) : IDisposable
{
    private static readonly ConditionalWeakTable<Campaign, AllianceReviewBatch> Scratch = new();

    // Even without native kernels it pays to share one scan in large worlds.
    // Small worlds avoid the extra work of building candidate lists.
    private const int SharedScanThreshold = 8192;
    internal readonly NativeAllianceReview Kernel = new();
    internal bool UseKernel { get; private set; }
    internal AllyRivalShift.ShiftBoard Shifts;
    internal readonly List<(long Key, DiplomaticRelation Relation)> Programs = new();
    internal readonly List<DiplomaticRelation> Security = new();
    internal readonly List<DiplomaticRelation> Partnerships = new();
    internal readonly List<DiplomaticRelation> Papers = new();
    internal readonly List<DiplomaticRelation> Agreements = new();
    private readonly List<(int Position, DiplomaticRelation Relation)> _requests = new();

    private bool _inUse;
    private bool _ready;
    private int _day, _revision, _count;

    internal static AllianceReviewBatch Open(Campaign c)
    {
        if (c.Relations.Count < 512) return null;
        bool available = NativeAllianceReview.Available;
        if (!available && c.Relations.Count < SharedScanThreshold) return null;
        var batch = Scratch.GetValue(c, static campaign => new AllianceReviewBatch(campaign));
        if (batch._inUse) return null;
        batch._inUse = true;
        batch.UseKernel = available;
        return batch;
    }

    private bool SameTable => _day == world.ElapsedDays && _count == world.Relations.Count &&
        _revision == world.RelationTableRevision;

    internal bool Current => _ready && SameTable;

    internal IEnumerable<int> Gather()
    {
        _day = world.ElapsedDays;
        _revision = world.RelationTableRevision;
        _count = world.Relations.Count;
        bool weekly = _day % Math.Max(1, world.Defines.AllianceReviewDays) == 0;
        int scanned = 0;
        foreach (var (key, relation) in world.Relations)
        {
            if (++scanned % 512 == 0 && Campaign.StageOverdue())
            {
                yield return 0;
                // A reader may wake a relation between slices. Abandon the
                // partial lists before resuming an invalid dictionary iterator.
                if (!SameTable) yield break;
            }
            if (AlliancePrograms.Active(relation)) Programs.Add((key, relation));
            if (relation.RivalShiftPaperBy >= 0 && relation.RivalShiftPaperDay >= 0) Papers.Add(relation);
            if (relation.GuaranteeRequestedBy >= 0) _requests.Add((scanned, relation));
            if (relation.AgreementOfferedBy >= 0 || relation.TradeAgreement || relation.Trade is not null)
                Agreements.Add(relation);
            if (!Include(key, relation, weekly)) yield break;
        }
        _ready = scanned == _count;
    }

    private bool Include(long key, DiplomaticRelation relation, bool weekly)
    {
        bool review = relation.Stance is DiplomaticStance.Allied or DiplomaticStance.Rival;
        bool partner = weekly && PotentialPartner(relation);
        if (!review && !partner) return true;
        int low = Math.Min(relation.A, relation.B), high = Math.Max(relation.A, relation.B);
        if (low < 0 || low == high || key != (((long)low << 32) | (uint)high)) return false;
        if (review) Security.Add(relation);
        if (partner) Partnerships.Add(relation);
        return true;
    }

    private bool PotentialPartner(DiplomaticRelation r)
    {
        // A guarantee still protects a third country even while this pair
        // is on cooldown. Keep every alliance until maintenance has run.
        if (r.Stance == DiplomaticStance.Allied || r.GuaranteeByA || r.GuaranteeByB) return true;
        if (r.Stance is DiplomaticStance.AtWar or DiplomaticStance.Rival or DiplomaticStance.Truce) return false;
        return r.GuaranteeBrokenBy >= 0 || AllyRivalShift.FreshAbandoned(world, r);
    }

    // The full sweep used to yield immediately before every 512th row.
    // Preserve those boundaries and the order in which requests lapse.
    internal IEnumerable<int> ExpireGuarantees()
    {
        int next = 512;
        foreach (var request in _requests)
        {
            while (next <= request.Position)
            {
                next += 512;
                yield return 0;
            }
            Guarantee.ExpireRequest(world, request.Relation);
        }
        while (next <= _count)
        {
            next += 512;
            yield return 0;
        }
    }

    public void Dispose()
    {
        _ready = false;
        _inUse = false;
        Programs.Clear();
        Security.Clear();
        Partnerships.Clear();
        Shifts?.Due.Clear();
        Papers.Clear();
        Agreements.Clear();
        _requests.Clear();
    }
}
