using System;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The further deal and ultimatum terms (DealPactTerms, SubjectTransfers, AiDealTerms), on the real
/// 2024 map: a subject handed over or let go, a country choosing to answer to another, a guarantee of
/// independence and a recognised border on the deal table; a subject handed over and a recognised
/// border at gunpoint. Each term is carried out and its effect read back, refused with its sentence,
/// answered by a government both ways, and carried through the save, the network and the fingerprint.
/// </summary>
public static class DealTermsTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL deal terms: " + text);
        _passed++;
        Console.WriteLine("PASS deal terms: " + text);
    }

    [TestSuite("--deal-terms-only", Order = 2917, IncludeInDefaultRun = true,
        Description = "Subjects, submission, guarantees and recognised borders as deal and ultimatum terms")]
    public static void Run()
    {
        _passed = 0;
        SubjectHandOver();
        SubjectRelease();
        BecomeSubject();
        GuaranteeOfIndependence();
        RecognisedBorder();
        UltimatumTerms();
        ComputerProposes();
        PlayerPapersTravel();
        Console.WriteLine("deal terms: " + _passed + " checks");
    }

    /// <summary>The 2024 world on the real map, a fresh map for every campaign.</summary>
    static Campaign World()
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why))
            throw new Exception("FAIL deal terms: the world map: " + why);
        var c = Campaign.CreateBootstrap(20261207);
        c.AttachProvinceTopology(map);
        return c;
    }

    static Nation Tag(Campaign c, string tag) =>
        c.NationByTag(tag) ?? throw new Exception("FAIL deal terms: no " + tag + " in the bootstrap world");

    /// <summary>Make one country another's subject, whatever it answered to before.</summary>
    static void Subject(Campaign c, Nation overlord, Nation subject, string kind = "puppet", float liberty = 0.2f)
    {
        foreach (var held in SubjectSystem.SubjectsOf(c, subject)) SubjectSystem.Release(c, held);
        if (subject.IsSubject) SubjectSystem.Release(c, subject);
        if (overlord.IsSubject) SubjectSystem.Release(c, overlord);
        if (!SubjectSystem.Subjugate(c, overlord, subject, kind, out var why))
            throw new Exception("FAIL deal terms: could not make " + subject.Tag + " a subject of " + overlord.Tag + ": " + why);
        subject.LibertyDesire = liberty;
    }

    /// <summary>Two countries at peace with no grievance between them, so the count alone decides.</summary>
    static void Calm(Campaign c, Nation a, Nation b)
    {
        var tie = CampaignDiplomacy.Get(c, a.Id, b.Id);
        tie.Opinion = 0f;
        foreach (var war in Warfare.LiveWars(c).ToArray())
            if (!war.Ended && war.Involves(a.Id) && war.Involves(b.Id)) { war.Ended = true; c.MarkWarsChanged(); }
    }

    static Ultimatum.Deal Ask(Ultimatum.Side theyGive) => new(new Ultimatum.Side(), theyGive);
    static Ultimatum.Deal Offer(Ultimatum.Side weGive) => new(weGive, new Ultimatum.Side());
    static Ultimatum.Deal WithCash(Ultimatum.Deal deal, float cash) => deal with { From = deal.From with { Cash = cash } };

    /// <summary>The government refuses the bare paper, and signs it with the cheque CashToBalance names.</summary>
    static void RefusesThenSignsForCash(Campaign c, Nation from, Nation to, Ultimatum.Deal deal, string what)
    {
        var bare = Ultimatum.AssessDeal(c, from, to, deal);
        Check(bare.Valid && !bare.Acceptable, what + ": refused with nothing offered for it (" + bare.ToValue.ToString("0.0") + " points)");
        var price = Ultimatum.CashToBalance(c, from, to, deal);
        Check(price > 0f, what + ": the table names the cheque that would close the gap (" + price.ToString("0.00") + ")");
        var paid = WithCash(deal, price);
        Check(Ultimatum.AssessDeal(c, from, to, paid).Acceptable, what + ": signed with that cheque on the table");
    }

    static void SubjectHandOver()
    {
        var c = World();
        var (fra, deu, lux, aut) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "LUX"), Tag(c, "AUT"));
        Calm(c, fra, deu);
        Subject(c, fra, lux, "puppet", 0.3f);
        Subject(c, deu, aut, "puppet", 0.2f);
        fra.Treasury = deu.Treasury = 2000f;

        // A gift of a subject is worth taking; the same subject asked for, with nothing for it, is not given.
        var gift = Offer(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = lux.Id });
        var assessed = Ultimatum.AssessDeal(c, fra, deu, gift);
        Check(assessed.Valid && assessed.Acceptable && assessed.ToValuation.Land > 0f,
            "a subject handed over is land-like value to the receiver (" + assessed.ToValuation.Land.ToString("0.0") + ")");
        Check(Ultimatum.ExplainClauseWeights(c, deu, fra, gift).Any(l => l.Label == Loc.Get("deal.clause.subject_transfer") && l.Points > 0f),
            "the composer's clause weights name the hand-over");
        RefusesThenSignsForCash(c, fra, deu, Ask(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = aut.Id }),
            "asking a government for its subject");

        // Read-only: a preview leaves the world as it was.
        var before = CampaignFingerprint.Of(c);
        Ultimatum.AssessDeal(c, fra, deu, gift);
        Ultimatum.ExplainClauseWeights(c, deu, fra, gift);
        Check(CampaignFingerprint.Of(c) == before, "valuing the terms changes nothing in the world");

        var outcome = Ultimatum.ResolveDeal(c, fra, deu, gift);
        Check(outcome.Accepted && lux.AnswersTo(deu.Id) && lux.SubjectType == "puppet",
            "signed: Luxembourg answers to Germany, as the same kind of dependency");
        Check(Math.Abs(lux.LibertyDesire - 0.4f) < 0.001f, "it wants out a little more for being handed over (" + lux.LibertyDesire.ToString("0.00") + ")");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, lux.Id, fra.Id), "handed_us_over") &&
              !OpinionSystem.Has(CampaignDiplomacy.Peek(c, lux.Id, fra.Id), "let_us_go"),
            "it remembers the master that handed it over, and not as a liberator");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, lux.Id, deu.Id), "took_us_over"), "and does not thank its new master");
        Check(c.Chronicle.Read(fra.Id, fra.Id, false).Any(e => e.Kind == "deal_signed" && e.Subject.Contains(lux.DisplayName)),
            "the chronicle's deal line names the subject");

        // Refusals, each with its sentence.
        string Why(Ultimatum.Deal d) { Ultimatum.ValidateDeal(c, fra, deu, d, out var r); return r; }
        Check(Why(Offer(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = lux.Id })) ==
              Loc.Format("{0} does not answer to {1}.", lux.DisplayName, fra.DisplayName), "a subject one does not hold cannot be handed over");
        var pol = Tag(c, "POL");
        Subject(c, fra, pol, "satellite", 0.2f);
        Subject(c, Tag(c, "ITA"), deu, "protectorate", 0.1f);
        Check(Why(Offer(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = pol.Id })) ==
              Loc.Get("A country that answers to somebody cannot take subjects of its own."), "a subject cannot be handed to a subject");
        SubjectSystem.Release(c, deu);
        Check(Why(Offer(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = pol.Id, SubjectRelease = true, SubjectReleaseId = pol.Id })) ==
              Loc.Get("One subject cannot be both handed over and released in the same deal."), "one subject has one fate per deal");
        c.ConfigureSinglePlayer(pol.Id);
        Check(Why(Offer(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = pol.Id })) ==
              Loc.Format("{0} is a player's country and chooses its own master.", pol.DisplayName), "a player's country is never sold");
    }

    static void SubjectRelease()
    {
        var c = World();
        var (fra, deu, lux) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "LUX"));
        Calm(c, fra, deu);
        Calm(c, fra, lux);
        Subject(c, fra, lux, "puppet", 0.3f);
        fra.Treasury = deu.Treasury = 2000f;

        var asked = Ask(new Ultimatum.Side { SubjectRelease = true, SubjectReleaseId = lux.Id });
        RefusesThenSignsForCash(c, deu, fra, asked, "asking a government to let a subject go");
        var paid = WithCash(asked, Ultimatum.CashToBalance(c, deu, fra, asked));
        var outcome = Ultimatum.ResolveDeal(c, deu, fra, paid);
        Check(outcome.Accepted && !lux.IsSubject && lux.LibertyDesire == 0f, "signed: Luxembourg is independent");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, lux.Id, fra.Id), "let_us_go") &&
              OpinionSystem.Has(CampaignDiplomacy.Peek(c, lux.Id, deu.Id), "won_our_freedom"),
            "it remembers who let it go and who bargained for it");
        string Why(Ultimatum.Deal d) { Ultimatum.ValidateDeal(c, deu, fra, d, out var r); return r; }
        Check(Why(asked) == Loc.Format("{0} does not answer to {1}.", lux.DisplayName, fra.DisplayName),
            "a country that answers to nobody cannot be released");

        // A subject buying its own freedom: worth more to it than to a stranger, and its master names a price.
        Subject(c, fra, lux, "puppet", 0.8f);
        var own = Ask(new Ultimatum.Side { SubjectRelease = true, SubjectReleaseId = lux.Id });
        var gain = Ultimatum.AssessDeal(c, lux, fra, own).FromValuation.Land;
        var stranger = Ultimatum.AssessDeal(c, deu, fra, own).FromValuation.Land;
        Check(gain > stranger && gain > 0f, "its own freedom is worth more to the subject (" + gain.ToString("0.0") + ") than to a stranger (" + stranger.ToString("0.0") + ")");
        lux.Treasury = 0.01f;
        Check(!AiStatecraft.TryBuyFreedom(c, lux, out _) && lux.AnswersTo(fra.Id), "a subject with no money to offer stays");
        lux.DecisionAvailableDay.Clear();
        lux.Treasury = 5000f;
        Check(AiStatecraft.TryBuyFreedom(c, lux, out var overlordId) && overlordId == fra.Id && !lux.IsSubject,
            "a computer subject that wants out buys its freedom from a computer master");
        Check(lux.Treasury < 5000f && lux.DecisionAvailableDay.Count > 0, "and pays for it, and waits before asking anybody again");
    }

    static void BecomeSubject()
    {
        var c = World();
        var (fra, deu, lux) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "LUX"));
        Calm(c, fra, lux);
        Calm(c, fra, deu);
        foreach (var n in new[] { fra, deu, lux })
        {
            foreach (var held in SubjectSystem.SubjectsOf(c, n)) SubjectSystem.Release(c, held);
            if (n.IsSubject) SubjectSystem.Release(c, n);
        }
        var protectorate = c.Defines.SubmissionProtectionKind;
        var offered = Offer(new Ultimatum.Side { BecomeSubject = true, SubjectKind = protectorate });
        var assessed = Ultimatum.AssessDeal(c, lux, fra, offered);
        Check(assessed.Valid && assessed.Acceptable && assessed.ToValuation.Land > 0f,
            "a government takes a country that offers itself as a protectorate (" + assessed.ToValuation.Land.ToString("0.0") + ")");
        var points = SubjectTransfers.SubmissionPoints(c, lux, fra, protectorate);
        Check(Math.Abs(assessed.FromValuation.Land - points) < 0.01f,
            "the offering side counts it by the submission system's own willingness (" + points.ToString("0.0") + ")");
        var outcome = Ultimatum.ResolveDeal(c, lux, fra, offered);
        Check(outcome.Accepted && lux.AnswersTo(fra.Id) && lux.SubjectType == protectorate,
            "signed: Luxembourg answers to France as a protectorate");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, fra.Id, lux.Id), "chose_to_answer_to_us"), "remembered as a choice, as the submission system remembers it");

        // A government asked to give up its sovereignty for nothing says no; the asking is read the same way.
        var satellite = c.Defines.SubmissionPoliticalKind;
        var demand = Ask(new Ultimatum.Side { BecomeSubject = true, SubjectKind = satellite });
        var refused = Ultimatum.AssessDeal(c, fra, deu, demand);
        Check(refused.Valid && !refused.Acceptable && refused.ToValuation.Land < 0f,
            "a great power asked to become a satellite refuses (" + refused.ToValuation.Land.ToString("0.0") + ")");

        string Why(Nation from, Nation to, Ultimatum.Deal d) { Ultimatum.ValidateDeal(c, from, to, d, out var r); return r; }
        Check(Why(deu, fra, Offer(new Ultimatum.Side { BecomeSubject = true, SubjectKind = "puppet" })) ==
              Loc.Get("That kind of dependency cannot be chosen."), "only the kinds the submission routes make can be chosen");
        Check(Why(fra, deu, Offer(new Ultimatum.Side { BecomeSubject = true, SubjectKind = protectorate })) ==
              Loc.Format("{0} has subjects of its own, and answers to nobody.", fra.DisplayName), "a country with subjects answers to nobody");
        Check(Why(fra, deu, new Ultimatum.Deal(new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = lux.Id },
                  new Ultimatum.Side { BecomeSubject = true, SubjectKind = protectorate })) ==
              Loc.Get("A country cannot become a subject and take one in the same deal."), "becoming a subject and taking one at one signature is refused");

        // A player's country: only by its own hand. No standing rule signs it, nor takes on a subject to defend.
        c.ConfigureSinglePlayer(deu.Id);
        deu.AutoAnswer["gift"] = (int)AutoAnswerMode.Beneficial;
        var bel = Tag(c, "BEL");
        Calm(c, bel, deu);
        foreach (var held in SubjectSystem.SubjectsOf(c, bel)) SubjectSystem.Release(c, held);
        if (bel.IsSubject) SubjectSystem.Release(c, bel);
        var cheque = Offer(new Ultimatum.Side { Cash = 50f });
        bel.Treasury = 500f;
        Check(DealAnswer.Decide(c, deu, bel, cheque).Verdict == DealVerdict.Accept, "control: the gift rule signs a plain cheque");
        var subjection = Offer(new Ultimatum.Side { Cash = 50f, BecomeSubject = true, SubjectKind = protectorate });
        Check(DealAnswer.NeverByRule(subjection) && DealAnswer.Decide(c, deu, bel, subjection).Verdict == DealVerdict.Wait,
            "a country offering itself as the player's subject waits for the player: no rule takes on a subject");
        var giving = Ask(new Ultimatum.Side { BecomeSubject = true, SubjectKind = protectorate });
        Check(DealAnswer.RecipientGivesSovereignty(giving) && !DealAnswer.RecipientGivesLand(giving),
            "asking a player to become a subject is sovereignty, not land, and also never signed by a rule");
    }

    static void GuaranteeOfIndependence()
    {
        var c = World();
        var (pol, usa) = (Tag(c, "POL"), Tag(c, "USA"));
        Calm(c, pol, usa);
        var tie = CampaignDiplomacy.Get(c, pol.Id, usa.Id);
        if (tie.GuaranteedBy(usa.Id)) new GuaranteeCommand { IssuerId = usa.Id, TargetId = pol.Id, Guarantee = false }.Apply(c);
        tie.GuaranteeBrokenBy = -1;
        // Poland and the United States fear the same rival, which already argues for a promise; a deep
        // dislike outweighs it.
        tie.Opinion = -150f;
        pol.Treasury = usa.Treasury = 5000f;
        var asked = Ask(new Ultimatum.Side { GuaranteeIndependence = true });
        var cost = Ultimatum.GuaranteeCost(c, usa, pol);
        Check(cost < 0f, "an unwilling patron counts a guarantee as a cost (" + cost.ToString("0.0") + ")");
        RefusesThenSignsForCash(c, pol, usa, asked, "asking a reluctant patron for a guarantee");

        // A patron that would promise anyway counts it as worth giving, and signs it for nothing.
        tie.Opinion = 180f;
        var willing = Ultimatum.AssessDeal(c, pol, usa, asked);
        Check(willing.Valid && willing.Acceptable, "a willing patron signs a guarantee with nothing else on the table");
        Check(Ultimatum.ResolveDeal(c, pol, usa, asked).Accepted && CampaignDiplomacy.Peek(c, pol.Id, usa.Id).GuaranteedBy(usa.Id),
            "signed: the United States guarantees Poland, as the ordinary guarantee");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, pol.Id, usa.Id), "guaranteed_us"), "remembered as the ordinary guarantee is");
        Ultimatum.ValidateDeal(c, pol, usa, asked, out var why);
        Check(why == Loc.Format("{0} already guarantees {1}.", usa.DisplayName, pol.DisplayName), "a guarantee in force cannot be sold again");
        Check(Ultimatum.GuaranteeWorth(c, pol, usa) >= 3f, "a guarantee received is always worth something");
    }

    static void RecognisedBorder()
    {
        var c = World();
        var (pol, deu, fra) = (Tag(c, "POL"), Tag(c, "DEU"), Tag(c, "FRA"));
        Calm(c, pol, deu);
        Calm(c, pol, fra);
        var region = c.StatesOf(pol).Where(s => s.MapIndex != pol.CapitalStateMapIndex).OrderByDescending(s => s.Population).First();
        region.CoreTags.Add(deu.Tag);
        Check(TerritorialClaims.TitleOf(c, deu, region) == TerritorialTitle.Homeland && Ultimatum.HoldsTitleTo(c, deu, pol),
            "set-up: Germany holds a homeland title to a Polish region");
        pol.Treasury = deu.Treasury = 5000f;
        var asked = Ask(new Ultimatum.Side { RenounceClaims = true });
        RefusesThenSignsForCash(c, pol, deu, asked, "asking a claimant to give its title up");
        Check(Ultimatum.TitlesWorth(c, deu, pol) > 0f && Ultimatum.RecognitionWorth(c, pol, deu) > 0f,
            "the title is worth something to both sides of it");
        var outcome = Ultimatum.ResolveDeal(c, pol, deu, WithCash(asked, Ultimatum.CashToBalance(c, pol, deu, asked)));
        Check(outcome.Accepted && TerritorialClaims.TitleOf(c, deu, region) == TerritorialTitle.None && !Ultimatum.HoldsTitleTo(c, deu, pol),
            "signed: the title is gone, the border recognised");
        Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, pol.Id, deu.Id), "recognised_our_border"), "and remembered as a grievance settled");
        Ultimatum.ValidateDeal(c, pol, fra, asked, out var why);
        Check(why == Loc.Format("{0} holds no title to land {1} holds.", fra.DisplayName, pol.DisplayName),
            "a country with no title has nothing to renounce");

        // The computer offers it: a stronger rival's claim to its land, bought off before it is a war.
        var world = World();
        var (holder, claimant) = (Tag(world, "POL"), Tag(world, "DEU"));
        Calm(world, holder, claimant);
        var claimed = world.StatesOf(holder).Where(s => s.MapIndex != holder.CapitalStateMapIndex).OrderByDescending(s => s.Population).First();
        claimed.CoreTags.Add(claimant.Tag);
        holder.Treasury = 0.001f;
        Check(!AiStatecraft.TryRecogniseBorder(world, holder, claimant), "an empty treasury offers nothing");
        holder.DecisionAvailableDay.Clear();
        holder.Treasury = 20000f;
        var strongerClaimant = CampaignIntel.EstimatedStrength(world, holder.Id, claimant, false) > AiStatecraft.StrengthOf(world, holder);
        Check(strongerClaimant && AiStatecraft.TryRecogniseBorder(world, holder, claimant) &&
              TerritorialClaims.TitleOf(world, claimant, claimed) == TerritorialTitle.None,
            "a computer government buys a stronger rival's renunciation, and a computer claimant signs it");

        // Bug hunt 8 December, list item 7: when the claimant was the player's seat the table could not be assessed
        // for a human recipient, CashToBalance read "not valid" as "already acceptable" and priced the renunciation
        // at nothing, so Bosnia offered Serbia 0.01 for a claim worth hundreds of points.
        (Campaign World, Nation Holder, Nation Claimant) Seat(bool human)
        {
            var w = World();
            var (h, cl) = (Tag(w, "POL"), Tag(w, "DEU"));
            Calm(w, h, cl);
            w.StatesOf(h).Where(s => s.MapIndex != h.CapitalStateMapIndex).OrderByDescending(s => s.Population).First().CoreTags.Add(cl.Tag);
            h.Treasury = cl.Treasury = 5000f;
            if (human) w.ConfigureSinglePlayer(cl.Id);
            return (w, h, cl);
        }
        var aiSeat = Seat(false);
        var aiPrice = Ultimatum.CashToBalance(aiSeat.World, aiSeat.Holder, aiSeat.Claimant, Ask(new Ultimatum.Side { RenounceClaims = true }));
        var (seat, seatHolder, seatClaimant) = Seat(true);
        var seatAsk = Ask(new Ultimatum.Side { RenounceClaims = true });
        Check(seatClaimant.IsHuman, "set-up: the claimant is the player's seat");
        var seatPrice = Ultimatum.CashToBalance(seat, seatHolder, seatClaimant, seatAsk);
        Check(seatPrice > 1f && seatPrice >= aiPrice * 0.5f,
            $"a claim held by a human seat is priced as a computer's is, not at the floor ({seatPrice:0.00} against {aiPrice:0.00})");
        Check(Ultimatum.AssessNegotiatedDeal(seat, seatHolder, seatClaimant, WithCash(seatAsk, seatPrice)).Acceptable,
            "and that cheque closes the table for the human seat's side");
    }

    static void UltimatumTerms()
    {
        var c = World();
        var (ind, afg, kaz) = (Tag(c, "IND"), Tag(c, "AFG"), Tag(c, "KAZ"));
        Calm(c, ind, afg);
        Subject(c, afg, kaz, "satellite", 0.2f);
        var demand = new Ultimatum.Demand { TransferNamed = true, TransferSubjectId = kaz.Id };
        Check(Ultimatum.Validate(c, ind, afg, demand, out var why), "a demand to hand a subject over is valid (" + why + ")");
        afg.Stability = 0f;
        var yields = Ultimatum.Assess(c, ind, afg, demand);
        Check(yields.Valid && yields.Response == Ultimatum.Answer.Yield, "a collapsing government yields it");
        afg.Stability = 1f;
        Check(Ultimatum.Assess(c, afg, ind, new Ultimatum.Demand { TransferNamed = true, TransferSubjectId = kaz.Id }).Valid == false,
            "set-up: India does not hold Kazakhstan");
        var burdenFree = Ultimatum.Assess(c, ind, afg, new Ultimatum.Demand { Reparations = 0.01f });
        Check(yields.StrengthRatio > 0f && burdenFree.Valid, "the same assessment prices it");
        afg.Stability = 0f;
        var result = Ultimatum.Resolve(c, ind, afg, demand, Ultimatum.Answer.Yield);
        Check(result.Accepted && kaz.AnswersTo(ind.Id) && kaz.SubjectType == "satellite" && result.Note.Contains(kaz.DisplayName),
            "yielded: Kazakhstan answers to India, and the summary names it");
        CampaignDiplomacy.Get(c, ind.Id, afg.Id).TruceUntil = 0; // the settlement's truce, set aside to ask again
        Ultimatum.Validate(c, ind, afg, demand, out why);
        Check(why == Loc.Format("{0} does not answer to {1}.", kaz.DisplayName, afg.DisplayName), "a subject they no longer hold cannot be demanded");

        // A strong government holding the subject refuses a weak demander.
        var world = World();
        var (strong, weak) = (Tag(world, "IND"), Tag(world, "AFG"));
        var (chn, kor, held) = (Tag(world, "CHN"), Tag(world, "KOR"), Tag(world, "KAZ"));
        Calm(world, strong, weak);
        Calm(world, chn, kor);
        Subject(world, chn, held, "satellite", 0.2f);
        chn.Stability = 1f;
        var refused = Ultimatum.Assess(world, kor, chn, new Ultimatum.Demand { TransferNamed = true, TransferSubjectId = held.Id });
        Check(refused.Valid && refused.Response == Ultimatum.Answer.Refuse,
            "a strong steady government refuses to hand a subject over (" + refused.Reason + ", strength " + refused.StrengthRatio.ToString("0.00") + ")");

        // Recognise our border, at gunpoint.
        var region = world.StatesOf(strong).Where(s => s.MapIndex != strong.CapitalStateMapIndex).OrderByDescending(s => s.Population).First();
        region.CoreTags.Add(weak.Tag);
        var renounce = new Ultimatum.Demand { RenounceClaims = true };
        Check(Ultimatum.Validate(world, strong, weak, renounce, out why), "a demand to renounce a claim is valid (" + why + ")");
        weak.Stability = 0f;
        var answer = Ultimatum.Assess(world, strong, weak, renounce);
        Check(answer.Response == Ultimatum.Answer.Yield && Ultimatum.Resolve(world, strong, weak, renounce, answer.Response).Accepted &&
              TerritorialClaims.TitleOf(world, weak, region) == TerritorialTitle.None,
            "yielded: Afghanistan gives up its title to Indian land");
        CampaignDiplomacy.Get(world, strong.Id, weak.Id).TruceUntil = 0;
        Ultimatum.Validate(world, strong, weak, renounce, out why);
        Check(why == "They hold no title to our land.", "a country with no title has nothing to renounce at gunpoint either");
        Ultimatum.Validate(world, strong, weak, new Ultimatum.Demand { Annex = true, RenounceClaims = true }, out why);
        Check(why == "Annexation is the whole demand: nothing else is left to ask for.", "annexation stays the whole demand");
        Check(!Ultimatum.HasAnyTerm(new Ultimatum.Demand()) && Ultimatum.HasAnyTerm(renounce) &&
              Ultimatum.HasAnyTerm(new Ultimatum.Demand { TransferNamed = true }), "both are terms of the package");
    }

    static void ComputerProposes()
    {
        // Our own people held as somebody else's subject: bargained for like our own people's land.
        var c = World();
        var (kor, prk, chn) = (Tag(c, "KOR"), Tag(c, "PRK"), Tag(c, "CHN"));
        // The bootstrap seats a player in Seoul; the computer acts only for the countries nobody plays.
        c.ConfigureSinglePlayer(Tag(c, "BRA").Id);
        Check(!c.IsHumanControlled(kor), "set-up: South Korea is the computer's");
        Calm(c, kor, chn);
        Subject(c, chn, prk, "satellite", 0.3f);
        kor.Treasury = 0.001f;
        Check(!AiStatecraft.TryKindredSubject(c, kor, out _) && prk.AnswersTo(chn.Id), "nothing to pay with, nothing offered");
        kor.DecisionAvailableDay.Clear();
        kor.Treasury = 100000f;
        Check(AiStatecraft.TryKindredSubject(c, kor, out var holderId) && holderId == chn.Id && prk.AnswersTo(kor.Id),
            "a computer government buys its own people's subject from a computer master");

        // At gunpoint, when no region of theirs is ours: the subject, delivered to a player's desk.
        var world = World();
        var (k, p, ch) = (Tag(world, "KOR"), Tag(world, "PRK"), Tag(world, "CHN"));
        Calm(world, k, ch);
        Subject(world, ch, p, "satellite", 0.3f);
        world.ConfigureSinglePlayer(ch.Id);
        Check(AiStatecraft.TryUltimatumFirst(world, k, ch), "the demand before the war is put");
        var paper = world.UltimatumPapers.LastOrDefault(x => x.FromId == k.Id && x.ToId == ch.Id);
        Check(paper is { Pending: true, TransferNamed: true } && paper.TransferSubjectId == p.Id,
            "it asks the player for the subject of its own people");
        var yielded = new AnswerUltimatumCommand { IssuerId = ch.Id, PaperId = paper.Id, Reply = Ultimatum.Answer.Yield };
        yielded.Apply(world);
        Check(yielded.Outcome.Accepted && p.AnswersTo(k.Id), "the player yields it from the desk, and it changes hands");

        // Frightened and alone: money for a guarantee from the most willing power strong enough to matter.
        var shelter = World();
        var (afg, ind) = (Tag(shelter, "AFG"), Tag(shelter, "IND"));
        foreach (var tie in shelter.Relations.Values.Where(r => r.A == afg.Id || r.B == afg.Id))
            if (tie.GuaranteedBy(tie.Other(afg.Id))) new GuaranteeCommand { IssuerId = tie.Other(afg.Id), TargetId = afg.Id, Guarantee = false }.Apply(shelter);
        afg.Treasury = 100000f;
        foreach (var country in shelter.Nations)
            afg.DecisionAvailableDay["buy_shelter/" + country.Id] = shelter.ElapsedDays + 1;
        Check(!AiStatecraft.TryBuyShelter(shelter, afg, ind, out var waiting) && waiting == -1 &&
              afg.Treasury == 100000f, "a saved patron cooldown blocks a new offer without charging it");
        foreach (var country in shelter.Nations)
            afg.DecisionAvailableDay["buy_shelter/" + country.Id] = shelter.ElapsedDays;
        Check(AiStatecraft.TryBuyShelter(shelter, afg, ind, out var patronId) && patronId >= 0 &&
              CampaignDiplomacy.Peek(shelter, afg.Id, patronId)?.GuaranteedBy(patronId) == true,
            "a frightened government buys a guarantee from a computer patron (" + shelter.NationById(patronId)?.Tag + ")");
        Check(afg.Treasury < 100000f && afg.DecisionAvailableDay["buy_shelter/" + patronId] > shelter.ElapsedDays,
            "the patron is available on the expiry date and the paid offer restarts its cooldown");
    }

    static void PlayerPapersTravel()
    {
        var c = World();
        var (fra, deu, lux, aut) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "LUX"), Tag(c, "AUT"));
        Calm(c, fra, deu);
        Subject(c, fra, lux, "puppet", 0.3f);
        Subject(c, deu, aut, "dominion", 0.2f);
        var region = c.StatesOf(deu).Where(s => s.MapIndex != deu.CapitalStateMapIndex).OrderByDescending(s => s.Population).First();
        region.CoreTags.Add(fra.Tag);
        var tie = CampaignDiplomacy.Get(c, fra.Id, deu.Id);
        if (tie.GuaranteedBy(fra.Id)) new GuaranteeCommand { IssuerId = fra.Id, TargetId = deu.Id, Guarantee = false }.Apply(c);
        c.ConfigureSinglePlayer(deu.Id);
        var deal = new Ultimatum.Deal(
            new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = lux.Id, GuaranteeIndependence = true, RenounceClaims = true },
            new Ultimatum.Side { SubjectRelease = true, SubjectReleaseId = aut.Id });
        var plain = CampaignFingerprint.Of(c);
        var outcome = DealNegotiations.Submit(c, fra, deu, deal);
        Check(!outcome.Accepted && outcome.PendingOfferId > 0, "the paper waits on the player's desk (" + outcome.Note + ")");
        var paper = c.DealOffers.Single(o => o.Id == outcome.PendingOfferId);
        var summary = Ultimatum.DealSummary(c, fra, deu, paper.Terms);
        Check(summary.Contains(lux.DisplayName) && summary.Contains(aut.DisplayName), "the inbox's summary names both subjects");

        // The fingerprint sees the terms: the same paper without them hashes differently.
        var withTerms = CampaignFingerprint.Of(c);
        var stripped = DealNegotiations.Copy(paper.To);
        paper.To = stripped with { SubjectRelease = false, SubjectReleaseId = 0 };
        Check(CampaignFingerprint.Of(c) != withTerms && withTerms != plain, "the fingerprint carries the terms on a waiting paper");
        paper.To = stripped;
        Check(CampaignFingerprint.Of(c) == withTerms, "and only them");

        // Through a save and back.
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        restored.Campaign?.AttachProvinceTopology(c.ProvinceMap?.CloneForOverrides());
        var back = restored.Campaign?.DealOffers.SingleOrDefault(o => o.Id == paper.Id);
        Check(restored.Success && back is not null && back.From.SubjectTransfer && back.From.SubjectTransferId == lux.Id &&
              back.From.GuaranteeIndependence && back.From.RenounceClaims && back.To.SubjectRelease && back.To.SubjectReleaseId == aut.Id,
            "the waiting paper's terms come back from a save as written");
        Check(CampaignFingerprint.Of(restored.Campaign) == withTerms, "and the restored world hashes the same");
        Check(DealAnswer.Decide(c, deu, fra, paper.Terms).Verdict == DealVerdict.Wait, "a player's paper with sovereignty on it waits");

        // The player signs by hand: every term is carried out.
        var sign = new RespondDealCommand { IssuerId = deu.Id, OfferId = paper.Id, Reply = DealReply.Accept };
        sign.Apply(c);
        Check(sign.Outcome.Accepted && lux.AnswersTo(deu.Id) && !aut.IsSubject &&
              CampaignDiplomacy.Peek(c, fra.Id, deu.Id).GuaranteedBy(fra.Id) && TerritorialClaims.TitleOf(c, fra, region) == TerritorialTitle.None,
            "signed by hand: the subject is handed over, the other let go, the guarantee given, the title renounced");

        // The commands carry every term over the wire.
        var propose = new ProposeDealCommand
        {
            IssuerId = fra.Id, ToId = deu.Id,
            FromSubjectTransfer = true, FromSubjectTransferId = 7, FromSubjectRelease = true, FromSubjectReleaseId = 0,
            FromBecomeSubject = true, FromSubjectKind = "protectorate", FromGuaranteeIndependence = true, FromRenounceClaims = true,
            ToSubjectTransfer = true, ToSubjectTransferId = 9, ToSubjectRelease = true, ToSubjectReleaseId = 3,
            ToBecomeSubject = true, ToSubjectKind = "client", ToGuaranteeIndependence = true, ToRenounceClaims = true
        };
        Check(NetworkCommandCodec.TryEncode(propose, out var type, out var json) &&
              NetworkCommandCodec.TryDecode(type, json, out var decoded) && decoded is ProposeDealCommand wire &&
              wire.FromSubjectTransfer && wire.FromSubjectTransferId == 7 && wire.FromSubjectRelease && wire.FromSubjectReleaseId == 0 &&
              wire.FromBecomeSubject && wire.FromSubjectKind == "protectorate" && wire.FromGuaranteeIndependence && wire.FromRenounceClaims &&
              wire.ToSubjectTransfer && wire.ToSubjectTransferId == 9 && wire.ToSubjectRelease && wire.ToSubjectReleaseId == 3 &&
              wire.ToBecomeSubject && wire.ToSubjectKind == "client" && wire.ToGuaranteeIndependence && wire.ToRenounceClaims,
            "a deal command carries every new term over the network");
        var issue = new IssueUltimatumCommand { IssuerId = fra.Id, TargetId = deu.Id, TransferNamed = true, TransferSubjectId = 11, RenounceClaims = true };
        Check(NetworkCommandCodec.TryEncode(issue, out type, out json) &&
              NetworkCommandCodec.TryDecode(type, json, out decoded) && decoded is IssueUltimatumCommand sent &&
              sent.TransferNamed && sent.TransferSubjectId == 11 && sent.RenounceClaims,
            "an ultimatum command carries both new demands over the network");
        var copied = DealNegotiations.Copy(new Ultimatum.Side { BecomeSubject = true, SubjectKind = new string('x', 81) });
        Check(copied.BecomeSubject && copied.SubjectKind == "", "a kind longer than any id is not carried into a paper");

        // An ultimatum paper with the new demands, through a save.
        var world = World();
        var (ind, afg, kaz) = (Tag(world, "IND"), Tag(world, "AFG"), Tag(world, "KAZ"));
        Calm(world, ind, afg);
        Subject(world, afg, kaz, "satellite", 0.2f);
        var claimed = world.StatesOf(ind).Where(s => s.MapIndex != ind.CapitalStateMapIndex).OrderByDescending(s => s.Population).First();
        claimed.CoreTags.Add(afg.Tag);
        world.ConfigureSinglePlayer(afg.Id);
        var delivered = Ultimatum.Deliver(world, ind, afg, new Ultimatum.Demand
            { TransferNamed = true, TransferSubjectId = kaz.Id, RenounceClaims = true });
        Check(delivered.Accepted, "a demand for the subject and the title is delivered to the player (" + delivered.Note + ")");
        var desk = world.UltimatumPapers.Single(x => x.Pending);
        var hash = CampaignFingerprint.Of(world);
        var reloaded = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(world, ""), "");
        reloaded.Campaign?.AttachProvinceTopology(world.ProvinceMap?.CloneForOverrides());
        var kept = reloaded.Campaign?.UltimatumPapers.SingleOrDefault(x => x.Id == desk.Id);
        Check(reloaded.Success && kept is { TransferNamed: true, RenounceClaims: true } && kept.TransferSubjectId == kaz.Id &&
              CampaignFingerprint.Of(reloaded.Campaign) == hash, "the ultimatum paper's demands come back from a save, and hash the same");
        desk.TransferNamed = false;
        Check(CampaignFingerprint.Of(world) != hash, "the fingerprint carries the demand on the desk");
        desk.TransferNamed = true;
        var refuse = new AnswerUltimatumCommand { IssuerId = afg.Id, PaperId = desk.Id, Reply = Ultimatum.Answer.Refuse };
        refuse.Apply(world);
        Check(refuse.Outcome.Accepted && kaz.AnswersTo(afg.Id) && TerritorialClaims.TitleOf(world, afg, claimed) == TerritorialTitle.Homeland,
            "refused from the desk: nothing changes hands");
    }
}
