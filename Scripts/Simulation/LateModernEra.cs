using System;
using System.IO;
using System.Numerics;
using DealOrForce.Simulation.Eras;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    // Null for a world without the pilot and for saves predating it.
    public LateModernEra HistoricalEra { get; internal set; }
}

/// <summary>World-wide knowledge exchange in the late Cold War campaign.
/// Countries still have to research each technology. No historical event is forced.</summary>
public sealed partial class LateModernEra
{
    internal const string SetId = "late_modern";
    private const ulong Technology = 1, Commerce = 2, Society = 4;
    private const ulong Signals = Technology | Commerce | Society;
    private static readonly Gate[] Stages =
    {
        new("late_cold_war", 1970, 1986, 1, 0, 0),
        new("globalisation", 1988, 2005, 728, 2, Signals),
        new("multipolar", 2005, 2020, 728, 2, Signals)
    };

    internal EraClock Clock { get; private set; }
    private Gate[] Ladder => Continuous ? HistoricalStages : Stages;
    public bool Continuous { get; }
    // Per world, including the three-stage 1986 pilot. Only the upper date limit
    // is optional. The opening year and the actual observations still apply.
    public bool FreeProgression { get; private set; }

    internal static bool CanSetFreeProgression(Campaign world) =>
        world?.HistoricalEra is { } era && world.ElapsedHours == 0 && era.Clock.LastWeek < 0;

    internal static bool TrySetFreeProgression(Campaign world, bool enabled)
    {
        if (!CanSetFreeProgression(world)) return false;
        world.HistoricalEra.FreeProgression = enabled;
        return true;
    }

    public string Id => Ladder[Clock.Index].Id;
    public string NextId => Clock.Index + 1 < Ladder.Length ? Ladder[Clock.Index + 1].Id : "";
    // The clock only advances. An id absent from this campaign's ladder is not a past stage.
    internal bool HasPassed(string id)
    {
        var stages = Ladder;
        for (var i = 0; i < Clock.Index; i++)
            if (string.Equals(stages[i].Id, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public int SignalsMet => BitOperations.PopCount(Clock.Met);
    public int ForcedCount => BitOperations.PopCount(Clock.Forced);
    public float Transition { get; private set; }
    public float GlobalFactor { get; private set; }
    public float PartnerFactor { get; private set; }

    internal static void Start(Campaign world)
    {
        if (world.HistoricalEra is not null) return;
        int first = HistoricalStart(world);
        if (first >= 0)
        {
            world.HistoricalEra = new LateModernEra(new EraClock(first, -1, -1, 0, 0), 0, true);
            world.EraNorms.Enable(HistoricalStages[first].From);
            return;
        }
        if (world.ScenarioMeta?.EraSet == SetId && world.ScenarioMeta.Era == Stages[0].Id)
            world.HistoricalEra ??= new LateModernEra(new EraClock(0, -1, -1, 0, 0), 0);
    }

    internal static LateModernEra Restore(Campaign world, EraClock? saved, bool freeProgression = false)
    {
        if (saved is not { } clock) return null;
        int first = HistoricalStart(world);
        var full = first >= 0;
        if (!full) first = 0;
        if ((!full && world.ScenarioMeta?.EraSet != SetId) || clock.Index < first ||
            clock.Index >= (full ? HistoricalStages.Length : Stages.Length) ||
            clock.LastWeek < -1 || clock.LastWeek > world.ElapsedDays ||
            (clock.LastWeek >= 0 && clock.LastWeek % 7 != 0) ||
            clock.EnteredDay < -1 || clock.EnteredDay > clock.LastWeek ||
            (clock.Index == first) != (clock.EnteredDay < 0) ||
            (clock.Met & ~Signals) != 0 || (clock.Forced & ~((2UL << clock.Index) - (2UL << first))) != 0)
            throw new InvalidDataException("Invalid historical era state.");
        if (freeProgression && clock.Forced != 0)
            throw new InvalidDataException("A free-progression campaign cannot have calendar-forced eras.");
        return new LateModernEra(clock, world.ElapsedDays, full) { FreeProgression = freeProgression };
    }

    private LateModernEra(EraClock clock, int day, bool continuous = false)
    {
        Continuous = continuous;
        Clock = clock;
        UpdateRates(day - day % 7);
    }

    internal static void Tick(Campaign world)
    {
        var era = world.HistoricalEra;
        int day = world.ElapsedDays;
        if (era is null || day <= 0 || day % 7 != 0 || day <= era.Clock.LastWeek) return;
        if (era.NextId.Length != 0)
        {
            var signals = era.Continuous ? era.ObserveHistorical(world) : Observe(world, era.Clock.Index == 0);
            int previous = era.Clock.Index;
            era.Clock = era.Clock.Step(era.Ladder, day, world.Date.Year, signals, allowForce: !era.FreeProgression);
            if (era.Continuous && previous != era.Clock.Index) PartyPolitics.ResumeHistoricalParties(world);
        }
        // Keep blending after the final gate, even though no more observations are needed.
        era.UpdateRates(day);
    }

    private static ulong Observe(Campaign world, bool opening)
    {
        var key = opening ? "digital_education" : "digital_government";
        double total = 0, trained = 0, literate = 0, population = 0;
        int countries = 0;
        foreach (var n in world.Nations)
        {
            if (n.Landless || n.Population <= 0 || n.Movement is not null) continue;
            countries++;
            population += n.Population;
            literate += n.Literacy * (double)n.Population;
            if (n.Gdp <= 0) continue;
            total += n.Gdp;
            if (n.HasTechnology(key)) trained += n.Gdp;
        }
        if (total <= 0 || countries < 2) return 0;
        ulong signs = trained >= total * (opening ? 0.20 : 0.35) ? Technology : 0;
        // Count only up to the threshold. Neither dictionary order nor a larger
        // number of pacts can change a signal once it has been reached.
        int needed = (int)Math.Ceiling(countries * (opening ? 0.15 : 0.30));
        foreach (var pair in world.Relations.Values)
        {
            if (!pair.TradeAgreement || pair.Stance == DiplomaticStance.AtWar ||
                pair.EmbargoBy(pair.A) || pair.EmbargoBy(pair.B)) continue;
            if (--needed == 0) { signs |= Commerce; break; }
        }
        if (opening)
        {
            if (literate >= population * 0.80) signs |= Society;
        }
        else
        {
            int centres = 0;
            foreach (var n in world.Nations)
                if (!n.IsSubject && n.Movement is null && n.Population > 0 && !n.Landless &&
                    n.Gdp >= total * 0.04 && ++centres == 4) { signs |= Society; break; }
        }
        return signs;
    }

    private void UpdateRates(int day)
    {
        Transition = (float)Clock.Blend(day, Ladder);
        if (Continuous)
        {
            var step = Math.Max(0, Clock.Index - 1) + (Clock.Index > 0 ? Transition : 0f);
            GlobalFactor = MathF.Min(1f, .20f + step * .095f);
            PartnerFactor = .55f + step * .07f;
            return;
        }
        GlobalFactor = Clock.Index switch { 0 => 0.75f, 1 => 0.75f + 0.25f * Transition, _ => 1f };
        PartnerFactor = Clock.Index == 2 ? 1f + 0.15f * Transition : 1f;
    }

    internal void AdjustDiffusion(ref float global, ref float partners)
    {
        global *= GlobalFactor;
        partners *= PartnerFactor;
    }
}
