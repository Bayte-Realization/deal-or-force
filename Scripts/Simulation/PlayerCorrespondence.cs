// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

internal enum LetterKind
{
    Demand, Intervention, Peace, Event, Alliance, Guarantee, Access, Agreement, DiplomaticAct,
    Rival, Lease, Assistance, Shipment, Deal, Invitation, Vote, LeaseNotice, TroopEntry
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
        LetterKind.Demand or LetterKind.TroopEntry => 0,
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
    internal PlayerLetter? LatestEntry { get; init; }
    internal bool Timed => Count > 0 && First.Expires != int.MaxValue;
    internal bool Urgent => Count > 0 && (LatestEntry.HasValue || Timed && Days <= LastDays ||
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
        var count = new Collector(c, seat, rows);
        count.Offers();
        count.Requests();
        count.Relationships();
        count.Assemblies();
        count.Decisions();
        return count.Notice;
    }

    // The worker needs only the count and the first deadline, with no row
    // allocations, sort or access to localized strings.
    private struct Collector(Campaign c, int seat, List<PlayerLetter> output)
    {
        private readonly int _day = c.ElapsedDays;
        private PlayerLetter _first;
        private int _total;
        private PlayerLetter? _latestEntry;
        internal readonly InboxNotice Notice => new(_total, _first, _first.Remaining(_day)) { LatestEntry = _latestEntry };

        private void Add(PlayerLetter item)
        {
            if (_total == 0 || item.CompareAt(_first, _day) < 0) _first = item;
            _total++;
            output?.Add(item);
        }

        private readonly bool Incoming(int to, int end) => to == seat && end > _day;

        internal void Offers()
        {
            foreach (var paper in c.UltimatumPapers)
                if (Incoming(paper.ToId, paper.ExpiresDay) && paper.Pending)
                    Add(new(LetterKind.Demand, paper.Id, paper.FromId, paper.CreatedDay, paper.ExpiresDay));
            foreach (var deal in c.DealOffers)
                if (Incoming(deal.ToId, deal.ExpiresDay) && deal.Pending)
                    Add(new(LetterKind.Deal, deal.Id, deal.FromId, deal.CreatedDay, deal.ExpiresDay));
            foreach (var paper in c.LeaseOffers)
                if (Incoming(paper.ToId, paper.ExpiresDay) && paper.State == "pending") LandOffer(paper);
            foreach (var lease in c.LandArrangements)
                if (LeaseNotices.For(c, seat, lease) is { } letter) Add(letter);
        }

        private void LandOffer(LeaseOffer paper)
        {
            if (paper.EntryClaim is null)
            {
                Add(new(LetterKind.Lease, paper.Id, paper.FromId, paper.CreatedDay, paper.ExpiresDay));
                return;
            }
            if (LandArrangementSystem.EntryEnvelope(c, paper) is not { } entry) return;
            if (!_latestEntry.HasValue || entry.Id > _latestEntry.Value.Id) _latestEntry = entry;
            Add(entry);
        }

        internal void Requests()
        {
            foreach (var aid in c.AssistanceRequests)
                if (Incoming(aid.DonorId, aid.ExpiresDay) && aid.State == ForeignAssistanceState.Pending)
                    Add(new(LetterKind.Assistance, aid.Id, aid.RequesterId, aid.CreatedDay, aid.ExpiresDay));
            foreach (var arms in c.ArmsShipmentRequests)
                if (Incoming(arms.DonorId, arms.ExpiresDay) && arms.State == ArmsShipmentState.Pending)
                    Add(new(LetterKind.Shipment, arms.Id, arms.RequesterId, arms.CreatedDay, arms.ExpiresDay));
            foreach (var call in c.InterventionRequests)
                if (Incoming(call.DonorId, call.ExpiresDay) && call.HumanConsent && call.State == WarInterventionState.Pending)
                    Add(new(LetterKind.Intervention, call.Id, call.RequesterId, call.CreatedDay, call.ExpiresDay, call.WarId));
        }

        internal void Relationships()
        {
            // In late games there are many more pairs than countries. Only
            // relations with this seat can carry an incoming diplomatic paper.
            foreach (var partner in c.Nations)
            {
                var id = partner.Id;
                if (id == seat || id < 0) continue;
                // Sleeping pairs cannot carry offers. Avoid probing that larger table.
                if (!c.Relations.TryGetValue(CampaignDiplomacy.PairKey(seat, id), out var r) || r is null) continue;
                if (AllianceSystem.HasOffer(c, r, id))
                    Add(new(LetterKind.Alliance, id, id, r.AllianceOfferedDay,
                        Deadline(r.AllianceOfferedDay, c.Defines.AllianceOfferDays, true)));
                if (r.GuaranteeRequestedBy == id && Guarantee.Pending(c, r))
                    Add(new(LetterKind.Guarantee, id, id, r.GuaranteeRequestedDay,
                        Deadline(r.GuaranteeRequestedDay, c.Defines.GuaranteeReplyDays)));
                if (r.MilitaryAccessRequestedBy == id && MilitaryAccess.Pending(c, r))
                    Add(new(LetterKind.Access, id, id, r.MilitaryAccessRequestedDay,
                        Deadline(r.MilitaryAccessRequestedDay, c.Defines.MilitaryAccessReplyDays)));
                Treaties(r, id);
            }
        }

        private void Treaties(DiplomaticRelation r, int id)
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

        internal void Assemblies()
        {
            if (c.Organizations.Count == 0 || !c.FeatureEnabled("organizations") ||
                !InternationalOrganizations.Eligible(c, c.NationById(seat))) return;
            foreach (var org in c.Organizations)
            {
                if (org.Dissolved || org.Suspended.ContainsKey(seat) ||
                    InternationalOrganizations.Charter(org.CharterId) is null) continue;
                ReadAssembly(org);
            }
        }

        private void ReadAssembly(InternationalOrganization org)
        {
            if (!org.Members.Contains(seat))
            {
                if (org.Invitations.Contains(seat))
                    Add(new(LetterKind.Invitation, org.Id, org.FounderId, org.FoundedDay, int.MaxValue));
                return;
            }
            if (org.Motion is { } vote && vote.EndsDay > _day && !vote.Votes.ContainsKey(seat))
                Add(new(LetterKind.Vote, org.Id, vote.ProposerId, vote.Id, vote.EndsDay));
        }

        internal void Decisions()
        {
            foreach (var war in Warfare.OpenWars(c))
                if (war.PendingOfferExpiresDay > _day && PeaceOffers.AwaitingAnswer(war, seat))
                    Add(new(LetterKind.Peace, war.Id, war.PendingOfferFromId, war.PendingOfferDay, war.PendingOfferExpiresDay));
            foreach (var e in c.PendingEvents)
                if (Incoming(e.NationId, e.ExpiresDay))
                    Add(new(LetterKind.Event, e.Id, seat, e.CreatedDay, e.ExpiresDay));
        }
    }
}
