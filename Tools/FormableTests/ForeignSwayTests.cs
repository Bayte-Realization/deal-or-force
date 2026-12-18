using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 9 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.2, II.3.1-II.3.4, II.3.7, II.8-II.10):
/// foreign sway's state and passive base. Each country keeps up to six stakes of foreign powers;
/// their passive level comes from what ties the two, the stakes move towards it each week on the
/// country's own day, cross the thresholds with hysteresis and give the pair one term of opinion,
/// which the batch settle and Explain add alike. The same rules for every country, nothing drawn.
/// </summary>
public static class ForeignSwayTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("foreign sway: " + label);
        Console.WriteLine("PASS foreign sway: " + label);
    }

    [TestSuite("--sway-state-only", Order = 3301, IncludeInDefaultRun = true,
        Description = "Foreign sway step 9: the data (common/foreign_sway, 81_foreign_sway.json), the thresholds with hysteresis and the sphere's lead, the opinion term of a direction and of a pair, each passive source (creating and adding ones, the cap), the weekly approach (pull, decay, no growth at war or under -50, the era norm), aid remembered as AidRecent, six powers and the seventh, a gone power or country, and the switch.")]
    public static void RunState()
    {
        Data();
        Thresholds();
        Sources();
        Weekly();
        Aid();
        Crowding();
        Gone();
        Switch();
    }

    [TestSuite("--sway-explain-only", Order = 3302, IncludeInDefaultRun = true,
        Description = "Foreign sway step 9: Explain gives the batch settle's opinion on 50 pairs, the sway term among them (its line in the drivers, its exact share of the sum), and the pass writes each pair's term from both directions.")]
    public static void RunExplain()
    {
        ExplainEqualsBatch();
    }

    [TestSuite("--sway-pass-only", Order = 3303, IncludeInDefaultRun = true,
        Description = "Foreign sway step 9: SimulationPass.ForeignSway (14th, after the covert operations, measured as `foreign sway`), the player's country on its own day, a save from before loaded as written and filled on its first day (nothing drawn), saves and snapshots bit for bit, the fingerprint only once there are stakes, the speed of the ForeignSway line and no steady garbage, and the read-only Influence block of the dossier with its English and Russian text.")]
    public static void RunPass()
    {
        Pass();
        Migration();
        Speed();
        Interface();
    }

    // ---- data ------------------------------------------------------------------------------------

    private static void Data()
    {
        Check(ForeignSwayCatalog.TradeAgreement == 6f && ForeignSwayCatalog.Mission == 5f && ForeignSwayCatalog.OrganisationEach == 2f &&
              ForeignSwayCatalog.OrganisationCap == 6f && ForeignSwayCatalog.Overlord == 15f && ForeignSwayCatalog.AidFull == 8f &&
              ForeignSwayCatalog.ProxySponsor == 6f && ForeignSwayCatalog.IdentityMax == 5f && ForeignSwayCatalog.EsteemMax == 5f,
            "common/foreign_sway gives the design's passive table (II.3.2): trade 6, mission 5, organisations 2 each up to 6, overlord 15, aid 8, proxy 6, identity 5, esteem 5");
        var errors = new List<string>();
        try
        {
            ForeignSwayCatalog.Merge("""{ "passive": { "trade_agreement": 7, "missoin": 3, "overlord": -1 }, "slots": 1 }""", errors);
            Check(ForeignSwayCatalog.TradeAgreement == 7f && ForeignSwayCatalog.Overlord == 15f && errors.Count == 3,
                $"a mod writes one number; a misspelt source, a negative number and an unknown table are reported ({string.Join(" | ", errors)})");
        }
        finally { ForeignSwayCatalog.ResetCatalog(); }
        Check(ForeignSwayCatalog.TradeAgreement == 6f, "the catalogue comes back to the base data");

        var d = Campaign.CreateBootstrap(31).Defines;
        Check(d.ForeignSwayEnabled && d.SwayReviewDays == 7 && d.SwayPassiveReviewWeeks == 4 && d.SwayDecay == .02f &&
              d.SwayPassivePull == .1f && d.SwayPassiveCap == 25f && d.SwayPresenceAt == 15f && d.SwayWeightAt == 35f &&
              d.SwaySphereAt == 60f && d.SwaySphereLead == 20f && d.SwayHysteresis == 5f && d.SwayMaxStakes == 6 &&
              d.SwayEvictionFloor == 5f && d.AidFullShare == .005f && d.SwayNoGrowthOpinion == -50f &&
              d.SwayOpinionFrom == 15f && d.SwayOpinionSpan == 45f && d.SwayOpinionMax == 10f && d.SponsorshipMult == 1f,
            "common/defines/81_foreign_sway.json holds the design's scalars (II.6)");
        Check(MathF.Abs(MathF.Pow(d.SwayAidWeeklyKeep, 30.4375f / 7f) - 11f / 12f) < 1e-3f,
            $"the remembered aid keeps 11/12 a month ({MathF.Pow(d.SwayAidWeeklyKeep, 30.4375f / 7f):0.0000} from {d.SwayAidWeeklyKeep} a week)");
    }

    // ---- thresholds and the term ----------------------------------------------------------------------

    private static void Thresholds()
    {
        var d = new Defines();
        byte T(float s, byte held, bool largest = false, float lead = 0f) => ForeignSway.TierFor(d, s, largest, lead, held);
        Check(T(14.9f, 0) == 0 && T(15f, 0) == 1 && T(10.5f, 1) == 1 && T(9.9f, 1) == 0,
            "presence is reached at 15 and kept down to 10");
        Check(T(35f, 1) == 2 && T(30.5f, 2) == 2 && T(29.9f, 2) == 1 && T(29.9f, 0) == 1,
            "weight is reached at 35 and kept down to 30, then presence remains");
        Check(T(60f, 2, true, 20f) == 3 && T(60f, 2, true, 19.9f) == 2 && T(80f, 2, false, 25f) == 2,
            "the sphere needs 60, the largest stake and a lead of 20");
        Check(T(55.5f, 3, true, 16f) == 3 && T(54.9f, 3, true, 30f) == 2 && T(58f, 3, true, 14.9f) == 2,
            "a sphere held is kept down to 55 and a lead of 15");
        Check(ForeignSway.DirectionTerm(d, 0f) == 0f && ForeignSway.DirectionTerm(d, 15f) == 0f &&
              MathF.Abs(ForeignSway.DirectionTerm(d, 37.5f) - 5f) < 1e-5f && ForeignSway.DirectionTerm(d, 60f) == 10f &&
              ForeignSway.DirectionTerm(d, 100f) == 10f,
            "a direction gives clamp((S - 15) * 10 / 45, 0, 10): 0 at 15, 5 at 37.5, 10 from 60");
    }

    // ---- a fixture --------------------------------------------------------------------------------------

    private static (Campaign C, Nation[] N) Fixture(int count, int seed = 7)
    {
        var c = new Campaign(seed, new Defines()) { ScenarioId = "sway_fixture" };
        var nations = new Nation[count];
        for (var i = 0; i < count; i++)
            nations[i] = c.AddNation(new Nation
            {
                Tag = "SW" + (char)('A' + i), Name = "Sway " + i, MapIndex = 700 + i, Population = 1_000_000 + 100_000 * i,
                Gdp = 100f + 10f * i, Treasury = 500f, Stability = .6f, Ideology = "liberalism", Government = "parliamentary_republic"
            });
        c.FeatureOverrides["public_reputation"] = true;
        c.FeatureOverrides["organizations"] = true;
        SetDay(c, 28);
        return (c, nations);
    }

    private static void Trade(Campaign c, Nation a, Nation b) =>
        AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, a.Id, b.Id), AgreementKind.TradeAgreement);

    /// <summary>A mission of <paramref name="issuer"/> in <paramref name="host"/>, as DiplomaticOutreach.Set leaves it.</summary>
    private static void Mission(Campaign c, Nation issuer, Nation host)
    {
        var r = CampaignDiplomacy.Get(c, issuer.Id, host.Id);
        var mission = new DiplomaticMission { StartedDay = c.ElapsedDays, LastPaidDay = c.ElapsedDays, EndsDay = c.ElapsedDays + 180 };
        if (issuer.Id == r.A) r.MissionByA = mission; else r.MissionByB = mission;
        ForeignSway.NoteTie(c, issuer.Id, host.Id);
    }

    private static float[] Parts(Campaign c, Nation target, Nation actor, out float total)
    {
        var parts = new float[ForeignSway.SourceCount];
        total = ForeignSway.PassiveParts(c, target, actor, parts);
        return parts;
    }

    // ---- the passive sources --------------------------------------------------------------------------

    private static void Sources()
    {
        var (c, n) = Fixture(10);
        var t = n[0];
        Trade(c, t, n[1]);                                     // trade 6
        Mission(c, n[2], t);                                   // mission 5
        Mission(c, t, n[2]);                                   // t's own mission there is t's, not n[2]'s
        t.SubjectType = "satellite"; t.OverlordId = n[3].Id;  // overlord 15
        Trade(c, t, n[3]); Mission(c, n[3], t);                // + 6 + 5: 26, capped at 25
        c.Sponsorships.Add(new Sponsorship { Id = c.NextSponsorshipId++, SponsorId = n[4].Id, ClientId = t.Id, WarId = -1 });
        var org = new InternationalOrganization { Id = c.NextOrganizationId++, Name = "Fixture union", Members = new() { t.Id, n[5].Id, n[6].Id } };
        var org2 = new InternationalOrganization { Id = c.NextOrganizationId++, Name = "Fixture pact", Members = new() { t.Id, n[6].Id } };
        c.Organizations.Add(org); c.Organizations.Add(org2);
        Trade(c, t, n[6]);                                     // trade 6 + two organisations 4
        Trade(c, t, n[7]);
        t.DeclaredReligion = "catholic"; n[7].DeclaredReligion = "catholic"; // the same faith: 5 · 2/3
        Trade(c, t, n[8]);
        SocialMemory.Image(t, SocialMemory.NationKey(n[8]), create: true).Esteem = .6f; // esteem 3
        SocialMemory.Image(t, SocialMemory.NationKey(n[5]), create: true).Esteem = .9f; // adds to nothing

        var p1 = Parts(c, t, n[1], out var s1);
        Check(s1 == 6f && p1[(int)SwaySource.TradeAgreement] == 6f && p1.Count(v => v > 0f) == 1, $"a trade agreement gives 6 ({s1})");
        var p2 = Parts(c, t, n[2], out var s2);
        Check(s2 == 5f && p2[(int)SwaySource.Mission] == 5f, $"the power's own mission in the country gives 5 ({s2})");
        Parts(c, n[2], t, out var s2r);
        Check(s2r == 5f, $"and the country's mission there gives it 5 there ({s2r})");
        var p3 = Parts(c, t, n[3], out var s3);
        Check(s3 == 25f && p3[(int)SwaySource.Overlord] == 15f && p3.Sum() == 26f, $"overlord 15, trade 6 and a mission 5 stop at the cap of 25 ({s3}, parts {p3.Sum()})");
        var p4 = Parts(c, t, n[4], out var s4);
        Check(s4 == 6f && p4[(int)SwaySource.ProxySponsor] == 6f, $"backing the country's side of a proxy war gives 6 ({s4})");
        Parts(c, t, n[5], out var s5);
        Check(s5 == 0f, $"a shared organisation and good esteem alone create nothing ({s5})");
        var p6 = Parts(c, t, n[6], out var s6);
        Check(s6 == 10f && p6[(int)SwaySource.Organisations] == 4f, $"two shared organisations add 4 to a trade agreement ({s6})");
        var p7 = Parts(c, t, n[7], out var s7);
        Check(MathF.Abs(p7[(int)SwaySource.Identity] - 5f * 2f / 3f) < 1e-4f && MathF.Abs(s7 - (6f + 10f / 3f)) < 1e-4f,
            $"the same declared faith adds two thirds of 5 ({p7[(int)SwaySource.Identity]:0.000})");
        var p8 = Parts(c, t, n[8], out var s8);
        Check(MathF.Abs(p8[(int)SwaySource.Esteem] - 3f) < 1e-5f && MathF.Abs(s8 - 9f) < 1e-5f, $"esteem 0.6 adds 3 ({s8})");
        c.FeatureOverrides["public_reputation"] = false;
        Parts(c, t, n[8], out var s8off);
        Check(s8off == 6f, "with public reputation off esteem adds nothing");
        c.FeatureOverrides["public_reputation"] = true;

        // A rising backed in a war against the country is a presence in the country.
        var (w, m) = Fixture(4, seed: 8);
        var rebel = m[1];
        rebel.SecededFromId = m[0].Id;
        var war = new StrategicWar { Id = 1, AttackerId = rebel.Id, DefenderId = m[0].Id, StartedDay = w.ElapsedDays };
        w.Wars.Add(war);
        w.Sponsorships.Add(new Sponsorship { Id = w.NextSponsorshipId++, SponsorId = m[2].Id, ClientId = rebel.Id, WarId = war.Id });
        Parts(w, m[0], m[2], out var sRebel);
        Check(sRebel == 6f, $"backing a breakaway at war with the country gives 6 in the country ({sRebel})");

        // The fill: each stake at its passive level, in the order of the actor's id.
        Check(c.SwayVersion == 0 && t.SwayStakes is null, "a world from before step 9 has no stakes and version 0");
        ForeignSway.Tick(c);
        var stakes = t.SwayStakes;
        var expected = new Dictionary<int, float> { [n[1].Id] = 6f, [n[2].Id] = 5f, [n[3].Id] = 25f, [n[4].Id] = 6f, [n[6].Id] = 10f, [n[7].Id] = s7, [n[8].Id] = 9f };
        Check(c.SwayVersion == ForeignSway.CurrentVersion && stakes is not null && stakes.Count == 6,
            $"the first pass fills the world: six stakes in the country of seven candidates ({string.Join(", ", stakes?.Select(s => $"{s.Actor}:{s.Stake}") ?? Array.Empty<string>())})");
        Check(stakes.Select(s => s.Actor).SequenceEqual(stakes.Select(s => s.Actor).OrderBy(id => id)) &&
              stakes.All(s => s.Stake == s.Passive && expected.TryGetValue(s.Actor, out var e) && MathF.Abs(e - s.Passive) < 1e-4f),
            "each at its passive level, in the order of the actor's id");
        Check(ForeignSway.StakeOf(t, n[2].Id) is null && ForeignSway.StakeOf(t, n[5].Id) is null,
            "the weakest of seven (the mission, 5) stays out; a tie that creates nothing makes no stake");
        var r3 = CampaignDiplomacy.Peek(c, t.Id, n[3].Id);
        var term = (ForeignSway.DirectionTerm(c.Defines, 25f) + ForeignSway.DirectionTerm(c.Defines, ForeignSway.Stake(n[3], t.Id))) * 0.5f;
        Check(r3.SwayOpinion == term && term > 1f, $"the overlord's 25 gives the pair the mean of both directions ({r3.SwayOpinion:0.000})");
        Check(ForeignSway.StakeOf(t, n[3].Id).Tier == 1 && ForeignSway.StakeOf(t, n[1].Id).Tier == 0, "25 is presence, 6 is none");
    }

    // ---- the week ----------------------------------------------------------------------------------------

    private static void Weekly()
    {
        var (c, n) = Fixture(4);
        var t = n[0];
        Trade(c, t, n[1]);
        ForeignSway.Fill(c);
        var stake = ForeignSway.StakeOf(t, n[1].Id);
        Check(stake is { Stake: 6f, Passive: 6f }, "a trade agreement's stake is filled at 6");
        stake.Stake = 0f;
        ForeignSway.Review(c, t, passive: false);
        Check(MathF.Abs(stake.Stake - 0.6f) < 1e-6f && MathF.Abs(stake.WeeklyDelta - 0.6f) < 1e-6f, $"below its level it gains a tenth of the gap a week ({stake.Stake})");
        stake.Stake = 20f;
        ForeignSway.Review(c, t, passive: false);
        Check(MathF.Abs(stake.Stake - (20f - .02f * 14f)) < 1e-5f && stake.WeeklyDelta < 0f, $"above it it loses a fiftieth of the excess ({stake.Stake})");
        var relation = CampaignDiplomacy.Peek(c, t.Id, n[1].Id);
        stake.Stake = 0f;
        relation.Stance = DiplomaticStance.AtWar;
        ForeignSway.Review(c, t, passive: false);
        Check(stake.Stake == 0f, "at war it does not grow");
        relation.Stance = DiplomaticStance.Neutral;
        relation.Opinion = -60f;
        ForeignSway.Review(c, t, passive: false);
        Check(stake.Stake == 0f, "under -50 opinion it does not grow");
        relation.Opinion = 0f;
        c.Defines.SponsorshipMult = .5f;
        ForeignSway.Review(c, t, passive: false);
        Check(MathF.Abs(stake.Stake - 0.3f) < 1e-6f, $"the era's norm sponsorship_mult 0.5 halves the week's growth ({stake.Stake})");
        c.Defines.SponsorshipMult = 1f;
        // Cancelled: nothing behind it, it decays and goes under SwayDropBelow; the pair's term with it.
        stake.Stake = 0.6f;
        relation.TradeAgreement = false;
        ForeignSway.Review(c, t, passive: true);
        Check(stake.Passive == 0f && MathF.Abs(stake.Stake - 0.6f * 0.98f) < 1e-6f && ForeignSway.StakeOf(t, n[1].Id) == stake,
            "the agreement cancelled, its passive level is 0 and the stake decays while it is above 0.5");
        stake.Stake = 0.4f;
        ForeignSway.Review(c, t, passive: true);
        Check(ForeignSway.StakeOf(t, n[1].Id) is null && relation.SwayOpinion == 0f, "a stake with no source left and under 0.5 goes");
    }

    // ---- aid -----------------------------------------------------------------------------------------

    private static void Aid()
    {
        var (c, n) = Fixture(3);
        var giver = n[1];
        var receiver = n[0];
        giver.Treasury = 1000f;
        ForeignSway.Fill(c);
        var send = new SendAidCommand { IssuerId = giver.Id, TargetId = receiver.Id };
        send.Apply(c);
        var stake = ForeignSway.StakeOf(receiver, giver.Id);
        var share = send.Sent / receiver.Gdp;
        Check(send.Sent > 0f && stake is not null && MathF.Abs(stake.AidRecent - share) < 1e-6f,
            $"aid sent is remembered on the giver's new stake as a share of the receiver's GDP ({send.Sent:0.000} of {receiver.Gdp}: {stake?.AidRecent:0.0000})");
        var aidPart = 8f * MathF.Min(1f, share / c.Defines.AidFullShare);
        Check(MathF.Abs(stake.Passive - aidPart) < 1e-4f, $"and its passive level counts it at once: {stake.Passive:0.00} of 8 at {share:0.0000} of GDP");
        var before = stake.AidRecent;
        ForeignSway.Review(c, receiver, passive: false);
        Check(MathF.Abs(stake.AidRecent - before * c.Defines.SwayAidWeeklyKeep) < 1e-7f, "a week keeps 0.98018 of it");
        c.Defines.ForeignSwayEnabled = false;
        var other = new SendAidCommand { IssuerId = n[2].Id, TargetId = receiver.Id };
        n[2].Treasury = 1000f;
        other.Apply(c);
        Check(other.Sent > 0f && ForeignSway.StakeOf(receiver, n[2].Id) is null, "with sway off aid still goes and nothing is remembered");
    }

    // ---- six powers --------------------------------------------------------------------------------------

    private static void Crowding()
    {
        var (c, n) = Fixture(9);
        var t = n[0];
        for (var i = 1; i <= 7; i++) Trade(c, t, n[i]);
        ForeignSway.Fill(c);
        Check(t.SwayStakes.Count == 6 && ForeignSway.StakeOf(t, n[7].Id) is null,
            "of seven equal trade partners six hold a stake, the lowest ids first; the seventh finds no place");
        // The seventh with more behind it, and one of the six fallen under the floor: it takes that place.
        Mission(c, n[7], t);
        ForeignSway.StakeOf(t, n[3].Id).Stake = 3f;
        ForeignSway.Review(c, t, passive: true);
        Check(ForeignSway.StakeOf(t, n[7].Id) is { Stake: > 0f } entered && ForeignSway.StakeOf(t, n[3].Id) is null && t.SwayStakes.Count == 6,
            "a seventh power with a stronger claim takes the place of a stake under 5");
        ForeignSway.Review(c, t, passive: true);
        Check(ForeignSway.StakeOf(t, n[7].Id) is not null && ForeignSway.StakeOf(t, n[3].Id) is null,
            "and the one it displaced, with a weaker claim, cannot take it back while the newcomer is small");
        Check(t.SwayStakes.Select(s => s.Actor).SequenceEqual(t.SwayStakes.Select(s => s.Actor).OrderBy(id => id)), "the list stays in the actor's order");
    }

    // ---- gone --------------------------------------------------------------------------------------------

    private static void Gone()
    {
        var (c, n) = Fixture(4);
        var t = n[0];
        t.SubjectType = "satellite"; t.OverlordId = n[1].Id;
        Trade(c, t, n[1]); Mission(c, n[1], t);
        Trade(c, t, n[2]);
        ForeignSway.Fill(c);
        var relation = CampaignDiplomacy.Peek(c, t.Id, n[1].Id);
        Check(relation.SwayOpinion > 0f, "the overlord's presence gives the pair a term");
        n[1].Population = 0;
        ForeignSway.Review(c, t, passive: true);
        Check(ForeignSway.StakeOf(t, n[1].Id) is null && relation.SwayOpinion == 0f, "a power that is gone loses its stake, and the pair its term");
        t.Population = 0;
        for (var d = 0; d < 7; d++) { SetDay(c, 28 + d); ForeignSway.Tick(c); }
        Check(t.SwayStakes is { Count: 0 }, "a country gone loses the stakes in it on its day (II.3.7)");
    }

    // ---- the switch ----------------------------------------------------------------------------------------

    private static void Switch()
    {
        var (c, n) = Fixture(3);
        var t = n[0];
        t.SubjectType = "satellite"; t.OverlordId = n[1].Id;
        Trade(c, t, n[1]); Mission(c, n[1], t);
        ForeignSway.Fill(c);
        var relation = CampaignDiplomacy.Peek(c, t.Id, n[1].Id);
        var stake = ForeignSway.StakeOf(t, n[1].Id).Stake;
        Check(relation.SwayOpinion > 0f && ForeignSway.Enabled(c), "on, the pair has its term");
        c.Defines.ForeignSwayEnabled = false;
        for (var d = 0; d < 14; d++) { SetDay(c, 29 + d); ForeignSway.Tick(c); }
        Check(!ForeignSway.Enabled(c) && relation.SwayOpinion == 0f && ForeignSway.StakeOf(t, n[1].Id).Stake == stake,
            "off (ForeignSwayEnabled false), every term is nothing and the stakes stand as they were");
        c.Defines.ForeignSwayEnabled = true;
        c.FeatureOverrides["foreign_sway"] = false;
        Check(!ForeignSway.Enabled(c), "the mechanic's switch `foreign_sway` turns it off as well");
        c.FeatureOverrides.Remove("foreign_sway");
        for (var d = 0; d < 7; d++) { SetDay(c, 43 + d); ForeignSway.Tick(c); }
        Check(relation.SwayOpinion > 0f, "on again, the next review writes the term again");
    }

    // ---- Explain and the batch -------------------------------------------------------------------------------

    private static void ExplainEqualsBatch()
    {
        // The opening world's overlords hold 15 in their subjects, which is no term yet; a trade
        // agreement between each subject and its overlord gives 21, presence on one side.
        var c = Campaign.CreateBootstrap(32);
        foreach (var subject in c.Nations.Where(n => n.IsSubject && c.NationById(n.OverlordId) is not null).Take(30).ToList())
            AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, subject.Id, subject.OverlordId), AgreementKind.TradeAgreement);
        var d0 = c.ElapsedDays;
        for (var d = 0; d < 7; d++) { SetDay(c, d0 + d); ForeignSway.Tick(c); }
        // The pass's term of each pair is the mean of both directions' terms, bit for bit.
        var written = c.Relations.Values.Where(r => r.SwayOpinion != 0f).OrderBy(r => r.A).ThenBy(r => r.B).ToList();
        var wrong = written.Where(r => r.SwayOpinion !=
            (ForeignSway.DirectionTerm(c.Defines, ForeignSway.Stake(c.NationById(r.A), r.B)) +
             ForeignSway.DirectionTerm(c.Defines, ForeignSway.Stake(c.NationById(r.B), r.A))) * 0.5f).ToList();
        Check(written.Count >= 10 && wrong.Count == 0,
            $"the pass writes {written.Count} pairs' terms, each the mean of the two directions ({string.Join(", ", wrong.Take(3).Select(r => $"{r.A}-{r.B}"))})");

        // Fifty pairs: those with a term the pass wrote, then others given one (a seeded draw of the test's own).
        var random = new Random(9);
        var picked = new List<DiplomaticRelation>(written.Take(25));
        var others = c.Relations.Values.Where(r => r.SwayOpinion == 0f && c.NationById(r.A) is not null && c.NationById(r.B) is not null)
            .OrderBy(r => r.A).ThenBy(r => r.B).ToList();
        while (picked.Count < 50 && others.Count > 0)
        {
            var r = others[random.Next(others.Count)];
            others.Remove(r);
            r.SwayOpinion = (float)Math.Round(random.NextDouble() * 10.0, 3);
            picked.Add(r);
        }
        Check(picked.Count == 50 && picked.Count(r => r.SwayOpinion != 0f) == 50, "fifty pairs, each with a term");

        OpinionSystem.SettleInBatch(c, picked);
        var batch = picked.Select(r => r.Opinion).ToArray();
        var lineName = Loc.Get("opinion.sway_presence");
        var off = new List<string>();
        var lines = 0;
        for (var i = 0; i < picked.Count; i++)
        {
            var r = picked[i];
            OpinionSystem.Explain(c, r, updateOpinion: true);
            if (MathF.Abs(r.Opinion - batch[i]) > 1e-3f) off.Add($"{r.A}-{r.B}: explain {r.Opinion:0.0000} batch {batch[i]:0.0000}");
            if (r.OpinionDrivers.Entries.Any(e => e.Source == lineName && e.Value == r.SwayOpinion)) lines++;
        }
        Check(off.Count == 0, $"Explain gives the batch's opinion on all fifty pairs ({string.Join(" | ", off.Take(3))})");
        Check(lines == picked.Count(r => MathF.Abs(r.SwayOpinion) >= 0.05f), $"and names the term on its own line, its exact value ({lines} lines)");

        // The term's own share: the same pairs without it settle lower by exactly the term where unclamped.
        var terms = picked.Select(r => r.SwayOpinion).ToArray();
        foreach (var r in picked) r.SwayOpinion = 0f;
        OpinionSystem.SettleInBatch(c, picked);
        var share = new List<string>();
        var compared = 0;
        for (var i = 0; i < picked.Count; i++)
        {
            if (MathF.Abs(batch[i]) >= 99.9f || MathF.Abs(picked[i].Opinion) >= 99.9f) continue;
            compared++;
            if (MathF.Abs(batch[i] - picked[i].Opinion - terms[i]) > 1e-3f) share.Add($"{picked[i].A}-{picked[i].B}: {batch[i] - picked[i].Opinion:0.0000} for {terms[i]:0.000}");
        }
        Check(compared >= 40 && share.Count == 0, $"in the batch the term adds exactly itself to an unclamped opinion ({compared} pairs; {string.Join(" | ", share.Take(3))})");
        for (var i = 0; i < picked.Count; i++) picked[i].SwayOpinion = terms[i];
    }

    // ---- the pass ----------------------------------------------------------------------------------------

    private static void Pass()
    {
        // A compiled mod stores the numeric pass ID. Protect the published prefix
        // (including the later Eras pass) while allowing new IDs at the end.
        SimulationPass[] published =
        {
            SimulationPass.DiplomaticActs, SimulationPass.Logistics, SimulationPass.Warfare,
            SimulationPass.Construction, SimulationPass.MilitaryOperations, SimulationPass.Economy,
            SimulationPass.Recruitment, SimulationPass.Opinions, SimulationPass.Research,
            SimulationPass.AiStatecraft, SimulationPass.Events, SimulationPass.PoliticalMood,
            SimulationPass.Parties, SimulationPass.ForeignSway, SimulationPass.Eras
        };
        var passes = Enum.GetValues<SimulationPass>();
        Check(passes.Take(published.Length).SequenceEqual(published) &&
              !passes.Where((pass, index) => (int)pass != index).Any(),
            "compiled mods keep contiguous pass IDs in their original order, including ForeignSway at 13 and Eras at 14");
        var ticks = StripComments(File.ReadAllText(Path.Combine(FindScriptsRoot(), "Simulation", "Campaign.TickStages.cs")));
        var covert = ticks.IndexOf("CovertOperations.TickStages", StringComparison.Ordinal);
        var sway = ticks.IndexOf("SimulationPass.ForeignSway, ForeignSway.TickStages", StringComparison.Ordinal);
        var mood = ticks.IndexOf("SimulationPass.PoliticalMood, PoliticalMood.TickStages", StringComparison.Ordinal);
        Check(covert > 0 && sway > covert && mood > sway && ticks.Contains("SimProfiler.Measure(\"foreign sway\")"),
            "the day runs it right after the covert operations and before the political mood, measured as `foreign sway`");

        var c = Campaign.CreateBootstrap(33);
        var d0 = c.ElapsedDays;
        SetDay(c, d0);
        ForeignSway.Tick(c);
        Check(c.SwayVersion == 1 && c.Nations.Count(n => n.SwayStakes is { Count: > 0 }) >= 30,
            $"the first day fills the world ({c.Nations.Count(n => n.SwayStakes is { Count: > 0 })} countries with stakes)");
        for (var d = 1; d <= 14; d++) { SetDay(c, d0 + d); ForeignSway.Tick(c); }
        var reviewed = c.ActiveNations.Where(n => ForeignSway.IsCountry(c, n)).ToList();
        var offDay = reviewed.Where(n => (n.SwayReviewDay + n.Id) % 7 != 0 || c.ElapsedDays - n.SwayReviewDay >= 7).Select(n => n.Tag).ToList();
        Check(offDay.Count == 0 && reviewed.Contains(c.Player),
            $"every country, the player's ({c.Player?.Tag}) among them, was last reviewed on its own day within the week ({string.Join(", ", offDay.Take(5))})");
        var passive = reviewed.Where(n => n.SwayPassiveDay > d0).GroupBy(n => n.SwayPassiveDay % 28 / 7).Select(g => g.Count()).ToList();
        Check(passive.Count >= 2, $"the passive base is worked out on spread weeks, not all on one ({string.Join("/", passive)})");

        // The fingerprint takes the stakes in only once there are any.
        var bare = Campaign.CreateBootstrap(33);
        var printBare = CampaignFingerprint.Of(bare);
        var twin = Campaign.CreateBootstrap(33);
        twin.Defines.ForeignSwayEnabled = false;
        ForeignSway.Tick(twin);
        Check(CampaignFingerprint.Of(twin) == printBare && twin.SwayVersion == 0, "with sway off the pass leaves the fingerprint as it was");
        ForeignSway.Fill(bare);
        Check(CampaignFingerprint.Of(bare) != printBare, "filled, the stakes and the terms are in it");
        var n0 = bare.Nations.First(n => n.SwayStakes is { Count: > 0 });
        var keep = n0.SwayStakes[0].Stake;
        var before = CampaignFingerprint.Of(bare);
        n0.SwayStakes[0].Stake = keep + 0.02f;
        var moved = CampaignFingerprint.Of(bare);
        n0.SwayStakes[0].Stake = keep;
        Check(moved != before && CampaignFingerprint.Of(bare) == before, "a stake moved by 0.02 moves it, put back it is the same");
        Check(LongCampaign.Dropped.Contains("SwayStakes") && !LongCampaign.UnknownDroppedNames().Any(),
            "a retired country drops its stakes with the rest it no longer needs");
    }

    private static void Migration()
    {
        // A save from before step 9: no stakes, version 0. Loading fills it, with nothing drawn.
        var c = Mapped(34);
        c.Defines.ForeignSwayEnabled = false;
        var old = SaveSystem.ExportNetworkSnapshot(c, "sway9");
        var loaded = SaveSystem.ImportNetworkSnapshot(old, "sway9");
        Check(loaded.Success, $"a world from before step 9 saves and loads ({loaded.Warning})");
        var b = loaded.Campaign;
        var twin = SaveSystem.ImportNetworkSnapshot(old, "sway9").Campaign;
        Check(b.Defines.ForeignSwayEnabled && b.SwayVersion == 0 && b.Nations.All(n => n.SwayStakes is null) &&
              CampaignFingerprint.Of(b) == CampaignFingerprint.Of(c),
            "it loads as the world that was saved: version 0, no stake, the same fingerprint");
        ForeignSway.Tick(b);
        Check(b.SwayVersion == 1 && b.Nations.Count(n => n.SwayStakes is { Count: > 0 }) >= 30 &&
              b.Nations.Where(n => n.SwayStakes is not null).SelectMany(n => n.SwayStakes).All(s => s.Stake == s.Passive && s.Programmes == 0),
            $"its first day fills it once: each stake at its passive level, no programme ({b.Nations.Count(n => n.SwayStakes is { Count: > 0 })} countries)");
        Check(b.Random.State == c.Random.State, "nothing is drawn: the campaign's random state is the saved one");
        ForeignSway.Tick(twin);
        Check(CampaignFingerprint.Of(b) == CampaignFingerprint.Of(twin), "the same old save loaded twice and filled is one world");

        // A world that has run: its stakes come back bit for bit, and two loads run on as one.
        var run = Mapped(35);
        var d0 = run.ElapsedDays;
        for (var d = 0; d < 30; d++) { SetDay(run, d0 + d); ForeignSway.Tick(run); }
        var snapshot = SaveSystem.ExportNetworkSnapshot(run, "sway9");
        var back = SaveSystem.ImportNetworkSnapshot(snapshot, "sway9").Campaign;
        // The map goes back under a loaded world as the game puts it there: from step 10 the computer's
        // month in this pass weighs its land neighbours, which the map gives.
        back.AttachProvinceTopology(MapOnly());
        var same = run.Nations.All(n =>
        {
            var x = n.SwayStakes; var y = back.NationById(n.Id).SwayStakes;
            if (x is not { Count: > 0 }) return y is not { Count: > 0 };
            return y is not null && x.Count == y.Count && x.Zip(y).All(p => p.First.Actor == p.Second.Actor &&
                BitConverter.SingleToInt32Bits(p.First.Stake) == BitConverter.SingleToInt32Bits(p.Second.Stake) &&
                BitConverter.SingleToInt32Bits(p.First.Passive) == BitConverter.SingleToInt32Bits(p.Second.Passive) &&
                BitConverter.SingleToInt32Bits(p.First.AidRecent) == BitConverter.SingleToInt32Bits(p.Second.AidRecent) && p.First.Tier == p.Second.Tier);
        });
        Check(same && back.SwayVersion == 1 && CampaignFingerprint.Of(back) == CampaignFingerprint.Of(run),
            "a world that has run comes back with every stake bit for bit and the same fingerprint");
        var again = SaveSystem.ImportNetworkSnapshot(snapshot, "sway9").Campaign;
        again.AttachProvinceTopology(MapOnly());
        for (var d = 30; d < 60; d++)
        {
            SetDay(run, d0 + d); ForeignSway.Tick(run);
            SetDay(back, d0 + d); ForeignSway.Tick(back);
            SetDay(again, d0 + d); ForeignSway.Tick(again);
        }
        Check(CampaignFingerprint.Of(back) == CampaignFingerprint.Of(again) && CampaignFingerprint.Of(back) == CampaignFingerprint.Of(run),
            "saved on day 30 and resumed twice, day 60 is the unbroken run's day 60, stakes and all");
    }

    // ---- speed -------------------------------------------------------------------------------------------

    private static void Speed()
    {
        var c = Mapped(36);
        c.TickDay();
        Check(c.SwayVersion == 1, "a mapped world is filled on its first day");
        for (var d = 0; d < 13; d++) c.TickDay();
        // The line of the day's profile on the full world, then the pass alone on a still world.
        SimProfiler.Reset();
        var perDay = new List<double>();
        var last = 0.0;
        for (var d = 0; d < 14; d++)
        {
            c.TickDay();
            var now = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway")?.TotalMilliseconds ?? 0;
            perDay.Add(now - last);
            last = now;
        }
        perDay.Sort();
        Console.WriteLine($"INFO foreign sway: the ForeignSway line over 14 days of a mapped world: median {perDay[7]:0.0000} ms, most {perDay[^1]:0.0000} ms (budget 0.15 ms on a PC core in Release; SimBench --sway measures it)");
        var d1 = c.ElapsedDays;
        // The passive pass of step 9 alone: the programmes' commands allocate what they make, and
        // --sway-ai-only measures their week and the computer's month apart (zero bytes without a command).
        c.Defines.SwayProgrammesEnabled = false;
        for (var d = 1; d <= 28; d++) { SetDay(c, d1 + d); ForeignSway.Tick(c); }
        long bytes = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var d = 29; d <= 56; d++)
        {
            SetDay(c, d1 + d);
            var before = GC.GetAllocatedBytesForCurrentThread();
            ForeignSway.Tick(c);
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        clock.Stop();
        var ms = clock.Elapsed.TotalMilliseconds / 28;
        Check(bytes / 28.0 <= 256, $"no steady garbage: {bytes / 28.0:0} bytes a day over four still weeks (the pass's own enumerator)");
        Check(ms < 1.0, $"time on a still world: {ms:0.0000} ms a day in this build (budget 0.15 ms on a PC core in Release)");
        Check(perDay[7] < 2.0, $"the ForeignSway line of the full day: median {perDay[7]:0.0000} ms in this build");
    }

    // ---- the dossier ------------------------------------------------------------------------------------

    private static void Interface()
    {
        var root = FindScriptsRoot();
        var view = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountrySwayView.cs"));
        var diplomacy = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountryDiplomacyView.cs"));
        Check(diplomacy.Contains("ShellCountrySwayView.Populate(ctx, root, world, world.Player, nation, isOwn, observing, onMutated)") &&
              diplomacy.Contains("ShellCountrySwayView.AddBadges(world, player, nation, list)"),
            "the Diplomacy tab of the dossier draws the Influence block and the Sphere and Weight badges beside the envoy's");
        var code = StripComments(view);
        // Step 10 gives the block its one button at rest, "Start a programme" (II.7), and the programmes'
        // own Start and Stop inside the list it opens; every change goes through SwayCommand and the queue.
        // Step 11 adds, inside the open list too, the turn to another party for a programme through a party.
        // Step 12 adds, inside the open list as well, the asks of influence and their "Ask" (InfluenceAskCommand).
        Check(!code.Contains("new Color(", StringComparison.Ordinal) &&
              Regex.Matches(code, @"MakeButton\(ctx, ""ShellSway").Count == 4 &&
              Regex.Matches(code, @"\.Enqueue\(").Count == 2 && code.Contains("Commands.Enqueue(new SwayCommand") &&
              code.Contains("Commands.Enqueue(new InfluenceAskCommand") &&
              !Regex.IsMatch(code, @"\.Apply\(c|\.Apply\(world|ForeignSway\.Carry|InfluenceAsks\.Put"),
            "one button at rest and, in the list it opens, the programmes' Start/Stop, the turn to another party and the asks' Ask, every change through SwayCommand or InfluenceAskCommand on the queue; no raw colour");
        Check(code.Contains("ClipContents = true") && code.Contains("clip: true, expand: true") && code.Contains("AutowrapMode.WordSmart"),
            "rows clipped to the card and the reasons wrapped, so a long name cannot widen it past a phone's 600 px");
        Check(code.Contains("CampaignIntel.PlayerCanInspect(world, nation.Id)"),
            "other powers' stakes in a third country show only with a network that opens the dossier (II.1)");
        var keys = Regex.Matches(code, @"""((?:shell\.sway|opinion\.sway)[a-z_.]*)""").Select(m => m.Groups[1].Value)
            .Where(k => !k.EndsWith("_", StringComparison.Ordinal)).Distinct().ToList();
        keys.Add("opinion.sway_presence");
        var game = Path.Combine(Directory.GetParent(root)!.FullName, "game", "localization");
        foreach (var language in new[] { "english", "russian" })
        {
            // Step 12 keeps the asks' lines in a file of its own beside the block's.
            var text = File.ReadAllText(Path.Combine(game, language, "zz_491_foreign_sway.json")) +
                       File.ReadAllText(Path.Combine(game, language, "zz_492_influence_asks.json"));
            var missing = keys.Where(k => !text.Contains($"\"{k}\"")).ToList();
            Check(keys.Count >= 20 && missing.Count == 0, $"{language}: every line of the block is translated ({keys.Count} keys; missing {string.Join(", ", missing)})");
            var programmes = ForeignSwayCatalog.Programmes.SelectMany(p => new[] { "shell.sway.programme_" + p.Id, "shell.sway.programme_hint_" + p.Id })
                .Where(k => !text.Contains($"\"{k}\"")).ToList();
            Check(programmes.Count == 0, $"{language}: every kind of programme has its name and its hint ({string.Join(", ", programmes)})");
        }
        var russian = File.ReadAllText(Path.Combine(game, "russian", "zz_491_foreign_sway.json")) +
                      File.ReadAllText(Path.Combine(game, "russian", "zz_492_influence_asks.json"));
        Check(!Regex.IsMatch(russian, @"\b(Вы|Вас|Вам|Ваш\w*|вы|вас|вам|ваш\w*)\b") && russian.Contains("Твоё влияние"),
            "the Russian text addresses the player with «ты»");
        Check(Loc.Get("opinion.sway_presence") != "opinion.sway_presence", "the opinion line has its text");
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    private static ProvinceTopology MapOnly()
    {
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message))
            throw new Exception(message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            map.AttachHydrology(hydrology);
        return map;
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

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string StripComments(string source) => Comments.Replace(source, "");

    private static string FindScriptsRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Scripts");
                if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
            }
        throw new Exception("Scripts/ not found from the test's working directory");
    }
}
