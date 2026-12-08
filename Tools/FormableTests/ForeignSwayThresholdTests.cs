using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

/// <summary>
/// Step 12 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.3.4-II.3.6, II.12): what the thresholds of
/// foreign sway do, and the influence asks. Each threshold's effect is checked where it acts - the
/// political branch of submission by the corrected formula, the sphere's half price, the leverages,
/// the parts of the price of war, alliances, the subjects' wish to be free, the backing of a coup and
/// the change of power, capacity - and the asks by their one check for the player and the computer,
/// the ladder, the freedom of a solvent steady country, every price of a refusal, a player's paper,
/// the land asks and the counterweight. The switch gives the step-11 world back.
/// </summary>
public static class ForeignSwayThresholdTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("sway thresholds: " + label);
        Console.WriteLine("PASS sway thresholds: " + label);
    }

    [TestSuite("--sway-thresholds-only", Order = 3310, IncludeInDefaultRun = true,
        Description = "Foreign sway step 12, the thresholds at work: the political branch min(0.50, (S - 35) / 130) and its rise with the stake, the sphere's half price, the debt and arms leverages, the client government and the regional alarm, the parts sway_weight and sphere of the price of war, weight and sphere in alliances, a war's halving, the subjects' wish to be free, the backer of a coup and the officers' readiness, the change of power paying the winner's backers, the capacity; each nothing with SwayThresholdsEnabled false.")]
    public static void RunThresholds()
    {
        Formula();
        PoliticalBranch();
        Leverages();
        WarPrice();
        Alliances();
        Liberty();
        CoupBacking();
        RegimeChange();
        Capacity();
    }

    [TestSuite("--influence-asks-only", Order = 3311, IncludeInDefaultRun = true,
        Description = "Foreign sway step 12, the influence asks (II.12): the data of common/influence_asks, one check and one outcome for the player and the computer (state byte-equal), the ladder protectorate -> satellite with its stake burned and the region alarmed, a solvent steady country refusing however ready, each price of a refusal (debts called and programmes stopped, the coup rolled, two years of a casus belli one way only, the stake cut), a player's paper declined, lapsed and accepted, a port leased and a counterweight breaking a sphere.")]
    public static void RunAsks()
    {
        AskData();
        Parity();
        Ladder();
        Freedom();
        RefusalPrice();
        PlayerPaper();
        PortLease();
        Counterweight();
    }

    [TestSuite("--influence-world-only", Order = 3312, IncludeInDefaultRun = true,
        Description = "Foreign sway step 12 in a mapped world for 240 days: the computer's asks put and answered by the rules (no solvent steady country ever says yes, every yes at its bar), stakes within 0..100, leverages and capacity read without fault, a kin plebiscite carried out on the map.")]
    public static void RunWorld()
    {
        MappedWorld();
        Plebiscite();
    }

    // ---- fixtures -----------------------------------------------------------------------------------------

    /// <summary>A country and powers to press on it, the powers rich and with all their places.</summary>
    internal static (Campaign C, Nation N, Nation[] Powers) Scene(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        var d0 = c.ElapsedDays;
        for (var day = 0; day < 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        var n = c.ActiveNations.Where(x => x.Population > 1_000_000 && x.Movement is null && !x.IsSubject && x.FactionId.Length == 0 &&
                                           SubjectSystem.SubjectCount(c, x) == 0 && x.Parties is { Initialized: true } &&
                                           x.Parties.Parties.Count(p => p.Status == PartyStatus.Legal) >= 3)
            .OrderBy(x => x.Gdp).ThenBy(x => x.Id).First();
        var powers = c.ActiveNations.Where(x => x != n && ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0 &&
                                                !CampaignDiplomacy.AtWar(c, x.Id, n.Id))
            .OrderByDescending(x => x.Gdp).ThenBy(x => x.Id).Take(6).ToArray();
        foreach (var power in powers)
        {
            power.Treasury = 10_000f;
            power.PoliticalPoints = 500f;
            power.Gdp = MathF.Max(power.Gdp, 9_000f);
            power.Notoriety = 0f;
        }
        n.SwayStakes = new List<SwayStake>(6);
        c.SwayHeld = null;
        return (c, n, powers);
    }

    internal static SwayStake Put(Campaign c, Nation target, Nation actor, float stake, byte tier)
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
        held.Passive = MathF.Min(stake, 25f);
        held.Tier = tier;
        return held;
    }

    internal static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static float Political(Campaign c, Nation n, Nation asker) =>
        SubmissionSystem.Willingness(c, n, asker, SubmissionRoute.Political, null, refreshAssessment: false);

    private static void Near(float a, float b, string label, float eps = 1e-4f) => Check(MathF.Abs(a - b) <= eps, $"{label} ({a:0.0000} vs {b:0.0000})");

    // ---- the thresholds -----------------------------------------------------------------------------------

    private static void Formula()
    {
        var d = new Defines();
        Near(ForeignSway.SubmissionStakeTerm(d, 30f), 0f, "the political branch gives nothing below weight (S 30)");
        Near(ForeignSway.SubmissionStakeTerm(d, 35f), 0f, "and nothing at weight (S 35)");
        Near(ForeignSway.SubmissionStakeTerm(d, 60f), 25f / 130f, "about 0.19 at sphere (S 60)");
        Near(ForeignSway.SubmissionStakeTerm(d, 100f), 0.5f, "0.5 at 100, where the old min(0.4, S/150) stopped at 60");
        var last = -1f;
        var rising = true;
        for (var s = 35f; s <= 100f; s += 5f)
        {
            var v = ForeignSway.SubmissionStakeTerm(d, s);
            if (s > 35f && !(v > last)) rising = false;
            last = v;
        }
        Check(rising, "the term rises with every 5 points from 35 to 100 (the old formula was flat above 60)");
    }

    private static void PoliticalBranch()
    {
        var (c, n, powers) = Scene(11);
        var asker = powers[0];
        n.Stability = 0.4f;
        var none = Political(c, n, asker);
        var stake = Put(c, n, asker, 30f, 1);
        Near(Political(c, n, asker), none, "a stake under weight leaves the political branch as it was");
        stake.Stake = 60f; stake.Tier = 3;
        var at60 = Political(c, n, asker);
        Near(at60 - none, ForeignSway.SubmissionStakeTerm(c.Defines, 60f), "a sphere of 60 adds (60 - 35) / 130 to the political branch");
        stake.Stake = 90f;
        Check(Political(c, n, asker) > at60, "a larger stake makes the country readier");
        var why = new Breakdown();
        SubmissionSystem.Willingness(c, n, asker, SubmissionRoute.Political, why, refreshAssessment: false);
        Check(why.Entries.Any(e => e.Source == "Our influence there"), "the readiness names the influence among its reasons");

        var full = SubmissionSystem.Cost(c, n, SubmissionRoute.Political);
        Near(SubmissionSystem.Cost(c, n, SubmissionRoute.Political, asker), full * 0.5f, "the holder of the sphere pays half for backing a government", 1e-3f);
        stake.Tier = 2;
        Near(SubmissionSystem.Cost(c, n, SubmissionRoute.Political, asker), full, "weight alone pays the full price", 1e-3f);

        c.Defines.SwayThresholdsEnabled = false;
        stake.Tier = 3;
        Near(Political(c, n, asker), none, "with SwayThresholdsEnabled false the stake adds nothing");
        Near(SubmissionSystem.Cost(c, n, SubmissionRoute.Political, asker), full, "and the sphere's half price is gone", 1e-3f);
        c.Defines.SwayThresholdsEnabled = true;

        // The regional alarm and the client government.
        n.InfluenceAlarmHolder = asker.Id;
        n.InfluenceAlarmUntilDay = c.ElapsedDays + 10;
        var alarmed = Political(c, n, asker);
        n.InfluenceAlarmUntilDay = c.ElapsedDays;
        Near(Political(c, n, asker) - alarmed, c.Defines.InfluenceAlarmReadiness, "a region alarmed at the power takes 0.35 from its readiness, and only while the alarm lasts");
        n.InfluenceAlarmHolder = -1;
        var ruling = PartyPolitics.RulingOf(n);
        stake.Programmes = ForeignSwayCatalog.Programme("party_support").Bit;
        stake.BackedPartyId = ruling.Id;
        Check(ForeignSway.ClientGovernment(c, n, asker.Id), "the sphere and the backed party in power make a client government");
        var client = Political(c, n, asker);
        stake.BackedPartyId = "";
        Near(client - Political(c, n, asker), c.Defines.ClientGovernmentReadiness, "a client government adds 0.25 to the readiness");
        stake.Programmes = 0;
    }

    private static void Leverages()
    {
        var (c, n, powers) = Scene(12);
        var asker = powers[0];
        var stake = Put(c, n, asker, 50f, 2);
        var income = ConstructionQueue.WeeklyIncome(c, n) * 52f;
        n.PublicDebt = 0f;
        stake.Lent = MathF.Max(1f, income);
        var leverage = ForeignSway.DebtLeverageNow(c, n, stake);
        Near(leverage, stake.Lent / MathF.Max(MathF.Max(1e-3f, income), stake.Lent), "DebtLeverage = lent / max(a year's income, all debt)");
        stake.DebtLeverage = 0.5f;
        var d = c.Defines;
        Near(ForeignSway.LeverageStake(d, stake), 15f * 0.5f, "a leverage of 0.5 adds half of +15 to the stake's level (0.25 to 0.75)");
        stake.DebtLeverage = 0.2f;
        Near(ForeignSway.LeverageStake(d, stake), 0f, "under 0.25 the debt adds nothing");
        stake.DebtLeverage = 0.9f;
        Near(ForeignSway.LeverageStake(d, stake), 15f, "past 0.75 it adds the whole +15");
        var why = new Breakdown();
        ForeignSway.PoliticalTerms(c, n, asker, why);
        Check(why.Entries.Any(e => e.Source == "What they owe us" && MathF.Abs(e.Value - 0.25f) < 1e-4f), "and the whole +0.25 to the political branch");
        stake.DebtLeverage = 0f;
        stake.MilLeverage = true;
        Near(ForeignSway.LeverageStake(d, stake), 10f, "holding the country's arms adds +10 to the stake's level");
        Near(ForeignSway.PoliticalTerms(c, n, asker), ForeignSway.SubmissionStakeTerm(d, 50f) + 0.15f, "and +0.15 to the political branch");

        // The month works the arms leverage out from the advisers' programme, and repays a share of the debt a week.
        stake.MilLeverage = false;
        stake.Programmes = ForeignSwayCatalog.Programme("advisers").Bit;
        n.SwayPassiveDay = -1;
        n.Treasury = 1_000f;
        stake.Lent = 10f;
        var before = asker.Treasury;
        ForeignSway.PrepareReviews(c);
        ForeignSway.Review(c, n, passive: true);
        stake = ForeignSway.StakeOf(n, asker.Id);
        Check(stake.MilLeverage, "the month's review finds the advisers and marks the arms leverage");
        Check(stake.Lent < 10f && asker.Treasury > before, $"the week repays a share of the debt to the power ({stake.Lent:0.000} left)");
        Check(stake.Passive >= 10f, $"and the stake's level holds the arms' +10 ({stake.Passive:0.0})");
    }

    private static void WarPrice()
    {
        var (c, n, powers) = Scene(13);
        var power = powers[0];
        var stake = Put(c, n, power, 80f, 3);
        ForeignSway.WarCaution(c, power, n, out var weight, out var sphere);
        Near(sphere, 0.8f * 0.8f, "a holder weighing war on its sphere prices it S/100 * 0.8 (part \"sphere\")");
        Near(weight, 0f, "and no \"sway_weight\" beside it");
        ForeignSway.WarCaution(c, n, power, out weight, out sphere);
        Near(sphere, 0.8f * 0.8f, "the country in the sphere weighing war on its holder prices it the same");
        stake.Tier = 2;
        stake.Stake = 50f;
        ForeignSway.WarCaution(c, power, n, out weight, out sphere);
        Near(weight, 0.5f * 0.8f * 0.5f, "weight prices a war S/100 * 0.8 / 2 (part \"sway_weight\")");
        var parts = AiStatecraft.JudgeWarParts(c, power, n, refreshAssessment: false).PriceParts;
        Check(parts.Any(p => p.Part == "sway_weight"), "the price of war names the part sway_weight");
        c.Defines.SwayThresholdsEnabled = false;
        parts = AiStatecraft.JudgeWarParts(c, power, n, refreshAssessment: false).PriceParts;
        Check(!parts.Any(p => p.Part is "sway_weight" or "sphere"), "with the switch off neither part is priced");
        c.Defines.SwayThresholdsEnabled = true;
        // A war declared halves both directions once.
        var back = Put(c, power, n, 20f, 1);
        stake.Stake = 60f;
        ForeignSway.OnWarDeclared(c, power, n);
        Near(stake.Stake, 30f, "a war declared halves the attacker's stake in the defender");
        Near(back.Stake, 10f, "and the defender's in the attacker");
    }

    private static void Alliances()
    {
        var (c, n, powers) = Scene(14);
        var asker = powers[0];
        var rival = powers[1];
        Put(c, n, asker, 50f, 2);
        Near(ForeignSway.AllianceTerm(c, n, asker), 50f * 0.002f, "weight adds S * 0.002 to the willingness to ally with the power");
        Put(c, n, rival, 80f, 3);
        ForeignSway.StakeOf(n, asker.Id).Tier = 1;
        var bond = CampaignDiplomacy.Get(c, rival.Id, asker.Id);
        var stance = bond.Stance;
        bond.Stance = DiplomaticStance.Rival;
        Near(ForeignSway.AllianceTerm(c, n, asker), -1f, "a country in a sphere loses 1 of its willingness to ally with the holder's rival");
        bond.Stance = stance;
    }

    private static void Liberty()
    {
        var (c, n, powers) = Scene(15);
        var overlord = powers[0];
        Check(SubjectSystem.Subjugate(c, overlord, n, "protectorate", out var refusal), "a protectorate to weigh: " + refusal);
        // Lifted clear of the floor at 0, so each term is read whole.
        n.SubjectLibertyModifier = 0.6f;
        var bare = SubjectSystem.LibertyDesireOf(c, n);
        Put(c, n, overlord, 80f, 3);
        var held = SubjectSystem.LibertyDesireOf(c, n);
        Near(bare - held, 0.15f * 0.8f, "the overlord's stake of 80 lowers the wish to be free by 0.15 * 0.8");
        Put(c, n, powers[1], 40f, 2);
        Near(SubjectSystem.LibertyDesireOf(c, n) - held, 0.10f * 0.4f, "a rival's stake of 40 raises it by 0.10 * 0.4");
        c.Defines.SwayThresholdsEnabled = false;
        Near(SubjectSystem.LibertyDesireOf(c, n), bare, "with the switch off the stakes do nothing to it");
        c.Defines.SwayThresholdsEnabled = true;
    }

    private static void CoupBacking()
    {
        var (c, n, powers) = Scene(16);
        var power = powers[0];
        var party = n.Parties.Parties.Where(p => p.Role == PartyRole.Opposition && p.Status == PartyStatus.Legal).OrderByDescending(p => p.Support).First();
        party.Support = 0.3f;
        n.Stability = 0.2f;
        var stake = Put(c, n, power, 50f, 2);
        Check(ForeignSway.CoupBacker(c, n, out _) is null, "a passive stake never backs a coup");
        stake.Programmes = ForeignSwayCatalog.Programme("party_support").Bit;
        stake.BackedPartyId = party.Id;
        Check(ForeignSway.CoupBacker(c, n, out var backed) == stake && backed == party, "weight backing a party of 30% under stability 0.35 backs the coup");
        Near(ForeignSway.CoupReadiness(c, n), 0.3f * 0.5f, "and adds CoupForeignBacking * S / 100 to the officers' readiness");
        var with = Coups.Chance(c, n);
        stake.Tier = 1;
        Check(ForeignSway.CoupBacker(c, n, out _) is null, "presence alone does not back a coup");
        var without = Coups.Chance(c, n);
        Check(with > without || (with == 1f && without == 1f) || without == 0f && with == 0f, $"the backed plot is likelier ({with:0.0000} against {without:0.0000})");
        stake.Tier = 2;
        party.Support = 0.2f;
        Check(ForeignSway.CoupBacker(c, n, out _) is null, "a party under 25% is no coup's platform");
        party.Support = 0.3f;
        n.Stability = 0.4f;
        Check(ForeignSway.CoupBacker(c, n, out _) is null, "a country at stability 0.4 is not ripe for it");
    }

    private static void RegimeChange()
    {
        var (c, n, powers) = Scene(17);
        var winner = powers[0];
        var loser = powers[1];
        var ruling = PartyPolitics.RulingOf(n);
        var party = n.Parties.Parties.Where(p => p.Role == PartyRole.Opposition && p.Status != PartyStatus.Banned &&
                                                 !string.Equals(p.Ideology, ruling.Ideology, StringComparison.Ordinal))
            .OrderByDescending(p => p.Support).First();
        var bit = ForeignSwayCatalog.Programme("party_support").Bit;
        var w = Put(c, n, winner, 40f, 2);
        w.Programmes = bit; w.BackedPartyId = party.Id;
        var l = Put(c, n, loser, 40f, 2);
        l.Programmes = bit; l.BackedPartyId = ruling.Id;
        var before = c.SwayCounters.RulingChangesBacked;
        PoliticsCore.SetRegime(c, n, null, party.Ideology, RegimeCause.Coup, -1, party.Id);
        Check(PartyPolitics.RulingOf(n)?.Id == party.Id, "the backed party comes to power");
        Near(w.Stake, 50f, "the backer of the new ruling party gains x1.25");
        Near(l.Stake, 28f, "the backer of the old one loses x0.7");
        Check(CampaignDiplomacy.Peek(c, n.Id, winner.Id)?.Reasons.Any(r => r.Id == "helped_us_to_power") == true,
            "the new government remembers who helped it to power");
        Check(c.SwayCounters.RulingChangesBacked == before + 1, "the change of power is counted as backed from abroad");
    }

    private static void Capacity()
    {
        var (c, n, powers) = Scene(18);
        var power = powers[0];
        Near(ForeignSway.Capacity(c, power), ForeignSway.Places(power) * 1f, "a power's capacity is its places");
        Put(c, n, power, 70f, 3);
        var sphere = MathF.Sqrt(MathF.Max(0f, n.Gdp) / ForeignSway.MedianGdp(c));
        Near(ForeignSway.UpkeepOf(c, n, power.Id), sphere, "a sphere costs sqrt(GDP / median GDP)");
        Check(SubjectSystem.Subjugate(c, power, n, "protectorate", out _), "a protectorate to weigh");
        Near(ForeignSway.UpkeepOf(c, n, power.Id), sphere * 1.5f, "a protectorate costs 1.5 times that (capacity_upkeep_mult)");
        n.SubjectType = "satellite";
        Near(ForeignSway.UpkeepOf(c, n, power.Id), sphere * 2f, "a satellite twice");
        Check(ForeignSway.CapacityRoom(c, power, ForeignSway.Capacity(c, power)) == false, "a power cannot take on more than its capacity");
    }

    // ---- the asks -------------------------------------------------------------------------------------------

    private static void AskData()
    {
        var p = InfluenceAsks.Find("protectorate");
        var s = InfluenceAsks.Find("satellite");
        Check(p is { Result: "create_subject", SubjectKind: "protectorate", MinStake: 60f, RequiresSphere: true, MinReadiness: 1f, StakeBurn: 35f,
                  CallDebt: true, SponsoredCoup: true, DiscountCb: true, RefusalStakeLoss: 20f },
            "protectorate: the sphere, readiness 1.0, 35 burned; a refusal calls the debts, rolls the coup, gives a casus belli and costs 20");
        Check(s is { FromSubjectKind: "protectorate", MinSubjectYears: 5f, MinStake: 85f, MinReadiness: 1.25f, StakeBurn: 50f },
            "satellite: five years a protectorate, S 85, readiness 1.25, 50 burned");
        Check(InfluenceAsks.Find("satellite_after_coup") is { AfterBackedCoupDays: > 0 } &&
              InfluenceAsks.Find("treaty_port") is { Result: "lease_region", MinEra: 1619, MaxEra: 1919 } &&
              InfluenceAsks.Find("port_lease") is { Result: "lease_region" } &&
              InfluenceAsks.Find("kin_plebiscite") is { Result: "region_vote", StakeBurn: 40f } &&
              InfluenceAsks.Find("join") is { Result: "join", ClosedDays: 1095 } &&
              InfluenceAsks.Find("counterweight") is { Result: "counterweight", StakeGain: 25f },
            "the satellite after a coup, the treaty port of 1619-1919, the port, the kin plebiscite (40 burned), the join closed 36 months and the counterweight (+25)");
        Check(SubjectCatalog.Of("protectorate")?.CapacityUpkeepMult == 1.5f && SubjectCatalog.Of("satellite")?.CapacityUpkeepMult == 2f,
            "common/subjects: a protectorate weighs 1.5 on capacity, a satellite 2");
    }

    /// <summary>A country ripe for protection: the asker's sphere, its debt, low stability, a high opinion.</summary>
    internal static SwayStake Ripe(Campaign c, Nation n, Nation asker)
    {
        var stake = Put(c, n, asker, 90f, 3);
        stake.Lent = 50f;
        stake.DebtLeverage = 0.9f;
        stake.MilLeverage = true;
        n.Stability = 0.2f;
        var bond = CampaignDiplomacy.Get(c, n.Id, asker.Id);
        bond.Opinion = 100f;
        return stake;
    }

    private static string State(Campaign c, Nation n, Nation asker) =>
        $"{n.IsSubject}/{n.OverlordId}/{n.SubjectType}/{ForeignSway.StakeOf(n, asker.Id)?.Stake:0.0000}/{ForeignSway.StakeOf(n, asker.Id)?.LastAskDay}/" +
        $"{n.Treasury:0.0000}/{asker.Treasury:0.0000}/{asker.Notoriety:0.0000}/{n.InfluenceAlarmHolder}";

    private static void Parity()
    {
        var outcomes = new List<string>();
        foreach (var human in new[] { false, true })
        {
            var (c, n, powers) = Scene(21);
            var asker = powers[0];
            asker.IsHuman = human;
            Ripe(c, n, asker);
            var refusal = InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("protectorate"), out _);
            var command = new InfluenceAskCommand { IssuerId = asker.Id, TargetId = n.Id, Ask = "protectorate" };
            command.Apply(c);
            outcomes.Add($"{refusal}/{command.Outcome}/{State(c, n, asker)}");
        }
        Check(outcomes[0] == outcomes[1], $"the player and the computer asking the same country get one check and one outcome, byte-equal ({outcomes[0]})");
        Check(outcomes[0].Contains("/accepted/"), "a ripe country says yes to protection");
    }

    private static void Ladder()
    {
        var (c, n, powers) = Scene(22);
        var asker = powers[0];
        var stake = Ripe(c, n, asker);
        stake.Tier = 2;
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("protectorate"), out _) == InfluenceRefusal.Sphere, "protection needs the sphere");
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("satellite"), out _) == InfluenceRefusal.Sphere ||
              InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("satellite"), out _) == InfluenceRefusal.NotSubject,
            "a satellite cannot be asked of an independent country");
        stake.Tier = 3;
        var neighbours = c.ActiveNations.Count(x => x.Id != n.Id && x.Id != asker.Id && ForeignSway.IsCountry(c, x) &&
                                                     string.Equals(string.IsNullOrEmpty(x.Region) ? x.Continent : x.Region,
                                                         string.IsNullOrEmpty(n.Region) ? n.Continent : n.Region, StringComparison.Ordinal));
        Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out var why) == "accepted", "the ripe country becomes a protectorate: " + why);
        Check(n.IsSubject && n.OverlordId == asker.Id && n.SubjectType == "protectorate", "it answers to the asker as a protectorate");
        Near(stake.Stake, 90f - 35f, "the informal lever is spent: 35 points burned");
        var alarmed = c.ActiveNations.Count(x => x.InfluenceAlarmHolder == asker.Id && x.InfluenceAlarmUntilDay == c.ElapsedDays + 3650);
        Check(neighbours == 0 || alarmed > 0, $"its region is alarmed at the asker for ten years ({alarmed} of {neighbours} countries)");
        stake.Stake = 90f;
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("satellite"), out _) == InfluenceRefusal.Years ||
              InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("satellite"), out _) == InfluenceRefusal.Waiting,
            "the satellite waits five years on the first rung");
        stake.LastAskDay = -1;
        n.SubjectSinceDay = c.ElapsedDays - 5 * 365 - 1;
        Check(InfluenceAsks.Check(c, asker, n, InfluenceAsks.Find("satellite"), out _) == InfluenceRefusal.None, "after five years the second rung is open");
        var outcome = InfluenceAsks.Put(c, asker.Id, n.Id, "satellite", out _);
        var readiness = c.SwayCounters.Asks[^1].Readiness;
        Check(outcome == (readiness >= 1.25f ? "accepted" : "refused"), $"the satellite is answered by its bar of 1.25 ({readiness:0.00}: {outcome})");
        if (outcome == "accepted") Check(n.SubjectType == "satellite" && Math.Abs(stake.Stake - 40f) < 1e-3f, "a satellite, 50 points burned");
    }

    private static void Freedom()
    {
        var (c, n, powers) = Scene(23);
        var asker = powers[0];
        var stake = Ripe(c, n, asker);
        stake.Lent = 0f;
        stake.DebtLeverage = 0.1f;
        n.Stability = 0.8f;
        Check(InfluenceAsks.Free(c, n), "a country owing little, at stability 0.8, in no civil war is free to refuse");
        Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out _) == "refused", "and refuses protection however much it likes the asker");
        Check(!n.IsSubject && c.SwayCounters.Asks[^1] is { Free: true, Outcome: "refused" }, "it stays independent; the ask is recorded as put to a free country");
        stake.DebtLeverage = 0.4f;
        Check(!InfluenceAsks.Free(c, n), "a debt leverage of 0.4 takes the freedom away");
    }

    private static void RefusalPrice()
    {
        var (c, n, powers) = Scene(24);
        var asker = powers[0];
        var stake = Put(c, n, asker, 80f, 3);
        n.Stability = 0.05f;
        CampaignDiplomacy.Get(c, n.Id, asker.Id).Opinion = -100f;
        var party = n.Parties.Parties.Where(p => p.Role == PartyRole.Opposition && p.Status == PartyStatus.Legal).OrderByDescending(p => p.Support).First();
        stake.Programmes = ForeignSwayCatalog.Programme("party_support").Bit | ForeignSwayCatalog.Programme("advisers").Bit;
        stake.BackedPartyId = party.Id;
        stake.Lent = 20f;
        stake.DebtLeverage = 0.2f;
        n.Treasury = 5f;
        var askerBefore = asker.Treasury;
        var coupsBefore = c.SwayCounters.CoupsBacked;
        // A sure roll: the backing alone makes the coup certain, so the test reads what it does.
        c.Defines.CoupForeignBacking = 2f;
        Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out var why) == "refused", "a country that hates the asker refuses: " + why);
        Near(n.Treasury, 5f - 20f, "the debts are called at once, whatever the treasury holds", 1e-3f);
        Check(asker.Treasury > askerBefore && stake.Lent == 0f, "the asker is paid back");
        Check((stake.Programmes & ForeignSwayCatalog.Programme("advisers").Bit) == 0, "its money and arms there stop (the advisers end)");
        Check(c.SwayCounters.CoupsBacked == coupsBefore + 1 && PartyPolitics.RulingOf(n)?.Id == party.Id,
            "the coup it backs is rolled at once and, at stability 0.05, puts its party in");
        // The new regime gets the satellite ultimatum at once (II.12, the second way to the second rung), and its
        // answer has its own price: 25 burned if it signs, 20 lost if it refuses too.
        var ultimatum = c.SwayCounters.Asks.LastOrDefault(r => r.Ask == "satellite_after_coup");
        var answered = ultimatum?.Outcome == "accepted" ? 25f : 20f;
        Check(ultimatum is { AfterCoup: true, Outcome: "accepted" or "refused" } && MathF.Abs(stake.Stake - (100f - answered - 20f)) < 1e-3f,
            $"the coup's winner gains x1.25 (to 100), the satellite ultimatum put at once is {ultimatum?.Outcome ?? "not put"} (-{answered:0}) and the refusal takes 20 ({stake.Stake:0.0})");
        Check(Statecraft.CasusBelli(c, asker, n) == "influence_refusal", "the asker has a reason for war");
        Check(Statecraft.CasusBelli(c, n, asker) != "influence_refusal", "the refuser has none against it");
        SetDay(c, c.ElapsedDays + 731);
        Check(Statecraft.CasusBelli(c, asker, n) != "influence_refusal", "the reason runs out after 24 months");
    }

    private static void PlayerPaper()
    {
        foreach (var lapse in new[] { false, true })
        {
            var (c, n, powers) = Scene(25);
            var asker = powers[0];
            var stake = Ripe(c, n, asker);
            n.IsHuman = true;
            Check(InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out var why) == "paper", "a player's country gets a paper: " + why);
            var paper = c.DealOffers.Last();
            Check(paper is { SwayAsk: "protectorate", Pending: true } && paper.ToId == n.Id && !n.IsSubject, "the paper waits in its inbox; nothing has changed hands");
            if (lapse)
            {
                SetDay(c, paper.ExpiresDay);
                DealNegotiations.Tick(c);
                Check(paper.State == DealOfferState.Expired && stake.Lent == 0f && stake.RefusedDay >= 0, "a lapsed paper is a refusal: the debts called, the reason for war given");
            }
            else
            {
                DealNegotiations.Respond(c, n.Id, paper.Id, DealReply.Decline);
                Check(paper.State == DealOfferState.Declined && stake.Lent == 0f && stake.RefusedDay >= 0 && !n.IsSubject,
                    "a declined paper pays the refusal's price and the player stays free");
            }
        }
        {
            var (c, n, powers) = Scene(25);
            var asker = powers[0];
            Ripe(c, n, asker);
            n.IsHuman = true;
            InfluenceAsks.Put(c, asker.Id, n.Id, "protectorate", out _);
            var paper = c.DealOffers.Last();
            var outcome = DealNegotiations.Respond(c, n.Id, paper.Id, DealReply.Accept);
            Check(outcome.Accepted && n.IsSubject && n.OverlordId == asker.Id && paper.State == DealOfferState.Accepted,
                "a player who accepts becomes the protectorate by its own signature");
            c.Defines.PoliticsStrikesPlayers = false;
            var other = c.ActiveNations.Where(x => x != n && x != asker && ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0 &&
                                                   SubjectSystem.SubjectCount(c, x) == 0 && !CampaignDiplomacy.AtWar(c, x.Id, asker.Id))
                .OrderBy(x => x.Gdp).ThenBy(x => x.Id).First();
            Ripe(c, other, asker);
            other.IsHuman = true;
            Check(InfluenceAsks.Check(c, asker, other, InfluenceAsks.Find("protectorate"), out _) == InfluenceRefusal.Player,
                "with PoliticsStrikesPlayers off no ask reaches a player's country");
        }
    }

    private static void PortLease()
    {
        var c = Mapped(26);
        var target = c.ActiveNations.Where(x => ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0 && x.Population > 500_000 &&
                                                c.StatesOf(x).Count(s => s.Buildings.GetValueOrDefault(BuildingKind.Port) > 0 && s.MapIndex != x.CapitalStateMapIndex) > 0)
            .OrderBy(x => x.Gdp).ThenBy(x => x.Id).First();
        var asker = c.ActiveNations.Where(x => x != target && ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0 &&
                                              !CampaignDiplomacy.AtWar(c, x.Id, target.Id))
            .OrderByDescending(x => x.Gdp).ThenBy(x => x.Id).First();
        asker.Treasury = 10_000f;
        Ripe(c, target, asker);
        var region = InfluenceAsks.PortRegion(c, asker, target);
        Check(region >= 0, "the target has a port to lease");
        Check(InfluenceAsks.Put(c, asker.Id, target.Id, "port_lease", out var why) == "accepted", "a ripe country leases its port: " + why);
        Check(c.LandArrangements.Any(a => a.Kind == LandArrangementSystem.Lease && a.HolderId == asker.Id && a.OwnerId == target.Id &&
                                          a.Regions.Contains(region) && a.Origin == "influence"), "the lease stands, of influence's origin");
        CampaignDiplomacy.Get(c, target.Id, asker.Id).Opinion = -40f;
        Check(LandArrangementSystem.WouldLease(c, target, asker, 0f), "the sphere waives the opinion a lease needs");
    }

    private static void Counterweight()
    {
        var (c, n, powers) = Scene(27);
        var holder = powers[0];
        var rival = powers[1];
        var stake = Put(c, n, holder, 60f, 3);
        stake.Lent = 30f;
        Put(c, n, rival, 25f, 1);
        var bond = CampaignDiplomacy.Get(c, holder.Id, rival.Id);
        bond.Stance = DiplomaticStance.Rival;
        Check(InfluenceAsks.Put(c, n.Id, rival.Id, "counterweight", out var why) == "accepted", "the rival of the pressing power answers the invitation: " + why);
        var theirs = ForeignSway.StakeOf(n, rival.Id);
        Check(theirs is { Stake: >= 50f } && theirs.Lent == 30f && stake.Lent == 0f, "its stake rises by 25 and it buys out the debt");
        Check(CampaignDiplomacy.Peek(c, rival.Id, n.Id)?.GuaranteedBy(rival.Id) == true, "it guarantees the country's independence");
        Check(stake.Tier < 3, $"the sphere's lead of 20 is broken at once (tier {stake.Tier})");
        Check(InfluenceAsks.Check(c, n, rival, InfluenceAsks.Find("counterweight"), out _) != InfluenceRefusal.None, "and it is not asked again at once");
    }

    // ---- a world ---------------------------------------------------------------------------------------------

    private static void MappedWorld()
    {
        var c = Mapped(3);
        for (var day = 0; day < 240; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) throw new Exception("sway thresholds: the world faulted: " + c.SimulationFault);
        }
        var asks = c.SwayCounters.Asks;
        Check(asks.All(a => !(a.Free && a.Outcome == "accepted")), $"no solvent steady country said yes ({asks.Count} asks put)");
        Check(asks.Where(a => a.Outcome == "accepted" && a.Result != InfluenceAsk.Counterweight)
                .All(a => a.Readiness >= InfluenceAsks.Find(a.Ask).MinReadiness - 1e-4f || a.Outcome == "paper"), "every yes reached its bar");
        var stakes = c.Nations.Where(n => n?.SwayStakes is not null).SelectMany(n => n.SwayStakes).ToList();
        Check(stakes.All(s => s.Stake is >= 0f and <= 100f && s.Lent >= 0f && s.DebtLeverage is >= 0f and <= 1f),
            $"{stakes.Count} stakes within 0..100, debts and leverages in range; {stakes.Count(s => s.MilLeverage)} with the arms leverage, {stakes.Count(s => s.Lent > 0f)} owed money");
        var heaviest = c.ActiveNations.Where(x => ForeignSway.IsCountry(c, x)).Max(x => ForeignSway.Load(c, x.Id));
        Check(float.IsFinite(heaviest), $"capacity loads read without fault (largest {heaviest:0.00})");
        Console.WriteLine($"INFO sway thresholds: 240 days, asks {asks.Count} ({string.Join(", ", asks.GroupBy(a => a.Ask + ":" + a.Outcome).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}); " +
                          $"ruling changes {c.SwayCounters.RulingChanges}, backed {c.SwayCounters.RulingChangesBacked}, coups backed {c.SwayCounters.CoupsBacked}");
    }

    private static void Plebiscite()
    {
        var c = Mapped(28);
        // A country with a region where a neighbour's own people are most.
        foreach (var target in c.ActiveNations.Where(x => ForeignSway.IsCountry(c, x) && !x.IsSubject && x.FactionId.Length == 0).OrderBy(x => x.Id))
        {
            foreach (var mapIndex in CampaignDiplomacy.Neighbours(c, target.MapIndex))
            {
                var asker = c.NationByMapIndex(mapIndex);
                if (asker is null || asker.IsSubject || asker.FactionId.Length > 0 || !ForeignSway.IsCountry(c, asker) ||
                    CampaignDiplomacy.AtWar(c, asker.Id, target.Id)) continue;
                var region = InfluenceAsks.KinRegion(c, asker, target, 0.5f);
                if (region < 0) continue;
                var stake = Ripe(c, target, asker);
                CampaignDiplomacy.Get(c, target.Id, asker.Id).Opinion = 100f;
                stake.Lent = 0f;
                stake.DebtLeverage = 0.4f;
                var before = c.StatesOf(asker).Length;
                var outcome = InfluenceAsks.Put(c, asker.Id, target.Id, "kin_plebiscite", out var why);
                Check(outcome == "accepted", $"{target.Tag} lets {asker.Tag}'s people vote in region {region}: {why}");
                Check(c.StateByMapIndex(region) is null || c.StatesOf(asker).Length > before ||
                      c.StateByMapIndex(region).NationMapIndex == asker.MapIndex, "the region passes to the asker on the map");
                var record = c.SwayCounters.Asks[^1];
                var lostGrievance = CampaignDiplomacy.Peek(c, target.Id, asker.Id)?.Reasons.Any(r => r.Id == "took_our_land") == true;
                Check(record.Voluntary != lostGrievance, $"a free vote is recognised, a pressed one leaves the grievance (voluntary {record.Voluntary})");
                return;
            }
        }
        Console.WriteLine("INFO sway thresholds: no kin region next door in this world; the plebiscite is not exercised");
    }

    internal static Campaign Mapped(int seed)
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
