// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Opt-in AI review, separate from the local-consent economy and treaty prices.
    public bool SubjectPoliticalReview { get; set; }
}

internal static class SubjectPolitics
{
    internal static bool Reviewed(Campaign c) => c?.Defines.SubjectPoliticalReview == true;

    internal static bool Guarded(Campaign c) => Reviewed(c) || SubjectConsent.Active(c);

    // A serious crisis can cut short the normal settling-in period. Being at
    // war somewhere, or simply having a foreign sponsor, is not such a crisis.
    private static bool Crisis(Campaign c, Nation n) =>
        n.Stability <= .30f || n.Stability < .48f && c.FeatureEnabled("public_debt") &&
        n.DebtCondition >= DebtCondition.Default;

    internal static bool Urgent(Campaign c, Nation senior, Nation local) =>
        Reviewed(c) && (Crisis(c, senior) || Crisis(c, local));

    internal static bool Settling(Campaign c, Nation senior, Nation local, int days) =>
        (long)c.ElapsedDays - local.SubjectSinceDay < days && !Urgent(c, senior, local);

    internal static bool MayAct(Campaign c, Nation local) =>
        !Reviewed(c) || !SubjectInteractions.PlayedSubject(c, local);

    internal static bool Ready(Campaign c, Nation senior, Nation local)
    {
        if (!MayAct(c, local)) return false;
        int grace = SubjectCatalog.Of(local.SubjectType)?.GraceDays ?? 0;
        if (Settling(c, senior, local, grace)) return false;
        return local.SubjectIntegrating || local.LibertyDesire >= c.Defines.SubjectSabotageThreshold ||
            SubjectConsent.Local(c, senior, local) < .48f || Urgent(c, senior, local);
    }

    // A rival needs a local cause. The collapse of a senior may create an
    // opening but should not turn every contented administration into a target.
    internal static bool Receptive(Campaign c, Nation senior, Nation local)
    {
        if (!Ready(c, senior, local)) return false;
        return local.SubjectIntegrating || local.LibertyDesire >= c.Defines.SubjectConspiracyThreshold ||
            Crisis(c, local) || SubjectConsent.Local(c, senior, local) < .48f;
    }

    internal static bool SharesPressure(Campaign c, Nation senior, Nation peer) =>
        !Reviewed(c) || peer.LibertyDesire >= c.Defines.SubjectSabotageThreshold &&
        Ready(c, senior, peer);

    internal static void AlertPeers(Campaign c, Nation senior, Nation subject)
    {
        foreach (var peer in c.Nations)
        {
            if (peer.Id == subject.Id || !peer.AnswersTo(senior.Id)) continue;
            if (!SharesAlert(c, senior, subject, peer)) continue;
            peer.SubjectLibertyModifier = MathF.Min(.95f, peer.SubjectLibertyModifier + .08f);
            peer.LibertyDesire = M.Clamp01(peer.LibertyDesire + .08f);
        }
    }

    private static bool SharesAlert(Campaign c, Nation senior, Nation subject, Nation peer) =>
        !Reviewed(c) || subject.SubjectConspiring && peer.SubjectConspiring && SharesPressure(c, senior, peer);

    internal static bool PactMember(Campaign c, Nation senior, Nation local)
    {
        if (!local.SubjectConspiring || !local.AnswersTo(senior.Id)) return false;
        return !Reviewed(c) || local.LibertyDesire >= c.Defines.SubjectConspiracyThreshold &&
            Ready(c, senior, local);
    }

    internal static void Commit(Campaign c, Nation local, bool newlyBound)
    {
        if (Reviewed(c) && !newlyBound) return;
        local.SubjectLibertyModifier = MathF.Min(.95f, local.SubjectLibertyModifier + .08f);
        local.LibertyDesire = M.Clamp01(local.LibertyDesire + .10f);
    }

    internal static void EaseDuringGrace(Campaign c, Nation local, SubjectType type, bool week)
    {
        bool weekly = Reviewed(c) && SubjectConsent.Active(c);
        if (!week && weekly) return;
        if (local.LibertyDesire > type.LibertyDesire)
            local.LibertyDesire = Math.Max(type.LibertyDesire, local.LibertyDesire - SubjectCatalog.Weights.DriftPerWeek);
    }

    internal static bool WouldRevolt(Campaign c, Nation local) =>
        local.LibertyDesire >= c.Defines.SubjectRebellionThreshold && MayAct(c, local);

    internal static bool Joins(Campaign c, Nation senior, Nation subject, Nation peer)
    {
        if (peer.Id == subject.Id || !peer.AnswersTo(senior.Id)) return false;
        if (SubjectCatalog.Of(peer.SubjectType) is { ArmedRebellion: false }) return false;
        if (Reviewed(c) && CampaignDiplomacy.AtWar(c, peer.Id, subject.Id)) return false;
        if (!Committed(c, senior, peer)) return false;
        return AlliedInterest(c, subject, peer);
    }

    private static bool Committed(Campaign c, Nation senior, Nation peer) =>
        !Guarded(c) || peer.LibertyDesire >= c.Defines.SubjectSabotageThreshold &&
        SubjectConsent.Ready(c, senior, peer);

    private static bool AlliedInterest(Campaign c, Nation subject, Nation peer) =>
        subject.SubjectConspiring && peer.SubjectConspiring ||
        peer.LibertyDesire >= c.Defines.SubjectRebellionThreshold * .85f;

    internal static bool SharesShock(Campaign c, Nation senior, Nation peer) =>
        peer.AnswersTo(senior.Id) && SharesPressure(c, senior, peer);

    internal static void SettlePressure(Campaign c, Nation senior, Nation local, bool weekly)
    {
        // The positive modifier fades by .005 per day in both cadences.
        local.SubjectLibertyModifier = Fade(local.SubjectLibertyModifier, weekly && Reviewed(c));
        if (!Reviewed(c) || !local.SubjectConspiring) return;
        if (local.LibertyDesire < c.Defines.SubjectConspiracyThreshold || !Ready(c, senior, local))
            local.SubjectConspiring = false;
    }

    private static float Fade(float value, bool weekly)
    {
        if (value > .001f) return MathF.Max(0f, value - (weekly ? .035f : .005f));
        if (value < -.001f) return MathF.Min(0f, value + .005f);
        return value;
    }

    internal static int ReviewDays(Campaign c)
    {
        int days = c.Defines.HistoricalSubjectReviewDays;
        return days <= 0 && Reviewed(c) ? 182 : days;
    }

    internal static bool ReviewAvailable(Campaign c, Nation senior, System.Collections.Generic.HashSet<int> reviewed, bool week)
    {
        if (Reviewed(c) && !week) return false;
        return reviewed is null || !reviewed.Contains(senior.Id) && SubjectSystem.ReviewDue(c, senior);
    }

    internal static bool UsedReview(Campaign c, Nation senior, Nation local, bool integrating)
    {
        if (!local.IsSubject) return true;
        if (!integrating && local.SubjectIntegrating) return true;
        if (!Reviewed(c) || !SubjectInteractions.PlayedSubject(c, local)) return false;
        string key = SubjectInteractions.IntegrationAskedKey(senior.Id);
        return local.DecisionAvailableDay.TryGetValue(key, out int next) && next == (long)c.ElapsedDays + 365;
    }

    internal static bool LocalLink(Campaign c, Nation senior, Nation local)
    {
        if (TerritorialClaims.HoldsOurHomeland(c, senior, local)) return true;
        if (!string.IsNullOrEmpty(senior.DeclaredCulture) &&
            string.Equals(senior.DeclaredCulture, local.DeclaredCulture, StringComparison.OrdinalIgnoreCase)) return true;
        return Reviewed(c) && PeacefulFormation.CulturalAffinity(senior, local) >= 1f;
    }

    internal static void Reparent(Campaign c, Nation local, int seniorId)
    {
        if (Reviewed(c) && local.OverlordId != seniorId)
        {
            local.DecisionAvailableDay.Remove(SubjectInteractions.IntegrationConsentKey(local.OverlordId));
            local.SubjectIntegrating = false;
            local.SubjectIntegrationProgress = 0f;
            local.SubjectConspiring = false;
            SubjectBacking.End(c, local);
        }
        local.OverlordId = seniorId;
    }
}
