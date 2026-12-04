using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// What a delegated treasury or industry ministry did on its last month, as a sentence a screen
/// shows beside the levers it moved. One place for both texts, so the state screen, the new
/// shell's economy page and the production screen say the same thing in the same words.
/// </summary>
internal static class MinistryReports
{
    /// <summary>The treasury's aim and every line it moved; empty while the budget is the player's.</summary>
    public static string Treasury(Nation nation)
    {
        if (nation is null || !Delegation.Holds(nation, Delegation.Budget)) return "";
        if (nation.TreasuryMonthDay < 0) return Loc.Get("The treasury sets the budget on its first month.");
        var aim = Loc.Get(nation.TreasuryAim switch
        {
            "short" => "Bills are owed or the debt is in trouble, so the treasury aims for a surplus.",
            "rebuild" => "Reserves are under comfort, so the treasury aims for a small surplus.",
            "war_chest" => "At war, the treasury spends the reserves down over two years.",
            "spend_down" => "Reserves are past comfort, so the treasury spends the excess over three years.",
            _ => "The treasury aims to balance the budget."
        });
        if (nation.TreasuryMoves.Count == 0)
            return aim + " " + Loc.Get("On its last month every line was already where it aims.");
        var moves = new List<string>(nation.TreasuryMoves.Count);
        foreach (var move in nation.TreasuryMoves)
            moves.Add(string.Format(CultureInfo.CurrentCulture, "{0} {1} → {2}",
                Loc.Get(BudgetCore.Find(move.Line)?.Name ?? move.Line), Percent(move.From), Percent(move.To)));
        return aim + " " + Loc.Format("On its last month it moved: {0}.", string.Join(", ", moves));
    }

    /// <summary>What the industry ministry found in each pool; empty while production is the player's.</summary>
    public static string Industry(Nation nation)
    {
        if (nation is null || !Delegation.Holds(nation, Delegation.Industry)) return "";
        if (nation.IndustryMonthDay < 0) return Loc.Get("The industry ministry lays out the programme on its first month.");
        return Loc.Format("The industry ministry. Civilian: {0}. Military: {1}.",
            Pool(nation, nation.IndustryCivilianNote, ProductionPool.Civilian),
            Pool(nation, nation.IndustryMilitaryNote, ProductionPool.Military));
    }

    private static string Pool(Nation nation, string note, ProductionPool pool)
    {
        if (note == "line")
            foreach (var line in nation.ProductionLines)
                if (line is not null && ProductionProgramme.PoolOf(line.Good) == pool)
                    return Loc.Format("{0} first, with the units the other goods can spare",
                        Loc.Get(CommodityCatalog.Get(line.Good).Name));
        return Loc.Get(note switch
        {
            "no_shortage" => "nothing is short, so every free unit works for every good",
            "no_room" => "the other goods need every unit, so a line would only cost",
            _ => "no factories"
        });
    }

    private static string Percent(float rate) => rate.ToString("P1", CultureInfo.CurrentCulture);
}
