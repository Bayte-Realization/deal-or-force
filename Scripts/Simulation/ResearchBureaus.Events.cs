// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

internal static partial class ResearchBureaus
{
    private static bool Bound(BureauCase paper, Parties parties)
    {
        var (a, b) = parties;
        return a?.ResearchBureau is { } seat && Same(seat, b?.ResearchBureau) &&
            seat.Agreement == paper.Agreement && (seat.Step, seat.Separation) == (paper.Step, paper.Separation) &&
            (seat.Work, b.ResearchBureau.Work) == (paper.CustomerWork, paper.PartnerWork);
    }

    private static bool Current(Campaign c, PendingCampaignEvent item) =>
        Current(c, item.Bureau, item.NationId, EventSystem.PendingEraChoice(c.NationById(item.NationId), item));

    private static bool Current(Campaign c, BureauCase paper, int recipient, CampaignEventDefinition card)
    {
        if (recipient != paper.Recipient || card?.Bureau?.Step != paper.Step) return false;
        if (!Enabled(c) || c.ElapsedDays >= Math.Min(paper.Deadline, paper.Until)) return false;
        var parties = Parties.From(c, paper);
        return Bound(paper, parties) && ValidChapter(c, paper, parties, card);
    }

    private static bool ValidChapter(Campaign c, BureauCase paper, Parties parties, CampaignEventDefinition card)
    {
        var root = EventCatalog.Find(paper.EventId);
        if (root?.Bureau?.PriceFactor != paper.PriceFactor ||
            card != (paper.Step == BureauRule.Offer ? root : BureauRule.Reply(root, paper.Step - 1))) return false;
        var bond = CampaignDiplomacy.Peek(c, parties.Customer.Id, parties.Partner.Id);
        return parties.Ready(c, bond, root, TechnologyCatalog.Of(paper.Topic)) &&
            card.Eligible(c, c.NationById(paper.Recipient));
    }

    private static void Finish(Campaign c, BureauCase paper, string outcome)
    {
        var parties = Parties.From(c, paper);
        if (Bound(paper, parties)) Release(c, parties.Customer);
        var title = EventCatalog.Find(paper.EventId)?.Title ?? "bureau.closed";
        c.Chronicle.Record(c, "era_choice", paper.Customer, subject: title, place: outcome, isPublic: false);
        if (paper.Step != BureauRule.Offer)
            c.Chronicle.Record(c, "era_choice", paper.Partner, subject: title, place: outcome, isPublic: false);
        c.MarkStrategicChange();
    }

    private static void Close(Campaign c, BureauCase paper, int deadline) =>
        Finish(c, paper, c.ElapsedDays >= deadline ? "bureau.expired" : "bureau.changed");

    internal static bool CloseIfInvalid(Campaign c, ScheduledCampaignEvent booking, CampaignEventDefinition card)
    {
        if (booking.Bureau is null || Current(c, booking.Bureau, booking.NationId, card)) return false;
        if (c.ScheduledEvents.Remove(booking)) Close(c, booking.Bureau, booking.Bureau.Deadline);
        return true;
    }

    internal static bool CloseIfInvalid(Campaign c, PendingCampaignEvent item)
    {
        if (item.Bureau is null) return false;
        var card = EventSystem.PendingEraChoice(c.NationById(item.NationId), item);
        if (c.ElapsedDays < item.ExpiresDay && Current(c, item.Bureau, item.NationId, card)) return false;
        if (c.PendingEvents.Remove(item)) Close(c, item.Bureau, item.ExpiresDay);
        return true;
    }

    internal static void CancelDisabled(Campaign c)
    {
        for (int i = c.ScheduledEvents.Count - 1; i >= 0; i--)
            CloseIfInvalid(c, c.ScheduledEvents[i], null);
        for (int i = c.PendingEvents.Count - 1; i >= 0; i--)
            CloseIfInvalid(c, c.PendingEvents[i]);
    }

    private static bool Automatic(Campaign c, Nation reader) =>
        c.NobodyPlays || !reader.IsHuman || Delegation.Holds(reader, Delegation.Cabinet);

    private static bool RejectsRenewal(Campaign c, Nation reader, BureauCase paper) =>
        paper.Step == BureauRule.Civil &&
        DiplomaticActs.Willingness(c, c.NationById(paper.Customer), reader, Cooperation) + .001f <
            c.Defines.DiplomaticActWillingness;

    private static int AllowedChoice(Campaign c, PendingCampaignEvent item, int index)
    {
        if ((uint)index >= (uint)item.Options.Length) return -1;
        var paper = item.Bureau;
        var reader = c.NationById(paper.Recipient);
        bool automatic = Automatic(c, reader);
        if (automatic && RejectsRenewal(c, reader, paper)) return paper.Decline;
        if (Refusal(c, item, index).Length == 0) return index;
        return automatic ? paper.Decline : -1;
    }

    private static void Refer(Campaign c, PendingCampaignEvent item, int index)
    {
        var paper = item.Bureau;
        var root = EventCatalog.Find(paper.EventId);
        var next = BureauRule.Reply(root, index);
        var reply = paper with { Step = index + 1, Deadline = Math.Min(paper.Until, c.ElapsedDays + next.DecisionDays) };
        Schedule(c, reply, next, root.Options[index].NextDays);
        c.Chronicle.Record(c, "era_choice", paper.Customer, subject: item.Title,
            place: item.Options[index].Title, isPublic: false);
        c.MarkStrategicChange();
    }

    // Only the event id and answer index come from a command. The held paper sets
    // both parties, the terms and the only chapter which can collect a payment.
    internal static void Decide(Campaign c, PendingCampaignEvent item, int index, bool expired)
    {
        if (CloseIfInvalid(c, item) || expired) return;
        index = AllowedChoice(c, item, index);
        if (index < 0 || !c.PendingEvents.Remove(item)) return;
        var paper = item.Bureau;
        var chosen = item.Options[index];
        if (index == paper.Decline) Finish(c, paper, chosen.Title);
        else if (paper.Step == BureauRule.Offer) Refer(c, item, index);
        else Finish(c, paper, Settle(c, paper) ? chosen.Title : "bureau.changed");
    }
}
