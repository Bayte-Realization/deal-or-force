// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>The settlement a player has actually read. It never contains an executable transfer.</summary>
public sealed class PeaceReview
{
    public int WarId { get; }
    public int Proposer { get; }
    public int Recipient { get; }
    public PeaceTerms Terms { get; }
    public PeaceOutcome Outcome { get; }
    public int Victor { get; }
    public bool RequiresAnswer { get; }
    public float Indemnity { get; }
    public ulong Revision { get; }

    private PeaceReview(Campaign c, StrategicWar war, int proposer, PeaceTerms terms, PeaceOutcome outcome)
    {
        WarId = war.Id;
        Proposer = proposer;
        Recipient = war.EnemyLeaderOf(proposer);
        Terms = terms;
        Outcome = outcome;
        Victor = PeaceNegotiation.SignatoryWinner(war, proposer, terms, outcome.StatusQuoWinnerId);
        RequiresAnswer = c.NationById(Recipient)?.IsHuman == true;
        if (outcome.BorderIndemnity || terms is PeaceTerms.WarReparations or PeaceTerms.TradeConcessions)
        {
            var payer = c.NationById(terms == PeaceTerms.Capitulate ? proposer : Recipient);
            Indemnity = PeaceAnnexation.Indemnity(c, war, payer, terms == PeaceTerms.TradeConcessions ? .015f : .03f);
        }
        Revision = CampaignFingerprint.OfPeaceReview(this, war);
    }

    public static PeaceReview Read(Campaign c, StrategicWar war, int proposer, PeaceTerms terms)
    {
        if (war is not { Ended: false } || !war.Involves(proposer) || !Enum.IsDefined(terms) ||
            c?.NationById(proposer) is null || c.NationById(war.EnemyLeaderOf(proposer)) is null) return null;
        var outcome = PeaceOutcome.Standing(c, war, proposer, terms);
        return outcome is null ? null : new PeaceReview(c, war, proposer, terms, outcome);
    }

    public static string Block(Campaign c, StrategicWar war, Nation sender, PeaceTerms terms)
    {
        if (sender is null || war is not { Ended: false }) return Loc.Get("No active war");
        var enemy = c.NationById(war.EnemyLeaderOf(sender.Id));
        var delivery = PeaceOffers.DeliveryBlockReason(c, war, sender, enemy);
        if (delivery.Length > 0) return delivery;
        return enemy.IsHuman ? PeaceNegotiation.HardBlockReason(c, war, sender.Id, terms)
            : PeaceNegotiation.BlockReason(c, war, sender.Id, terms);
    }

    internal static bool StillCurrent(Campaign c, StrategicWar w, int proposer, PeaceTerms terms, ulong expected)
    {
        if (Read(c, w, proposer, terms)?.Revision == expected) return true;
        w.LastNegotiation = Loc.Get("peace.review.changed");
        c.MarkStrategicChange();
        return false;
    }

    public readonly record struct Totals(int Held, int Kept, int Gained, int Lost, int Frozen);
    public Totals CountFor(Nation viewer)
    {
        var flag = viewer.MapIndex;
        int held = 0, kept = 0, gained = 0, lost = 0, frozen = 0;
        foreach (var row in Outcome.Changes.Values)
        {
            if (row.Owner == flag)
            {
                if (row.NewOwner != flag) lost++;
                continue;
            }
            if (row.NewOwner == flag) gained++;
            if (row.Controller != flag) continue;
            held++;
            if (row.NewOwner == flag) kept++;
            if (row.Kind == PeaceOutcome.Disposition.Frozen) frozen++;
        }
        return new Totals(held, kept, gained, lost, frozen);
    }

    public string Describe(Campaign c, StrategicWar war, Nation viewer)
    {
        var lines = new List<string>();
        var totals = CountFor(viewer);
        if (Outcome.MinimumOnly) lines.Add(Loc.Get("peace.review.minimum"));
        else if (totals.Gained == 0 && totals.Lost == 0) lines.Add(Loc.Get("peace.review.no_titles"));
        if (totals.Frozen > 0) lines.Add(Loc.Format("peace.review.stationed", totals.Frozen));
        if (totals.Lost > 0) lines.Add(Loc.Format("peace.review.lost", totals.Lost));
        if (totals.Gained > totals.Kept) lines.Add(Loc.Format("peace.review.additional", totals.Gained - totals.Kept));
        if (Indemnity > 0)
        {
            int from = Terms == PeaceTerms.Capitulate ? Proposer : Recipient;
            lines.Add(Loc.Format("peace.review.payment", c.NationById(from).DisplayName, Fmt.Money(Indemnity)));
        }
        if (Terms is PeaceTerms.EnforceDemands or PeaceTerms.EnforceWarGoal && viewer.Id == Proposer)
            ExplainWithdrawals(c, war, viewer, lines);
        var regions = Outcome.Describe(c, viewer, int.MaxValue, out _, summary: false);
        if (regions.Length > 0) lines.Insert(0, regions);
        if (Terms is not (PeaceTerms.EnforceWarGoal or PeaceTerms.EnforceDemands) || regions.Length == 0)
            lines.Add(PeaceOffers.StandingTerms(c, war, Proposer, Terms));
        else if (Terms == PeaceTerms.EnforceWarGoal)
            lines.Add(Loc.Format("peace.outcome.objective", c.StateByMapIndex(war.ClaimedStateMapIndex)?.DisplayName ?? Loc.Get("Unknown")));
        return string.Join("\n", lines);
    }

    private void ExplainWithdrawals(Campaign c, StrategicWar war, Nation viewer, List<string> lines)
    {
        int elsewhere = 0, unsecured = 0, shape = 0;
        foreach (var (province, row) in Outcome.Changes)
        {
            if (row.Kind != PeaceOutcome.Disposition.Return || row.Controller != viewer.MapIndex ||
                row.Owner == viewer.MapIndex) continue;
            if (Terms == PeaceTerms.EnforceWarGoal && row.Region != war.ClaimedStateMapIndex) elsewhere++;
            else if (c.ProvinceOccupation[province] < c.Defines.OccupationSecureThreshold) unsecured++;
            else shape++;
        }
        if (elsewhere > 0) lines.Add(Loc.Format("peace.review.outside", elsewhere));
        if (unsecured > 0) lines.Add(Loc.Format("peace.review.unsecured", unsecured, c.Defines.OccupationSecureThreshold));
        if (shape > 0) lines.Add(Loc.Format("peace.review.shape", shape));
    }
}

public static partial class CampaignFingerprint
{
    // Sign the same front the player saw, even when a queued multiplayer
    // order reaches the host after another battle. UI language is irrelevant.
    internal static ulong OfPeaceReview(PeaceReview review, StrategicWar war)
    {
        ulong hash = 14695981039346656037UL;
        Mix(ref hash, war.Id);
        Mix(ref hash, war.StartedDay);
        Mix(ref hash, review.Proposer);
        Mix(ref hash, review.Recipient);
        Mix(ref hash, (int)review.Terms);
        Mix(ref hash, review.Victor);
        Mix(ref hash, review.RequiresAnswer ? 1 : 0);
        Mix(ref hash, review.Outcome.MinimumOnly ? 1 : 0);
        Mix(ref hash, review.Outcome.BorderIndemnity ? 1 : 0);
        MixFloat(ref hash, review.Indemnity);
        if (review.Terms == PeaceTerms.EnforceWarGoal) Mix(ref hash, war.ClaimedStateMapIndex);
        foreach (var (province, row) in review.Outcome.Changes.OrderBy(p => p.Key))
        {
            Mix(ref hash, province);
            Mix(ref hash, row.Region);
            Mix(ref hash, row.Owner);
            Mix(ref hash, row.Controller);
            Mix(ref hash, row.NewOwner);
            Mix(ref hash, row.NewController);
            Mix(ref hash, (int)row.Kind);
        }
        return hash;
    }
}
