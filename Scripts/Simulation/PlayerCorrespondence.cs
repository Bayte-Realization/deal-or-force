// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

internal enum LetterKind
{
    Demand, Intervention, Peace, Event, Alliance, Guarantee, Access, Agreement, DiplomaticAct,
    Rival, Lease, Assistance, Shipment, Deal, Invitation, Vote
}

// Id is the paper id, the partner for bilateral offers, or the organization
// for assembly business. A new offer by the same partner has a new issue day.
internal readonly record struct PlayerLetter(LetterKind Kind, int Id, int From, int Issued, int Expires, int Detail = 0)
    : IComparable<PlayerLetter>
{
    public int CompareTo(PlayerLetter other)
    {
        var order = Priority.CompareTo(other.Priority);
        if (order != 0) return order;
        order = Expires.CompareTo(other.Expires);
        if (order != 0) return order;
        order = Kind.CompareTo(other.Kind);
        return order != 0 ? order : Id.CompareTo(other.Id);
    }

    private int Priority => Kind switch
    {
        LetterKind.Demand => 0,
        LetterKind.Intervention or LetterKind.Peace => 1,
        _ => 2
    };

    internal int Remaining(int today) => Math.Max(0, Expires - today);

    // A letter in its last two days goes before a longer-running military
    // request. At the same deadline, the higher-stakes decision stays first.
    internal int CompareAt(PlayerLetter other, int today)
    {
        int remaining = Remaining(today);
        int theirs = other.Remaining(today);
        if (remaining != theirs && Math.Min(remaining, theirs) <= InboxNotice.LastDays)
            return remaining.CompareTo(theirs);
        return CompareTo(other);
    }
}

internal readonly record struct InboxNotice(int Count, PlayerLetter First, int Days)
{
    internal const int LastDays = 2;
    internal bool Timed => Count > 0 && First.Expires != int.MaxValue;
    internal bool Urgent => Count > 0 && (Timed && Days <= LastDays ||
        First.Kind is LetterKind.Demand or LetterKind.Intervention or LetterKind.Peace);
}

/// <summary>One read-only projection for the clock, the list and the background simulation HUD.</summary>
internal static class PlayerCorrespondence
{
    internal static int Read(Campaign c, int seat, List<PlayerLetter> rows = null) =>
        Inspect(c, seat, rows).Count;

    internal static InboxNotice Inspect(Campaign c, int seat, List<PlayerLetter> rows = null)
    {
        rows?.Clear();
        if (c is null || seat < 0 || c.ObserverMode) return default;
        var count = new Collector(rows, c.ElapsedDays);
        count.Offers(c, seat);
        count.Relationships(c, seat);
        count.Assemblies(c, seat);
        count.Decisions(c, seat);
        return count.Notice;
    }

    // The worker needs only the count and the first deadline, with no row
    // allocations, sort or access to localized strings.
    private struct Collector(List<PlayerLetter> output, int day)
    {
        private PlayerLetter _first;
        private int _total;
        internal readonly InboxNotice Notice => new(_total, _first, _first.Remaining(day));

        private void Add(PlayerLetter item)
        {
            if (_total == 0 || item.CompareAt(_first, day) < 0) _first = item;
            _total++;
            output?.Add(item);
        }

        internal void Offers(Campaign c, int seat)
        {
            int today = c.ElapsedDays;
            foreach (var paper in c.UltimatumPapers)
                if (paper.ToId == seat && paper.Pending && paper.ExpiresDay > today)
                    Add(new(LetterKind.Demand, paper.Id, paper.FromId, paper.CreatedDay, paper.ExpiresDay));
            foreach (var deal in c.DealOffers)
                if (deal.ToId == seat && deal.Pending && deal.ExpiresDay > today)
                    Add(new(LetterKind.Deal, deal.Id, deal.FromId, deal.CreatedDay, deal.ExpiresDay));
            foreach (var lease in c.LeaseOffers)
                if (lease.ToId == seat && lease.State == "pending" && lease.ExpiresDay > today)
                    Add(new(LetterKind.Lease, lease.Id, lease.FromId, lease.CreatedDay, lease.ExpiresDay));
            Requests(c, seat, today);
        }

        private void Requests(Campaign c, int seat, int today)
        {
            foreach (var aid in c.AssistanceRequests)
                if (aid.DonorId == seat && aid.State == ForeignAssistanceState.Pending && aid.ExpiresDay > today)
                    Add(new(LetterKind.Assistance, aid.Id, aid.RequesterId, aid.CreatedDay, aid.ExpiresDay));
            foreach (var arms in c.ArmsShipmentRequests)
                if (arms.DonorId == seat && arms.State == ArmsShipmentState.Pending && arms.ExpiresDay > today)
                    Add(new(LetterKind.Shipment, arms.Id, arms.RequesterId, arms.CreatedDay, arms.ExpiresDay));
            foreach (var call in c.InterventionRequests)
                if (call.DonorId == seat && call.HumanConsent && call.State == WarInterventionState.Pending && call.ExpiresDay > today)
                    Add(new(LetterKind.Intervention, call.Id, call.RequesterId, call.CreatedDay, call.ExpiresDay, call.WarId));
        }

        internal void Relationships(Campaign c, int seat)
        {
            // In late games there are many more pairs than countries. Only
            // relations with this seat can carry an incoming diplomatic paper.
            foreach (var partner in c.Nations)
            {
                var id = partner.Id;
                var r = CampaignDiplomacy.Peek(c, seat, id, out var awake);
                if (!awake || r is null) continue;
                if (AllianceSystem.HasOffer(c, r, id))
                    Add(new(LetterKind.Alliance, id, id, r.AllianceOfferedDay,
                        Deadline(r.AllianceOfferedDay, c.Defines.AllianceOfferDays, true)));
                if (r.GuaranteeRequestedBy == id && Guarantee.Pending(c, r))
                    Add(new(LetterKind.Guarantee, id, id, r.GuaranteeRequestedDay,
                        Deadline(r.GuaranteeRequestedDay, c.Defines.GuaranteeReplyDays)));
                if (r.MilitaryAccessRequestedBy == id && MilitaryAccess.Pending(c, r))
                    Add(new(LetterKind.Access, id, id, r.MilitaryAccessRequestedDay,
                        Deadline(r.MilitaryAccessRequestedDay, c.Defines.MilitaryAccessReplyDays)));
                Treaties(c, r, id);
            }
        }

        private void Treaties(Campaign c, DiplomaticRelation r, int id)
        {
            if (r.DiplomaticActBy == id && r.DiplomaticActKind >= 0 && DiplomaticActs.Pending(c, r))
                Add(new(LetterKind.DiplomaticAct, id, id, r.DiplomaticActDay,
                    Deadline(r.DiplomaticActDay, c.Defines.DiplomaticActReplyDays), r.DiplomaticActKind));
            if (r.RivalShiftPaperBy == id && AllyRivalShift.Pending(c, r))
                Add(new(LetterKind.Rival, id, id, r.RivalShiftPaperDay,
                    Deadline(r.RivalShiftPaperDay, c.Defines.AllyRivalShiftPaperDays)));
            if (r.AgreementOfferedBy == id && AgreementSystem.OfferPending(c, r))
                Add(new(LetterKind.Agreement, id, id, r.AgreementOfferedDay,
                    Deadline(r.AgreementOfferedDay, c.Defines.AgreementReplyDays), (int)r.AgreementOfferedKind));
        }

        // All deadlines are exclusive. Alliance offers remain valid on the last named day.
        private static int Deadline(int start, int days, bool inclusive = false) =>
            (int)Math.Min(int.MaxValue, (long)start + Math.Max(1L, (long)days + (inclusive ? 1 : 0)));

        internal void Assemblies(Campaign c, int seat)
        {
            if (c.Organizations.Count == 0 || !c.FeatureEnabled("organizations") ||
                !InternationalOrganizations.Eligible(c, c.NationById(seat))) return;
            foreach (var org in c.Organizations)
            {
                if (org.Dissolved || org.Suspended.ContainsKey(seat) ||
                    InternationalOrganizations.Charter(org.CharterId) is null) continue;
                if (!org.Members.Contains(seat))
                {
                    if (org.Invitations.Contains(seat))
                        Add(new(LetterKind.Invitation, org.Id, org.FounderId, org.FoundedDay, int.MaxValue));
                    continue;
                }
                if (org.Motion is { } vote && vote.EndsDay > c.ElapsedDays && !vote.Votes.ContainsKey(seat))
                    Add(new(LetterKind.Vote, org.Id, vote.ProposerId, vote.Id, vote.EndsDay));
            }
        }

        internal void Decisions(Campaign c, int seat)
        {
            foreach (var war in c.Wars)
                if (war.PendingOfferExpiresDay > c.ElapsedDays && PeaceOffers.AwaitingAnswer(war, seat))
                    Add(new(LetterKind.Peace, war.Id, war.PendingOfferFromId, war.PendingOfferDay, war.PendingOfferExpiresDay));
            foreach (var e in c.PendingEvents)
                if (e.NationId == seat && e.ExpiresDay > c.ElapsedDays)
                    Add(new(LetterKind.Event, e.Id, seat, e.CreatedDay, e.ExpiresDay));
        }
    }
}
