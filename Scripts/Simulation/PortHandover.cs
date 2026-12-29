// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

// Only an owner's signed referral has an author. A date alone cannot tell two
// cabinets apart when a death and an appointment happen on the same day.
internal sealed record CourtSignature
{
    public int Lease { get; init; }
    public int Region { get; init; }
    public int Holder { get; init; }
    public bool Cabinet { get; init; }
    public int Since { get; init; }
    public string Name { get; init; }
    public int Born { get; init; }

    internal static CourtSignature Sign(Campaign c, Nation n, PortCourtCase court)
    {
        if (court is not { Hearing: true } || court.OwnerId != n.Id) return null;
        bool cabinet = Rulers.HasDualExecutive(n);
        var head = Rulers.HeadOfGovernment(c, n);
        return new CourtSignature
        {
            Lease = court.LeaseId, Region = court.Region, Holder = court.HolderId,
            Cabinet = cabinet, Since = cabinet ? n.HeadOfGovernmentSinceDay : n.HeadOfStateSinceDay,
            Name = head.Name, Born = head.BirthYear
        };
    }
}

internal sealed partial class DeferredDecisions
{
    // At most twelve local notes. Only a signed case needs the existing court
    // and lease checks. Never deliver a chapter or close a case from the journal.
    internal PortHandover InheritedPort(Campaign c, Nation n, bool cabinet)
    {
        if (!_books.TryGetValue(n.Id, out var book) || !c.IsHumanControlled(n)) return null;
        for (int i = book.Count - 1; i >= 0; i--)
        {
            var row = book[i];
            if (!SignedFor(row, cabinet, c.ElapsedDays)) continue;
            var hearing = row.Scheduled ? Appointment(c, row) : DeliveredHearing(c, row);
            if (StillOpen(c, n, row, hearing)) return CapturePort(c, row, hearing);
        }
        return null;
    }

    private static bool SignedFor(DecisionNote row, bool cabinet, int day) =>
        !row.Closed && row.Signature is { } signed && signed.Cabinet == cabinet &&
        row.Day >= signed.Since && row.Day <= day;

    private readonly record struct Hearing(PortCourtCase Court, int Recipient, CampaignEventDefinition Card, int Until);

    private static bool StillOpen(Campaign c, Nation owner, DecisionNote row, Hearing hearing)
    {
        var court = hearing.Court;
        if (court is not { Hearing: true } || row.Era != court.Era) return false;
        if (court.EndDay >= 0 && court.EndDay <= row.Due) return false;
        if (!row.Scheduled && hearing.Until <= c.ElapsedDays) return false;
        if (row.Signature != CourtSignature.Sign(c, owner, court)) return false;
        return PortCourt.Closure(c, court, hearing.Recipient, hearing.Card) is null;
    }

    private static PortHandover CapturePort(Campaign c, DecisionNote row, Hearing hearing)
    {
        var (court, recipient, _, until) = hearing;
        var region = c.StateByMapIndex(court.Region);
        var holder = c.NationById(recipient);
        return new PortHandover
        {
            RegionId = region.Id, RegionName = region.Name,
            Tenant = string.IsNullOrWhiteSpace(holder.CustomName) ? holder.Name : holder.CustomName,
            Question = row.Question, Choice = row.Choice, Day = row.Day, Arrears = court.Arrears,
            End = court.EndDay, Appointment = row.Due,
            ReplyUntil = court.EndDay >= 0 ? Math.Min(until, court.EndDay) : until
        };
    }

    private static Hearing Appointment(Campaign c, DecisionNote row)
    {
        int skip = row.Ahead;
        foreach (var item in c.ScheduledEvents)
            if (row.IsBooking(item) && skip-- == 0)
                return new(item.Court, item.NationId, EventCatalog.Find(item.EventId), 0);
        return default;
    }

    private static Hearing DeliveredHearing(Campaign c, DecisionNote row)
    {
        foreach (var item in c.PendingEvents)
            if (Matches(row, item))
                return new(item.Court, item.NationId,
                    EventSystem.PendingEraChoice(c.NationById(item.NationId), item), item.ExpiresDay);
        return default;
    }
}

// Only what the owner knew at the handover. ReplyUntil is zero until delivery.
// Preserve the original appointment even if the hearing had been delayed.
internal sealed record PortHandover
{
    public string RegionId { get; init; }
    public string RegionName { get; init; }
    public string Tenant { get; init; }
    public string Question { get; init; }
    public string Choice { get; init; }
    public int Day { get; init; }
    public bool Arrears { get; init; }
    public int End { get; init; }
    public int Appointment { get; init; }
    public int ReplyUntil { get; init; }

    internal string Describe(Campaign c, ChronicleEntry entry)
    {
        string Date(int day) => SuccessionBrief.DateText(c, entry, day);
        string key = "region." + RegionId + ".name";
        string port = Loc.Has(key) ? Loc.Get(key) : Loc.Get(RegionName);
        string cause = Loc.Format(Arrears ? "succession.port.arrears" : "succession.port.claim", port);
        string term = End < 0 ? Loc.Get("succession.port.open") : Loc.Format("succession.port.term", Date(End));
        string choice = Loc.Format("succession.port.choice", Date(Day), Loc.Get(Question), Loc.Get(Choice));
        string tenant = CountryNames.Recorded(Tenant);
        string reply = ReplyUntil == 0
            ? Loc.Format("succession.port.scheduled", tenant, Date(Appointment))
            : Loc.Format("succession.port.delivered", tenant, Date(ReplyUntil));
        return cause + " " + term + "\n" + choice + " " + reply;
    }
}
