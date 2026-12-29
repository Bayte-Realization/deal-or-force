using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

/// <summary>Scratch for ONE atomic alliance review, rebuilt on every invocation.
/// No day cache, no stale political state, no ownership of a campaign.</summary>
internal sealed class AllianceReviewGraph
{
    private readonly Dictionary<int, List<int>> _allies = new();
    // Rivals and live-war enemies of each country, gathered once per review pass (Rebuild).
    private readonly Dictionary<int, HashSet<int>> _hostile = new();
    internal readonly List<StrategicWar> Wars = new();
    internal readonly List<(long Key, DiplomaticRelation Relation)> Due = new();

    private long _proposal = -1;

    internal void Rebuild(Campaign c, int interval = 0, List<DiplomaticRelation> security = null)
    {
        Reset(c);
        IndexRelations(c, interval, security);
        foreach (var war in Wars) IndexWar(war);
    }

    private void Reset(Campaign c)
    {
        _proposal = -1;
        Due.Clear();
        Wars.Clear();
        foreach (var allies in _allies.Values) allies.Clear();
        foreach (var hostile in _hostile.Values) hostile.Clear();
        foreach (var war in Warfare.OpenWars(c))
            if (!war.Ended) Wars.Add(war);
    }

    private void IndexRelations(Campaign c, int interval, List<DiplomaticRelation> security)
    {
        // The shared scan validates all keys. For standalone or malformed
        // worlds keep the original dictionary keys and traversal order.
        if (security is null)
        {
            foreach (var pair in c.Relations) IndexRelation(c, interval, pair.Key, pair.Value);
            return;
        }
        foreach (var r in security) IndexRelation(c, interval, CampaignDiplomacy.PairKey(r.A, r.B), r);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void IndexRelation(Campaign c, int interval, long key, DiplomaticRelation relation)
    {
        if (relation.Stance == DiplomaticStance.Allied)
        {
            LinkAllies(relation.A, relation.B);
            if (ReviewDue(c, relation, interval)) Due.Add((key, relation));
        }
        else if (relation.Stance == DiplomaticStance.Rival)
            LinkOpponents(relation.A, relation.B);
    }

    private static bool ReviewDue(Campaign c, DiplomaticRelation relation, int interval) =>
        interval > 0 && (relation.AllianceAssessmentDay < 0 ||
            c.ElapsedDays - relation.AllianceAssessmentDay >= interval);

    private void IndexWar(StrategicWar war)
    {
        foreach (int attacker in war.Side(true))
        foreach (int defender in war.Side(false))
            if (attacker != defender) LinkOpponents(attacker, defender);
    }

    private void LinkAllies(int a, int b)
    {
        Add(a, b); Add(b, a);
        void Add(int nation, int ally)
        {
            if (!_allies.TryGetValue(nation, out var allies)) _allies[nation] = allies = new();
            allies.Add(ally);
        }
    }

    private void LinkOpponents(int a, int b)
    {
        Add(a, b); Add(b, a);
        void Add(int nation, int opponent)
        {
            if (!_hostile.TryGetValue(nation, out var set)) _hostile[nation] = set = new();
            set.Add(opponent);
        }
    }

    private HashSet<int> Opponents(int nation) =>
        _hostile.TryGetValue(nation, out var set) && set.Count > 0 ? set : null;

    internal bool Opposed(int a, int b) => Opponents(a)?.Contains(b) == true;

    // Used only on a fresh proposal graph. Two rivals can make peace by signing.
    internal void AssumeSignature(int a, int b)
    {
        _proposal = CampaignDiplomacy.PairKey(a, b);
        LinkAllies(a, b);
        if (_hostile.TryGetValue(a, out var first)) first.Remove(b);
        if (_hostile.TryGetValue(b, out var second)) second.Remove(a);
    }

    internal void Remove(int a, int b)
    {
        if (_allies.TryGetValue(a, out var one)) one.Remove(b);
        if (_allies.TryGetValue(b, out var other)) other.Remove(a);
    }

    internal bool Conflicts(Campaign c, int a, int b) => Against(c, a, b) || Against(c, b, a);

    private bool Against(Campaign c, int a, int b)
    {
        if (!_allies.TryGetValue(a, out var allies)) return false;
        var hostile = Opponents(b);
        if (hostile is null) return false;
        foreach (int third in allies)
        {
            bool candidate = third != a && third != b && hostile.Contains(third);
            if (candidate && StillConflicts(c, a, b, third)) return true;
        }
        return false;
    }

    // The index only narrows the search. An earlier rupture or peace in
    // this same review can invalidate either side of the conflict.
    private bool StillConflicts(Campaign c, int a, int b, int third)
    {
        if (c.NationById(third) is null || !StillAllied(c, a, third)) return false;
        if (CampaignDiplomacy.Peek(c, b, third)?.Stance == DiplomaticStance.Rival) return true;
        foreach (var war in Wars)
            if (!war.Ended && war.Opposes(b, third)) return true;
        return false;
    }

    private bool StillAllied(Campaign c, int a, int third) =>
        (_proposal >= 0 && _proposal == CampaignDiplomacy.PairKey(a, third)) ||
        CampaignDiplomacy.Peek(c, a, third)?.Stance == DiplomaticStance.Allied;
}
