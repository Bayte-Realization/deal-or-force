// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class OrganizationSanctionTests
{
    [TestSuite("--organization-sanctions-only", IncludeInDefaultRun = false,
        Description = "Inactive seats cannot impose new embargoes or dictate the assembly agenda.")]
    internal static void Run()
    {
        var faults = new List<string>();
        void Check(bool ok, string detail)
        {
            if (!ok) faults.Add(detail);
            Console.WriteLine((ok ? "PASS " : "FAIL ") + detail);
        }
        var (world, forum) = Assembly();
        Propose(world, forum, issuer: 2);
        world.Fallen.Add(2);
        Close(world, forum);
        Check(forum.LastOutcome == "sanction_passed" && forum.LastYes == 2 && forum.LastVoters == 2 &&
              Embargo(world, 0) && Embargo(world, 1), "active voters carry the resolution");
        Check(CampaignDiplomacy.Peek(world, 2, 3) == null, "a fallen proposer creates no treaty or embargo");
        Check(world.Chronicle.Entries.Any(e => e.Kind == "organization_sanction" && e.ActorId == 0),
            "the serving leader records the decision when the proposer has fallen");
        Check(InternationalOrganizations.Refusal(world, Proposal(forum)).Length > 0,
            "a vacant seat cannot trigger a duplicate resolution");

        var (policy, cabinet) = Assembly();
        new OrganizationCommand { IssuerId = 2, OrganizationId = cabinet.Id,
            Action = "propose", Kind = "doctrine", Subject = "sovereign_equality" }.Apply(policy);
        foreach (int id in new[] { 0, 1 })
            new OrganizationCommand { IssuerId = id, OrganizationId = cabinet.Id,
                Action = "vote", MotionId = cabinet.Motion.Id, Yes = true }.Apply(policy);
        policy.Fallen.Add(2);
        Close(policy, cabinet);
        Check(cabinet.LastOutcome == "doctrine_passed" &&
              policy.Chronicle.Entries.Any(e => e.Kind == "organization_doctrine" && e.ActorId == 0),
            "an adopted doctrine is attributed to the acting representative");

        var (trade, council) = Assembly();
        var relation = CampaignDiplomacy.Get(trade, 2, 3);
        relation.TradeAgreement = true;
        trade.Nations[2].Movement = new MovementState { Landless = true, Exile = true };
        Propose(trade, council);
        Close(trade, council);
        Check(relation.TradeAgreement && !Embargo(trade, 2), "no new embargo or broken trade by an exile");
        trade.Nations[2].Movement = null;
        Check(!Embargo(trade, 2) && InternationalOrganizations.Refusal(trade, Proposal(council)).Length == 0,
            "restoration permits a new vote without backdating sanctions");
        if (!Embargo(trade, 2))
        {
            Propose(trade, council);
            Close(trade, council);
        }
        Check(Embargo(trade, 2) && !relation.TradeAgreement, "a new resolution binds a restored member");

        var (old, board) = Assembly();
        var legacy = CampaignDiplomacy.Get(old, 2, 3);
        legacy.EmbargoByA = legacy.EmbargoByB = true;
        old.Nations[2].Population = 0;
        Propose(old, board, kind: "lift_sanction");
        Close(old, board);
        Check(board.LastOutcome == "lift_sanction_passed" && !Embargo(old, 2) && legacy.EmbargoBy(3) &&
              CampaignDiplomacy.Peek(old, 0, 3) == null, "a lift clears a former issuer's side only");

        var (stale, chamber) = Assembly();
        foreach (int id in new[] { 0, 1 }) CampaignDiplomacy.Get(stale, id, 3).EmbargoByA = true;
        stale.Nations[2].Population = 0;
        Check(InternationalOrganizations.Refusal(stale, Proposal(chamber)).Length > 0,
            "a vacant seat cannot be the only remaining issuer");
        stale.Nations[2].Population = 1_000_000;
        Propose(stale, chamber);
        stale.Nations[2].Population = 0;
        Close(stale, chamber);
        Check(chamber.LastOutcome == "sanction_rejected" && !Embargo(stale, 2),
            "loss of the final possible issuer invalidates the motion before enactment");

        var (agenda, panel) = Assembly();
        agenda.Nations[3].NuclearFirstUseDay = 30;
        agenda.Fallen.Add(2);
        CampaignDiplomacy.Get(agenda, 0, 3).EmbargoByA = true;
        Agenda(agenda);
        Check(panel.Motion == null, "one of two current members enforcing sanctions blocks a repetitive proposal");

        foreach (bool fallen in new[] { false, true })
        {
            var (war, bloc) = Assembly();
            war.Wars.Add(new StrategicWar { Id = 1, AttackerId = 3, DefenderId = 2 });
            if (fallen)
            {
                war.Fallen.Add(2);
                bloc.CharterId = "collective_defence";
                var defend = new OrganizationCommand { IssuerId = 0, OrganizationId = bloc.Id, Action = "defend", WarId = 1 };
                Check(InternationalOrganizations.Refusal(war, defend).Length > 0,
                    "an inactive defender cannot trigger an assembly call");
            }
            Agenda(war);
            Check((bloc.Motion?.Kind == "sanction") == !fallen, $"aggression against a current defender only, fallen={fallen}");
        }

        var (grant, fund) = Assembly();
        grant.Nations[1].Treasury = .1f;
        grant.Nations[2].Treasury = 0f;
        grant.Fallen.Add(2);
        Agenda(grant);
        Check(fund.Motion is { Kind: "grant", TargetId: 1 }, "a fallen candidate does not displace a living grant recipient");
        if (faults.Count > 0) throw new InvalidOperationException("Bad organization sanctions: " + faults.Count);
    }

    private static (Campaign, InternationalOrganization) Assembly()
    {
        var c = new Campaign(280);
        for (int id = 0; id < 4; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = $"X{id}", Name = $"Country {id}",
                IsHuman = true, Population = 1_000_000, Gdp = id == 0 ? 1000f : 100f, Treasury = 30f });
        var org = InternationalOrganizations.Seed(c, "Council", "cooperation", new[] { 0, 1, 2 });
        org.Budget = 10f;
        org.DoctrineId = "common_market";
        return (c, org);
    }

    private static bool Embargo(Campaign c, int issuer) => CampaignDiplomacy.Peek(c, issuer, 3)?.EmbargoBy(issuer) == true;

    private static OrganizationCommand Proposal(InternationalOrganization org, int issuer = 0, string kind = "sanction") =>
        new() { IssuerId = issuer, OrganizationId = org.Id, Action = "propose", Kind = kind, TargetId = 3 };

    private static void Propose(Campaign c, InternationalOrganization org, int issuer = 0, string kind = "sanction")
    {
        var cmd = Proposal(org, issuer, kind);
        cmd.Apply(c);
        if (!cmd.Changed) throw new InvalidOperationException(InternationalOrganizations.Refusal(c, cmd));
        foreach (int id in new[] { 0, 1 })
            if (id != issuer)
                new OrganizationCommand { IssuerId = id, OrganizationId = org.Id,
                    Action = "vote", MotionId = org.Motion.Id, Yes = true }.Apply(c);
    }

    private static void Agenda(Campaign c)
    {
        c.Nations[0].IsHuman = false;
        Tick(c, 30);
    }

    private static void Close(Campaign c, InternationalOrganization org) => Tick(c, org.Motion.EndsDay);

    private static void Tick(Campaign c, int day)
    {
        typeof(Campaign).GetProperty(nameof(c.ElapsedHours))!.SetValue(c, day * 24L);
        InternationalOrganizations.Tick(c);
    }
}
