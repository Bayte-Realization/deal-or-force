using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// Four peaceful roads into another country, for the player as for the computer (the owner, 7 December
/// 2026: whatever the bot can do the player can, and back, by the same rules). A union of one people, a
/// merger of two splinters, an offer to join somebody's union and a request to be taken under somebody's
/// wing: each is refused when the rules say no, answered at once by a government nobody plays - yes or
/// no, and a no is remembered - and put on the desk of a country somebody plays, whose yes concludes it
/// and keeps the person in the game. The two commands that used to merge two countries on the spot
/// (CultureUnionCommand, ConsolidateSplintersCommand) now only propose. A player's subject is never
/// taken into its overlord without the player's own yes.
/// </summary>
public static class PeacefulUnionPlayerTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL peaceful union player: " + text);
        _passed++;
        Console.WriteLine("PASS peaceful union player: " + text);
    }

    [TestSuite("--peaceful-union-player-only", Order = 2915, IncludeInDefaultRun = true,
        Description = "Culture union, splinter merger, accession offer and a request to be a subject: the player's and the computer's, by the same rules")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            CultureUnionAnswers();
            CultureUnionOnAPlayersDesk();
            CultureUnionComputerAsksAPlayer();
            SplinterMergerAnswers();
            SplinterMergerOnAPlayersDesk();
            AccessionOffered();
            InheritedResearch();
            SubjectionRequested();
            PlayerSubjectKeepsItsCountry();
        }
        finally
        {
            Loc.Language = language;
            FormableNations.ResetCatalog();
        }
        Console.WriteLine("peaceful union player: " + _passed + " checks");
    }

    // ------------------------------------------------------------------ the world

    sealed record Country(string Tag, string Culture, long Population, int Parent = -1, float Stability = 0.7f, float Gdp = 10f);

    /// <summary>
    /// A row of one-province regions, region r + 1 owned by the country at <paramref name="owners"/>[r].
    /// A country with a parent seceded from it: born in play, as splinters are.
    /// </summary>
    static Campaign World(Country[] countries, int[] owners, int day = 400)
    {
        var c = new Campaign(20261207) { ScenarioId = "peaceful_union_player" };
        foreach (var k in countries)
        {
            c.AddNation(new Nation
            {
                Tag = k.Tag, Name = k.Tag, MapIndex = c.Nations.Count + 1, Population = k.Population,
                Gdp = k.Gdp, Treasury = k.Gdp, Stability = k.Stability, WarSupport = 0.5f,
                Government = "presidential_republic", Ideology = "liberalism"
            });
            DemographyCatalog.Declare(k.Tag, new[] { k.Culture });
        }
        for (var i = 0; i < countries.Length; i++)
            if (countries[i].Parent >= 0) c.Nations[i].SecededFromId = countries[i].Parent;

        const int height = 3;
        var width = owners.Length + 2;
        var states = new ushort[width * height];
        var control = new ushort[states.Length];
        for (var r = 0; r < owners.Length; r++)
        {
            var owner = c.Nations[owners[r]];
            var cell = width + r + 1;
            states[cell] = (ushort)(r + 1);
            control[cell] = (ushort)owner.MapIndex;
            var regions = owners.Count(o => o == owners[r]);
            var people = owner.Population / regions;
            c.States.Add(new ScenarioState
            {
                MapIndex = r + 1, Id = "pu_region_" + (r + 1), Name = "Region " + (r + 1),
                NationId = owner.Tag, NationMapIndex = owner.MapIndex, Population = people,
                PopulationGroups = { new PopulationGroup { Culture = countries[owners[r]].Culture, Size = people } }
            });
        }
        c.InvalidateStateIndex();
        var topology = ProvinceTopology.Build(states, control, width, height, _ => false);
        c.AttachProvinceTopology(topology);
        for (var p = 1; p <= topology.ProvinceCount; p++)
            c.SetProvinceController(p, topology.ProvinceToNation[p]);
        foreach (var nation in c.Nations)
        {
            var home = c.States.FirstOrDefault(s => s.NationMapIndex == nation.MapIndex);
            if (home is null) continue;
            nation.CapitalStateMapIndex = home.MapIndex;
            nation.CapitalProvinceId = Province(c, home.MapIndex);
        }
        Day(c, day);
        return c;
    }

    static int Province(Campaign c, int region) =>
        Enumerable.Range(1, c.ProvinceMap.ProvinceCount).First(p => c.ProvinceMap.ProvinceToState[p] == region);

    static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    static void Opinion(Campaign c, Nation a, Nation b, float value) => CampaignDiplomacy.Get(c, a.Id, b.Id).Opinion = value;

    static int OwnerOf(Campaign c, int region) => c.States.First(s => s.MapIndex == region).NationMapIndex;

    static PendingCampaignEvent[] Desk(Campaign c, Nation n, Func<CampaignEventOption, bool> kind) =>
        c.PendingEvents.Where(e => e.NationId == n.Id && e.Options.Any(kind)).ToArray();

    /// <summary>The person sat at <paramref name="from"/> now sits at <paramref name="to"/>, and nowhere else.</summary>
    static bool SeatMoved(Campaign c, Nation from, Nation to) =>
        c.HumanSeats.Count == 1 && c.HumanSeats[0] == to.Id && c.Player == to && to.IsHuman && to.IsPlayer &&
        !from.IsHuman && !from.IsPlayer;

    // ------------------------------------------------------------------ a union of one people

    /// <summary>Two Germans and a Japanese neighbour: the Germans' smaller state was born in play.</summary>
    static Campaign KinWorld(out Nation large, out Nation small, out Nation foreign)
    {
        var c = World(new[]
        {
            new Country("PUA", "german", 3_000_000),
            new Country("PUB", "german", 1_000_000, Parent: 0),
            new Country("PUC", "japanese", 1_000_000, Parent: 0)
        }, new[] { 0, 0, 1, 2 });
        large = c.Nations[0]; small = c.Nations[1]; foreign = c.Nations[2];
        return c;
    }

    static void CultureUnionAnswers()
    {
        var c = KinWorld(out var large, out var small, out var foreign);
        Opinion(c, foreign, small, 60f);
        var refused = CultureUnion.Propose(c, foreign, small, out var why);
        Check(refused == UnionAnswer.Refused && why == Loc.Get("A union of peoples needs peoples that are the same.") &&
              !c.Fallen.Contains(small.Id), "culture union: two different peoples are refused before anybody is asked");

        // The command used to unite the two on the spot, with nobody's consent.
        Opinion(c, large, small, 5f);
        var command = new CultureUnionCommand { IssuerId = large.Id, PartnerId = small.Id };
        command.Apply(c);
        Check(command.Answer == UnionAnswer.Declined && !command.Changed && !c.Fallen.Contains(small.Id) && OwnerOf(c, 3) == small.MapIndex,
            "culture union: the old command no longer unites a country that does not consent (relations +5, it wants +20)");
        Check(small.DecisionAvailableDay.GetValueOrDefault(CultureUnion.CooldownKey(large.Id)) == c.ElapsedDays + CultureUnion.DeclineDays,
            "culture union: a computer's no is remembered for 180 days");
        var again = CultureUnion.Propose(c, large, small, out why);
        Check(again == UnionAnswer.Refused && why == Loc.Get("This country declined recently; give it time."),
            "culture union: and asking again inside them is refused with that reason");

        Check(CultureUnion.Consents(c, small, large),
            "culture union: the larger country gives nothing up and says yes to any union the rules allow");
        Check(!CultureUnion.Consents(c, large, small), "culture union: a country that said no does not consent while it remembers");
        small.DecisionAvailableDay.Remove(CultureUnion.CooldownKey(large.Id));
        small.Stability = 0.32f;
        Check(CultureUnion.Consents(c, large, small),
            "culture union: a failing smaller country signs at mere neutrality when the kin state is steady (the computer's rule)");

        c = KinWorld(out large, out small, out _);
        Opinion(c, large, small, 30f);
        var smallPeople = small.Population;
        var accepted = CultureUnion.Propose(c, large, small, out why);
        Check(accepted == UnionAnswer.Accepted && c.Fallen.Contains(small.Id) && OwnerOf(c, 3) == large.MapIndex &&
              large.Population >= 3_000_000 + smallPeople - 1,
            "culture union: at +30 a computer's smaller kin signs at once and joins whole: " + why);
    }

    static void CultureUnionOnAPlayersDesk()
    {
        var c = KinWorld(out var large, out var small, out _);
        c.ConfigureSinglePlayer(small.Id);
        Opinion(c, large, small, 5f);
        var asked = CultureUnion.Propose(c, large, small, out _);
        var desk = Desk(c, small, o => o.CultureUnionFounderId == large.Id);
        Check(asked == UnionAnswer.Asked && desk.Length == 1 && !c.Fallen.Contains(small.Id),
            "culture union: a player's country is asked, whatever the computer would have answered for it");
        Check(!EventSystem.IsCabinetBusiness(desk[0]), "culture union: the proposal stays on the player's own desk, never the cabinet's");
        Check(CultureUnion.Propose(c, large, small, out _) == UnionAnswer.Refused && Desk(c, small, o => o.CultureUnionFounderId >= 0).Length == 1,
            "culture union: the same proposal is not put twice while it waits");
        c.SetFeature("public_debt", true);
        large.PublicDebt = 2f;
        small.PublicDebt = 1.5f;
        small.DebtArrears = .125f;
        small.PaymentArrears = .25f;
        EventSystem.Resolve(c, desk[0], 0);
        Check(c.Fallen.Contains(small.Id) && OwnerOf(c, 3) == large.MapIndex, "culture union: the player's yes unites the two");
        Check(large.PublicDebt == 3.5f && large.DebtArrears == .125f && large.PaymentArrears == .25f &&
              small.PublicDebt == 0f && small.DebtArrears == 0f && small.PaymentArrears == 0f,
            "culture union: the successor assumes the debt before the other seat retires");
        Check(SeatMoved(c, small, large), "culture union: and the person plays on as the united country");

        c = KinWorld(out large, out small, out _);
        c.ConfigureSinglePlayer(small.Id);
        CultureUnion.Propose(c, large, small, out _);
        EventSystem.Resolve(c, Desk(c, small, o => o.CultureUnionFounderId == large.Id)[0], 1);
        Check(!c.Fallen.Contains(small.Id) && c.Player == small && OwnerOf(c, 3) == small.MapIndex,
            "culture union: a player's no leaves both countries as they were");
    }

    static void CultureUnionComputerAsksAPlayer()
    {
        var c = KinWorld(out var large, out var small, out _);
        c.ConfigureSinglePlayer(small.Id);
        Opinion(c, large, small, 30f);
        var review = c.Defines.CultureUnionReviewDays;
        var first = (c.Defines.CultureUnionEarliestDay / review + 1) * review;
        Day(c, first);
        CultureUnion.Tick(c);
        Check(Desk(c, small, o => o.CultureUnionFounderId == large.Id).Length == 1 && !c.Fallen.Contains(small.Id),
            "culture union: the computer proposes to a player's kin state born in play, on the player's desk");
        Check(small.DecisionAvailableDay.GetValueOrDefault(CultureUnion.OfferKey(large.Id)) == first + CultureUnion.PlayerOfferDays,
            "culture union: and remembers it for a year");
        c.PendingEvents.Clear();
        Day(c, first + review);
        CultureUnion.Tick(c);
        Check(c.PendingEvents.Count == 0, "culture union: a month later the same country does not ask the same person again");

        // Nobody plays: the computer's own pair, by the computer's own rule, as it always was.
        c = KinWorld(out large, out small, out _);
        c.ObserverMode = true;
        Opinion(c, large, small, 30f);
        Day(c, first);
        CultureUnion.Tick(c);
        Check(c.Fallen.Contains(small.Id) && c.PendingEvents.Count == 0,
            "culture union: in a world nobody plays the review unites a willing pair at once and asks nobody");
    }

    // ------------------------------------------------------------------ a merger of splinters

    /// <summary>
    /// Splinters of a Greek parent: two German ones side by side (the first is nation 0), a Japanese one
    /// beside them and a German one beyond the parent's second region.
    /// </summary>
    static Campaign SplinterWorld(out Nation founder, out Nation partner, out Nation foreign, out Nation far)
    {
        var c = World(new[]
        {
            new Country("PUA", "german", 2_000_000, Parent: 4),
            new Country("PUB", "german", 1_000_000, Parent: 4),
            new Country("PUC", "japanese", 1_000_000, Parent: 4),
            new Country("PUD", "german", 1_000_000, Parent: 4),
            new Country("PUP", "greek", 20_000_000, Gdp: 100f)
        }, new[] { 4, 0, 1, 2, 4, 3 });
        founder = c.Nations[0]; partner = c.Nations[1]; foreign = c.Nations[2]; far = c.Nations[3];
        return c;
    }

    static void SplinterMergerAnswers()
    {
        var c = SplinterWorld(out var founder, out var partner, out var foreign, out var far);
        Check(Consolidation.IsSplinterOrShard(c, founder) && Consolidation.IsSplinterOrShard(c, partner),
            "splinter merger: the fixture's states are splinters");
        Check(Consolidation.Propose(c, partner, foreign, out var why) == UnionAnswer.Refused &&
              why == Loc.Get("A merger needs kindred peoples."), "splinter merger: a foreign people is refused: " + why);
        Check(Consolidation.Propose(c, founder, far, out why) == UnionAnswer.Refused &&
              why == Loc.Get("The two states must be neighbours."), "splinter merger: so is a state that is not a neighbour");
        Check(Consolidation.Propose(c, partner, c.Nations[4], out why) == UnionAnswer.Refused,
            "splinter merger: and a nation of the starting world, which is no splinter");

        Opinion(c, founder, partner, -40f);
        Check(Consolidation.ShardWillingness(c, founder, partner) < c.Defines.ShardConsolidationAcceptance,
            "splinter merger: at -40 the partner is not willing");
        var command = new ConsolidateSplintersCommand { IssuerId = founder.Id, PartnerId = partner.Id };
        command.Apply(c);
        Check(command.Answer == UnionAnswer.Declined && !c.Fallen.Contains(partner.Id) && OwnerOf(c, 3) == partner.MapIndex,
            "splinter merger: the old command no longer merges a state that does not consent");
        Check(partner.DecisionAvailableDay.GetValueOrDefault(Consolidation.ShardOfferKey(founder.Id, partner.Id)) == c.ElapsedDays + Consolidation.ShardOfferDays,
            "splinter merger: the computer's no is remembered for 60 days");
        Check(Consolidation.Propose(c, founder, partner, out why) == UnionAnswer.Refused &&
              why == Loc.Get("This state was asked recently; give it time."), "splinter merger: and asking again inside them is refused");

        c = SplinterWorld(out founder, out partner, out _, out _);
        Opinion(c, founder, partner, 50f);
        Check(Consolidation.Propose(c, founder, partner, out why) == UnionAnswer.Accepted && c.Fallen.Contains(partner.Id) &&
              OwnerOf(c, 3) == founder.MapIndex, "splinter merger: a willing computer's splinter merges at once: " + why);
    }

    static void SplinterMergerOnAPlayersDesk()
    {
        var c = SplinterWorld(out var founder, out var partner, out _, out _);
        c.ConfigureSinglePlayer(partner.Id);
        Opinion(c, founder, partner, -40f);
        Check(founder.Id == 0, "splinter merger: the proposing state is nation 0");
        Check(Consolidation.Propose(c, founder, partner, out _) == UnionAnswer.Asked && !c.Fallen.Contains(partner.Id),
            "splinter merger: a player's splinter is asked, whatever the computer would have answered for it");
        var desk = Desk(c, partner, o => o.ShardConsolidateFounderId == founder.Id);
        Check(desk.Length == 1 && desk[0].Title == Loc.Format("Unification Proposal from {0}", founder.DisplayName),
            "splinter merger: it is the proposal the computer's own review sends");
        Check(!EventSystem.IsCabinetBusiness(desk[0]),
            "splinter merger: a proposal from nation 0 stays on the player's desk (the cabinet once took it for small business)");
        EventSystem.Resolve(c, desk[0], 0);
        Check(c.Fallen.Contains(partner.Id) && OwnerOf(c, 3) == founder.MapIndex,
            "splinter merger: the player's yes merges the two, nation 0 included");
        Check(SeatMoved(c, partner, founder), "splinter merger: and the person plays on as the merged state");

        // An answer a month late finds the world changed: a war since then ends it as surely as a no.
        c = SplinterWorld(out founder, out partner, out _, out _);
        c.ConfigureSinglePlayer(partner.Id);
        Consolidation.Propose(c, founder, partner, out _);
        desk = Desk(c, partner, o => o.ShardConsolidateFounderId == founder.Id);
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = c.Nations[4].Id, DefenderId = founder.Id, StartedDay = c.ElapsedDays });
        c.MarkWarsChanged();
        EventSystem.Resolve(c, desk[0], 0);
        Check(!c.Fallen.Contains(partner.Id) && c.Player == partner,
            "splinter merger: a yes is checked again, and a war since the proposal stops the merger");
    }

    // ------------------------------------------------------------------ an offer to join a union

    const string Union = "pu_accession_union";

    /// <summary>A German founder and a German partner holding the union's ground, and a Japanese state outside it.</summary>
    static Campaign UnionWorld(out Nation founder, out Nation partner, out Nation outsider, out FormableNation definition)
    {
        var c = World(new[]
        {
            new Country("PUF", "german", 5_000_000, Gdp: 50f),
            new Country("PUQ", "german", 1_000_000),
            new Country("PUR", "japanese", 1_000_000)
        }, new[] { 0, 0, 1, 2 });
        founder = c.Nations[0]; partner = c.Nations[1]; outsider = c.Nations[2];
        var land = new[] { Province(c, 1), Province(c, 2), Province(c, 3) };
        using (var data = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object>
               {
                   [Union] = new
                   {
                       name = "Fixture union", description = "A union for the accession tests",
                       eligible_tags = new[] { founder.Tag }, required_provinces = land,
                       minimum_stability = 0.3f, gdp_cost_share = 0.01f, peaceful_accession = true
                   }
               })))
        {
            var errors = new List<string>();
            FormableNations.Merge(data.RootElement, errors);
            if (errors.Count > 0) throw new Exception(string.Join("; ", errors));
        }
        definition = FormableNations.Find(Union);
        Opinion(c, founder, partner, 60f);
        Opinion(c, founder, outsider, 60f);
        return c;
    }

    static void AccessionOffered()
    {
        var c = UnionWorld(out var founder, out var partner, out var outsider, out var definition);
        Check(PeacefulFormation.AccessionTarget(c, partner, founder) == definition,
            "accession: the union a country could ask to join is the founder's union holding its ground");
        Check(PeacefulFormation.AccessionTarget(c, outsider, founder) is null, "accession: and a country outside it has none to join");
        var outside = new OfferAccessionCommand { IssuerId = outsider.Id, FounderId = founder.Id, FormableId = Union };
        outside.Apply(c);
        Check(outside.Answer == UnionAnswer.Refused && outside.Result == Loc.Get("The partner owns no territory required for this foundation."),
            "accession: a country holding none of the union's ground is refused: " + outside.Result);
        Opinion(c, founder, partner, 10f);
        Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out var why) == UnionAnswer.Refused &&
              !PeacefulFormation.Consented(c, founder, partner, definition),
            "accession: the invitation's own rule on relations holds for an offer too: " + why);
        Opinion(c, founder, partner, 60f);

        Check(!PeacefulFormation.Participates(c, founder, partner, definition), "accession: before the offer the partner does not take part");
        var offer = new OfferAccessionCommand { IssuerId = partner.Id, FounderId = founder.Id, FormableId = Union };
        offer.Apply(c);
        Check(offer.Answer == UnionAnswer.Accepted && PeacefulFormation.Consented(c, founder, partner, definition) &&
              PeacefulFormation.Participates(c, founder, partner, definition),
            "accession: a computer founder now counts the partner's signature as it would an accepted invitation");
        Check(c.PendingEvents.Count == 0, "accession: a founder nobody plays is asked nothing");
        Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out why) == UnionAnswer.Refused &&
              why == Loc.Get("The accession treaty is already signed."), "accession: a signature that stands is not signed twice");

        // A founder's invitation already waiting is answered where it waits.
        c = UnionWorld(out founder, out partner, out _, out definition);
        c.ConfigureSinglePlayer(partner.Id);
        PeacefulFormation.Invite(c, founder, partner, definition);
        Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out why) == UnionAnswer.Refused &&
              why == Loc.Get("Their invitation is already waiting for an answer; answer it there."),
            "accession: an invitation on the partner's desk is answered there");

        // A player's founder hears of it.
        c = UnionWorld(out founder, out partner, out _, out definition);
        c.ConfigureSinglePlayer(founder.Id);
        Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out _) == UnionAnswer.Accepted &&
              c.PendingEvents.Count(e => e.NationId == founder.Id) == 1,
            "accession: a player who leads the union is told of the signature on their desk");
        var notice = c.PendingEvents.Single(e => e.NationId == founder.Id);
        EventSystem.Resolve(c, notice, 0);
        Check(c.PendingEvents.Count == 0 && PeacefulFormation.Consented(c, founder, partner, definition),
            "accession: and the signature stands once the notice is read");

        // The player signs; the founder proclaims; the player's country joins and the person plays on.
        c = UnionWorld(out founder, out partner, out _, out definition);
        c.ConfigureSinglePlayer(partner.Id);
        Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out _) == UnionAnswer.Accepted &&
              PeacefulFormation.Participates(c, founder, partner, definition),
            "accession: a player signs the treaty themselves, and it counts");
        PeacefulFormation.Integrate(c, founder, definition);
        Check(c.Fallen.Contains(partner.Id) && OwnerOf(c, 3) == founder.MapIndex,
            "accession: the proclamation takes the player's country into the union");
        Check(SeatMoved(c, partner, founder), "accession: and the person plays on as the union");
    }

    static void InheritedResearch()
    {
        var tech = TechnologyCatalog.All.First(t => t.Effects.GetValueOrDefault("construction_speed") > 0f);
        foreach (var (accession, known) in new[] { (true, false), (false, false), (false, true) })
        {
            var c = UnionWorld(out var founder, out var partner, out _, out var definition);
            if (accession)
                Check(PeacefulFormation.OfferAccession(c, partner, founder, definition, out _) == UnionAnswer.Accepted,
                    "research fixture: a country joins by treaty");
            partner.Technologies.Add(tech.Id);
            if (known) founder.Technologies.Add(tech.Id);
            var before = NationalModifiers.Factor(founder, "construction_speed");
            var version = founder.ModifierTotalsVersion;
            if (accession) PeacefulFormation.Integrate(c, founder, definition);
            else PeacefulFormation.IntegratePartner(c, founder, partner, combineCultures: false);
            var after = NationalModifiers.Factor(founder, "construction_speed");
            Check(c.Fallen.Contains(partner.Id) && founder.Technologies.Count(t => t == tech.Id) == 1 &&
                  (known ? after == before && founder.ModifierTotalsVersion == version : after > before),
                $"inherited research immediately updates a warmed modifier only for new knowledge, accession={accession}, known={known}");
            NationalModifiers.Invalidate(founder);
            Check(after == NationalModifiers.Factor(founder, "construction_speed"),
                "inherited research agrees with a cold evaluation");
        }
    }

    // ------------------------------------------------------------------ a request to be a subject

    static Campaign PowerWorld(out Nation power, out Nation small, out Nation weak)
    {
        var c = World(new[]
        {
            new Country("PUO", "german", 50_000_000, Gdp: 1000f),
            new Country("PUS", "german", 1_000_000, Gdp: 5f),
            new Country("PUW", "japanese", 1_000_000, Gdp: 5f)
        }, new[] { 0, 0, 1, 2 });
        power = c.Nations[0]; small = c.Nations[1]; weak = c.Nations[2];
        return c;
    }

    static void SubjectionRequested()
    {
        var c = PowerWorld(out var power, out var small, out var weak);
        Opinion(c, small, weak, 60f);
        Check(SubmissionSystem.Request(c, small, weak, SubmissionRoute.Protection, out var why) == UnionAnswer.Refused &&
              !small.IsSubject, "subject request: a country no stronger than the asker is refused: " + why);

        Opinion(c, power, small, 0f);
        var request = new RequestSubjectionCommand { IssuerId = small.Id, OverlordId = power.Id, Route = SubmissionRoute.Protection };
        request.Apply(c);
        Check(request.Outcome == UnionAnswer.Declined && !small.IsSubject,
            "subject request: a computer that does not like the asker (below +25, its own rule) declines");
        Check(power.DecisionAvailableDay.GetValueOrDefault(SubmissionSystem.RequestKey(small.Id)) == c.ElapsedDays + c.Defines.SubmissionRefusalDays,
            "subject request: the no is remembered for a year");
        Check(SubmissionSystem.Request(c, small, power, SubmissionRoute.Protection, out _) == UnionAnswer.Refused,
            "subject request: and asking again inside it is refused");

        c = PowerWorld(out power, out small, out _);
        Opinion(c, power, small, 40f);
        Check(SubmissionSystem.AiWouldTake(c, power, small, SubmissionRoute.Protection),
            "subject request: a liked neighbour within reach is one the computer would take, by its own search's rule");
        Check(SubmissionSystem.Request(c, small, power, SubmissionRoute.Protection, out why) == UnionAnswer.Accepted &&
              small.AnswersTo(power.Id) && small.SubjectType == c.Defines.SubmissionProtectionKind,
            "subject request: a computer that would take it says yes, and the asker is its protectorate: " + why);

        // The player asks; the player's country answers to the power, and the player plays on.
        c = PowerWorld(out power, out small, out _);
        c.ConfigureSinglePlayer(small.Id);
        Opinion(c, power, small, 40f);
        var offer = new OfferSubmissionCommand { IssuerId = power.Id, TargetId = small.Id, Route = SubmissionRoute.Protection };
        offer.Apply(c);
        Check(!offer.Accepted && !small.IsSubject, "subject request: nobody else's offer makes a player's country a subject");
        var own = new RequestSubjectionCommand { IssuerId = small.Id, OverlordId = power.Id, Route = SubmissionRoute.Protection };
        own.Apply(c);
        Check(own.Outcome == UnionAnswer.Accepted && small.AnswersTo(power.Id), "subject request: the player's own request does");
        Check(c.Player == small && small.IsHuman && c.HumanSeats.SequenceEqual(new[] { small.Id }),
            "subject request: and the player keeps their country and their seat");

        // A player asked: the request waits on their desk, and their yes concludes it.
        c = PowerWorld(out power, out small, out _);
        c.ConfigureSinglePlayer(power.Id);
        Opinion(c, power, small, 0f);
        Check(SubmissionSystem.Request(c, small, power, SubmissionRoute.Economic, out _) == UnionAnswer.Asked && !small.IsSubject,
            "subject request: a player asked finds the request on their desk, whatever the computer would have answered");
        var desk = Desk(c, power, o => o.SubjectionRequesterId == small.Id);
        Check(desk.Length == 1 && !EventSystem.IsCabinetBusiness(desk[0]), "subject request: one request, the player's own business");
        var treasury = power.Treasury;
        EventSystem.Resolve(c, desk[0], 0);
        Check(small.AnswersTo(power.Id) && small.SubjectType == c.Defines.SubmissionEconomicKind &&
              power.Treasury < treasury, "subject request: the player's yes takes them as a client state, and pays for it");
    }

    static void PlayerSubjectKeepsItsCountry()
    {
        var c = PowerWorld(out var power, out var small, out var weak);
        c.ConfigureSinglePlayer(small.Id);
        Opinion(c, power, small, 40f);
        SubmissionSystem.Request(c, small, power, SubmissionRoute.Protection, out _);
        Check(small.AnswersTo(power.Id), "player subject: the player's country is a protectorate by its own request");

        Check(SubjectInteractions.Execute(c, power, small, SubjectInteractionKind.ToggleIntegration, out _) && !small.SubjectIntegrating,
            "player subject: its overlord does not begin integrating it; it asks");
        var desk = Desk(c, small, o => o.IntegrationOverlordId == power.Id);
        Check(desk.Length == 1 && !EventSystem.IsCabinetBusiness(desk[0]), "player subject: the question is on the player's own desk");
        Check(!SubjectInteractions.CanInteract(c, power, small, SubjectInteractionKind.ToggleIntegration, out _) &&
              !SubjectInteractions.Execute(c, power, small, SubjectInteractionKind.ToggleIntegration, out _) &&
              Desk(c, small, o => o.IntegrationOverlordId >= 0).Length == 1, "player subject: and it is asked once, not every week");

        small.SubjectSinceDay = c.ElapsedDays - 100_000;
        small.SubjectIntegrationProgress = 1f;
        var consent = Loc.Format("{0} is a player's country; it joins only by its own consent.", small.DisplayName);
        Check(!SubjectSystem.MayAnnex(c, power, small, out var why) && why == consent,
            "player subject: after any number of years it is not annexed without its consent");
        Check(!SubjectInteractions.CanInteract(c, power, small, SubjectInteractionKind.CompleteAnnexation, out why) && why == consent,
            "player subject: nor taken in at the end of an integration it never agreed to");
        SubjectSystem.Subjugate(c, power, weak, "puppet", out _);
        Check(!SubjectBlocs.CanMerge(c, power, weak, small, out _, out why) && why == consent,
            "player subject: nor dissolved into another of its overlord's administrations");
        SubjectSystem.Tick(c);
        Check(small.AnswersTo(power.Id) && !c.Fallen.Contains(small.Id) && c.Player == small,
            "player subject: a week of the overlord's business leaves the player's country standing");

        small.SubjectIntegrationProgress = 0f;
        desk = Desk(c, small, o => o.IntegrationOverlordId == power.Id);
        EventSystem.Resolve(c, desk[0], 0);
        Check(small.SubjectIntegrating && SubjectInteractions.IntegrationConsented(c, power, small),
            "player subject: the player's yes begins the integration");
        Check(!SubjectSystem.MayAnnex(c, power, small, out why) ? why != consent : true,
            "player subject: and consent is no longer what stands in the way");
        SubjectSystem.Release(c, small);
        Check(!small.DecisionAvailableDay.ContainsKey(SubjectInteractions.IntegrationConsentKey(power.Id)),
            "player subject: a consent given to one dependency ends with it");
    }
}
