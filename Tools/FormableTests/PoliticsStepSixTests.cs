using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 6 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4 and Part III):
/// elections from parties. The calendar stays common/rulers'; in a multi-party country the legal
/// parties take the votes (support strayed by ElectionNoise · √S on Escalation.Roll, the ruling party
/// raised by the executive's control), seats follow the form's rule, the largest party governs with
/// partners nearest its ideology until it holds more than half, and the course is the ideology of a
/// party in government nearest the coalition's seats, changed only by IdeologyHysteresis. The winner
/// takes office with its party at the hand-over; partners ask for a government promise and walk out
/// when it is broken; a government short of a majority mends it or goes to a snap election. The
/// chamber reads the seats with the fatigue caucus as a floor. The player's country lives by the same
/// rules unless the campaign option PoliticsStrikesPlayers is off.
/// </summary>
public static class PoliticsStepSixTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("politics step 6: " + label);
        Console.WriteLine("PASS politics step 6: " + label);
    }

    [TestSuite("--party-elections-only", Order = 2943, IncludeInDefaultRun = true,
        Description = "Elections from parties as scenes: the defines and the campaign option, seats and a government for every seeded multi-party country, the vote (only legal parties, shares of one, the threshold, majoritarian seats, the same twice), a coalition nearest first, the course kept by its margin, a minority government, an opposition victory handed over with its party, a re-election, and the player's country with the option on and off.")]
    public static void RunElections()
    {
        Data();
        Seeding();
        Voting();
        Coalition();
        Hysteresis();
        Minority();
        Victory();
        ReElection();
        Players();
    }

    [TestSuite("--party-government-only", Order = 2944, IncludeInDefaultRun = true,
        Description = "A government between elections: the chamber from the seats with the fatigue caucus as a floor (peace and war, against the chamber of before), a partner's promise made through the command, a broken one taking the partner out and the walk-out not asked back, a deadline and then a snap election, a kept promise, a split carrying its seats, a government voted out that waits for its hand-over without taking in partners, a refused result governing as a minority, the settled distance of alliances for a year after an elected course, and the gates of PoliticsStrikesPlayers.")]
    public static void RunGovernment()
    {
        Parliament();
        Promises();
        KeptPromise();
        SplitSeats();
        PendingHandOver();
        RefusedResult();
        Settled();
        Gates();
    }

    [TestSuite("--politics-parity-only", Order = 2946, IncludeInDefaultRun = true,
        Description = "I.9.5, the passive rules: one seed, the same passive passes (elections, parties, chamber, promises, governance transitions, successors), every country at peace the player's or the computer's; with PoliticsStrikesPlayers on the two worlds give one fingerprint (a hand-over the computer decides on the day is given the same command by the player), with it off they part.")]
    public static void RunParity()
    {
        PassiveParity();
    }

    [TestSuite("--party-elections-world-only", Order = 2945, IncludeInDefaultRun = true,
        Description = "Elections from parties across the world for two years (elections spread over them): invariants every week (seats sum to one, a course a party in government holds, a majority or a known minority, legal partners, nothing seated under a form without parties), every outcome seen (won and lost, coalitions, courses), the same twice, a save that comes back the same and lives on the same, the poll, the fingerprint, and the elections section's text without a new button.")]
    public static void RunWorld()
    {
        World();
        Interface();
    }

    // ---- data ---------------------------------------------------------------------------------------

    private static void Data()
    {
        var d = Campaign.CreateBootstrap(6).Defines;
        Check(d.PartyElections && d.ElectionNoise == 0.06f && d.ElectionControlWeight == 0.15f && d.MajoritarianPower == 2.2f &&
              d.CoalitionMaxDistance == 0.2f && d.IdeologyHysteresis == 0.1f && d.CoalitionDeadlineDays == 90 &&
              d.SnapElectionNoticeDays == 45 && d.PollDays == 90 && d.IdeologyGraceDays == 365 && d.CohesionLostElection == 0.15f &&
              d.ElectedFatigue == 0.01f && d.ElectedFatiguePower == 2f && d.ElectedFatigueCap == 0.7f,
            "the defines of step 6 load from common/defines/80_parties.json at their calibrated values (the reach 0.2, the elected fatigue 0.01 · years² up to 0.7)");
        Check(d.PoliticsStrikesPlayers && SettingsCatalog.Of("politics_players") is { Campaign: true },
            "the player's country lives by the same politics by default, and the campaign option politics_players can turn it off");
        var root = FindRoot();
        var defines = File.ReadAllText(Path.Combine(root, "game", "common", "defines", "80_parties.json"));
        Check(!defines.Contains("\"PoliticsStrikesPlayers\""), "PoliticsStrikesPlayers is the campaign option's, not a define (like CivilWarStrikesPlayers)");
    }

    private static void Seeding()
    {
        var c = Campaign.CreateBootstrap(41);
        FillWeek(c);
        var bad = new List<string>();
        var multi = 0;
        foreach (var n in Living(c))
        {
            var s = n.Parties;
            var seats = s.Parties.Sum(p => (double)p.Seats);
            if (PoliticsCore.GovernmentOf(n).PartySystem != PartySystemKind.Multi)
            {
                if (seats != 0 || s.Parties.Any(p => p.Role == PartyRole.Partner)) bad.Add($"{n.Tag}: seats or partners under {n.Government}");
                continue;
            }
            multi++;
            var government = s.Parties.Where(p => p.Role is PartyRole.Ruling or PartyRole.Partner).Sum(p => (double)p.Seats);
            if (Math.Abs(seats - 1) > 1e-4) bad.Add($"{n.Tag}: seats {seats:0.0000}");
            if (government <= 0.5 && !s.Minority) bad.Add($"{n.Tag}: {government:0.00} of the seats and no minority");
            if (PartyPolitics.RulingOf(n)?.Ideology != n.Ideology) bad.Add($"{n.Tag}: the seeded course is not the ruling party's");
            if (s.GovernmentFormedDay < 0) bad.Add($"{n.Tag}: no government day");
            if (s.Parties.Any(p => p.Role == PartyRole.Partner && (p.Status != PartyStatus.Legal || p.PromiseId.Length > 0))) bad.Add($"{n.Tag}: a seeded partner illegal or with a promise");
        }
        Check(multi > 50 && bad.Count == 0,
            $"every seeded multi-party country ({multi}) has seats summing to one from its support and a government round its ruling party, a majority or a minority it knows, no promise drawn; no other country has seats ({string.Join(" | ", bad.Take(4))})");
    }

    // ---- the vote --------------------------------------------------------------------------------

    private static void Voting()
    {
        var (c, n) = Country(43);
        var r = P(n, 91, "conservatism", 0.30f, role: PartyRole.Ruling);
        var a = P(n, 92, "social_democracy", 0.25f);
        var b = P(n, 93, "liberalism", 0.12f);
        var tiny = P(n, 94, "agrarianism", 0.02f);
        var hidden = P(n, 95, "communism", 0.10f);
        hidden.Status = PartyStatus.Underground;
        Set(c, n, "conservatism", r, a, b, tiny, hidden);
        var senior = PartyPolitics.Vote(c, n, 0.2f, out var rulingVote);
        var votes = n.Parties.Parties.Sum(p => (double)p.Votes);
        var seats = n.Parties.Parties.Sum(p => (double)p.Seats);
        Check(Math.Abs(votes - 1) < 1e-5 && Math.Abs(seats - 1) < 1e-5 && hidden.Votes == 0f && hidden.Seats == 0f,
            $"votes and seats are shares of one, and an underground party takes neither (votes {votes:0.0000}, seats {seats:0.0000})");
        Check(tiny.Votes > 0f && tiny.Votes < 0.05f && tiny.Seats == 0f && Math.Abs(r.Seats - r.Votes / (r.Votes + a.Votes + b.Votes)) < 1e-5f,
            $"proportional seats: a party under the 5% threshold wins none, the others share the seats by their votes ({tiny.Votes:0.000})");
        Check(senior == r && rulingVote == r.Votes, "the party with the most seats comes back, and the ruling party's share of the votes");
        var spread = c.Defines.ElectionNoise * MathF.Sqrt(0.25f);
        var raw = n.Parties.Parties.Where(p => p.Status == PartyStatus.Legal).Sum(p => p.Support) + 0.2f * c.Defines.ElectionControlWeight;
        Check(MathF.Abs(a.Votes * raw - 0.25f) <= spread + 0.02f,
            $"a party's vote strays from its support by at most ElectionNoise · √S ({a.Votes * raw:0.000} for 0.25, ± {spread:0.000})");
        var first = n.Parties.Parties.Select(p => p.Seats).ToArray();
        PartyPolitics.Vote(c, n, 0.2f, out _);
        Check(first.SequenceEqual(n.Parties.Parties.Select(p => p.Seats)), "the same day votes the same twice (Escalation.Roll, salt 0x5A10)");
        SetDay(c, c.ElapsedDays + 1);
        PartyPolitics.Vote(c, n, 0.2f, out _);
        Check(!first.SequenceEqual(n.Parties.Parties.Select(p => p.Seats)), "and another day votes otherwise");

        PoliticsCore.SetRegime(c, n, "presidential_republic", null, RegimeCause.Console);
        Set(c, n, "conservatism", r, a, b, tiny, hidden);
        PartyPolitics.Vote(c, n, 0f, out _);
        Check(PoliticsCore.GovernmentOf(n).Seats == SeatRule.Majoritarian && r.Seats > r.Votes && tiny.Seats > 0f && tiny.Seats < tiny.Votes,
            $"majoritarian seats (vote^2.2) give the largest more than its votes and the smallest less ({r.Votes:0.000} → {r.Seats:0.000})");
    }

    // ---- governments -------------------------------------------------------------------------------

    private static void Coalition()
    {
        var (c, n) = Country(44);
        var a = P(n, 91, "conservatism", 0.40f, 0.40f, PartyRole.Ruling);
        var b = P(n, 92, "traditionalism", 0.15f, 0.15f);
        var k = P(n, 93, "nationalism", 0.20f, 0.20f);
        var x = P(n, 94, "communism", 0.25f, 0.25f);
        Set(c, n, "conservatism", a, b, k, x);
        var nearest = PoliticsCore.IdeologicalDistance(Ideology("conservatism"), Ideology("traditionalism")) <
                      PoliticsCore.IdeologicalDistance(Ideology("conservatism"), Ideology("nationalism")) ? b : k;
        PartyPolitics.FormGovernment(c, n, a.Id);
        Check(a.Role == PartyRole.Ruling && nearest.Role == PartyRole.Partner && x.Role == PartyRole.Opposition &&
              n.Parties.Parties.Count(p => p.Role == PartyRole.Partner) == 1 && !n.Parties.Minority,
            $"40% of the seats takes the nearest partner ({nearest.Ideology}) and stops past half; the far one stays out");
        Check(n.Ideology == "conservatism" && n.Parties.GoverningIdeology == "conservatism" && n.HeadOfGovernmentPartyId == a.Id &&
              PartyPolitics.GovernmentOf(n).SequenceEqual(new[] { a, nearest }),
            "the course is the senior party's, nearest the seats; the head of government is of it");

        var (c2, n2) = Country(44);
        var big = P(n2, 91, "liberalism", 0.55f, 0.55f, PartyRole.Ruling);
        var small = P(n2, 92, "social_democracy", 0.45f, 0.45f, PartyRole.Partner);
        Set(c2, n2, "liberalism", big, small);
        PartyPolitics.FormGovernment(c2, n2, big.Id);
        Check(small.Role == PartyRole.Opposition && PartyPolitics.GovernmentOf(n2).Count == 1, "a party with more than half the seats governs alone");
    }

    private static void Hysteresis()
    {
        foreach (var margin in new[] { 0.1f, 0f })
        {
            var (c, n) = Country(45);
            c.Defines.IdeologyHysteresis = margin;
            var s = P(n, 91, "agrarianism", 0.20f, 0.20f, PartyRole.Ruling);
            var l = P(n, 92, "social_democracy", 0.35f, 0.35f);
            var k = P(n, 93, "conservatism", 0.25f, 0.25f);
            var x = P(n, 94, "communism", 0.20f, 0.20f);
            Set(c, n, "agrarianism", s, l, k, x);
            var changed = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.CourseChanged];
            PartyPolitics.FormGovernment(c, n, l.Id);
            if (margin > 0f)
                Check(PartyPolitics.RulingOf(n) == l && s.Role == PartyRole.Partner && n.Ideology == "agrarianism" &&
                      PartyPolitics.Events[(int)PartyPolitics.PartyEvent.CourseChanged] == changed,
                    "social democrats (35%) lead with agrarians (20%): social democracy stands nearer the seats, but by less than the margin of 0.1, so the course stays agrarian");
            else
                Check(PartyPolitics.RulingOf(n) == l && n.Ideology == "social_democracy" && n.Parties.GoverningIdeology == "social_democracy" &&
                      n.PoliticsChangedDay == c.ElapsedDays && PartyPolitics.Events[(int)PartyPolitics.PartyEvent.CourseChanged] == changed + 1,
                    "with no margin the same coalition turns the course to social democracy (SetRegime by Election, the day counted)");
        }
    }

    private static void Minority()
    {
        var (c, n) = Country(46);
        var a = P(n, 91, "liberalism", 0.45f, 0.45f, PartyRole.Ruling);
        var b = P(n, 92, "communism", 0.30f, 0.30f, platform: "one_party_state");
        var d = P(n, 93, "communism", 0.25f, 0.25f);
        Set(c, n, "liberalism", a, b, d);
        PartyPolitics.FormGovernment(c, n, a.Id);
        Check(a.Role == PartyRole.Ruling && b.Role == PartyRole.Opposition && d.Role == PartyRole.Opposition && n.Parties.Minority &&
              n.Parties.CoalitionDeadlineDay < 0,
            "with no partner within CoalitionMaxDistance the largest party governs alone, a minority government that seeks nobody");
        SetDay(c, c.ElapsedDays + 7);
        PartyPolitics.Tick(c);
        Check(n.Parties.CoalitionDeadlineDay < 0 && n.Parties.Minority, "and the weekly review leaves it so");
    }

    private static void Victory()
    {
        var (c, n) = Country(47);
        var r = P(n, 91, "conservatism", 0.10f, role: PartyRole.Ruling);
        var w = P(n, 92, "social_democracy", 0.55f);
        var x = P(n, 93, "liberalism", 0.05f);
        var y = P(n, 94, "socialism", 0.05f);
        Set(c, n, "conservatism", r, w, x, y);
        var e = n.Elections;
        e.Control = 0.1f;
        var cohesion = r.Cohesion;
        var lost = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.ElectionLost];
        var day = c.ElapsedDays;
        n.NextElectionDay = day;
        var since = c.Chronicle.Entries.Count > 0 ? c.Chronicle.Entries[^1].Sequence : 0;
        ElectoralPolitics.Tick(c);
        var lines = c.Chronicle.Entries.Where(l => l.Sequence > since && l.ActorId == n.Id).Select(l => l.Kind).ToList();
        Check(PartyPolitics.Events[(int)PartyPolitics.PartyEvent.ElectionLost] == lost + 1 && w.Seats > 0.5f && e.Round > 0 &&
              n.NextElectionDay == day + Rulers.OfficeOf(n).TermDays,
            $"the vote goes to the social democrats ({w.Seats:0.00} of the seats), the ruling party lost, the next election is a term away");
        Check(PartyPolitics.RulingOf(n) == w && n.Ideology == "social_democracy" && e.Result == "Peaceful transfer of power" && e.WinnerPartyId == "" &&
              (Rulers.HasDualExecutive(n) ? n.HeadOfGovernmentPartyId : n.HeadOfStatePartyId) == w.Id,
            "the computer accepts the result, and the winner takes office with its party: the head of government is of it and the course is its own (no Alternate)");
        Check(r.Role == PartyRole.Opposition && MathF.Abs(r.Cohesion - (cohesion - c.Defines.CohesionLostElection)) < 1e-5f,
            "the party voted out loses CohesionLostElection");
        Check(lines.Contains("election_lost") && lines.Contains("election_transfer"), $"the chronicle tells it ({string.Join(", ", lines)})");
    }

    private static void ReElection()
    {
        var (c, n) = Country(48);
        var r = P(n, 91, "conservatism", 0.55f, role: PartyRole.Ruling);
        var w = P(n, 92, "social_democracy", 0.10f);
        var x = P(n, 93, "liberalism", 0.05f);
        Set(c, n, "conservatism", r, w, x);
        var e = n.Elections;
        var terms = e.IncumbentTerms;
        var holder = Rulers.HasDualExecutive(n) ? n.HeadOfGovernmentName : n.HeadOfStateName;
        n.NextElectionDay = c.ElapsedDays;
        ElectoralPolitics.Tick(c);
        Check(e.Result == "Incumbent re-elected" && e.IncumbentTerms == terms + 1 && PartyPolitics.RulingOf(n) == r && n.Ideology == "conservatism" &&
              (Rulers.HasDualExecutive(n) ? n.HeadOfGovernmentName : n.HeadOfStateName) == holder && n.Parties.GovernmentFormedDay == c.ElapsedDays &&
              MathF.Abs(e.IncumbentVote - r.Votes) < 1e-6f,
            "a ruling party that keeps the most seats governs on: the same person, a new term counted, its government put together again from the new seats");
    }

    private static void Players()
    {
        // Off: the player's country elects a chamber; its government and course stay the player's.
        {
            var (c, n) = Country(49);
            n.IsHuman = true;
            c.Defines.PoliticsStrikesPlayers = false;
            var r = P(n, 91, "conservatism", 0.10f, role: PartyRole.Ruling);
            var w = P(n, 92, "social_democracy", 0.55f);
            Set(c, n, "conservatism", r, w, P(n, 93, "liberalism", 0.05f));
            n.NextElectionDay = c.ElapsedDays;
            ElectoralPolitics.Tick(c);
            if (n.Elections.TransferOnDay >= 0) ElectoralPolitics.Act(c, n, ElectionAction.AcceptResult);
            Check(w.Seats > 0.5f && PartyPolitics.RulingOf(n) == r && n.Ideology == "conservatism" && n.Elections.WinnerPartyId == "",
                "with politics_players off the player's country votes a chamber (the social democrats hold the seats) and keeps its government and course");
            SetDay(c, c.ElapsedDays + 7);
            PartyPolitics.Tick(c);
            Check(n.Parties.Minority && PartyPolitics.RulingOf(n) == r, "and governs on as a minority, seeking no partner by the computer's rule");
        }
        // On (the default): the same rules as the computer's, the hand-over the player's to accept.
        {
            var (c, n) = Country(49);
            n.IsHuman = true;
            var r = P(n, 91, "conservatism", 0.10f, role: PartyRole.Ruling);
            var w = P(n, 92, "social_democracy", 0.55f);
            Set(c, n, "conservatism", r, w, P(n, 93, "liberalism", 0.05f));
            n.NextElectionDay = c.ElapsedDays;
            ElectoralPolitics.Tick(c);
            Check(n.Elections.TransferOnDay > c.ElapsedDays && n.Elections.WinnerPartyId == w.Id && PartyPolitics.RulingOf(n) == r,
                "with it on the player's country loses like any other, and the hand-over waits for the player");
            new ElectionCommand { IssuerId = n.Id, Action = ElectionAction.AcceptResult }.Apply(c);
            Check(PartyPolitics.RulingOf(n) == w && n.Ideology == "social_democracy", "accepted, the winner governs with its course, as in a computer's country");
        }
    }

    // ---- between elections -------------------------------------------------------------------------

    private static void Parliament()
    {
        var c = new Campaign(55123) { ScenarioId = "parliament_test" };
        var dem = new Nation { Id = 0, Tag = "DEM", Name = "Democratic Republic", MapIndex = 1, Population = 5_000_000, Gdp = 200, Treasury = 100,
            Government = "parliamentary_republic", Ideology = "social_democracy", Stability = 0.7f, WarSupport = 0.9f };
        var aut = new Nation { Id = 1, Tag = "AUT", Name = "Autocracy", MapIndex = 2, Population = 8_000_000, Gdp = 300, Treasury = 150,
            Government = "absolute_monarchy", Ideology = "conservatism", Stability = 0.65f, WarSupport = 0.85f };
        c.Nations.Add(dem);
        c.Nations.Add(aut);
        c.SetPlayer(1);
        var a = P(dem, 1, "social_democracy", 0.35f, 0.45f, PartyRole.Ruling);
        var b = P(dem, 2, "socialism", 0.25f, 0.35f, PartyRole.Partner);
        var l = P(dem, 3, "liberalism", 0.10f, 0.20f);
        dem.Parties = new PartySystemState { Initialized = true, GoverningIdeology = "social_democracy", GovernmentFormedDay = 0, Parties = new List<Party> { a, b, l } };
        SetDay(c, 19);
        Check(PartyPolitics.Seated(c, dem, out var government, out var doves) && MathF.Abs(government - 0.8f) < 1e-5f,
            $"the government holds the ruling party's and its partner's seats ({government:0.00})");
        var expected = 0.45f * 0.4f + 0.35f * 0.35f + 0.2f * 0.3f;
        Check(MathF.Abs(doves - expected) < 1e-5f, $"the seats' doves are Σ seats · dovish of their ideologies ({doves:0.000})");
        PartyPolitics.Seated(c, dem, out _, out var governmentDoves, out var oppositionDoves);
        Check(MathF.Abs(governmentDoves - (0.45f * 0.4f + 0.35f * 0.35f)) < 1e-5f && MathF.Abs(oppositionDoves - 0.2f * 0.3f) < 1e-5f,
            "and where they sit: the government's doves and the opposition's");
        ParliamentaryPolitics.Review(c, dem);
        var p = dem.Parliament;
        Check(MathF.Abs(p.DovishShare - doves) < 1e-5f && MathF.Abs(p.RulingBlocShare - (government - governmentDoves)) < 1e-5f &&
              MathF.Abs(p.RulingBlocShare + p.OppositionShare + p.DovishShare - 1f) < 1e-4f && !p.PeaceMandateActive,
            $"at peace the chamber is the seats: the caucus at the seats' doves ({p.DovishShare:0.000}, above the old 30% cap), each from its own bloc; the government's bloc its seats less its doves");

        c.Wars.Add(new StrategicWar { Id = 1, StartedDay = 0, AttackerId = aut.Id, DefenderId = dem.Id, WarScore = -5f });
        SetDay(c, 49);
        ParliamentaryPolitics.Review(c, dem);
        var seatedWar = p.DovishShare;
        Check(seatedWar >= doves - 1e-5f, $"at war with a fresh, fatigue-free country the caucus does not fall below the seats' doves ({seatedWar:0.000})");

        // The same chamber of before (no seats read): the caucus answers fatigue alone and falls lower.
        c.Defines.PartyElections = false;
        dem.Parliament = null;
        c.Wars.Clear();
        SetDay(c, 79);
        ParliamentaryPolitics.Review(c, dem);
        c.Wars.Add(new StrategicWar { Id = 2, StartedDay = 79, AttackerId = aut.Id, DefenderId = dem.Id, WarScore = -5f });
        SetDay(c, 109);
        ParliamentaryPolitics.Review(c, dem);
        Check(dem.Parliament.DovishShare < seatedWar && dem.Parliament.DovishShare <= 0.30f,
            $"without elections from parties the same war's caucus is the fatigue's alone ({dem.Parliament.DovishShare:0.000} against {seatedWar:0.000})");

        // Exhaustion: the floor never takes a mandate away.
        foreach (var on in new[] { true, false })
        {
            c.Defines.PartyElections = on;
            dem.Parliament = null;
            dem.WarSupport = 0.05f;
            c.Wars.Clear();
            c.Wars.Add(new StrategicWar { Id = 3, StartedDay = 0, AttackerId = aut.Id, DefenderId = dem.Id, WarScore = -40f });
            for (var day = 139; day <= 259; day += 30) { SetDay(c, day); ParliamentaryPolitics.Review(c, dem); }
            Check(dem.Parliament.PeaceMandateActive, $"an exhausted country at war gets its peace mandate {(on ? "from the seats" : "as before")} (caucus {dem.Parliament.DovishShare:0.00})");
            if (!on) continue;
            var q = dem.Parliament;
            var ceiling = 1f - q.DovishShare - 0.05f;
            var floor = MathF.Min(0.10f, ceiling);
            var bloc = Math.Clamp(government - governmentDoves - (q.DovishShare - doves), floor, MathF.Max(floor, ceiling));
            Check(q.DovishShare > doves + 0.05f && MathF.Abs(q.RulingBlocShare - bloc) < 1e-4f &&
                  MathF.Abs(q.RulingBlocShare + q.OppositionShare + q.DovishShare - 1f) < 1e-4f,
                $"the members a war adds to the caucus beyond the seats' doves leave the government's benches; the opposition keeps its seats but its doves ({q.RulingBlocShare:0.000} / {q.OppositionShare:0.000} / {q.DovishShare:0.000})");
        }
        c.Defines.PartyElections = true;
    }

    private const string Pledge = "test_coalition_pledge";

    private static void Promises()
    {
        var (c, n) = Country(51);
        var list = IdeologyCatalog.Of("social_democracy").Promises;
        try
        {
            PromiseCatalog.Apply(Pledge, JsonDocument.Parse("{\"name\": \"Test pledge\", \"duration_days\": 30, \"check\": {\"min_stability\": 2}}").RootElement, null);
            list.Insert(0, Pledge);
            n.Promises.Clear();
            var a = P(n, 91, "agrarianism", 0.40f, 0.40f, PartyRole.Ruling);
            var b = P(n, 92, "social_democracy", 0.15f, 0.15f);
            var x = P(n, 93, "communism", 0.25f, 0.25f);
            var y = P(n, 94, "communism", 0.20f, 0.20f, platform: "one_party_state");
            Set(c, n, "agrarianism", a, b, x, y);
            PartyPolitics.FormGovernment(c, n, a.Id);
            var promise = n.Promises.FirstOrDefault(p => p.Id == Pledge);
            Check(b.Role == PartyRole.Partner && b.PromiseId == Pledge && promise is not null && promise.MadeDay == c.ElapsedDays,
                "the partner joins on the first promise of its ideology the government may make, made through MakePromiseCommand");
            var since = c.Chronicle.Entries[^1].Sequence;
            var left = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.PartnerLeft];
            SetDay(c, promise.DueDay + 1);
            GovernmentPromises.Tick(c);
            var day = c.ElapsedDays;
            Check(b.Role == PartyRole.Opposition && b.PromiseId == "" && b.LeftGovernmentDay == day &&
                  PartyPolitics.Events[(int)PartyPolitics.PartyEvent.PartnerLeft] == left + 1 &&
                  c.Chronicle.Entries.Any(l => l.Sequence > since && l.Kind == PartyPolitics.PartnerLeftKind && l.ActorId == n.Id),
                "the promise broken, the partner walks out of the government, and the chronicle says why");
            Check(n.Parties.CoalitionDeadlineDay == day + c.Defines.CoalitionDeadlineDays && !n.Parties.Minority && PartyPolitics.GovernmentOf(n).Count == 1,
                "the government, short of a majority and with no partner within reach but the one that left, has CoalitionDeadlineDays to find one");
            var snaps = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.SnapElection];
            for (var d = day + 1; d <= n.Parties.CoalitionDeadlineDay + 7 && n.Parties.SnapElectionDay < 0; d++)
            {
                SetDay(c, d);
                PartyPolitics.Tick(c);
                if (b.Role != PartyRole.Opposition) break;
            }
            Check(b.Role == PartyRole.Opposition, "the party that walked out is not asked back before the next election");
            Check(n.Parties.SnapElectionDay > c.ElapsedDays && n.NextElectionDay <= n.Parties.SnapElectionDay && n.Parties.Minority &&
                  n.Parties.CoalitionDeadlineDay < 0 && PartyPolitics.Events[(int)PartyPolitics.PartyEvent.SnapElection] == snaps + 1,
                $"the deadline past, a snap election is called SnapElectionNoticeDays ahead (on day {n.Parties.SnapElectionDay})");
        }
        finally
        {
            list.Remove(Pledge);
            PromiseCatalog.ResetCatalog();
        }
    }

    private static void KeptPromise()
    {
        var (c, n) = Country(52);
        var list = IdeologyCatalog.Of("social_democracy").Promises;
        try
        {
            PromiseCatalog.Apply(Pledge, JsonDocument.Parse("{\"name\": \"Test pledge\", \"duration_days\": 30, \"check\": {\"min_stability\": 0}}").RootElement, null);
            list.Insert(0, Pledge);
            n.Promises.Clear();
            var a = P(n, 91, "agrarianism", 0.40f, 0.40f, PartyRole.Ruling);
            var b = P(n, 92, "social_democracy", 0.15f, 0.15f);
            var x = P(n, 93, "communism", 0.45f, 0.45f);
            Set(c, n, "agrarianism", a, b, x);
            PartyPolitics.FormGovernment(c, n, a.Id);
            Check(b.PromiseId == Pledge, "the partner asks for the pledge");
            SetDay(c, c.ElapsedDays + 1);
            GovernmentPromises.Tick(c);
            Check(b.Role == PartyRole.Partner && b.PromiseId == "" && n.Promises.All(p => p.Id != Pledge),
                "kept, the promise is concluded and the partner stays in the government without a condition");
        }
        finally
        {
            list.Remove(Pledge);
            PromiseCatalog.ResetCatalog();
        }
    }

    private static void SplitSeats()
    {
        var (c, n) = Country(53);
        var a = P(n, 91, "liberalism", 0.50f, 0.60f, PartyRole.Ruling);
        a.Cohesion = 0.05f;
        var b = P(n, 92, "conservatism", 0.20f, 0.40f);
        Set(c, n, "liberalism", a, b);
        var split = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split];
        var d0 = c.ElapsedDays;
        for (var m = 1; m <= 60 && PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split] == split; m++)
        {
            SetDay(c, d0 + m);
            a.Cohesion = 0.05f;
            PartyPolitics.LiveMonth(c, n);
        }
        // Months without a split may have founded a party (no seats) before the splinter came.
        var splinter = n.Parties.Parties.Where(p => p != a && p != b).OrderByDescending(p => p.Seats).FirstOrDefault();
        Check(splinter is not null && splinter.Seats > 0f && splinter.Role == PartyRole.Opposition &&
              MathF.Abs(n.Parties.Parties.Sum(p => p.Seats) - 1f) < 1e-5f && a.Seats < 0.60f,
            $"a split carries its share of the seats into opposition, the seats still one ({a.Seats:0.000} + {splinter?.Seats:0.000} + {b.Seats:0.000})");
    }

    /// <summary>
    /// The conservatives lose to the social democrats in the player's country (the same politics, the
    /// default) and the hand-over waits for the player. With the traditionalists they would hold a
    /// majority of the new seats, so a weekly review that mended the government would take them in.
    /// </summary>
    private static (Campaign C, Nation N, Party Ruling, Party Near, Party Winner) Defeated(int seed)
    {
        var (c, n) = Country(seed);
        n.IsHuman = true;
        var r = P(n, 91, "conservatism", 0.30f, role: PartyRole.Ruling);
        var t = P(n, 92, "traditionalism", 0.25f);
        var w = P(n, 93, "social_democracy", 0.40f);
        var x = P(n, 94, "socialism", 0.05f);
        Set(c, n, "conservatism", r, t, w, x);
        n.Elections.Control = 0f;
        n.NextElectionDay = c.ElapsedDays;
        ElectoralPolitics.Tick(c);
        return (c, n, r, t, w);
    }

    private static void PendingHandOver()
    {
        var (c, n, r, t, w) = Defeated(47);
        var e = n.Elections;
        var seats = r.Seats + t.Seats;
        Check(e.TransferOnDay > c.ElapsedDays && e.WinnerPartyId == w.Id && PartyPolitics.RulingOf(n) == r && r.Seats < 0.5f && seats > 0.5f &&
              PoliticsCore.IdeologicalDistance(Ideology("conservatism"), Ideology("traditionalism")) <= c.Defines.CoalitionMaxDistance,
            $"the social democrats win ({w.Seats:0.00} of the seats) and the hand-over waits; the conservatives ({r.Seats:0.00}) and the traditionalists within reach would hold {seats:0.00}");
        var since = c.Chronicle.Entries[^1].Sequence;
        var promises = n.Promises.Count;
        var reviews = 0;
        for (var day = c.ElapsedDays + 1; day < e.TransferOnDay; day++)
        {
            SetDay(c, day);
            PartyPolitics.Tick(c);
            GovernmentPromises.Tick(c);
            if (n.Parties.LastReviewDay == day) reviews++;
        }
        Check(reviews >= 3 && PartyPolitics.RulingOf(n) == r && t.Role == PartyRole.Opposition && w.Role == PartyRole.Opposition &&
              n.Parties.Parties.All(p => p.Role != PartyRole.Partner) && n.Promises.Count == promises &&
              n.Parties.CoalitionDeadlineDay < 0 && n.Parties.SnapElectionDay < 0 &&
              !c.Chronicle.Entries.Any(l => l.Sequence > since && l.ActorId == n.Id && l.Kind is PartyPolitics.CoalitionKind or PartyPolitics.SnapKind),
            "every day of the pending hand-over (PartyPolitics.Tick): the government voted out takes in no partner, makes no promise and calls no snap election");
        SetDay(c, e.TransferOnDay);
        ElectoralPolitics.Tick(c);
        Check(PartyPolitics.RulingOf(n) == w && e.TransferOnDay < 0 && (Rulers.HasDualExecutive(n) ? n.HeadOfGovernmentPartyId : n.HeadOfStatePartyId) == w.Id,
            "on the day of the hand-over the winner takes office with its party and puts its government together");
    }

    private static void RefusedResult()
    {
        var (c, n, r, t, w) = Defeated(47);
        var e = n.Elections;
        var next = n.NextElectionDay;
        n.PoliticalPoints = 1000f;
        new ElectionCommand { IssuerId = n.Id, Action = ElectionAction.RefuseResult }.Apply(c);
        Check(e.TransferOnDay < 0 && e.Result == "Incumbent refused to leave" && PartyPolitics.RulingOf(n) == r && n.Parties.Minority &&
              n.Parties.CoalitionDeadlineDay < 0 && n.Ideology == "conservatism",
            "the result refused, the government voted out stays as it stands: a minority of the new seats");
        var since = c.Chronicle.Entries[^1].Sequence;
        var d0 = c.ElapsedDays;
        for (var day = d0 + 1; day <= d0 + 200; day++)
        {
            SetDay(c, day);
            PartyPolitics.Tick(c);
            GovernmentPromises.Tick(c);
        }
        Check(PartyPolitics.RulingOf(n) == r && t.Role == PartyRole.Opposition && w.Role == PartyRole.Opposition && n.Parties.Minority &&
              n.Parties.SnapElectionDay < 0 && n.NextElectionDay == next &&
              !c.Chronicle.Entries.Any(l => l.Sequence > since && l.ActorId == n.Id && l.Kind is PartyPolitics.CoalitionKind or PartyPolitics.SnapKind),
            "and for 200 days it seeks no partner - not the party it kept from power, not the one within reach - and calls no snap election: the next election is the calendar's");
    }

    private static void Settled()
    {
        var c = Campaign.CreateBootstrap(54);
        var nations = c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null).Take(2).ToArray();
        var (x, y) = (nations[0], nations[1]);
        PoliticsCore.SetRegime(c, x, null, "liberalism", RegimeCause.Console);
        PoliticsCore.SetRegime(c, y, null, "conservatism", RegimeCause.Console);
        Check(x.PreviousIdeologyDay < 0 && PoliticsCore.SettledDistance(c, x, y) == PoliticsCore.IdeologicalDistance(x, y),
            "a course changed by any other road leaves nothing to settle");
        PoliticsCore.SetRegime(c, y, null, "communism", RegimeCause.Election);
        var plain = PoliticsCore.IdeologicalDistance(x, y);
        var settled = PoliticsCore.SettledDistance(c, x, y);
        Check(y.PreviousIdeology == "conservatism" && y.PreviousIdeologyDay == c.ElapsedDays && settled < plain &&
              MathF.Abs(settled - PoliticsCore.IdeologicalDistance(Ideology("liberalism"), Ideology("conservatism"))) < 1e-5f,
            $"for a year after an elected course alliances read the nearer of the old and the new ({settled:0.000} against {plain:0.000})");
        SetDay(c, c.ElapsedDays + c.Defines.IdeologyGraceDays);
        Check(PoliticsCore.SettledDistance(c, x, y) == plain, "a year on, the plain distance");
        SetDay(c, y.PreviousIdeologyDay + 10);
        c.Defines.PartyElections = false;
        Check(PoliticsCore.SettledDistance(c, x, y) == plain, "and with elections from parties off, always the plain distance");
        var root = FindRoot();
        Check(File.ReadAllText(Path.Combine(root, "Scripts", "Simulation", "AllianceMaintenance.cs")).Contains("PoliticsCore.SettledDistance(c, a, b)") &&
              File.ReadAllText(Path.Combine(root, "Scripts", "Simulation", "OrganizationDynamics.cs")).Contains("PoliticsCore.SettledDistance(c, member, o)"),
            "alliance upkeep and membership read the settled distance; opinion keeps the plain one");
    }

    private static void Gates()
    {
        var root = Path.Combine(FindRoot(), "Scripts", "Simulation");
        var events = File.ReadAllText(Path.Combine(root, "GovernanceEvents.cs"));
        var rulers = File.ReadAllText(Path.Combine(root, "Rulers.cs"));
        var covert = File.ReadAllText(Path.Combine(root, "CovertOperations.cs"));
        var elections = File.ReadAllText(Path.Combine(root, "ElectoralPolitics.cs"));
        Check(events.Contains("nation.IsHuman && !campaign.Defines.PoliticsStrikesPlayers") &&
              rulers.Contains("(!nation.IsHuman || campaign.Defines.PoliticsStrikesPlayers)") &&
              covert.Contains("target.IsHuman && !c.Defines.PoliticsStrikesPlayers") &&
              elections.Contains("if (n.IsHuman && !c.Defines.PoliticsStrikesPlayers || PoliticsCore") &&
              !Regex.IsMatch(elections, @"if \(n\.IsHuman \|\| PoliticsCore"),
            "the player's exceptions of GovernanceEvents, the successor's drift, a coup from abroad and the course of the elections without parties (Alternate) read PoliticsStrikesPlayers");
    }

    // ---- the world ---------------------------------------------------------------------------------

    private static void World()
    {
        var before = (long[])PartyPolitics.Events.Clone();
        var (c, bad) = Years(55, 730);
        var events = PartyPolitics.Events.Zip(before, (a, b) => a - b).ToArray();
        long E(PartyPolitics.PartyEvent k) => events[(int)k];
        Console.WriteLine("INFO politics step 6: two years of elections on seed 55: " + string.Join(", ",
            new[] { PartyPolitics.PartyEvent.Election, PartyPolitics.PartyEvent.ElectionLost, PartyPolitics.PartyEvent.Government,
                    PartyPolitics.PartyEvent.Coalition, PartyPolitics.PartyEvent.Minority, PartyPolitics.PartyEvent.CourseChanged,
                    PartyPolitics.PartyEvent.PartnerLeft, PartyPolitics.PartyEvent.SnapElection }.Select(k => $"{k} {E(k)}")));
        Check(bad.Count == 0, $"every week of two years: seats sum to one, the course is held by a party in government, a majority or a known minority or a deadline, partners legal, nothing seated without parties ({string.Join(" | ", bad.Take(4))})");
        Check(E(PartyPolitics.PartyEvent.Election) > 40 && E(PartyPolitics.PartyEvent.ElectionLost) > 0 &&
              E(PartyPolitics.PartyEvent.ElectionLost) < E(PartyPolitics.PartyEvent.Election) &&
              E(PartyPolitics.PartyEvent.Coalition) > 0 && E(PartyPolitics.PartyEvent.Coalition) < E(PartyPolitics.PartyEvent.Government) &&
              E(PartyPolitics.PartyEvent.CourseChanged) > 0,
            "the elections have more than one outcome: won and lost, governments alone and with partners, courses kept and changed");

        var (again, _) = Years(55, 730);
        Check(CampaignFingerprint.Of(again) == CampaignFingerprint.Of(c), "the same seed gives the same world twice");

        var (b, _) = Reload(c, "step6");
        Check(b is not null && c.Nations.All(n => Json(n.Parties?.Parties) == Json(b.NationById(n.Id).Parties?.Parties)) &&
              CampaignFingerprint.Of(b) == CampaignFingerprint.Of(c),
            "a save comes back with the seats, votes, roles and conditions bit for bit");
        Live(c, 120, spread: false);
        Live(b, 120, spread: false);
        Check(CampaignFingerprint.Of(b) == CampaignFingerprint.Of(c), "and the loaded world votes and governs on as the one that went on");

        var n0 = Living(c).First(n => PartyPolitics.ElectsParties(c, n) && n.Parties.Parties.Count(p => p.Status == PartyStatus.Legal) >= 2);
        n0.NextElectionDay = c.ElapsedDays + 30;
        var poll = PartyPolitics.Poll(c, n0);
        n0.NextElectionDay = c.ElapsedDays + c.Defines.PollDays + 1;
        Check(poll.Count >= 2 && MathF.Abs(poll.Sum(p => p.Share) - 1f) < 1e-4f && poll.All(p => p.Spread > 0f) && PartyPolitics.Poll(c, n0).Count == 0,
            "the poll shows the legal parties' shares and their spread in the last PollDays, and nothing earlier");

        var print = CampaignFingerprint.Of(c);
        var party = n0.Parties.Parties.First(p => p.Seats > 0f);
        party.Seats += 0.002f;
        Check(CampaignFingerprint.Of(c) != print, "a party's seats count in the fingerprint to 0.001");
        party.Seats -= 0.002f;
        n0.Parties.CoalitionDeadlineDay = c.ElapsedDays + 1;
        Check(CampaignFingerprint.Of(c) != print, "and the government's deadline");
        n0.Parties.CoalitionDeadlineDay = -1;
    }

    /// <summary>A bootstrapped world, its elections spread over the first two years, run on the four passes elections touch.</summary>
    private static (Campaign C, List<string> Bad) Years(int seed, int days)
    {
        var c = Mapped(seed);
        FillWeek(c);
        ElectoralPolitics.Tick(c);
        var bad = new List<string>();
        Live(c, days, spread: true, bad);
        return (c, bad);
    }

    private static void Live(Campaign c, int days, bool spread, List<string> bad = null)
    {
        var d0 = c.ElapsedDays;
        if (spread)
            foreach (var n in c.Nations)
                if (n.Elections is { Suspended: false } && n.NextElectionDay > d0)
                    n.NextElectionDay = d0 + 5 + (n.Id * 37) % Math.Max(30, days - 60);
        for (var day = 1; day <= days; day++)
        {
            SetDay(c, d0 + day);
            ElectoralPolitics.Tick(c);
            PartyPolitics.Tick(c);
            ParliamentaryPolitics.Tick(c);
            GovernmentPromises.Tick(c);
            if (bad is not null && day % 7 == 0) Invariants(c, d0 + day, bad);
        }
    }

    private static void Invariants(Campaign c, int day, List<string> bad)
    {
        foreach (var n in Living(c))
        {
            if (bad.Count > 20) return;
            var s = n.Parties;
            var parties = s.Parties;
            var seats = parties.Sum(p => (double)p.Seats);
            if (PoliticsCore.GovernmentOf(n).PartySystem != PartySystemKind.Multi)
            {
                if (seats != 0 || parties.Any(p => p.Role == PartyRole.Partner)) bad.Add($"day {day} {n.Tag}: seated under {n.Government}");
                continue;
            }
            if (parties.Count == 0) continue;
            var government = parties.Where(p => p.Role is PartyRole.Ruling or PartyRole.Partner).Sum(p => (double)p.Seats);
            if (Math.Abs(seats - 1) > 1e-3) bad.Add($"day {day} {n.Tag}: seats {seats:0.0000}");
            if (parties.Count(p => p.Role == PartyRole.Ruling) != 1) bad.Add($"day {day} {n.Tag}: not one ruling party");
            if (government <= 0.5 && !s.Minority && s.CoalitionDeadlineDay < 0) bad.Add($"day {day} {n.Tag}: {government:0.00} of the seats, no minority, no deadline");
            if (!parties.Any(p => p.Role is PartyRole.Ruling or PartyRole.Partner && p.Ideology == n.Ideology)) bad.Add($"day {day} {n.Tag}: course {n.Ideology} held by nobody in government");
            if (s.GoverningIdeology != n.Ideology) bad.Add($"day {day} {n.Tag}: governing {s.GoverningIdeology} ≠ {n.Ideology}");
            if (parties.Any(p => p.Role == PartyRole.Partner && p.Status != PartyStatus.Legal)) bad.Add($"day {day} {n.Tag}: an illegal partner");
            if (parties.Any(p => !float.IsFinite(p.Seats) || p.Seats < 0 || !float.IsFinite(p.Votes) || p.Votes < 0)) bad.Add($"day {day} {n.Tag}: a seat or vote out of range");
        }
    }

    private static void Interface()
    {
        var root = FindRoot();
        var ui = File.ReadAllText(Path.Combine(root, "Scripts", "ui", "ElectionsUI.cs"));
        var lines = Regex.Match(ui, @"private void AddPartyElectionLines\(.*?\n    }", RegexOptions.Singleline).Value;
        Check(lines.Length > 0 && !lines.Contains("Button") && !lines.Contains("ActionButton") && Regex.Matches(ui, "ActionButton\\(").Count == 1,
            "the seats, the government and the poll are lines of text in the elections section: no new button");
        var keys = new[] { "Seats: {0}", "Governing parties: {0}", "Minority government: {0}", "Poll, {0} day(s) to the election: {1}",
            "chronicle.coalition_formed", "chronicle.coalition_left", "chronicle.snap_election", "Same politics for player countries",
            "Coups against player countries are disabled in campaign settings." };
        var en = Table(Path.Combine(root, "game", "localization", "english", "zz_491_party_elections.json"));
        var ru = Table(Path.Combine(root, "game", "localization", "russian", "zz_491_party_elections.json"));
        Check(keys.All(k => en.ContainsKey(k) && ru.ContainsKey(k) && ru[k] != k && ru[k].Length > 0) && keys.Where(k => k.Contains("{0}")).All(k => ru[k].Contains("{0}")),
            "every new line is translated into Russian, its placeholders kept");
        var description = ru.First(p => p.Key.StartsWith("On: your country lives", StringComparison.Ordinal)).Value;
        Check(Regex.IsMatch(description, @"\bтвоя\b|\bты\b|\bтвоей\b"), "the option's Russian text speaks to the player with «ты»");
    }

    // ---- I.9.5: the passive rules for a player's country and the computer's -------------------------

    /// <summary>
    /// One seed, three worlds on the same passive passes - elections, parties, chamber, promises and
    /// governance transitions every day, a successor in the countries without elections on one day -
    /// from day 730 (a successor's drift waits for it) for 420 days, elections spread over them. Every
    /// country at peace that nobody plays is the player's in two of them and the computer's in the
    /// first. The computer's only commands on these passes are its answer to an election it lost (and
    /// a postponement at war, kept out by peace): the player gives the same answer on the same day,
    /// the rest is the rules'. With PoliticsStrikesPlayers on the player's world is the computer's,
    /// fingerprint for fingerprint; with it off the same countries keep their politics and it is not.
    /// </summary>
    private static void PassiveParity()
    {
        // A weekly roll of GovernanceEvents forty times the game's, so that transitions reach the
        // player's countries inside the window (the same in every world).
        GovernanceEvents.Merge("{\"base\": 0.2}");
        try { PassiveParityWorlds(); }
        finally { GovernanceEvents.ResetCatalog(); }
    }

    private static void PassiveParityWorlds()
    {
        const int seed = 57, days = 420, start = 730;
        var computer = Campaign.CreateBootstrap(seed);
        var player = Campaign.CreateBootstrap(seed);
        var kept = Campaign.CreateBootstrap(seed);
        kept.Defines.PoliticsStrikesPlayers = false;
        var worlds = new[] { computer, player, kept };
        foreach (var w in worlds)
        {
            SetDay(w, start);
            FillWeek(w);
            ElectoralPolitics.Tick(w);
        }
        var marked = computer.Nations
            .Where(n => n.Population > 0 && n.Movement is null && !n.IsHuman && !Warfare.OpenWars(computer).Any(w => !w.Ended && w.Involves(n.Id)))
            .Select(n => n.Id).ToList();
        foreach (var w in new[] { player, kept })
            foreach (var id in marked) w.NationById(id).IsHuman = true;
        var d0 = computer.ElapsedDays;
        foreach (var w in worlds)
            foreach (var n in w.Nations)
                if (n.Elections is { Suspended: false } && n.NextElectionDay > d0)
                    n.NextElectionDay = d0 + 5 + (n.Id * 37) % (days - 60);
        var electing = marked.Where(id => PartyPolitics.ElectsParties(computer, computer.NationById(id))).ToList();
        var rounds = electing.ToDictionary(id => id, id => computer.NationById(id).Elections?.Round ?? 0);
        var successors = marked.Where(id => !ElectoralPolitics.Eligible(computer.NationById(id))).ToList();
        int handOvers = 0, refusals = 0, transitions = 0, drifts = 0, keptTransitions = 0;
        for (var day = 1; day <= days; day++)
        {
            foreach (var w in worlds)
            {
                SetDay(w, d0 + day);
                ElectoralPolitics.Tick(w);
            }
            // A hand-over the computer answered on the day of its election, the player answers the same way.
            foreach (var id in marked)
            {
                var mine = computer.NationById(id).Elections;
                var theirs = player.NationById(id).Elections;
                if (theirs is not { TransferOnDay: >= 0 } || theirs.LastDay != d0 + day || mine is not { TransferOnDay: < 0 }) continue;
                var refused = mine.Result == "Incumbent refused to leave";
                new ElectionCommand { IssuerId = id, Action = refused ? ElectionAction.RefuseResult : ElectionAction.AcceptResult }.Apply(player);
                handOvers++;
                if (refused) refusals++;
            }
            foreach (var w in worlds)
            {
                PartyPolitics.Tick(w);
                ParliamentaryPolitics.Tick(w);
                GovernmentPromises.Tick(w);
                GovernanceEvents.Tick(w);
            }
            transitions += computer.GovernanceRecent.Count(r => marked.Contains(r.Nation.Id));
            keptTransitions += kept.GovernanceRecent.Count(r => marked.Contains(r.Nation.Id));
            if (day != 120) continue;
            foreach (var id in successors)
                foreach (var w in worlds)
                {
                    var n = w.NationById(id);
                    var was = n.Ideology;
                    Rulers.ReplaceHeadOfState(w, n, "ruler_died");
                    if (w == computer && n.Ideology != was) drifts++;
                }
        }
        var elections = electing.Sum(id => (computer.NationById(id).Elections?.Round ?? 0) - rounds[id]);
        Console.WriteLine($"INFO politics step 6: parity on seed {seed}, {marked.Count} countries the player's: {elections} elections from parties, " +
                          $"{handOvers} hand-overs answered ({refusals} refused), {transitions} governance transitions, {drifts} successors' drifts");
        Check(electing.Count > 20 && elections > 20 && handOvers > 0 && transitions > 0 && drifts > 0,
            $"the window holds what the gates guard: elections from parties ({elections}), lost ones answered ({handOvers}), governance transitions ({transitions}) and successors' drifts ({drifts}) in the player's countries");
        var print = CampaignFingerprint.Of(computer);
        Check(CampaignFingerprint.Of(player) == print,
            "with PoliticsStrikesPlayers on, an idle player's country and the computer's give one fingerprint on the passive rules");
        Check(CampaignFingerprint.Of(kept) != print && keptTransitions == 0,
            "with it off the same countries keep their politics: no governance transition reaches them, and the world parts");
    }

    // ---- helpers ------------------------------------------------------------------------------------

    /// <summary>A seeded multi-party country of the computer's, with elections, at peace.</summary>
    private static (Campaign C, Nation N) Country(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        FillWeek(c);
        ElectoralPolitics.Tick(c);
        var n = Living(c).Where(x => !x.IsHuman && x.Population > 1_000_000 && PoliticsCore.GovernmentOf(x).PartySystem == PartySystemKind.Multi &&
                                     PoliticsCore.GovernmentOf(x).Seats == SeatRule.Proportional && ElectoralPolitics.Eligible(x) &&
                                     x.Elections is { Suspended: false, TransferOnDay: < 0 } && !Warfare.OpenWars(c).Any(w => !w.Ended && w.Involves(x.Id)))
            .OrderBy(x => x.Id).First();
        return (c, n);
    }

    /// <summary>A bootstrapped world on the map, so it can be saved as a player's is.</summary>
    private static Campaign Mapped(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message))
            throw new Exception(message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            map.AttachHydrology(hydrology);
        c.AttachProvinceTopology(map);
        return c;
    }

    private static Party P(Nation n, int serial, string ideology, float support, float seats = 0f, PartyRole role = PartyRole.Opposition, string platform = null) =>
        new()
        {
            Id = n.Tag + ".p" + serial, Ideology = ideology, Platform = platform ?? n.Government, NameKey = "party_name.peoples_party",
            Status = PartyStatus.Legal, Role = role, Support = support, Seats = seats, Votes = seats, Organisation = 0.4f, Cohesion = 0.7f,
            RulingSinceDay = role == PartyRole.Ruling ? 0 : -1
        };

    /// <summary>The country's course and parties as given, its government standing as they say.</summary>
    private static void Set(Campaign c, Nation n, string course, params Party[] parties)
    {
        if (n.Ideology != course) PoliticsCore.SetRegime(c, n, null, course, RegimeCause.Console);
        var s = n.Parties;
        s.Parties = parties.ToList();
        s.GoverningIdeology = course;
        s.Minority = false;
        s.CoalitionDeadlineDay = -1;
        s.SnapElectionDay = -1;
        s.GovernmentFormedDay = c.ElapsedDays;
        s.NextPartySerial = 100;
        s.Unrepresented = Math.Max(0f, 1f - parties.Sum(p => p.Support));
        if (n.Elections is { } e) { e.TransferOnDay = -1; e.Winner = ""; e.WinnerPartyId = ""; e.Suspended = false; }
    }

    private static Nation Ideology(string id) => new() { Ideology = id };

    private static Dictionary<string, string> Table(string path)
    {
        var text = string.Join("\n", File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        return JsonSerializer.Deserialize<Dictionary<string, string>>(text);
    }

    private static (Campaign Loaded, string Warning) Reload(Campaign c, string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-parties-" + Guid.NewGuid().ToString("N"));
        try
        {
            SaveSystem.Save(folder, name, c, "tests");
            var loaded = SaveSystem.Load(folder, name, "tests");
            return (loaded.Campaign, loaded.Warning ?? "");
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static IEnumerable<Nation> Living(Campaign c) =>
        c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null && n.Parties is { Initialized: true });

    private static string Json(List<Party> parties) =>
        parties is null ? "null" : JsonSerializer.Serialize(parties, new JsonSerializerOptions { IncludeFields = true });

    private static void FillWeek(Campaign c)
    {
        var d0 = c.ElapsedDays;
        for (var day = 0; day < 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static string FindRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "Scripts", "Simulation")) && Directory.Exists(Path.Combine(dir.FullName, "game")))
                    return dir.FullName;
        throw new Exception("the project root was not found from the test's working directory");
    }
}
