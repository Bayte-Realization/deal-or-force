using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class LandBattle
{
    // Display samples only. A loaded battle rebuilds them during its next
    // exchange, just like the factor breakdown. No change to saved round rows.
    [System.Text.Json.Serialization.JsonIgnore] public BattleReadout.Holdout LastHoldout { get; internal set; }
    [System.Text.Json.Serialization.JsonIgnore] internal BattleReadout.Endurance AttackerEndurance;
    [System.Text.Json.Serialization.JsonIgnore] internal BattleReadout.Endurance DefenderEndurance;
    [System.Text.Json.Serialization.JsonIgnore] public BattleReadout.LineChange AttackerChange { get; internal set; }
    [System.Text.Json.Serialization.JsonIgnore] public BattleReadout.LineChange DefenderChange { get; internal set; }
}

/// <summary>Read-only battle telemetry shared by the map, roster and report.
/// Endurance balance is NOT victory probability: 50% means both sides have the same
/// estimated time before breaking at the recent organisation-loss rate.</summary>
public static class BattleReadout
{
    // Daily averages over the formations that spent supplies. Presentation
    // samples are transient and never decide the next exchange.
    public readonly record struct Holdout(int Formations, float SupplySpent, float OrganisationSaved)
    {
        internal Holdout Add(float supply, float organisation)
        {
            int n = Formations + 1;
            return new(n, SupplySpent + (supply - SupplySpent) / n,
                OrganisationSaved + (organisation - OrganisationSaved) / n);
        }
    }

    public enum LineChange { None, DifferentUnits, SameUnits }

    // Compare membership, not order. Say only what the units on the ground
    // reveal. A foreign cabinet's mobilisation decision is private.
    internal static LineChange Change(List<int> previous, List<Army> line, float lastOrg, float org)
    {
        if (previous.Count == 0 || org <= lastOrg + .005f) return LineChange.None;
        if (line.Count != previous.Count) return LineChange.DifferentUnits;
        for (var i = 0; i < line.Count; i++)
            if (!previous.Contains(line[i].Id)) return LineChange.DifferentUnits;
        return LineChange.SameUnits;
    }

    // Measure the cost over the same formations before and after each exchange.
    // A unit coming from reserve spends its existing organisation. Treating its
    // entry as a new supply of organisation made the balance jump on rotation.
    internal readonly record struct Endurance(float Remaining, float Last, float Previous, float Earlier, int Samples)
    {
        internal Endurance Record(float before, float after) =>
            new(after, Finite(before - after), Last, Previous, Math.Min(3, Samples + 1));

        internal float Rate => (Last + Previous + Earlier) / Math.Max(1, Samples);
    }

    public readonly record struct Assessment(bool Known, float AttackerShare,
        float AttackerDays, float DefenderDays)
    {
        public float ShareFor(bool attacker) => attacker ? AttackerShare : 1f - AttackerShare;
        public string StatusFor(bool attacker) => !Known ? "Assessing battle" :
            ShareFor(attacker) > .55f ? "Holding the advantage" :
            ShareFor(attacker) < .45f ? "Under pressure" : "Contested battle";
    }

    public static Assessment Assess(LandBattle battle, float breakOrganisation)
    {
        if (battle.Ended)
            return battle.WinnerId < 0 ? new(false, .5f, 0, 0) :
                new(true, battle.WinnerId == battle.AttackerId ? 1 : 0, 0, 0);
        if (battle.Rounds.Count == 0) return new(false, .5f, 0, 0);
        var attack = battle.AttackerEndurance;
        var defence = battle.DefenderEndurance;
        if (attack.Samples > 0 && defence.Samples > 0)
            return Compare(attack.Remaining, defence.Remaining, attack.Rate, defence.Rate);

        // A saved round describes only the line. Until the first live sample,
        // don't predict defeat from a spent line with unmeasured reserves.
        if ((battle.AttackerInLine > 0 && battle.Attackers.Count > battle.AttackerInLine) ||
            (battle.DefenderInLine > 0 && battle.Defenders.Count > battle.DefenderInLine))
            return new(false, .5f, 0, 0);

        var last = battle.Rounds[^1];
        var attackerRate = 0f;
        var defenderRate = 0f;
        var samples = Math.Min(3, battle.Rounds.Count);
        for (var index = battle.Rounds.Count - samples; index < battle.Rounds.Count; index++)
        {
            var round = battle.Rounds[index];
            // For legacy saves only. Damage names describe fire DEALT, not received.
            attackerRate += Finite(round.HasOrganisationTelemetry ?
                round.AttackerOrganisationSpent : round.DefenderDamage);
            defenderRate += Finite(round.HasOrganisationTelemetry ?
                round.DefenderOrganisationSpent : round.AttackerDamage);
        }
        return Compare(Unit(last.AttackerOrganisation) - Unit(breakOrganisation),
            Unit(last.DefenderOrganisation) - Unit(breakOrganisation), attackerRate / samples, defenderRate / samples);
    }

    private static Assessment Compare(float attack, float defence, float attackerRate, float defenderRate)
    {
        if (attackerRate <= 0 && defenderRate <= 0) return new(false, .5f, 0, 0);
        var a = Finite(attack) / Math.Max(.0001f, Finite(attackerRate));
        var d = Finite(defence) / Math.Max(.0001f, Finite(defenderRate));
        // Floating point safety also makes hand-edited saves safe to display.
        a = Math.Min(10000, a);
        d = Math.Min(10000, d);
        return new(true, a + d <= .0001f ? .5f : Unit(a / (a + d)), a, d);
    }

    public readonly record struct Condition(float Organisation, float Equipment, float Strength,
        float Supply, float Cohesion, int Personnel, int Formations);

    public readonly record struct Deployment(int LinePersonnel, float LineSupply, int ReadyReserves, int ReadyPersonnel);

    /// <summary>Count a reserve only if it can replace a broken formation.
    /// Retreating troops and exhausted reserves are neither in the line nor ready.</summary>
    public static Deployment Deployed(BattleSideSnapshot side, float breakOrganisation)
    {
        var linePersonnel = 0;
        var ready = 0;
        var readyPersonnel = 0;
        float supply = 0f, divisions = 0f;
        foreach (var unit in side.Formations)
        {
            if (unit.Role == BattleFormationRole.Frontline)
            {
                linePersonnel += unit.Personnel;
                supply += unit.Supply * unit.Divisions;
                divisions += unit.Divisions;
            }
            else if (unit.Role == BattleFormationRole.Reserve && unit.Organisation > breakOrganisation)
            {
                ready++;
                readyPersonnel += unit.Personnel;
            }
        }
        return new(linePersonnel, divisions > 0 ? supply / divisions : 0f, ready, readyPersonnel);
    }

    public static Condition Summarise(IEnumerable<Army> armies)
    {
        var weight = 0f;
        var org = 0f; var equipment = 0f; var strength = 0f; var supply = 0f; var cohesion = 0f;
        var personnel = 0; var count = 0;
        foreach (var army in armies)
        {
            if (army is null || !float.IsFinite(army.Divisions) || army.Divisions < .1f) continue;
            var w = Math.Max(.01f, Finite(army.Divisions));
            weight += w;
            org += Unit(army.Organisation) * w;
            equipment += Unit(army.Equipment) * w;
            strength += Unit(army.Strength) * w;
            supply += Unit(army.SupplyLevel) * w;
            cohesion += Unit(army.Cohesion) * w;
            personnel += Math.Max(0, army.Personnel);
            count++;
        }
        return weight == 0 ? default :
            new(org / weight, equipment / weight, strength / weight,
                supply / weight, cohesion / weight, personnel, count);
    }

    private static float Finite(float value) => float.IsFinite(value) ? Math.Max(0, value) : 0;
    public static float Unit(float value) => Math.Clamp(Finite(value), 0, 1);
}
