// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class OrganizationBallotTests
{
    [TestSuite("--organization-ballot-only", IncludeInDefaultRun = false,
        Description = "An inactive seat cannot cast or retain a deciding assembly vote.")]
    internal static void Run()
    {
        var faults = new List<string>();
        void Check(bool ok, string detail)
        {
            if (!ok) faults.Add(detail);
            Console.WriteLine((ok ? "PASS " : "FAIL ") + detail);
        }
        foreach (var status in new[] { "current", "landless", "movement", "fallen" })
        {
            var (c, org) = Assembly("cooperation");
            var recipient = c.Nations[1];
            Propose(c, org, "grant", recipient.Id);
            Vote(c, org, 1, false);
            var third = c.Nations[2];
            if (status == "landless") third.Population = 0;
            if (status == "movement") third.Movement = new MovementState { Landless = true, Exile = true };
            if (status == "fallen") c.Fallen.Add(2);
            var command = Ballot(org, 2, true);
            var blocked = InternationalOrganizations.Refusal(c, command).Length > 0;
            Check(blocked == (status != "current"), $"command eligibility for {status}");
            var motion = org.Motion;
            Close(c, org);
            var accepted = status == "current";
            Check(motion.Votes.ContainsKey(2) == accepted &&
                  org.LastVoters == (accepted ? 3 : 2) && org.LastYes == (accepted ? 2 : 1) &&
                  org.LastOutcome == (accepted ? "grant_passed" : "grant_rejected") &&
                  org.Budget == (accepted ? 8f : 10f) && recipient.Treasury == (accepted ? 2f : 0f),
                $"{status}: {org.LastOutcome} yes={org.LastYes}/{org.LastVoters} fund={org.Budget} recipient={recipient.Treasury}");
            Check(org.Members.Contains(2), "temporary ineligibility does not remove a seat");
        }

        var (world, pact) = Assembly("collective_defence");
        Propose(world, pact, "grant", 1);
        Vote(world, pact, 1, true);
        Vote(world, pact, 2, false);
        world.Nations[2].Population = 0;
        var old = pact.Motion;
        Close(world, pact);
        Check(pact.LastOutcome == "grant_passed" && pact.LastVoters == 2 && pact.LastYes == 2 &&
              !old.Votes.ContainsKey(2), $"an old ballot cannot veto unanimity: {pact.LastOutcome} {pact.LastYes}/{pact.LastVoters}");

        var (empty, noVotes) = Assembly("collective_defence");
        Propose(empty, noVotes, "admission", 3);
        Vote(empty, noVotes, 1, true);
        Vote(empty, noVotes, 2, true);
        foreach (var id in noVotes.Members) empty.Nations[id].Population = 0;
        Close(empty, noVotes);
        Check(noVotes.LastOutcome == "admission_rejected" && noVotes.LastVoters == 0 &&
              noVotes.LastYes == 0 && !noVotes.Invitations.Contains(3),
            $"no empty unanimity: {noVotes.LastOutcome} {noVotes.LastYes}/{noVotes.LastVoters}");

        var (discipline, council) = Assembly("cooperation");
        council.Members.Add(3);
        var seat = new OrganizationMotion { Kind = "suspend", TargetId = 3,
            Votes = new Dictionary<int, bool> { [0] = true, [1] = false, [2] = true, [3] = true } };
        discipline.Nations[2].Population = 0;
        bool passed = OrganizationDiscipline.Carried(discipline, council, seat, out int yes, out int voters);
        Check(!passed && yes == 1 && voters == 2, $"disciplinary electorate excludes the accused and inactive: {yes}/{voters}");
        var (restored, forum) = Assembly("cooperation");
        Propose(restored, forum, "grant", 1);
        Vote(restored, forum, 1, false);
        Vote(restored, forum, 2, false);
        restored.Nations[2].Population = 0;
        InternationalOrganizations.Tick(restored);
        Check(!forum.Motion.Votes.ContainsKey(2), "an earlier ballot is cleared while the seat is inactive");
        restored.Nations[2].Population = 1_000_000;
        Close(restored, forum);
        Check(forum.LastVoters == 3 && forum.LastYes == 2 && forum.LastOutcome == "grant_passed",
            "a restored country votes again without being readmitted");

        var (abstention, board) = Assembly("cooperation");
        abstention.Nations[2].IsHuman = true;
        Propose(abstention, board, "grant", 1);
        Close(abstention, board);
        Check(board.LastVoters == 3 && board.LastYes == 1 && board.LastOutcome == "grant_rejected",
            "eligible abstentions still count in the denominator");
        if (faults.Count > 0) throw new InvalidOperationException("Bad organization ballots: " + faults.Count);
    }

    private static (Campaign, InternationalOrganization) Assembly(string charter)
    {
        var c = new Campaign(276);
        for (int id = 0; id < 4; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = $"X{id}", Name = $"Country {id}",
                IsHuman = id != 2, Population = 1_000_000, Gdp = 80, Treasury = id == 1 ? 0f : 20f });
        var org = InternationalOrganizations.Seed(c, "Assembly", charter, new[] { 0, 1, 2 });
        org.Budget = 10f;
        return (c, org);
    }

    private static void Propose(Campaign c, InternationalOrganization org, string kind, int target)
    {
        var cmd = new OrganizationCommand { IssuerId = 0, OrganizationId = org.Id,
            Action = "propose", Kind = kind, TargetId = target, Amount = 2f };
        cmd.Apply(c);
        if (!cmd.Changed) throw new InvalidOperationException(InternationalOrganizations.Refusal(c, cmd));
        org.Motion.EndsDay = c.ElapsedDays + 2;
    }

    private static OrganizationCommand Ballot(InternationalOrganization org, int id, bool yes) =>
        new() { IssuerId = id, OrganizationId = org.Id, Action = "vote", MotionId = org.Motion.Id, Yes = yes };

    private static void Vote(Campaign c, InternationalOrganization org, int id, bool yes)
    {
        var cmd = Ballot(org, id, yes);
        cmd.Apply(c);
        if (!cmd.Changed) throw new InvalidOperationException(InternationalOrganizations.Refusal(c, cmd));
    }

    private static void Close(Campaign c, InternationalOrganization org)
    {
        typeof(Campaign).GetProperty(nameof(c.ElapsedHours))!.SetValue(c, org.Motion.EndsDay * 24L);
        InternationalOrganizations.Tick(c);
    }
}
