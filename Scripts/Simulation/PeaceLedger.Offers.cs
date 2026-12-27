using System;

namespace DealOrForce.Simulation;

public sealed partial class PeaceLedger
{
    /// <summary>Warscore credit earned by offering one own province to the opponent.</summary>
    public float OfferProvinceCredit(int province)
    {
        var topology = _campaign?.ProvinceMap;
        if (topology is null || _proposer is null || province <= 0 || province > topology.ProvinceCount) return 0f;
        if (topology.ProvinceToNation[province] != (ushort)_proposer.MapIndex ||
            PeaceOccupation.HeldElsewhere(_campaign, _war, province)) return 0f;
        var stateIdx = (int)topology.ProvinceToState[province];
        var state = _campaign.StateByMapIndex(stateIdx);
        var provCount = Math.Max(1, topology.ProvincesOfState(stateIdx).Length);
        var perProvPop = (state?.Population ?? 0L) / (float)provCount;
        var defines = _campaign.Defines;
        var baseVal = defines.PeaceCostPerProvince * defines.PeaceCostHeldFactor *
                      (1f + M.Clamp(perProvPop / M.Max(1f, defines.PeaceCostPopulationScale), 0f, 2f));
        var credit = MathF.Max(1.5f, baseVal);
        if (_separate || _loser is null || state is null) return credit;
        // An offer is valued by the country receiving it. An isolated concession
        // is less useful, unless it returns its own homeland or a claimed region.
        if (TerritorialClaims.TitleOf(_campaign, _loser, state) is TerritorialTitle.Homeland or TerritorialTitle.Claim)
            return credit * 1.25f;
        return DetachedFromBeneficiary(_campaign, _war, _loser, province)
            ? credit / MathF.Max(1f, defines.PeaceCostDetachedFactor) : credit;
    }

    /// <summary>Total warscore credit granted by the proposer's bilateral concessions/offers.</summary>
    public float OfferCredit(PeaceDemand demand) => OfferCredit(demand, out _);

    private float OfferCredit(PeaceDemand demand, out float concessions)
    {
        concessions = 0f;
        if (demand is null || !demand.HasOffers) return 0f;
        var defines = _campaign.Defines;
        var credit = 0f;
        foreach (var p in demand.OfferProvinces) credit += OfferProvinceCredit(p);
        if (demand.OfferReparations && _proposer is not null)
        {
            // Credit only the fraction which Resolve could actually transfer.
            var promised = MathF.Max(PeaceAnnexation.LimitedFrontier(_campaign, _war) ? 0f : .10f, _proposer.Gdp * .03f);
            var paid = _separate ? 1f : promised <= 0f ? 0f :
                M.Clamp01(PeaceAnnexation.Indemnity(_campaign, _war, _proposer, .03f) / promised);
            credit += MathF.Max(6f, defines.PeaceCostReparations) * paid;
        }
        if (demand.OfferTradeConcessions) credit += MathF.Max(6f, defines.PeaceCostTradeConcessions);
        if (demand.OfferDemilitarise && (_separate || PeaceConference.Demobilise(_campaign, _proposer, apply: false)))
            credit += MathF.Max(8f, defines.PeaceCostDemilitarise);
        if (demand.OfferDropClaims && !_separate && CanRenounceObjective(_campaign, _war, demand)) credit += 10f;
        concessions = credit;
        if (demand.OfferLongTruce) credit += MathF.Max(4f, defines.PeaceCostLongTruce);
        return credit;
    }

    internal static bool CanRenounceObjective(Campaign campaign, StrategicWar war, PeaceDemand demand)
    {
        if (demand is not { IsSeparate: false } || war is not { ClaimedStateMapIndex: > 0 }) return false;
        if (war.AttackerId != demand.ProposerId || campaign?.ProvinceMap is not { } map) return false;
        if (campaign.NationById(war.DefenderId) is not { } defender) return false;
        var stillContested = false;
        foreach (var p in map.ProvincesOfState(war.ClaimedStateMapIndex))
        {
            // One cannot demand the objective and sell its renunciation.
            if (demand.Provinces.Contains(p)) return false;
            if (map.ProvinceToNation[p] == defender.MapIndex) stillContested = true;
        }
        return stillContested;
    }
}
