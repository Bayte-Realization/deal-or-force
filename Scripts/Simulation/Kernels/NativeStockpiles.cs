// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class StrategicStockpiles
{
    [field: ThreadStatic] internal static bool CheckNativeStockpiles { get; set; }
    [ThreadStatic] internal static long CheckedStockpileRows;

    private sealed partial class StockpilePlanner
    {
        private const int Count = 12;
        internal const int Batch = 64;
        // The transport has a fixed goods order. A modified roster uses the
        // managed calculation, while prices and scenario rates remain data.
        internal static bool Available => NativeKernelsLoader.EnableStockpiles &&
            NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapStockpiles) &&
            TrackedGoods is ["Arms", "Ammunition", "Oil", "Steel", "MotorVehicles",
                "Electronics", "Food", "Tanks", "Artillery", "Drones", "CombatAircraft", "Missiles"];

        [StructLayout(LayoutKind.Sequential)]
        private struct Rules
        {
            internal float Minimum, Capture, DailyArms, CombatArms, CombatAmmo, ShipAmmo;
            internal float MarchFuel, ShipFuel, ShipSteel, Rations;
            internal uint MarketFuel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Market
        {
            internal float Current, Production, Imports, Demand, Satisfaction;
        }

        [InlineArray(Count)]
        private struct Quotes { private Market _first; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Row
        {
            internal float Capacity, Spending, Arms, Refineries, Smelters, Electronics, Farms;
            internal float Divisions, Fighting, Marching, Afloat, NavalCombat;
            internal Quotes Markets;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Supply { internal float Gain, Burn, Remaining, Coverage; }

        private readonly Row[] _rows = new Row[Batch];
        private readonly Supply[] _result = new Supply[Count * Batch];
        private readonly int[] _indices = new int[Batch];
        private readonly HashSet<Dictionary<string, float>> _stores = new(ReferenceEqualityComparer.Instance);

        internal readonly struct Input
        {
            internal IReadOnlyList<Nation> Nations { get; init; }
            internal int Start { get; init; }
            internal int End { get; init; }
            internal int DenseLength { get; init; }
            internal float BaseMilitary { get; init; }
            internal float Industry { get; init; }
        }

        // Do not seed a single store until we know the stores can be read
        // independently. Scripts may share a ledger or merge keys.
        private bool IndependentStores(in Input batch)
        {
            try
            {
                for (int i = batch.Start; i < batch.End; i++)
                {
                    var n = batch.Nations[i];
                    if (n.Population <= 0 || n.Movement is not null) continue;
                    if ((uint)n.Id >= (uint)batch.DenseLength) return false;
                    if (!DirectKeys(n.Stockpiles.Comparer) || !_stores.Add(n.Stockpiles)) return false;
                }
                return true;
            }
            finally { _stores.Clear(); }
        }

        private static bool DirectKeys(IEqualityComparer<string> comparer) =>
            ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase) ||
            ReferenceEquals(comparer, StringComparer.Ordinal) ||
            ReferenceEquals(comparer, EqualityComparer<string>.Default);

        [LibraryImport(NativeKernelsLoader.LibraryName)]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe partial int dof_stockpiles_v1(Rules* rules, Row* rows, Supply* output, int count);

        private static Rules Rates(Defines d)
        {
            return new Rules
            {
                Minimum = d.StockpileMinimumTrickle, Capture = d.StockpileSurplusCaptureShare,
                DailyArms = d.StockpileDivisionDailyArms, CombatArms = d.StockpileDivisionCombatDailyArms,
                CombatAmmo = d.StockpileDivisionCombatDailyAmmunition, ShipAmmo = d.StockpileHullActionDailyAmmunition,
                MarchFuel = d.StockpileDivisionMarchDailyFuel, ShipFuel = d.StockpileHullAtSeaDailyFuel,
                ShipSteel = d.StockpileHullDailySteel, Rations = d.StockpileDivisionDailyRations,
                MarketFuel = d.StockpileFuelFromMarket ? 1u : 0u
            };
        }

        // Seeded depots commonly keep the twelve standard keys in their
        // original order. Check that order on each pass. A missing, extra or
        // rearranged key goes through the normal named lookups.
        private static bool TryOrderedStock(Dictionary<string, float> stores, ref Quotes markets)
        {
            if (stores.Count < Count) return false;
            int index = 0;
            foreach (var pair in stores)
            {
                if (pair.Key != TrackedGoods[index]) return false;
                markets[index++].Current = MathF.Max(0f, pair.Value);
                if (index == Count) return true;
            }
            return false;
        }

        private static void ReadStocks(Campaign c, Nation n, ref Quotes markets)
        {
            if (!n.StockpilesSeeded) EnsureSeeded(c, n);
            if (TryOrderedStock(n.Stockpiles, ref markets)) return;
            EnsureArsenal(c, n);
            for (int i = 0; i < Count; i++)
            {
                n.Stockpiles.TryGetValue(TrackedGoods[i], out float have);
                markets[i].Current = MathF.Max(0f, have);
            }
        }

        private static void ReadQuotes(SupplyScratch scratch, Nation n, ref Quotes markets)
        {
            for (int i = 0; i < Count; i++)
            {
                var item = scratch.Goods[i];
                ref var market = ref markets[i];
                if (!item.HasComm || !n.Market.TryGetValue(item.Comm, out var quote))
                {
                    market = default;
                    continue;
                }
                market.Production = quote.Production;
                market.Imports = quote.Imports;
                market.Demand = quote.Demand;
                market.Satisfaction = quote.Satisfaction;
            }
        }

        private int Pack(Campaign c, SupplyScratch scratch, in Input batch)
        {
            int used = 0;
            for (int i = batch.Start; i < batch.End; i++)
            {
                var nation = batch.Nations[i];
                if (nation.Population <= 0 || nation.Movement is not null) continue;
                _indices[i - batch.Start] = used;
                ref var row = ref _rows[used++];
                var id = nation.Id;
                ReadQuotes(scratch, nation, ref row.Markets);
                ReadStocks(c, nation, ref row.Markets);
                ReadInfrastructure(c, nation, out var plants, out row.Capacity);
                row.Spending = M.Clamp(nation.MilitarySpending / batch.BaseMilitary, 0.35f, 2.5f);
                row.Arms = plants.Arms + MathF.Sqrt(MathF.Max(0f, nation.Gdp)) * batch.Industry;
                row.Refineries = plants.Refineries;
                row.Smelters = plants.Smelters;
                row.Electronics = plants.Electronics;
                row.Farms = plants.Farms;
                row.Divisions = scratch.TotalDivsDense[id];
                row.Fighting = scratch.FightingDivsDense[id];
                row.Marching = scratch.MarchingMobileDense[id];
                row.Afloat = scratch.SeaHullsDense[id];
                row.NavalCombat = scratch.ActionHullsDense[id];
            }
            return used;
        }

        internal unsafe bool Prepare(Campaign c, SupplyScratch scratch, in Input batch)
        {
            const KernelId kernel = KernelId.Stockpiles;
            var timer = KernelTelemetry.Begin();
            if (!IndependentStores(batch))
            {
                KernelTelemetry.EndPack(kernel, timer);
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, elements: batch.End - batch.Start);
                return false;
            }
            var rules = Rates(c.Defines);
            var used = Pack(c, scratch, batch);
            KernelTelemetry.EndPack(kernel, timer);
            if (used == 0) return true;
            timer = KernelTelemetry.Begin();
            int done;
            fixed (Row* input = _rows)
            fixed (Supply* output = _result)
                done = dof_stockpiles_v1(&rules, input, output, used);
            if (done != used)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, timer, used);
                return false;
            }
            KernelTelemetry.RecordSuccess(kernel, timer, used);
            return true;
        }

        internal float Shortage(int index, int item) =>
            1f - M.Clamp01(_result[_indices[index] * Count + item].Coverage);

        private static bool Same(float a, float b) =>
            BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

        private static void CheckRow(Nation n, string key, in Supply r)
        {
            bool rates = Same(r.Gain, n.DailyStockpileGain[key]) && Same(r.Burn, n.DailyStockpileBurn[key]);
            bool stock = Same(r.Remaining, n.Stockpiles[key]) &&
                Same(r.Coverage, n.StockpileCoverage.GetValueOrDefault(key, float.PositiveInfinity));
            if (!rates || !stock)
                throw new InvalidOperationException($"Depot differs: {n.Tag} {key} gain={r.Gain:R}/{n.DailyStockpileGain[key]:R} burn={r.Burn:R}/{n.DailyStockpileBurn[key]:R} next={r.Remaining:R}/{n.Stockpiles[key]:R} coverage={r.Coverage:R}/{n.StockpileCoverage.GetValueOrDefault(key,float.PositiveInfinity):R}");
            CheckedStockpileRows++;
        }

        internal void Apply(Nation n, int index, SupplyScratch scratch)
        {
            var timer = KernelTelemetry.Begin();
            int offset = _indices[index] * Count;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var r = ref _result[offset + i];
                string key = TrackedGoods[i];
                if (Frozen(n, key, scratch.Goods[i].Closed)) continue;
                if (CheckNativeStockpiles) CheckRow(n, key, in r);
                n.DailyStockpileGain[key] = r.Gain;
                n.DailyStockpileBurn[key] = r.Burn;
                if (float.IsPositiveInfinity(r.Coverage))
                {
                    if (n.StockpileCoverage.Count != 0) n.StockpileCoverage.Remove(key);
                }
                else n.StockpileCoverage[key] = r.Coverage;
                n.Stockpiles[key] = r.Remaining;
            }
            KernelTelemetry.EndApply(KernelId.Stockpiles, timer);
        }
    }
}
