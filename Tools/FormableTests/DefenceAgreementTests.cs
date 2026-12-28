// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class DefenceAgreementTests
{
    [TestSuite("--defence-agreement-only", IncludeInDefaultRun = true, Order = 3994,
        Description = "Independent defence charters, agreements after refusal and genuine calls to arms")]
    public static void Run()
    {
        CharterAndAlliance();
        Abandonment();
        LateCharter();
        InactivePact();
        Commitments();
    }

    private static void Check(bool ok, string meaning)
    {
        if (!ok) throw new Exception("defence agreement: " + meaning);
        Console.WriteLine("PASS defence agreement: " + meaning);
    }

    private static Campaign World()
    {
        var c = WarDeclarationTests.Rack(false);
        c.FeatureOverrides["organizations"] = true;
        c.Defines.AiMayFoundOrganizations = true;
        return c;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, (long)day * 24L);

    private static void CharterAndAlliance()
    {
        var c = World();
        var partners = new[] { c.Nations[1], c.Nations[3], c.Nations[5] };
        var bond = CampaignDiplomacy.Get(c, 1, 3);
        Day(c, 12);
        AllianceSystem.Sign(c, bond, partners[0], partners[1]);
        var old = bond.AllianceSinceDay;
        var org = OrganizationDynamics.FoundBloc(c, "collective_defence", partners[0], partners);
        Check(org is not null && InternationalOrganizations.DefencePartners(c, 5).Contains(1),
            "a newly founded collective pact grants genuine defensive support");
        Check(CampaignDiplomacy.Peek(c, 1, 5)?.Stance != DiplomaticStance.Allied &&
            CampaignDiplomacy.Peek(c, 3, 5)?.Stance != DiplomaticStance.Allied,
            "a shared charter grants no bilateral alliances");
        Check(bond.AllianceSinceDay == old, "admission does not restart a signed agreement");
        OrganizationDiscipline.Withdraw(c, org, partners[1], "organization_left");
        Check(!InternationalOrganizations.DefencePartners(c, 1).Contains(3) &&
            bond.Stance == DiplomaticStance.Allied && OpinionSystem.Has(bond, "alliance"),
            "withdrawing from a charter keeps the separate agreement");
        var other = CampaignDiplomacy.Get(c, 1, 5);
        AllianceSystem.Sign(c, other, partners[0], partners[2]);
        OrganizationDynamics.DissolveNow(c, org);
        Check(other.Stance == DiplomaticStance.Allied && !InternationalOrganizations.HasDefencePartner(c, 1, 5),
            "dissolution does not annul a bilateral treaty");
    }

    private static void Abandonment()
    {
        var c = World();
        var actor = c.Nations[3];
        var caller = c.Nations[1];
        var bond = CampaignDiplomacy.Get(c, caller.Id, actor.Id);
        Day(c, 130);
        AllianceSystem.Sign(c, bond, caller, actor);
        bond.AllianceProgram = "exercise";
        bond.AllianceProgramSponsor = actor.Id;
        bond.AllianceProgramPausedDay = c.ElapsedDays;
        bond.GuaranteeByB = true;
        actor.Prestige = 80;
        var before = actor.Stability;
        DefencePromise.Break(c, actor, caller.Id, bond);
        Check(!bond.GuaranteeByB && bond.Stance == DiplomaticStance.Neutral &&
            string.IsNullOrEmpty(bond.AllianceProgram) && bond.AllianceProgramSponsor < 0 &&
            bond.AllianceProgramPausedDay < 0 && bond.AllianceSinceDay < 0,
            "abandonment clears the joint project and start dates");
        Check(bond.AllianceRefusedDay == 130 && bond.LastActionDay == 130 &&
            OpinionSystem.Has(bond, "abandoned_us") && !OpinionSystem.Has(bond, "broke_our_alliance") &&
            !OpinionSystem.Has(bond, "alliance"), "one grievance, one cooldown and no stale alliance opinion");
        Check(actor.Stability == before - c.Defines.BrokenPromiseStabilityCost &&
            actor.Prestige == 80 - DefencePromise.PrestigeCost &&
            c.Chronicle.Entries.Count(e => e.Kind == "alliance_ended" && e.ActorId == 3 && e.TargetId == 1) == 1,
            "the refusal is announced once and the cost is charged once");
        Day(c, 131);
        Check(!AllianceSystem.CanProposeQuiet(c, caller, actor, preview: true), "no next-day replacement agreement");
        Day(c, 130 + c.Defines.AllianceRefusalDays);
        Check(AllianceSystem.CanProposeQuiet(c, caller, actor, preview: true), "ordinary cooldown expires");
    }

    private static void LateCharter()
    {
        var c = World();
        c.Nations[5].IsHuman = true;
        c.Nations[0].IsHuman = true;
        new DeclareWarCampaignCommand { IssuerId = 0, TargetId = 1 }.Apply(c);
        Check(!c.InterventionRequests.Any(x => x.DonorId == 5), "an unrelated human country was not called");
        var org = InternationalOrganizations.Seed(c, "New shield", "collective_defence", new[] { 1, 5 });
        var war = c.Wars.Single(w => w.AttackerId == 0 && w.DefenderId == 1);
        Day(c, Math.Clamp(c.Defines.InterventionReviewDays, 1, 365));
        WarInterventions.Tick(c);
        WarInterventions.Tick(c);
        var call = c.InterventionRequests.SingleOrDefault(x => x.DonorId == 5 && x.RequesterId == 1);
        Check(org is not null && call is { State: WarInterventionState.Pending } && !war.Involves(5),
            "a new charter puts one actual defensive call in the inbox without automatic entry");
        var decision = CampaignFingerprint.ForCall(c, call);
        org.Cohesion = .24f;
        Check(CampaignFingerprint.ForCall(c, call) != decision,
            "declining costs change when the pact becomes inactive");
    }

    private static void InactivePact()
    {
        var c = World();
        var first = InternationalOrganizations.Seed(c, "Pact", "collective_defence", new[] { 1, 5 });
        var second = InternationalOrganizations.Seed(c, "Another pact", "collective_defence", new[] { 1, 3, 5 });
        first.Cohesion = .24f;
        second.Cohesion = .25f;
        Check(DefencePromise.Read(c, 5, 1, true).Charters == 1, "only the active charter counts at the exact threshold");
        Check(!DefencePromise.Read(c, 5, 1, false).Binding, "a charter alone never binds the attacking side");
        c.FeatureOverrides["organizations"] = false;
        Check(!DefencePromise.Read(c, 5, 1, true).Binding, "a disabled system contributes no promises");
        c.FeatureOverrides["organizations"] = true;
        DefencePromise.Break(c, c.Nations[5], 1, CampaignDiplomacy.Get(c, 5, 1));
        Check(first.Cohesion == .24f && second.Cohesion == .25f - DefencePromise.CohesionCost,
            "only the binding organisation loses cohesion");
    }

    private static void Commitments()
    {
        var c = World();
        c.Defines.AllyRivalShift = true;
        var a = c.Nations[0];
        var b = c.Nations[5];
        var r = CampaignDiplomacy.Get(c, 0, 5);
        var members = new[] { c.Nations[1], a };
        r.Opinion = -100;
        Check(!OrganizationDynamics.CompatibleDefenders(c, members, b),
            "the founder cannot sign up its friends against an unwilling fellow member");
        r.Opinion = 60;
        Check(OrganizationDynamics.CompatibleDefenders(c, members, b), "no blanket veto on shared defence");
        var third = c.Nations[1];
        var pledge = CampaignDiplomacy.Get(c, 1, 5);
        pledge.GuaranteeByB = true;
        var war = new StrategicWar { Id = 22, AttackerId = a.Id, DefenderId = third.Id };
        c.Wars.Add(war);
        var stamp = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        Check(AllyRivalShift.WouldRepudiate(c, r, a, b) && AllyRivalShift.WouldRepudiate(c, r, b, a),
            "an attacker cannot promise defence to the protector of its current opponent");
        Check(stamp == CampaignFingerprint.Of(c) && rng == c.Random.State, "checking concrete causes is read-only");
        pledge.GuaranteeByB = false;
        pledge.GuaranteeByA = true;
        Check(!AllyRivalShift.WouldRepudiate(c, r, a, b), "receiving a guarantee is different from promising protection");
        r.GuaranteeBrokenBy = a.Id;
        Check(AllyRivalShift.WouldRepudiate(c, r, a, b), "a broken guarantee still matters with a positive opinion");
        c.Defines.AllyRivalShift = false;
        Check(!AllyRivalShift.WouldRepudiate(c, r, a, b), "the rivalry switch still controls automatic reluctance");
        c.Defines.AllyRivalShift = true;
        r.GuaranteeBrokenBy = -1;
        c.States[5].Claims.Add(a.Tag);
        Check(AllyRivalShift.WouldRepudiate(c, r, a, b), "explicit territorial claims are recognised before repeating an offer");
        r.TradeAgreement = true;
        r.Opinion = 95f;
        var unchanged = CampaignFingerprint.Of(c);
        Check(!Consolidation.CourtPartner(c, a, b, r, 35) && !Consolidation.CourtPartner(c, b, a, r, 35) &&
            r.Stance != DiplomaticStance.Allied && CampaignFingerprint.Of(c) == unchanged,
            "a union drive does not repeat a known territorial contradiction in either direction");
        b.IsHuman = true;
        Check(!AllyRivalShift.WouldRepudiate(c, r, a, b), "a player retains the choice to negotiate a contested pact");
    }
}
