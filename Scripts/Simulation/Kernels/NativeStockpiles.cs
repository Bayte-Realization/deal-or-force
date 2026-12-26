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

        private bool IndependentStores(IReadOnlyList<Nation> nations, int start, int length)
        {
            // A script may reuse one dictionary or merge keys with its own
            // comparer. In those cases every earlier write must remain visible.
            try
            {
                for (int i = start; i < start + length; i++)
                {
                    var n = nations[i];
                    if (n.Population <= 0 || n.Movement is not null) continue;
                    var stores = n.Stockpiles;
                    if (!_stores.Add(stores)) return false;
                    var comparer = stores.Comparer;
                    if (!ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase) &&
                        !ReferenceEquals(comparer, StringComparer.Ordinal) &&
                        !ReferenceEquals(comparer, EqualityComparer<string>.Default)) return false;
                }
                return true;
            }
            finally { _stores.Clear(); }
        }

        [LibraryImport(NativeKernelsLoader.LibraryName)]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe partial int dof_stockpiles_v1(Rules* rules, Row* rows, Supply* output, int count);

        internal unsafe bool Prepare(Campaign c, SupplyScratch scratch, IReadOnlyList<Nation> nations,
            int start, int length, int denseLen, float baseMil, float industry)
        {
            const KernelId kernel = KernelId.Stockpiles;
            var timer = KernelTelemetry.Begin();
            if (!IndependentStores(nations, start, length))
            {
                KernelTelemetry.EndPack(kernel, timer);
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, elements: length);
                return false;
            }
            var d = c.Defines;
            var rules = new Rules
            {
                Minimum = d.StockpileMinimumTrickle, Capture = d.StockpileSurplusCaptureShare,
                DailyArms = d.StockpileDivisionDailyArms, CombatArms = d.StockpileDivisionCombatDailyArms,
                CombatAmmo = d.StockpileDivisionCombatDailyAmmunition, ShipAmmo = d.StockpileHullActionDailyAmmunition,
                MarchFuel = d.StockpileDivisionMarchDailyFuel, ShipFuel = d.StockpileHullAtSeaDailyFuel,
                ShipSteel = d.StockpileHullDailySteel, Rations = d.StockpileDivisionDailyRations,
                MarketFuel = d.StockpileFuelFromMarket ? 1u : 0u
            };
            int used = 0;
            for (int i = 0; i < length; i++)
            {
                var nation = nations[start + i];
                if (nation.Population <= 0 || nation.Movement is not null) continue;
                _indices[i] = used;
                ref var row = ref _rows[used++];
                var id = nation.Id;
                if ((uint)id >= (uint)denseLen)
                {
                    KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, timer, length);
                    return false;
                }
                if (!nation.StockpilesSeeded) EnsureSeeded(c, nation);
                else EnsureArsenal(c, nation);
                ReadInfrastructure(c, nation, out var plants, out row.Capacity);
                row.Spending = M.Clamp(nation.MilitarySpending / baseMil, 0.35f, 2.5f);
                row.Arms = plants.Arms + MathF.Sqrt(MathF.Max(0f, nation.Gdp)) * industry;
                row.Refineries = plants.Refineries;
                row.Smelters = plants.Smelters;
                row.Electronics = plants.Electronics;
                row.Farms = plants.Farms;
                row.Divisions = scratch.TotalDivsDense[id];
                row.Fighting = scratch.FightingDivsDense[id];
                row.Marching = scratch.MarchingMobileDense[id];
                row.Afloat = scratch.SeaHullsDense[id];
                row.NavalCombat = scratch.ActionHullsDense[id];
                for (int j = 0; j < Count; j++)
                {
                    var tc = scratch.Goods[j];
                    ref var market = ref row.Markets[j];
                    if (tc.HasComm && nation.Market.TryGetValue(tc.Comm, out var q))
                    {
                        market.Production = q.Production;
                        market.Imports = q.Imports;
                        market.Demand = q.Demand;
                        market.Satisfaction = q.Satisfaction;
                    }
                    else market = default;
                    nation.Stockpiles.TryGetValue(TrackedGoods[j], out var current);
                    market.Current = MathF.Max(0f, current);
                }
            }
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

        internal void Apply(Nation n, int index)
        {
            var timer = KernelTelemetry.Begin();
            int offset = _indices[index] * Count;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var r = ref _result[offset + i];
                string key = TrackedGoods[i];
                if (CheckNativeStockpiles)
                {
                    static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
                    if (!Same(r.Gain, n.DailyStockpileGain[key]) || !Same(r.Burn, n.DailyStockpileBurn[key]) ||
                        !Same(r.Remaining, n.Stockpiles[key]) || !Same(r.Coverage, n.StockpileCoverage.GetValueOrDefault(key, float.PositiveInfinity)))
                        throw new InvalidOperationException($"Depot differs: {n.Tag} {key} gain={r.Gain:R}/{n.DailyStockpileGain[key]:R} burn={r.Burn:R}/{n.DailyStockpileBurn[key]:R} next={r.Remaining:R}/{n.Stockpiles[key]:R} coverage={r.Coverage:R}/{n.StockpileCoverage.GetValueOrDefault(key,float.PositiveInfinity):R}");
                    CheckedStockpileRows++;
                }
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
