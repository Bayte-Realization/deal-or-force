// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;
using static DealOrForce.Simulation.Kernels.NativeEscalationReview;
using ReviewPolicy = DealOrForce.Simulation.Kernels.NativeEscalationReview.Rules;

namespace DealOrForce.Simulation;

public static partial class Escalation
{
    private const int ReviewSlice = 128;
    private sealed class ReviewBuffer
    {
        internal readonly Pair[] Pairs = new Pair[ReviewSlice];
        internal readonly Outcome[] Outcomes = new Outcome[ReviewSlice];
        internal Incident[] Catalogue = Array.Empty<Incident>();
    }

    // Nothing here survives a pause in the review except reusable value storage.
    [ThreadStatic] private static ReviewBuffer _reviewBuffer;

    private static ReviewPolicy ReviewRules(Campaign c, int days, float cycle, GlobalEraRegime regime)
    {
        var d = c.Defines;
        // Compute powers once in the same runtime as the managed reference.
        // Rounding differences between libm implementations would enter saves.
        return new ReviewPolicy
        {
            Day = c.ElapsedDays, Days = days, Seed = c.Seed,
            Cooldown = d.QuarrelStepCooldownDays, BorderAfter = d.BorderWarAfterDays, Global = cycle,
            GrievanceFade = MathF.Pow(.5f, days / (365f * MathF.Max(1f, d.GrievanceHalfLifeYears))),
            BaselineFade = MathF.Pow(.5f, days / (365f * MathF.Max(.5f, d.TensionBaselineHalfLifeYears))),
            Rise = 1f - MathF.Pow(1f - M.Clamp01(d.TensionRiseRate), days / 7f),
            Fall = 1f - MathF.Pow(1f - M.Clamp01(d.TensionFallRate), days / 7f),
            Friction = d.TensionFrictionAt, Crisis = d.TensionCrisisAt,
            Clashes = d.TensionClashesAt, Hysteresis = d.TensionHysteresis,
            Hostility = d.TensionFromHostility, Grievance = d.TensionFromGrievance,
            Lost = d.TensionFromLostLand, Rivalry = d.TensionFromRivalry,
            Proxy = d.TensionFromProxy, Ideology = d.TensionFromIdeology,
            Border = d.TensionBorderFactor, Distant = d.TensionDistantFactor,
            Alliance = d.TensionAllianceFactor, Pact = d.TensionPactFactor, Trade = d.TensionTradeFactor,
            Talks = d.TalksTensionPerWeek, RivalryThreshold = d.AiRivalryThreshold,
            Incident = d.IncidentChance, Era = IncidentScale(regime), BorderChance = d.BorderWarChancePerWeek,
            Losses = d.ClashLossesPerWeek, Support = d.ClashWarSupportPerWeek
        };
    }

    private static bool TryReviewSlice(Campaign c, List<DiplomaticRelation> candidates,
        int start, int end, int days, ReviewWars wars)
    {
        var count = end - start;
        if (count < 32 || !NativeKernelsLoader.TryEscalationReview(out var address)) return false;
        const KernelId id = KernelId.EscalationReview;
        var pack = KernelTelemetry.Begin();
        var buffer = _reviewBuffer ??= new();
        var open = Warfare.OpenWars(c);
        var cycle = wars.Cycle(open);
        var regime = GeopoliticalCycle.RegimeForOffset(c, cycle);
        var rules = ReviewRules(c, days, cycle, regime);
        var catalogue = IncidentCatalog.All;
        var entries = catalogue.Count;
        if (entries > 65536)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, count);
            return false;
        }
        if (buffer.Catalogue.Length < entries) buffer.Catalogue = new Incident[entries];
        for (int i = 0; i < entries; i++)
        {
            var item = catalogue[i];
            buffer.Catalogue[i] = new Incident
            {
                Weight = item.Weight, Stage = item.Stage, MaxStage = item.MaxStage,
                Flags = (item.Border ? 1u : 0u) | (item.Naval ? 2u : 0u)
            };
        }
        // The sorted, unique pairs own disjoint relation records. Do not
        // speculate across a duplicate or reordered row supplied by a script.
        long previous = -1;
        for (int i = 0; i < count; i++)
        {
            var relation = candidates[start + i];
            var key = ((long)relation.A << 32) | (uint)relation.B;
            if (relation.A >= relation.B || key <= previous)
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, count);
                return false;
            }
            previous = key;
            buffer.Pairs[i] = ReadPair(c, relation, wars, open, regime);
        }
        KernelTelemetry.EndPack(id, pack);
        var run = KernelTelemetry.Begin();
        if (!TryRun(address, rules, buffer.Pairs.AsSpan(0, count),
                buffer.Catalogue.AsSpan(0, entries), buffer.Outcomes.AsSpan(0, count)))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, run, count);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, run, count);
        var apply = KernelTelemetry.Begin();
        var revision = c.WarRevision;
        var warCount = c.Wars.Count;
        for (int i = 0; i < count; i++)
        {
            var relation = candidates[start + i];
            var flags = buffer.Pairs[i].Flags;
            if (flags == Facts.Defer) Review(c, relation, days, wars);
            else CommitReview(c, relation, days, flags, buffer.Outcomes[i], catalogue, wars);
            // A declaration can change the regime, the opposed pairs, claims,
            // sponsorships and treaties. Replay only the not-yet-applied tail.
            if (revision == c.WarRevision && warCount == c.Wars.Count) continue;
            for (int tail = start + i + 1; tail < end; tail++) Review(c, candidates[tail], days, wars);
            break;
        }
        KernelTelemetry.EndApply(id, apply);
        return true;
    }

    private static Pair ReadPair(Campaign c, DiplomaticRelation row, ReviewWars wars,
        List<StrategicWar> open, GlobalEraRegime regime)
    {
        var a = c.NationById(row.A);
        var b = c.NationById(row.B);
        if (a is null || b is null || a.Id != row.A || b.Id != row.B ||
            a.Movement is not null || b.Movement is not null || a.Population <= 0 || b.Population <= 0)
            return new Pair { Flags = Facts.Defer };
        var pair = new Pair
        {
            A = a.Id, B = b.Id, Stage = row.TensionStage, StageDay = row.TensionStageDay,
            Tension = row.Tension, Baseline = row.TensionBaseline, Anchor = row.TensionAnchor,
            Structural = row.StructuralTension, Opinion = row.Opinion,
            GrievanceA = row.GrievanceA, GrievanceB = row.GrievanceB
        };
        if (wars.OpposedIn(c, a.Id, b.Id, open))
        {
            pair.Flags = Facts.War;
            return pair;
        }
        pair.Lost = LostLands.Weight(c, a, b, out _, out var homelandA) +
            LostLands.Weight(c, b, a, out _, out var homelandB);
        // The final divided-rival test requires this very homeland title,
        // including unpopulated cores and excluding renounced land. Its
        // posture reads live intelligence, so evaluate actual rivals in turn.
        if ((homelandA || homelandB) && c.Defines.MainlandReclamationEnabled &&
            MainlandReclamation.TryGetDividedRivalPair(c, a, b, out _, out _))
            return new Pair { Flags = Facts.Defer };
        var left = PoliticsCore.IdeologyOf(a);
        var right = PoliticsCore.IdeologyOf(b);
        if (left is null || right is null) return new Pair { Flags = Facts.Defer };
        pair.EconomyA = left.Economic;
        pair.AuthorityA = left.Authority;
        pair.EconomyB = right.Economic;
        pair.AuthorityB = right.Authority;
        pair.Proxy = ProxyWars.Opposition(c, a, b);
        pair.Alignment = GeopoliticalCycle.PairBias(c, a, b, regime);
        if (CampaignDiplomacy.SharesLandBorder(c, a.MapIndex, b.MapIndex)) pair.Flags |= Facts.Border;
        pair.Tension = wars.StartingTension(c, row, a, b, (pair.Flags & Facts.Border) != 0);
        if (row.Stance == DiplomaticStance.Rival) pair.Flags |= Facts.Rival;
        if (row.Stance == DiplomaticStance.Allied) pair.Flags |= Facts.Ally;
        if (row.NonAggressionPact) pair.Flags |= Facts.Pact;
        if (row.TradeAgreement) pair.Flags |= Facts.Trade;
        if (row.GuaranteeByA || row.GuaranteeByB) pair.Flags |= Facts.Guarantee;
        if (row.TalksUntilDay > c.ElapsedDays) pair.Flags |= Facts.Talks;
        if (row.TruceUntil > c.ElapsedDays) pair.Flags |= Facts.Truce;
        if (a.AnswersTo(b.Id) || b.AnswersTo(a.Id)) pair.Flags |= Facts.Subject;
        if (QuarrelOpen(c, a, b))
        {
            pair.Flags |= Facts.Quarrel;
            if (OpinionSystem.Has(row, "refused_our_ultimatum")) pair.Flags |= Facts.Refusal;
            if (OpinionSystem.Has(row, "took_our_land")) pair.Flags |= Facts.Claim;
            pair.RefusalDay = row.QuarrelRefusalDay;
            pair.ClaimDay = row.QuarrelClaimDay;
            pair.RivalDay = row.QuarrelRivalDay;
            pair.BorderDay = row.QuarrelBorderDay;
        }
        return pair;
    }

    private static void CommitReview(Campaign c, DiplomaticRelation row, int days, Facts flags,
        in Outcome result, IReadOnlyList<IncidentDefinition> catalogue, ReviewWars wars)
    {
        row.GrievanceA = result.GrievanceA;
        row.GrievanceB = result.GrievanceB;
        row.TensionBaseline = result.Baseline;
        row.TensionAnchor = result.Anchor;
        row.Tension = result.Normal.Tension;
        if (result.CheckDeterrence == 0 && result.Cause == 0 &&
            result.Normal.Stage == TensionStage.Calm && StageOf(row) == TensionStage.Calm) return;
        var a = c.NationById(row.A);
        var b = c.NationById(row.B);
        // Intelligence, force availability and political restraint must see
        // every earlier event and the pre-deterrence pressure of this pair.
        bool deterred = result.CheckDeterrence != 0 && Deterred(c, a, b);
        ref readonly var path = ref (deterred ? ref result.Deterred : ref result.Normal);
        row.Tension = path.Tension;
        SetStage(c, row, a, b, path.Stage);
        if (path.Stage == TensionStage.War) return;
        var border = (flags & Facts.Border) != 0;
        if (path.Stage == TensionStage.Clashes)
        {
            ClashSide(c, row, a, path.Losses, path.Support, border, days, wars);
            ClashSide(c, row, b, path.Losses, path.Support, border, days, wars);
        }
        if (path.Ordinary != 0 || path.Naval != 0)
        {
            int choice = HasNavy(c, a) && HasNavy(c, b) ? path.Naval : path.Ordinary;
            bool byA = (path.Actions & Actions.ByA) != 0;
            if (choice > 0) Apply(c, row, byA ? a : b, byA ? b : a, catalogue[choice - 1]);
        }
        if (deterred) row.Tension = MathF.Min(row.Tension, c.Defines.TensionClashesAt - .5f);
        var borderAttempt = (path.Actions & Actions.BorderWar) != 0;
        if (borderAttempt) MaybeBorderWar(c, row, a, b, border, days);
        // The snapshot excluded enemies. Only a declaration in this step
        // can turn the pair into opponents before the next cause is pressed.
        if (result.Cause != 0 && (!borderAttempt || !CampaignDiplomacy.AtWar(c, a.Id, b.Id)))
            PressCause(c, row, a, b, border, result.Cause switch
            {
                1 => "refusal", 2 => "claim", 3 => "rival", 4 => "border",
                _ => throw new InvalidOperationException("Unknown escalation cause.")
            });
    }
}
