using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class EraTransitionsReport
{
    private const string Country = "country", Movement = "movement", Alliance = "alliance",
        Organization = "organization", Member = "membership", War = "war", Civil = "civil_war";

    // A movement and its successor country share a nation ID. Tags and translated names are labels only.
    private readonly record struct Key(string Family, int Id, int? Peer = null);
    private readonly record struct State(string Kind, int Since, string Name, string Peer, string Detail);
    private static Key Actor(int id) => new("actor", id);

    private void Capture(Dictionary<Key, State> snapshot)
    {
        snapshot.Clear();
        void Add(Key key, string kind, string name, string peer = "", string detail = "")
        {
            var since = _before.TryGetValue(key, out var old) && old.Kind == kind ? old.Since : _world.ElapsedDays;
            snapshot.Add(key, new State(kind, since, name, peer, detail));
        }

        foreach (var n in _world.Nations)
            if (n.Movement == null && _world.HasOwnedLand(n))
                Add(Actor(n.Id), Country, n.Tag, detail: n.IsSubject ? "subject" : "independent");
        foreach (var n in Movements.Active(_world))
            Add(Actor(n.Id), Movement, n.Tag, detail: n.Movement.Exile ? "exile" : n.Movement.Id);

        foreach (var o in InternationalOrganizations.Active(_world))
        {
            var name = InternationalOrganizations.DisplayName(_world, o);
            Add(new(Organization, o.Id), Organization, name, detail: o.CharterId);
            foreach (var member in o.Members)
                Add(new(Member, o.Id, member), Member, name, Tag(member), o.CharterId);
        }

        foreach (var w in _world.Wars)
            if (!w.Ended)
                Add(new(War, w.Id), w.CivilConflict ? Civil : War, Tag(w.AttackerId), Tag(w.DefenderId),
                    w.SubjectRebellion ? "subject_rebellion" : w.Justification);

        Alliances(_world.Relations.Values, snapshot);
        Alliances(_world.DormantRelations.Values, snapshot);
    }

    private string Tag(int id) => _world.NationById(id)?.Tag ?? $"#{id}";

    // Count each unordered pair once, including dormant rows, while both endpoints are territorial countries.
    private void Alliances(Dictionary<long, DiplomaticRelation>.ValueCollection relations, Dictionary<Key, State> snapshot)
    {
        foreach (var r in relations)
        {
            if (r.Stance != DiplomaticStance.Allied || r.A == r.B) continue;
            var key = new Key(Alliance, Math.Min(r.A, r.B), Math.Max(r.A, r.B));
            if (!snapshot.TryGetValue(Actor(key.Id), out var a) || a.Kind != Country ||
                !snapshot.TryGetValue(Actor(key.Peer.Value), out var b) || b.Kind != Country) continue;
            var since = _before.TryGetValue(key, out var old) ? old.Since : _world.ElapsedDays;
            snapshot.TryAdd(key, new State(Alliance, since, a.Name, b.Name,
                r.AllianceSinceDay == _world.ElapsedDays ? "signed_today" : ""));
        }
    }
}
