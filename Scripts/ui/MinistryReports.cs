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
    public static string Treasury(Nation nation, Campaign campaign = null)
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
                Loc.Get(BudgetCore.Find(move.Line)?.NameFor(campaign) ?? move.Line), Percent(move.From), Percent(move.To)));
        return aim + " " + Loc.Format("On its last month it moved: {0}.", string.Join(", ", moves));
    }

    /// <summary>
    /// What the industry ministry found in each pool, short enough for the row beside its switch on
    /// the production screen (the switch's own tooltip says how it decides); empty while production
    /// is the player's.
    /// </summary>
    public static string Industry(Nation nation, bool outlet = false)
    {
        if (nation is null || !Delegation.Holds(nation, Delegation.Industry)) return "";
        if (nation.IndustryMonthDay < 0) return Loc.Get("The industry ministry lays out the programme on its first month.");
        return Loc.Format("Civilian pool: {0} · military pool: {1}.",
            Pool(nation, nation.IndustryCivilianNote, ProductionPool.Civilian, outlet),
            Pool(nation, nation.IndustryMilitaryNote, ProductionPool.Military, outlet));
    }

    private static string Pool(Nation nation, string note, ProductionPool pool, bool outlet)
    {
        if (note == "line")
            foreach (var line in nation.ProductionLines)
                if (line is not null && ProductionProgramme.PoolOf(line.Good) == pool)
                    return Loc.Format("{0} first",
                        Loc.Get(CommodityCatalog.Get(line.Good).Name));
        return Loc.Get(note switch
        {
            // No line is needed, and the units are not idle: every unit works for every good of
            // the pool, and what the home market does not take goes abroad or into the stock.
            "no_shortage" => outlet ? "nothing is short; every unit works, the surplus goes to export and stock" : "nothing is short",
            "no_room" => "a line would only cost",
            _ => "no factories"
        });
    }

    private static string Percent(float rate) => rate.ToString("P1", CultureInfo.CurrentCulture);
}
