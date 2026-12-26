using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class PeaceLedger
{
    // Count only current belligerents standing on each other's legal territory.
    // A homeland title, the opening controller, a lease and a neutral garrison
    // are not evidence of present military control.
    private HashSet<int> _alliedMaps;
    private Dictionary<int, int> _heldInRegion;
    private int _heldAcross, _heldAgainst, _heldOnLeader;
    private int _surveyMapRevision, _surveyOwnershipRevision;

    private bool OurSide(int flag) => flag == _proposer.MapIndex || _alliedMaps?.Contains(flag) == true;

    private ushort[] StartControlSurvey()
    {
        _heldAcross = _heldAgainst = _heldOnLeader = 0;
        _heldInRegion?.Clear();
        _alliedMaps?.Clear();
        if (_separate || _war is not { CivilConflict: false, Ended: false } || _proposer is null) return null;
        foreach (var id in _war.Side(_war.IsAttacking(_proposer.Id)))
            if (id != _proposer.Id && _campaign.NationById(id) is { } member)
                (_alliedMaps ??= new()).Add(member.MapIndex);
        return _campaign.ProvinceController;
    }

    private void ObserveControl(int owner, int holder, int region)
    {
        if (OurSide(holder) && _enemies.ContainsKey(owner))
        {
            _heldAcross++;
            if (owner == _loser.MapIndex) _heldOnLeader++;
            _heldInRegion ??= new();
            _heldInRegion[region] = _heldInRegion.GetValueOrDefault(region) + 1;
        }
        else if (OurSide(owner) && _enemies.ContainsKey(holder)) _heldAgainst++;
    }

    private struct UnoccupiedLand
    {
        public float Cost;
        public float Unsupported;
    }

    private bool PriceMilitaryClaims(PeaceDemand demand) =>
        !_separate && _war is { CivilConflict: false, Ended: false } && _proposer is not null &&
        !demand.Unconditional && !demand.ReleaseRegions && (demand.Provinces.Count > 0 || demand.Subjugate.Length > 0) &&
        SignedScore < _campaign.Defines.AiPeaceDecisiveScore;

    private float SignedScore => _war is null || _proposer is null ? 0f :
        _war.IsAttacking(_proposer.Id) ? _war.WarScore : -_war.WarScore;

    private void CountUnoccupied(ref UnoccupiedLand land, int province, float price)
    {
        if (price <= 0f || _campaign.ProvinceController is not { } control ||
            province <= 0 || province >= control.Length || OurSide(control[province])) return;
        land.Cost += price;
        if (_heldAgainst <= _heldAcross) return;
        var state = _campaign.ProvinceMap.ProvinceToState[province];
        var rules = _campaign.Defines;
        var held = _heldInRegion?.GetValueOrDefault(state) ?? 0;
        var size = _provincesPerState.GetValueOrDefault(state);
        if (!rules.PeaceWholeRegions || rules.PeaceRoundUpShare <= 0f || held <= 0 ||
            held < size * M.Clamp01(rules.PeaceRoundUpShare))
            land.Unsupported += price;
    }

    internal readonly record struct MilitaryShortfall(float Points, bool Local, bool Dependency)
    {
        public string Explain(Defines rules)
        {
            var missing = MathF.Ceiling(Points * 100f) / 100f;
            if (Dependency)
                return Loc.Format(Local ? "peace.err.local_subject" : "peace.err.subject_score", missing);
            if (!Local) return Loc.Format("peace.err.unoccupied_score", missing);
            return rules.PeaceWholeRegions && rules.PeaceRoundUpShare > 0f
                ? Loc.Format("peace.err.local_control", M.Clamp01(rules.PeaceRoundUpShare), missing)
                : Loc.Format("peace.err.local_provinces", missing);
        }
    }

    internal readonly record struct PriceQuote(float DemandCost, float OfferCredit, float NetBalance,
        MilitaryShortfall Shortfall)
    {
        internal float Cost => DemandCost - OfferCredit;
    }

    internal float NetBalance(PeaceDemand demand, out float cost, out MilitaryShortfall shortfall)
    {
        var quote = Quote(demand);
        cost = quote.Cost;
        shortfall = quote.Shortfall;
        return quote.NetBalance;
    }

    // One assessment for all the figures on the open conference. Never store
    // the quote on a draft: prices and the ability to pay can change before signing.
    internal PriceQuote Quote(PeaceDemand demand)
    {
        if (demand is null) return new(0f, 0f, Budget, default);
        var land = LandCost(demand, out var unoccupied);
        var credit = OfferCredit(demand);
        var gross = WithTerms(demand, land, out var subject);
        var score = SignedScore;
        var floor = !_separate && demand.HasOffers && score < 0f ? -score * .65f : 0f;
        var balance = Budget - (gross - credit) - floor;
        if (_separate || balance < 0f) return new(gross, credit, balance, default);
        var shortfall = MilitaryGap(demand, unoccupied, subject, credit);
        return new(gross, credit, shortfall.Points > 0f ? -shortfall.Points : balance, shortfall);
    }

    // War weariness and time can pay for an armistice, terms and an occupation.
    // To acquire more, spend positive war score or give something in return.
    // While out-held, the unsupported part must be exchanged in its entirety.
    // The same credit covers the same land once, even when both limits bind.
    private MilitaryShortfall MilitaryGap(PeaceDemand demand, UnoccupiedLand unoccupied, float subject, float credit)
    {
        // A forced dependency spends the same earned points as unoccupied
        // ground. Occupying an ally is no leverage over the leader itself.
        var dependency = subject > 0f && PriceMilitaryClaims(demand);
        var unsupportedSubject = false;
        if (dependency)
        {
            EnsureSurveyed();
            unoccupied.Cost += subject;
            unsupportedSubject = _heldOnLeader == 0 || _heldAgainst > _heldAcross;
            if (unsupportedSubject) unoccupied.Unsupported += subject;
        }
        if (unoccupied.Cost <= 0f) return default;
        var unfunded = unoccupied.Cost - MathF.Max(0f, SignedScore);
        var missing = MathF.Max(unfunded, unoccupied.Unsupported) - credit;
        if (missing <= 0f) return default;
        var local = unoccupied.Unsupported >= unfunded;
        return new(missing, local, dependency && (!local || unsupportedSubject));
    }

    internal bool Fits(PeaceDemand demand, float budget) =>
        NetBalance(demand, out var price) >= 0f && price <= budget;
}
