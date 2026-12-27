// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace DealOrForce.Simulation;

/// <summary>Terms are always displayed in the author's order, even when the save uses the opposite order.</summary>
public readonly record struct SnapshotSide(float Grievance, bool Guarantee, bool Passage, bool Embargo)
{
    internal static SnapshotSide Of(DiplomaticRelation pair, int country) =>
        new(pair.GrievanceOf(country), pair.GuaranteedBy(country), pair.GrantsMilitaryAccess(country), pair.EmbargoBy(country));
}

public sealed record ScenarioSnapshotTerms(DiplomaticStance Stance, float Opinion, float Tension, float Structural,
    float Cohesion, int TruceDays, bool Pact, bool Trade, SnapshotSide First, SnapshotSide Second)
{
    internal static ScenarioSnapshotTerms Of(DiplomaticRelation pair, int first, int today) =>
        new(pair.Stance, pair.Opinion, pair.Tension, pair.StructuralTension, pair.AllianceCohesion,
            Math.Max(0, pair.TruceUntil - today), pair.NonAggressionPact, pair.TradeAgreement,
            SnapshotSide.Of(pair, first), SnapshotSide.Of(pair, pair.Other(first)));

    internal static InvalidDataException Invalid(string field) =>
        new(Loc.Format("scenario.pair.invalid", Loc.Get(field)));

    internal void Validate(ScenarioSnapshotTerms old)
    {
        Range(Opinion, -100, 100, "scenario.pair.opinion");
        Range(Tension, 0, 100, "scenario.pair.tension");
        Range(Structural, 0, 100, "scenario.pair.floor");
        Range(First.Grievance, 0, 100, "scenario.pair.grievance");
        Range(Second.Grievance, 0, 100, "scenario.pair.grievance");
        Range(Cohesion, 0, 1, "scenario.pair.cohesion");
        if (!Enum.IsDefined(Stance)) throw Invalid("scenario.pair.stance");
        if (TruceDays is < 0 or > 365000 || Stance == DiplomaticStance.Truce && TruceDays == 0)
            throw Invalid("scenario.pair.truce");
        if ((Stance == DiplomaticStance.AtWar) != (old.Stance == DiplomaticStance.AtWar))
            throw new InvalidDataException(Loc.Get("scenario.pair.war"));
        if (Stance == DiplomaticStance.AtWar && (Pact && !old.Pact || Trade && !old.Trade || TruceDays > old.TruceDays))
            throw new InvalidDataException(Loc.Get("scenario.pair.war"));
        if (Trade && (First.Embargo || Second.Embargo) &&
            (!old.Trade || old.First.Embargo != First.Embargo || old.Second.Embargo != Second.Embargo))
            throw new InvalidDataException(Loc.Get("scenario.pair.trade_conflict"));
    }

    private static void Range(float value, float min, float max, string field)
    {
        if (!float.IsFinite(value) || value < min || value > max) throw Invalid(field);
    }

    internal void Apply(Campaign c, DiplomaticRelation pair, int first, ScenarioSnapshotTerms old)
    {
        Validate(old);
        if (Stance != old.Stance) ChangeStance(c, pair);
        if (TruceDays != old.TruceDays)
            pair.TruceUntil = TruceDays == 0 ? 0 : checked(c.ElapsedDays + TruceDays);
        pair.AllianceCohesion = Cohesion;
        if (Trade != old.Trade)
        {
            // A starting condition must not consume the first diplomatic action.
            var actionDay = pair.LastActionDay;
            if (Trade) AgreementSystem.Sign(c, pair, AgreementKind.TradeAgreement);
            else AgreementSystem.End(c, pair, AgreementSystem.TradeEnd.Expired);
            pair.LastActionDay = actionDay;
        }
        pair.NonAggressionPact = Pact;
        if (Pact != old.Pact) SetReason(c, pair, "non_aggression_pact", Pact);
        Sides(pair, first);
        if ((First.Guarantee || Second.Guarantee) != (old.First.Guarantee || old.Second.Guarantee))
            SetReason(c, pair, "guaranteed_us", First.Guarantee || Second.Guarantee);
        pair.StructuralTension = Structural;
        if (Tension != old.Tension)
        {
            pair.Tension = Tension;
            if (Stance != DiplomaticStance.AtWar) pair.TensionStage = (int)Escalation.StageFor(c.Defines, pair);
            pair.TensionStageDay = c.ElapsedDays;
        }
        Reprice(c, pair, Opinion != old.Opinion ? Opinion : null);
    }

    private void ChangeStance(Campaign c, DiplomaticRelation pair)
    {
        var allied = Stance == DiplomaticStance.Allied;
        if (allied || pair.Stance == DiplomaticStance.Allied)
        {
            pair.AllianceSinceDay = allied ? c.ElapsedDays : -9999;
            pair.AllianceStrainedDays = 0;
            if (!allied) AlliancePrograms.Clear(pair);
            SetReason(c, pair, "alliance", allied);
        }
        pair.Stance = Stance;
    }

    private void Sides(DiplomaticRelation pair, int first)
    {
        var (a, b) = pair.A == first ? (First, Second) : (Second, First);
        pair.GrievanceA = a.Grievance;
        pair.GrievanceB = b.Grievance;
        pair.GuaranteeByA = a.Guarantee;
        pair.GuaranteeByB = b.Guarantee;
        pair.MilitaryAccessByA = a.Passage;
        pair.MilitaryAccessByB = b.Passage;
        pair.EmbargoByA = a.Embargo;
        pair.EmbargoByB = b.Embargo;
    }

    private static void SetReason(Campaign c, DiplomaticRelation pair, string reason, bool active)
    {
        if (active) OpinionSystem.Remember(c, pair, reason, 1, settle: false);
        else OpinionSystem.Forget(c, pair, reason, settle: false);
    }

    // Opinion is derived. Keep all existing reasons, pricing any requested correction
    // as one ordinary, decaying entry. Re-editing never stacks a second correction.
    internal static void Reprice(Campaign c, DiplomaticRelation pair, float? desired)
    {
        if (desired is { } score)
        {
            OpinionSystem.Forget(c, pair, "opening_goodwill", settle: false);
            OpinionSystem.Forget(c, pair, "opening_mistrust", settle: false);
            var difference = score - OpinionSystem.Unclamped(c, pair);
            var id = difference < 0 ? "opening_mistrust" : "opening_goodwill";
            if (MathF.Abs(difference) >= .05f)
            {
                var weight = OpinionCatalog.Find(id)?.Opinion ?? 0;
                if (weight * difference <= 0) throw Invalid("scenario.pair.opinion");
                OpinionSystem.Remember(c, pair, id, difference / weight, settle: false);
            }
        }
        OpinionSystem.Settle(c, pair);
        if (desired is { } exact && MathF.Abs(pair.Opinion - exact) > .051f) throw Invalid("scenario.pair.opinion");
    }
}
