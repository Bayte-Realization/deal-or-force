// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>One signed cooperation act on one civil project. Each research ministry
/// already holds its own points. The record grants neither points nor ownership.</summary>
internal static partial class ResearchBureaus
{
    private const DiplomaticAct Cooperation = DiplomaticAct.ResearchCooperation;
    private const string CooperationModifier = "research_cooperation";

    private static bool Cooperating(Nation nation) => ModifierSystem.Has(nation, CooperationModifier);

    private static bool Enabled(Campaign c) => c.HistoricalEra != null && c.FeatureEnabled("events") &&
        MechanicFeatures.SystemEnabled(c, nameof(EventSystem)) &&
        MechanicFeatures.SystemEnabled(c, nameof(ResearchSystem));

    private static bool Eligible(Campaign c, Nation n, TechnologyDefinition topic) =>
        n is { Population: > 0, Landless: false, Movement: null } && !c.IsRetired(n) &&
        string.Equals(n.CurrentResearch, topic.Id, StringComparison.OrdinalIgnoreCase) &&
        ResearchSystem.Available(c, n, topic) && Cooperating(n);

    // The ordering is contractual. The country that leaves the alliance need not be the customer.
    internal readonly record struct Parties(Nation Customer, Nation Partner)
    {
        internal static Parties From(Campaign c, BureauCase paper) =>
            new(c.NationById(paper.Customer), c.NationById(paper.Partner));

        internal bool Complete => Customer != null && Partner != null;

        internal bool InTouch(Campaign c, TechnologyDefinition topic, DiplomaticRelation bond) =>
            topic != null && bond is { EmbargoByA: false, EmbargoByB: false } &&
            bond.Stance is not (DiplomaticStance.AtWar or DiplomaticStance.Rival) &&
            Eligible(c, Customer, topic) && Eligible(c, Partner, topic) &&
            !CampaignDiplomacy.AtWar(c, Customer.Id, Partner.Id);

        internal bool Ready(Campaign c, DiplomaticRelation bond, CampaignEventDefinition card, TechnologyDefinition topic) =>
            card?.Bureau is { Step: BureauRule.Offer } rule && card.Era == c.HistoricalEra.Id &&
            bond?.Stance != DiplomaticStance.Allied && InTouch(c, topic, bond) &&
            Covers(rule, topic);
    }

    private static bool Same(BureauSeat a, BureauSeat b) => a != null && b != null &&
        a.Agreement == b.Agreement && (a.AllianceSince, a.Separation, a.Step) == (b.AllianceSince, b.Separation, b.Step);

    private static int Peer(BureauSeat seat, int id) => id == seat.Customer ? seat.Partner : seat.Customer;

    private static void Release(Campaign c, Nation n)
    {
        if (n?.ResearchBureau is not { } entry) return;
        var peer = c.NationById(Peer(entry, n.Id));
        if (Same(entry, peer?.ResearchBureau)) peer.ResearchBureau = null;
        n.ResearchBureau = null;
    }

    private static BureauSeat SeatFor(Nation a, Nation b) =>
        a?.ResearchBureau is { } seat && Peer(seat, a.Id) == b?.Id ? seat : null;

    internal static void InvalidatePair(Campaign c, Nation a, Nation b)
    {
        if (SeatFor(a, b) is not null) Release(c, a);
    }

    internal static void ChangeTopic(Campaign c, Nation nation, string next)
    {
        if (nation.ResearchBureau is { } seat && !string.Equals(seat.Topic, next, StringComparison.OrdinalIgnoreCase))
            Release(c, nation);
    }

    private static bool Occupied(Campaign c, Nation n)
    {
        if (n.ResearchBureau is not { } entry) return false;
        var peer = c.NationById(Peer(entry, n.Id));
        if (entry.Until > c.ElapsedDays && Same(entry, peer?.ResearchBureau))
        {
            if (entry.Step >= 0 || CampaignDiplomacy.Peek(c, n.Id, peer.Id)?.Stance == DiplomaticStance.Allied)
                return true;
        }
        Release(c, n);
        return false;
    }

    private static bool Covers(BureauRule rule, TechnologyDefinition topic) =>
        rule.Categories.Contains(topic.Category, StringComparer.OrdinalIgnoreCase);

    private static bool OffersBothReplies(CampaignEventDefinition card, TechnologyDefinition tech) =>
        card.Bureau is { Step: BureauRule.Offer } rule && Covers(rule, tech) &&
        BureauRule.Reply(card, 0) != null && BureauRule.Reply(card, 1) != null;

    private static CampaignEventDefinition Invitation(Campaign c, int customerId, TechnologyDefinition tech)
    {
        foreach (var card in EventCatalog.ForEra(c.HistoricalEra.Id))
        {
            if (!OffersBothReplies(card, tech)) continue;
            if (card.Chance < 1f && HistoricalTimeline.StableRoll(card.Id, customerId,
                unchecked(c.ElapsedDays + 31 * c.Seed)) >= card.Chance) continue;
            return card;
        }
        return null;
    }

    private static bool CanOpen(Campaign c, DiplomaticRelation bond, Parties pair) =>
        bond.Stance == DiplomaticStance.Allied && Enabled(c) && c.Defines.DiplomaticActDays > 0 &&
        pair.Customer.CurrentResearch is { Length: > 0 } topic && topic == pair.Partner.CurrentResearch &&
        !Occupied(c, pair.Customer) && !Occupied(c, pair.Partner);

    // Only the accepted bilateral act comes here. A third country's modifier,
    // a licence or parallel research in a pre-existing save cannot open an archive.
    internal static void Accepted(Campaign c, DiplomaticRelation bond, Parties pair)
    {
        var (customer, partner) = pair;
        InvalidatePair(c, customer, partner);
        if (!CanOpen(c, bond, pair)) return;
        var tech = TechnologyCatalog.Of(customer.CurrentResearch);
        if (!pair.InTouch(c, tech, bond) || Invitation(c, customer.Id, tech) is not { } card) return;
        int until = c.ElapsedDays + c.Defines.DiplomaticActDays;
        if (until <= c.ElapsedDays) return;
        var terms = new BureauSeat
        {
            Customer = customer.Id, Partner = partner.Id, Topic = tech.Id, EventId = card.Id,
            Signed = c.ElapsedDays, Until = until, AllianceSince = bond.AllianceSinceDay,
            Baseline = Points(customer, tech.Id)
        };
        customer.ResearchBureau = terms;
        partner.ResearchBureau = terms with { Baseline = Points(partner, tech.Id) };
    }

    internal readonly record struct WeeklyCredit(string Topic, float Before, float After)
    {
        internal float? Earned(BureauSeat seat)
        {
            float work = MathF.Min(After - seat.Baseline, seat.Work + (After - Before));
            return float.IsFinite(work) && work >= 0 ? work : null;
        }
    }

    private static bool StillAllied(Campaign c, Nation n, BureauSeat seat)
    {
        var peer = c.NationById(Peer(seat, n.Id));
        return Same(seat, peer?.ResearchBureau) && peer.CurrentResearch == seat.Topic &&
            Cooperating(n) && Cooperating(peer) &&
            CampaignDiplomacy.Peek(c, n.Id, peer.Id) is { Stance: DiplomaticStance.Allied } bond &&
            bond.AllianceSinceDay == seat.AllianceSince;
    }

    // This is the actual weekly increment after field use. Parallel licences,
    // gifts and the balance at signing must never be sold as work of this bureau.
    internal static void Credit(Campaign c, Nation n, WeeklyCredit week)
    {
        if (n.ResearchBureau is not { } seat) return;
        bool active = seat.Until > c.ElapsedDays && seat.Topic == week.Topic && Enabled(c);
        if (!active) { Release(c, n); return; }
        if (seat.Step >= 0) return;
        if (!StillAllied(c, n, seat)) { Release(c, n); return; }
        if (week.Earned(seat) is float work) n.ResearchBureau = seat with { Work = work };
    }

    // Called at the actual break, before AllianceSinceDay is cleared. Nothing
    // moves on this day. A busy desk still has the original deadline.
    internal static void Separate(Campaign c, Nation a, Nation b, DiplomaticRelation bond, bool peaceful)
    {
        if (SeatFor(a, b) is not { } seat) return;
        if (!CanSeparate(seat, b, bond, peaceful) || !OpenCase(c, seat, bond)) Release(c, a);
    }

    private static bool CanSeparate(BureauSeat seat, Nation peer, DiplomaticRelation bond, bool peaceful) =>
        peaceful && seat.Step < 0 && Same(seat, peer.ResearchBureau) && seat.AllianceSince == bond.AllianceSinceDay;

    private static bool OpenCase(Campaign c, BureauSeat seat, DiplomaticRelation bond)
    {
        if (c.ElapsedDays >= seat.Until || !Enabled(c)) return false;
        var pair = new Parties(c.NationById(seat.Customer), c.NationById(seat.Partner));
        var card = EventCatalog.Find(seat.EventId);
        var topic = TechnologyCatalog.Of(seat.Topic);
        if (!pair.Ready(c, bond, card, topic) || !card.Eligible(c, pair.Customer)) return false;
        if (MakeOffer(c, pair, card, topic) is not { } paper) return false;
        Schedule(c, paper, card, 1);
        return true;
    }

    private static void Schedule(Campaign c, BureauCase paper, CampaignEventDefinition card, int delay)
    {
        var a = c.NationById(paper.Customer);
        var b = c.NationById(paper.Partner);
        a.ResearchBureau = a.ResearchBureau with { Separation = paper.Separation, Step = paper.Step };
        b.ResearchBureau = b.ResearchBureau with { Separation = paper.Separation, Step = paper.Step };
        c.ScheduledEvents.Add(new ScheduledCampaignEvent
        {
            NationId = paper.Recipient, EventId = card.Id, Day = c.ElapsedDays + delay, Bureau = paper
        });
    }
}
