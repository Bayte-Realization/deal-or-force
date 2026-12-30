using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;
using Bill = DealOrForce.Simulation.Kernels.NativeEquipment.Bill;
using Request = DealOrForce.Simulation.Kernels.NativeEquipment.Request;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool EquipmentReplenishmentEnabled { get; set; } = true;
    public float EquipmentReplenishmentPerDay { get; set; } = .02f;
    public float EquipmentCombatDeliveryShare { get; set; } = .4f;
    public float EquipmentMinimumSupply { get; set; } = .22f;
}

public sealed partial class Nation
{
    // Presentation of the last depot pass, like DailyStockpileBurn. Not replay state:
    // only Equipment and the physically debited Stockpiles affect future simulation.
    [JsonIgnore] public readonly Dictionary<string, float> DailyEquipmentReplacement = new(StringComparer.OrdinalIgnoreCase);
}

public sealed partial class Campaign
{
    [JsonIgnore] internal EquipmentLogistics.Workspace EquipmentScratch;
}

/// <summary>Durable kit from existing strategic depots, independently of personnel replacements.</summary>
public static class EquipmentLogistics
{
    public static readonly string[] Goods = { "Arms", "MotorVehicles", "Steel", "Electronics" };

    internal sealed class Workspace
    {
        internal readonly Dictionary<string, Bill> Kits = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<int, List<Request>> ByNation = new();
        internal DailyBatch Queues;
    }

    /// <summary>Read-only daily ceiling. No seeding, random draw, spending or personnel change.</summary>
    public static float DailyLimit(Campaign c, Army army)
    {
        if (Blocker(c, army, out var n).Length > 0) return 0f;
        var funding = Math.Clamp(n.MilitarySpending / MathF.Max(.01f, c.Defines.BaselineMilitarySpending), 0f, 2.5f);
        var electronicsFactor = 1f;
        if (c.Defines.StrategicStockpilesEnabled && n.Market.TryGetValue(Commodity.Electronics, out var eq))
            electronicsFactor = Math.Clamp(0.35f + 0.65f * eq.Satisfaction, 0.35f, 1f);
        var limit = Math.Max(0, c.Defines.EquipmentReplenishmentPerDay) * funding * electronicsFactor *
            Math.Clamp(army.SupplyLevel, 0f, 1f) * ReinforcementDoctrine.Weight(army.ReinforcementPriority) *
            (army.InBattle ? Math.Clamp(c.Defines.EquipmentCombatDeliveryShare, 0f, 1f) : 1f);
        return float.IsFinite(limit) ? Math.Min(1f - army.Equipment, limit) : 0f;
    }

    private static string Blocker(Campaign c, Army army, out Nation n)
    {
        n = null;
        if (c is null || !c.Defines.StrategicStockpilesEnabled || !c.Defines.EquipmentReplenishmentEnabled)
            return "Equipment replacements are disabled.";
        if (army is null || !float.IsFinite(army.Equipment) || !float.IsFinite(army.Divisions) ||
            army.Divisions <= 0 || army.Equipment >= 1f) return "Equipment establishment is complete.";
        n = c.NationById(army.NationId);
        if (n is null || n.Population <= 0 || n.Movement is not null || n.MilitarySpending <= 0)
            return "No funded national equipment delivery.";
        if (army.EmbarkedFleetId >= 0) return "Equipment deliveries resume after landing.";
        // The villages feed a formation the road does not reach; they do not make guns for it.
        if (army.LivingOffLand) return "Living off the land: food and cartridges reach it, replacement equipment does not.";
        if (army.CutOff || !float.IsFinite(army.SupplyLevel) || army.SupplyLevel < c.Defines.EquipmentMinimumSupply ||
            c.ProvinceMap is null || army.ProvinceId <= 0 || army.ProvinceId > c.ProvinceMap.ProvinceCount ||
            c.ProvinceMap.IsWater(army.ProvinceId) || MilitaryAccess.MustReturn(c, army))
            return "No supply route for equipment replacements.";
        return "";
    }

    private static Bill KitOf(Campaign c, Army army)
    {
        var type = UnitTypeCatalog.Get(army.TemplateId);
        if (type is null) return default;
        if (RecruitmentSystem.UsesHistoricalPrices(c))
        {
            // The allocator already multiplies by the formation's saved Divisions.
            // Apply the current opening to one full kit, without a second headcount adjustment.
            var bill = StrategicStockpiles.DivisionMaterialBill(type, 1, MobilisationMode.Standard);
            HistoricalMarkets.AdjustRecruitmentBill(c.HistoricalEra, bill);
            HistoricalInfantry.SubstituteEarlySteel(c, bill);
            return DurableGoods(bill);
        }
        if (!StandardGoods)
            return DurableGoods(StrategicStockpiles.DivisionMaterialBill(type, 1, MobilisationMode.Standard));
        var rates = StrategicStockpiles.DivisionRates(type);
        Bill result = default;
        result[0] = StableMath.Round(rates.Arms, 2);
        result[1] = StableMath.Round(rates.Vehicles, 2);
        result[2] = StableMath.Round(rates.Steel, 2);
        result[3] = StableMath.Round(rates.Electronics, 2);
        return result;
    }

    private static Bill DurableGoods(Dictionary<string, float> bill)
    {
        Bill result = default;
        for (var g = 0; g < Goods.Length; g++)
            result[g] = Math.Max(0f, bill.GetValueOrDefault(Goods[g]));
        return result;
    }

    private static bool AnyPositive(Bill values)
    {
        for (var i = 0; i < Goods.Length; i++)
            if (values[i] > 0f) return true;
        return false;
    }

    private static bool StandardGoods => Goods is ["Arms", "MotorVehicles", "Steel", "Electronics"];

    private static bool TryKit(Campaign c, Army army, Dictionary<string, Bill> kits, out Bill kit)
    {
        var key = army.TemplateId ?? "";
        if (!kits.TryGetValue(key, out kit)) kits[key] = kit = KitOf(c, army);
        return AnyPositive(kit);
    }

    private static void ReadStock(Nation nation, Span<double> stock)
    {
        for (int i = 0; i < Goods.Length; i++)
        {
            nation.Stockpiles.TryGetValue(Goods[i], out float have);
            stock[i] = Math.Max(0f, have);
        }
    }

    private static void Deliver(Campaign c, ReadOnlySpan<Request> requests)
    {
        var armies = c.Armies;
        foreach (ref readonly var row in requests)
        {
            var army = armies[row.Index];
            if (row.Equipment > army.Equipment) army.Equipment = row.Equipment;
        }
    }

    /// <summary>One campaign's numeric claims, without any references into
    /// the world after the pass. Zero-cost and empty queues are valid.</summary>
    internal sealed class DailyBatch
    {
        private readonly Dictionary<int, int> _owners = new();
        private readonly HashSet<Dictionary<string, float>> _stores = new(ReferenceEqualityComparer.Instance);
        private NativeEquipment.DailyClaim[] _claims = Array.Empty<NativeEquipment.DailyClaim>();
        private NativeEquipment.Depot[] _depots = Array.Empty<NativeEquipment.Depot>();
        private Request[] _output = Array.Empty<Request>();

        private static void Grow<T>(ref T[] buffer, int used)
        {
            if (buffer.Length <= used) Array.Resize(ref buffer, Math.Max(32, used * 2));
        }

        private int OwnerIndex(Nation n)
        {
            ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(_owners, n.Id, out bool present);
            if (present) return index;
            // A script can share a physical store between owners. That needs
            // the prior owner's actual withdrawal before the next offer.
            if (!_stores.Add(n.Stockpiles)) return -1;
            index = _owners.Count - 1;
            Grow(ref _depots, index);
            ref var depot = ref _depots[index];
            depot.NationId = n.Id;
            depot.Spending = n.MilitarySpending;
            depot.Electronics = n.Market.TryGetValue(Commodity.Electronics, out var q) ? q.Satisfaction : 1f;
            ReadStock(n, depot.Available);
            return index;
        }

        // This loop visits every formation but runs once a day. Waiting for
        // hot-call promotion made the first weeks much costlier than the allocator.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private bool Pack(Campaign c, Dictionary<string, Bill> kits, out int count)
        {
            var armies = c.Armies;
            _owners.Clear();
            count = 0;
            for (int i = 0; i < armies.Count; i++)
            {
                var army = armies[i];
                if (army.Equipment >= 1f || army.Divisions <= 0f) continue;
                if (Blocker(c, army, out var n).Length != 0 || !TryKit(c, army, kits, out var kit)) continue;
                int owner = OwnerIndex(n);
                if (owner < 0) return false;
                Grow(ref _claims, count);
                _claims[count++] = new NativeEquipment.DailyClaim
                {
                    Owner = owner, ArmyId = army.Id, Index = i, Divisions = army.Divisions,
                    Combat = army.InBattle ? 1 : 0, Equipment = army.Equipment, Kit = kit,
                    Supply = army.SupplyLevel, Priority = ReinforcementDoctrine.Weight(army.ReinforcementPriority)
                };
            }
            if (_output.Length < count) _output = new Request[_claims.Length];
            return true;
        }

        internal bool Run(Campaign c, Dictionary<string, Bill> kits, nint run)
        {
            const KernelId kernel = KernelId.EquipmentAllocate;
            var timer = KernelTelemetry.Begin();
            bool ready;
            int count;
            try { ready = Pack(c, kits, out count); }
            finally { _stores.Clear(); }
            KernelTelemetry.EndPack(kernel, timer);
            if (!ready)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, elements: count);
                return false;
            }
            if (count == 0) return true;
            var rates = new NativeEquipment.DeliveryRates
            {
                Daily = c.Defines.EquipmentReplenishmentPerDay, Baseline = c.Defines.BaselineMilitarySpending,
                Combat = c.Defines.EquipmentCombatDeliveryShare
            };
            if (!rates.TryIssue(run, _claims.AsSpan(0, count), _depots.AsSpan(0, _owners.Count), _output)) return false;
            timer = KernelTelemetry.Begin();
            Deliver(c, _output.AsSpan(0, count));
            for (int i = 0; i < _owners.Count; i++)
            {
                ref readonly var depot = ref _depots[i];
                Debit(c.NationById(depot.NationId), depot.Available);
            }
            KernelTelemetry.EndApply(kernel, timer);
            return true;
        }
    }

    private static void Debit(Nation n, ReadOnlySpan<double> ledger)
    {
        for (var g = 0; g < Goods.Length; g++)
        {
            if (ledger[g] <= 0) continue;
            var good = Goods[g];
            n.Stockpiles[good] = (float)Math.Max(0d, n.Stockpiles.GetValueOrDefault(good) - ledger[g]);
            n.DailyEquipmentReplacement[good] = (float)ledger[g];
            n.DailyStockpileBurn[good] = n.DailyStockpileBurn.GetValueOrDefault(good) + (float)ledger[g];
        }
    }

    /// <summary>Called once by the daily depot pass, after ordinary military/naval upkeep.</summary>
    internal static void ReplenishDay(Campaign c)
    {
        if (!c.Defines.EquipmentReplenishmentEnabled) return;
        var work = c.EquipmentScratch ??= new Workspace();
        work.Kits.Clear();
        var trace = Environment.GetEnvironmentVariable("DOF_TRACE_EQUIP") == "1";
        if (!trace && StandardGoods && NativeEquipment.TryQueueExport(out var run))
        {
            if ((work.Queues ??= new DailyBatch()).Run(c, work.Kits, run)) return;
            work.Kits.Clear();
        }

        // Old libraries still handle individual large national queues.
        var native = NativeEquipment.Available;
        var timer = native ? KernelTelemetry.Begin() : 0;
        CollectRequests(c, work, trace);
        if (native) KernelTelemetry.EndPack(KernelId.EquipmentAllocate, timer);
        foreach (var queue in work.ByNation)
            if (queue.Value.Count != 0) IssueToOwner(c, queue, native, trace);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void CollectRequests(Campaign c, Workspace work, bool trace)
    {
        foreach (var bucket in work.ByNation.Values) bucket.Clear();
        var armies = c.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            if (army.Equipment >= 1f || army.Divisions <= 0f) continue;
            var limit = DailyLimit(c, army);
            if (limit <= 0f)
            {
                if (trace && army.Equipment < .95f)
                {
                    TraceBlock(c, army, limit);
                    trace = false;
                }
                continue;
            }
            if (!TryKit(c, army, work.Kits, out var kit)) continue;
            if (!work.ByNation.TryGetValue(army.NationId, out var rows))
                work.ByNation[army.NationId] = rows = new();
            rows.Add(new Request
            {
                ArmyId = army.Id, Index = i, Divisions = army.Divisions, Equipment = army.Equipment,
                Kit = kit, Left = limit
            });
        }
    }

    private static Span<Request> Ordered(List<Request> bucket)
    {
        var requests = CollectionsMarshal.AsSpan(bucket);
        for (var i = 1; i < requests.Length; i++)
        {
            if (requests[i - 1].ArmyId < requests[i].ArmyId) continue;
            bucket.Sort(static (a, b) => a.ArmyId.CompareTo(b.ArmyId));
            break;
        }
        return requests;
    }

    private static void IssueToOwner(Campaign c, KeyValuePair<int, List<Request>> queue, bool native, bool trace)
    {
        const KernelId kernel = KernelId.EquipmentAllocate;
        var timer = native ? KernelTelemetry.Begin() : 0;
        var n = c.NationById(queue.Key);
        var requests = Ordered(queue.Value);
        Span<double> ledger = stackalloc double[4];
        ReadStock(n, ledger);
        if (native) KernelTelemetry.EndPack(kernel, timer);
        var allocated = native && NativeEquipment.TryDispatch(requests, ledger);
        if (allocated) timer = KernelTelemetry.Begin();
        else Allocate(requests, ledger);
        if (trace) TraceIssue(c, n, requests);
        if (allocated) Deliver(c, requests);
        else ApplyManaged(c, requests, ledger);
        Debit(n, ledger);
        if (allocated) KernelTelemetry.EndApply(kernel, timer);
    }

    private static void TraceBlock(Campaign c, Army army, float limit)
    {
        var reason = Blocker(c, army, out _);
        if (reason.Length == 0) reason = $"limit={limit:0.000}";
        Console.WriteLine($"EQUIPMENT_REFILL_BLOCKED nation={c.NationById(army.NationId)?.Tag} army={army.Id} tpl={army.TemplateId} eq={army.Equipment:0.00} why={reason}");
    }

    private static void TraceIssue(Campaign c, Nation n, ReadOnlySpan<Request> requests)
    {
        var delivered = 0d;
        foreach (ref readonly var row in requests) delivered += row.Given;
        var first = c.Armies[requests[0].Index];
        Console.WriteLine($"EQUIPMENT_REFILL_RESULT nation={n.Tag} requests={requests.Length} delivered={delivered:0.0000} firstArmy={first.Id} firstEq={first.Equipment:0.00}");
    }

    // Proportional allocation, not list order. Each round exhausts a limiting
    // material or completes demand. A missing truck never blocks a rifle-only unit.
    internal static void Allocate(Span<Request> requests, Span<double> stock)
    {
        Span<double> demand = stackalloc double[4], spent = stackalloc double[4];
        for (var round = 0; round < Goods.Length; round++)
        {
            demand.Clear(); spent.Clear();
            foreach (ref var r in requests)
            {
                for (var g = 0; g < Goods.Length; g++)
                    if (r.Kit[g] > 0f && stock[g] <= 1e-8) { r.Left = 0; break; }
                for (var g = 0; g < Goods.Length; g++) demand[g] += r.Left * r.Divisions * r.Kit[g];
            }
            // One ratio per good, shared by all formations. A fully funded round
            // leaves zero demand for the next pass, so finish without charging scratch stock.
            var enough = true;
            for (var g = 0; g < Goods.Length; g++)
            {
                if (!(demand[g] <= stock[g]) || !double.IsFinite(demand[g])) enough = false;
                demand[g] = demand[g] > 0 ? stock[g] / demand[g] : 1d;
            }
            if (enough)
            {
                foreach (ref var r in requests) { r.Given += r.Left; r.Left = 0; }
                break;
            }
            var progress = 0d;
            foreach (ref var r in requests)
            {
                var share = 1d;
                for (var g = 0; g < Goods.Length; g++)
                    if (r.Kit[g] > 0f) share = Math.Min(share, demand[g]);
                var given = r.Left * Math.Clamp(share, 0d, 1d);
                r.Given += given; r.Left -= given; progress += given;
                for (var g = 0; g < Goods.Length; g++) spent[g] += given * r.Divisions * r.Kit[g];
            }
            for (var g = 0; g < Goods.Length; g++) stock[g] = Math.Max(0, stock[g] - spent[g]);
            if (progress <= 1e-10) break;
        }
    }

    internal static void ApplyManaged(Campaign c, Span<Request> requests, Span<double> spent)
    {
        spent.Clear();
        foreach (ref var r in requests)
        {
            var army = c.Armies[r.Index];
            var before = army.Equipment;
            var after = Math.Min(1f, before + (float)r.Given);
            // Round delivered kit down, never above the allocated material bill.
            if ((double)after - before > r.Given) after = MathF.BitDecrement(after);
            var delta = Math.Max(0f, after - before);
            if (delta <= 0f) continue;
            army.Equipment = after;
            for (var g = 0; g < Goods.Length; g++) spent[g] += delta * (double)r.Divisions * r.Kit[g];
        }
    }

    public static string Description(Campaign c, Army army)
    {
        var blocker = Blocker(c, army, out var n);
        if (blocker.Length > 0) return Loc.Get(blocker);
        var limit = DailyLimit(c, army);
        var kit = KitOf(c, army);
        var missing = new List<string>();
        var cost = new List<string>();
        for (var g = 0; g < Goods.Length; g++)
        {
            if (kit[g] <= 0) continue;
            var good = Goods[g];
            if (n.Stockpiles.GetValueOrDefault(good) <= 0f) missing.Add(Loc.Get(good));
            cost.Add(Loc.Format("{0}: {1:0.###}", Loc.Get(good), kit[g] * army.Divisions * limit));
        }
        return Loc.Get("Equipment and personnel are replaced separately. Ammunition is a consumable, not equipment completeness.") + "\n" +
            (missing.Count > 0 ? Loc.Format("Equipment deliveries await depot materials: {0}.", string.Join(", ", missing)) :
                Loc.Format("Equipment delivery ceiling: +{0:0.0} percentage points/day; actual deliveries share depot stocks by reinforcement priority.", limit * 100f)) + "\n" +
            Loc.Format("Durable materials at that ceiling: {0}.", string.Join(" · ", cost)) +
            (army.InBattle ? "\n" + Loc.Get("Equipment deliveries continue in combat at a reduced rate.") : "");
    }
}
