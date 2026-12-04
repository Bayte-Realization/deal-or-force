using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    /// <summary>The day the industry ministry last laid out the production programme, or -1.</summary>
    public int IndustryMonthDay = -1;

    /// <summary>
    /// What it found in each pool on that day: "line" (a priority line is open), "no_shortage"
    /// (nothing of that pool is short), "no_room" (every other good needs the whole pool) or
    /// "no_capacity" (no factories in the pool). Civilian first, then military.
    /// </summary>
    public string IndustryCivilianNote = "";
    public string IndustryMilitaryNote = "";
}

/// <summary>
/// The delegated industry ministry lays out the production programme: how much of the civilian
/// industry works for the army, and which good each pool puts first.
///
/// The player asked for it (4 December 2026): handing industry over chose production methods and
/// national projects, and left the production screen exactly as the player had left it - lines,
/// cells and conversion. It now runs the screen by the rules the screen itself obeys:
///
///   - CONVERSION follows the situation by the rule every government keeps for its own arms
///     focus: a fifth of the way a month towards forty per cent at war, twenty under threat and
///     four at peace (AiWartimeArmsFocus, AiPeacetimeArmsFocus);
///   - a LINE is opened only where it helps. A unit nobody has claimed already works for every
///     good of its pool, and a line takes units away from every OTHER good of the pool - so two
///     lines in one pool lower each other's goods, and a line for a good nobody is short of only
///     costs. The ministry therefore keeps at most one line per pool: for the good the country is
///     most short of (essential goods first, arms first in a war or under threat), holding only
///     the units every other good of the pool can spare - what their own demand and exports leave,
///     with a tenth to spare, and never more than three fifths of the pool;
///   - it goes through SetProductionProgrammeCommand, the player's own door, and writes down what
///     it found (IndustryCivilianNote, IndustryMilitaryNote) so the screen can say so.
///
/// Only for a player who handed industry over: the computer's own governments set their arms focus
/// in GovernTheBudget and open no lines, and the world is balanced on that.
/// </summary>
public static partial class AiStatecraft
{
    internal static void RunTheIndustry(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || nation.Landless || nation.Population <= 0) return;
        var d = campaign.Defines;
        var atWar = AiFiscalPolicy.AtWar(campaign, nation);
        var threatened = !atWar && (nation.WarPlanTargetId >= 0 || Threatened(campaign, nation));
        var states = campaign.StatesOf(nation);
        var current = ProductionProgramme.Allocate(states, nation);

        // Conversion, by the rule every government keeps for its arms focus.
        var focus = atWar ? d.AiWartimeArmsFocus : threatened ? d.AiWartimeArmsFocus * 0.5f : d.AiPeacetimeArmsFocus;
        var raw = current.RawCivilian;
        var share = raw == 0 ? 0f : current.Converted / (float)raw;
        var converted = (int)MathF.Round(M.Lerp(share, focus, 0.20f) * raw);
        var goal = (int)MathF.Round(M.Clamp(focus, 0f, 1f) * raw);
        // A fifth of a small gap rounds to nothing; one unit a month still gets there.
        if (converted == current.Converted && goal != current.Converted) converted += Math.Sign(goal - current.Converted);
        converted = Math.Clamp(converted, 0, raw);

        var plan = ProductionProgramme.Allocate(states, new Nation { ConvertedCivilianUnits = converted });
        var lines = new List<ProductionLine>();
        var armsFirst = atWar || threatened;
        if (PriorityLine(nation, current, plan, ProductionPool.Military, armsFirst, out var militaryNote) is { } military)
            lines.Add(military);
        if (PriorityLine(nation, current, plan, ProductionPool.Civilian, armsFirst, out var civilianNote) is { } civilian)
            lines.Add(civilian);

        new SetProductionProgrammeCommand
        {
            IssuerId = nation.Id, ArmsFocus = raw == 0 ? 0f : converted / (float)raw,
            ConvertedCivilianUnits = converted, Lines = lines
        }.Apply(campaign);
        nation.IndustryMonthDay = campaign.ElapsedDays;
        nation.IndustryCivilianNote = civilianNote;
        nation.IndustryMilitaryNote = militaryNote;
        Count("industry_programme_lines_" + lines.Count);
    }

    /// <summary>
    /// The one line a pool should have, or none. <paramref name="current"/> is the programme the
    /// last week's output was made under (so a good already held back by a line is read at its full
    /// strength), <paramref name="plan"/> the capacity after this month's conversion.
    /// </summary>
    internal static ProductionLine PriorityLine(Nation nation, ProductionAllocation current, ProductionAllocation plan,
        ProductionPool pool, bool armsFirst, out string note)
    {
        note = "no_capacity";
        var capacity = plan.Capacity(pool);
        if (capacity <= 0) return null;

        Commodity top = default;
        var topWeight = 0f;
        var found = false;
        var needs = new List<(Commodity Good, float Need)>();
        foreach (var good in ProductionProgramme.Lineable)
        {
            if (ProductionProgramme.PoolOf(good) != pool) continue;
            if (!nation.Market.TryGetValue(good, out var quote)) continue;
            var wanted = MathF.Max(0f, quote.Demand) + MathF.Max(0f, quote.Exports);
            if (wanted <= 0.001f) continue;
            var fraction = nation.ProductionLines.Count > 0 ? current.Fraction(good, pool) : 1f;
            var full = MathF.Max(0f, quote.Production) / MathF.Max(0.1f, fraction);
            needs.Add((good, full <= 0.0001f ? 1f : M.Clamp(wanted * 1.1f / full, 0f, 1f)));

            var shortBy = 1f - quote.Satisfaction;
            if (quote.Production >= quote.Demand || shortBy <= 0.03f) continue;
            var essential = CommodityCatalog.Get(good)?.EssentialWeight ?? 0f;
            var weight = shortBy * MathF.Max(0.2f, essential) * (armsFirst && pool == ProductionPool.Military ? 2f : 1f);
            if (weight <= topWeight) continue;
            topWeight = weight;
            top = good;
            found = true;
        }
        if (!found) { note = "no_shortage"; return null; }

        var mostNeeded = 0f;
        foreach (var (good, need) in needs)
            if (good != top) mostNeeded = MathF.Max(mostNeeded, need);
        var reserve = Math.Min((int)MathF.Floor((1f - mostNeeded) * capacity), (int)MathF.Floor(capacity * 0.6f));
        if (reserve < 1) { note = "no_room"; return null; }
        note = "line";
        return new ProductionLine { Good = top, Units = reserve };
    }
}
