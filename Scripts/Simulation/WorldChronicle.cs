using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Facts emitted only by successful simulation actions; no UI-owned state or inferred causes.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(ChronicleEntryConverter))]
public sealed record ChronicleEntry(long Sequence, int Day, GameDate Date, string Kind,
    int ActorId, int TargetId, string ActorName, string TargetName, string Subject, string Place, bool Public)
{
    internal SuccessionBrief Handover { get; init; }
    internal DealFootprint Land { get; init; }
}

public sealed partial class WorldChronicle
{
    public const int Capacity = 2048;
    // A ring over the newest Capacity entries: a new entry on a full chronicle overwrites the
    // oldest in place, where a list had to shift all 2,048 to drop one.
    private readonly ChronicleEntry[] _ring = new ChronicleEntry[Capacity];
    private int _head, _count;
    private long _next = 1;
    private RingView _view;
    public IReadOnlyList<ChronicleEntry> Entries => _view ??= new RingView(this);

    private void Push(ChronicleEntry entry)
    {
        if (_count < Capacity) _ring[(_head + _count++) % Capacity] = entry;
        else { _ring[_head] = entry; _head = (_head + 1) % Capacity; }
    }

    private void ClearRing()
    {
        Array.Clear(_ring);
        _head = _count = 0;
    }

    /// <summary>The ring read oldest first, as the list it replaced was.</summary>
    private sealed class RingView : IReadOnlyList<ChronicleEntry>
    {
        private readonly WorldChronicle _owner;
        public RingView(WorldChronicle owner) { _owner = owner; }
        public int Count => _owner._count;
        public ChronicleEntry this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_owner._count) throw new ArgumentOutOfRangeException(nameof(index));
                return _owner._ring[(_owner._head + index) % Capacity];
            }
        }
        public IEnumerator<ChronicleEntry> GetEnumerator()
        {
            for (var i = 0; i < _owner._count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public void Record(Campaign campaign, string kind, int actorId, int targetId = -1,
        string subject = "", string place = "", bool isPublic = true) =>
        RecordFact(campaign, actorId, targetId, new(kind, subject, place, isPublic));

    internal readonly record struct Fact(string Kind, string Subject, string Place = "", bool Public = true)
    {
        internal DealFootprint Land { get; init; }
    }

    internal void RecordFact(Campaign campaign, int actorId, int targetId, Fact fact)
    {
        var (kind, subject, place, isPublic) = fact;
        var actor = campaign.NationById(actorId);
        if (actor is null) return;
        var target = campaign.NationById(targetId);
        Push(new(_next++, campaign.ElapsedDays, campaign.Date, kind, actorId, targetId,
            actor.Name, target?.Name ?? "", subject, place, isPublic) { Land = fact.Land });
        if (!isPublic) return;
        SocialMemory.Witness(campaign, kind, actorId, targetId);
        NationalCourses.Witness(campaign, kind, actor, target);
        // One lookup of the kind among the ideologies' shocks (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.1).
        PartyPolitics.Witness(campaign, kind, actor, target);
    }

    internal const string SubjectIntegrated = "subject_integrated";

    // Report the completed transfer without applying a second political or
    // social effect. Two states born in the same region can have the same name.
    internal void RecordSubjectIntegration(Campaign c, Nation overlord, Nation subject) =>
        Push(new(_next++, c.ElapsedDays, c.Date, SubjectIntegrated, overlord.Id, subject.Id,
            overlord.Name, subject.Name, $"({subject.Tag})", $"({overlord.Tag})", true));

    public ChronicleEntry[] Read(int viewerId, int countryId, bool world) => Entries
        .Where(e => (e.Public || e.ActorId == viewerId) &&
            (world ? e.Public : e.ActorId == countryId || e.TargetId == countryId))
        .OrderByDescending(e => e.Sequence).ToArray();

    internal void Restore(IEnumerable<ChronicleEntry> entries,
        IReadOnlyDictionary<long, SuccessionBrief> handovers = null)
    {
        ClearRing();
        if (entries is not null)
            foreach (var entry in entries.Where(e => e is not null).OrderBy(e => e.Sequence).TakeLast(Capacity))
                Push(RestoreHandover(entry, handovers));
        _next = _count == 0 ? 1 : Entries.Max(e => e.Sequence) + 1;
    }

    private static ChronicleEntry RestoreHandover(ChronicleEntry entry, IReadOnlyDictionary<long, SuccessionBrief> handovers)
    {
        if (entry is not { Public: false, Kind: SuccessionBrief.Kind } || handovers is null) return entry;
        if (!handovers.TryGetValue(entry.Sequence, out var note) || note is null) return entry;
        if (note.Owner != entry.ActorId || entry.Day < note.Began || entry.Day >= note.Expires) return entry;
        return entry with { Handover = note };
    }
}

public sealed partial class Campaign
{
    public readonly WorldChronicle Chronicle = new();
}
