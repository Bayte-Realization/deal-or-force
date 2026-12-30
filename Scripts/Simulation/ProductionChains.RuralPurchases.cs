// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class ProductionChains
{
    internal static bool RuralPurchasesEnabled(Campaign world) =>
        world?.Defines.RuralHouseholdPurchaseShare > 0f && HistoricalMarkets.UsesHistoricalUnits(world);

    // Both production engines and the trade desk are done. The same row set
    // as production, including administered land, avoids a world scan per country.
    internal static void RuralPurchasesAfterTrade(Campaign world, IReadOnlyList<Nation> active,
        IReadOnlyDictionary<int, List<ScenarioState>> administrations)
    {
        var share = PurchaseShare(world);
        if (!(share > 0f)) return;
        var area = new List<ScenarioState>();
        foreach (var nation in active)
        {
            HeldRegions.FillEconomyOf(world, nation, area, refresh: false, administrations: administrations);
            BuyForHouseholds(world, nation, CollectionsMarshal.AsSpan(area), share);
        }
    }

    private static float PurchaseShare(Campaign world)
    {
        if (!RuralPurchasesEnabled(world)) return 0f;
        var era = world.HistoricalEra;
        if (!Open(era, Commodity.ConsumerGoods)) return 0f;
        return RuralHouseholds.EraShare(era.Id, era.Transition) *
            Math.Clamp(world.Defines.RuralHouseholdPurchaseShare, 0f, 1f);
    }

    internal static void ReallocateHouseholdPurchases(Campaign world, Nation nation, ReadOnlySpan<ScenarioState> states)
    {
        var share = PurchaseShare(world);
        if (share > 0f) BuyForHouseholds(world, nation, states, share);
    }

    private static void BuyForHouseholds(Campaign world, Nation nation, ReadOnlySpan<ScenarioState> states, float share)
    {
        if (states.IsEmpty) return;
        var era = world.HistoricalEra;
        if (!nation.Market.TryGetValue(Commodity.ConsumerGoods, out var goods) || goods.Demand <= 0f) return;
        double missing = (double)goods.Demand - goods.Production - goods.Imports;
        if (missing <= 0d) return;
        double budget = Math.Min(missing, RuralDemand(world, nation, states) * share);
        float cloth = Math.Clamp(world.Defines.RuralHouseholdTextileShare, 0f, 1f);
        Buy(Commodity.Timber, budget * (1d - cloth));
        Buy(Commodity.Textiles, budget * cloth);

        void Buy(Commodity item, double wanted)
        {
            if (nation.Market.TryGetValue(item, out var local) && Open(era, item))
                RuralHouseholds.Spend(goods, local, wanted);
        }
    }

    private static bool Open(LateModernEra era, Commodity good) =>
        HistoricalMarkets.LineMarket(era, good, out _) >= 1f;

    // Evaluate the actual terms supplied by this scenario or mod. A mixed,
    // discounted or unknown demand formula is left to its author.
    private static double RuralDemand(Campaign world, Nation nation, ReadOnlySpan<ScenarioState> states)
    {
        var slots = SlotsBuffer();
        slots[SlotIncome] = IncomeFactor(nation);
        double sum = 0;
        foreach (var row in Regions(Secondary(world)))
        {
            if (row.Good != Commodity.ConsumerGoods || !HouseholdTerms(row.Demand)) continue;
            foreach (var s in states)
            {
                slots[SlotPopulation] = s.Population / 1_000_000f;
                slots[SlotUrbanization] = s.Urbanization;
                slots[SlotStandardOfLiving] = s.StandardOfLiving;
                sum += row.Sum(row.Demand, slots) * (1d - Math.Clamp(s.Urbanization, 0f, 1f));
            }
        }
        return sum;
    }

    private static bool HouseholdTerms(Term[] terms)
    {
        if (terms.Length == 0) return false;
        foreach (var term in terms)
            if (term.Weight < 0f || !HouseholdFactors(term.Factors)) return false;
        return true;
    }

    private static bool HouseholdFactors(ReadOnlySpan<int> factors)
    {
        if (!factors.Contains(SlotPopulation) || !factors.Contains(SlotIncome)) return false;
        foreach (int factor in factors)
            if (factor is not (SlotPopulation or SlotUrbanization or SlotStandardOfLiving or SlotIncome)) return false;
        return true;
    }
}
