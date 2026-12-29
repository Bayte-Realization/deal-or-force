// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

internal static partial class ResearchBureaus
{
    private static float Points(Nation nation, string topic) => nation.ResearchProgress.GetValueOrDefault(topic);

    // Treasury and project balances are singles. A nominal debit can otherwise
    // vanish into a large balance, or produce a different credit at the other end.
    private static bool Transferable(float from, float to, float amount)
    {
        if (!(amount > 0) || !float.IsFinite(amount)) return false;
        return (double)from - (from - amount) == amount && (double)(to + amount) - to == amount;
    }

    // Quote once, rounding down to an amount exactly representable at both ends.
    // If a later budget or research tick invalidates that quote, refuse to change it.
    private static float Quote(float from, float to, double ceiling)
    {
        if (ceiling is not (> 0 and <= float.MaxValue) || !float.IsFinite(from) || !float.IsFinite(to)) return 0;
        bool Fits(float value) => value <= ceiling && Transferable(from, to, value);
        var credit = (float)(to + ceiling);
        if ((double)credit - to > ceiling) credit = MathF.BitDecrement(credit);
        var amount = (float)((double)credit - to);
        if (Fits(amount)) return amount;
        var debit = (float)(from - ceiling);
        if ((double)from - debit > ceiling) debit = MathF.BitIncrement(debit);
        amount = (float)((double)from - debit);
        return Fits(amount) ? amount : 0;
    }

    private static float? CivilCharge(Campaign c, Nation customer)
    {
        float civil = DiplomaticActs.Cost(c, customer, Cooperation);
        if (!float.IsFinite(civil) || civil < 0) return null;
        // Never turn an unrepresentable positive charge into a free renewal.
        float debit = Quote(customer.Treasury, 0, civil);
        return debit > 0 ? debit : civil;
    }

    private static double SaleCeiling(float civil, float factor, float units, (float Own, float Offered) work) =>
        civil * (double)factor * units / ((double)work.Own + work.Offered);

    private static BureauCase MakeOffer(Campaign c, Parties parties, CampaignEventDefinition card, TechnologyDefinition topic)
    {
        var (a, b) = parties;
        var seat = a.ResearchBureau;
        float own = seat.Work, offered = b.ResearchBureau.Work;
        if ((own, offered) is not (> 0, > 0) || !float.IsFinite(own + offered)) return null;
        int deadline = Math.Min(seat.Until, c.ElapsedDays + card.DecisionDays);
        if (deadline <= c.ElapsedDays + 1) return null;
        if (CivilCharge(c, a) is not float civil) return null;
        float units = Quote(Points(b, topic.Id), Points(a, topic.Id), offered);
        double value = SaleCeiling(civil, card.Bureau.PriceFactor, units, (own, offered));
        float payment = Quote(a.Treasury, b.Treasury, value);
        return new BureauCase
        {
            Customer = a.Id, Partner = b.Id, Topic = topic.Id, EventId = card.Id,
            Signed = seat.Signed, Until = seat.Until, Separation = c.ElapsedDays, Date = c.Date,
            CustomerWork = own, PartnerWork = offered, PriceFactor = card.Bureau.PriceFactor,
            CivilCost = civil, Tariff = BureauTariff.Of(c.Defines), Units = units, Payment = payment,
            Step = BureauRule.Offer, Deadline = deadline
        };
    }

    // A check only. No proposal is sent, and a reader cannot sign for either government.
    internal static string Refusal(Campaign c, PendingCampaignEvent item, int index)
    {
        var paper = item.Bureau;
        if (index == paper.Decline) return "";
        if ((uint)index >= (uint)paper.Decline || !Current(c, item)) return Loc.Get("bureau.changed");
        var pair = Parties.From(c, paper);
        if (paper.Step == BureauRule.Offer && !TimeToReply(c, paper, pair.Partner, index))
            return Loc.Get("bureau.no_time");
        if (!ValidTariff(c, paper)) return Loc.Get("bureau.price_changed");
        return paper.ActionFor(index) == BureauRule.Civil
            ? CivilRefusal(c, paper, pair) : PurchaseRefusal(c, paper, pair);
    }

    private static bool ValidTariff(Campaign c, BureauCase paper) =>
        float.IsFinite(paper.CivilCost) && paper.CivilCost >= 0 && BureauTariff.Of(c.Defines) == paper.Tariff;

    private static bool TimeToReply(Campaign c, BureauCase paper, Nation partner, int index)
    {
        var root = EventCatalog.Find(paper.EventId);
        var reply = BureauRule.Reply(root, index);
        if (reply == null || !reply.Eligible(c, partner)) return false;
        int delay = root.Options[index].NextDays;
        return delay < reply.DecisionDays && c.ElapsedDays + delay < paper.Until;
    }

    private static bool DiplomacyEnabled(Campaign c) =>
        !c.Defines.FeatureCommands.TryGetValue(nameof(DiplomaticActCommand), out var gate) ||
        string.IsNullOrWhiteSpace(gate) || c.FeatureEnabled(gate);

    private static string CivilRefusal(Campaign c, BureauCase paper, Parties pair)
    {
        var (buyer, partner) = pair;
        if (buyer.Treasury < paper.CivilCost) return Loc.Get("bureau.no_funds");
        if (paper.CivilCost > 0 && !Transferable(buyer.Treasury, 0, paper.CivilCost))
            return Loc.Get("bureau.precision");
        if (paper.Tariff.Days <= 0 || !DiplomacyEnabled(c)) return Loc.Get("bureau.changed");
        int wait = DiplomaticActs.AvailableDay(buyer, Cooperation, partner.Id) - c.ElapsedDays;
        if (wait > 0) return Loc.Format("bureau.wait", wait);
        return DiplomaticActs.ResearchRenewalRefusal(c, buyer, partner, paper);
    }

    private static string PurchaseRefusal(Campaign c, BureauCase paper, Parties pair)
    {
        var (buyer, seller) = pair;
        if (!Ultimatum.CanNegotiateDeal(c, seller, buyer, out var reason)) return reason;
        string clause = Ultimatum.ClauseRefusal(c, seller, buyer, "tech_transfer");
        if (clause.Length != 0) return clause;
        if (buyer.Treasury < paper.Payment || paper.Payment > buyer.Treasury * c.Defines.DealMaxTreasuryShare)
            return Loc.Get("bureau.no_funds");
        float mine = Points(buyer, paper.Topic), theirs = Points(seller, paper.Topic);
        if (!ExactSale(paper, pair, mine, theirs)) return Loc.Get("bureau.precision");
        if (mine + paper.Units >= TechnologyCatalog.Of(paper.Topic).Cost) return Loc.Get("bureau.no_room");
        return "";
    }

    private static bool ExactSale(BureauCase paper, Parties pair, float mine, float theirs)
    {
        if (paper.Units > paper.PartnerWork || paper.Units > theirs - pair.Partner.ResearchBureau.Baseline)
            return false;
        double ceiling = SaleCeiling(paper.CivilCost, paper.PriceFactor, paper.Units,
            (paper.CustomerWork, paper.PartnerWork));
        if (paper.Payment > ceiling) return false;
        return Transferable(theirs, mine, paper.Units) &&
            Transferable(pair.Customer.Treasury, pair.Partner.Treasury, paper.Payment);
    }

    private static bool Settle(Campaign c, BureauCase paper)
    {
        var (buyer, seller) = Parties.From(c, paper);
        if (paper.Step == BureauRule.Civil)
            return DiplomaticActs.RenewResearch(c, buyer, seller, paper);
        // Refusal verified the actual deltas immediately before settlement.
        // No technology is granted. Completion remains the weekly research system's job.
        buyer.Treasury -= paper.Payment;
        seller.Treasury += paper.Payment;
        MoneyLedger.Transfer(buyer, seller, MoneyFlow.Diplomacy, paper.Payment);
        buyer.ResearchProgress[paper.Topic] += paper.Units;
        seller.ResearchProgress[paper.Topic] -= paper.Units;
        return true;
    }
}
