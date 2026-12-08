using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using DealOrForce.Simulation;
using static ForeignSwayThresholdTests;

/// <summary>
/// The edges of step 12 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.12), found by its review on 8 December
/// 2026: the day's pass of foreign sway finished on another thread is the same world (the review's lists are
/// the thread's own); a paper of an ask outliving its asker is void with no price; the ultimatum after a backed
/// coup is put once, past the asker's own pause; the asks stay inside the world's switches; and the second path
/// to land runs whole - a rising armed by a power, its war ended with it standing, the power's stake at 80, the
/// ask to join closed three years and then accepted.
/// </summary>
public static class InfluenceAskEdgeTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("influence edges: " + label);
        Console.WriteLine("PASS influence edges: " + label);
    }

    [TestSuite("--sway-thread-hop-only", Order = 3313, IncludeInDefaultRun = true,
        Description = "Foreign sway's day pass resumed on a fresh thread after every yield (as BackgroundSimRunner.RunWrite finishes a step on the main thread) gives the stakes and the fingerprint of the pass run on one thread, bit for bit, for 28 days of a mapped world with backings and leases in force.")]
    public static void RunThreadHop()
    {
        ThreadHop();
    }

    [TestSuite("--influence-edges-only", Order = 3314, IncludeInDefaultRun = true,
        Description = "Influence asks at their edges: a paper whose asker died is void with no price (lapsed, declined, swept); the satellite ultimatum after a backed coup is put at once after the refusal that rolled the coup and open to a player asker inside its 60 days, once; no ask without the deals switch, no lease without land_arrangements; a backed rising whose war ends with it standing gives its sponsor a stake of 80, the join closed for 1095 days and then accepted.")]
    public static void RunEdges()
    {
        DeadAsker();
        AfterCoupUltimatum();
        Switches();
        SplinterToJoin();
    }

    // ---- the pass on another thread ----------------------------------------------------------------------

    private static void ThreadHop()
    {
        var one = Mapped(31);
        var hopped = Mapped(31);
        for (var day = 0; day < 40; day++)
        {
            one.TickDay();
            hopped.TickDay();
        }
        Check(CampaignFingerprint.Of(one) == CampaignFingerprint.Of(hopped), $"two worlds of seed 31 agree after 40 days ({CampaignFingerprint.Of(one):X16})");
        var backings = hopped.Sponsorships.Count(s => !s.Ended);
        var leases = hopped.LandArrangements.Count(a => a.Kind == LandArrangementSystem.Lease);
        Check(backings > 0 && hopped.Nations.Any(n => n?.SwayStakes is { Count: > 0 }),
            $"the pass has what it shares to read: {backings} backings and {leases} leases in force, stakes held");
        var hops = 0;
        var start = one.ElapsedDays;
        for (var k = 1; k <= 28; k++)
        {
            SetDay(one, start + k);
            SetDay(hopped, start + k);
            ForeignSway.Tick(one);
            hops += Hop(hopped);
        }
        var a = Stakes(one);
        var b = Stakes(hopped);
        var firstDiff = 0;
        while (firstDiff < Math.Min(a.Length, b.Length) && a[firstDiff] == b[firstDiff]) firstDiff++;
        Check(a == b, $"28 days of the pass, each resumed on a fresh thread after every yield ({hops} threads), hold every stake bit for bit" +
                      (a == b ? $" ({a.Length / 1024} KB of stakes)" : $": first difference at {firstDiff}: '{Around(a, firstDiff)}' against '{Around(b, firstDiff)}'"));
        Check(CampaignFingerprint.Of(one) == CampaignFingerprint.Of(hopped), $"and the two worlds keep one fingerprint ({CampaignFingerprint.Of(hopped):X16})");
    }

    /// <summary>The day's pass, every resumption on a new thread whose scratch is fresh, a yield after every country.</summary>
    private static int Hop(Campaign c)
    {
        var stages = ForeignSway.TickStages(c).GetEnumerator();
        var more = true;
        Exception error = null;
        var threads = 0;
        while (more && error is null)
        {
            var thread = new Thread(() =>
            {
                Campaign.StageOverdueOverride = static () => true;
                try { more = stages.MoveNext(); }
                catch (Exception e) { error = e; }
                finally { Campaign.StageOverdueOverride = null; }
            });
            thread.Start();
            thread.Join();
            threads++;
        }
        stages.Dispose();
        if (error is not null) throw new Exception("influence edges: the hopped pass threw", error);
        return threads;
    }

    private static string Stakes(Campaign c)
    {
        var text = new StringBuilder();
        foreach (var n in c.Nations)
        {
            if (n?.SwayStakes is not { Count: > 0 } stakes) continue;
            foreach (var s in stakes)
                text.Append(n.Id).Append('>').Append(s.Actor).Append(':')
                    .Append(BitConverter.SingleToInt32Bits(s.Stake)).Append('/').Append(BitConverter.SingleToInt32Bits(s.Passive)).Append('/')
                    .Append(s.Tier).Append('/').Append(BitConverter.SingleToInt32Bits(s.DebtLeverage)).Append('/')
                    .Append(s.MilLeverage ? 1 : 0).Append('/').Append(s.SplinterBacked ? 1 : 0).Append('/').Append(s.Programmes).Append(';');
        }
        return text.ToString();
    }

    private static string Around(string s, int at) => s.Substring(Math.Max(0, at - 40), Math.Min(80, s.Length - Math.Max(0, at - 40)));

    // ---- a paper outliving its asker ---------------------------------------------------------------------

    private static void DeadAsker()
    {
        foreach (var way in new[] { "swept", "declined", "lapsed" })
        {
            var (c, n, powers) = Scene(41);
            var asker = powers[0];
            var stake = Ripe(c, n, asker);
            n.IsHuman = true;
            Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out var why) == "paper", $"{way}: a player's country gets a paper: " + why);
            var paper = c.DealOffers.Last();
            var lent = stake.Lent;
            var theirs = asker.Treasury;
            var mine = n.Treasury;
            // The asker dies while the paper waits.
            asker.Population = 0;
            switch (way)
            {
                case "swept":
                    DealNegotiations.Tick(c);
                    break;
                case "declined":
                    DealNegotiations.Respond(c, n.Id, paper.Id, DealReply.Decline);
                    break;
                default:
                    SetDay(c, paper.ExpiresDay);
                    DealNegotiations.Respond(c, n.Id, paper.Id, DealReply.Accept);
                    break;
            }
            var pressed = CampaignDiplomacy.Peek(c, n.Id, asker.Id)?.Reasons.Any(r => r.Id == "sought_our_submission") == true;
            Check(paper.State == DealOfferState.Invalidated && paper.Reason == "influence.paper.gone",
                $"{way}: the paper of a dead asker is void ({paper.State}, {paper.Reason})");
            Check(stake.Lent == lent && asker.Treasury == theirs && n.Treasury == mine && stake.RefusedDay == -1 && !pressed && !n.IsSubject,
                $"{way}: and nothing is paid - no debts called into a dead treasury, no reason for war, no grievance of being pressed");
            Check(c.SwayCounters.Asks[^1].Outcome == "invalidated", $"{way}: the ask is recorded as void");
        }
    }

    // ---- the ultimatum after a backed coup (the second way to the second rung) ----------------------------

    /// <summary>A country that will refuse protection and lose its government to the coup its refusal rolls.</summary>
    private static (Campaign C, Nation N, Nation Asker, SwayStake Stake) CoupScene(int seed, bool humanAsker)
    {
        var (c, n, powers) = Scene(seed);
        var asker = powers[0];
        asker.IsHuman = humanAsker;
        var stake = Put(c, n, asker, 80f, 3);
        n.Stability = 0.05f;
        CampaignDiplomacy.Get(c, n.Id, asker.Id).Opinion = -100f;
        var party = n.Parties.Parties.Where(p => p.Role == PartyRole.Opposition && p.Status == PartyStatus.Legal).OrderByDescending(p => p.Support).First();
        stake.Programmes = ForeignSwayCatalog.Programme("party_support").Bit;
        stake.BackedPartyId = party.Id;
        // A sure roll: the backing alone makes the coup certain.
        c.Defines.CoupForeignBacking = 2f;
        return (c, n, asker, stake);
    }

    private static void AfterCoupUltimatum()
    {
        var after = InfluenceAsks.Find("satellite_after_coup");
        {
            var (c, n, asker, _) = CoupScene(24, humanAsker: false);
            var coups = c.SwayCounters.CoupsBacked;
            Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out var why) == "refused", "a country that hates the asker refuses protection: " + why);
            Check(c.SwayCounters.CoupsBacked == coups + 1, "the refusal rolls the coup the asker backs, and it succeeds");
            var put = c.SwayCounters.Asks.LastOrDefault(r => r.Ask == after.Id);
            Check(put is not null && put.Day == c.ElapsedDays && put.AfterCoup && put.Outcome is "accepted" or "refused",
                $"the computer puts the satellite ultimatum to the new regime at once, past the pause its own ask set that day ({put?.Outcome ?? "not put"})");
            Check(InfluenceAsks.Check(c, asker, n, after, out _) != InfluenceRefusal.None, "and only once per coup");
        }
        {
            var (c, n, asker, stake) = CoupScene(24, humanAsker: true);
            Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out _) == "refused", "the same refusal to a player's ask");
            Check(stake.LastAskDay == c.ElapsedDays && !c.SwayCounters.Asks.Any(r => r.Ask == after.Id),
                "the coup is the player's to answer: nothing is put for it, and its pause of 90 days has just begun");
            Check(InfluenceAsks.Check(c, asker, n, after, out _) == InfluenceRefusal.None,
                "yet the satellite ultimatum is open to the player inside its 60 days, as it is to the computer");
            var command = new InfluenceAskCommand { IssuerId = asker.Id, TargetId = n.Id, Ask = after.Id };
            command.Apply(c);
            Check(command.Outcome is "accepted" or "refused", $"the player puts it through the command ({command.Outcome})");
            Check(InfluenceAsks.Check(c, asker, n, after, out _) != InfluenceRefusal.None, "and once only");
        }
        {
            var (c, n, asker, stake) = CoupScene(24, humanAsker: true);
            InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out _);
            SetDay(c, c.ElapsedDays + after.AfterBackedCoupDays + 1);
            stake.LastAskDay = -1;
            Check(InfluenceAsks.Check(c, asker, n, after, out _) == InfluenceRefusal.Coup, "after its 60 days the ultimatum is closed");
        }
    }

    // ---- the world's switches ---------------------------------------------------------------------------------

    private static void Switches()
    {
        var (c, n, powers) = Scene(42);
        var asker = powers[0];
        Ripe(c, n, asker);
        var lease = InfluenceAsks.Find("port_lease");
        c.SetFeature("land_arrangements", false);
        Check(InfluenceAsks.Check(c, asker, n, lease, out _) == InfluenceRefusal.Mechanic &&
              InfluenceAsks.Put(c, asker.Id, n.Id, lease.Id, out _) == "" && c.LandArrangements.All(a => a.Origin != "influence"),
            "with land_arrangements off no port is leased through influence (a lease nobody charges, ends or clears)");
        Check(InfluenceAsks.Refusal(c, asker.Id, n.Id, lease.Id) == Loc.Get("influence.refuse.mechanic"), "the dossier says why");
        c.SetFeature("land_arrangements", true);
        Check(InfluenceAsks.Check(c, asker, n, lease, out _) != InfluenceRefusal.Mechanic, "with it on the lease is weighed again");
        c.SetFeature("deals", false);
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("protectorate"), out _) == InfluenceRefusal.Mechanic &&
              InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("kin_plebiscite"), out _) == InfluenceRefusal.Mechanic &&
              InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("join"), out _) == InfluenceRefusal.Mechanic,
            "with deals off no ask is put, to the computer as to the player (whose paper the deals' switch voids)");
        c.SetFeature("deals", true);
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("protectorate"), out _) == InfluenceRefusal.None, "with deals on the ripe country is asked again");
    }

    // ---- the second path to land: a backed rising, its birth, the join ---------------------------------------

    private static bool SharesPeople(Nation a, Nation b)
    {
        var theirs = DemographyCatalog.PrimaryCulture(b.Tag);
        return !string.IsNullOrWhiteSpace(theirs) && DemographyCatalog.IsPrimary(a.Tag, theirs);
    }

    private static void SplinterToJoin()
    {
        var c = Mapped(43);
        bool Free(Nation x) => ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0 && !x.IsHuman &&
                               SubjectSystem.SubjectCount(c, x) == 0 && c.HasOwnedLand(x) && !c.Wars.Any(w => !w.Ended && w.Involves(x.Id));
        Nation sponsor = null, rising = null, mother = null;
        foreach (var s in c.ActiveNations.Where(x => Free(x) && x.SecededFromId < 0 && c.StatesOf(x).Length >= 2).OrderBy(x => x.Id))
        {
            sponsor = c.ActiveNations.Where(p => p.Id != s.Id && Free(p) && SharesPeople(p, s) && ProxyWars.MaximumLevel(p) >= 1 &&
                                                 CampaignDiplomacy.Peek(c, p.Id, s.Id)?.Stance is not DiplomaticStance.Allied)
                .OrderByDescending(p => p.Gdp).ThenBy(p => p.Id).FirstOrDefault();
            if (sponsor is null) continue;
            mother = c.ActiveNations.Where(m => m.Id != s.Id && m.Id != sponsor.Id && Free(m) &&
                                                CampaignDiplomacy.Peek(c, m.Id, sponsor.Id)?.Stance is not DiplomaticStance.Allied &&
                                                CampaignDiplomacy.Peek(c, m.Id, s.Id)?.Stance is not DiplomaticStance.Allied)
                .OrderBy(m => m.Id).FirstOrDefault();
            if (mother is null) continue;
            rising = s;
            break;
        }
        Check(rising is not null, $"a rising to back: {rising?.Tag} against {mother?.Tag}, armed by {sponsor?.Tag}, whose people it shares");
        sponsor.Treasury = 10_000f;
        var before = c.SwayCounters.SplintersBacked;

        // The rising: it breaks from the mother, the mother fights it, the sponsor arms it.
        SecessionResponse.Begin(c, mother, rising);
        var war = CampaignDiplomacy.DeclareWar(c, mother.Id, rising.Id);
        Check(war is not null && war.Involves(rising.Id) && !war.Involves(sponsor.Id), "the mother makes war on its breakaway");
        Check(ProxyWars.Sponsor(c, sponsor, war, rising, 1), "the sponsor arms the rising: " + ProxyWars.Block(c, sponsor, war, rising, 1));
        // The war goes on long enough to be ended by a white peace, the rising standing.
        var minimum = PeaceTermCatalog.Of(PeaceTerms.WhitePeace).MinimumDays;
        SetDay(c, war.StartedDay + Math.Max(1, minimum) + 1);
        PeaceNegotiation.Resolve(c, war, rising.Id, PeaceTerms.WhitePeace, requireAcceptance: false);
        Check(war.Ended && ForeignSway.IsCountry(c, rising) && rising.SecededFromId == mother.Id,
            $"the war ends and {rising.Tag} stands as its own country, seceded from {mother.Tag}");
        var stake = ForeignSway.StakeOf(rising, sponsor.Id);
        Check(stake is { SplinterBacked: true } && stake.Stake >= c.Defines.SponsoredSplinterStake - 1e-4f &&
              c.SwayCounters.SplintersBacked == before + 1,
            $"the country is born with the sponsor's stake at {c.Defines.SponsoredSplinterStake:0} ({stake?.Stake:0.0}, tier {stake?.Tier})");
        Check(c.Sponsorships.Any(s => s.SponsorId == sponsor.Id && s.ClientId == rising.Id && !s.Ended),
            "marked from the war's own backing, before ProxyWars ends it as \"war over\"");
        var join = InfluenceAsks.Find("join");
        Check(InfluenceAsks.Check(c, sponsor, rising, join, out _) == InfluenceRefusal.Closed,
            "the ask to join is closed for 36 months: the mother and the rivals have their window");

        // Three years on, the sponsor has kept it close: its sphere, its debt, an unsteady government.
        SetDay(c, stake.SinceDay + join.ClosedDays + 1);
        var held = Ripe(c, rising, sponsor);
        Check(ReferenceEquals(held, stake) && held.SplinterBacked, "the same stake, still the splinter's");
        var statesBefore = c.StatesOf(sponsor).Length;
        var outcome = InfluenceAsks.Put(c, sponsor.Id, rising.Id, join.Id, out var why);
        var record = c.SwayCounters.Asks[^1];
        Check(outcome == "accepted", $"{rising.Tag} asks to join {sponsor.Tag} ({outcome}{(why == InfluenceRefusal.None ? "" : " " + why)}, readiness {record.Readiness:0.00} against {join.MinReadiness:0.00})");
        Check(!ForeignSway.IsCountry(c, rising) || c.StatesOf(rising).Length == 0, $"{rising.Tag} is gone into {sponsor.Tag}");
        Check(c.StatesOf(sponsor).Length > statesBefore, $"its land is {sponsor.Tag}'s ({statesBefore} -> {c.StatesOf(sponsor).Length} regions)");
        var grievance = CampaignDiplomacy.Peek(c, mother.Id, sponsor.Id)?.Reasons.Any(r => r.Id == "took_our_land") == true;
        Check(record.Voluntary != grievance, $"a join under pressure leaves the mother its grievance (voluntary {record.Voluntary})");
    }
}
