using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class PoliticalCareerBallotTests
{
    [TestSuite("--career-ballot-only", Order = 2947, IncludeInDefaultRun = true,
        Description = "2024 party elections: re-election, contested result, handover and the same politician's return, with and without a separate head of state.")]
    public static void Run()
    {
        Exercise(dual: false);
        Exercise(dual: true);
    }

    // Only the election clock, control and support are staged. Parties, candidates,
    // seats, mandates to govern and the two handover paths use the actual rules.
    private static void Exercise(bool dual)
    {
        var c = Campaign.CreateBootstrap(42);
        c.Defines.PoliticsStrikesPlayers = true;
        c.Defines.ElectionNoise = 0;
        // Isolate return from compulsory retirement of an already elderly incumbent.
        c.Defines.CareerRetirementAge = 100;
        c.Defines.CareerDefeatLimit = 3;
        void SetDay(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!
            .SetValue(c, day * 24L);
        for (int day = 0; day < 7; day++)
        {
            SetDay(day);
            PartyPolitics.Tick(c);
        }
        ElectoralPolitics.Tick(c);

        var n = c.Nations.Where(x => x.Population > 1_000_000 && x.Movement is null && !c.Fallen.Contains(x.Id) &&
                ElectoralPolitics.Eligible(x) && Rulers.OfficeOf(x).Dual == dual && Rulers.HasDualExecutive(x) == dual &&
                PartyPolitics.ElectsParties(c, x) && x.Elections is { TransferOnDay: < 0, Suspended: false } &&
                PartyPolitics.RulingOf(x) is { Status: PartyStatus.Legal } &&
                x.Parties.Parties.Any(p => p.Status == PartyStatus.Legal && p.Role == PartyRole.Opposition))
            .OrderByDescending(x => x.Tag == (dual ? "GBR" : "USA")).ThenBy(x => x.Id).First();
        c.ConfigureSinglePlayer(n.Id);
        var ruling = PartyPolitics.RulingOf(n);
        var rival = n.Parties.Parties.First(p => p.Role == PartyRole.Opposition && p.Status == PartyStatus.Legal);
        var head = Rulers.HeadOfState(c, n).Name;
        var election = n.Elections;

        void Check(bool success, string message)
        {
            var line = $"career ballot {n.Tag} dual={dual} round={election.Round} — {message}";
            if (!success) throw new InvalidOperationException("FAIL " + line);
            Console.WriteLine("PASS " + line);
        }
        PoliticalLeaderView Leader(Party party) =>
            PoliticalCareers.Leaders(c, n).Single(p => p.PartyId == party.Id);
        bool InOffice(PoliticalLeaderView expected) =>
            PoliticalCareers.Incumbent(c, n) == expected.PersonId &&
            PartyPolitics.RulingOf(n)?.Id == expected.PartyId &&
            (dual ? Rulers.HeadOfGovernment(c, n) : Rulers.HeadOfState(c, n)).Name == expected.Name;

        PoliticalCareers.Begin(c, n);
        Check(PoliticalCareers.Enabled(c), "careers enabled for a real electorate");
        var original = Leader(ruling);
        var challenger = Leader(rival);
        Check(original.PersonId > 0 && challenger.PersonId > 0 && original.PersonId != challenger.PersonId &&
            InOffice(original), "two distinct party leaders and an identified executive");

        void VoteFor(Party preferred)
        {
            SetDay(c.ElapsedDays + 1);
            election.Control = 0;
            n.NextElectionDay = c.ElapsedDays;
            foreach (var party in n.Parties.Parties) party.Support = 0;
            var other = preferred == ruling ? rival : ruling;
            preferred.Support = .75f;
            other.Support = .25f;
            n.Parties.Unrepresented = 0;
            float first = preferred.Support * PoliticalCareers.VoteFactor(c, n, preferred.Id);
            float second = other.Support * PoliticalCareers.VoteFactor(c, n, other.Id);
            int round = election.Round;
            ElectoralPolitics.Tick(c);
            Check(election.Round == round + 1 && preferred.Seats > .5f &&
                MathF.Abs(preferred.Votes - first / (first + second)) < .00001f,
                "one ballot uses both candidates' trust to apportion the vote");
        }

        VoteFor(ruling);
        Check(election.TransferOnDay < 0 && InOffice(original) &&
            Leader(ruling).Victories == original.Victories + 1 && Leader(ruling).Terms == original.Terms + 1,
            "re-election adds a victory and a term to the same person");

        VoteFor(rival);
        var defeated = Leader(ruling);
        Check(election.TransferOnDay > c.ElapsedDays && election.Winner == challenger.Name &&
            election.WinnerPartyId == rival.Id && InOffice(original) && defeated.Defeats == original.Defeats + 1 &&
            Leader(rival).Victories == challenger.Victories + 1 && Leader(rival).Terms == challenger.Terms,
            "the named challenger wins the vote, with no transfer of office yet");
        var factor = PoliticalCareers.VoteFactor(c, n, ruling.Id);
        n.PoliticalPoints = c.Defines.ElectionRefusePoliticalCost + 1;
        new ElectionCommand { IssuerId = n.Id, Action = ElectionAction.RefuseResult }.Apply(c);
        Check(election.TransferOnDay < 0 && InOffice(original) && Leader(rival).Terms == challenger.Terms &&
            Leader(ruling).Trust < defeated.Trust && PoliticalCareers.VoteFactor(c, n, ruling.Id) < factor,
            "refusal hurts the incumbent's trust and electoral weight, without seating the challenger");

        VoteFor(rival);
        Check(election.Winner == challenger.Name && Leader(rival).PersonId == challenger.PersonId,
            "the blocked winner contests the next election under the same identity");
        new ElectionCommand { IssuerId = n.Id, Action = ElectionAction.AcceptResult }.Apply(c);
        Check(InOffice(challenger) && !Leader(ruling).Incumbent && Leader(ruling).PersonId == original.PersonId &&
            Leader(rival).Terms == challenger.Terms + 1, "acceptance transfers office and preserves the opposition leader");
        if (dual) Check(Rulers.HeadOfState(c, n).Name == head, "the separate head of state stays in office");

        VoteFor(ruling);
        Check(election.TransferOnDay > c.ElapsedDays && election.Winner == original.Name && InOffice(challenger),
            "the returning winner waits until the scheduled handover");
        SetDay(election.TransferOnDay);
        ElectoralPolitics.Tick(c);
        var returned = Leader(ruling);
        Check(InOffice(original) && returned.PersonId == original.PersonId && returned.Incumbent &&
            returned.Terms == original.Terms + 2 && returned.Victories == original.Victories + 2 &&
            returned.Defeats == original.Defeats + 2 && election.TransferOnDay < 0,
            "the same person returns to office with earlier victories and defeats intact");
        if (dual) Check(Rulers.HeadOfState(c, n).Name == head, "a second transfer still leaves the head of state in place");
    }
}
