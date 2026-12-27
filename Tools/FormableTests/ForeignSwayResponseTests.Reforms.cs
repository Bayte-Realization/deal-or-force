// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Simulation;

internal static partial class ForeignSwayResponseTests
{
    private static void Near(float actual, float expected, string message) =>
        Require(MathF.Abs(actual - expected) < .00001f, $"{message} ({actual} vs {expected})");

    private static void ChannelReforms()
    {
        var c = World();
        c.Defines.SwayPartiesEnabled = true;
        var home = c.Nations[0];
        var actor = c.Nations[1];
        var row = home.SwayStakes[0];
        var publicParty = ForeignSwayCatalog.Programme("party_support");
        var hidden = ForeignSwayCatalog.Programme("covert_funding");
        var advisers = ForeignSwayCatalog.Programme("advisers");
        var funds = ForeignSwayCatalog.Programme("investment");
        var disclosure = PoliticalPolicyCatalog.Find("party_finance_disclosure");
        var screening = PoliticalPolicyCatalog.Find("foreign_investment_screening");
        var training = PoliticalPolicyCatalog.Find("domestic_training");
        var party = new Party { Id = "SRA.p1" };
        row.Programmes = publicParty.Bit;
        row.BackedPartyId = party.Id;
        float watch = .75f;
        float backing = ForeignSway.PartyBacking(c, home, party, out _);
        float before = ForeignSway.ExposureRate(c, hidden, actor, home, ref watch);
        float open = ForeignSway.ExposureRate(c, publicParty, actor, home, ref watch);
        Require(before > 0 && open > 0 && backing > 0, "test covers a paid party channel");
        float cash = home.Treasury;
        Require(PoliticalPolicies.Adopt(c, home, disclosure), "paid disclosure");
        Near(home.Treasury, cash - home.Gdp * .00005f, "paid the stated cost");
        Require(!PoliticalPolicies.Adopt(c, home, training), "one national reform period");
        Near(ForeignSway.GrowthFactor(c, home, publicParty), .45f, "public party reach");
        Near(ForeignSway.GrowthFactor(c, home, hidden), .45f, "covert party reach");
        Near(ForeignSway.GrowthFactor(c, home, advisers), 1f, "unrelated advisers");
        Near(ForeignSway.PartyBacking(c, home, party, out var first), backing * .45f, "only new foreign appeal");
        Require(first == actor.Id && row.Stake == 60, "keeps existing distribution");
        Near(ForeignSway.ExposureRate(c, hidden, actor, home, ref watch), before * 1.6f, "hidden channel audit");
        Near(ForeignSway.ExposureRate(c, publicParty, actor, home, ref watch), open, "disclosed donations");
        DomesticCrisesTests.Day(c, 118);
        row.Programmes = funds.Bit;
        row.BackedPartyId = "";
        row.InvestmentWeeksLeft = 5;
        row.Lent = .75f;
        CampaignDiplomacy.Get(c, 0, 1).TradeAgreement = true;
        float credit = NationalModifiers.Of(home, "credit_capacity");
        Require(PoliticalPolicies.Adopt(c, home, screening) && home.Laws.Count == 1, "screening replaces disclosure");
        Near(NationalModifiers.Of(home, "credit_capacity"), credit - .02f, "credit capacity");
        Near(ForeignSway.GrowthFactor(c, home, funds), .35f, "screening");
        Near(ForeignSway.GrowthFactor(c, home, hidden), 1f, "disclosure repealed");
        var due = row.Lent * c.Defines.SwayDebtRepayWeekly;
        var lenderCash = actor.Treasury;
        ForeignSway.Review(c, home, false);
        Require(row.InvestmentWeeksLeft == 4 && due > 0, "investment continues and loan is still due");
        Near(row.Lent, .75f - due, "only the ordinary instalment reduces principal");
        Near(actor.Treasury, lenderCash + due, "the creditor received the instalment");
        var restored = Restore(c);
        Near(ForeignSway.GrowthFactor(restored, restored.Nations[0], funds), .35f, "preserved by snapshot");
        Require(!PoliticalPolicies.Adopt(restored, restored.Nations[0], training), "snapshot keeps reform cooldown");
        DomesticCrisesTests.Day(c, 208);
        row.Programmes = advisers.Bit;
        row.InvestmentWeeksLeft = 0;
        CampaignDiplomacy.Get(c, 0, 1).Opinion = 50;
        float xp = home.ArmyExperience;
        Require(PoliticalPolicies.Adopt(c, home, training), "national instructors");
        Near(ForeignSway.GrowthFactor(c, home, advisers), .25f, "adviser reach");
        ForeignSway.Review(c, home, false);
        Near(home.ArmyExperience, xp + advisers.ArmyExperienceWeekly * .25f, "adviser benefit also falls");
        c.Defines.SwayResponsesEnabled = false;
        Near(ForeignSway.GrowthFactor(c, home, advisers), 1f, "disabled protection cannot affect growth");
        DomesticCrisesTests.Day(c, 299);
        Require(!PoliticalPolicies.Adopt(c, home, screening), "no purchase while disabled");
        Require(PoliticalPolicies.Adopt(c, home, PoliticalPolicyCatalog.Find("foreign_influence_open")), "repeal while disabled");
    }

    private static void ReformAdvice()
    {
        var c = World();
        var home = c.Nations[0];
        var row = home.SwayStakes[0];
        var link = CampaignDiplomacy.Get(c, 0, 1);
        link.Opinion = 15f;
        row.Programmes = ForeignSwayCatalog.Programme("covert_funding").Bit;
        row.ProgrammesSinceDay = 0;
        row.WeeklyDelta = .5f;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "AI cannot see secret donors");
        row.Programmes |= ForeignSwayCatalog.Programme("advisers").Bit;
        row.ProgrammesSinceDay = 1;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "first four weeks");
        row.ProgrammesSinceDay = 0;
        link.Opinion = 100f;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "high trust is not hostile pressure");
        link.Opinion = 15f;
        link.Stance = DiplomaticStance.Allied;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "no automatic ban on allied instruction");
        link.Stance = DiplomaticStance.Neutral;
        row.Programmes |= ForeignSwayCatalog.Programme("investment").Bit;
        row.InvestmentWeeksLeft = 12;
        link.TradeAgreement = true;
        Require(ForeignSway.RecommendedLaw(c, home)?.Id == "foreign_investment_screening",
            "trade raises investment pressure and local instruction has a cost");
        row.InvestmentWeeksLeft = 1;
        var law = ForeignSway.RecommendedLaw(c, home);
        Require(law?.Id == "domestic_training", "AI disregards secret donors and an expiring investment");
        home.Treasury = 0;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "no unfunded proposal");
        Require(!PoliticalPolicies.Adopt(c, home, law), "AI still has to pay");
        home.Treasury = 100;
        Require(PoliticalPolicies.Adopt(c, home, law), "possible when funded");
        row.Programmes = 0;
        DomesticCrisesTests.Day(c, 390);
        Require(ForeignSway.RecommendedLaw(c, home) == null, "one year of policy continuity");
        DomesticCrisesTests.Day(c, 394);
        Require(ForeignSway.RecommendedLaw(c, home)?.Default == true, "reviews obsolete costs");
        row.Programmes = ForeignSwayCatalog.Programme("advisers").Bit;
        row.WeeklyDelta = -.1f;
        Require(ForeignSway.RecommendedLaw(c, home) == null, "pressure still present even when law works");
    }

    private static void ReformMods()
    {
        using var doc = JsonDocument.Parse("""
            {
              "local_training": {"category":"Foreign influence","sway_reach":"military","sway_growth":0.1},
              "party_finance_disclosure": {"sway_reach":"not a reach"},
              "foreign_influence_open": {"sway_reach":"party","sway_growth":0},
              "no_channel": {"category":"Foreign influence","sway_growth":0.1},
              "oversized": {"category":"Foreign influence","sway_reach":"elites","sway_exposure":11},
              "wrong_slot": {"category":"Labour","sway_reach":"party"}
            }
            """);
        try
        {
            var errors = new List<string>();
            PoliticalPolicyCatalog.MergeLaws(doc.RootElement, errors);
            Require(errors.Count == 5 && PoliticalPolicyCatalog.Find("no_channel") == null &&
                PoliticalPolicyCatalog.Find("party_finance_disclosure").SwayReach == "party" &&
                PoliticalPolicyCatalog.Find("foreign_influence_open").SwayGrowth == 1, "bad overlays rejected atomically");
            var c = World();
            Require(PoliticalPolicies.Adopt(c, c.Nations[0], PoliticalPolicyCatalog.Find("local_training")), "mod law can be enacted");
            Near(ForeignSway.GrowthFactor(c, c.Nations[0], ForeignSwayCatalog.Programme("advisers")), .1f, "mod controls channel");
        }
        finally { PoliticalPolicyCatalog.ResetCatalog(); }
    }
}
