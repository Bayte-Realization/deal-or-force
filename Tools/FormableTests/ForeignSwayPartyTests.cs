using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// Step 11 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.3.3, II.3.6, II.4, II.10): the seam of
/// foreign sway with the parties. The caps of the seam (the outside push on an ideology, the share
/// of a party made from abroad), the support of a party checked by metamorphic relations (no
/// backing is no change to the bit, more stake is more support, who backs and how it is paid make
/// no difference, two backers add up), the party programmes' one check, the fates of a backed party,
/// and exposure: what it costs and the backlash it gives for half a year.
/// </summary>
public static class ForeignSwayPartyTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("sway seam: " + label);
        Console.WriteLine("PASS sway seam: " + label);
    }

    [TestSuite("--sway-seam-caps-only", Order = 3307, IncludeInDefaultRun = true,
        Description = "Foreign sway step 11, the caps of the seam with the parties: the data of the two party programmes and the seam's numbers; the outside push on one ideology held to 0.015 a week each way however many powers pull or push; foreign backing at most 1 and the share of a party made from abroad within min(0.15, 0.5 · S) for any party and any backing; the party programmes' one check (stake, party, legal, other party, network, lying low, the switch); 150 days of a mapped world held inside both caps, with what the computer did there.")]
    public static void RunCaps()
    {
        Data();
        PullCap();
        SupportCap();
        Commands();
        World();
    }

    [TestSuite("--sway-support-metamorphic-only", Order = 3308, IncludeInDefaultRun = true,
        Description = "Foreign sway step 11, the support of a party by metamorphic relations: a backing of nothing changes the parties' review to the bit, a larger stake raises the backed party's target and lowers every other's, who backs it and whether openly or covertly change nothing, two backers add up to one with their stakes together, the seam's switch gives the unbacked review, culture and media pull towards the power's ideology; and the fates of a backed party - merged, gone, banned.")]
    public static void RunMetamorphic()
    {
        Identity();
        Monotone();
        WhoAndHow();
        Additive();
        SeamOff();
        Pull();
        Fates();
    }

    [TestSuite("--sway-exposure-only", Order = 3309, IncludeInDefaultRun = true,
        Description = "Foreign sway step 11, exposure: the weekly chance of each kind (covert from counter-intelligence and the network), a covert funding found out (ended, stake x0.6, meddled_in_our_politics, a public line, the party's fifth through its wave, the network halved and lying low), an open programme found out (x0.85, sway_exposed), the backlash of 26 weeks (the power's ideology down 0.003 a week, the backlash ideologies up, within the cap, gone after) and what it does to the next review, nothing found out at no chance, the same days found out twice.")]
    public static void RunExposure()
    {
        Rates();
        ExposedCovert();
        ExposedOpen();
        Backlash();
        NeverAtZero();
        SameTwice();
    }

    // ---- fixtures -------------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };

    /// <summary>A world with every country's parties seeded, a multi-party country with at least three legal parties, and powers to back them.</summary>
    private static (Campaign C, Nation N, Nation[] Powers) Scene(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        var d0 = c.ElapsedDays;
        for (var day = 0; day < 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        var n = c.ActiveNations.Where(x => x.Population > 1_000_000 && x.Movement is null && x.Parties is { Initialized: true } &&
                                           PoliticsCore.GovernmentOf(x).PartySystem == PartySystemKind.Multi &&
                                           x.Parties.Parties.Count(p => p.Status == PartyStatus.Legal) >= 3)
            .OrderBy(x => x.Id).First();
        var powers = c.ActiveNations.Where(x => x != n && ForeignSway.IsCountry(c, x)).OrderBy(x => x.Id).Take(8).ToArray();
        foreach (var power in powers)
        {
            // Rich enough to pay and with all six places, so only what a scene sets up decides.
            power.Treasury = 1_000f;
            power.PoliticalPoints = 500f;
            power.Gdp = MathF.Max(power.Gdp, 9_000f);
        }
        n.SwayStakes = new List<SwayStake>(6);
        c.SwayHeld = null;
        return (c, n, powers);
    }

    private static SwayStake Put(Campaign c, Nation target, Nation actor, float stake)
    {
        target.SwayStakes ??= new List<SwayStake>(6);
        var held = ForeignSway.StakeOf(target, actor.Id);
        if (held is null)
        {
            held = new SwayStake { Actor = actor.Id, SinceDay = c.ElapsedDays };
            var at = 0;
            while (at < target.SwayStakes.Count && target.SwayStakes[at].Actor < actor.Id) at++;
            target.SwayStakes.Insert(at, held);
            c.SwayHeld = null;
        }
        held.Stake = stake;
        held.Passive = stake;
        return held;
    }

    private static SwayStake Back(Campaign c, Nation target, Nation actor, Party party, float stake, string kind = "party_support")
    {
        var held = Put(c, target, actor, stake);
        held.Programmes |= ForeignSwayCatalog.Programme(kind).Bit;
        held.ProgrammesSinceDay = c.ElapsedDays;
        held.BackedPartyId = party.Id;
        return held;
    }

    private static string Snap(Nation n) => JsonSerializer.Serialize(n.Parties, Fields);

    private static void Restore(Nation n, string json) => n.Parties = JsonSerializer.Deserialize<PartySystemState>(json, Fields);

    /// <summary>One review of the country from the same parties on the same day, with the stakes <paramref name="setup"/> puts there; the parties as JSON after.</summary>
    private static string ReviewWith(Campaign c, Nation n, string before, int day, Action setup)
    {
        Restore(n, before);
        n.SwayStakes.Clear();
        c.SwayHeld = null;
        setup?.Invoke();
        SetDay(c, day);
        PartyPolitics.ReviewOnce(c, n);
        var after = Snap(n);
        n.SwayStakes.Clear();
        c.SwayHeld = null;
        return after;
    }

    private static PartySystemState Read(string json) => JsonSerializer.Deserialize<PartySystemState>(json, Fields);

    private static Party Opposition(Nation n) =>
        n.Parties.Parties.Where(p => p.Role == PartyRole.Opposition && p.Status == PartyStatus.Legal).OrderByDescending(p => p.Support).ThenBy(p => p.Id).First();

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static int NextReviewDay(Nation n) => n.Parties.LastReviewDay + 7;

    // ---- the caps -----------------------------------------------------------------------------------

    private static void Data()
    {
        var support = ForeignSwayCatalog.Programme("party_support");
        var covert = ForeignSwayCatalog.Programme("covert_funding");
        Check(support is { BacksParty: true, Covert: false, LegalPartyOnly: true, MinStake: 15f, Growth: .5f, GdpCostShare: .00005f, PoliticalPoints: .1f, Exposure: .0005f, OppositionOpinion: "backed_our_opposition", ExposedOpinion: "sway_exposed" } &&
              covert is { BacksParty: true, Covert: true, LegalPartyOnly: false, Growth: .9f, GdpCostShare: .00005f, Exposure: 0f, ExposureWatch: .006f, CovertOperation: "opposition", ExposedOpinion: "meddled_in_our_politics" },
            "common/foreign_sway/10_programmes.json gives the design's two party programmes (II.3.3): support of a party and covert funding through the operation `opposition`");
        Check(ForeignSwayCatalog.Programme("presence") is { IdeologyPull: true } && ForeignSwayCatalog.Programmes.Count(p => p.IdeologyPull) == 1,
            "culture and media alone pull the target's ideologies (II.4)");
        var d = new Defines();
        Check(d.SwayPartiesEnabled && d.SwayIdeologyPull == .004f && d.SwayIdeologyPullReach == .5f && d.ForeignPullWeeklyCap == .015f &&
              d.SwayPartyBacking == .8f && d.BackingAppeal == .3f && d.OrganisationBacking == .3f && d.ForeignSupportCap == .15f &&
              d.ForeignSupportPartyShare == .5f && d.SwayExposedCovertKeep == .6f && d.SwayExposedOpenKeep == .85f &&
              d.SwayExposedPartyLoss == .2f && d.SwayBacklashWeeks == 26 && d.SwayBacklashPull == .003f,
            "the seam's numbers are the design's (II.4, II.3.6, II.6)");
        Check(OpinionCatalog.Find("sway_exposed") is { } exposed && exposed.Opinion < 0 &&
              OpinionCatalog.Find("backed_our_opposition") is { } grudge && grudge.Opinion < 0 &&
              OpinionCatalog.Find("meddled_in_our_politics") is not null,
            "the reasons a country holds against a power found out or backing its opposition are in common/opinion_modifiers");
    }

    private static void PullCap()
    {
        var (c, n, powers) = Scene(71);
        var d = c.Defines;
        // Six powers of one ideology, each at the top of its stake, all running culture and media.
        var creed = n.Parties.Parties.OrderByDescending(p => p.Support).First().Ideology;
        foreach (var power in powers.Take(6))
        {
            power.Ideology = creed;
            Put(c, n, power, 100f).Programmes = ForeignSwayCatalog.Programme("presence").Bit;
        }
        var (ids, pull) = PartyPolitics.ForeignPullOf(c, n);
        var at = Array.FindIndex(ids, id => string.Equals(id, creed, StringComparison.OrdinalIgnoreCase));
        var raw = new float[ids.Length];
        var ideologies = ids.Select(IdeologyCatalog.Of).ToArray();
        ForeignSway.IdeologyPull(c, n, ids, ideologies.Select(i => i.Economic).ToArray(), ideologies.Select(i => i.Authority).ToArray(), ids.Length, raw);
        Check(MathF.Abs(raw[at] - 6 * d.SwayIdeologyPull) < 1e-6f && pull[at] == d.ForeignPullWeeklyCap,
            $"six powers at 100 pull their ideology by {raw[at]:0.0000} a week; the parties take {pull[at]:0.0000}, the cap");
        Check(pull.All(v => MathF.Abs(v) <= d.ForeignPullWeeklyCap) && raw.Select((v, i) => (v, i)).All(x => x.v >= 0f &&
                  (x.v == 0f) == (PoliticsCore.IdeologicalDistance(ideologies[x.i], IdeologyCatalog.Of(creed)) >= d.SwayIdeologyPullReach)),
            "every ideology's push within 0.015; an ideology half the diagonal or more from the powers' gets nothing");
        // The same powers found out at once: the push on their ideology is held to the cap the other way.
        foreach (var s in n.SwayStakes) { s.Programmes = 0; s.BacklashUntilDay = c.ElapsedDays + 7; }
        var (_, lash) = PartyPolitics.ForeignPullOf(c, n);
        Check(lash[at] == -d.ForeignPullWeeklyCap && lash.All(v => MathF.Abs(v) <= d.ForeignPullWeeklyCap),
            $"six backlashes push their ideology down by {6 * d.SwayBacklashPull:0.000} a week; the parties take {lash[at]:0.0000}");
        // And through a review: the kept popularity moves by no more than the cap from abroad.
        foreach (var s in n.SwayStakes) { s.Programmes = ForeignSwayCatalog.Programme("presence").Bit; s.BacklashUntilDay = -1; }
        var stakes = n.SwayStakes.ToList();
        var before = Snap(n);
        var day = NextReviewDay(n);
        var none = Read(ReviewWith(c, n, before, day, null));
        var pulled = Read(ReviewWith(c, n, before, day, () => n.SwayStakes.AddRange(stakes)));
        // No ideology gains more than the cap; the others give way in proportion when the shares are made to sum to 1 again.
        var gain = pulled.Popularity.Select((v, i) => v - none.Popularity[i]).Max();
        var near = pull.Select((v, i) => (v, i)).Where(x => x.v > 0f).Sum(x => pulled.Popularity[x.i] - none.Popularity[x.i]);
        var sum = pulled.Popularity.Sum();
        Check(gain <= d.ForeignPullWeeklyCap * 1.001f && near > 0f && MathF.Abs(sum - 1f) < 1e-4f,
            $"a week's review raises no ideology's popularity from abroad by more than the cap ({gain:0.00000} of {d.ForeignPullWeeklyCap}); the ideologies pulled gain {near:0.00000} together; the shares sum to {sum:0.00000}");
    }

    private static void SupportCap()
    {
        var d = new Defines();
        // The factor and the share, for every support and backing on a grid.
        var worst = 0f;
        var held = true;
        for (var s = 0; s <= 100; s++)
            for (var b = 0; b <= 20; b++)
            {
                var support = s / 100f;
                var backing = b / 20f;
                var m = ForeignSway.BackingFactor(d, backing, support);
                var share = ForeignSway.ForeignShare(d, support, m);
                var made = support > 0f ? support * (m - 1f) / m : 0f;
                var cap = MathF.Min(d.ForeignSupportCap, d.ForeignSupportPartyShare * support);
                held &= share <= cap + 1e-6f && made <= cap + 1e-5f && m >= 1f && m <= 1f + d.BackingAppeal * backing + 1e-6f;
                worst = MathF.Max(worst, share - cap);
            }
        Check(held, $"for every support 0-100% and backing 0-1 the factor makes at most min(0.15, 0.5 · S) of the party (worst {worst:0.0000000} over)");
        Check(MathF.Abs(ForeignSway.BackingFactor(d, 1f, .7f) - 1f / (1f - .15f / .7f)) < 1e-5f && ForeignSway.BackingFactor(d, .5f, .2f) == 1f + .3f * .5f,
            "a party of 70% backed fully is held at 15 points (m = 1.2727); one of 20% backed by half gets the whole 1 + 0.3 · 0.5");

        var (c, n, powers) = Scene(72);
        var party = Opposition(n);
        // Six powers back one party with all they have: b is held at 1.
        foreach (var power in powers.Take(6)) Back(c, n, power, party, 100f);
        Check(ForeignSway.PartyBacking(c, n, party, out var lead) == 1f && lead == powers[0].Id,
            "six powers at 100 back a party with b = 1, not 4.8; the first of the equals is named its main backer");
        // A party of 80%: the review keeps its share from abroad within 15 points.
        foreach (var other in n.Parties.Parties) other.Support = other == party ? .8f : .2f / (n.Parties.Parties.Count - 1);
        var stakes = n.SwayStakes.ToList();
        var before = Snap(n);
        var day = NextReviewDay(n);
        var after = Read(ReviewWith(c, n, before, day, () => n.SwayStakes.AddRange(stakes)));
        var backed = after.Parties.First(p => p.Id == party.Id);
        Check(backed.ForeignSupport > 0f && backed.ForeignSupport <= MathF.Min(d.ForeignSupportCap, d.ForeignSupportPartyShare * backed.Support) + 1e-6f &&
              after.Parties.Where(p => p.Id != party.Id).All(p => p.ForeignSupport == 0f),
            $"a party of {backed.Support:P0} backed by six powers has {backed.ForeignSupport:P1} from abroad, within the cap; the others none");
    }

    private static void Commands()
    {
        var (c, n, powers) = Scene(73);
        var actor = powers[0];
        var party = Opposition(n);
        var banned = n.Parties.Parties.First(p => p != party && p.Role != PartyRole.Ruling);
        SwayRefusal Try(string kind, string partyId, Nation who = null) =>
            ForeignSway.Check(c, (who ?? actor).Id, n.Id, SwayAction.Start, kind, partyId: partyId);
        Check(Try("party_support", party.Id) == SwayRefusal.Stake, "support of a party needs the power's presence there first (stake 15)");
        Put(c, n, actor, 20f);
        Check(Try("party_support", "") == SwayRefusal.NoParty && Try("party_support", n.Tag + ".p999") == SwayRefusal.NoParty,
            "it needs a party of that country");
        banned.Status = PartyStatus.Banned;
        Check(Try("party_support", banned.Id) == SwayRefusal.PartyNotLegal, "an open backing needs a legal party");
        Check(Try("covert_funding", banned.Id) == SwayRefusal.Network, "covert funding needs the network the operation `opposition` needs");
        actor.IntelNetworks[n.Id] = .3f;
        Check(Try("covert_funding", banned.Id) == SwayRefusal.Network, "a network under the operation's 40% is not enough");
        actor.IntelNetworks[n.Id] = .6f;
        actor.CovertQuietUntil[n.Id] = c.ElapsedDays + 30;
        Check(Try("covert_funding", banned.Id) == SwayRefusal.NetworkQuiet, "nor one lying low");
        actor.CovertQuietUntil.Remove(n.Id);
        Check(Try("covert_funding", banned.Id) == SwayRefusal.None, "with a network of 60% it may fund a banned party in secret");

        var start = new SwayCommand { IssuerId = actor.Id, TargetId = n.Id, Action = SwayAction.Start, Programme = "party_support", Party = party.Id };
        start.Apply(c);
        var relation = CampaignDiplomacy.Peek(c, n.Id, actor.Id);
        Check(start.Done && ForeignSway.StakeOf(n, actor.Id).BackedPartyId == party.Id &&
              relation?.Reasons.Any(r => r.Id == "backed_our_opposition") == true,
            "started, the stake names the party, and the government holds the backing of its opposition against the power");
        Check(Try("covert_funding", banned.Id) == SwayRefusal.OtherParty, "a power backs one party in a country: covert funding of another is refused");
        Check(Try("covert_funding", party.Id) == SwayRefusal.None, "covert funding of the same party may run beside the open support");
        Check(Try("party_support", party.Id, powers[1]) == SwayRefusal.Stake, "another power without presence there is refused alike");
        var text = ForeignSway.Refusal(c, actor.Id, n.Id, SwayAction.Start, "covert_funding", banned.Id);
        Check(text.Length > 0, $"the refusal is said: \"{text}\"");

        var stop = new SwayCommand { IssuerId = actor.Id, TargetId = n.Id, Action = SwayAction.Stop, Programme = "party_support" };
        stop.Apply(c);
        Check(stop.Done && ForeignSway.StakeOf(n, actor.Id).BackedPartyId == "" && ForeignSway.PartyBacking(c, n, party, out _) == 0f,
            "stopped, the stake backs no party and the party has no backing");

        c.Defines.SwayPartiesEnabled = false;
        Check(Try("party_support", party.Id) == SwayRefusal.Off && ForeignSway.Check(c, actor.Id, n.Id, SwayAction.Start, "presence") == SwayRefusal.None,
            "with the seam's switch off the party programmes are refused as off; the others are as in step 10");
    }

    private static void World()
    {
        var c = Mapped(53);
        var d = c.Defines;
        for (var day = 0; day < 150; day++) c.TickDay();
        var counters = c.SwayCounters;
        var parties = c.Nations.Where(x => ForeignSway.IsCountry(c, x) && x.Parties?.Parties is not null).SelectMany(x => x.Parties.Parties).ToList();
        var backed = parties.Where(p => p.ForeignSupport > 0f).ToList();
        var over = parties.Where(p => p.ForeignSupport > ForeignSway.ForeignCap(d, p.Support) + 1e-6f).ToList();
        var pullOver = 0;
        var pulled = 0;
        foreach (var x in c.Nations.Where(x => ForeignSway.IsCountry(c, x) && x.Parties is { Initialized: true }))
        {
            var (_, pull) = PartyPolitics.ForeignPullOf(c, x);
            if (pull.Any(v => v != 0f)) pulled++;
            if (pull.Any(v => MathF.Abs(v) > d.ForeignPullWeeklyCap)) pullOver++;
        }
        var support = ForeignSwayCatalog.Programme("party_support");
        var covert = ForeignSwayCatalog.Programme("covert_funding");
        var shares = backed.Select(p => p.ForeignSupport).OrderBy(v => v).ToList();
        string Q(float q) => shares.Count == 0 ? "-" : shares[(int)Math.Min(shares.Count - 1, q * shares.Count)].ToString("P2");
        Console.WriteLine($"INFO sway seam: 150 days of a mapped world - the computer started support of a party {counters.StartedByComputer[support.Index]}, " +
                          $"covert funding {counters.StartedByComputer[covert.Index]}; {backed.Count} parties backed " +
                          $"({backed.Count(p => p.Role == PartyRole.Ruling)} ruling, {backed.Count(p => p.Role == PartyRole.Opposition)} in opposition, " +
                          $"{backed.Count(p => p.Status != PartyStatus.Legal)} not legal); from abroad p10 {Q(.1f)} p50 {Q(.5f)} p90 {Q(.9f)} max {Q(1f)}; " +
                          $"{pulled} countries pulled; found out {counters.Exposed}, parties gone {counters.PartyGone}, banned {counters.PartyBanned}");
        Check(counters.StartedByComputer[support.Index] > 0 && backed.Count > 0,
            "on a mapped world the computer backs parties by the player's command and the parties take the backing in");
        Check(over.Count == 0 && pullOver == 0,
            $"after 150 days every party's share from abroad is within min(0.15, 0.5 · S) ({over.Count} over) and every push within 0.015 ({pullOver} over)");
    }

    // ---- metamorphic relations of support ---------------------------------------------------------------

    private static void Identity()
    {
        var (c, n, powers) = Scene(74);
        var party = Opposition(n);
        var before = Snap(n);
        var day = NextReviewDay(n);
        var none = ReviewWith(c, n, before, day, null);
        var zero = ReviewWith(c, n, before, day, () => Back(c, n, powers[0], party, 0f));
        var bystander = ReviewWith(c, n, before, day, () => Put(c, n, powers[0], 60f).Programmes = ForeignSwayCatalog.Programme("advisers").Bit);
        Check(zero == none, "a party backed with a stake of 0 reviews to the bit as a party nobody backs");
        Check(bystander == none, "a stake of 60 running advisers (no party, no pull) leaves the parties' review to the bit");
    }

    private static void Monotone()
    {
        var (c, n, powers) = Scene(75);
        var party = Opposition(n);
        var at = n.Parties.Parties.IndexOf(party);
        var before = Snap(n);
        var day = NextReviewDay(n);
        var levels = new[] { 0f, 15f, 30f, 50f, 70f, 100f };
        var targets = new List<float[]>();
        var reviewed = new List<PartySystemState>();
        foreach (var level in levels)
        {
            Restore(n, before);
            n.SwayStakes.Clear();
            Back(c, n, powers[0], n.Parties.Parties[at], level);
            targets.Add(PartyPolitics.TargetsOf(c, n));
            reviewed.Add(Read(ReviewWith(c, n, before, day, () => Back(c, n, powers[0], n.Parties.Parties[at], level))));
        }
        var up = true;
        var othersDown = true;
        for (var k = 1; k < levels.Length; k++)
        {
            up &= targets[k][at] > targets[k - 1][at] && reviewed[k].Parties[at].Support > reviewed[k - 1].Parties[at].Support &&
                  reviewed[k].Parties[at].ForeignSupport > reviewed[k - 1].Parties[at].ForeignSupport;
            for (var p = 0; p < targets[k].Length; p++)
                if (p != at) othersDown &= targets[k][p] <= targets[k - 1][p];
        }
        Check(up, $"the backed party's target {targets[0][at]:P2} -> {targets[^1][at]:P2}, its support and its share from abroad rise with every step of the stake 0-15-30-50-70-100");
        Check(othersDown, "and every other party's target does not rise");
        var organisation = reviewed[^1].Parties[at].Organisation > reviewed[0].Parties[at].Organisation;
        Check(organisation, "a backed party's organisation grows faster (√S + 0.3 · b)");
        var foreign = reviewed[^1].Parties[at];
        Check(foreign.CauseKind1 == PartyCause.Foreign || foreign.CauseKind2 == PartyCause.Foreign,
            $"its reasons name support from abroad ({foreign.CauseKind1}, {foreign.CauseKind2})");
    }

    private static void WhoAndHow()
    {
        var (c, n, powers) = Scene(76);
        var party = Opposition(n);
        var before = Snap(n);
        var day = NextReviewDay(n);
        powers[1].Ideology = powers[0].Ideology == "fascism" ? "communism" : "fascism";
        var first = ReviewWith(c, n, before, day, () => Back(c, n, powers[0], party, 45f));
        var second = ReviewWith(c, n, before, day, () => Back(c, n, powers[1], party, 45f));
        var covert = ReviewWith(c, n, before, day, () => Back(c, n, powers[0], party, 45f, "covert_funding"));
        var both = ReviewWith(c, n, before, day, () =>
        {
            var s = Back(c, n, powers[0], party, 45f);
            s.Programmes |= ForeignSwayCatalog.Programme("covert_funding").Bit;
        });
        Check(first == second, "two powers of other ideologies backing one party with the same stake give the same review to the bit");
        Check(first == covert && first == both, "open support, covert funding and both together give the same review: how it is paid is not what it does");
        var unpaid = ReviewWith(c, n, before, day, () => Back(c, n, powers[0], party, 45f).UnpaidWeeks = 1);
        var none = ReviewWith(c, n, before, day, null);
        Check(unpaid == none, "a backing not paid this week backs nothing");
    }

    private static void Additive()
    {
        var (c, n, powers) = Scene(77);
        var party = Opposition(n);
        var at = n.Parties.Parties.IndexOf(party);
        var before = Snap(n);
        Restore(n, before);
        Back(c, n, powers[0], n.Parties.Parties[at], 30f);
        Back(c, n, powers[1], n.Parties.Parties[at], 20f);
        var two = PartyPolitics.TargetsOf(c, n);
        var b2 = ForeignSway.PartyBacking(c, n, n.Parties.Parties[at], out var lead);
        n.SwayStakes.Clear();
        Back(c, n, powers[2], n.Parties.Parties[at], 50f);
        var one = PartyPolitics.TargetsOf(c, n);
        var b1 = ForeignSway.PartyBacking(c, n, n.Parties.Parties[at], out _);
        n.SwayStakes.Clear();
        Check(MathF.Abs(b2 - b1) < 1e-6f && lead == powers[0].Id && two.Select((v, i) => MathF.Abs(v - one[i])).Max() < 1e-6f,
            $"backers of 30 and 20 back the party as one of 50 (b {b2:0.0000} and {b1:0.0000}); the larger is named");
    }

    private static void SeamOff()
    {
        var (c, n, powers) = Scene(78);
        var party = Opposition(n);
        var before = Snap(n);
        var day = NextReviewDay(n);
        var none = ReviewWith(c, n, before, day, null);
        c.Defines.SwayPartiesEnabled = false;
        var off = ReviewWith(c, n, before, day, () =>
        {
            Back(c, n, powers[0], party, 80f).Programmes |= ForeignSwayCatalog.Programme("presence").Bit;
            Put(c, n, powers[1], 50f).BacklashUntilDay = day + 70;
        });
        Check(off == none, "with SwayPartiesEnabled false a backing, culture and media and a backlash leave the review as nobody's");
        c.Defines.SwayPartiesEnabled = true;
    }

    private static void Pull()
    {
        var (c, n, powers) = Scene(79);
        var before = Snap(n);
        var day = NextReviewDay(n);
        var small = n.Parties.Popularity.Select((v, i) => (v, i)).Where(x => x.v > .01f).OrderBy(x => x.v).First().i;
        var ids = c.PartyIdeologyOrder;
        powers[0].Ideology = ids[small];
        var none = Read(ReviewWith(c, n, before, day, null));
        var low = Read(ReviewWith(c, n, before, day, () => Put(c, n, powers[0], 30f).Programmes = ForeignSwayCatalog.Programme("presence").Bit));
        var high = Read(ReviewWith(c, n, before, day, () => Put(c, n, powers[0], 90f).Programmes = ForeignSwayCatalog.Programme("presence").Bit));
        Check(low.Popularity[small] > none.Popularity[small] && high.Popularity[small] > low.Popularity[small],
            $"culture and media pull the power's ideology up, more with more stake: {none.Popularity[small]:P2} -> {low.Popularity[small]:P2} (30) -> {high.Popularity[small]:P2} (90)");
        var (_, pull) = PartyPolitics.ForeignPullOf(c, n);
        Check(pull.All(v => v == 0f), "without a stake there is no pull");
    }

    private static void Fates()
    {
        // Merged: whoever backed the smaller party backs the one that took it in.
        var (c, n, powers) = Scene(80);
        var parties = n.Parties.Parties;
        while (parties.Count > 4) parties.Remove(parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Support).ThenBy(p => p.Id).First());
        var a = parties.First(p => p.Role != PartyRole.Ruling && p.Status == PartyStatus.Legal);
        foreach (var other in parties) other.Support = .15f;
        a.Support = .03f;
        var b = new Party { Id = n.Tag + ".p99", Ideology = a.Ideology, Platform = a.Platform, NameKey = "party_name.unity_party", Support = .02f, Organisation = .2f };
        parties.Add(b);
        var stake = Back(c, n, powers[0], b, 30f);
        PartyPolitics.LiveMonth(c, n);
        Check(!parties.Contains(b) && stake.BackedPartyId == a.Id && ForeignSway.PartyBacking(c, n, a, out _) > 0f,
            "a backed party that merges passes its backer to the party that took it in");

        // Gone: the programmes through it end with a line for the backer.
        var (c2, n2, powers2) = Scene(81);
        var gone = Opposition(n2);
        var stake2 = Back(c2, n2, powers2[0], gone, 30f);
        stake2.Programmes |= ForeignSwayCatalog.Programme("presence").Bit;
        n2.Parties.Parties.Remove(gone);
        SetDay(c2, c2.ElapsedDays + 7);
        ForeignSway.Review(c2, n2, passive: false);
        Check((stake2.Programmes & ForeignSway.PartyMask()) == 0 && stake2.BackedPartyId == "" &&
              (stake2.Programmes & ForeignSwayCatalog.Programme("presence").Bit) != 0 &&
              c2.Chronicle.Entries.Any(e => e.Kind == "sway_party_gone" && e.ActorId == powers2[0].Id && !e.Public),
            "a backed party gone ends the programmes through it (a private line for the backer); culture and media go on");

        // Banned: the open support ends, covert funding goes on.
        var (c3, n3, powers3) = Scene(82);
        var party3 = Opposition(n3);
        var stake3 = Back(c3, n3, powers3[0], party3, 40f);
        stake3.Programmes |= ForeignSwayCatalog.Programme("covert_funding").Bit;
        party3.Status = PartyStatus.Banned;
        SetDay(c3, c3.ElapsedDays + 7);
        ForeignSway.Review(c3, n3, passive: false);
        Check((stake3.Programmes & ForeignSwayCatalog.Programme("party_support").Bit) == 0 &&
              (stake3.Programmes & ForeignSwayCatalog.Programme("covert_funding").Bit) != 0 && stake3.BackedPartyId == party3.Id &&
              c3.Chronicle.Entries.Any(e => e.Kind == "sway_party_banned"),
            "a backed party banned loses the open support; the covert funding goes on");
    }

    // ---- exposure -----------------------------------------------------------------------------------------

    private static void Rates()
    {
        var (c, n, powers) = Scene(83);
        var actor = powers[0];
        var covert = ForeignSwayCatalog.Programme("covert_funding");
        var ci = -1f;
        actor.IntelNetworks[n.Id] = .5f;
        var rate = ForeignSway.ExposureRate(c, covert, actor, n, ref ci);
        Check(ci > 0f && MathF.Abs(rate - .006f * ci * .5f) < 1e-7f,
            $"covert funding is found out a week with 0.006 · counter-intelligence {ci:0.00} · (1 − network 0.5) = {rate:0.00000}");
        actor.IntelNetworks[n.Id] = .9f;
        var stronger = ForeignSway.ExposureRate(c, covert, actor, n, ref ci);
        Check(stronger < rate, "a stronger network is found out less");
        Check(ForeignSway.ExposureRate(c, ForeignSwayCatalog.Programme("presence"), actor, n, ref ci) == .001f &&
              ForeignSway.ExposureRate(c, ForeignSwayCatalog.Programme("party_support"), actor, n, ref ci) == .0005f &&
              ForeignSway.ExposureRate(c, ForeignSwayCatalog.Programme("investment"), actor, n, ref ci) == 0f,
            "culture and media 0.001 a week, support of a party 0.0005, investment never (II.3.3)");
    }

    /// <summary>Runs <paramref name="body"/> with one kind's weekly chance of being found out set to 1.</summary>
    private static void Certain(string kind, Action body)
    {
        var p = ForeignSwayCatalog.Programme(kind);
        var (exposure, watch) = (p.Exposure, p.ExposureWatch);
        p.Exposure = 1f;
        try { body(); }
        finally { p.Exposure = exposure; p.ExposureWatch = watch; }
    }

    private static void ExposedCovert()
    {
        var (c, n, powers) = Scene(84);
        var actor = powers[0];
        var party = Opposition(n);
        actor.IntelNetworks[n.Id] = .6f;
        var stake = Back(c, n, actor, party, 40f, "covert_funding");
        stake.Passive = 40f * .6f;
        var support = party.Support;
        var momentum = party.Momentum;
        var day = c.ElapsedDays + 7;
        Certain("covert_funding", () =>
        {
            SetDay(c, day);
            ForeignSway.Review(c, n, passive: false);
        });
        var relation = CampaignDiplomacy.Peek(c, n.Id, actor.Id);
        Check(stake.Programmes == 0 && stake.BackedPartyId == "" && MathF.Abs(stake.Stake - 40f * .6f) < 1e-4f,
            $"covert funding found out ends, and the stake keeps 60% ({stake.Stake:0.00} of 40)");
        Check(relation?.Reasons.Any(r => r.Id == "meddled_in_our_politics") == true,
            "the country remembers meddled_in_our_politics against the power");
        Check(c.Chronicle.Entries.Any(e => e.Kind == "sway_exposed" && e.ActorId == actor.Id && e.TargetId == n.Id && e.Public),
            "a public line of the chronicle, for witnesses and courses to answer");
        Check(MathF.Abs(party.Momentum - (momentum - .2f * support)) < 1e-6f, "the party loses a fifth of its support through its wave");
        Check(stake.BacklashUntilDay == day + 7 * 26, "for 26 weeks the country turns from the power");
        Check(MathF.Abs(actor.IntelNetworks.GetValueOrDefault(n.Id) - .3f) < 1e-6f && actor.CovertQuietUntil.GetValueOrDefault(n.Id) == day + c.Defines.CovertQuietAfterExposureDays,
            "the network it rode is halved and lies low, as after an exposed covert operation");
        Check(c.SwayCounters.Exposed == 1 && c.SwayCounters.ExposedByKind[ForeignSwayCatalog.Programme("covert_funding").Index] == 1,
            "the run counts it");
    }

    private static void ExposedOpen()
    {
        var (c, n, powers) = Scene(85);
        var actor = powers[0];
        var stake = Put(c, n, actor, 50f);
        stake.Programmes = ForeignSwayCatalog.Programme("presence").Bit;
        stake.Passive = 50f * .85f;
        var day = c.ElapsedDays + 7;
        Certain("presence", () =>
        {
            SetDay(c, day);
            ForeignSway.Review(c, n, passive: false);
        });
        Check(stake.Programmes == 0 && MathF.Abs(stake.Stake - 50f * .85f) < 1e-4f &&
              CampaignDiplomacy.Peek(c, n.Id, actor.Id)?.Reasons.Any(r => r.Id == "sway_exposed") == true && stake.BacklashUntilDay == day + 182,
            $"an open programme found out ends, the stake keeps 85% ({stake.Stake:0.00} of 50), sway_exposed is remembered, half a year of backlash");
    }

    private static void Backlash()
    {
        var (c, n, powers) = Scene(86);
        var d = c.Defines;
        var actor = powers[0];
        var ids = c.PartyIdeologyOrder;
        var targets = ids.Where(id => IdeologyCatalog.Of(id) is { BacklashTarget: true }).ToList();
        actor.Ideology = ids.First(id => IdeologyCatalog.Of(id) is { BacklashTarget: false });
        var day = NextReviewDay(n);
        var stake = Put(c, n, actor, 30f);
        stake.BacklashUntilDay = day + 7 * 26;
        SetDay(c, day);
        var (order, pull) = PartyPolitics.ForeignPullOf(c, n);
        var own = Array.FindIndex(order, id => id == actor.Ideology);
        Check(targets.Count > 0 && pull[own] == -d.SwayBacklashPull &&
              order.Select((id, i) => (id, i)).All(x => x.i == own ? true : targets.Contains(x.id) ? pull[x.i] == d.SwayBacklashPull : pull[x.i] == 0f),
            $"found out, the power's ideology is pushed down 0.003 a week and {string.Join(", ", targets)} up as much");
        var before = Snap(n);
        var none = Read(ReviewWith(c, n, before, day, null));
        var lashed = Read(ReviewWith(c, n, before, day, () => n.SwayStakes.Add(stake)));
        Check(lashed.Popularity[own] < none.Popularity[own] && targets.All(t => lashed.Popularity[Array.IndexOf(order, t)] > none.Popularity[Array.IndexOf(order, t)]),
            $"the next review: {actor.Ideology} {none.Popularity[own]:P2} -> {lashed.Popularity[own]:P2}, the backlash ideologies up");
        n.SwayStakes.Add(stake);
        SetDay(c, day + 7 * 26);
        var (_, after) = PartyPolitics.ForeignPullOf(c, n);
        Check(after.All(v => v == 0f), "26 weeks on the backlash is over");
    }

    private static void NeverAtZero()
    {
        var (c, n, powers) = Scene(87);
        var actor = powers[0];
        actor.IntelNetworks[n.Id] = .6f;
        var party = Opposition(n);
        var stake = Back(c, n, actor, party, 40f, "covert_funding");
        stake.Programmes |= ForeignSwayCatalog.Programme("presence").Bit | ForeignSwayCatalog.Programme("party_support").Bit;
        var kinds = new[] { "covert_funding", "presence", "party_support" }.Select(ForeignSwayCatalog.Programme).ToList();
        var saved = kinds.Select(p => (p.Exposure, p.ExposureWatch)).ToList();
        foreach (var p in kinds) { p.Exposure = 0f; p.ExposureWatch = 0f; }
        try
        {
            for (var week = 1; week <= 300; week++)
            {
                SetDay(c, c.ElapsedDays + 7);
                actor.Treasury = 1_000f;
                actor.PoliticalPoints = 500f;
                ForeignSway.Review(c, n, passive: false);
            }
        }
        finally
        {
            for (var i = 0; i < kinds.Count; i++) (kinds[i].Exposure, kinds[i].ExposureWatch) = saved[i];
        }
        Check(c.SwayCounters.Exposed == 0 && (stake.Programmes & ForeignSwayCatalog.Programme("covert_funding").Bit) != 0,
            "with no chance of exposure nothing is found out in 300 weeks");
    }

    private static void SameTwice()
    {
        List<int> Days()
        {
            var (c, n, powers) = Scene(88);
            var found = new List<int>();
            foreach (var power in powers.Take(6))
            {
                Put(c, n, power, 40f).Programmes = ForeignSwayCatalog.Programme("presence").Bit;
            }
            var p = ForeignSwayCatalog.Programme("presence");
            var exposure = p.Exposure;
            p.Exposure = .05f;
            try
            {
                for (var week = 1; week <= 60; week++)
                {
                    SetDay(c, c.ElapsedDays + 7);
                    foreach (var s in n.SwayStakes) if (s.Programmes == 0) s.Programmes = p.Bit;
                    foreach (var power in powers) { power.Treasury = 1_000f; power.PoliticalPoints = 500f; }
                    var was = c.SwayCounters.Exposed;
                    ForeignSway.Review(c, n, passive: false);
                    if (c.SwayCounters.Exposed != was) found.Add(c.ElapsedDays);
                }
            }
            finally { p.Exposure = exposure; }
            return found;
        }
        var first = Days();
        var second = Days();
        Check(first.Count >= 3 && first.SequenceEqual(second),
            $"six programmes at 5% a week for 60 weeks are found out on {first.Count} days, the same days twice (a die of the pair and the day)");
    }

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
        c.IsPaused = false;
        return c;
    }
}
