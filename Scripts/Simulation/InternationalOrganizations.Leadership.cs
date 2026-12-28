// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class InternationalOrganizations
{
    // The standing of a member must be the same in the dossier, the weekly review and the AI.
    // These two short reads never yield. A nested single-council lookup cannot invalidate an AI batch.
    [ThreadStatic] private static Dictionary<int, float> _singleWeights;
    [ThreadStatic] private static Dictionary<int, float> _agendaWeights;

    public static float Influence(Campaign c, InternationalOrganization o, Nation n)
    {
        if (c is null || o is null || !Eligible(c, n) || !o.Members.Contains(n.Id)) return 0f;
        float army = 0f;
        foreach (var a in c.Armies)
            if (a.NationId == n.Id) army += ArmyWeight(a);
        return InfluenceWithArmy(c, o, n, army);
    }

    private static float ArmyWeight(Army a) =>
        a.Divisions * a.Strength * Math.Max(.15f, a.Organisation);

    private static float InfluenceWithArmy(Campaign c, InternationalOrganization o, Nation n, float army)
    {
        var weight = Math.Max(0f, n.Gdp) * c.Defines.AiEconomicWeight + army;
        if (n.IsSubject) weight *= .5f;
        int unpaid = o.UnpaidWeeks.GetValueOrDefault(n.Id);
        if (unpaid > 0) weight *= MathF.Max(.25f, 1f - unpaid * .08f);
        return weight;
    }

    private static void AccumulateArmyWeights(Campaign c, Dictionary<int, float> weights)
    {
        if (weights.Count == 0) return;
        foreach (var army in c.Armies)
            if (weights.TryGetValue(army.NationId, out float value))
                weights[army.NationId] = value + ArmyWeight(army);
    }

    public static Nation Leader(Campaign c, InternationalOrganization o) => Leadership(c, o).Leader;
    public static Nation Challenger(Campaign c, InternationalOrganization o) => Leadership(c, o).Challenger;

    internal static (Nation Leader, Nation Challenger) Leadership(Campaign c, InternationalOrganization org,
        Dictionary<int, float> weights = null)
    {
        if (c == null || org == null || org.Dissolved || org.Members.Count == 0) return default;
        if (org.Members.Count == 1)
        {
            var single = c.NationById(org.Members[0]);
            return Eligible(c, single) ? (single, null) : default;
        }
        if (weights == null)
        {
            weights = _singleWeights ??= new Dictionary<int, float>();
            weights.Clear();
            foreach (int id in org.Members) weights[id] = 0f;
            AccumulateArmyWeights(c, weights);
        }
        var first = default(Candidate);
        var second = default(Candidate);
        foreach (int id in org.Members)
        {
            var n = c.NationById(id);
            if (!Eligible(c, n)) continue;
            var contender = new Candidate(n, InfluenceWithArmy(c, org, n, weights.GetValueOrDefault(id)));
            if (contender.AheadOf(first)) (first, second) = (contender, first);
            else if (contender.AheadOf(second)) second = contender;
        }
        bool contested = first.Score > .001f && second.Score >= first.Score * .55f;
        return (first.Member, contested ? second.Member : null);
    }

    private readonly record struct Candidate(Nation Member, float Score)
    {
        public bool AheadOf(Candidate other) => other.Member == null || Score > other.Score ||
            (Score == other.Score && Member.Id < other.Member.Id);
    }

    public static string PreferredDoctrine(Campaign c, InternationalOrganization o, Nation n)
    {
        const string fallback = "sovereign_equality";
        if (c == null || o == null || n == null) return fallback;
        string preferred = PreferredPolicy(o, n);
        if (Doctrine(preferred) != null) return preferred;
        return preferred == fallback ? "" : fallback;
    }

    private static string PreferredPolicy(InternationalOrganization org, Nation n)
    {
        if (Charter(org.CharterId)?.Defence == true) return "integrated_command";
        if (org.CharterId == "commodity_cartel") return "cartel_quotas";
        if (org.CharterId == "development" || n.NationalCourse.Dominant is "global_integration" or "market_reform")
            return "common_market";
        if (n.NationalCourse.Dominant == "sovereign_autonomy" || n.Ideology is "nationalism" or "traditionalism")
            return "sovereign_equality";
        return "sanctions_coordination";
    }
}
