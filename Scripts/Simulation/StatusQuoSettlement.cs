using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

// A province can change hands in two wars before either one is signed.
// Ending the first war cannot rewind a foreign title or an independent front.
internal static class PeaceOccupation
{
    internal static bool MaySettle(Campaign campaign, StrategicWar war, int province)
    {
        if (campaign.ProvinceController is not { } control || province < 1 || province >= control.Length) return false;
        if (campaign.ProvinceMap is not { } map) return true;
        if (province > map.ProvinceCount || map.IsWater(province) || campaign.DestroyedProvinces.Contains(province)) return false;
        var owner = campaign.NationByMapIndex(map.ProvinceToNation[province]);
        if (owner is null || !war.Involves(owner.Id)) return false;
        return !HeldElsewhere(campaign, war, province);
    }

    // A region can include provinces never entered in this war's control
    // history. Check the current title and front, not the signing war's log.
    internal static bool HeldElsewhere(Campaign campaign, StrategicWar war, int province)
    {
        if (war is null || campaign?.ProvinceController is not { } control || campaign.ProvinceMap is not { } map ||
            province < 1 || province >= control.Length || province > map.ProvinceCount ||
            control[province] == map.ProvinceToNation[province]) return false;
        var holder = campaign.NationByMapIndex(control[province]);
        if (holder is null || war.Involves(holder.Id)) return false;
        var owner = campaign.NationByMapIndex(map.ProvinceToNation[province]);
        if (owner is null) return false;
        foreach (var other in Warfare.LiveWars(campaign))
            if (other != war && !other.Ended && other.Opposes(holder.Id, owner.Id)) return true;
        return false;
    }

    // Both re-pricing and the region toggle must recognise a complete
    // claim when the only missing provinces belong to another active war.
    internal static bool CoversAvailable(Campaign c, StrategicWar war, int region, HashSet<int> signed)
    {
        bool any = false;
        foreach (var p in c.ProvinceMap.ProvincesOfState(region))
        {
            if (signed.Contains(p)) any = true;
            else if (!HeldElsewhere(c, war, p)) return false;
        }
        return any;
    }

    // Offers are exact payment. A demand for occupied ground alone must
    // not silently turn into cash or an empty separate withdrawal either.
    internal static bool MissingTerms(Campaign c, StrategicWar war, PeaceDemand draft, PeaceDemand signed)
    {
        if (draft.OfferProvinces.Count != signed.OfferProvinces.Count) return true;
        if (signed.Provinces.Count > 0 || draft.Provinces.Count == 0) return false;
        foreach (var p in draft.Provinces)
            if (!HeldElsewhere(c, war, p)) return false;
        return true;
    }
}

/// <summary>
/// Read one common line before moving either side. Both the AI's last-land
/// check and the signed border use these same titles and local occupations.
/// </summary>
internal sealed class StatusQuoSettlement
{
    private readonly Campaign _campaign;
    private readonly StrategicWar _war;
    private readonly List<(Nation Holder, List<int> Provinces)> _grants = new();
    private readonly HashSet<int> _ceded = new();
    private readonly List<(int Province, ushort Before)> _returns = new();
    private bool _fromAttacker, _fromDefender;

    internal StatusQuoSettlement(Campaign campaign, StrategicWar war)
    {
        _campaign = campaign;
        _war = war;
        if (campaign.ProvinceMap is null || campaign.ProvinceController is null || campaign.ProvinceOccupation is null) return;
        var occupied = CollectOccupations();
        foreach (var (holder, held) in occupied) PlanTransfers(holder, held);
    }

    private Dictionary<Nation, List<int>> CollectOccupations()
    {
        var occupied = new Dictionary<Nation, List<int>>();
        foreach (var (province, before) in _war.OriginalController)
        {
            if (!PeaceOccupation.MaySettle(_campaign, _war, province)) continue;
            var flag = _campaign.ProvinceController[province];
            if (flag == before) continue;
            _returns.Add((province, before));
            var holder = _campaign.NationByMapIndex(flag);
            if (holder is null || !PeaceNegotiation.EnemyGround(_campaign, _war, province, holder.Id)) continue;
            if (!occupied.TryGetValue(holder, out var list)) occupied.Add(holder, list = new());
            list.Add(province);
        }
        return occupied;
    }

    // Ordinary bargains price a whole war goal or at least one region even
    // for a foothold. A deadlock has no such bill. Only the local threshold
    // can earn a whole region, and a disabled roundup requires full control.
    private HashSet<int> EligibleRegions(List<int> held)
    {
        var map = _campaign.ProvinceMap;
        var counts = new Dictionary<int, int>();
        foreach (var p in held)
        {
            int region = map.ProvinceToState[p];
            counts[region] = counts.GetValueOrDefault(region) + 1;
        }
        var threshold = M.Clamp01(_campaign.Defines.PeaceRoundUpShare);
        var eligible = new HashSet<int>();
        foreach (var (region, count) in counts)
        {
            var size = map.ProvincesOfState(region).Length;
            if (size > 0 && (count == size || threshold > 0f && count >= threshold * size))
                eligible.Add(region);
        }
        return eligible;
    }

    private void PlanTransfers(Nation holder, List<int> held)
    {
        var map = _campaign.ProvinceMap;
        var regions = _campaign.Defines.PeaceWholeRegions ? EligibleRegions(held) : null;
        if (regions is not null) held.RemoveAll(p => !regions.Contains(map.ProvinceToState[p]));
        if (held.Count == 0) return;
        var settled = PeaceNegotiation.SettleOccupation(_campaign, _war, held, holder, out _);
        var claimed = regions is null ? new HashSet<int>(held) : null;
        var granted = new List<int>(settled.Count);
        foreach (var province in settled)
        {
            if (regions is not null ? !regions.Contains(map.ProvinceToState[province]) : !claimed.Contains(province)) continue;
            if (!PeaceNegotiation.EnemyGround(_campaign, _war, province, holder.Id) || !_ceded.Add(province)) continue;
            granted.Add(province);
            RecordLeaderTransfer(holder, map.ProvinceToNation[province]);
        }
        if (granted.Count > 0) _grants.Add((holder, granted));
    }

    private void RecordLeaderTransfer(Nation holder, int owner)
    {
        if (holder.Id == _war.AttackerId && owner == _campaign.NationById(_war.DefenderId)?.MapIndex)
            _fromDefender = true;
        if (holder.Id == _war.DefenderId && owner == _campaign.NationById(_war.AttackerId)?.MapIndex)
            _fromAttacker = true;
    }

    internal bool LeavesNothing(Nation side)
    {
        foreach (var grant in _grants)
            if (grant.Holder.Id == side.Id) return false;
        var map = _campaign.ProvinceMap;
        for (int p = 1; p <= map.ProvinceCount; p++)
            if (map.ProvinceToNation[p] == side.MapIndex && !map.IsWater(p) &&
                !_campaign.DestroyedProvinces.Contains(p) && !_ceded.Contains(p)) return false;
        return true;
    }

    // Both sides see the same rounded awards and evacuations before signing.
    internal IEnumerable<(int Province, int Receiver, bool Transfer)> Changes()
    {
        foreach (var (holder, provinces) in _grants)
            foreach (var province in provinces) yield return (province, holder.MapIndex, true);
        foreach (var (province, before) in _returns)
            if (!_ceded.Contains(province)) yield return (province, before, false);
    }

    internal int Sign()
    {
        var winner = ProjectedWinner();
        foreach (var (province, before) in _returns)
            if (!_ceded.Contains(province)) _campaign.SetProvinceController(province, before);
        var created = 0;
        foreach (var (holder, provinces) in _grants)
        {
            var people = PeaceTransfers.Before(_campaign, provinces);
            created += StatePartition.Annex(_campaign, provinces, holder).Count;
            PeaceTransfers.After(_campaign, people, holder);
        }
        _war.AnnexedProvinces = _ceded.Count;
        _war.CreatedStates = created;
        return winner;
    }

    internal int ProjectedWinner()
    {
        // A score advantage and the choice of signatory have no bearing on
        // a draw. Credit a leader only when this very transfer removes the
        // opposing side's last title. Occupation in another war is still a title.
        if (_fromAttacker && !KeepsLand(attacking: true)) return _war.DefenderId;
        if (_fromDefender && !KeepsLand(attacking: false)) return _war.AttackerId;
        return -1;
    }

    private bool KeepsLand(bool attacking)
    {
        foreach (var id in _war.Side(attacking))
            if (_campaign.NationById(id) is { } member && !LeavesNothing(member)) return true;
        return false;
    }

    internal static string Summary(Campaign campaign, StrategicWar war)
    {
        if (war.WinnerId >= 0 && campaign.NationById(war.WinnerId) is { } winner)
            return Loc.Format("peace.status.victory", winner.DisplayName);
        if (war.AnnexedProvinces > 0)
            return Loc.Format(Plural.Key("peace.status.transfers", war.AnnexedProvinces), war.AnnexedProvinces);
        if (war.OriginalController.Count > 0) return Loc.Get("peace.status.unchanged");
        return Loc.Get("A deadlock: each side kept the ground it held, and the line became the border.");
    }
}
