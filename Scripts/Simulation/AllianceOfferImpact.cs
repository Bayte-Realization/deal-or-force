// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A public ally of two rivals or wartime opponents, before or after a signature.</summary>
public readonly record struct AllianceClash(int Ally, int First, int Second, bool AtWar, bool Resolved);

/// <summary>One ordinary step at today's conditions. A funded programme may settle before that step.</summary>
public readonly record struct AllianceEstimate(int A, int B, bool Proposed, float? Current,
    float? WithoutOffer, float? WithOffer, float? Target);

public sealed record AllianceImpact(bool Dynamic, IReadOnlyList<AllianceClash> Clashes, IReadOnlyList<AllianceEstimate> Pairs)
{
    internal static readonly AllianceImpact Empty = new(false, Array.Empty<AllianceClash>(), Array.Empty<AllianceEstimate>());

    public bool SameAs(AllianceImpact other) => other != null && Dynamic == other.Dynamic &&
        Clashes.SequenceEqual(other.Clashes) && Pairs.SequenceEqual(other.Pairs);
}

public sealed partial class DiplomaticRelation
{
    // Signing refreshes opinion and can prune or restack individual reasons. Keep both
    // the list and its elements detached. No public stance setter or treaty invalidation.
    internal static DiplomaticRelation AllianceDraft(Campaign c, int a, int b)
    {
        var existing = CampaignDiplomacy.Peek(c, a, b);
        var draft = existing == null
            ? new DiplomaticRelation { A = Math.Min(a, b), B = Math.Max(a, b) }
            : (DiplomaticRelation)SaveSnapshotCloner.CloneObject(existing, new(ReferenceEqualityComparer.Instance));
        draft.StoreStance(DiplomaticStance.Allied);
        draft.OpinionDrivers = new Breakdown();
        return draft;
    }
}

public static partial class AllianceSystem
{
    /// <summary>The player's proposed signature, with the other public commitments held fixed.</summary>
    public static AllianceImpact PreviewImpact(Campaign c, Nation recipient)
    {
        var player = c?.Player;
        if (c == null || !c.IsHumanControlled(player) ||
            !CanPropose(c, player, recipient, out _, preview: true)) return AllianceImpact.Empty;
        int a = player.Id, b = recipient.Id;
        bool dynamic = c.Defines.DynamicAlliances && MechanicFeatures.SystemEnabled(c, nameof(AllianceMaintenance));
        var graph = new AllianceReviewGraph();
        graph.Rebuild(c);
        var clashes = new List<AllianceClash>();
        var affected = new List<DiplomaticRelation>();
        FindAffected(c, graph, a, b, clashes, affected);

        var rows = new List<AllianceEstimate>(affected.Count + 1);
        var draft = DiplomaticRelation.AllianceDraft(c, a, b);
        StartCommitment(c, draft);
        rows.Add(new(draft.A, draft.B, true, draft.AllianceCohesion, null, null, null));
        foreach (var bond in affected)
        {
            // The dossier publishes the player's own treaties. For other pairs, public
            // commitments alone must not disclose a private score or payment status.
            bool visible = bond.A == a || bond.B == a ||
                (CampaignIntel.PlayerCanInspect(c, bond.A) && CampaignIntel.PlayerCanInspect(c, bond.B));
            float? without = visible && dynamic && !AlliancePrograms.Active(bond)
                ? AllianceMaintenance.ReviewedCohesion(c, bond, AllianceMaintenance.Target(c, bond, null, graph))
                : null;
            rows.Add(new(bond.A, bond.B, false, visible ? bond.AllianceCohesion : null, without, null, null));
        }
        if (dynamic)
        {
            graph.AssumeSignature(a, b);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Current == null) continue;
                var bond = i == 0 ? draft : affected[i - 1];
                var target = AllianceMaintenance.Target(c, bond, null, graph);
                rows[i] = rows[i] with { Target = target, WithOffer = AlliancePrograms.Active(bond)
                    ? null : AllianceMaintenance.ReviewedCohesion(c, bond, target) };
            }
        }
        return new(dynamic, clashes, rows);
    }

    private static void FindAffected(Campaign c, AllianceReviewGraph graph, int a, int b,
        List<AllianceClash> clashes, List<DiplomaticRelation> affected)
    {
        bool reconciled = graph.Opposed(a, b);
        foreach (var n in c.Nations)
        {
            if (n.Id == a || n.Id == b) continue;
            c.Relations.TryGetValue(CampaignDiplomacy.PairKey(a, n.Id), out var left);
            c.Relations.TryGetValue(CampaignDiplomacy.PairKey(b, n.Id), out var right);
            bool ours = left?.Stance == DiplomaticStance.Allied;
            bool theirs = right?.Stance == DiplomaticStance.Allied;
            if (ours && theirs && reconciled)
            {
                clashes.Add(new(n.Id, a, b, false, true));
                affected.Add(left);
                affected.Add(right);
                continue;
            }
            if (ours && graph.Opposed(b, n.Id))
            {
                clashes.Add(new(a, n.Id, b, CampaignDiplomacy.AtWar(c, b, n.Id), false));
                affected.Add(left);
            }
            if (theirs && graph.Opposed(a, n.Id))
            {
                clashes.Add(new(b, n.Id, a, CampaignDiplomacy.AtWar(c, a, n.Id), false));
                affected.Add(right);
            }
        }
    }
}
