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

    internal readonly record struct MilitaryShortfall(float Points, bool Local, bool Dependency, bool Imposed = false)
    {
        public string Explain(Defines rules)
        {
            var missing = MathF.Ceiling(Points * 100f) / 100f;
            if (Imposed) return Loc.Format("peace.err.imposed_terms", missing);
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

    // The AI adds terms to a fixed border and set of concessions in one
    // pass. A change to either, or signing, always gets a fresh assessment.
    internal readonly record struct DraftBorder(float Land, float Unoccupied, float Unsupported,
        float Credit, float Concessions);

    internal DraftBorder AssessBorder(PeaceDemand demand)
    {
        var land = LandCost(demand, out var unoccupied);
        var credit = OfferCredit(demand, out var concessions);
        return new(land, unoccupied.Cost, unoccupied.Unsupported, credit, concessions);
    }

    internal PriceQuote Quote(PeaceDemand demand) =>
        demand is null ? new(0f, 0f, Budget, default) : Quote(demand, AssessBorder(demand));

    private PriceQuote Quote(PeaceDemand demand, DraftBorder border)
    {
        var credit = border.Credit;
        var gross = WithTerms(demand, border.Land, out var subject);
        var score = SignedScore;
        var floor = !_separate && demand.HasOffers && score < 0f ? -score * .65f : 0f;
        var balance = Budget - (gross - credit) - floor;
        if (_separate || balance < 0f) return new(gross, credit, balance, default);
        var shortfall = MilitaryGap(demand, border, subject);
        return new(gross, credit, shortfall.Points > 0f ? -shortfall.Points : balance, shortfall);
    }

    // War weariness and time can pay for an armistice, terms and an occupation.
    // To acquire more, spend positive war score or give something in return.
    // While out-held, the unsupported part must be exchanged in its entirety.
    // The same credit covers the same land once, even when both limits bind.
    private MilitaryShortfall MilitaryGap(PeaceDemand demand, DraftBorder border, float subject)
    {
        // A forced dependency spends the same earned points as unoccupied
        // ground. Occupying an ally is no leverage over the leader itself.
        var dependency = subject > 0f && PriceMilitaryClaims(demand);
        var unsupportedSubject = false;
        var unoccupied = border.Unoccupied;
        var unsupported = border.Unsupported;
        if (dependency)
        {
            EnsureSurveyed();
            unoccupied += subject;
            unsupportedSubject = _heldOnLeader == 0 || _heldAgainst > _heldAcross;
            if (unsupportedSubject) unsupported += subject;
        }
        var earned = MathF.Max(0f, SignedScore);
        var unfunded = unoccupied - earned;
        var missing = MathF.Max(unfunded, unsupported) - border.Credit;
        if (missing > 0f)
        {
            var local = unsupported >= unfunded;
            return new(missing, local, dependency && (!local || unsupportedSubject));
        }

        // A side falling back can still negotiate a truce. To extract money,
        // tariff cuts or military penalties, it must cover the combined bill
        // with earned points or real concessions. A longer truce is mutual.
        if (!demand.ImposesTerms || demand.Unconditional || _war is not { CivilConflict: false, Ended: false } ||
            _proposer is null || _loser is null || (_proposer.IsHuman && _loser.IsHuman) ||
            SignedScore >= _campaign.Defines.AiPeaceDecisiveScore) return default;
        var imposed = WithImposedTerms(demand, border.Unoccupied);
        if (dependency) imposed += subject;
        var gap = imposed - earned - border.Concessions;
        if (gap <= 0f) return default;
        var behind = _surveyed && _surveyMapRevision == _campaign.MapRevision &&
                     _surveyOwnershipRevision == _campaign.OwnershipRevision
            ? _heldAgainst > _heldAcross
            : OpponentHoldsMore(_campaign, _war, _proposer.Id);
        return behind ? new(gap, false, false, Imposed: true) : default;
    }

    // A money-only proposal has no province price survey. Skip the matching
    // stretches of the two maps, including provinces absent from this war's log.
    private static bool OpponentHoldsMore(Campaign c, StrategicWar war, int proposer)
    {
        if (c.ProvinceMap is not { } map || c.ProvinceController is not { } flags) return false;
        var titles = map.ProvinceToNation;
        var end = Math.Min(flags.Length, map.ProvinceCount + 1);
        var balance = 0;
        for (int p = 1; p < end; p++)
        {
            p += flags.AsSpan(p, end - p).CommonPrefixLength(titles.AsSpan(p, end - p));
            if (p == end) break;
            if (map.IsWater(p) || c.NationByMapIndex(titles[p]) is not { } owner ||
                c.NationByMapIndex(flags[p]) is not { } holder || !war.Opposes(owner.Id, holder.Id)) continue;
            balance += war.Opposes(proposer, owner.Id) ? 1 : -1;
        }
        return balance < 0;
    }

    internal bool Fits(PeaceDemand demand, DraftBorder border, float budget)
    {
        var quote = Quote(demand, border);
        return float.IsFinite(quote.Cost) && quote.NetBalance >= 0f && quote.Cost <= budget;
    }

    internal bool Fits(PeaceDemand demand, float budget) =>
        NetBalance(demand, out var price) >= 0f && price <= budget;
}
