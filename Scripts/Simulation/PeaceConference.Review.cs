// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class PeaceConference
{
    /// <summary>The first reason a written peace cannot be signed, in the
    /// player's language. An empty string means the draft is acceptable.</summary>
    public static string BlockReason(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        BlockReason(campaign, war, demand, out _);

    internal static string BlockReason(Campaign campaign, StrategicWar war, PeaceDemand demand,
        out PeaceDemand approved)
    {
        approved = null;
        // A separate peace may be empty: one country leaves while the war continues.
        if (demand is { IsSeparate: true }) return SeparatePeace.BlockReason(campaign, war, demand, out approved);
        if (war is null || war.Ended) return Loc.Get("There is no war to end");
        if (demand is null || demand.IsEmpty) return Loc.Get("The demand is empty; offer a white peace instead");
        if (!war.Involves(demand.ProposerId)) return Loc.Get("You are not a belligerent in this war");
        var beneficiaryBlock = BeneficiaryBlock(campaign, war, demand);
        if (beneficiaryBlock.Length > 0) return beneficiaryBlock;
        if (campaign.ProvinceMap is null) return Loc.Get("The map is not ready");

        return new TreatyReview(campaign, war, demand).Check(out approved);
    }

    // Preview and signature pass exactly the same ordered set of regions to
    // Dismantlement, even for hand-painted borders and maps with split titles.
    private static int[] RegionsForRelease(ProvinceTopology map, HashSet<int> provinces)
    {
        var regions = new HashSet<int>();
        foreach (int province in provinces) regions.Add(map.ProvinceToState[province]);
        var ids = new int[regions.Count];
        regions.CopyTo(ids);
        Array.Sort(ids);
        return ids;
    }

    private readonly struct TreatyReview
    {
        private readonly Campaign _campaign;
        private readonly StrategicWar _war;
        private readonly PeaceDemand _draft;
        private readonly ProvinceTopology _map;
        private readonly Nation _proposer, _beneficiary, _loser;

        public TreatyReview(Campaign campaign, StrategicWar war, PeaceDemand draft)
        {
            _campaign = campaign;
            _war = war;
            _draft = draft;
            _map = campaign.ProvinceMap;
            _proposer = campaign.NationById(draft.ProposerId);
            _beneficiary = Beneficiary(campaign, draft);
            _loser = campaign.NationById(war.EnemyLeaderOf(draft.ProposerId));
        }

        // Keep the first refusal and never expose a partly checked draft.
        // Internally null means continue; only the final success approves a copy.
        public string Check(out PeaceDemand approved)
        {
            approved = null;
            var owners = EnemyOwners();
            var objection = CheckBorders(owners, out var rounded) ?? ReleaseBlock(rounded) ?? SubjectBlock(rounded);
            if (objection is not null) return objection;

            var (forced, unoccupiedAlly) = Occupation(rounded, owners);
            // A movement still fighting in the field can keep its last ground
            // even after the war leader loses every province.
            var field = PeaceAnnexation.LastGroundFieldBlock(_campaign, _war, rounded, forced, _proposer);
            if (field.Length > 0) return field;
            if (_draft.HasOffers && OfferBlock(rounded) is { } offer) return offer;
            if (!_draft.Unconditional && !forced && PriceBlock(rounded, unoccupiedAlly) is { } price) return price;

            approved = rounded;
            return "";
        }

        // A single enemy needs no set. In a coalition keep the ownership codes
        // local to this review, then consume them once during occupation checks.
        private HashSet<int> EnemyOwners()
        {
            if (_draft.Provinces.Count == 0 || _war.BelligerentCount == 2) return null;
            var owners = new HashSet<int>();
            foreach (int id in _war.EnemiesOf(_draft.ProposerId))
                if (_campaign.NationById(id) is { } country) owners.Add(country.MapIndex);
            return owners;
        }

        private string CheckBorders(HashSet<int> owners, out PeaceDemand rounded)
        {
            rounded = null;
            if (!RestorationOnly(_campaign, _war, _proposer, _draft) && !EnemyGround(_draft.Provinces, owners))
                return Loc.Get("The demand includes ground that is not theirs to give");

            rounded = Round(_campaign, _war, _draft);
            if (PeaceOccupation.MissingTerms(_campaign, _war, _draft, rounded)) return Loc.Get("peace.err.other_front");
            if (rounded.IsEmpty) return Loc.Get("The demand is empty; offer a white peace instead");
            // Rounding a region may add friendly or neutral ground on a modded map.
            if (!EnemyGround(rounded.Provinces, owners))
                return Loc.Get("The demand includes ground that is not theirs to give");
            return null;
        }

        private bool EnemyGround(HashSet<int> provinces, HashSet<int> owners)
        {
            foreach (int province in provinces)
            {
                if (province <= 0 || province > _map.ProvinceCount) return false;
                int owner = _map.ProvinceToNation[province];
                if (owners is null ? owner != _loser?.MapIndex : !owners.Contains(owner)) return false;
            }
            return true;
        }

        private string ReleaseBlock(PeaceDemand rounded)
        {
            if (!_draft.ReleaseRegions) return null;
            if (_draft.Subjugate.Length > 0) return Loc.Get("Independence and subjugation cannot be combined in one settlement.");
            var regions = RegionsForRelease(_map, rounded.Provinces);
            var refusal = Dismantlement.Refusal(_campaign, _loser, regions, peace: true);
            if (refusal.Length > 0) return refusal;
            foreach (int region in regions)
                foreach (int province in _map.ProvincesOfState((ushort)region))
                    if (!rounded.Provinces.Contains(province))
                        return Loc.Get("Release requires entire regions, not occupied fragments.");
            return null;
        }

        private string SubjectBlock(PeaceDemand rounded)
        {
            if (_draft.Subjugate.Length == 0) return null;
            if (!SubjectCatalog.Knows(_draft.Subjugate))
                return Loc.Format("There is no such arrangement as '{0}'", _draft.Subjugate);
            if (_loser is null) return Loc.Get("There is nobody left to answer to you");
            if (_loser.AnswersTo(_beneficiary?.Id ?? _draft.ProposerId))
                return _beneficiary is not null && _beneficiary.Id != _draft.ProposerId
                    ? Loc.Format("{0} already answers to {1}", _loser.DisplayName, _beneficiary.DisplayName)
                    : Loc.Format("{0} already answers to you", _loser.DisplayName);
            if (_loser.IsSubject)
                return Loc.Format("{0} answers to somebody else; that has to end first", _loser.DisplayName);
            if (_beneficiary is not null && _beneficiary.AnswersTo(_loser.Id))
                return Loc.Format("{0} already answers to {1}", _beneficiary.DisplayName, _loser.DisplayName);
            if (!KeepsLand(_loser.MapIndex, rounded.Provinces))
                return Loc.Get("A country you are annexing whole cannot also answer to you");
            return null;
        }

        private bool KeepsLand(int owner, HashSet<int> ceded)
        {
            for (int p = 1; p <= _map.ProvinceCount; p++)
                if (_map.ProvinceToNation[p] == owner && !ceded.Contains(p)) return true;
            return false;
        }

        private (bool Forced, bool UnoccupiedAlly) Occupation(PeaceDemand rounded, HashSet<int> owners)
        {
            if (_loser is null) return default;
            bool enabled = _campaign.Defines.ForcePeaceOnTotalOccupationOrFullScore;
            int leader = _war.EnemyLeaderOf(_draft.ProposerId);
            float score = _war.IsAttacking(leader) ? _war.WarScore : -_war.WarScore;
            if (enabled && score <= -99.5f) return (true, false);

            // Without the waiver we may still need the specific price refusal
            // for a free ally of an occupied leader.
            if (!enabled && (_draft.Unconditional || rounded.Provinces.Count == 0)) return default;
            if (!PeaceNegotiation.IsTotallyOccupiedInWar(_campaign, _war, _loser)) return default;
            if (UnoccupiedOwner(rounded, owners)) return (false, true);
            return (enabled, false);
        }

        private bool UnoccupiedOwner(PeaceDemand rounded, HashSet<int> owners)
        {
            foreach (int province in rounded.Provinces)
            {
                int code = _map.ProvinceToNation[province];
                if (owners is not null && !owners.Remove(code)) continue;
                var owner = _campaign.NationByMapIndex(code);
                if (!ReferenceEquals(owner, _loser) && !PeaceNegotiation.IsTotallyOccupiedInWar(_campaign, _war, owner))
                    return true;
                if (owners is null) break; // Every province already passed the single-owner check.
            }
            return false;
        }

        private string OfferBlock(PeaceDemand rounded)
        {
            if (_proposer is null) return Loc.Get("You are not a belligerent in this war");
            if (ContradictoryTerms()) return Loc.Get("peace.bilateral.err.contradictory_terms");
            if (_draft.OfferReparations && CannotPay()) return Loc.Get("peace.bilateral.err.low_treasury");
            if (rounded.OfferDropClaims && !PeaceLedger.CanRenounceObjective(_campaign, _war, rounded))
                return Loc.Get("peace.err.cannot_renounce");
            if (rounded.OfferDemilitarise && !Demobilise(_campaign, _proposer, apply: false))
                return Loc.Get("peace.err.cannot_disarm");
            return OfferedLandBlock();
        }

        private bool ContradictoryTerms() =>
            (_draft.Reparations && _draft.OfferReparations) ||
            (_draft.TradeConcessions && _draft.OfferTradeConcessions) ||
            (_draft.Demilitarise && _draft.OfferDemilitarise) ||
            (_draft.LongTruce && _draft.OfferLongTruce);

        private bool CannotPay() => PeaceAnnexation.LimitedFrontier(_campaign, _war)
            ? PeaceAnnexation.Indemnity(_campaign, _war, _proposer, .03f) <= 0f
            : _proposer.Treasury < .05f;

        private string OfferedLandBlock()
        {
            if (_draft.OfferProvinces.Count == 0) return null;
            ushort owner = (ushort)_proposer.MapIndex;
            foreach (int p in _draft.OfferProvinces)
            {
                if (p <= 0 || p > _map.ProvinceCount || _map.ProvinceToNation[p] != owner)
                    return Loc.Get("peace.bilateral.err.not_own_province");
                if (_map.ProvinceToState[p] == (ushort)_proposer.CapitalStateMapIndex)
                    return Loc.Get("peace.bilateral.err.cannot_offer_capital");
            }
            return KeepsLand(owner, _draft.OfferProvinces) ? null : Loc.Get("peace.bilateral.err.must_keep_land");
        }

        // Price exactly the border which Resolve will sign. A shortfall in
        // military leverage takes precedence over the generic price refusal.
        private string PriceBlock(PeaceDemand rounded, bool unoccupiedAlly)
        {
            var ledger = new PeaceLedger(_campaign, _war, _draft.ProposerId, _draft.BeneficiaryId);
            if (ledger.NetBalance(rounded, out var cost, out var shortfall) < 0f)
            {
                if (shortfall.Points > 0f) return shortfall.Explain(_campaign.Defines);
                return unoccupiedAlly
                    ? Loc.Format("peace.err.ally_unoccupied_cost", cost, ledger.Budget)
                    : Loc.Format("They will not sign: the demand is worth {0:0} and the war is worth {1:0}", cost, ledger.Budget);
            }
            return null;
        }
    }
}
