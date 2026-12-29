// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// SimBench-only observer. Each production worker owns one nation's scratch
// row at a time. The report reads the rows only after the workers have joined.
public sealed partial class Campaign
{
    internal ProductionChains.FuelInspection FuelInspection;
}

public static partial class ProductionChains
{
    static partial void TraceProduction(Campaign campaign, Nation nation,
        ReadOnlySpan<ScenarioState> states, float outputFactor)
    {
        if (campaign.FuelInspection is { } inspection && campaign.ElapsedDays > 0)
            inspection.Observe(campaign, nation, states, outputFactor);
    }

    internal sealed class FuelInspection
    {
        private readonly Commodity _fuel;
        private readonly Recipe _primary;
        private readonly Recipe _recovery;
        private readonly Recipe[] _bills;
        private readonly ConcurrentDictionary<int, Balance> _balances = new();

        internal FuelInspection(Campaign c, Commodity fuel)
        {
            _fuel = fuel;
            var rows = Regions(Secondary(c));
            _primary = rows.Single(x => x.Good == fuel && !x.SecondaryIndustry && x.Output.Length > 0);
            _recovery = rows.SingleOrDefault(x => x.Good == fuel && x.SecondaryIndustry && x.Output.Length > 0);
            _bills = rows.Where(x => x.SecondaryIndustry && x.Demand.Any(PowerBill)).ToArray();
        }

        internal sealed class Balance
        {
            internal int Day;
            internal readonly List<Area> Areas = new();
            internal double Plants, People, Methods, Made, Recovered, FullOre, FullPower;
            internal double OreBill, PowerBill, ChemicalBill;
            internal float Fuel, Energy, Chemicals, Uranium, PriceFactor, Order, Output;
            internal string Method = "";

            internal void Begin(int day, Nation nation, MarketQuote q, Defines rules)
            {
                Day = day;
                Areas.Clear();
                Plants = People = Methods = Made = Recovered = FullOre = FullPower = 0;
                OreBill = PowerBill = ChemicalBill = 0;
                Fuel = q.Satisfaction;
                Energy = Supplied(nation, Commodity.Energy, 0);
                Chemicals = Supplied(nation, Commodity.Chemicals, 0);
                Uranium = Supplied(nation, Commodity.Uranium, 0);
                PriceFactor = SupplyResponse(nation, q, rules);
                Order = q.Demand;
                Output = q.Production;
                Method = ProductionMethods.ActiveFor(nation, BuildingKind.PowerPlant)?.Id ?? "";
            }
        }

        internal readonly record struct Area(int Region, float Deposit, float Flow, float WithOre, float WithPower);

        internal Balance Read(Nation n, int day) =>
            _balances.TryGetValue(n.Id, out var item) && item.Day == day ? item : null;

        private static bool PowerBill(Term t) => DirectInput(t, out var kind) && kind == BuildingKind.PowerPlant;

        internal void Observe(Campaign c, Nation n, ReadOnlySpan<ScenarioState> states, float output)
        {
            if (!n.Market.TryGetValue(_fuel, out var quote)) return;
            var result = _balances.GetOrAdd(n.Id, static _ => new Balance());
            result.Begin(c.ElapsedDays, n, quote, c.Defines);
            var method = ProductionMethods.ActiveFor(n, BuildingKind.PowerPlant);
            float extra = 0f;
            if (method is { IsDefault: false })
                foreach (var (good, units) in method.ExtraInputs)
                    if (good == _fuel) extra += units;
            var slots = SlotsBuffer();
            foreach (var state in states)
            {
                float factor = output * WarDamage.OutputFactor(c, n, state) * HeldRegions.WorkedAt(c, n, state);
                FillRegion(slots, new ProductionSite(n, state, factor), null);
                AddOrders(n, result, slots, state.Buildings.GetValueOrDefault(BuildingKind.PowerPlant) * factor * extra);
                var deposit = state.ResourceDeposits.GetValueOrDefault(_fuel);
                if (deposit > 0f) AddOutput(n, quote, result, slots, state.MapIndex, deposit, c.Defines);
                if (_recovery != null && slots[StaffedSlot(BuildingKind.PowerPlant)] > 0f)
                    AddRecovery(n, quote, result, slots, c.Defines);
            }
        }

        private void AddOrders(Nation n, Balance result, float[] slots, float extra)
        {
            foreach (var term in _primary.Demand)
            {
                float amount = AdjustedInput(n, _fuel, term, term.Of(slots));
                if (PowerBill(term)) result.Plants += amount;
                else if (term.Factors.Contains(SlotPopulation)) result.People += amount;
                else throw new InvalidOperationException("The selected recipe has an unclassified demand term.");
            }
            result.Methods += extra;
        }

        // Evaluate copies of the input factors. Never change a market quote,
        // rerun trade, remove existing orders or credit the potential output.
        private float SuppliedOutput(Nation n, float[] slots, Commodity full, float priceFactor)
        {
            float units = _primary.Sum(_primary.Output, slots);
            foreach (var need in _primary.Needs)
                if (need.Good != full) units *= Supplied(n, need.Good, need.Floor);
            return MathF.Max(0f, units * priceFactor);
        }

        private void AddOutput(Nation n, MarketQuote quote, Balance result, float[] slots, int region,
            float deposit, Defines rules)
        {
            float actual = OutputOf(_primary, n, quote, slots, rules);
            float withOre = SuppliedOutput(n, slots, Commodity.Uranium, result.PriceFactor);
            float withPower = SuppliedOutput(n, slots, Commodity.Energy, result.PriceFactor);
            if (actual > withOre || actual > withPower ||
                (result.Uranium == 1f && withOre != actual) || (result.Energy == 1f && withPower != actual))
                throw new InvalidOperationException("A single-input replay changed the wrong production term.");
            result.Made += actual;
            result.FullOre += withOre;
            result.FullPower += withPower;
            result.Areas.Add(new Area(region, deposit, actual, withOre, withPower));
        }

        private void AddRecovery(Nation n, MarketQuote quote, Balance result, float[] slots, Defines rules)
        {
            result.Recovered += OutputOf(_recovery, n, quote, slots, rules);
            foreach (var bill in _bills)
            foreach (var term in bill.Demand)
            {
                if (!PowerBill(term)) continue;
                float due = AdjustedInput(n, bill.Good, term, term.Of(slots));
                switch (bill.Good)
                {
                    case Commodity.Uranium: result.OreBill += due; break;
                    case Commodity.Chemicals: result.ChemicalBill += due; break;
                    case Commodity.Energy: result.PowerBill += due; break;
                }
            }
        }
    }
}
