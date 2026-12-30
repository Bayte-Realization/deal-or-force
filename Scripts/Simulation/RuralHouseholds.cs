// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Old rules omit the opt-in. Prices, priorities and output recipes stay in the catalogue.
    public float RuralHouseholdPurchaseShare { get; set; }
    public float RuralHouseholdTextileShare { get; set; } = .25f;
}

internal static class RuralHouseholds
{
    internal static float EraShare(string stage, float transition)
    {
        float step = .25f * Math.Clamp(transition, 0f, 1f);
        return stage switch
        {
            "confessional" or "absolutism" => 1f,
            "revolutions" => 1f - step,
            "industrial" => .75f - step,
            "imperialism" => .5f - step,
            "total_war" => .25f - step,
            _ => 0f
        };
    }

    // Only the surplus after domestic orders and signed exports is available.
    // Leave half of that surplus for storage. Do not spend a missing
    // good's allowance twice by assigning its share to the other good.
    internal static void Spend(MarketQuote goods, MarketQuote local, double wanted)
    {
        if (!(wanted > 0) || goods.Demand <= 0f) return;
        double room = ((double)local.Production - local.Demand - local.Exports) * .5;
        if (room <= 0d) return;
        var source = CommodityCatalog.Get(goods.Commodity).BasePrice;
        var target = CommodityCatalog.Get(local.Commodity).BasePrice;
        double move = Math.Min(Math.Min(wanted, goods.Demand), room * target / source);
        // Round both legs towards less spending at catalogue prices.
        float keep = RetainedDemand(goods.Demand, move);
        if (keep >= goods.Demand) return;
        double paid = (goods.Demand - (double)keep) * source;
        float order = AffordableOrder(local.Demand, paid, target);
        if (order <= local.Demand || order > local.Production) return;
        goods.Demand = keep;
        local.Demand = order;
    }

    private static float RetainedDemand(float demand, double move)
    {
        if (!(move > 0) || !double.IsFinite(move)) return demand;
        double balance = demand - move;
        float keep = (float)balance;
        return keep < balance ? MathF.BitIncrement(keep) : keep;
    }

    private static float AffordableOrder(float demand, double paid, float price)
    {
        float order = (float)(demand + paid / price);
        return (order - (double)demand) * price > paid ? MathF.BitDecrement(order) : order;
    }
}
