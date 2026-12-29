// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public static partial class Ultimatum
{
    // Local to the open review. A new world or a replacement country is a
    // different signature even if it happens to reuse the same numeric IDs.
    internal sealed record DealReview(Campaign World, Nation From, Nation To, string Terms, bool Valid);

    private static readonly JsonSerializerOptions ReviewFields = new()
    {
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    // Preserve values of public fields, including nested arrays. Holding a
    // Deal reference alone would let an in-place draft edit change both sides
    // of the comparison. Nothing here is saved, sent or used for AI decisions.
    internal static DealReview ReviewDeal(Campaign c, Nation from, Nation to, Deal deal)
    {
        if (!ValidateNegotiatedDeal(c, from, to, deal, out _))
            return new(c, from, to, "", false);
        var quote = QuoteSettlement(c, from, to, deal);
        var terms = JsonSerializer.Serialize(new
        {
            Table = deal,
            From = ReviewedSide(c, from, deal.From, quote.From),
            To = ReviewedSide(c, to, deal.To, quote.To),
            Truce = IsTradeOnly(deal) ? 0 : Math.Clamp(c.Defines.DealSettlementTruceDays, 0, 3650)
        }, ReviewFields);
        return new(c, from, to, terms, true);
    }

    private static object ReviewedSide(Campaign c, Nation owner, Side side, SettlementCash payment) => new
    {
        owner.Id, owner.MapIndex, owner.IsHuman,
        payment.CreditSent, payment.DebtPaid, payment.ReleasedCash, payment.ReleasedDebt,
        ReleaseShare = side.ReleaseRegions ? Dismantlement.Share(c, owner, side.Regions) : 0f,
        Ground = ReviewedGround(c, side.Regions)
    };

    internal static int[] ReviewedGround(Campaign c, int[] regions)
    {
        if (regions is not { Length: > 0 }) return Array.Empty<int>();
        var ids = regions.ToHashSet();
        var map = c.ProvinceMap;
        return Enumerable.Range(1, map.ProvinceCount)
            .Where(p => ids.Contains(map.ProvinceToState[p])).ToArray();
    }
}
