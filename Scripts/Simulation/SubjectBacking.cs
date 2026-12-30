// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // One finite commitment per sponsor. Renewing one never renews its peers.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, SubjectBacking.Term> SubjectBackingTerms;
}

public static class SubjectBacking
{
    public readonly record struct Term(int SeniorId, int UntilDay);
    internal const int Duration = 180;

    internal static void Record(Campaign c, Nation sponsor, Nation local, bool dated = true)
    {
        if (!local.SubjectForeignBackers.Contains(sponsor.Id)) local.SubjectForeignBackers.Add(sponsor.Id);
        if (dated || SubjectPolitics.Reviewed(c)) local.LastForeignAgitationDay = c.ElapsedDays;
        if (!SubjectPolitics.Reviewed(c)) return;
        var end = (int)Math.Min(int.MaxValue, (long)c.ElapsedDays + Duration);
        (local.SubjectBackingTerms ??= new())[sponsor.Id] = new(local.OverlordId, end);
    }

    // No reliable date in legacy data means no open-ended pledge. A foreign
    // government must still exist, hold ground and be free to honour it.
    internal static bool Live(Campaign c, Nation local, int id)
    {
        if (!SubjectPolitics.Reviewed(c)) return true;
        if (local.SubjectBackingTerms is null || !local.SubjectBackingTerms.TryGetValue(id, out var term)) return false;
        if (!local.AnswersTo(term.SeniorId) || term.UntilDay <= c.ElapsedDays) return false;
        return Available(c, local, id);
    }

    private static bool Available(Campaign c, Nation local, int id)
    {
        if (id == local.Id || id == local.OverlordId) return false;
        if (c.Fallen.Contains(id)) return false;
        var sponsor = c.NationById(id);
        return sponsor is { IsSubject: false, RetiredDay: < 0, Population: > 0 } && c.HasOwnedLand(sponsor);
    }

    internal static void Refresh(Campaign c, Nation local)
    {
        if (!SubjectPolitics.Reviewed(c)) return;
        var backers = local.SubjectForeignBackers;
        for (int i = backers.Count - 1; i >= 0; i--)
        {
            if (Live(c, local, backers[i])) continue;
            local.SubjectBackingTerms?.Remove(backers[i]);
            backers.RemoveAt(i);
        }
        if (backers.Count == 0) local.SubjectBackingTerms = null;
    }

    internal static void Clear(Nation local)
    {
        local.SubjectForeignBackers.Clear();
        local.SubjectBackingTerms = null;
    }

    internal static void End(Campaign c, Nation local)
    {
        Clear(local);
        if (!SubjectPolitics.Reviewed(c)) return;
        local.LastForeignAgitationDay = -9999;
        local.SubjectLibertyModifier = 0f;
    }

    // A limit on automatic targeting, not a new veto on a player's paid action.
    internal static bool AiOpportunity(Campaign c, Nation sponsor, Nation local)
    {
        if (!SubjectPolitics.Reviewed(c) || sponsor.IsHuman) return true;
        var senior = c.NationById(local.OverlordId);
        if (senior is null || !SubjectPolitics.Receptive(c, senior, local)) return false;
        if ((long)c.ElapsedDays - local.LastForeignAgitationDay < c.Defines.SubjectInteractionCooldownDays) return false;
        foreach (var id in local.SubjectForeignBackers)
            if (Live(c, local, id)) return false;
        return Available(c, local, sponsor.Id);
    }

    internal static void CovertPressure(Campaign c, Nation sponsor, Nation target, CovertOperationDefinition operation)
    {
        if (target.IsSubject)
        {
            Targeted(c, sponsor, target, operation.Power);
            return;
        }
        foreach (var local in SubjectSystem.SubjectsOf(c, target))
        {
            if (SubjectPolitics.SharesPressure(c, target, local))
                Indirect(c, sponsor, local, operation);
        }
    }

    private static void Targeted(Campaign c, Nation sponsor, Nation local, float power)
    {
        if (!AiOpportunity(c, sponsor, local)) return;
        Increase(local, .18f * power);
        Record(c, sponsor, local);
    }

    private static void Indirect(Campaign c, Nation sponsor, Nation local, CovertOperationDefinition operation)
    {
        if (!AiOpportunity(c, sponsor, local)) return;
        var pressure = (operation.Effect == "opposition" ? .16f : .10f) * operation.Power;
        Increase(local, pressure);
        if (operation.Effect is "opposition" or "unrest") Record(c, sponsor, local, dated: false);
    }

    internal static void Direct(Campaign c, Nation sponsor, Nation local, float pressure)
    {
        if (!AiOpportunity(c, sponsor, local)) return;
        Increase(local, pressure);
        Record(c, sponsor, local, dated: false);
    }

    internal static float Pressure(Campaign c, Nation senior, Nation local, long population)
    {
        float total = 0f;
        foreach (var id in local.SubjectForeignBackers)
        {
            if (!Live(c, local, id)) continue;
            var sponsor = c.NationById(id);
            if (!Counts(c, senior, sponsor)) continue;
            float weight = M.Clamp(sponsor.Population / (float)population, .25f, 1.5f);
            total += .18f + .08f * weight;
        }
        return Math.Min(.55f, total);
    }

    private static bool Counts(Campaign c, Nation senior, Nation sponsor) =>
        sponsor is not null && sponsor.Id != senior.Id && !sponsor.IsSubject && c.HasOwnedLand(sponsor);

    private static void Increase(Nation local, float pressure)
    {
        local.SubjectLibertyModifier = MathF.Min(.95f, local.SubjectLibertyModifier + pressure);
        local.LibertyDesire = M.Clamp01(local.LibertyDesire + pressure);
    }
}

public static partial class CampaignFingerprint
{
    private static void MixSubjectPolitics(Defines rules, ref ulong hash)
    {
        if (!rules.SubjectPoliticalReview) return;
        MixText(ref hash, "subject_political_review");
        Mix(ref hash, rules.SubjectLocalConsent ? 1 : 0);
        Mix(ref hash, rules.HistoricalSubjectReviewDays);
    }

    private static void MixBackingTerms(Nation nation, ref ulong hash)
    {
        if (nation.SubjectBackingTerms is not { Count: > 0 } terms) return;
        MixText(ref hash, "subject_backing_terms");
        Mix(ref hash, terms.Count);
        foreach (var (id, term) in terms.OrderBy(pair => pair.Key))
        {
            Mix(ref hash, id);
            Mix(ref hash, term.SeniorId);
            Mix(ref hash, term.UntilDay);
        }
    }
}

public static partial class SaveSystem
{
    internal sealed partial class CampaignSave
    {
        public readonly record struct SubjectReview(bool LocalConsent, int ReviewDays);

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SubjectReview? SubjectReviewOverride;

        private void CaptureSubjectReview(Campaign c)
        {
            var rules = DefinesLayers.ForSave(c);
            if (rules.SubjectPoliticalReview)
                SubjectReviewOverride = new(rules.SubjectLocalConsent, rules.HistoricalSubjectReviewDays);
        }

        private void RestoreSubjectReview(Defines rules)
        {
            if (SubjectReviewOverride is not { } saved) return;
            rules.SubjectPoliticalReview = true;
            rules.SubjectLocalConsent = saved.LocalConsent;
            rules.HistoricalSubjectReviewDays = saved.ReviewDays;
        }
    }
}
