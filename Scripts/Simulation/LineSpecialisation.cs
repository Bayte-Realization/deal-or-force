// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class ProductionChains
{
    internal readonly record struct LineRules(Defines Defines, LateModernEra Era, bool Secondary)
    {
        internal LineRules(Campaign c) : this(c.Defines, c.HistoricalEra, ProductionChains.Secondary(c)) { }
    }

    // One priority per pool can finish a different product on a paid shift.
    // The prices, household orders, exports and stock releases are settled first.
    // Physical output is exchanged at base value before either GDP evaluator runs.
    internal readonly struct LinePlan
    {
        private readonly Shift _civilian, _military;
        private LinePlan(Shift civilian, Shift military) => (_civilian, _military) = (civilian, military);

        internal static LinePlan[] Storage(IReadOnlyList<Nation> nations, bool weekly)
        {
            if (!weekly) return null;
            foreach (var n in nations)
                if (n.ProductionLines.Exists(HasRequest)) return new LinePlan[nations.Count];
            return null;
        }

        private static bool HasRequest(ProductionLine line) =>
            line is { Units: > 0 } or { Units: -1, Share: > 0f };

        internal static LinePlan Prepare(Campaign world, List<ScenarioState> states,
            in Kernels.NativeProductionStage.NationChunkInput input)
        {
            var n = input.Nation;
            var allocation = input.Allocation;
            var civilian = allocation.DeferSingle(ProductionPool.Civilian);
            var military = allocation.DeferSingle(ProductionPool.Military);
            if (civilian is null && military is null) return default;
            if (!Staffed(n)) return default;
            var slots = SlotsBuffer();
            float civil = 0, arms = 0;
            foreach (var state in states)
            {
                var value = input.OutputFactor * WarDamage.OutputFactor(world, n, state) * HeldRegions.WorkedAt(world, n, state);
                FillRegion(slots, new ProductionSite(n, state, value), null);
                ApplyConversion(slots, allocation);
                civil += slots[StaffedSlot(BuildingKind.CivilianIndustry)];
                arms += slots[StaffedSlot(BuildingKind.ArmsIndustry)];
            }
            return new(Shift.Of(civilian, allocation, civil), Shift.Of(military, allocation, arms));
        }

        // Legacy staffing has a 25% floor even in a region with no available workers.
        private static bool Staffed(Nation n) => n.Population > 0 && n.EmployedShare > .25f;

        internal static bool Worthwhile(LineRules rules, Nation n, Commodity good, int units)
        {
            if (rules.Defines is null || !Staffed(n)) return false;
            float rated = units * n.EmployedShare / ProductionProgramme.UnitsPerFactory;
            return new Shift(good, rated).Quote(rules, n).Valid;
        }

        internal void Finish(Campaign c, Nation n)
        {
            if (_civilian.Rated > 0) _civilian.Quote(new(c), n).Apply();
            if (_military.Rated > 0) _military.Quote(new(c), n).Apply();
        }
    }

    private readonly record struct Shift(Commodity Good, float Rated)
    {
        internal static Shift Of(Commodity? good, ProductionAllocation plan, float staffed)
        {
            if (good is not { } target) return default;
            var capacity = plan.Capacity(ProductionProgramme.PoolOf(target));
            return new(target, staffed * (plan.Assigned(target) / (float)capacity));
        }

        internal Exchange Quote(LineRules rules, Nation n)
        {
            var buyer = n.Market.GetValueOrDefault(Good);
            if (buyer is null || buyer.Made <= .0001f) return default;
            var gap = buyer.Demand - buyer.Production - buyer.Imports;
            if (gap <= .001f || 1f - buyer.Satisfaction <= AiStatecraft.IndustryLineThreshold) return default;
            var pool = ProductionProgramme.PoolOf(Good);
            var plant = pool == ProductionPool.Civilian ? BuildingKind.CivilianIndustry : BuildingKind.ArmsIndustry;
            var work = new Workshop(rules, n, plant);
            if (!work.Ready(Good)) return default;
            float cap = .15f * Rated * work.Rate(Good);
            if (!(cap > .0001f)) return default;
            return work.ExchangeFor(buyer, MathF.Min(gap, cap), Rated);
        }
    }

    private readonly record struct Exchange(MarketQuote Buyer, MarketQuote Source, float Output, float Remainder)
    {
        internal bool Valid => Buyer is not null;
        internal void Apply()
        {
            if (!Valid) return;
            Source.Production = Remainder;
            Buyer.Production = Output;
            Buyer.Satisfaction = M.Clamp01((Output + Buyer.Imports) / Buyer.Demand);
        }
    }

    private readonly struct Workshop
    {
        private readonly LineRules rules;
        private readonly Nation owner;
        private readonly BuildingKind plant;
        private readonly int _slot;

        internal Workshop(LineRules settings, Nation producer, BuildingKind factory)
        {
            rules = settings;
            owner = producer;
            plant = factory;
            _slot = StaffedSlot(plant);
        }
        private const float Minimum = .00001f;

        internal bool Ready(Commodity target)
        {
            var method = ProductionMethods.ActiveFor(owner, plant);
            if (method is { IsDefault: false } && !MethodSupplied(method, target)) return false;
            foreach (var r in Regions(rules.Secondary))
                if (Mentions(r.Demand, _slot, -1, -1) && !Available(r.Good, target)) return false;
            return true;
        }

        private bool MethodSupplied(ProductionMethodDefinition method, Commodity target) =>
            Available(method.Needs, target) && Available(method.ExtraInputs, target);

        private bool Available((Commodity Good, float Weight)[] required, Commodity target)
        {
            foreach (var item in required)
                if (!Available(item.Good, target)) return false;
            return true;
        }

        private bool Available(Commodity input, Commodity target)
        {
            var open = HistoricalMarkets.LineMarket(rules.Era, input, out var earlier);
            if (earlier is { } substitute && !Met(substitute, target)) return false;
            return open <= 0f || Met(input, target);
        }

        private bool Met(Commodity input, Commodity target)
        {
            if (input == target) return true;
            var q = owner.Market.GetValueOrDefault(input);
            if (q is null || q.Satisfaction < 1f - Minimum) return false;
            float supply = q.Production + q.Imports;
            return supply > 0 && supply + Minimum >= q.Demand;
        }

        // Only a linear, staffed factory term can be redirected. A closed or
        // partially opening market can never be a source of work or a target.
        internal float Rate(Commodity good)
        {
            if (HistoricalMarkets.LineMarket(rules.Era, good, out _) < 1f) return 0f;
            float rate = 0;
            foreach (var r in Regions(rules.Secondary))
            {
                if (!Uses(r, good)) continue;
                if (!Feeds(r)) return 0f;
                if (r.Shortfall.Length == 0) rate += Linear(r.Output);
            }
            return rate * OperatingRate(good);
        }

        private bool Uses(Recipe r, Commodity good) => r.Good == good && Mentions(r.Output, _slot, -1, -1);
        private bool Feeds(Recipe r) => Available(r.Needs, r.Good) && Available(r.Shortfall, r.Good);

        private float OperatingRate(Commodity good)
        {
            var q = owner.Market.GetValueOrDefault(good);
            var floor = rules.Defines.SupplyResponseElasticity > 0f ? M.Clamp01(rules.Defines.SupplyResponseMinimum) : 1f;
            var factor = q is { Outlet: > 0f } ? q.Outlet : floor;
            return MathF.Min(1f, factor);
        }

        private float Linear(Term[] terms)
        {
            float rate = 0;
            foreach (var term in terms)
                if (term.Factors.Length == 1 && term.Factors[0] == _slot) rate += term.Weight;
            return MathF.Max(0, rate);
        }

        internal Exchange ExchangeFor(MarketQuote buyer, float limit, float rated)
        {
            var pool = ProductionProgramme.PoolOf(buyer.Commodity);
            var best = default(Exchange);
            foreach (var other in ProductionProgramme.Lineable)
            {
                if (other == buyer.Commodity || ProductionProgramme.PoolOf(other) != pool) continue;
                var source = owner.Market.GetValueOrDefault(other);
                var spare = Spare(source);
                if (!(spare > Minimum)) continue;
                var offer = MathF.Min(spare, rated * Rate(other));
                var proposal = QuoteExchange(buyer, source, limit, offer);
                if (proposal.Output > best.Output) best = proposal;
            }
            return best;
        }

        private float Spare(MarketQuote q)
        {
            if (q is null || q.Drawn > 0f) return 0f;
            var d = rules.Defines;
            var protectedStock = d.OutletEnabled
                ? MathF.Max(0f, d.OutletStockWeeks * q.Demand - q.Stock * (1f - M.Clamp01(d.OutletStockSpoilage))) : 0f;
            return q.Made - MathF.Max(0f, q.Demand) - MathF.Max(0f, q.Exports) - protectedStock;
        }

        private static Exchange QuoteExchange(MarketQuote buyer, MarketQuote source, float limit, float available)
        {
            var cost = CommodityCatalog.Get(buyer.Commodity).BasePrice;
            var price = CommodityCatalog.Get(source.Commodity).BasePrice;
            if (!(cost > 0f) || !(price > 0f)) return default;
            double ratio = price / (double)cost;
            float output = buyer.Production + (float)Math.Min(limit, available * ratio);
            var added = output - buyer.Production;
            if (!(added > Minimum)) return default;
            var remainder = source.Production - (float)(added / ratio);
            // Round against the exchange. A sub-ulp debit must not mint output.
            if (((double)source.Production - remainder) * price < (double)added * cost)
                remainder = MathF.BitDecrement(remainder);
            if (remainder < 0f || source.Production - remainder > available) return default;
            return new(buyer, source, output, remainder);
        }
    }
}
