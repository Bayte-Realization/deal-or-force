// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>One settled market week. Routes retain sale prices, while the fiscal basis
/// is already settled separately after repricing. Never rerun either calculation here.</summary>
internal static class TradeReading
{
    internal static string Summary(Nation nation, bool settled)
    {
        if (!settled) return Loc.Format("{0} · {1}", nation.DisplayName,
            Loc.Get("The first economic week has not closed yet."));
        return Loc.Format("trade.week.totals", nation.DisplayName,
            Fmt.Money(nation.ImportValue), Fmt.Money(nation.ExportValue),
            Signed(nation.ExportValue - nation.ImportValue), Signed(nation.WeeklyTradeBalance),
            Fmt.Percent(nation.MarketAccess));
    }

    private static string Signed(float amount)
    {
        if (MathF.Abs(amount) < .0000005f) return Fmt.Money(0);
        var value = MathF.Abs(amount);
        return (amount > 0 ? "+" : "−") + (value < .00005f ? Fmt.ContractMoney(value) : Fmt.Money(value));
    }

    internal static string BudgetNote(Defines rules) =>
        Loc.Format("trade.week.budget", Fmt.Percent(rules.MarketTreasuryTradeShare));

    // Rounding is purely visual. Keep supply and shortage navigation on the actual quote.
    internal static float DisplayedNet(float quantity) =>
        MathF.Round(quantity, 1, MidpointRounding.AwayFromZero);

    internal static string NetText(float displayed) =>
        Fmt.Number(displayed == 0 ? 0 : displayed, "+0.0;−0.0;0.0");

    internal static string NetColour(float displayed) => displayed switch
    {
        > 0 => "state.positive",
        < 0 => "state.negative",
        _ => "text.body_soft"
    };

    internal static string Domestic(MarketQuote quote) => quote.Drawn > 0
        ? Loc.Format("trade.good.stored", Fmt.Number(quote.Made), Fmt.Number(quote.Drawn), Fmt.Number(quote.Demand))
        : Loc.Format("trade.good.output", Fmt.Number(quote.Production), Fmt.Number(quote.Demand));

    internal static string Foreign(MarketQuote quote) => Loc.Format("trade.good.flows",
        Fmt.Number(quote.Imports), Fmt.Number(quote.Exports), Fmt.Money(quote.Price));
}
