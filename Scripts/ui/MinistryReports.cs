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
    public static string Treasury(Nation nation, Campaign campaign = null, bool showHolds = true)
    {
        var holds = showHolds ? TreasuryHoldView.Summary(campaign, nation) : "";
        var report = TreasuryReview(nation, campaign, holds.Length > 0);
        if (holds.Length == 0) return report;
        return report.Length == 0 ? holds : report + "\n" + holds;
    }

    private static string TreasuryReview(Nation nation, Campaign campaign, bool protectedLines)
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
            return aim + " " + Loc.Get(protectedLines ? "treasury.hold.unchanged" : "On its last month every line was already where it aims.");
        var moves = new List<string>(nation.TreasuryMoves.Count);
        foreach (var move in nation.TreasuryMoves)
            moves.Add(string.Format(CultureInfo.CurrentCulture, "{0} {1} → {2}",
                Loc.Get(BudgetCore.Find(move.Line)?.NameFor(campaign) ?? move.Line), Percent(move.From), Percent(move.To)));
        return aim + " " + Loc.Format("On its last month it moved: {0}.", string.Join(", ", moves));
    }

    /// <summary>Only the review date and two outcomes survive a later edit to the lines.</summary>
    public static string Industry(Nation nation, Campaign campaign)
    {
        if (!Delegation.Holds(nation, Delegation.Industry)) return "";
        var day = nation.IndustryMonthDay;
        var date = day < 0 || day > campaign.ElapsedDays ? "" : ShellMessageModalView.DispatchDate(campaign, day);
        return IndustryReport.Decision(nation, date);
    }

    private static string Percent(float rate) => rate.ToString("P1", CultureInfo.CurrentCulture);
}
