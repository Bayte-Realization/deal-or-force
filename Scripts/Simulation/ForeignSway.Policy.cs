// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public static partial class ForeignSway
{
    public const string InfluenceCategory = "Foreign influence";
    internal const string RegistryLaw = "foreign_agents_registry";
    internal const string MediaLimits = "media_ownership_limits";

    internal static bool LawUnavailable(Campaign world, string id) =>
        PoliticalPolicyCatalog.Find(id) is { Category: InfluenceCategory, Default: false } && !ResponsesOn(world);

    private static bool HostileVisitor(Campaign c, Nation home, int id)
    {
        if (!IsCountry(c, c.NationById(id))) return false;
        var pair = CampaignDiplomacy.Peek(c, home.Id, id);
        return pair is { Opinion: < 0 } or { Stance: DiplomaticStance.Rival or DiplomaticStance.AtWar };
    }

    /// <summary>One new response per foreign policy review, against the strongest
    /// eligible stake. A cooling relationship can stop a recurring expense.</summary>
    internal static void ReviewResponses(Campaign c, Nation home, float vigilance)
    {
        if (home.SwayStakes is not { Count: > 0 } rows || !ResponsesOn(c)) return;
        var d = c.Defines;
        SwayStake best = null;
        SwayAction action = default;
        foreach (var row in rows)
        {
            if (!(vigilance > 0f) || !HostileVisitor(c, home, row.Actor) || row.Stake < d.SwayAiCounterAt)
            {
                if (row.CounteredUntilDay >= 0) Issue(c, home, row, SwayAction.EndCounter);
                continue;
            }
            bool restrict = ConsiderRestriction(c, home, row, vigilance);
            if (best != null && best.Stake >= row.Stake) continue;
            if (restrict)
                action = SwayAction.Restrict;
            else if (Check(c, home.Id, row.Actor, SwayAction.Counter, "") == SwayRefusal.None)
                action = SwayAction.Counter;
            else continue;
            best = row;
        }
        if (best != null) Issue(c, home, best, action);
    }

    // Count opportunities before comparing candidates so the bench can distinguish
    // low pressure, a government's restraint and an unaffordable response.
    private static bool ConsiderRestriction(Campaign world, Nation home, SwayStake row, float vigilance)
    {
        var stats = world.SwayCounters;
        stats.HostileReviews++;
        stats.StrongestHostile = MathF.Max(stats.StrongestHostile, row.Stake);
        if (row.Stake >= world.Defines.SwayWeightAt) stats.WeightReviews++;
        if (row.Stake < world.Defines.SwayAiRestrictAt) return false;
        stats.RestrictionReviews++;
        if (!(vigilance >= 1f)) return false;
        stats.VigilantReviews++;
        if (Check(world, home.Id, row.Actor, SwayAction.Restrict, "") != SwayRefusal.None) return false;
        stats.AffordableReviews++;
        return true;
    }

    private static void Issue(Campaign c, Nation home, SwayStake row, SwayAction action) =>
        new SwayCommand { IssuerId = home.Id, TargetId = row.Actor, Action = action }.Apply(c);

    internal static bool WantsRegistry(Campaign c, Nation n)
    {
        if (n.SwayStakes is not { Count: > 1 } rows || !n.LawsActive || !ResponsesOn(c)) return false;
        if ((PoliticsCore.GovernmentOf(n)?.SwayOpenness ?? .7f) > .6f) return false;
        int hostile = 0;
        foreach (var row in rows)
            if (row.Stake > c.Defines.SwayWeightAt && HostileVisitor(c, n, row.Actor) && ++hostile == 2) return true;
        return false;
    }

    internal static bool ApplySwayLaws(Campaign c, Nation host) =>
        host is { LawsActive: true } && ResponsesOn(c) && c.FeatureEnabled("laws");

    private static PoliticalPolicy DomesticPolicy(Nation host) =>
        host.Laws.TryGetValue("nation:" + InfluenceCategory, out var selected) ?
            PoliticalPolicyCatalog.Find(selected.Id) : null;

    private static float ChannelFactor(PoliticalPolicy policy, string reach) =>
        policy is { SwayReach.Length: > 0 } && policy.SwayReach == reach ? policy.SwayGrowth : 1f;

    private static float ChannelFactor(Campaign c, Nation host, string reach) =>
        ApplySwayLaws(c, host) ? ChannelFactor(DomesticPolicy(host), reach) : 1f;

    private static bool Active(Nation host, string id) =>
        PoliticalPolicyCatalog.Find(id) is { } policy && PoliticalPolicies.Effective(host, policy)?.Id == id;

    internal static float PolicyFactor(Defines d, string id) => id switch
    {
        RegistryLaw => Nonnegative(d.SwayRegistryGrowth, .6f),
        MediaLimits => Nonnegative(d.SwayMediaLimitsGrowth, .5f),
        "media_directed" => Nonnegative(d.SwayDirectedGrowth, .3f),
        "media_plural" => Nonnegative(d.SwayPluralGrowth, 1.1f),
        _ => PoliticalPolicyCatalog.Find(id)?.SwayGrowth ?? 1f
    };

    internal static float RegistryExposure(Defines d) => Nonnegative(d.SwayRegistryExposure, 2f);

    internal static float GrowthFactor(Campaign c, Nation host, SwayProgramme programme)
    {
        if (!ApplySwayLaws(c, host)) return 1f;
        var d = c.Defines;
        var law = DomesticPolicy(host);
        float multiplier = law?.Id == RegistryLaw ? PolicyFactor(d, RegistryLaw) : ChannelFactor(law, programme.Reach);
        if (programme.Id != "presence") return multiplier;
        if (law?.Id == MediaLimits) multiplier *= PolicyFactor(d, MediaLimits);
        if (Active(host, "media_directed")) multiplier *= PolicyFactor(d, "media_directed");
        if (Active(host, "media_plural")) multiplier *= PolicyFactor(d, "media_plural");
        return multiplier;
    }

    internal static float ExposureFactor(Campaign c, Nation host, SwayProgramme programme = null)
    {
        if (!ApplySwayLaws(c, host)) return 1f;
        var law = DomesticPolicy(host);
        if (law?.Id == RegistryLaw) return RegistryExposure(c.Defines);
        return programme is { Covert: true } && law is { SwayReach.Length: > 0 } &&
            law.SwayReach == programme.Reach ? law.SwayExposure : 1f;
    }
}
