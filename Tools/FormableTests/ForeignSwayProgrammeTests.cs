using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

/// <summary>
/// Step 10 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.3.1, II.3.3, II.5, II.10): the programmes
/// of foreign sway. Culture and media, investment and advisers, their prices from the target's GDP and
/// the distance, the places a power's GDP gives it, the crowding, the tug of war and the sphere's
/// damping, the fee each sphere adds, the week unpaid and the fourth that ends a programme; the one
/// command and its one check for the player and the computer, the same bytes either way; the computer
/// choosing by its character; the public campaigns it runs when it has no place; no steady garbage.
/// </summary>
public static class ForeignSwayProgrammeTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("sway programmes: " + label);
        Console.WriteLine("PASS sway programmes: " + label);
    }

    [TestSuite("--sway-programmes-only", Order = 3304, IncludeInDefaultRun = true,
        Description = "Foreign sway step 10: the programmes' data and places, the prices (GDP of the target, distance, the sphere fee), the week's growth (equilibria of one and three programmes, crowding, the tug of war, the sphere's damping, the era's norm), payment and the fourth unpaid week, investment (once, half to the target, 12 weeks, a trade agreement doubles it), advisers (opinion or alliance, the army's experience), war, the seventh power, public campaigns' stake, the switch and saves.")]
    public static void RunProgrammes()
    {
        Data();
        Prices();
        Equilibrium();
        CrowdingAndTug();
        Payment();
        Investment();
        Advisers();
        WarAndRoom();
        Outreach();
        SwitchAndSaves();
    }

    [TestSuite("--sway-command-parity-only", Order = 3305, IncludeInDefaultRun = true,
        Description = "Foreign sway step 10: one SwayCommand and one check for the player and the computer: each refusal the same for both, and the computer's chosen programme issued by a player through the queue leaves the world byte for byte as the computer's own command does.")]
    public static void RunParity()
    {
        Refusals();
        BytesForBytes();
    }

    [TestSuite("--sway-ai-only", Order = 3306, IncludeInDefaultRun = true,
        Description = "Foreign sway step 10: the computer's month - at most 12 candidates from its own lists, its character's appetite and taste choosing the country and the kind, the programmes it stops, the public campaign it runs with no place left - and on a mapped world the kinds it chooses, the cost of the ForeignSway line and no steady garbage on days without a command.")]
    public static void RunAi()
    {
        Characters();
        Candidates();
        Stopping();
        PublicCampaign();
        MappedWorld();
    }

    // ---- fixtures -------------------------------------------------------------------------------------

    private static (Campaign C, Nation[] N) Fixture(int count, int seed = 11)
    {
        // The programmes of step 10 alone: the seam with the parties (step 11) would find a programme out
        // now and then over the long runs here; --sway-exposure-only and its siblings test it.
        var c = new Campaign(seed, new Defines { SwayPartiesEnabled = false }) { ScenarioId = "sway_programmes" };
        var nations = new Nation[count];
        for (var i = 0; i < count; i++)
            nations[i] = c.AddNation(new Nation
            {
                Tag = "SP" + (char)('A' + i), Name = "Programme " + i, MapIndex = 800 + i, Population = 1_000_000 + 100_000 * i,
                Gdp = 100f + 10f * i, Treasury = 50f, PoliticalPoints = 20f, Stability = .6f, Ideology = "liberalism",
                Government = "parliamentary_republic", CapitalLatitude = 50f, CapitalLongitude = 10f + i
            });
        c.FeatureOverrides["public_reputation"] = true;
        c.FeatureOverrides["organizations"] = true;
        // As a loaded or ticking world has them: a lazy shelf of doctrines that any reader opens.
        foreach (var nation in nations) TacticalDoctrines.EnsureShelves(nation);
        SetDay(c, 28);
        ForeignSway.Fill(c);
        return (c, nations);
    }

    private static SwayCommand Start(Campaign c, Nation actor, Nation target, string kind)
    {
        var command = new SwayCommand { IssuerId = actor.Id, TargetId = target.Id, Action = SwayAction.Start, Programme = kind };
        command.Apply(c);
        return command;
    }

    private static SwayCommand Stop(Campaign c, Nation actor, Nation target, string kind)
    {
        var command = new SwayCommand { IssuerId = actor.Id, TargetId = target.Id, Action = SwayAction.Stop, Programme = kind };
        command.Apply(c);
        return command;
    }

    /// <summary>A stake set by hand, kept at its passive level so the week moves it by the programmes alone.</summary>
    private static SwayStake Put(Campaign c, Nation target, Nation actor, float stake, byte tier = 0)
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
        held.Tier = tier;
        return held;
    }

    private static void Week(Campaign c, Nation target)
    {
        SetDay(c, c.ElapsedDays + 7);
        ForeignSway.Review(c, target, passive: false);
    }

    private static int Chronicled(Campaign c, string kind) => c.Chronicle.Entries.Count(e => e.Kind == kind);

    // ---- data -------------------------------------------------------------------------------------------

    private static void Data()
    {
        var kinds = ForeignSwayCatalog.Programmes;
        var presence = ForeignSwayCatalog.Programme("presence");
        var investment = ForeignSwayCatalog.Programme("investment");
        var advisers = ForeignSwayCatalog.Programme("advisers");
        // Five kinds since step 11: the two through a party (support of a party, covert funding) follow the three of step 10.
        Check(kinds.Count == 5 && presence is { Index: 0, Growth: .8f, GdpCostShare: .00002f, PoliticalPoints: .05f, Exposure: .001f, NotAtWar: true, HasMinOpinion: false } &&
              investment is { Index: 1, Growth: .5f, Weeks: 12, OneOffGdpShare: .002f, OneOffToTarget: .5f, TradeAgreementGrowth: 2f, GdpCostShare: 0f } &&
              advisers is { Index: 2, Growth: .6f, GdpCostShare: .00003f, PoliticalPoints: .1f, HasMinOpinion: true, MinOpinion: 10f, OrAlliance: true, ArmyExperienceWeekly: .05f },
            "common/foreign_sway/10_programmes.json gives the design's three kinds of step 10 (II.3.3), bits 0, 1, 2 in the data's order");
        Check(ForeignSwayCatalog.SlotsFor(0f) == 1 && ForeignSwayCatalog.SlotsFor(49f) == 1 && ForeignSwayCatalog.SlotsFor(50f) == 2 &&
              ForeignSwayCatalog.SlotsFor(799f) == 3 && ForeignSwayCatalog.SlotsFor(2000f) == 5 && ForeignSwayCatalog.SlotsFor(30000f) == 6,
            "places by GDP in billions: 1 from 0, 2 from 50, 3 from 200, 4 from 800, 5 from 2000, 6 from 8000");
        var errors = new List<string>();
        try
        {
            ForeignSwayCatalog.Merge("""
                { "programmes": { "presence": { "growth": 1.2 }, "aid_workers": { "growth": 0.3, "gdp_cost_share": 0.00001, "colour": 1,
                  "requires": { "min_opinion": 20, "friendly": true } } },
                  "slots": { "by_gdp": [ [10, 2], [0, 1] ] } }
                """, errors);
            Check(ForeignSwayCatalog.Programme("presence").Growth == 1.2f && ForeignSwayCatalog.Programme("aid_workers") is { Index: 5, MinOpinion: 20f } &&
                  ForeignSwayCatalog.SlotsFor(0f) == 1 && errors.Count == 3,
                $"a mod changes one number or adds a kind with the next bit; an unknown field, requirement and a GDP table out of order are reported, the table kept ({string.Join(" | ", errors)})");
        }
        finally { ForeignSwayCatalog.ResetCatalog(); }
        Check(ForeignSwayCatalog.Programmes.Count == 5 && ForeignSwayCatalog.Programme("presence").Growth == .8f, "the catalogue comes back to the base data");
        var d = new Defines();
        Check(d.SwayProgrammesEnabled && d.SwayErosion == .25f && d.SwaySphereDamping == .85f && d.SphereUpkeep == .15f &&
              d.DistancePriceFactor == .5f && d.SwayPriceDistanceKm == 8000f && d.SwayUnpaidWeeksEnd == 4 && d.SwayAiStartScore == .35f &&
              d.SwayBudgetShare == .03f && d.SwayAiCandidates == 12 && d.SwayAiCycleDays == 30 && d.SwayResistanceMax == .8f,
            "the defines carry the design's scalars (II.6)");
        var loaded = Campaign.CreateBootstrap(41).Defines;
        Check(loaded.SwayProgrammesEnabled && loaded.SwayErosion == .25f && loaded.SphereUpkeep == .15f && loaded.SwayAiFocus == 1.5f,
            "and common/defines/81_foreign_sway.json loads them");
        var trading = AiStrategyCatalog.Profiles["trading_state"];
        var isolated = AiStrategyCatalog.Profiles["isolated"];
        Check(trading.SwayAppetite == 1.3f && trading.SwayPreference("investment") == 1.6f && trading.SwayPreference("unknown") == 1f &&
              isolated.SwayAppetite == .4f && AiStrategyCatalog.Profiles["default"].SwayAppetite == 1f,
            "each character has sway_appetite, sway_vigilance and its taste for the kinds (common/ai_strategy/01_characters.json)");
    }

    // ---- prices ------------------------------------------------------------------------------------------

    private static void Prices()
    {
        var (c, n) = Fixture(4);
        var d = c.Defines;
        var presence = ForeignSwayCatalog.Programme("presence");
        n[1].CapitalLatitude = n[0].CapitalLatitude; n[1].CapitalLongitude = n[0].CapitalLongitude;
        n[2].CapitalLatitude = -n[0].CapitalLatitude; n[2].CapitalLongitude = n[0].CapitalLongitude + 180f;
        Check(MathF.Abs(ForeignSway.DistanceFactor(d, n[1], n[0]) - 1f) < 1e-5f && MathF.Abs(ForeignSway.DistanceFactor(d, n[2], n[0]) - 1.5f) < 1e-5f,
            "the distance factor is 1 between neighbouring capitals and 1.5 from 8000 km on");
        var km = AllianceSystem.CapitalKm(n[3], n[0]);
        var k = 1f + .5f * MathF.Min(1f, km / 8000f);
        Check(MathF.Abs(ForeignSway.WeeklyMoney(d, presence, n[3], n[0]) - .00002f * n[0].Gdp * k) < 1e-7f &&
              MathF.Abs(ForeignSway.OneOffMoney(d, ForeignSwayCatalog.Programme("investment"), n[3], n[0]) - .002f * n[0].Gdp * k) < 1e-6f,
            $"a week of culture and media costs 0.00002 of the target's GDP times the distance factor, an investment 0.002 once ({km:0} km, k {k:0.000})");
        Check(MathF.Abs(ForeignSway.WeeklyCredit(c, presence, n[1].Id) - .05f) < 1e-6f, "and 0.05 political credit a week with no sphere held");
        Put(c, n[2], n[1], 70f, tier: 3);
        Put(c, n[3], n[1], 65f, tier: 3);
        Check(ForeignSway.SpheresHeld(c, n[1].Id) == 2 && MathF.Abs(ForeignSway.WeeklyCredit(c, presence, n[1].Id) - .05f * 1.3f) < 1e-6f,
            "each sphere held makes every programme 15% dearer in credit: two spheres, 0.065");
        Check(ForeignSway.Places(n[0]) == 2 && ForeignSway.Places(new Nation { Gdp = 9000f }) == 6, "a power's places come from its GDP");
    }

    // ---- the week ------------------------------------------------------------------------------------------

    private static float Equilibrium(float growth, float aff, float resistance, float passive, float decay = .02f)
    {
        var g = growth * aff * (1f - resistance);
        return (g + decay * passive) / (decay + g / 100f);
    }

    private static void Equilibrium()
    {
        Check(MathF.Abs(Equilibrium(.8f, 1f, .3f, 10f) - 29.7f) < .1f && MathF.Abs(Equilibrium(1.9f, 1f, .3f, 10f) - 45.9f) < .1f,
            $"the design's reference: one culture-and-media programme at R 0.3 and passive 10 settles near 30 ({Equilibrium(.8f, 1f, .3f, 10f):0.0}), three programmes near 46 ({Equilibrium(1.9f, 1f, .3f, 10f):0.0})");
        var (c, n) = Fixture(3);
        var t = n[0]; var a = n[1];
        var started = Start(c, a, t, "presence");
        var stake = ForeignSway.StakeOf(t, a.Id);
        Check(started.Done && stake is { Programmes: 1 } && stake.ProgrammesSinceDay == c.ElapsedDays && ForeignSway.ProgrammesRun(c, a.Id) == 1,
            "the command makes the stake and sets the programme's bit");
        stake.Passive = 10f; stake.Stake = 10f;
        a.PoliticalPoints = 1000f;
        var r = ForeignSway.Resistance(c, t);
        var aff = ForeignSway.Affinity(c.Defines, t, a);
        for (var w = 0; w < 700; w++) Week(c, t);
        var expected = Equilibrium(.8f, aff, r, 10f);
        Check(MathF.Abs(stake.Stake - expected) < .05f,
            $"the week's growth settles one programme where gain equals decay: {stake.Stake:0.00} against {expected:0.00} (R {r:0.000}, aff {aff:0.000})");
        Check(Start(c, a, t, "advisers").Refused == SwayRefusal.Opinion, "advisers wait for the opinion");
        CampaignDiplomacy.Get(c, t.Id, a.Id).Opinion = 30f;
        Check(Start(c, a, t, "advisers").Done && ForeignSway.ProgrammesRun(c, a.Id) == 2, "a second kind in the same country takes the power's second place");
        for (var w = 0; w < 700; w++) Week(c, t);
        var two = Equilibrium(1.4f, aff, r, 10f);
        Check(MathF.Abs(stake.Stake - two) < .05f && stake.Stake > expected + 8f, $"two programmes settle higher: {stake.Stake:0.00} against {two:0.00}");
        var r2 = ForeignSway.Resistance(c, t);
        t.Ideology = "communism"; t.Government = "one_party_state";
        var closed = ForeignSway.Resistance(c, t);
        Check(closed > r2 + .2f && closed <= .8f, $"a closed regime resists more: R {closed:0.000} against {r2:0.000}, never above 0.8");
    }

    private static void CrowdingAndTug()
    {
        // Two powers in a crowded country (120 points): the one with a programme grows by growth * eff
        // with crowding 100/120 and takes a quarter of that from the other.
        var (c, n) = Fixture(4);
        var t = n[0]; var a = n[1]; var b = n[2];
        var sa = Put(c, t, a, 50f);
        var sb = Put(c, t, b, 70f);
        Check(Start(c, a, t, "presence").Done, "a programme starts on an existing stake");
        var r = ForeignSway.Resistance(c, t);
        var aff = ForeignSway.Affinity(c.Defines, t, a);
        Week(c, t);
        var gain = .8f * aff * (1f - r) * (1f - .5f) * (100f / 120f);
        Check(MathF.Abs(sa.Stake - 50f - gain) < 1e-4f, $"crowding: the gain is 0.8 * eff * 100/120 ({sa.Stake - 50f:0.0000} against {gain:0.0000})");
        Check(MathF.Abs(70f - sb.Stake - .25f * gain) < 1e-4f, $"the tug of war: the other loses a quarter of it ({70f - sb.Stake:0.0000})");

        // The same with the other holding the sphere: 0.85 of the gain; with the era's norm at 0.5, half.
        var (c2, m) = Fixture(4);
        var sa2 = Put(c2, m[0], m[1], 50f);
        Put(c2, m[0], m[2], 70f, tier: 3);
        Start(c2, m[1], m[0], "presence");
        Week(c2, m[0]);
        Check(MathF.Abs((sa2.Stake - 50f) / gain - .85f) < 1e-3f, $"another power's sphere damps the gain to 0.85 ({(sa2.Stake - 50f) / gain:0.0000})");
        var (c3, o) = Fixture(4);
        var sa3 = Put(c3, o[0], o[1], 50f);
        Put(c3, o[0], o[2], 70f);
        Start(c3, o[1], o[0], "presence");
        c3.Defines.SponsorshipMult = .5f;
        Week(c3, o[0]);
        Check(MathF.Abs((sa3.Stake - 50f) / gain - .5f) < 1e-3f, $"the era's norm sponsorship_mult 0.5 halves it ({(sa3.Stake - 50f) / gain:0.0000})");

        // Three powers: what the eroded lose is in proportion to their stakes and sums to a quarter of the gain.
        var (c4, q) = Fixture(5);
        var g1 = Put(c4, q[0], q[1], 20f);
        var g2 = Put(c4, q[0], q[2], 30f);
        var g3 = Put(c4, q[0], q[3], 10f);
        Start(c4, q[1], q[0], "presence");
        Week(c4, q[0]);
        var won = g1.Stake - 20f;
        var lost2 = 30f - g2.Stake; var lost3 = 10f - g3.Stake;
        Check(MathF.Abs(lost2 + lost3 - .25f * won) < 1e-4f && MathF.Abs(lost2 / lost3 - 3f) < 1e-3f,
            $"the others lose a quarter of the gain between them, by their stakes ({lost2:0.0000} and {lost3:0.0000} of {won:0.0000})");
    }

    private static void Payment()
    {
        var (c, n) = Fixture(4);
        var t = n[0]; var a = n[1];
        Put(c, n[2], a, 70f, tier: 3);                          // one sphere held elsewhere
        var stake = Put(c, t, a, 20f);
        Start(c, a, t, "presence");
        var presence = ForeignSwayCatalog.Programme("presence");
        var money = ForeignSway.WeeklyMoney(c.Defines, presence, a, t);
        var treasury = a.Treasury; var credit = a.PoliticalPoints;
        Week(c, t);
        Check(MathF.Abs(treasury - a.Treasury - money) < 1e-5f && MathF.Abs(credit - a.PoliticalPoints - .05f * 1.15f) < 1e-5f &&
              stake.LastPaidDay == c.ElapsedDays && stake.UnpaidWeeks == 0 && stake.Stake > 20f,
            $"a week paid: {money:0.00000} from the treasury and 0.0575 credit with one sphere held; the stake grows");
        a.Treasury = 0f;
        stake.Passive = stake.Stake;
        var before = stake.Stake;
        Week(c, t);
        Check(stake.UnpaidWeeks == 1 && stake.Stake == before && stake.Programmes == presence.Bit && a.Treasury == 0f,
            "a week the treasury cannot pay: nothing paid, nothing grown, the programme waits");
        Week(c, t); Week(c, t);
        Check(stake.UnpaidWeeks == 3 && stake.Programmes == presence.Bit, "three such weeks and it still waits");
        Week(c, t);
        Check(stake.Programmes == 0 && stake.UnpaidWeeks == 0 && stake.ProgrammesSinceDay == -1 && Chronicled(c, "sway_programmes_ended_unpaid") == 1,
            "the fourth unpaid week ends it, with a line in the power's chronicle");
        a.Treasury = 50f;
        Start(c, a, t, "presence");
        a.Treasury = 0f;
        Week(c, t);
        a.Treasury = 50f;
        Week(c, t);
        Check(stake.UnpaidWeeks == 0 && stake.Programmes == presence.Bit, "money back before the fourth week: paid again and the count starts over");
        Check(Stop(c, a, t, "presence").Done && stake.Programmes == 0 && ForeignSway.ProgrammesRun(c, a.Id) == 0 && Chronicled(c, "sway_programme_stopped") == 1,
            "a programme stopped frees its place; nothing is refunded");
    }

    private static void Investment()
    {
        float FirstWeek(bool trade, out float paid, out float received, out SwayStake stake, out Campaign world)
        {
            var (c, n) = Fixture(3);
            if (trade) AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, n[0].Id, n[1].Id), AgreementKind.TradeAgreement);
            stake = Put(c, n[0], n[1], 20f);
            var treasury = n[1].Treasury; var target = n[0].Treasury;
            Check(Start(c, n[1], n[0], "investment").Done, "an investment starts");
            paid = treasury - n[1].Treasury;
            received = n[0].Treasury - target;
            Week(c, n[0]);
            world = c;
            return stake.Stake - 20f;
        }
        var plain = FirstWeek(false, out var paid, out var received, out var st, out var c1);
        var price = ForeignSway.OneOffMoney(c1.Defines, ForeignSwayCatalog.Programme("investment"), c1.NationById(st.Actor), c1.Nations[0]);
        Check(MathF.Abs(paid - price) < 1e-4f && MathF.Abs(received - price / 2f) < 1e-4f && st.InvestmentWeeksLeft == 11,
            $"paid once at the start ({paid:0.0000}), half of it into the target's treasury ({received:0.0000}); 11 of 12 weeks left after the first");
        var doubled = FirstWeek(true, out _, out _, out _, out _);
        Check(MathF.Abs(doubled / plain - 2f) < 1e-3f, $"a trade agreement doubles the week's growth ({doubled:0.0000} against {plain:0.0000})");
        var t = c1.Nations[0];
        var points = 0f;
        for (var w = 0; w < 11; w++) { var b = st.Stake; Week(c1, t); points += st.Stake - b; }
        Check(st.Programmes == 0 && st.InvestmentWeeksLeft == 0, "after twelve weeks it ends by itself");
        var b2 = st.Stake;
        Week(c1, t);
        Check(st.Stake <= b2, "and then gives nothing more");
        var (c, n2) = Fixture(3);
        Put(c, n2[0], n2[1], 20f);
        Start(c, n2[1], n2[0], "investment");
        Check(Start(c, n2[1], n2[0], "investment").Refused == SwayRefusal.Running, "one investment at a time in a country");
    }

    private static void Advisers()
    {
        var (c, n) = Fixture(3);
        var t = n[0]; var a = n[1];
        var relation = CampaignDiplomacy.Get(c, t.Id, a.Id);
        relation.Opinion = 5f;
        Check(Start(c, a, t, "advisers").Refused == SwayRefusal.Opinion &&
              ForeignSway.Refusal(c, a.Id, t.Id, SwayAction.Start, "advisers").Contains("+10"),
            "advisers need the target's opinion at +10 (or an alliance); the refusal says so");
        relation.Stance = DiplomaticStance.Allied;
        Check(Start(c, a, t, "advisers").Done, "an alliance will do instead");
        var stake = ForeignSway.StakeOf(t, a.Id);
        stake.Stake = stake.Passive = 20f;
        var experience = t.ArmyExperience;
        Week(c, t);
        Check(MathF.Abs(t.ArmyExperience - experience - .05f) < 1e-5f && stake.Stake > 20f, "a paid week trains their army (+0.05 experience) and grows the stake");
        relation.Stance = DiplomaticStance.Neutral;
        stake.Passive = stake.Stake;
        var treasury = a.Treasury; var before = stake.Stake; experience = t.ArmyExperience;
        Week(c, t);
        Check(a.Treasury == treasury && stake.Stake == before && t.ArmyExperience == experience && stake.Programmes != 0,
            "a week without the opinion or the alliance is neither paid nor grown, and the programme waits");
    }

    private static void WarAndRoom()
    {
        var (c, n) = Fixture(10);
        var t = n[0]; var a = n[1];
        Start(c, a, t, "presence");
        CampaignDiplomacy.Get(c, t.Id, a.Id).Opinion = 30f;
        Start(c, a, t, "advisers");
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = a.Id, DefenderId = t.Id, StartedDay = c.ElapsedDays });
        Check(Start(c, a, t, "investment").Refused == SwayRefusal.AtWar, "no programme starts between two countries at war");
        Week(c, t);
        var stake = ForeignSway.StakeOf(t, a.Id);
        Check(stake.Programmes == 0 && Chronicled(c, "sway_programmes_ended_war") == 1, "a war ends every programme between them");

        // Places: a GDP of 100 gives two; the third is refused until one stops.
        var (w, m) = Fixture(6);
        var actor = m[1];
        Check(Start(w, actor, m[2], "presence").Done && Start(w, actor, m[3], "presence").Done, "two programmes in two countries");
        var third = Start(w, actor, m[4], "presence");
        Check(third.Refused == SwayRefusal.Places && third.Refusal(w).Contains("2"), "a third finds no place: GDP 100 gives two");
        actor.Gdp = 250f;
        Check(Start(w, actor, m[4], "presence").Done, "a larger economy (GDP 250) gives a third place");

        // Six powers above the floor: a seventh is refused; one under the floor with no programme gives way.
        var (v, p) = Fixture(9);
        for (var i = 1; i <= 6; i++) Put(v, p[0], p[i], 8f);
        var seventh = Start(v, p[7], p[0], "presence");
        Check(seventh.Refused == SwayRefusal.NoRoom && seventh.Refusal(v).Contains(p[0].DisplayName), "six powers with influence above 5: a seventh is refused (II.3.7)");
        ForeignSway.StakeOf(p[0], p[3].Id).Stake = 3f;
        Check(Start(v, p[7], p[0], "presence").Done && ForeignSway.StakeOf(p[0], p[3].Id) is null && p[0].SwayStakes.Count == 6,
            "with one under 5 and no programme there, the seventh takes its place");
    }

    private static void Outreach()
    {
        var (c, n) = Fixture(3);
        var command = new StartPublicOutreachCommand { IssuerId = n[1].Id, TargetId = n[0].Id, ActionId = "public_dialogue" };
        command.Apply(c);
        Check(command.Started && ForeignSway.StakeOf(n[0], n[1].Id) is { Stake: 6f }, "a public dialogue gives its sponsor 6 points there once (II.3.3)");
        var exchange = new StartPublicOutreachCommand { IssuerId = n[2].Id, TargetId = n[0].Id, ActionId = "cultural_exchange" };
        exchange.Apply(c);
        Check(exchange.Started && ForeignSway.StakeOf(n[0], n[2].Id) is { Stake: 4f }, "a cultural exchange 4");
    }

    private static void SwitchAndSaves()
    {
        // Off: nothing starts, and a stake with programmes moves as in step 9.
        var (c, n) = Fixture(3);
        var stake = Put(c, n[0], n[1], 20f);
        stake.Passive = 10f;
        Start(c, n[1], n[0], "presence");
        c.Defines.SwayProgrammesEnabled = false;
        var treasury = n[1].Treasury;
        Week(c, n[0]);
        Check(MathF.Abs(stake.Stake - (20f - .02f * 10f)) < 1e-5f && n[1].Treasury == treasury,
            "with the switch off a stake with a programme only decays as in step 9, and nothing is paid");
        Check(Start(c, n[2], n[0], "presence").Refused == SwayRefusal.Off, "and no programme starts");
        var dialogue = new StartPublicOutreachCommand { IssuerId = n[2].Id, TargetId = n[0].Id, ActionId = "public_dialogue" };
        dialogue.Apply(c);
        Check(dialogue.Started && ForeignSway.StakeOf(n[0], n[2].Id) is null, "a public campaign still runs, with no stake");

        // A world with programmes saved mid-run comes back bit for bit and runs on as one.
        var run = Mapped(51);
        run.TickDay();
        for (var d = 0; d < 45; d++) run.TickDay();
        var running = run.Nations.Where(x => x.SwayStakes is not null).SelectMany(x => x.SwayStakes).Count(s => s.Programmes != 0);
        Check(running > 10, $"a mapped world runs programmes after a month and a half ({running})");
        var bytes = SaveSystem.ExportNetworkSnapshot(run, "sway10");
        var back = SaveSystem.ImportNetworkSnapshot(bytes, "sway10").Campaign;
        back.AttachProvinceTopology(MapOnly());
        back.IsPaused = false;
        Check(CampaignFingerprint.Of(back) == CampaignFingerprint.Of(run), "saved with programmes running, it loads with the same fingerprint");
        for (var d = 0; d < 30; d++) { run.TickDay(); back.TickDay(); }
        Check(CampaignFingerprint.Of(back) == CampaignFingerprint.Of(run), "and thirty days on it is the unbroken run, programmes, payments and the computer's choices alike");

        // A save written with another order of kinds is read in today's order; a kind gone is dropped.
        var (s, m) = Fixture(3);
        var held = Put(s, m[0], m[1], 20f);
        held.Programmes = 0b101;                            // in the saved order: advisers (bit 0) and investment (bit 2)
        held.InvestmentWeeksLeft = 5;
        ForeignSway.AfterLoad(s, new[] { "advisers", "presence", "investment", "gone_kind" });
        Check(held.Programmes == (ForeignSwayCatalog.Programme("advisers").Bit | ForeignSwayCatalog.Programme("investment").Bit),
            "a save's bits are put where today's data has those kinds");
        held.Programmes = 0b1000;
        ForeignSway.AfterLoad(s, new[] { "advisers", "presence", "investment", "gone_kind" });
        Check(held.Programmes == 0 && held.InvestmentWeeksLeft == 0, "a kind the data no longer has is dropped");
    }

    // ---- parity -----------------------------------------------------------------------------------------

    private static void Refusals()
    {
        // Each refusal, asked as a player and as the computer: the same code and the same words.
        var (c, n) = Fixture(10);
        var player = n[1];
        var computer = n[2];
        void Same(Nation target, string kind, SwayAction action, SwayRefusal expected, string label)
        {
            var asPlayer = ForeignSway.Check(c, player.Id, target.Id, action, kind);
            player.IsHuman = true;
            var asHuman = ForeignSway.Check(c, player.Id, target.Id, action, kind);
            var words = ForeignSway.Refusal(c, player.Id, target.Id, action, kind);
            player.IsHuman = false;
            Check(asPlayer == expected && asHuman == expected && words == ForeignSway.Refusal(c, player.Id, target.Id, action, kind) &&
                  (expected == SwayRefusal.None) == (words.Length == 0),
                $"{label}: {expected} for the player and the computer alike ({words})");
        }
        Same(n[0], "presence", SwayAction.Start, SwayRefusal.None, "a programme that can start");
        Same(player, "presence", SwayAction.Start, SwayRefusal.NoCountry, "one's own country");
        Same(n[0], "no_such", SwayAction.Start, SwayRefusal.UnknownProgramme, "a kind not in the data");
        Same(n[0], "presence", SwayAction.Stop, SwayRefusal.NotRunning, "stopping what does not run");
        Same(n[0], "advisers", SwayAction.Start, SwayRefusal.Opinion, "advisers without the opinion");
        player.Treasury = 0f;
        Same(n[0], "investment", SwayAction.Start, SwayRefusal.Treasury, "an empty treasury");
        player.Treasury = 50f;
        player.PoliticalPoints = 0f;
        Same(n[0], "presence", SwayAction.Start, SwayRefusal.PoliticalCredit, "no political credit");
        player.PoliticalPoints = 20f;
        Start(c, player, n[3], "presence"); Start(c, player, n[4], "presence");
        Same(n[0], "presence", SwayAction.Start, SwayRefusal.Places, "no place left");
        Same(n[3], "presence", SwayAction.Start, SwayRefusal.Running, "a programme already running");
        ForeignSway.StakeOf(n[3], player.Id).BlockedUntilDay = c.ElapsedDays + 100;
        Stop(c, player, n[3], "presence");
        Same(n[3], "presence", SwayAction.Start, SwayRefusal.Barred, "a country that barred the power's programmes");
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = player.Id, DefenderId = n[5].Id, StartedDay = c.ElapsedDays });
        Same(n[5], "presence", SwayAction.Start, SwayRefusal.AtWar, "at war");
        c.Defines.SwayProgrammesEnabled = false;
        Same(n[0], "presence", SwayAction.Start, SwayRefusal.Off, "programmes switched off");
        Check(computer.Id != player.Id, "the refusal does not read who asks");
    }

    private static void BytesForBytes()
    {
        // The computer's month in one world; the same command, issued by a player through the queue,
        // in its twin: the two worlds are one, byte for byte.
        (Campaign C, Nation[] N) Twin()
        {
            var (c, n) = Fixture(8, seed: 23);
            for (var i = 2; i < 8; i++) AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, n[1].Id, n[i].Id), AgreementKind.TradeAgreement);
            foreach (var x in n) ForeignSway.Review(c, x, passive: true);
            for (var i = 2; i < 8; i++) n[i].Gdp = 20f + 5f * i;
            n[1].Gdp = 900f;
            n[1].Treasury = 500f;
            return (c, n);
        }
        var (computerWorld, cn) = Twin();
        var (playerWorld, pn) = Twin();
        Check(Bytes(computerWorld).AsSpan().SequenceEqual(Bytes(playerWorld)),
            "the twins start as one world");
        var before = Snapshot(computerWorld);
        ForeignSway.AiMonth(computerWorld, cn[1]);
        var chosen = Changed(before, Snapshot(computerWorld));
        Check(chosen.Count == 1, $"the computer's month starts one programme ({string.Join(", ", chosen.Select(x => $"{x.Target}:{x.Kind}"))})");
        var (target, kind) = chosen[0];

        pn[1].IsHuman = true;
        playerWorld.HumanSeats.Add(pn[1].Id);
        var command = new SwayCommand { IssuerId = pn[1].Id, TargetId = target, Action = SwayAction.Start, Programme = kind };
        playerWorld.Commands.Enqueue(command);
        playerWorld.Commands.ApplyAll(playerWorld);
        pn[1].IsHuman = false;
        playerWorld.HumanSeats.Clear();
        Check(command.Done, $"the player's command through the queue starts {kind} in {target}");
        var a = Bytes(computerWorld);
        var b = Bytes(playerWorld);
        if (!a.AsSpan().SequenceEqual(b))
        {
            var at = 0;
            while (at < Math.Min(a.Length, b.Length) && a[at] == b[at]) at++;
            var from = Math.Max(0, at - 300);
            Console.WriteLine($"DIFF at {at} of {a.Length}/{b.Length}: COMPUTER {System.Text.Encoding.UTF8.GetString(a, from, Math.Min(500, a.Length - from))} PLAYER {System.Text.Encoding.UTF8.GetString(b, from, Math.Min(500, b.Length - from))}");
        }
        Check(a.Length > 10_000 && a.AsSpan().SequenceEqual(b) && CampaignFingerprint.Of(computerWorld) == CampaignFingerprint.Of(playerWorld),
            $"the player's command and the computer's leave the world byte for byte the same (the save, {a.Length} bytes)");

        // And a stop, the same way.
        computerWorld.NationById(cn[1].Id).IsHuman = false;
        new SwayCommand { IssuerId = cn[1].Id, TargetId = target, Action = SwayAction.Stop, Programme = kind }.Apply(computerWorld);
        pn[1].IsHuman = true;
        playerWorld.Commands.Enqueue(new SwayCommand { IssuerId = pn[1].Id, TargetId = target, Action = SwayAction.Stop, Programme = kind });
        playerWorld.Commands.ApplyAll(playerWorld);
        pn[1].IsHuman = false;
        Check(Bytes(computerWorld).AsSpan().SequenceEqual(Bytes(playerWorld)),
            "a stop too");
    }

    /// <summary>The whole campaign as a save writes it (SaveSystem.CampaignSave), uncompressed: the bytes compared.</summary>
    private static byte[] Bytes(Campaign c)
    {
        var payload = SaveSystem.CampaignSave.Capture(c, "parity");
        SaveStringTable.Use(payload.StringTable);
        var options = (System.Text.Json.JsonSerializerOptions)typeof(SaveSystem)
            .GetField("JsonOptions", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, options);
    }

    private static Dictionary<(int Target, int Actor), int> Snapshot(Campaign c)
    {
        var map = new Dictionary<(int, int), int>();
        foreach (var n in c.Nations)
            if (n.SwayStakes is { } stakes)
                foreach (var s in stakes) map[(n.Id, s.Actor)] = s.Programmes;
        return map;
    }

    private static List<(int Target, string Kind)> Changed(Dictionary<(int Target, int Actor), int> before, Dictionary<(int Target, int Actor), int> after)
    {
        var changes = new List<(int, string)>();
        foreach (var (key, mask) in after)
        {
            var was = before.GetValueOrDefault(key);
            var added = mask & ~was;
            for (var bit = 0; bit < 31; bit++)
                if ((added & (1 << bit)) != 0) changes.Add((key.Target, ForeignSwayCatalog.ProgrammeAt(bit).Id));
        }
        return changes;
    }

    // ---- the computer ---------------------------------------------------------------------------------

    /// <summary>
    /// A small world where one power, of the given character, trades with five smaller countries
    /// (trade agreements) and is allied to one of them, n[7], where every kind may run.
    /// </summary>
    private static (Campaign C, Nation[] N) Market(string character, int seed = 31)
    {
        var (c, n) = Fixture(8, seed);
        AiStrategyCatalog.Load($$"""{ "country_profiles": { "{{n[1].Tag}}": "{{character}}" } }""", null);
        n[1].Gdp = 900f;
        n[1].Treasury = 500f;
        n[1].PoliticalPoints = 100f;
        for (var i = 3; i < 8; i++)
        {
            n[i].Gdp = 20f + 5f * i;
            AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, n[1].Id, n[i].Id), AgreementKind.TradeAgreement);
        }
        CampaignDiplomacy.Get(c, n[1].Id, n[7].Id).Stance = DiplomaticStance.Allied;
        foreach (var x in n) ForeignSway.Review(c, x, passive: true);
        return (c, n);
    }

    private static Dictionary<string, int> Months(Campaign c, Nation actor, int months)
    {
        for (var m = 0; m < months; m++)
        {
            SetDay(c, c.ElapsedDays + 30);
            ForeignSway.AiMonth(c, actor);
        }
        var kinds = new Dictionary<string, int>();
        foreach (var p in ForeignSwayCatalog.Programmes) kinds[p.Id] = c.SwayCounters.StartedByComputer[p.Index];
        return kinds;
    }

    /// <summary>The kind a power of this character starts first in its ally, where every kind may run.</summary>
    private static string FirstInAlly(string character)
    {
        var (c, n) = Fixture(4, seed: 33);
        AiStrategyCatalog.Load($$"""{ "country_profiles": { "{{n[1].Tag}}": "{{character}}" } }""", null);
        n[1].Gdp = 900f; n[1].Treasury = 500f; n[1].PoliticalPoints = 100f;
        n[2].Gdp = 40f;
        AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, n[1].Id, n[2].Id), AgreementKind.TradeAgreement);
        CampaignDiplomacy.Get(c, n[1].Id, n[2].Id).Stance = DiplomaticStance.Allied;
        foreach (var x in n) ForeignSway.Review(c, x, passive: true);
        ForeignSway.AiMonth(c, n[1]);
        var stake = ForeignSway.StakeOf(n[2], n[1].Id);
        return stake is { Programmes: not 0 } ? ForeignSwayCatalog.ProgrammeAt(System.Numerics.BitOperations.TrailingZeroCount((uint)stake.Programmes)).Id : "none";
    }

    private static void Characters()
    {
        try
        {
            // The same ally, where culture, investment and advisers may all run: the character chooses.
            var first = new[] { "default", "trading_state", "irredentist", "expeditionary", "isolated" }
                .ToDictionary(x => x, FirstInAlly);
            Console.WriteLine($"INFO sway programmes: the first programme in an ally by character - {string.Join(", ", first.Select(x => $"{x.Key} {x.Value}"))}");
            Check(first["trading_state"] == "investment" && first["irredentist"] == "presence" && first["expeditionary"] == "advisers",
                "in the same ally a trading state lends, an irredentist speaks to the people, an expeditionary power sends advisers");
            Check(first.Values.Distinct().Count() >= 3, "three characters, three different first choices");

            var (plain, pn) = Market("default");
            var ordinary = Months(plain, pn[1], 4);
            Console.WriteLine($"INFO sway programmes: four months of a default power with four places - {Show(ordinary)}");
            Check(ordinary.Values.Sum() == 4, "a power with places and money starts one programme a month");
            Check(ordinary.Values.Count(v => v > 0) >= 2, "and mixes the kinds as it goes (SwayAiKindSpread)");
            AiStrategyCatalog.Load("""{ "profiles": { "sway_hermit": { "sway_appetite": 0 } } }""", null);
            var (hermit, hn) = Market("sway_hermit");
            var none = Months(hermit, hn[1], 4);
            Check(none.Values.Sum() == 0 && hn[1].Outreach.Count == 0, "a character with no appetite abroad starts nothing");
        }
        finally { AiStrategyCatalog.ResetCatalog(); }
    }

    private static string Show(Dictionary<string, int> kinds) => string.Join(" ", kinds.Select(k => $"{k.Key} {k.Value}"));

    private static void Candidates()
    {
        var (c, n) = Fixture(30);
        var actor = n[1];
        actor.Gdp = 3000f;
        for (var i = 2; i < 30; i++) AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, actor.Id, n[i].Id), AgreementKind.TradeAgreement);
        foreach (var x in n) ForeignSway.Review(c, x, passive: true);
        var list = new List<(int Id, float Value)>();
        ForeignSway.Gather(c, actor, ForeignSway.Held(c).Of(actor.Id), list, 1f);
        Check(ForeignSway.Held(c).Of(actor.Id).Count >= 20 && list.Count == 12 && list.All(x => x.Id != actor.Id) &&
              list.Select(x => x.Id).Distinct().Count() == 12,
            $"of {ForeignSway.Held(c).Of(actor.Id).Count} countries it holds a stake in, at most 12 are weighed, each once, never itself");
        n[5].SubjectType = "satellite"; n[5].OverlordId = actor.Id;
        ForeignSway.Gather(c, actor, ForeignSway.Held(c).Of(actor.Id), list, 1f);
        Check(list[0].Id == n[5].Id && MathF.Abs(list[0].Value - 1.5f * (1f + actor.TradeDependenceOn(n[5].Id))) < 1e-5f,
            "its own subject is worth 1.5 and comes first");
        var again = new List<(int Id, float Value)>();
        ForeignSway.Held(c).Of(actor.Id).Reverse();
        ForeignSway.Held(c).Of(actor.Id).Sort();
        ForeignSway.Gather(c, actor, ForeignSway.Held(c).Of(actor.Id), again, 1f);
        Check(list.SequenceEqual(again), "the same lists give the same candidates in the same order");
    }

    private static void Stopping()
    {
        var (c, n) = Market("default");
        var actor = n[1];
        Months(c, actor, 1);
        // The rule is for a weekly programme: an investment ends by itself after its 12 weeks and is never
        // stopped. The computer's first one if it is weekly, or else culture and media where its first runs,
        // started by the same command.
        var weekly = ForeignSwayCatalog.Programme("presence").Bit | ForeignSwayCatalog.Programme("advisers").Bit;
        var target = c.Nations.FirstOrDefault(x => ForeignSway.StakeOf(x, actor.Id) is { } s && (s.Programmes & weekly) != 0);
        if (target is null)
        {
            target = c.Nations.First(x => ForeignSway.StakeOf(x, actor.Id) is { Programmes: not 0 });
            var start = new SwayCommand { IssuerId = actor.Id, TargetId = target.Id, Action = SwayAction.Start, Programme = "presence" };
            start.Apply(c);
            Check(start.Done, $"culture and media starts beside the computer's first programme ({start.Refused})");
        }
        var stake = ForeignSway.StakeOf(target, actor.Id);
        stake.Stake = 10f;
        var stops = c.SwayCounters.StoppedByComputer;
        SetDay(c, stake.ProgrammesSinceDay + 150);
        ForeignSway.AiMonth(c, actor);
        Check(c.SwayCounters.StoppedByComputer == stops, "under 15 for five months it is kept");
        // What ran there before: the computer may have laid an investment there in the meantime, which runs on;
        // nothing is started in that country the month of the stop, so the stopped kind does not come back.
        var weeklyBefore = stake.Programmes & weekly;
        SetDay(c, stake.ProgrammesSinceDay + 190);
        ForeignSway.AiMonth(c, actor);
        Check(c.SwayCounters.StoppedByComputer > stops && weeklyBefore != 0 && (stake.Programmes & weeklyBefore) == 0,
            $"a programme that has held the stake under 15 for half a year is stopped (kinds there {weeklyBefore} -> {stake.Programmes})");
        var (w, m) = Market("default", seed: 32);
        Months(w, m[1], 1);
        var held = w.Nations.First(x => ForeignSway.StakeOf(x, m[1].Id) is { Programmes: not 0 });
        held.Gdp = 1e7f;                                      // the programme there now costs far beyond the budget
        var before = w.SwayCounters.StoppedByComputer;
        SetDay(w, w.ElapsedDays + 30);
        ForeignSway.AiMonth(w, m[1]);
        Check(w.SwayCounters.StoppedByComputer > before, "one it can no longer afford is stopped too");
    }

    private static void PublicCampaign()
    {
        try
        {
            ForeignSwayCatalog.Merge("""{ "slots": { "by_gdp": [ [0, 1] ] } }""");
            var (c, n) = Market("default");
            var actor = n[1];
            Months(c, actor, 1);
            Check(ForeignSway.ProgrammesRun(c, actor.Id) == 1 && c.SwayCounters.OutreachByComputer == 0, "one place, one programme");
            // Doing well, so the computer keeps it all the while.
            c.Nations.Select(x => ForeignSway.StakeOf(x, actor.Id)).First(x => x is { Programmes: not 0 }).Stake = 30f;
            SetDay(c, c.ElapsedDays + 30);
            ForeignSway.AiMonth(c, actor);
            Check(c.SwayCounters.OutreachByComputer == 1 && actor.Outreach.Values.Count(o => o.Active) == 1,
                "no place left: a public campaign instead, the player's own command (II.5)");
            SetDay(c, c.ElapsedDays + 30);
            ForeignSway.AiMonth(c, actor);
            Check(c.SwayCounters.OutreachByComputer == 1, "one at a time");
            foreach (var done in actor.Outreach.Values) done.ProgressDays = done.DurationDays;   // the campaign has run its course
            SetDay(c, c.ElapsedDays + 30);
            ForeignSway.AiMonth(c, actor);
            Check(c.SwayCounters.OutreachByComputer == 1, "the last one over, the next waits half a year from its beginning");
            SetDay(c, c.ElapsedDays + 120);
            ForeignSway.AiMonth(c, actor);
            Check(c.SwayCounters.OutreachByComputer == 2, "and then comes, in another country while the first is in its cooldown");
        }
        finally { ForeignSwayCatalog.ResetCatalog(); }
    }

    private static void MappedWorld()
    {
        var c = Mapped(52);
        c.IsPaused = false;
        SimProfiler.Reset();
        for (var d = 0; d < 120; d++) c.TickDay();
        var counters = c.SwayCounters;
        var kinds = ForeignSwayCatalog.Programmes.Select(p => (p.Id, counters.StartedByComputer[p.Index])).ToList();
        var running = c.Nations.Where(x => x.SwayStakes is not null).SelectMany(x => x.SwayStakes).Where(s => s.Programmes != 0).ToList();
        var powers = running.Select(s => s.Actor).Distinct().Count();
        Console.WriteLine($"INFO sway programmes: 120 days of a mapped world - started {string.Join(" ", kinds.Select(k => $"{k.Id} {k.Item2}"))}; " +
                          $"{running.Count} stakes with programmes held by {powers} powers; stopped {counters.StoppedByComputer}; public campaigns {counters.OutreachByComputer}");
        // The kinds through a party (step 11) need presence or a network first; --sway-seam-caps-only and SimBench --sway measure them.
        Check(kinds.Where(k => !ForeignSwayCatalog.Programme(k.Id).BacksParty).All(k => k.Item2 > 0) && powers >= 40,
            "on a mapped world every kind of step 10 is started and at least 40 powers run programmes");
        var line = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway");
        foreach (var part in SimProfiler.All.Where(s => s.Name.Contains("sway:")))
            Console.WriteLine($"INFO sway programmes: profile {part.Name.Trim()} {part.TotalMilliseconds / 120.0:0.0000} ms a day");
        Console.WriteLine($"INFO sway programmes: the ForeignSway line over 120 days: {line?.TotalMilliseconds / 120.0:0.0000} ms and {line?.AllocatedBytes / 120.0:0} bytes a day");

        // No steady garbage. The week of a country whose programmes are paid and grown, and the month of
        // a computer that weighs its candidates and finds nothing to do, allocate nothing once the
        // images they touch exist; only a command allocates, and only what it makes.
        int Events() => counters.StartedByKind.Sum() + counters.Stopped + counters.OutreachByComputer + counters.EndedUnpaid + counters.EndedAtWar +
                        counters.Exposed + counters.PartyGone + counters.PartyBanned;
        var targets = c.Nations.Where(x => x.SwayStakes?.Any(s => s.Programmes != 0) == true).Take(40).ToList();
        foreach (var t in targets) ForeignSway.Review(c, t, passive: false);
        long reviewBytes = 0;
        var reviewed = 0;
        foreach (var t in targets)
        {
            var events = Events();
            var before = GC.GetAllocatedBytesForCurrentThread();
            ForeignSway.Review(c, t, passive: false);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (Events() != events) continue;
            reviewBytes += bytes;
            reviewed++;
        }
        Check(reviewed >= 20 && reviewBytes == 0, $"the week of {reviewed} countries with programmes paid and grown allocates {reviewBytes} bytes");
        var actors = c.Nations.Where(x => ForeignSway.IsCountry(c, x) && !c.IsHumanControlled(x)).Take(120).ToList();
        foreach (var x in actors) ForeignSway.AiMonth(c, x);
        long monthBytes = 0;
        var idle = 0;
        foreach (var x in actors)
        {
            var events = Events();
            var before = GC.GetAllocatedBytesForCurrentThread();
            ForeignSway.AiMonth(c, x);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (Events() != events) continue;
            monthBytes += bytes;
            idle++;
        }
        Check(idle >= 40 && monthBytes == 0, $"the month of {idle} computers that weigh up to 12 countries and start nothing allocates {monthBytes} bytes");
        // Step 12: the computer's influence asks and a month's passive review with the leverages, idle, allocate nothing either.
        foreach (var x in actors) InfluenceAsks.AiMonth(c, x);
        long askBytes = 0;
        var askIdle = 0;
        foreach (var x in actors)
        {
            var asks = counters.Asks.Count;
            var events = Events();
            var before = GC.GetAllocatedBytesForCurrentThread();
            InfluenceAsks.AiMonth(c, x);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (counters.Asks.Count != asks || Events() != events) continue;
            askBytes += bytes;
            askIdle++;
        }
        ForeignSway.PrepareReviews(c);
        foreach (var t in targets) ForeignSway.Review(c, t, passive: true);
        long passiveBytes = 0;
        var passiveIdle = 0;
        foreach (var t in targets)
        {
            var events = Events();
            var before = GC.GetAllocatedBytesForCurrentThread();
            ForeignSway.Review(c, t, passive: true);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (Events() != events) continue;
            passiveBytes += bytes;
            passiveIdle++;
        }
        Console.WriteLine($"INFO sway programmes: idle asks' month {askBytes} bytes over {askIdle} computers, passive reviews {passiveBytes} bytes over {passiveIdle} countries");
        Check(askIdle >= 40 && askBytes == 0, $"the asks' month of {askIdle} computers that put none allocates {askBytes} bytes");

        // A still world, the pass alone, for the record: what a day allocates with and without a command.
        var d1 = c.ElapsedDays;
        var quiet = new List<long>();
        var busy = new List<(long Bytes, int Events)>();
        for (var d = 1; d <= 90; d++)
        {
            SetDay(c, d1 + d);
            var events = Events();
            var before = GC.GetAllocatedBytesForCurrentThread();
            ForeignSway.Tick(c);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (Events() == events) quiet.Add(bytes); else busy.Add((bytes, Events() - events));
        }
        quiet.Sort();
        var perEvent = busy.Count == 0 ? 0 : busy.Sum(x => x.Bytes) / (double)busy.Sum(x => x.Events);
        Console.WriteLine($"INFO sway programmes: still world, 90 days of the pass: {quiet.Count} without a command (median {(quiet.Count == 0 ? 0 : quiet[quiet.Count / 2])} bytes, most {quiet.LastOrDefault()}), " +
                          $"{busy.Count} with {busy.Sum(x => x.Events)} commands ({perEvent:0} bytes a command, the stakes, campaigns and chronicle lines they make)");
        Check(quiet.Count == 0 || quiet[quiet.Count / 2] <= 256, "a day without a command allocates no more than the pass's own enumerator");
        Check(perEvent <= 2048, "a command allocates only what it makes");
    }

    // ---- helpers ------------------------------------------------------------------------------------------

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

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);
}
