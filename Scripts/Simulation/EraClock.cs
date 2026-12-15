using System;
using System.IO;
using System.Numerics;

namespace DealOrForce.Simulation.Eras;

// Shared by the game and EraLab. Rules follow the scenario's own ladder.
// Signs are monotone within the current transition. Each week is processed once.
public readonly record struct Gate(string Id, int From, int Latest, int Days, int Required, ulong AllowedSigns);
public readonly record struct EraClock(int Index, int EnteredDay, int LastWeek, ulong Met, ulong Forced)
{
    public EraClock Step(ReadOnlySpan<Gate> ladder, int day, int year, ulong observations, bool allowForce)
    {
        if ((uint)Index >= ladder.Length || ladder.Length > 64 || day < 0 || day % 7 != 0 || day < LastWeek)
            throw new ArgumentOutOfRangeException();
        if (LastWeek == day || Index + 1 == ladder.Length) return this;
        var gate = ladder[Index + 1];
        if (gate.Latest < gate.From || gate.Days <= 0 || gate.Required < 1 ||
            gate.Required > BitOperations.PopCount(gate.AllowedSigns)) throw new InvalidDataException(gate.Id);
        var met = Met | (observations & gate.AllowedSigns);
        var natural = year >= gate.From && BitOperations.PopCount(met) >= gate.Required;
        if (!natural && (!allowForce || year < gate.Latest))
            return this with { LastWeek = day, Met = met };
        return new(Index + 1, day, day, 0, natural ? Forced : Forced | (1UL << (Index + 1)));
    }

    public double Blend(int day, ReadOnlySpan<Gate> ladder)
    {
        if (EnteredDay < 0) return 1.0;
        var t = Math.Clamp((day - EnteredDay) / (double)ladder[Index].Days, 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Markers are weighted percentages of the next stage's known technologies.
    // No calendar grant, no loss when a neighbour enters a new era.
    public static int AdvanceCountry(int stage, ReadOnlySpan<int> scores)
    {
        if ((uint)stage >= scores.Length) throw new ArgumentOutOfRangeException(nameof(stage));
        while (stage + 1 < scores.Length && scores[stage + 1] >= 60) stage++;
        return stage;
    }
}
