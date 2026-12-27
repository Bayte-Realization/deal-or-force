using System;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class PeaceMilitarySettlementTests
{
    private static void VerifyReviews(bool attacking)
    {
        foreach (var whole in new[] { false, true })
        foreach (var terms in Enum.GetValues<PeaceTerms>().Where(t => t != PeaceTerms.FieldVictory))
            ReviewBeforeSigning(attacking, whole, terms);
        StaleCommand(attacking, twoPeople: false);
        StaleCommand(attacking, twoPeople: true);
        IndependentFront(attacking, tracked: true);
        IndependentFront(attacking, tracked: false);
    }

    private static void ReviewBeforeSigning(bool attacking, bool whole, PeaceTerms terms)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        c.Defines.PeaceWholeRegions = whole;
        c.FeatureOverrides["land_arrangements"] = true;
        Occupy(c, 10, 1);
        Occupy(c, 13, 1);
        c.ProvinceOccupation[10] = .01f;
        c.ProvinceOccupation[13] = .01f;
        var owners = c.ProvinceMap.ProvinceToNation.ToArray();
        var control = c.ProvinceController.ToArray();
        var occupation = c.ProvinceOccupation.ToArray();
        var revision = c.MapRevision;
        var before = CampaignFingerprint.Of(c);
        Loc.Language = "english";
        var forecast = PeaceReview.Read(c, war, 0, terms);
        var english = forecast.Describe(c, war, c.Nations[0]);
        Loc.Language = "russian";
        var local = PeaceReview.Read(c, war, 0, terms);
        var russian = local.Describe(c, war, c.Nations[0]);
        string name = $"review {terms}, whole={whole}, attacking={attacking}";
        Check(english.Length > 0 && russian.Length > 0 && !english.Contains("peace.review.") &&
            !russian.Contains("peace.review.") && local.Revision == forecast.Revision,
            name + " language-independent signature");
        Check(!war.Ended && c.MapRevision == revision && before == CampaignFingerprint.Of(c) &&
            occupation.SequenceEqual(c.ProvinceOccupation) && control.SequenceEqual(c.ProvinceController) &&
            owners.SequenceEqual(c.ProvinceMap.ProvinceToNation), name + " read only");
        PeaceNegotiation.Resolve(c, war, 0, terms, requireAcceptance: false);
        Check(war.Ended && war.WinnerId == forecast.Victor &&
            Math.Abs(war.Reparations - forecast.Indemnity) < .000001f, name + " correct victor and indemnity");
        foreach (var (p, row) in forecast.Outcome.Changes)
        {
            owners[p] = (ushort)row.NewOwner;
            control[p] = (ushort)row.NewController;
        }
        Check(!forecast.Outcome.MinimumOnly && war.AnnexedProvinces == forecast.Outcome.Transfers.Count &&
            control.SequenceEqual(c.ProvinceController) && owners.SequenceEqual(c.ProvinceMap.ProvinceToNation),
            name + " every owner and every garrison");
    }

    private static void StaleCommand(bool attacking, bool twoPeople)
    {
        var c = World(attacking, counterattack: false);
        var war = c.Wars[0];
        war.WarScore = attacking ? 100 : -100;
        c.ConfigureSinglePlayer(0);
        c.Nations[1].IsHuman = twoPeople;
        var terms = PeaceTerms.EnforceDemands;
        var expected = PeaceReview.Read(c, war, 0, terms);
        Check(expected.RequiresAnswer == twoPeople && expected.Outcome.Transfers.Count == 4 &&
            PeaceReview.Block(c, war, c.Nations[0], terms).Length == 0, "the submitted forecast has a recipient");
        var offer = new ProposePeaceCommand { WarId = war.Id, IssuerId = 0, Terms = terms, ReviewedBorder = expected.Revision };
        if (twoPeople) offer.Apply(c);
        ICampaignCommand command = twoPeople
            ? new AnswerPeaceOfferCommand { WarId = war.Id, IssuerId = 1, Accept = true, ReviewedBorder = expected.Revision }
            : offer;
        if (!NetworkCommandCodec.TryEncode(command, out var type, out var json) ||
            !NetworkCommandCodec.TryDecode(type, json, out var arrived)) throw new InvalidOperationException("peace wire");
        // The map revision has not changed but the garrison no longer qualifies.
        c.ProvinceOccupation[9] = 0;
        arrived.Apply(c);
        Check(!war.Ended && war.PendingOfferFromId == (twoPeople ? 0 : -1) &&
            war.LastNegotiation == Loc.Get("peace.review.changed") &&
            c.ProvinceMap.ProvinceToNation[9] == 2, "stale " + type + " cannot sign over a changed occupation");
        c.ProvinceOccupation[9] = 1;
        arrived.Apply(c);
        Check(war.Ended && war.AnnexedProvinces == 4 && c.ProvinceMap.ProvinceToNation[9] == 1,
            "network round trip of " + type + " signs the original border after review");
    }

    private static void IndependentFront(bool attacking, bool tracked)
    {
        var c = World(attacking, counterattack: false, allied: true);
        var war = c.Wars[0];
        war.AttackerAllies.Clear();
        war.DefenderAllies.Clear();
        var second = new StrategicWar { Id = 42, AttackerId = 2, DefenderId = 1, StartedDay = -120 };
        c.Wars.Add(second);
        c.MarkWarsChanged();
        second.OriginalController[10] = 2;
        if (tracked) war.OriginalController[10] = 2;
        c.SetProvinceController(10, 3);
        var review = PeaceReview.Read(c, war, 0, PeaceTerms.EnforceDemands);
        Check(!review.Outcome.Changes.ContainsKey(10) && review.Outcome.Transfers.Count == 3,
            "a separate front is excluded when estimating a whole region");
        PeaceNegotiation.Resolve(c, war, 0, PeaceTerms.EnforceDemands, requireAcceptance: false);
        Check(war.Ended && !second.Ended && c.ProvinceMap.ProvinceToNation[10] == 2 &&
            c.ProvinceController[10] == 3 && war.AnnexedProvinces == 3,
            "a separate front survives the actual signature");
    }
}
