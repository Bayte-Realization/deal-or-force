using System;
using System.Collections.Generic;
using System.Numerics;
using DealOrForce.Simulation.Eras;

namespace DealOrForce.Simulation;

// Facts for the reader only. A sign stays earned even after its indicator falls.
// Dates and catalogue keys, rather than translated sentences, survive a save.
internal sealed record EraEvidence(GameDate Date, double Value, double Threshold, string Leader = "");
internal sealed record EraPassage(string Stage, string Technology, ulong Met, int EnteredDay,
    GameDate Date, bool Forced, EraEvidence Adoption, EraEvidence Trade, EraEvidence Society);

public sealed partial class LateModernEra
{
    private const int ObservationLeadYears = 5;
    private const int CentresNeeded = 4;
    private const double CentreShare = .04;
    private readonly record struct Criteria(string Technology, double Adoption, double Literacy, double Trade);
    private readonly record struct Reading(Criteria Rule, ulong Signs, double Adoption, double Literacy,
        int Pacts, int RequiredPacts, int Centres, string Leader, bool HasBase);
    private readonly List<EraPassage> _journal = new();

    internal int RequiredSignals => NextId.Length == 0 ? 0 : Ladder[Clock.Index + 1].Required;

    private Criteria Rule(int index, Defines rules)
    {
        if (!Continuous)
            return index == 0 ? new("digital_education", .20, .80, .15)
                              : new("digital_government", .35, 0, .30);
        var mark = Milestones[index];
        return new(mark.Key, Math.Clamp(rules.HistoricalAdoptionShare, .01f, 1f), mark.Literacy, mark.Trade);
    }

    // One calculation serves the weekly clock and the read-only status panel.
    // Preserve both ladders' original denominators and floating-point precision.
    private Reading Observe(Campaign world)
    {
        var index = Clock.Index;
        var rule = Rule(index, world.Defines);
        var empty = new Reading(rule, 0, 0, 0, 0, 0, 0, "", false);
        if (Continuous && world.Date.Year < Ladder[index + 1].From - ObservationLeadYears)
            return empty;
        double population = 0, literate = 0, output = 0, adopted = 0;
        int countries = 0;
        Nation leader = null;
        foreach (var n in world.Nations)
        {
            if (n.Landless || n.Population <= 0 || n.Movement is not null) continue;
            if (!Continuous) countries++;
            population += n.Population;
            literate += n.Literacy * (double)n.Population;
            if (n.Gdp <= 0) continue;
            if (Continuous) countries++;
            output += n.Gdp;
            if (!n.HasTechnology(rule.Technology)) continue;
            adopted += n.Gdp;
            if (leader is null || n.Gdp > leader.Gdp) leader = n;
        }
        if (countries < 2 || output <= 0) return empty;
        ulong signs = adopted >= output * rule.Adoption ? Technology : 0;
        // The historical table multiplies in float before taking the ceiling.
        int needed = Continuous ? (int)Math.Ceiling(countries * (float)rule.Trade)
                                : (int)Math.Ceiling(countries * rule.Trade);
        int pacts = 0;
        foreach (var pair in world.Relations.Values)
        {
            if (!pair.TradeAgreement || pair.Stance == DiplomaticStance.AtWar ||
                pair.EmbargoBy(pair.A) || pair.EmbargoBy(pair.B)) continue;
            if (++pacts == needed) { signs |= Commerce; break; }
        }
        int centres = 0;
        if (rule.Literacy > 0)
        {
            if (literate >= rule.Literacy * population) signs |= Society;
        }
        else
        {
            foreach (var n in world.Nations)
                if (!n.IsSubject && n.Movement is null && n.Population > 0 && !n.Landless &&
                    n.Gdp >= output * CentreShare && ++centres == CentresNeeded) { signs |= Society; break; }
        }
        return new(rule, signs, adopted / output, literate / population, pacts, needed, centres,
            leader?.Name ?? "", true);
    }

    private void Remember(Campaign world, EraClock previous, Reading reading)
    {
        var changed = Clock.Index != previous.Index;
        var earned = reading.Signs & ~previous.Met;
        if (!changed && earned == 0) return;
        var stage = Ladder[previous.Index + 1].Id;
        var date = world.Date;
        var recent = _journal.Count > 0 && _journal[^1].Stage == stage ? _journal[^1] : null;
        var byLiteracy = reading.Rule.Literacy > 0;
        var entry = new EraPassage(stage, reading.Rule.Technology, previous.Met | reading.Signs,
            changed ? Clock.EnteredDay : -1, date,
            changed && (Clock.Forced & (1UL << Clock.Index)) != 0,
            (earned & Technology) == 0 ? recent?.Adoption :
                new(date, reading.Adoption, reading.Rule.Adoption, reading.Leader),
            (earned & Commerce) == 0 ? recent?.Trade :
                new(date, reading.Pacts, reading.RequiredPacts),
            (earned & Society) == 0 ? recent?.Society :
                new(date, byLiteracy ? reading.Literacy : reading.Centres, byLiteracy ? reading.Rule.Literacy : CentresNeeded));
        if (recent is null) _journal.Add(entry);
        else _journal[^1] = entry;
    }

    internal EraPassage[] CaptureJournal() => _journal.Count == 0 ? null : _journal.ToArray();

    // Treat missing or inconsistent annotations as unknown. Only the clock may
    // decide the active stage. At most one row per transition, including the
    // currently observed gate, can survive loading an old or modified game.
    internal void RestoreJournal(EraPassage[] entries, Campaign world)
    {
        _journal.Clear();
        if (entries is null || entries.Length >= Ladder.Length) return;
        var previous = Continuous ? HistoricalStart(world) : 0;
        foreach (var row in entries)
        {
            if (row is null || (row.Met & ~Signals) != 0) continue;
            int index = Array.FindIndex(Ladder, g => g.Id == row.Stage);
            if (index <= previous || index > Clock.Index + 1) continue;
            if (index > Clock.Index)
            {
                if (row.EnteredDay != -1 || row.Forced || row.Met != Clock.Met) continue;
            }
            else if (row.EnteredDay < 0 || row.EnteredDay > Clock.EnteredDay ||
                     (index == Clock.Index && row.EnteredDay != Clock.EnteredDay) ||
                     row.Forced != ((Clock.Forced & (1UL << index)) != 0) ||
                     row.Forced == (BitOperations.PopCount(row.Met) >= Ladder[index].Required) ||
                     !DateValid(row.Date)) continue;
            if (row.Technology != Rule(index - 1, world.Defines).Technology ||
                !Valid(row.Adoption, Technology) || !Valid(row.Trade, Commerce) || !Valid(row.Society, Society)) continue;
            _journal.Add(row);
            previous = index;
            bool Valid(EraEvidence evidence, ulong bit) => evidence is null ||
                (row.Met & bit) != 0 && DateValid(evidence.Date) && double.IsFinite(evidence.Value) &&
                double.IsFinite(evidence.Threshold) && evidence.Threshold > 0;
        }
        static bool DateValid(GameDate date) => date.Month is >= 1 and <= 12 && date.Day is >= 1 and <= 31;
    }
}
