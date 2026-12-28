// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class InternationalOrganizations
{
    public static string Refusal(Campaign c, OrganizationCommand cmd)
    {
        if (c == null || !c.FeatureEnabled("organizations")) return Loc.Get("International organizations are disabled.");
        var n = c.NationById(cmd.IssuerId);
        if (!Eligible(c, n)) return Loc.Get("Only a country with land of its own can take part.");
        // A dissolved fund can still receive repayments.
        if (cmd.Action == OrganizationLoans.Repayment) return OrganizationLoans.Repay(c, cmd, n, commit: false);
        if (cmd.Action == "create") return CreationRefusal(c, cmd, n);

        var org = c.Organizations.Find(o => o.Id == cmd.OrganizationId && !o.Dissolved);
        if (org == null || Charter(org.CharterId) == null) return Loc.Get("That organization no longer exists.");
        bool member = org.Members.Contains(n.Id);
        return cmd.Action switch
        {
            "request_membership" => ApplicationRefusal(c, org, n),
            "withdraw_application" => WithdrawalRefusal(c, org, n, member),
            "join" or "decline" => InvitationRefusal(c, org, n, cmd.Action == "join"),
            "leave" when member || org.Suspended.ContainsKey(n.Id) => "",
            _ when !member => Loc.Get("Only members can decide the organization's affairs."),
            "demand_terms" => OrganizationCrises.DemandRefusal(c, org, n),
            "concede" => OrganizationCrises.ConcedeRefusal(c, org, n),
            "defend" => DefenceRefusal(c, org, n, cmd.WarId),
            "vote" => VoteRefusal(c, org.Motion, cmd.MotionId),
            "propose" => ProposalRefusal(c, org, cmd, n),
            _ => Loc.Get("Unknown organization action.")
        };
    }

    private static bool AtMembershipLimit(Campaign c, int nationId)
    {
        int left = MembershipLimit(c);
        foreach (var org in c.Organizations)
        {
            if (org.Dissolved || !org.Members.Contains(nationId)) continue;
            if (--left == 0) return true;
        }
        return false;
    }

    private static string CreationRefusal(Campaign c, OrganizationCommand cmd, Nation n)
    {
        float deposit = c.Defines.OrganizationFoundingDeposit;
        if (!float.IsFinite(n.Treasury) || !float.IsFinite(deposit)) return Loc.Get("Invalid treasury or deposit.");
        float price = FoundingPoliticalCost(c);
        if (!float.IsFinite(price) || price < 0 || !float.IsFinite(n.PoliticalPoints))
            return Loc.Get("Invalid political capital or founding cost.");
        if (Charter(cmd.CharterId) == null) return Loc.Get("Choose an organization charter.");
        string name = cmd.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || cmd.Name.Any(char.IsControl))
            return Loc.Get("Use a name of 1 to 80 characters.");
        if (NameUsed(c.Organizations, name)) return Loc.Get("An organization already uses that name.");
        if (AtMembershipLimit(c, n.Id)) return Loc.Get("This country's organization membership limit is reached.");
        if (n.Treasury < Math.Max(0, deposit)) return Loc.Get("Not enough treasury for the founding deposit.");
        return n.PoliticalPoints < price ? Loc.Get("Not enough political capital to found an organization.") : "";
    }

    private static string ApplicationRefusal(Campaign c, InternationalOrganization org, Nation n)
    {
        if (org.Members.Contains(n.Id) || org.Invitations.Contains(n.Id))
            return Loc.Get("That country is already a member or invited.");
        if (org.Suspended.ContainsKey(n.Id)) return Loc.Get("Your country's seat is suspended; only the assembly can give it back.");
        string error = AccessionRefusal(c, org, n);
        if (error.Length > 0) return error;
        if (org.Motion != null) return Loc.Get("Finish the current assembly vote first.");
        int wait = n.DecisionAvailableDay.GetValueOrDefault(ApplicationKey(org.Id)) - c.ElapsedDays;
        return wait > 0 ? Loc.Format("Another membership application can be submitted in {0} days.", wait) : "";
    }

    private static string AccessionRefusal(Campaign c, InternationalOrganization org, Nation n)
    {
        if (AtMembershipLimit(c, n.Id)) return Loc.Get("This country's organization membership limit is reached.");
        return FightingMember(c, org, n.Id) ? Loc.Get("A country cannot join while fighting a member.") : "";
    }

    private static string InvitationRefusal(Campaign c, InternationalOrganization org, Nation n, bool joining)
    {
        if (org.Members.Contains(n.Id) || !org.Invitations.Contains(n.Id)) return Loc.Get("There is no approved invitation to answer.");
        return joining ? AccessionRefusal(c, org, n) : "";
    }

    private static string WithdrawalRefusal(Campaign c, InternationalOrganization org, Nation n, bool member)
    {
        var application = org.Motion;
        bool applicant = application?.Kind == "admission" && application.ProposerId == n.Id && application.TargetId == n.Id;
        if (member || !applicant) return Loc.Get("Your country has no pending membership application here.");
        return application.EndsDay <= c.ElapsedDays ? Loc.Get("That assembly vote is closed.") : "";
    }

    private static string DefenceRefusal(Campaign c, InternationalOrganization org, Nation n, int warId)
    {
        var war = c.Wars.Find(w => w.Id == warId && !w.Ended);
        bool callable = war != null && !war.CivilConflict && !war.Limited && !war.Involves(n.Id);
        if (!callable || Charter(org.CharterId)?.Defence != true || org.Cohesion < .25f || !HasDefender(c, org, war))
            return Loc.Get("There is no active collective-defence call for this country.");
        foreach (int enemy in war.EnemiesOf(war.DefenderId))
            if (!CampaignDiplomacy.CanDeclareWar(c, n.Id, enemy, out var why, onOwnInitiative: false)) return why;
        return "";
    }

    private static string VoteRefusal(Campaign c, OrganizationMotion vote, int id) =>
        vote == null || vote.Id != id || vote.EndsDay <= c.ElapsedDays ? Loc.Get("That assembly vote is closed.") : "";

    private static string ProposalRefusal(Campaign c, InternationalOrganization org, OrganizationCommand cmd, Nation n)
    {
        if (org.Motion != null) return Loc.Get("Finish the current assembly vote first.");
        if (cmd.Kind == "doctrine")
        {
            if (Doctrine(cmd.Subject) == null) return Loc.Get("Choose an organization doctrine.");
            return string.Equals(org.DoctrineId, cmd.Subject, StringComparison.OrdinalIgnoreCase)
                ? Loc.Get("That doctrine is already in force.") : "";
        }
        var target = c.NationById(cmd.TargetId);
        if (cmd.Kind == OrganizationLoans.Kind)
            return OrganizationLoans.Refusal(c, org, target, n.Id, cmd.Amount, FundTerms.From(cmd));
        if (!Eligible(c, target)) return Loc.Get("Choose a living country.");
        return cmd.Kind switch
        {
            "suspend" or "expel" or "readmit" => SeatRefusal(org, cmd, n.Id),
            "admission" => AdmissionRefusal(c, org, target.Id),
            "sanction" or "lift_sanction" => SanctionRefusal(c, org, target.Id, cmd.Kind == "sanction"),
            _ => GrantRefusal(org, cmd, target)
        };
    }

    private static string SeatRefusal(InternationalOrganization org, OrganizationCommand cmd, int issuer)
    {
        int id = cmd.TargetId;
        if (id == issuer) return Loc.Get("A member cannot table a motion on its own seat.");
        bool seated = org.Members.Contains(id);
        bool suspended = org.Suspended.ContainsKey(id);
        return cmd.Kind switch
        {
            "suspend" when !seated => Loc.Get("Only a seated member can be suspended."),
            "suspend" when org.Members.Count < 3 => Loc.Get("Too few members to sit in judgement of one of them."),
            "expel" when !seated && !suspended => Loc.Get("Only a member can be expelled."),
            "readmit" when !suspended => Loc.Get("That country's seat is not suspended."),
            _ => ""
        };
    }

    private static string AdmissionRefusal(Campaign c, InternationalOrganization org, int id)
    {
        if (org.Members.Contains(id) || org.Invitations.Contains(id)) return Loc.Get("That country is already a member or invited.");
        if (org.Suspended.ContainsKey(id)) return Loc.Get("That country's seat is suspended; vote to give it back instead.");
        return FightingMember(c, org, id) ? Loc.Get("A country cannot join while fighting a member.") : "";
    }

    // A former issuer can still have an old embargo to lift. A lift requires an existing embargo.
    private static bool CanChangeEmbargo(Campaign c, int member, int target, bool impose)
    {
        if (member == target || (impose && !Eligible(c, c.NationById(member)))) return false;
        return (CampaignDiplomacy.Peek(c, member, target)?.EmbargoBy(member) == true) != impose;
    }

    private static string SanctionRefusal(Campaign c, InternationalOrganization org, int target, bool impose)
    {
        if (impose && org.Members.Contains(target))
            return Loc.Get("An organization cannot vote collective sanctions against its own member.");
        foreach (int id in org.Members)
            if (CanChangeEmbargo(c, id, target, impose)) return "";
        return impose ? Loc.Get("Every member already enforces an embargo on that country.")
            : Loc.Get("No member is enforcing an embargo on that country.");
    }

    private static string GrantRefusal(InternationalOrganization org, OrganizationCommand cmd, Nation target)
    {
        if (cmd.Kind != "grant" || !org.Members.Contains(target.Id)) return Loc.Get("A common-fund grant must name a member.");
        return AffordableGrant(org, target, cmd.Amount) ? "" : Loc.Get("The grant must fit the existing common fund.");
    }

    private static bool AffordableGrant(InternationalOrganization org, Nation target, float amount) =>
        float.IsFinite(amount) && amount > 0 && amount <= org.Budget && float.IsFinite(target.Treasury + amount);
}
