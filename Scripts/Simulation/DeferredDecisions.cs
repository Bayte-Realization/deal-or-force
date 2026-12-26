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
    internal bool Scheduled => State is FollowUpState.Waiting or FollowUpState.Busy;
    internal bool Closed => !Scheduled && State != FollowUpState.Delivered;

    internal DecisionNote Close(FollowUpState state, int day, string reply = "") =>
        this with { State = state, Next = "", PendingId = 0, ChangedDay = day, Reply = reply ?? "" };
}

public sealed partial class Campaign
{
    internal readonly DeferredDecisions DeferredDecisions = new();
}

/// <summary>One note per delayed domestic choice. Retain the answer even if the global
/// chronicle rolls over before the next chapter. No per-day entries or saved prose.</summary>
internal sealed class DeferredDecisions
{
    internal const int PerCountry = 12;
    private readonly Dictionary<int, List<DecisionNote>> _books = new();

    internal void Schedule(Campaign world, Nation nation, ChronicleEntry answer, ScheduledCampaignEvent item)
    {
        if (answer is not { Kind: "era_choice", Public: false } || !world.IsHumanControlled(nation) ||
            answer.ActorId != item.NationId || item.Day <= answer.Day) return;
        var heldLand = !nation.Landless && world.ProvinceMap is not null && world.HasOwnedLand(nation);
        Add(new DecisionNote(answer.Sequence, nation.Id, answer.Day, answer.Date, answer.Subject, answer.Place,
            item.Day, item.EventId, heldLand, FollowUpState.Waiting, answer.Day, Era: world.HistoricalEra?.Id ?? ""));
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
        CampaignEventDefinition definition, PendingCampaignEvent raised, bool busy = false)
    {
        if (!_books.TryGetValue(item.NationId, out var book)) return;
        var index = book.FindIndex(note => note.Scheduled && note.Due == item.Day && note.Next == item.EventId);
        if (index < 0) return;
        var row = book[index];
        var day = world.ElapsedDays;
        if (busy)
        {
            if (row.State != FollowUpState.Busy)
                book[index] = row with { State = FollowUpState.Busy, ChangedDay = day };
            return;
        }
        if (raised is null)
        {
            book[index] = row.Close(ClosedReason(world, row, country, definition), day);
            return;
        }
        // A delegated cabinet can answer synchronously inside Raise. The
        // successful Resolve path already closed such a case in Answered.
        book[index] = world.PendingEvents.Contains(raised)
            ? row with { State = FollowUpState.Delivered, ChangedDay = day, PendingId = raised.Id }
            : row.Close(FollowUpState.Changed, day);
    }

    // Only the two public facts below can explain a closure. Never enumerate
    // hidden trigger tests, AI plans, requirements or the unseen next option.
    private static FollowUpState ClosedReason(Campaign world, DecisionNote row, Nation country,
        CampaignEventDefinition definition)
    {
        if (country is null || definition is null) return FollowUpState.Unavailable;
        if (definition.Era.Length > 0 && string.Equals(row.Era, definition.Era, StringComparison.OrdinalIgnoreCase) &&
            world.HistoricalEra?.Id is { Length: > 0 } era &&
            !string.Equals(definition.Era, era, StringComparison.OrdinalIgnoreCase))
            return FollowUpState.EraChanged;
        if (row.HeldLand && country.Landless && !definition.Suits(country) && !world.HasOwnedLand(country))
            return FollowUpState.LandLost;
        return FollowUpState.Changed;
    }

    internal void Answered(Campaign world, PendingCampaignEvent pending, CampaignEventOption answer, bool expired)
    {
        if (!_books.TryGetValue(pending.NationId, out var book)) return;
        for (int i = 0; i < book.Count; i++)
        {
            var row = book[i];
            var automatic = row.Scheduled && row.Due <= pending.CreatedDay && row.Next == pending.EraEventId;
            if (!automatic && !Matches(row, pending)) continue;
            book[i] = row.Close(expired ? FollowUpState.Expired : FollowUpState.Answered, world.ElapsedDays, answer.Title);
            return;
        }
    }

    private static bool Matches(DecisionNote row, PendingCampaignEvent item) =>
        row.State == FollowUpState.Delivered && row.Owner == item.NationId && row.PendingId == item.Id &&
        row.ChangedDay == item.CreatedDay && (string.IsNullOrEmpty(item.EraEventId) || item.EraEventId == row.Next);

    internal IEnumerable<DecisionNote> Read(Campaign world, Nation country)
    {
        if (!ReferenceEquals(world.Player, country) || !world.IsHumanControlled(country) ||
            !_books.TryGetValue(country.Id, out var book)) yield break;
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
        foreach (var row in saved)
        {
            if (!Valid(world, row) || !MatchesOriginalAnswer(world.Chronicle.Entries, row)) continue;
            // Do not consult the event catalogue here. A temporarily disabled
            // mod must be able to resume the same case after a second save.
            if (row.Scheduled && !world.ScheduledEvents.Exists(item =>
                item.NationId == row.Owner && item.Day == row.Due && item.EventId == row.Next)) continue;
            if (row.State == FollowUpState.Delivered && !world.PendingEvents.Exists(item => Matches(row, item))) continue;
            Add(row);
        }
    }

    private static bool Valid(Campaign world, DecisionNote row) =>
        row is { Sequence: > 0, Day: >= 0 } && row.Due > row.Day && row.ChangedDay >= row.Day &&
        row.ChangedDay <= world.ElapsedDays && world.NationById(row.Owner) is not null &&
        Enum.IsDefined(row.State) && row.Question is { Length: > 0 } && row.Choice is { Length: > 0 } &&
        (row.State == FollowUpState.Waiting ? row.ChangedDay == row.Day : row.ChangedDay >= row.Due) &&
        (row.Closed || !string.IsNullOrWhiteSpace(row.Next));

    private static bool MatchesOriginalAnswer(IReadOnlyList<ChronicleEntry> entries, DecisionNote row)
    {
        if (entries.Count == 0 || row.Sequence > entries[^1].Sequence) return false;
        if (row.Sequence < entries[0].Sequence) return true; // already evicted from the global ring
        var source = entries.FirstOrDefault(entry => entry.Sequence == row.Sequence);
        return source is { Public: false, Kind: "era_choice" } && source.ActorId == row.Owner &&
            source.Day == row.Day && source.Subject == row.Question && source.Place == row.Choice;
    }
}
