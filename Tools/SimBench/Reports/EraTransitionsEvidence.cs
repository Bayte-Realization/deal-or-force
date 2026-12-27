using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class EraTransitionsReport
{
    // Chronicle entries can explain a change, never create one. Don't infer annexation from a past war.
    private IEnumerable<ChronicleEntry> Today()
    {
        var entries = _world.Chronicle.Entries;
        for (int i = entries.Count - 1; i >= 0 && entries[i].Day == _world.ElapsedDays; i--)
            yield return entries[i];
    }

    private (string Kind, int? Related) Evidence(Key key, State old, State now)
    {
        var entering = now.Kind != null;
        switch (key.Family)
        {
            case Alliance: return AllianceEvidence(key, now);
            case Organization: return OrganizationEvidence(key.Id, now);
            case Member:
                var org = new Key(Organization, key.Id);
                if (!_before.ContainsKey(org)) return ("founding_membership", null);
                if (!_after.ContainsKey(org)) return ("organization_closed", null);
                return (entering ? "member_added" : "member_removed", null);
            case War:
                if (entering && old.Kind != null) return ("reclassified", null);
                return (entering ? "war_opened" : "war_closed", null);
            default:
                var marker = ActorEvidence(key.Id, old.Kind, now.Kind);
                return marker.Kind == "unknown" && now.Kind == Movement && now.Detail == "exile"
                    ? ("exile", null) : marker;
        }
    }

    private (string Kind, int? Related) ActorEvidence(int id, string from, string to)
    {
        foreach (var e in Today())
        {
            if (e.ActorId == id)
            {
                if (to == Country && e.Kind is "restoration" or "country_released" or "republic_proclaimed"
                    or "peaceful_independence" or "movement_statehood" or "secession" or "secession_contested" or "civil_war")
                    return (e.Kind, e.TargetId);
                if (to == Movement && e.Kind is "movement_emerged" or "went_underground") return (e.Kind, e.TargetId);
                if (from == Movement && e.Kind == "movement_dissolved") return (e.Kind, null);
                if (from == Country && e.Kind == "demographic_extinction") return (e.Kind, null);
            }
            if (e.TargetId != id) continue;
            if (to == Country && e.Kind == "coup_civil_war") return (e.Kind, e.ActorId);
            if (from == Movement && e.Kind is "movement_merged" or "movement_absorbed") return (e.Kind, e.ActorId);
            if (from == Country && e.Kind is "reintegration" or "regime_change" or "culture_union" or "collapse_reunion"
                or "subject_integrated" or "subject_consolidated" or "shard_consolidated" or "influence_join")
                return (e.Kind, e.ActorId);
        }
        return ("unknown", null);
    }

    private (string, int?) AllianceEvidence(Key key, State now)
    {
        var a = key.Id;
        var b = key.Peer.Value;
        if (now.Detail == "signed_today") return ("signed_today", null);
        if (now.Kind == null)
            foreach (var e in Today())
                if (e.Kind == "alliance_ended" && (e.ActorId == a && e.TargetId == b || e.ActorId == b && e.TargetId == a))
                    return (e.Kind, e.ActorId);
        var existing = now.Kind == null ? _before : _after;
        var other = now.Kind == null ? _after : _before;
        foreach (var o in _world.Organizations)
        {
            var org = new Key(Organization, o.Id);
            if (o.CharterId == "collective_defence" && existing.ContainsKey(org) && !other.ContainsKey(org) &&
                existing.ContainsKey(new(Member, o.Id, a)) && existing.ContainsKey(new(Member, o.Id, b)))
                return ("defence_pact_same_day", o.Id);
        }
        if (other.GetValueOrDefault(Actor(a)).Kind != Country || other.GetValueOrDefault(Actor(b)).Kind != Country)
            return ("endpoint_changed", null);
        return ("unknown", null);
    }

    private (string, int?) OrganizationEvidence(int id, State now)
    {
        if (now.Kind == null) return ("organization_closed", null);
        foreach (var e in Today())
        {
            if (e.Kind is not ("organization_split" or "organization_rival_bloc")) continue;
            if (!_after.ContainsKey(new(Member, id, e.ActorId)) || !_after.ContainsKey(new(Member, id, e.TargetId))) continue;
            if (e.Kind == "organization_rival_bloc" && e.Subject == now.Name) return (e.Kind, e.ActorId);
            // The split notice names the OLD organization even when the new one failed to form.
            if (e.Kind != "organization_split" || !FoundedBeforeSplit(now, e)) continue;
            foreach (var (source, state) in _before)
                if (state.Kind == Organization && state.Name == e.Subject &&
                    Left(source.Id, e.ActorId) && Left(source.Id, e.TargetId))
                    return (e.Kind, source.Id);
        }
        return ("organization_opened", null);
    }

    private bool FoundedBeforeSplit(State org, ChronicleEntry split)
    {
        foreach (var e in Today())
            if (e.Sequence < split.Sequence)
                return e.Kind == "organization_founded" && e.Subject == org.Name &&
                       e.ActorId == split.ActorId && e.TargetId == split.TargetId;
        return false;
    }

    private bool Left(int org, int nation) =>
        _before.ContainsKey(new(Member, org, nation)) && !_after.ContainsKey(new(Member, org, nation));
}
