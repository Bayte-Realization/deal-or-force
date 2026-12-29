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

    // At one decimal place a small importer can show zero demand and zero purchases
    // alongside a real shortage. Use up to four decimals in both views below 0.1.
    private const float LargeQuantity = 10_000f;

    internal static string Quantity(float amount) => FormatQuantity(amount, "0.0");
    private static string Detail(float amount) => FormatQuantity(amount, "0.00");

    private static string FormatQuantity(float amount, string ordinary)
    {
        if (!float.IsFinite(amount)) return "—";
        if (amount == 0f) return Fmt.Number(0f, ordinary);
        return Fmt.Number(amount, MathF.Abs(amount) switch
        {
            < .0001f => "0.#E0",
            < .1f => "0.00##",
            >= LargeQuantity => "0.##E0",
            _ => ordinary
        });
    }

    // Rounding is purely visual. Keep supply and shortage navigation on the actual quote.
    internal static float DisplayedNet(float quantity) =>
        MathF.Round(quantity, MathF.Abs(quantity) < .1f ? 4 : 1, MidpointRounding.AwayFromZero);

    internal static string NetText(float displayed)
    {
        if (!float.IsFinite(displayed)) return "—";
        string format = MathF.Abs(displayed) switch
        {
            > 0f and < .1f => "+0.00##;−0.00##",
            >= LargeQuantity => "+0.##E0;−0.##E0",
            _ => "+0.0;−0.0;0.0"
        };
        return Fmt.Number(displayed == 0 ? 0f : displayed, format);
    }

    internal static string NetColour(float displayed) => displayed switch
    {
        > 0 => "state.positive",
        < 0 => "state.negative",
        _ => "text.body_soft"
    };

    internal static string Domestic(MarketQuote quote) => quote.Drawn > 0
        ? Loc.Format("trade.good.stored", Detail(quote.Made), Detail(quote.Drawn), Detail(quote.Demand))
        : Loc.Format("trade.good.output", Detail(quote.Production), Detail(quote.Demand));

    internal static string Foreign(MarketQuote quote) => Loc.Format("trade.good.flows",
        Detail(quote.Imports), Detail(quote.Exports), Fmt.Money(quote.Price));
}
