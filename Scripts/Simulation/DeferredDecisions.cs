using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// A private note attached to an answer the country has already seen. The
// scheduler and pending-event list remain the only authority for gameplay.
// Old readers can discard these annotations without changing a single order.
internal enum FollowUpState { Waiting, Busy, Delivered, Answered, EraChanged, LandLost, Changed, Unavailable, Expired }

internal sealed record DecisionNote(long Sequence, int Owner, int Day, GameDate Date, string Question, string Choice,
    int Due, string Next, bool HeldLand, FollowUpState State, int ChangedDay, int PendingId = 0,
    string Reply = "", string Era = "")
{
    // Local annotations only. Equal bookings are served in insertion order.
    public int Ahead { get; init; }
    public int BusyDay { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CourtSignature Signature { get; init; }
    internal bool IsBooking(ScheduledCampaignEvent item) =>
        item.JournalOwner == Owner && item.Day == Due && item.EventId == Next;

    internal int CountBookings(Campaign world)
    {
        int count = 0;
        foreach (var item in world.ScheduledEvents)
            if (IsBooking(item)) count++;
        return count;
    }

    internal bool Scheduled => State is FollowUpState.Waiting or FollowUpState.Busy;
    internal bool Closed => !Scheduled && State != FollowUpState.Delivered;

    internal DecisionNote Close(FollowUpState state, int day, string reply = "") =>
        this with { State = state, Next = "", PendingId = 0, Signature = null, ChangedDay = day, Reply = reply ?? "" };
}

public sealed partial class Campaign
{
    internal readonly DeferredDecisions DeferredDecisions = new();
}

/// <summary>One note per delayed domestic choice. Retain the answer even if the global
/// chronicle rolls over before the next chapter. No per-day entries or saved prose.</summary>
internal sealed partial class DeferredDecisions
{
    internal const int PerCountry = 12;
    private readonly Dictionary<int, List<DecisionNote>> _books = new();

    internal void Schedule(Campaign world, Nation nation, ChronicleEntry answer, ScheduledCampaignEvent item)
    {
        if (answer is not { Kind: "era_choice", Public: false } || !world.IsHumanControlled(nation)) return;
        if (answer.ActorId != item.JournalOwner || item.Day <= answer.Day) return;
        var heldLand = !nation.Landless && world.ProvinceMap is not null && world.HasOwnedLand(nation);
        var row = new DecisionNote(answer.Sequence, nation.Id, answer.Day, answer.Date, answer.Subject, answer.Place,
            item.Day, item.EventId, heldLand, FollowUpState.Waiting, answer.Day, Era: world.HistoricalEra?.Id ?? "");
        // The new item is already at the tail. Earlier appointments may have
        // come from an event with no private record at all.
        Add(row with
        {
            Ahead = row.CountBookings(world) - 1,
            Signature = CourtSignature.Sign(world, nation, item.Court)
        });
    }

    private void Add(DecisionNote note)
    {
        if (!_books.TryGetValue(note.Owner, out var book)) _books[note.Owner] = book = new();
        if (book.Exists(row => row.Sequence == note.Sequence)) return;
        if (book.Count >= PerCountry)
        {
            // Keep open cases ahead of closed ones, even after a busy decade.
            var completed = book.FindIndex(row => row.Closed);
            if (completed < 0 && note.Closed) return;
            book.RemoveAt(Math.Max(0, completed));
        }
        book.Add(note);
    }

    internal void Due(Campaign world, ScheduledCampaignEvent item, Nation country,
        CampaignEventDefinition definition, PendingCampaignEvent raised, bool busy = false, string result = "")
    {
        if (!_books.TryGetValue(item.JournalOwner, out var book)) return;
        if (item.Court is not null) country = world.NationById(item.JournalOwner);
        var day = world.ElapsedDays;
        if (busy)
        {
            MarkBusy(book, item, day);
            return;
        }

        int index = ConsumeBooking(book, item);
        if (index < 0) return;
        var row = book[index];
        book[index] = raised is null
            ? row.Close(ClosedReason(world, row, country, definition), day, result)
            : row with { State = FollowUpState.Delivered, ChangedDay = day, PendingId = raised.Id };
    }

    private static void MarkBusy(List<DecisionNote> book, ScheduledCampaignEvent item, int day)
    {
        // Every remaining match waits. A repeated check must keep the first delay.
        for (int i = 0; i < book.Count; i++)
        {
            var note = book[i];
            if (note.State == FollowUpState.Waiting && note.IsBooking(item))
                book[i] = note with { State = FollowUpState.Busy, ChangedDay = day, BusyDay = day };
        }
    }

    // One appointment leaves the queue, even if it had no private note.
    // Move all later matches forward, but deliver only the first one in turn.
    private static int ConsumeBooking(List<DecisionNote> book, ScheduledCampaignEvent item)
    {
        int first = -1;
        for (int i = 0; i < book.Count; i++)
        {
            var note = book[i];
            if (!note.Scheduled || !note.IsBooking(item)) continue;
            if (note.Ahead > 0) book[i] = note with { Ahead = note.Ahead - 1 };
            else if (first < 0) first = i;
        }
        return first;
    }

    // Only the two public facts below can explain a closure. Never enumerate
    // hidden trigger tests, AI plans, requirements or the unseen next option.
    private static FollowUpState ClosedReason(Campaign world, DecisionNote row, Nation country,
        CampaignEventDefinition definition)
    {
        if (country is null || definition is null) return FollowUpState.Unavailable;
        if (EraChanged(row, definition.Era, world.HistoricalEra?.Id)) return FollowUpState.EraChanged;
        bool lostLand = row.HeldLand && country.Landless && !definition.Suits(country) && !world.HasOwnedLand(country);
        return lostLand ? FollowUpState.LandLost : FollowUpState.Changed;
    }

    // A missing clock or an already incompatible mod chapter proves no change.
    private static bool EraChanged(DecisionNote row, string required, string current) =>
        required.Length > 0 && string.Equals(row.Era, required, StringComparison.OrdinalIgnoreCase) &&
        current is { Length: > 0 } && !string.Equals(required, current, StringComparison.OrdinalIgnoreCase);

    internal void Answered(Campaign world, PendingCampaignEvent pending, CampaignEventOption answer, bool expired)
    {
        CloseReply(world, pending, expired ? FollowUpState.Expired : FollowUpState.Answered, answer.Title);
    }

    internal void CloseReply(Campaign world, PendingCampaignEvent pending, FollowUpState state, string reply)
    {
        if (!_books.TryGetValue(pending.JournalOwner, out var book)) return;
        for (int i = 0; i < book.Count; i++)
        {
            var row = book[i];
            if (!Matches(row, pending)) continue;
            book[i] = row.Close(state, world.ElapsedDays, reply);
            return;
        }
    }

    private static bool Matches(DecisionNote row, PendingCampaignEvent item) =>
        row.State == FollowUpState.Delivered && row.Owner == item.JournalOwner && row.PendingId == item.Id &&
        row.ChangedDay == item.CreatedDay && (string.IsNullOrEmpty(item.EraEventId) || item.EraEventId == row.Next);

    internal IEnumerable<DecisionNote> Read(Campaign world, Nation country)
    {
        if (!ReferenceEquals(world.Player, country) || !world.IsHumanControlled(country)) yield break;
        if (!_books.TryGetValue(country.Id, out var book)) yield break;
        for (int i = book.Count - 1; i >= 0; i--) yield return book[i];
    }

    // Note instances are immutable, so the background writer never observes
    // a later answer. This local history is excluded from LAN and scenario exports.
    internal DecisionNote[] Capture() => _books.Count == 0 ? null :
        _books.OrderBy(pair => pair.Key).SelectMany(pair => pair.Value).ToArray();

    internal void Restore(Campaign world, DecisionNote[] saved)
    {
        _books.Clear();
        if (saved is null) return;
        // Match against the saved queues alone. A disabled mod may return
        // after another save and the original appointment must survive.
        foreach (var note in saved)
        {
            if (!Valid(world, note) || !MatchesOriginalAnswer(world.Chronicle.Entries, note)) continue;
            var row = LinkToQueue(world, note);
            if (row is not null) Add(row);
        }
    }

    private DecisionNote LinkToQueue(Campaign world, DecisionNote row)
    {
        if (row.Closed) return row;
        _books.TryGetValue(row.Owner, out var book);
        if (row.Scheduled) return RestoreBooking(world, book, row);
        if (!world.PendingEvents.Exists(item => Matches(row, item))) return null;
        if (book?.Exists(other => other.State == FollowUpState.Delivered && other.PendingId == row.PendingId) == true)
            return null;
        return row;
    }

    private static DecisionNote RestoreBooking(Campaign world, List<DecisionNote> book, DecisionNote row)
    {
        // Older saves did not distinguish equal appointments. Start at the saved
        // position and claim the first remaining slot without moving earlier notes.
        int count = row.CountBookings(world);
        for (int slot = row.Ahead; slot < count; slot++)
        {
            bool taken = book?.Exists(other => other.Scheduled &&
                (other.Next, other.Due, other.Ahead) == (row.Next, row.Due, slot)) == true;
            if (taken) continue;
            // Earlier saves kept the first delay in ChangedDay while busy.
            if (row.State == FollowUpState.Busy) return row with { Ahead = slot, BusyDay = row.ChangedDay };
            return slot == row.Ahead ? row : row with { Ahead = slot };
        }
        return null;
    }

    private static bool Valid(Campaign world, DecisionNote row) =>
        row is { Sequence: > 0, Day: >= 0, Ahead: >= 0, Question.Length: > 0, Choice.Length: > 0 } &&
        world.NationById(row.Owner) is not null && ValidTimeline(row, world.ElapsedDays) &&
        (row.Ahead == 0 || row.Scheduled) && (row.Closed || !string.IsNullOrWhiteSpace(row.Next));

    private static bool ValidTimeline(DecisionNote row, int today) =>
        row.Due > row.Day && row.ChangedDay >= row.Day && row.ChangedDay <= today &&
        (row.BusyDay == 0 || row.BusyDay >= row.Due && row.BusyDay <= row.ChangedDay) &&
        ValidTransition(row);

    private static bool ValidTransition(DecisionNote row) => row.State switch
    {
        FollowUpState.Waiting => row.ChangedDay == row.Day,
        FollowUpState.Busy or FollowUpState.Delivered or FollowUpState.Answered or FollowUpState.Expired =>
            row.ChangedDay >= row.Due,
        // A physical commitment can end before the scheduled reply, for example when a company disbands.
        FollowUpState.Changed or FollowUpState.EraChanged or FollowUpState.Unavailable or FollowUpState.LandLost => true,
        _ => false
    };

    private static bool MatchesOriginalAnswer(IReadOnlyList<ChronicleEntry> entries, DecisionNote row)
    {
        if (entries.Count == 0 || row.Sequence > entries[^1].Sequence) return false;
        if (row.Sequence < entries[0].Sequence) return true; // already evicted from the global ring
        var source = entries.FirstOrDefault(entry => entry.Sequence == row.Sequence);
        return source is { Public: false, Kind: "era_choice" } && source.ActorId == row.Owner &&
            source.Day == row.Day && source.Subject == row.Question && source.Place == row.Choice;
    }
}
