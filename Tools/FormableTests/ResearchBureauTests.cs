// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class ResearchBureauTests
{
    private const string Topic = "industrial_automation";
    private const string Invitation = "era_late_cold_war_design_bureau";
    private const DiplomaticAct Cooperation = DiplomaticAct.ResearchCooperation;
    private enum Seat { Observer, ThirdCountry }

    [TestSuite("--research-bureau-only", IncludeInDefaultRun = false,
        Description = "Two signatures, joint research, one archive, no duplicate sale")]
    internal static void Run()
    {
        string language = Loc.Language;
        try
        {
            Loc.Language = "english";
            ModRules();
            DistinctAgreements();
            Split();
            Civil();
            Buy();
            InvalidOffers();
            Automatic(Seat.Observer);
            Automatic(Seat.ThirdCountry);
            Console.WriteLine("PASS research bureau contracts, consent, arithmetic, AI and reload");
        }
        finally { Loc.Language = language; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Research bureau " + detail);
    }

    private static void Day(Campaign c, int day)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        c.Date = new GameDate(1986, 1, 1);
        c.Date.Advance(day * 24);
    }

    private static Campaign Setup(bool signed = true)
    {
        var c = ExclaveSupplyTests.Rack();
        c.MapId = MapCatalog.ActiveMapId;
        c.ScenarioMeta = new ScenarioMetadata { EraSet = LateModernEra.SetId, Era = "late_cold_war" };
        LateModernEra.Start(c);
        c.ConfigureSinglePlayer(0);
        c.AddHumanSeat(1);
        Day(c, 0);
        c.Defines.DiplomacyReferenceIncome = 0;
        c.Defines.DiplomaticActCost = 1;
        c.Defines.DiplomaticActCooldownDays = 1;
        c.Defines.EventIntervalDays = 0;
        c.Defines.ResearchBasePerWeek = 1;
        c.Defines.ResearchGdpWeight = 0;
        c.Defines.ResearchInstabilityPenalty = 0;
        c.Defines.ResearchUseShare = 0;
        var a = c.Nations[0];
        var b = c.Nations[1];
        AllianceSystem.Sign(c, CampaignDiplomacy.Get(c, 0, 1), a, b);
        foreach (var n in c.Nations)
        {
            new SetResearchCommand { IssuerId = n.Id, TechnologyId = Topic }.Apply(c);
            n.ResearchProgress[Topic] = 4;
        }
        if (!signed) return c;
        new DiplomaticActCommand { IssuerId = 0, TargetId = 1, Step = DiplomaticActStep.Propose, Act = Cooperation }.Apply(c);
        Check(a.ResearchBureau == null && b.ResearchBureau == null, "an unanswered request created rights");
        new DiplomaticActCommand { IssuerId = 1, TargetId = 0, Step = DiplomaticActStep.Accept, Act = Cooperation }.Apply(c);
        Check(a.ResearchBureau?.Customer == 0 && b.ResearchBureau?.Partner == 1, "signed contract");
        Day(c, 2);
        ResearchSystem.Tick(c);
        Check(a.ResearchBureau.Work > 0 && b.ResearchBureau.Work > 0 && !Busy(c), "work while still allied");
        return c;
    }

    private static bool Busy(Campaign c) => c.PendingEvents.Any(x => x.Bureau != null) ||
        c.ScheduledEvents.Any(x => x.Bureau != null);

    private static void Break(Campaign c) =>
        new BreakAllianceCommand { IssuerId = 1, TargetId = 0 }.Apply(c);

    private static PendingCampaignEvent Due(Campaign c, int day)
    {
        Day(c, day);
        EventChains.RaiseDue(c);
        return c.PendingEvents.Single(x => x.Bureau != null);
    }

    private static void Answer(Campaign c, PendingCampaignEvent item, int index, Nation actor = null) =>
        new ResolveCampaignEventCommand
        {
            IssuerId = actor?.Id ?? item.NationId, EventId = item.Id, OptionIndex = index
        }.Apply(c);

    private static void ModRules()
    {
        const string rule = """
        {"mock_bureau":{"title":"Archive", "description":"Trial", "era":"late_cold_war",
          "weight":0, "decision_days":11, "chronicle":"era_choice",
          "research_bureau":{"role":"offer","price_factor":2,"categories":["industry"]},
          "options":[{"title":"Extend","next":"civil","next_days":1},
                     {"title":"Buy","next":"sale","next_days":2},{"title":"Divide"}]}}
        """;
        var errors = new List<string>();
        var loaded = EventCatalog.Read(rule, errors).Single();
        Check(errors.Count == 0 && loaded.DecisionDays == 11 && loaded.Bureau.PriceFactor == 2 &&
            loaded.Bureau.Categories.Single() == "industry", "data overlay");
        foreach (string bad in new[]
        {
            rule.Replace("\"Buy\"", "\"Buy\",\"effects\":{\"treasury\":20}"),
            rule.Replace("\"price_factor\":2", "\"price_factor\":-2"),
            rule.Replace("\"weight\":0", "\"weight\":1"),
            rule.Replace("\"next\":\"sale\"", "\"next\":\"civil\"")
        })
        {
            errors.Clear();
            Check(EventCatalog.Read(bad, errors).Count == 0 && errors.Count > 0, "unsafe mod rule");
        }
    }

    private static void DistinctAgreements()
    {
        var plain = Setup(false);
        var root = EventCatalog.Find(Invitation);
        Check(root?.Weight == 0 && EventSystem.RaiseDefinition(plain, 0, root) == null, "invented case");
        Break(plain);
        Check(!Busy(plain), "parallel topics without a contract");
        var c = Setup();
        var a = c.Nations[0];
        var b = c.Nations[1];
        var third = new Nation { Id = 2, MapIndex = 102, Tag = "EX2", Population = 10_000, CurrentResearch = Topic };
        c.Nations.Add(third);
        var relation = CampaignDiplomacy.Get(c, 1, 2);
        AllianceSystem.Sign(c, relation, b, third);
        Check(DiplomaticActs.Accept(c, relation, b, third, Cooperation), "second pact");
        Check(b.ResearchBureau?.Customer == a.Id && third.ResearchBureau == null, "double assignment A-B-C");
        AllianceSystem.Break(c, b, third, out _);
        Check(!Busy(c) && b.ResearchBureau != null, "wrong alliance opened the archive");
        Break(c);
        Check(c.ScheduledEvents.Count(x => x.Bureau != null) == 1, "missing or doubled archive");
        var hostile = Setup();
        AllianceSystem.Break(hostile, hostile.Nations[0], hostile.Nations[1], out _, peaceful: false);
        Check(!Busy(hostile), "forced rupture");
    }

    private static void Split()
    {
        var c = Setup();
        var b = c.Nations[1];
        b.ResearchProgress[Topic] += 7; // A separate licence after signing.
        Day(c, 9);
        ResearchSystem.Tick(c);
        var old = Balances(c);
        Break(c);
        var menu = Due(c, 10);
        Check(menu.Bureau.PartnerWork == b.ResearchBureau.Work && menu.Bureau.PartnerWork < 3,
            "a licence or pre-contract work entered the archive");
        CheckInventory(c, menu);
        Answer(c, menu, 1, b);
        Answer(c, menu, -1);
        Check(Busy(c) && old == Balances(c), "foreign or invalid command");
        Answer(c, menu, 2);
        Answer(c, menu, 1);
        Check(!Busy(c) && old == Balances(c), "split changed either account");
    }

    private static void CheckInventory(Campaign c, PendingCampaignEvent menu)
    {
        ulong fp = CampaignFingerprint.Of(c);
        foreach (var language in new[] { "russian", "english" })
        {
            Loc.Language = language;
            var text = ResearchBureaus.Article(c, menu);
            Check(text.Contains(c.Nations[0].DisplayName), "customer missing from inventory");
            Check(text.Contains(c.Nations[1].DisplayName), "partner missing from inventory");
            Check(text.Contains("1986") && !text.Contains("bureau."), "incomplete translated inventory");
            for (int i = 0; i < 3; i++)
                Check(!ResearchBureaus.Summary(c, menu, i).Contains("bureau."), "untranslated terms");
        }
        Check(fp == CampaignFingerprint.Of(c), "reading changed the campaign");
    }

    private static (float Buyer, float Seller, float OwnWork, float PartnerWork) Balances(Campaign c) =>
        (c.Nations[0].Treasury, c.Nations[1].Treasury,
            c.Nations[0].ResearchProgress[Topic], c.Nations[1].ResearchProgress[Topic]);

    private static void Civil()
    {
        var c = Setup();
        c.Defines.DiplomaticActCost = .009667689f;
        c.Nations[0].Treasury = 29.654844f;
        Break(c);
        var first = Due(c, 3);
        var old = Balances(c);
        Answer(c, first, 0);
        Check(Balances(c) == old, "charged before civil consent");
        var reply = Due(c, 4);
        Check(reply.NationId == 1 && reply.Bureau.Step == BureauRule.Civil, "wrong civil recipient");
        Answer(c, reply, 0);
        float cost = first.Bureau.CivilCost;
        Check(cost > 0 && cost <= c.Defines.DiplomaticActCost, "renewal quote outside tariff");
        Check((double)old.Buyer - c.Nations[0].Treasury == cost, "renewal debit differs from quote");
        Check(Balances(c) == (old.Buyer - cost, old.Seller, old.OwnWork, old.PartnerWork),
            "renewal transferred work or credited a partner");
        Check(!Busy(c), "signed renewal stayed on desk");
        Check(c.Nations.All(n => n.Modifiers.Single(m => m.Id == "research_cooperation").ExpiresDay ==
                c.ElapsedDays + c.Defines.DiplomaticActDays), "renewal term");
    }

    private static Campaign Reload(Campaign c)
    {
        const string mod = "bureau-archive";
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, mod), mod);
        Check(restored.Success, restored.Warning);
        var copy = restored.Campaign;
        if (copy.ProvinceMap == null) copy.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Check(c.Nations[0].ResearchBureau == copy.Nations[0].ResearchBureau &&
              c.Nations[1].ResearchBureau == copy.Nations[1].ResearchBureau, "lost the agreement on load");
        return copy;
    }

    private static void Buy()
    {
        var c = Reload(Setup());
        Break(c);
        c = Reload(c);
        var first = Due(c, 3);
        var old = Balances(c);
        Answer(c, first, 1);
        Answer(c, first, 1);
        Check(Balances(c) == old && c.ScheduledEvents.Count(x => x.Bureau != null) == 1, "paid twice at offer");
        Due(c, 4);
        c = Reload(c);
        var reply = c.PendingEvents.Single(x => x.Bureau != null);
        var p = reply.Bureau;
        Check(p.Step == BureauRule.Sale && p.Payment > 0 && p.Units > 0, "missing resale terms");
        var a = c.Nations[0];
        var b = c.Nations[1];
        int debit = MoneyLedger.FlowCount + (int)MoneyFlow.Diplomacy;
        float prior = a.LedgerWeek[debit];
        string why = ResearchBureaus.Refusal(c, reply, 0);
        Check(why == "", "sale blocked " + why);
        Answer(c, reply, 0);
        Answer(c, reply, 0);
        var now = Balances(c);
        Check(!Busy(c), "signed sale stayed on desk");
        Check(old.Buyer - (double)now.Buyer == p.Payment, "incorrect or repeated buyer debit");
        Check((double)now.Seller - old.Seller == p.Payment, "incorrect seller credit");
        Check(prior - (double)a.LedgerWeek[debit] == p.Payment, "missing buyer ledger entry");
        Check(b.LedgerWeek[(int)MoneyFlow.Diplomacy] == p.Payment, "missing seller ledger entry");
        Check((double)now.OwnWork - old.OwnWork == p.Units, "incorrect research credit");
        Check(old.PartnerWork - (double)now.PartnerWork == p.Units, "incorrect research debit");
        Check(now.PartnerWork >= 4, "sold progress predating the contract");
        Check(!a.HasTechnology(Topic) && !b.HasTechnology(Topic), "sale granted a technology");
    }

    private static void InvalidOffers()
    {
        RejectSale("decline", null, 1);
        RejectSale("price", (c, _) => c.Defines.DiplomaticActCost *= 2);
        RejectSale("funds", (c, _) => c.Nations[0].Treasury = 0);
        RejectSale("precision", (c, _) => c.Nations[1].Treasury = 1e20f);
        RejectSale("alliance", (c, _) =>
        {
            AllianceSystem.Sign(c, CampaignDiplomacy.Get(c, 0, 1), c.Nations[0], c.Nations[1]);
            Break(c);
        });
        RejectSale("era", (c, _) => c.HistoricalEra = null);
        RejectSale("topic", (c, _) =>
            new SetResearchCommand { IssuerId = 1, TechnologyId = "digital_education" }.Apply(c));
        RejectSale("expired", (c, reply) => Day(c, reply.ExpiresDay));
        RejectSale("war", (c, _) => CampaignDiplomacy.Get(c, 0, 1).Stance = DiplomaticStance.AtWar);
        RejectSale("embargo", (c, _) => CampaignDiplomacy.Get(c, 0, 1).EmbargoByA = true);
    }

    private static void RejectSale(string reason, Action<Campaign, PendingCampaignEvent> change, int index = 0)
    {
        var c = Setup();
        Break(c);
        Answer(c, Due(c, 3), 1);
        var reply = Due(c, 4);
        change?.Invoke(c, reply);
        var old = Balances(c);
        Answer(c, reply, index);
        Check(Balances(c) == old, "stale transaction " + reason);
        Answer(c, reply, 1);
        Check(!Busy(c), "stuck transaction " + reason);
    }

    private static Campaign AutomaticWorld(Seat seat)
    {
        var c = Setup();
        if (seat == Seat.Observer) c.ObserverMode = true;
        else
        {
            c.Nations.Add(new Nation { Id = 2, MapIndex = 102, Tag = "EX2", Population = 10_000 });
            c.ConfigureSinglePlayer(2);
            Check(!c.Nations[0].IsHuman && !c.Nations[1].IsHuman && !c.NobodyPlays, "AI seats");
        }
        var rng = c.Random.State;
        Break(c);
        Day(c, 3);
        EventChains.RaiseDue(c);
        Day(c, 4);
        EventChains.RaiseDue(c);
        Check(rng == c.Random.State, "automatic answer consumed a draw");
        Check(!Busy(c) && c.Nations[0].ResearchBureau == null, "automatic case did not close");
        Check(c.Chronicle.Entries.Any(e => e.Kind == "era_choice"), "unrecorded automatic answer");
        return c;
    }

    private static void Automatic(Seat seat)
    {
        var left = AutomaticWorld(seat);
        var right = AutomaticWorld(seat);
        Check(Balances(left) == Balances(right) && CampaignFingerprint.Of(left) == CampaignFingerprint.Of(right),
            "different answers on identical inputs");
        Console.WriteLine($"PASS research bureau automatic observer={seat == Seat.Observer} {CampaignFingerprint.Of(left):X16}");
    }
}
