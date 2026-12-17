// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

public static class PeaceOfferLocalizationTests
{
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("peace offer locale: " + description);
        Console.WriteLine("PASS peace offer locale: " + description);
    }

    [TestSuite("--peace-offer-localization-only", Order = 2419, IncludeInDefaultRun = true,
        Description = "Incoming peace offer text and Situation desk share a localized, read-only view.")]
    public static void Run()
    {
        var oldLanguage = Loc.Language;
        try
        {
            var (c, proposer, recipient) = TerritorialRecoveryTests.World();
            proposer.Name = "Russia";
            var war = new StrategicWar { Id = 13, AttackerId = proposer.Id, DefenderId = recipient.Id,
                PendingOfferFromId = proposer.Id, PendingOfferIsWritten = true,
                PendingOfferExpiresDay = c.ElapsedDays + 5, LastNegotiation = "unchanged stored negotiation" };
            var demand = new PeaceDemand { WarId = war.Id, ProposerId = proposer.Id };
            war.PendingOffer = demand;
            c.Wars.Add(war);
            c.MarkWarsChanged();

            Loc.Language = "english";
            var before = CampaignFingerprint.Of(c);
            var enTitle = PeaceOffers.Title(c, war);
            var enDeadline = PeaceOffers.Deadline(c, war, 1);
            var enText = PeaceOffers.Describe(c, war);
            Check(enTitle == "Peace terms from " + proposer.DisplayName &&
                enDeadline == "Days until this offer expires: 5." &&
                enText.Contains("The proposal ends the war on the pre-war borders.") &&
                enText.Contains("four-year truce"), "English title, deadline and non-territorial treaty");

            Loc.Language = "russian";
            var ruTitle = PeaceOffers.Title(c, war);
            var ruDeadline = PeaceOffers.Deadline(c, war, 1);
            var ruQueue = PeaceOffers.Deadline(c, war, 3);
            var ruText = PeaceOffers.Describe(c, war);
            Check(ruTitle != enTitle && ruTitle == Loc.Format("peace_offer.title", proposer.DisplayName) &&
                !ruTitle.Contains("offer terms", StringComparison.OrdinalIgnoreCase) && ruDeadline != enDeadline &&
                ruQueue.Contains("2") && ruQueue.Contains("5") && ruText.Contains(Loc.Get("peace_offer.prewar")) &&
                !ruText.Contains("pre-war border") && !ruText.Contains("peace_offer."),
                "Russian title has no verb agreement, all three lines translate and queue count stays separate");
            Check(SituationReport.Read(c, recipient).Single(item => item.Id == "peace:" + war.Id).Summary == ruText,
                "Situation desk shares the translated letter");
            Check(CampaignFingerprint.Of(c) == before && war.LastNegotiation == "unchanged stored negotiation" && !war.Ended,
                "rendering two locales does not mutate the war, recorded negotiation or campaign fingerprint");

            demand.Provinces.Add(1);
            demand.Reparations = demand.TradeConcessions = demand.Demilitarise = demand.Humiliate = true;
            demand.Subjugate = "puppet";
            ruText = PeaceOffers.Describe(c, war);
            var provinceLabel = c.States.Find(s => s.MapIndex == c.ProvinceMap.ProvinceToState[1]).DisplayName;
            Check(ruText.Contains(Loc.Format("peace_offer.provinces", 1, provinceLabel)) &&
                new[] { "extra_indemnity", "extra_trade", "extra_demilitarise", "extra_humiliate" }
                    .All(key => ruText.Contains(Loc.Get("peace_offer." + key))) &&
                !ruText.Contains("your country becomes", StringComparison.OrdinalIgnoreCase),
                "Russian territory demand and all extra conditions translate");
            demand.SeparateMemberId = recipient.Id;
            Check(PeaceOffers.Title(c, war) == Loc.Format("peace_offer.title_separate", proposer.DisplayName),
                "separate offers use their own neutral title");
            war.PendingOfferIsWritten = false;
            war.PendingOfferTerms = PeaceTerms.WhitePeace;
            Check(PeaceOffers.Describe(c, war) == Loc.Format("peace_offer.legacy", proposer.DisplayName,
                  PeaceNegotiation.Description(war.PendingOfferTerms)) && !PeaceOffers.Describe(c, war).Contains(" proposes "),
                "legacy menu-format treaty uses the localized preset, not composed English");
        }
        finally { Loc.Language = oldLanguage; }
    }
}
