// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public static partial class Ultimatum
{
    private static float CreditFromBalances(float treasury, float debt)
    {
        var need = MathF.Max(0.25f, MathF.Max(0f, debt) * 0.12f);
        var cap = MathF.Max(0f, treasury) * 0.25f;
        var amount = MathF.Min(need, cap);
        return amount >= 0.05f && float.IsFinite(amount) ? MathF.Floor(amount * 100f) / 100f : 0f;
    }

    internal readonly record struct SettlementCash(float Balance, float CreditSent, float DebtPaid,
        float ReleasedCash, float ReleasedDebt);

    // Project the settlement in execution order. The earlier ceiling used to
    // validate a draft is not necessarily the credit paid after exchanging cash.
    internal static (SettlementCash From, SettlementCash To) QuoteSettlement(Campaign c, Nation from, Nation to, Deal deal)
    {
        var a = AfterExchange(c, from, deal.From, deal.To);
        var b = AfterExchange(c, to, deal.To, deal.From);
        var sent = deal.From.SovereignCredit ? CreditFromBalances(a.Balance, to.PublicDebt - b.ReleasedDebt) : 0f;
        var received = deal.To.SovereignCredit ? CreditFromBalances(b.Balance, from.PublicDebt - a.ReleasedDebt) : 0f;
        return (AfterCredit(a, from.PublicDebt, sent, received), AfterCredit(b, to.PublicDebt, received, sent));
    }

    private static SettlementCash AfterExchange(Campaign c, Nation nation, Side give, Side receive)
    {
        var balance = (float)((double)nation.Treasury - give.Cash + receive.Cash);
        if (!give.ReleaseRegions) return new(balance, 0, 0, 0, 0);
        var share = Dismantlement.Share(c, nation, give.Regions);
        var released = MathF.Max(0f, balance) * share;
        return new(balance - released, 0, 0, released, nation.PublicDebt * share);
    }

    private static SettlementCash AfterCredit(SettlementCash cash, float debt, float sent, float received)
    {
        if (sent > 0) return cash with { Balance = MathF.Max(0f, cash.Balance - sent), CreditSent = sent };
        if (received <= 0) return cash;
        var paid = MathF.Min(MathF.Max(0f, debt - cash.ReleasedDebt), received);
        return cash with { Balance = cash.Balance + (received - paid), DebtPaid = paid };
    }
}
