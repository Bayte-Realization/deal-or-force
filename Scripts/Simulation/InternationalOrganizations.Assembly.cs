// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

internal sealed partial class CampaignCaches
{
    // Both iterators can yield to another campaign on the same thread.
    internal readonly List<InternationalOrganization> DailyAssemblies = new();
    internal readonly List<InternationalOrganization> WeeklyAssemblies = new();
}

public static partial class InternationalOrganizations
{
    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>Service existing contracts even if the scenario has disabled new business.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        bool enabled = c.FeatureEnabled("organizations");
        if (enabled && c.ElapsedDays > 0 && c.ElapsedDays % 365 == 0) RemoveExpired(c);
        var active = c.Caches.DailyAssemblies;
        active.Clear();
        foreach (var org in c.Organizations)
        {
            OrganizationLoans.Service(c, org);
            if (enabled && !org.Dissolved) active.Add(org);
        }
        if (!enabled) yield break;

        try
        {
            for (int i = 0; i < active.Count; i++)
            {
                if ((i + 1) % 4 == 0 && Campaign.StageOverdue()) yield return 0;
                ReviewAssembly(c, active[i]);
            }
            AiInitiatives(c, active);
        }
        finally { active.Clear(); }
    }

    private static void RemoveExpired(Campaign c)
    {
        for (int i = c.Organizations.Count - 1; i >= 0; i--)
        {
            var org = c.Organizations[i];
            if (!org.Dissolved || org.Members.Count > 0 || org.Motion != null) continue;
            if (!(MathF.Abs(org.Budget) <= .001f) || OrganizationLoans.HasDebt(org)) continue;
            if (c.ElapsedDays - Math.Max(org.LastReviewDay, org.FoundedDay) > 3650)
                c.Organizations.RemoveAt(i);
        }
    }

    private static void ReviewAssembly(Campaign c, InternationalOrganization org)
    {
        // A live mod reload can remove the charter. Freeze the institution in that case.
        if (org.Dissolved || org.LastReviewDay == c.ElapsedDays || Charter(org.CharterId) is not { } charter) return;
        org.LastReviewDay = c.ElapsedDays;
        if (org.Invitations.Count > 0) AnswerInvitations(c, org);
        int age = c.ElapsedDays - org.FoundedDay;
        if (age > 0 && age % 7 == 0) CloseWeek(c, org);
        if (org.Motion is { } motion) ReviewMotion(c, org, charter, motion);
    }

    private static void AnswerInvitations(Campaign c, InternationalOrganization org)
    {
        // Each reply removes its invitation. Retain the original arrival order.
        foreach (int id in org.Invitations.ToArray())
        {
            if (DiplomaticDelegate(c, id) is not { } target) continue;
            new OrganizationCommand { IssuerId = id, OrganizationId = org.Id,
                Action = WouldJoin(c, org, target) ? "join" : "decline" }.Apply(c);
        }
    }

    private static void CloseWeek(Campaign c, InternationalOrganization org)
    {
        OrganizationLedger.Close(c, org);
        bool assessed = false, unpaid = false;
        foreach (int id in org.Members)
        {
            var n = c.NationById(id);
            if (!Eligible(c, n)) continue;
            assessed = true;
            if (!CollectDues(c, org, n)) unpaid = true;
        }
        if (!assessed) return;
        float change = unpaid ? -Math.Max(0, c.Defines.OrganizationArrearsCohesionLoss) : .002f;
        org.Cohesion = Math.Clamp(org.Cohesion + change, 0, 1);
    }

    private static bool CollectDues(Campaign c, InternationalOrganization org, Nation n)
    {
        float dues = Dues(c, org, n);
        if (!float.IsFinite(dues) || n.Treasury < dues)
        {
            org.UnpaidWeeks[n.Id] = org.UnpaidWeeks.GetValueOrDefault(n.Id) + 1;
            return false;
        }
        if (!float.IsFinite(n.Treasury) || !float.IsFinite(org.Budget + dues)) return false;
        float before = n.Treasury;
        n.Treasury -= dues;
        org.Budget += dues;
        OrganizationLedger.Book(org, OrganizationFlow.Dues, dues);
        org.UnpaidWeeks[n.Id] = 0;
        MoneyLedger.Book(n, MoneyFlow.Organizations, n.Treasury - before);
        return true;
    }

    private static void ReviewMotion(Campaign c, InternationalOrganization org, OrganizationCharter charter, OrganizationMotion m)
    {
        foreach (int id in org.Members)
        {
            // The seat can survive a temporary loss of statehood. Its vote cannot.
            if (!Eligible(c, c.NationById(id)))
            {
                m.Votes.Remove(id);
                continue;
            }
            if (m.Votes.ContainsKey(id)) continue;
            if (DiplomaticDelegate(c, id) is { } voter)
                m.Votes[id] = AiVote(c, org, voter, m);
        }
        if (c.ElapsedDays < m.EndsDay) return;

        bool carried = CountVotes(c, org, charter, m, out int yes, out int voters);
        bool passed = carried && Enact(c, org, m);
        org.LastOutcome = m.Kind + (passed ? "_passed" : "_rejected");
        org.LastYes = yes;
        org.LastVoters = voters;
        org.Motion = null;
        c.MarkStrategicChange();
    }

    private static bool CountVotes(Campaign c, InternationalOrganization org, OrganizationCharter charter,
        OrganizationMotion m, out int yes, out int voters)
    {
        if (m.Kind is "suspend" or "expel" or "readmit")
            return OrganizationDiscipline.Carried(c, org, m, out yes, out voters);
        CountEligibleVotes(c, org, m, out yes, out voters);
        return voters > 0 && (charter.Unanimity ? yes == voters : yes > voters / 2);
    }

    // Abstaining members count towards the majority. A member unable to issue
    // the vote command must not cast a deciding ballot or veto unanimity.
    internal static void CountEligibleVotes(Campaign c, InternationalOrganization org,
        OrganizationMotion m, out int yes, out int voters, int excluded = -1)
    {
        yes = voters = 0;
        foreach (int id in org.Members)
        {
            if (id == excluded || !Eligible(c, c.NationById(id))) continue;
            voters++;
            if (m.Votes.GetValueOrDefault(id)) yes++;
        }
    }

    // Eligibility, funds and wars can change during voting. Only report an enacted decision as passed.
    private static bool Enact(Campaign c, InternationalOrganization org, OrganizationMotion m)
    {
        if (m.Kind == "doctrine") return AdoptDoctrine(c, org, m);
        var target = c.NationById(m.TargetId);
        if (!Eligible(c, target)) return false;
        if (m.Kind is "suspend" or "expel" or "readmit") return OrganizationDiscipline.Carry(c, org, m);
        if (m.Kind == OrganizationLoans.Kind) return OrganizationLoans.Issue(c, org, m, target);
        return m.Kind switch
        {
            "admission" => Invite(c, org, m.TargetId),
            "grant" => PayGrant(org, target, m.Amount),
            "sanction" or "lift_sanction" => ChangeSanctions(c, org, m),
            _ => false
        };
    }

    private static bool AdoptDoctrine(Campaign c, InternationalOrganization org, OrganizationMotion m)
    {
        if (Doctrine(m.Subject) is not { } doc) return false;
        org.DoctrineId = doc.Id;
        var proposer = ResolutionSpeaker(c, org, m);
        if (proposer != null)
            c.Chronicle.Record(c, "organization_doctrine", proposer.Id, -1, DisplayName(c, org), doc.Name);
        return true;
    }

    private static bool Invite(Campaign c, InternationalOrganization org, int target)
    {
        if (AdmissionRefusal(c, org, target).Length > 0) return false;
        org.Invitations.Add(target);
        return true;
    }

    private static bool FightingMember(Campaign c, InternationalOrganization org, int target)
    {
        foreach (int member in org.Members)
            if (CampaignDiplomacy.AtWar(c, member, target)) return true;
        return false;
    }

    private static bool PayGrant(InternationalOrganization org, Nation target, float amount)
    {
        if (!org.Members.Contains(target.Id) || !AffordableGrant(org, target, amount)) return false;
        org.Budget -= amount;
        target.Treasury += amount;
        OrganizationLedger.Book(org, OrganizationFlow.Grants, -amount);
        MoneyLedger.Book(target, MoneyFlow.Organizations, amount);
        return true;
    }

    private static Nation ResolutionSpeaker(Campaign c, InternationalOrganization org, OrganizationMotion m)
    {
        var proposer = c.NationById(m.ProposerId);
        return Eligible(c, proposer) && org.Members.Contains(proposer.Id) ? proposer : Leader(c, org);
    }

    private static bool ChangeSanctions(Campaign c, InternationalOrganization org, OrganizationMotion m)
    {
        bool imposing = m.Kind == "sanction";
        if (imposing && org.Members.Contains(m.TargetId)) return false;
        bool changed = false;
        foreach (int member in org.Members)
        {
            if (!CanChangeEmbargo(c, member, m.TargetId, imposing)) continue;
            var rel = CampaignDiplomacy.Get(c, member, m.TargetId);
            if (rel == null) continue;
            changed = true;
            if (member == rel.A) rel.EmbargoByA = imposing;
            else rel.EmbargoByB = imposing;
            if (imposing)
            {
                AgreementSystem.End(c, rel, AgreementSystem.TradeEnd.Sanctioned);
                OpinionSystem.Remember(c, rel, "embargoed_us");
            }
            else if (!rel.EmbargoByA && !rel.EmbargoByB)
                OpinionSystem.Forget(c, rel, "embargoed_us");
        }
        if (!changed || !imposing) return changed;
        var actor = ResolutionSpeaker(c, org, m);
        if (actor != null)
            c.Chronicle.Record(c, "organization_sanction", actor.Id, m.TargetId, DisplayName(c, org));
        return true;
    }
}
