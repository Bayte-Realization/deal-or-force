// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class SeparatePeace
{
    /// <summary>
    /// Explicit alternative to an oversized separate treaty. Fit each over-limit transfer
    /// independently. Never change the other side's legal payment or the diplomatic terms.
    /// </summary>
    public static PeaceDemand AffordablePart(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        if (demand is null) return null;
        var copy = PeaceConference.CopyTerms(demand);
        copy.Provinces.UnionWith(demand.Provinces);
        copy.OfferProvinces.UnionWith(demand.OfferProvinces);
        if (!demand.IsSeparate) return copy;
        if (c?.ProvinceMap is null || war is null) return copy;
        var signed = Round(c, war, demand);
        var price = SeparateLandBudget.Read(c, signed);
        if (!price.Over) return copy;
        if (price.Asked.Over)
            Fit(copy.Provinces, new SeparateLandPicker(c, war, signed, offering: false));
        if (price.Offered.Over)
            Fit(copy.OfferProvinces, new SeparateLandPicker(c, war, signed, offering: true));

        // Tidy, another front and limited-war protection still have the final word.
        var final = Round(c, war, copy);
        var bill = SeparateLandBudget.Read(c, final);
        ValidatePart(copy.Provinces, final.Provinces, signed.Provinces, bill.Asked);
        ValidatePart(copy.OfferProvinces, final.OfferProvinces, signed.OfferProvinces, bill.Offered);
        return copy;
    }

    private static void ValidatePart(HashSet<int> edit, HashSet<int> signed, HashSet<int> original, SeparateLandSize price)
    {
        if (price.Over || !signed.IsSubsetOf(original)) edit.Clear();
    }

    private static void Fit(HashSet<int> target, SeparateLandPicker picker)
    {
        target.Clear();
        target.UnionWith(picker.Select());
    }

    // Some old wars have incomplete controller history. Return unceded occupations on both
    // sides even then, without touching unrelated fronts or third-party controllers.
    private static void RestoreOccupations(Campaign c, StrategicWar war, HashSet<int> moving,
        (HashSet<ushort> Bloc, HashSet<ushort> Enemies) sides)
    {
        var map = c.ProvinceMap;
        var control = c.ProvinceController;
        int last = Math.Min(map.ProvinceCount, control.Length - 1);
        for (int p = 1; p <= last; p++)
        {
            if (moving.Contains(p)) continue;
            ushort owner = map.ProvinceToNation[p];
            ushort holder = control[p];
            if (!LeavingFront(owner, holder, sides, war.OriginalController.ContainsKey(p))) continue;
            bool recorded = war.OriginalController.Remove(p, out var before);
            if (PeaceOccupation.MaySettle(c, war, p))
                c.SetProvinceController(p, recorded ? before : owner);
        }
    }

    private static bool LeavingFront(ushort owner, ushort holder,
        (HashSet<ushort> Bloc, HashSet<ushort> Enemies) sides, bool recorded)
    {
        if (sides.Bloc.Contains(holder)) return sides.Enemies.Contains(owner);
        return sides.Bloc.Contains(owner) && (recorded || sides.Enemies.Contains(holder));
    }

    private static void SurrenderOccupied(Campaign c, StrategicWar war, int memberId)
    {
        var demand = Draft(c, war, memberId, SeparatePeaceTerms.Concede);
        var fitted = AffordablePart(c, war, demand);
        SignWritten(c, war, fitted, checkWillingness: false);
    }

    private static bool OverConcessionLimit(Campaign c, StrategicWar war, int memberId)
    {
        var terms = Draft(c, war, memberId, SeparatePeaceTerms.Concede);
        return SeparateLandBudget.Measure(c, Round(c, war, terms)).Over;
    }

    // An overseas army can occupy a whole country. An AI border tidy without a home
    // anchor must not erase the surrender before we can select a connected share.
    private static bool OccupiedSurrender(Campaign c, StrategicWar war, PeaceDemand draft, List<int> territory)
    {
        if (MemberProposes(draft) || !c.Defines.ForcePeaceOnTotalOccupationOrFullScore) return false;
        var member = c.NationById(draft.SeparateMemberId);
        if (!PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member)) return false;
        var enemies = MapIndices(c, war.EnemiesOf(member.Id));
        return territory.All(p => enemies.Contains(c.ProvinceController[p]));
    }

    private static bool ShapeForGovernment(Campaign c, StrategicWar war, PeaceDemand draft, List<int> territory)
    {
        if (draft.ReleaseRegions || !c.Defines.PeaceWholeRegions) return false;
        return c.NationById(draft.ProposerId) is { IsHuman: false } && !OccupiedSurrender(c, war, draft, territory);
    }
}

/// <summary>Grow on actual land contacts. Crossings never join pieces of territory.</summary>
internal sealed class SeparateLandPicker
{
    private sealed class Parcel
    {
        internal readonly int[] Ground;
        internal readonly HashSet<Parcel> Neighbors = new();
        internal int HomeEdges;
        internal int Component;
        internal bool Goal;
        internal bool Member;
        internal Parcel(int[] ground) => Ground = ground;
    }

    private readonly ProvinceTopology _map;
    private readonly SeparateLandBudget _budget;
    private readonly Dictionary<int, Parcel> _byProvince = new();
    private readonly List<Parcel> _parcels = new();

    internal SeparateLandPicker(Campaign c, StrategicWar war, PeaceDemand signed, bool offering)
    {
        _map = c.ProvinceMap;
        _budget = new SeparateLandBudget(c);
        var member = c.NationById(signed.SeparateMemberId);
        bool memberWrites = SeparatePeace.MemberProposes(signed);
        var receiver = memberWrites != offering ? member : Recipient(c, war, signed, offering);
        bool regions = !offering && (signed.ReleaseRegions || c.Defines.PeaceWholeRegions);
        GroupClaims(war, offering ? signed.OfferProvinces : signed.Provinces, member, regions);
        Connect(receiver?.MapIndex ?? -1);
        CountComponents();
    }

    private static Nation Recipient(Campaign c, StrategicWar war, PeaceDemand signed, bool offering) =>
        offering ? c.NationById(war.EnemyLeaderOf(signed.SeparateMemberId)) : PeaceConference.Beneficiary(c, signed);

    private void GroupClaims(StrategicWar war, HashSet<int> requested, Nation member, bool regions)
    {
        var claims = requested.Where(_budget.IsLand).OrderBy(p => p);
        foreach (var group in claims.GroupBy(p => regions && _map.ProvinceToState[p] > 0 ? (int)_map.ProvinceToState[p] : -p))
        {
            var parcel = new Parcel(group.ToArray());
            int first = parcel.Ground[0];
            parcel.Goal = _map.ProvinceToState[first] == war.ClaimedStateMapIndex;
            parcel.Member = _map.ProvinceToNation[first] == member?.MapIndex;
            _parcels.Add(parcel);
            foreach (int p in parcel.Ground) _byProvince.Add(p, parcel);
        }
    }

    private void Connect(int beneficiary)
    {
        foreach (var (p, parcel) in _byProvince)
            foreach (int n in _map.LandNeighbors[p])
            {
                if (_map.ProvinceToNation[n] == beneficiary) parcel.HomeEdges++;
                if (_byProvince.TryGetValue(n, out var other) && other != parcel)
                    parcel.Neighbors.Add(other);
            }
    }

    private void CountComponents()
    {
        var seen = new HashSet<Parcel>();
        var component = new List<Parcel>();
        foreach (var start in _parcels)
        {
            if (!seen.Add(start)) continue;
            component.Clear();
            component.Add(start);
            ExpandComponent(component, seen);
            int count = component.Sum(p => p.Ground.Length);
            foreach (var item in component) item.Component = count;
        }
    }

    private static void ExpandComponent(List<Parcel> component, HashSet<Parcel> seen)
    {
        for (int i = 0; i < component.Count; i++)
            foreach (var next in component[i].Neighbors)
                if (seen.Add(next)) component.Add(next);
    }

    // A total order makes re-opening the same draft independent of insertion or hash order.
    // Charge a parcel once. Only accepted parcels extend the frontier.
    internal IEnumerable<int> Select()
    {
        var starts = _parcels.OrderByDescending(g => g.Goal).ThenByDescending(g => g.Member)
            .ThenByDescending(g => g.Component).ThenByDescending(g => g.HomeEdges)
            .ThenByDescending(g => g.Neighbors.Count).ThenBy(g => g.Ground[0]);
        var first = starts.FirstOrDefault(g => _budget.TryAdd(g.Ground));
        if (first is null) yield break;
        foreach (var parcel in Grow(first))
            foreach (int p in parcel.Ground) yield return p;
    }

    private IEnumerable<Parcel> Grow(Parcel first)
    {
        var queue = new Queue<Parcel>();
        var seen = new HashSet<Parcel> { first };
        queue.Enqueue(first);
        while (queue.TryDequeue(out var here))
        {
            yield return here;
            foreach (var next in here.Neighbors.OrderByDescending(g => g.HomeEdges).ThenBy(g => g.Ground[0]))
                if (seen.Add(next) && _budget.TryAdd(next.Ground)) queue.Enqueue(next);
        }
    }
}
