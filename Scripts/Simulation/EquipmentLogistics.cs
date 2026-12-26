using System;
using System.Collections.Generic;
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

    private static Bill KitOf(Army army)
    {
        // Same template-dependent durable bill as recruitment; ammunition, food and
        // fuel are consumables, not the percentage of rifles/vehicles in a formation.
        var type = UnitTypeCatalog.Get(army.TemplateId);
        Bill result = default;
        if (type is null) return result;
        if (StandardGoods)
        {
            var rates = StrategicStockpiles.DivisionRates(type);
            result[0] = StableMath.Round(rates.Arms, 2);
            result[1] = StableMath.Round(rates.Vehicles, 2);
            result[2] = StableMath.Round(rates.Steel, 2);
            result[3] = StableMath.Round(rates.Electronics, 2);
            return result;
        }
        var bill = StrategicStockpiles.DivisionMaterialBill(type, 1, MobilisationMode.Standard);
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

        internal bool Run(Campaign c, Dictionary<string, Bill> kits, nint run)
        {
            const KernelId kernel = KernelId.EquipmentAllocate;
            var timer = KernelTelemetry.Begin();
            var armies = c.Armies;
            _owners.Clear();
            int count = 0;
            try
            {
                for (int i = 0; i < armies.Count; i++)
                {
                    var army = armies[i];
                    if (army.Equipment >= 1f || army.Divisions <= 0f || Blocker(c, army, out var n).Length != 0) continue;
                    var key = army.TemplateId ?? "";
                    if (!kits.TryGetValue(key, out var kit)) kits[key] = kit = KitOf(army);
                    if (!AnyPositive(kit)) continue;
                    if (!_owners.TryGetValue(n.Id, out var owner))
                    {
                        // Script-created shared stores must see each preceding
                        // withdrawal. Defer that unusual case to the serial path.
                        if (!_stores.Add(n.Stockpiles))
                        {
                            KernelTelemetry.EndPack(kernel, timer);
                            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, elements: count);
                            return false;
                        }
                        owner = _owners.Count;
                        _owners.Add(n.Id, owner);
                        Grow(ref _depots, owner);
                        ref var depot = ref _depots[owner];
                        depot.NationId = n.Id;
                        depot.Spending = n.MilitarySpending;
                        depot.Electronics = n.Market.TryGetValue(Commodity.Electronics, out var q) ? q.Satisfaction : 1f;
                        for (int g = 0; g < 4; g++)
                            depot.Available[g] = Math.Max(0f, n.Stockpiles.GetValueOrDefault(Goods[g]));
                    }
                    Grow(ref _claims, count);
                    _claims[count++] = new NativeEquipment.DailyClaim
                    {
                        Owner = owner, ArmyId = army.Id, Index = i, Divisions = army.Divisions,
                        Combat = army.InBattle ? 1 : 0, Equipment = army.Equipment, Kit = kit,
                        Supply = army.SupplyLevel, Priority = ReinforcementDoctrine.Weight(army.ReinforcementPriority)
                    };
                }
            }
            finally { _stores.Clear(); }
            var rates = new NativeEquipment.DeliveryRates
            {
                Daily = c.Defines.EquipmentReplenishmentPerDay, Baseline = c.Defines.BaselineMilitarySpending,
                Combat = c.Defines.EquipmentCombatDeliveryShare
            };
            if (_output.Length < count) _output = new Request[_claims.Length];
            KernelTelemetry.EndPack(kernel, timer);
            if (count == 0) return true;
            if (!NativeEquipment.TryQueues(run, rates, _claims.AsSpan(0, count),
                    _depots.AsSpan(0, _owners.Count), _output)) return false;
            timer = KernelTelemetry.Begin();
            for (int i = 0; i < count; i++)
            {
                ref readonly var row = ref _output[i];
                var army = armies[row.Index];
                if (row.Equipment > army.Equipment) army.Equipment = row.Equipment;
            }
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
        const KernelId kernel = KernelId.EquipmentAllocate;
        var native = NativeEquipment.Available;
        var workspace = c.EquipmentScratch ??= new Workspace();
        var kits = workspace.Kits;
        kits.Clear();
        var blocked = 0;
        var blockedReason = "";
        // The trace switch is the process's environment, read once for the pass: asked per
        // formation it was a system call for every division that needed nothing that day,
        // which is nearly all two thousand of them, every day.
        var trace = Environment.GetEnvironmentVariable("DOF_TRACE_EQUIP") == "1";
        if (!trace && native && StandardGoods && NativeEquipment.TryQueueExport(out var run))
        {
            if ((workspace.Queues ??= new DailyBatch()).Run(c, kits, run)) return;
            kits.Clear();
        }
        var timer = native ? KernelTelemetry.Begin() : 0;
        var byNation = workspace.ByNation;
        foreach (var bucket in byNation.Values) bucket.Clear();
        var armies = c.Armies;
        for (var ai = 0; ai < armies.Count; ai++)
        {
            var army = armies[ai];
            if (army.Equipment >= 1f || army.Divisions <= 0f) continue;
            var limit = DailyLimit(c, army);
            if (limit <= 0f)
            {
                // One line a day, per nation, on demand: why a funded army at 0.2 equipment
                // with full depots is not being refilled. The first blocker names the class.
                if (trace &&
                    army.Equipment < 0.95f && blockedReason.Length == 0)
                {
                    blocked++;
                    blockedReason = Blocker(c, army, out _);
                    if (blockedReason.Length == 0) blockedReason = $"limit={limit:0.000}";
                    Console.WriteLine($"EQUIPMENT_REFILL_BLOCKED nation={c.NationById(army.NationId)?.Tag} army={army.Id} tpl={army.TemplateId} eq={army.Equipment:0.00} why={blockedReason}");
                    blockedReason = "*"; // one line per nation per day
                }
                continue;
            }
            var key = army.TemplateId ?? "";
            if (!kits.TryGetValue(key, out var kit)) kits[key] = kit = KitOf(army);
            if (!AnyPositive(kit)) continue; // A malformed free bill cannot mint kit.
            if (!byNation.TryGetValue(army.NationId, out var requests)) byNation[army.NationId] = requests = new();
            requests.Add(new Request
            {
                ArmyId = army.Id, Index = ai, Divisions = army.Divisions, Equipment = army.Equipment,
                Kit = kit, Left = limit
            });
        }
        if (native) KernelTelemetry.EndPack(kernel, timer);
        Span<double> ledger = stackalloc double[4];
        foreach (var (id, bucket) in byNation)
        {
            if (bucket.Count == 0) continue;
            if (native) timer = KernelTelemetry.Begin();
            var n = c.NationById(id);
            var requests = CollectionsMarshal.AsSpan(bucket);
            // A sorted queue is common. Keep the original sort for inversions and equal IDs.
            for (var i = 1; i < requests.Length; i++)
                if (requests[i - 1].ArmyId >= requests[i].ArmyId)
                {
                    bucket.Sort(static (a, b) => a.ArmyId.CompareTo(b.ArmyId));
                    break;
                }
            for (var g = 0; g < Goods.Length; g++)
                ledger[g] = Math.Max(0f, n.Stockpiles.GetValueOrDefault(Goods[g]));
            if (native) KernelTelemetry.EndPack(kernel, timer);
            var allocated = native && NativeEquipment.TryDispatch(requests, ledger);
            if (allocated) timer = KernelTelemetry.Begin();
            if (!allocated) Allocate(requests, ledger);
            if (trace)
            {
                var delivered = 0d; foreach (ref var r in requests) delivered += r.Given;
                var first = armies[requests[0].Index];
                Console.WriteLine($"EQUIPMENT_REFILL_RESULT nation={n.Tag} requests={requests.Length} delivered={delivered:0.0000} firstArmy={first.Id} firstEq={first.Equipment:0.00}");
            }
            if (allocated)
            {
                foreach (ref var r in requests)
                {
                    var army = armies[r.Index];
                    if (r.Equipment > army.Equipment) army.Equipment = r.Equipment;
                }
            }
            else ApplyManaged(c, requests, ledger);
            Debit(n, ledger);
            if (allocated) KernelTelemetry.EndApply(kernel, timer);
        }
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
        var kit = KitOf(army);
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
