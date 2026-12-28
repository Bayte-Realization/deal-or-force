// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class InternationalOrganizations
{
    [ThreadStatic] private static List<Nation> _sortedActiveNationsScratch;
    [ThreadStatic] private static Dictionary<int, int> _membershipCountScratch;

    private static void AiInitiatives(Campaign c, List<InternationalOrganization> active)
    {
        // The review runs synchronously. Keep the reusable array, but release
        // the countries and their relationships before this thread changes worlds.
        try { ReviewInitiatives(c, active); }
        finally { _sortedActiveNationsScratch?.Clear(); }
    }

    private static void ReviewInitiatives(Campaign c, List<InternationalOrganization> active)
    {
        active.RemoveAll(static org => org.Dissolved);
        if (active.Count > 1) active.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        List<Nation> nations = null;
        Dictionary<int, float> weights = null;
        foreach (var org in active)
        {
            if (Busy(org) || !AnyMemberDue(c, org)) continue;
            weights ??= AgendaWeights(c, active);
            var proposer = Proposer(c, org, weights);
            if (proposer == null || !Due(c, proposer.Id)) continue;
            if (ProposeDoctrine(c, org, proposer)) continue;
            nations ??= SortedActiveNations(c);
            ProposeExternalBusiness(c, org, proposer, nations);
        }
        if (MayFound(c, active.Count))
            FoundOne(c, active, nations ?? SortedActiveNations(c));
    }

    private static bool Busy(InternationalOrganization org) => org.Motion != null || org.Invitations.Count > 0;
    private static bool Due(Campaign c, int member) => (c.ElapsedDays + member) % 30 == 0;

    // A leader and the fallback speaker must both be members. On an empty agenda day
    // this check avoids visiting every army just to find that no speaker is due.
    private static bool AnyMemberDue(Campaign c, InternationalOrganization org)
    {
        foreach (int id in org.Members)
            if (Due(c, id)) return true;
        return false;
    }

    private static Dictionary<int, float> AgendaWeights(Campaign c, List<InternationalOrganization> active)
    {
        var weights = _agendaWeights ??= new Dictionary<int, float>();
        weights.Clear();
        foreach (var org in active)
        {
            if (Busy(org) || org.Members.Count <= 1 || !AnyMemberDue(c, org)) continue;
            foreach (int id in org.Members) weights[id] = 0f;
        }
        AccumulateArmyWeights(c, weights);
        return weights;
    }

    private static Nation Proposer(Campaign c, InternationalOrganization org, Dictionary<int, float> weights)
    {
        if (Leadership(c, org, weights).Leader is { IsHuman: false, IsSubject: false } lead) return lead;
        foreach (int id in org.Members)
            if (c.NationById(id) is { IsHuman: false, IsSubject: false } nominee && Eligible(c, nominee)) return nominee;
        return null;
    }

    private static bool ProposeDoctrine(Campaign c, InternationalOrganization org, Nation proposer)
    {
        if (!string.IsNullOrEmpty(org.DoctrineId)) return false;
        string preferred = PreferredDoctrine(c, org, proposer);
        if (string.IsNullOrEmpty(preferred) || Doctrine(preferred) == null) return false;
        new OrganizationCommand { IssuerId = proposer.Id, OrganizationId = org.Id,
            Action = "propose", Kind = "doctrine", Subject = preferred }.Apply(c);
        return org.Motion != null;
    }

    private static void ProposeExternalBusiness(Campaign c, InternationalOrganization org, Nation proposer, List<Nation> nations)
    {
        if (SanctionTarget(c, org, nations) is { } target)
        {
            new OrganizationCommand { IssuerId = proposer.Id, OrganizationId = org.Id,
                Action = "propose", Kind = "sanction", TargetId = target.Id }.Apply(c);
            if (org.Motion != null) return;
        }
        int limit = c.Defines.OrganicOrganizationReachEnabled ? Math.Clamp(c.Defines.AiOrganizationExpansionLimit, 2, 160) : 13;
        if (org.Members.Count >= limit) return;
        if (org.Budget > .05f && MostInNeed(c, org) is { } needy)
        {
            new OrganizationCommand { IssuerId = proposer.Id, OrganizationId = org.Id,
                Action = "propose", Kind = "grant", TargetId = needy.Id, Amount = org.Budget * .3f }.Apply(c);
            return;
        }
        if (c.ElapsedDays < org.FoundedDay + 180 || org.Cohesion < .5f) return;
        if (ExpansionPartner(c, org, proposer, nations) is { } partner)
            new OrganizationCommand { IssuerId = proposer.Id, OrganizationId = org.Id,
                Action = "propose", Kind = "admission", TargetId = partner.Id }.Apply(c);
    }

    private static Nation SanctionTarget(Campaign c, InternationalOrganization org, List<Nation> nations)
    {
        bool CandidateForEmbargo(Nation target) =>
            Eligible(c, target) && !org.Members.Contains(target.Id) && Unsanctioned(c, org, target);

        // A recent nuclear first use takes precedence over aggression against members.
        foreach (var nation in nations)
            if (c.ElapsedDays - nation.NuclearFirstUseDay < c.Defines.NuclearShadowDays && CandidateForEmbargo(nation))
                return nation;
        foreach (var war in Warfare.LiveWars(c))
        {
            if (war.Ended || war.CivilConflict || !HasDefender(c, org, war)) continue;
            var attacker = c.NationById(war.AttackerId);
            if (CandidateForEmbargo(attacker)) return attacker;
        }
        return null;
    }

    private static bool HasDefender(Campaign c, InternationalOrganization org, StrategicWar war)
    {
        foreach (int member in org.Members)
            if (war.IsDefending(member) && Eligible(c, c.NationById(member))) return true;
        return false;
    }

    private static Nation MostInNeed(Campaign c, InternationalOrganization org)
    {
        Nation chosen = null;
        float lowest = float.PositiveInfinity;
        foreach (int member in org.Members)
        {
            var n = c.NationById(member);
            if (!Eligible(c, n) || !(n.Treasury < lowest && n.Treasury < Math.Max(1f, n.Gdp * .002f))) continue;
            chosen = n;
            lowest = n.Treasury;
        }
        return chosen;
    }

    private static Nation ExpansionPartner(Campaign c, InternationalOrganization org, Nation proposer, List<Nation> nations)
    {
        foreach (var n in nations)
        {
            if (n.IsSubject || !Eligible(c, n) || org.Members.Contains(n.Id) || org.Suspended.ContainsKey(n.Id)) continue;
            if ((CampaignDiplomacy.Peek(c, proposer.Id, n.Id)?.Opinion ?? 0) < 40) continue;
            if (OrganizationDynamics.ExpansionRelevant(c, org, proposer, n) && WouldJoin(c, org, n)) return n;
        }
        return null;
    }

    /// <summary>
    /// Whether most of the assembly does not yet hold an embargo on <paramref name="target"/>. Not
    /// "every member": a member friendly to the target lifts its own embargo the week after a vote,
    /// and an assembly that re-voted until it had none was voting the same sanctions every month.
    /// </summary>
    private static bool Unsanctioned(Campaign c, InternationalOrganization org, Nation target)
    {
        var members = 0;
        var holding = 0;
        foreach (var id in org.Members)
        {
            if (id == target.Id || !Eligible(c, c.NationById(id))) continue;
            members++;
            if (CampaignDiplomacy.Peek(c, id, target.Id)?.EmbargoBy(id) == true) holding++;
        }
        return members > 0 && holding * 2 < members;
    }

    private static List<Nation> SortedActiveNations(Campaign c)
    {
        var list = _sortedActiveNationsScratch ??= new List<Nation>();
        list.Clear();
        var active = c.ActiveNations;
        for (var i = 0; i < active.Count; i++)
            list.Add(active[i]);
        if (list.Count > 1) list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    private static bool MayFound(Campaign c, int count) =>
        c.Defines.AiMayFoundOrganizations && c.ElapsedDays >= 365 &&
        count < Math.Clamp(c.Defines.AiOrganizationWorldLimit, 0, 100);

    private static void FoundOne(Campaign c, List<InternationalOrganization> active, List<Nation> nations)
    {
        var counts = _membershipCountScratch ??= new Dictionary<int, int>();
        counts.Clear();
        foreach (var org in active)
            foreach (int id in org.Members) counts[id] = counts.GetValueOrDefault(id) + 1;

        foreach (var n in nations)
        {
            if (!ReadyToFound(c, n, counts.GetValueOrDefault(n.Id), active)) continue;
            var friend = FoundingPartner(c, n, nations, counts, active);
            if (friend == null) continue;
            string charter = ChooseCharter(c, n, friend, active);
            string name = OrganizationDynamics.DetermineOrganizationName(c, charter, n, friend, new[] { n, friend });
            if (NameUsed(active, name)) continue;
            var command = new FoundCooperationForumCommand
                { IssuerId = n.Id, TargetId = friend.Id, CharterId = charter, OrganizationName = name };
            command.Apply(c);
            if (command.Changed) break;
        }
    }

    private static bool NameUsed(List<InternationalOrganization> organizations, string name)
    {
        foreach (var org in organizations)
            if (!org.Dissolved && string.Equals(org.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool ReadyToFound(Campaign c, Nation n, int memberships, List<InternationalOrganization> active)
    {
        if ((c.ElapsedDays + n.Id) % 365 != 0 && (c.ElapsedDays + n.Id * 13) % 90 != 0) return false;
        if (n.IsHuman || n.IsSubject || n.Stability < .55f || n.Treasury < Math.Max(1, n.Gdp * .005f)) return false;
        if (!Eligible(c, n)) return false;
        if (!c.Defines.OrganicOrganizationReachEnabled) return memberships == 0;
        if (memberships >= MembershipLimit(c)) return false;
        float cost = c.Defines.AiOrganizationFoundingPoliticalCost;
        if (!float.IsFinite(cost) || !float.IsFinite(n.PoliticalPoints) || n.PoliticalPoints < Math.Max(0, cost)) return false;
        foreach (var org in active)
            if (org.FounderId == n.Id && org.FoundedDay > 0) return false;
        return true;
    }

    private static int MembershipLimit(Campaign c) => Math.Clamp(c.Defines.OrganizationMembershipLimit, 1, 30);

    private static Nation FoundingPartner(Campaign c, Nation n, List<Nation> nations,
        Dictionary<int, int> counts, List<InternationalOrganization> active)
    {
        bool organic = c.Defines.OrganicOrganizationReachEnabled;
        int limit = MembershipLimit(c);
        Nation friend = null;
        foreach (var other in nations)
        {
            if (other.Id == n.Id || other.IsSubject || counts.GetValueOrDefault(other.Id) >= limit) continue;
            if ((CampaignDiplomacy.Peek(c, n.Id, other.Id)?.Opinion ?? 0) < 40) continue;
            if (!Eligible(c, other) || CampaignDiplomacy.AtWar(c, n.Id, other.Id)) continue;
            if (!OrganizationDynamics.FoundingRelevant(c, n, other)) continue;
            if (!organic) return other; // Sorted by id, so this is the oldest tie-break.
            if (AlreadyCooperating(active, n.Id, other.Id)) continue;
            if (friend == null || other.Gdp > friend.Gdp) friend = other;
        }
        return friend;
    }

    private static bool AlreadyCooperating(List<InternationalOrganization> active, int a, int b)
    {
        foreach (var org in active)
            if (org.CharterId == "cooperation" && org.Cohesion >= .5f && org.Members.Contains(a) && org.Members.Contains(b))
                return true;
        return false;
    }

    private static string ChooseCharter(Campaign c, Nation n, Nation friend, List<InternationalOrganization> active)
    {
        bool defence = false, development = false;
        foreach (var org in active)
        {
            if (!org.Members.Contains(n.Id) || !org.Members.Contains(friend.Id)) continue;
            defence |= Charter(org.CharterId)?.Defence == true;
            development |= org.CharterId == "development";
        }
        if (!defence && NeedsJointDefence(c, n, friend)) return "collective_defence";
        if (!development && (n.TradeDependenceOn(friend.Id) >= .03f || friend.TradeDependenceOn(n.Id) >= .03f))
            return "development";
        return "cooperation";
    }

    private static bool NeedsJointDefence(Campaign c, Nation n, Nation friend)
    {
        if (OrganizationDynamics.SharedThreat(c, n, friend)) return true;
        bool military = n.NationalCourse.Dominant is "militarism" or "great_power" or "expansionism" or "forward_defense";
        return military && CampaignDiplomacy.Peek(c, n.Id, friend.Id)?.Stance == DiplomaticStance.Allied;
    }
}
