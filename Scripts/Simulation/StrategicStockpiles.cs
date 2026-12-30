using System;
using DealOrForce.Simulation.Kernels;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

/// <summary>
/// How a batch of divisions or warship hulls is raised:
///   - Standard (0): full training curriculum, standard procurement, 100% readiness on arrival.
///   - RapidCallUp (1): accelerated 40% training schedule, +35% treasury & material draw, slightly lower initial organisation/experience.
///   - TotalMobilisation (2): emergency 15% schedule (minimum 5 days for divisions, 21 days for ships),
///     +75% treasury & material draw, immediate stability & regional workforce/radicalism strain,
///     and dynamically unlocks massive single-order batch ceilings.
/// </summary>
public enum MobilisationMode
{
    Standard = 0,
    RapidCallUp = 1,
    TotalMobilisation = 2
}

public sealed partial class Defines
{
    public bool StrategicStockpilesEnabled { get; set; } = true;
    public float StockpileInitialWeeks { get; set; } = 12f;
    public float StockpileMaxWeeks { get; set; } = 36f;
    public float StockpileSurplusCaptureShare { get; set; } = 0.65f;
    public float StockpileMinimumTrickle { get; set; } = 0.25f;
    /// <summary>
    /// The defence industry an economy has without a named arms plant, in arms plants per
    /// square root of its GDP in billions - the same measure the depots' size is drawn from.
    /// The history files name the plants of the countries at war in 2024; without this every
    /// other country, the United States included, made no ammunition at all and its depots
    /// refilled at the trickle. 0.06 is about ten plants for the United States, four for
    /// Germany, under one for Ukraine.
    /// </summary>
    public float StockpileIndustryPerRootGdp { get; set; } = 0.06f;
    /// <summary>
    /// Whether the army's fuel reaches the depot from the national market. The market already
    /// carries and prices it (army_fuel_upkeep in common/production); without this the depot
    /// burnt it a second time and saw only the surplus after civilian demand, so a country that
    /// imports its fuel - Ukraine - ran dry in a peaceful market.
    /// </summary>
    public bool StockpileFuelFromMarket { get; set; } = true;

    public float StockpileDivisionDailyArms { get; set; } = 0.012f;
    public float StockpileDivisionCombatDailyAmmunition { get; set; } = 0.085f;
    public float StockpileDivisionCombatDailyArms { get; set; } = 0.035f;
    public float StockpileDivisionMarchDailyFuel { get; set; } = 0.030f;
    public float StockpileDivisionDailyRations { get; set; } = 0.015f;

    /// <summary>
    /// What a day short of a good costs the field, at a need wholly unmet; a partly met need
    /// costs that share of it. Arms wear the divisions' equipment down, ammunition costs the
    /// organisation of divisions in battle, fuel the supply of columns on the move, food the
    /// organisation and cohesion of everybody.
    /// </summary>
    public float StockpileShortArmsEquipmentLoss { get; set; } = 0.006f;
    /// <summary>
    /// Zero by default: a force short of shells already loses organisation faster in battle,
    /// because the munitions factor weakens its fire and a battle's organisation loss follows
    /// the fire each side takes. 0.035 on top of that, with the factor, broke Ukraine's line
    /// in its fourth month on every seed (2026-10-22).
    /// </summary>
    public float StockpileShortAmmunitionOrganisationLoss { get; set; } = 0f;
    public float StockpileShortOilSupplyLoss { get; set; } = 0.025f;
    public float StockpileShortFoodOrganisationLoss { get; set; } = 0.015f;
    public float StockpileShortFoodCohesionLoss { get; set; } = 0.010f;
    /// <summary>The share of its weight a force fights with when no ammunition, or no arms, reached it.</summary>
    public float StockpileDryAmmunitionCombat { get; set; } = 0.60f;
    public float StockpileDryArmsCombat { get; set; } = 0.75f;
    /// <summary>
    /// How much the arsenal - tanks, artillery, drones, aircraft, missiles - weighs in battle:
    /// at 1 a force none of it reached fights at 0.77 of its weight. 0 leaves it out of combat.
    /// </summary>
    public float StockpileArsenalCombatWeight { get; set; } = 1f;

    public float StockpileHullAtSeaDailyFuel { get; set; } = 0.018f;
    public float StockpileHullActionDailyAmmunition { get; set; } = 0.045f;
    public float StockpileHullDailySteel { get; set; } = 0.006f;

    public float RapidCallUpTimeFactor { get; set; } = 0.40f;
    public float RapidCallUpCostFactor { get; set; } = 1.35f;
    public float RapidCallUpMaterialFactor { get; set; } = 1.25f;
    public float RapidCallUpStabilityPerDivision { get; set; } = 0.002f;

    public float TotalMobilisationTimeFactor { get; set; } = 0.15f;
    public float TotalMobilisationCostFactor { get; set; } = 1.75f;
    public float TotalMobilisationMaterialFactor { get; set; } = 1.50f;
    public float TotalMobilisationStabilityPerDivision { get; set; } = 0.0045f;
}

public sealed partial class Nation
{
    /// <summary>Physical strategic depot reserves by commodity ID (e.g. "Arms", "Ammunition", "Oil", "Steel", "Food", "Electronics").</summary>
    public Dictionary<string, float> Stockpiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last day's total consumption by commodity ID, for UI readouts and burn-rate warnings.</summary>
    [JsonIgnore]
    public readonly Dictionary<string, float> DailyStockpileBurn = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last day's depot refill by commodity ID.</summary>
    [JsonIgnore]
    public readonly Dictionary<string, float> DailyStockpileGain = new(StringComparer.OrdinalIgnoreCase);

    public bool StockpilesSeeded;

    /// <summary>
    /// The share of yesterday's need for a good that the depot and the day's deliveries could
    /// meet, for the goods that fell short; a good that is not listed was met in full. Saved,
    /// because the next battle is fought on it.
    /// </summary>
    public Dictionary<string, float> StockpileCoverage = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasCustomStockpiles => StockpilesSeeded || Stockpiles.Count > 0;
}

public static partial class StrategicStockpiles
{
    public static readonly string[] TrackedGoods =
    {
        "Arms",
        "Ammunition",
        "Oil",
        "Steel",
        "MotorVehicles",
        "Electronics",
        "Food",
        "Tanks",
        "Artillery",
        "Drones",
        "CombatAircraft",
        "Missiles"
    };

    /// <summary>
    /// The arsenal (common/goods/20_military_industry.json) and how much of a force's weight
    /// each piece of it carries in battle: a force none of it reached fights at 1 minus the sum,
    /// times <see cref="Defines.StockpileArsenalCombatWeight"/>. Shells and rifles stay
    /// the heavy terms; this is what turns a long war into a war of factories as well.
    /// </summary>
    private static readonly (string Good, float Weight)[] Arsenal =
    {
        ("Artillery", 0.06f),
        ("Tanks", 0.05f),
        ("Drones", 0.05f),
        ("CombatAircraft", 0.04f),
        ("Missiles", 0.03f)
    };

    public static void EnsureSeeded(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || nation.StockpilesSeeded) return;
        nation.StockpilesSeeded = true;

        var baseScale = SeedScale(campaign, nation);
        SetIfMissing(nation, "Arms", baseScale * OpeningFactors["Arms"]);
        SetIfMissing(nation, "Ammunition", baseScale * OpeningFactors["Ammunition"]);
        SetIfMissing(nation, "Oil", baseScale * OpeningFactors["Oil"]);
        SetIfMissing(nation, "Steel", baseScale * OpeningFactors["Steel"]);
        SetIfMissing(nation, "MotorVehicles", baseScale * OpeningFactors["MotorVehicles"]);
        SetIfMissing(nation, "Electronics", baseScale * OpeningFactors["Electronics"]);
        SetIfMissing(nation, "Food", baseScale * OpeningFactors["Food"]);
        SeedArsenal(campaign, nation, baseScale);
    }

    /// <summary>
    /// The arsenal's opening depots - also for a campaign saved before the arsenal existed,
    /// whose depots were seeded without it and would otherwise go to its first battle empty.
    /// </summary>
    private static void EnsureArsenal(Campaign campaign, Nation nation)
    {
        if (!nation.Stockpiles.ContainsKey(Arsenal[0].Good) || !nation.Stockpiles.ContainsKey(Arsenal[^1].Good))
            SeedArsenal(campaign, nation, SeedScale(campaign, nation));
    }

    private static readonly Dictionary<string, float> OpeningFactors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arms"] = 4.5f, ["Ammunition"] = 5f, ["Oil"] = 4.2f, ["Steel"] = 3.8f,
        ["MotorVehicles"] = 2.4f, ["Electronics"] = 1.8f, ["Food"] = 6f,
        ["Tanks"] = 2f, ["Artillery"] = 2.6f, ["Drones"] = 1.6f, ["CombatAircraft"] = 1.2f, ["Missiles"] = 1.4f
    };

    /// <summary>Same value Get would return, without seeding depots as a side effect
    /// of a tooltip, panel or strike forecast. Only the simulation initializes stores.</summary>
    public static float Peek(Campaign campaign, Nation nation, string goodId)
    {
        if (nation is null || string.IsNullOrEmpty(goodId)) return 0f;
        if (!DepotAvailable(campaign, goodId)) return 0f;
        if (nation.Stockpiles.TryGetValue(goodId, out var stored)) return MathF.Max(0, stored);
        if (nation.StockpilesSeeded || campaign is null || !OpeningFactors.TryGetValue(goodId, out var factor)) return 0f;
        return MathF.Max(0, StableMath.Round(SeedScale(campaign, nation) * factor, 2));
    }

    private static float SeedScale(Campaign campaign, Nation nation)
    {
        var divisions = 0f;
        foreach (var a in campaign.Armies)
            if (a.NationId == nation.Id) divisions += a.Divisions;
        var hulls = 0;
        foreach (var f in campaign.Fleets)
            if (f.NationId == nation.Id) hulls += f.Hulls;
        return MathF.Max(1.5f, divisions * 1.4f + hulls * 0.6f + MathF.Sqrt(MathF.Max(1f, nation.Gdp)) * 0.8f);
    }

    private static void SetIfMissing(Nation nation, string key, float amount)
    {
        if (!nation.Stockpiles.ContainsKey(key))
            nation.Stockpiles[key] = StableMath.Round(amount, 2);
    }

    public static float Get(Campaign campaign, Nation nation, string goodId)
    {
        if (nation is null || string.IsNullOrEmpty(goodId)) return 0f;
        if (!DepotAvailable(campaign, goodId)) return 0f;
        if (!nation.StockpilesSeeded && campaign is not null) EnsureSeeded(campaign, nation);
        return OnHand(nation, goodId);
    }

    public static float Capacity(Campaign campaign, Nation nation, string goodId) =>
        !DepotAvailable(campaign, goodId) ? 0f : nation is null ? 10f : Capacity(BaseCapacity(campaign, nation), goodId);

    /// <summary>
    /// What the country's depots hold before the good is named: its barracks, arms plants,
    /// ports and roads and the size of its economy. The same number for every good, so the
    /// daily pass asks for it once per country - it used to walk every region of the country
    /// again for each of the twelve goods, most of the pass's 6 ms a day on a save from 2050.
    /// </summary>
    private static float BaseCapacity(Campaign campaign, Nation nation)
    {
        ReadInfrastructure(campaign, nation, out _, out var baseCapacity, includeCapacity: true);
        return baseCapacity;
    }

    private static float Capacity(float baseCap, string goodId)
    {
        return goodId switch
        {
            "Ammunition" or "Food" => baseCap * 1.35f,
            "Arms" or "Oil" or "Steel" => baseCap * 1.15f,
            _ => baseCap * 0.85f
        };
    }

    /// <summary>
    /// Material cost per division of a template, by commodity ID.
    /// Raising divisions immediately draws down physical stockpiles; if depots are lower than the
    /// requirement, the remainder must be procured at an emergency import premium.
    /// </summary>
    public static Dictionary<string, float> DivisionMaterialBill(UnitTypeDefinition template, int count, MobilisationMode mode)
    {
        var bill = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (template is null || count <= 0) return bill;
        var mult = mode switch
        {
            MobilisationMode.RapidCallUp => 1.25f,
            MobilisationMode.TotalMobilisation => 1.50f,
            _ => 1f
        };
        var costs = DivisionRates(template);
        void Add(string key, float perDiv)
        {
            var total = StableMath.Round(perDiv * count * mult, 2);
            if (total > 0f) bill[key] = total;
        }
        Add("Arms", costs.Arms);
        Add("Ammunition", costs.Ammo);
        Add("Steel", costs.Steel);
        Add("MotorVehicles", costs.Vehicles);
        Add("Oil", costs.Oil);
        Add("Electronics", costs.Electronics);
        Add("Food", costs.Food);
        return bill;
    }

    // Both recruitment and daily replacement use this template's rates.
    // A replacement needs four numbers, with no transient bill dictionary.
    internal static (float Arms, float Ammo, float Steel, float Vehicles, float Oil, float Electronics, float Food)
        DivisionRates(UnitTypeDefinition template)
    {
        var id = template.Id.ToLowerInvariant();
        var arms = 1.2f;
        var ammo = 0.8f;
        var steel = 0.4f;
        var vehicles = 0f;
        var oil = 0.2f;
        var electronics = 0f;
        var food = 0.8f;

        if (id.Contains("armored") || template.Hardness >= 0.65f)
        {
            arms = 2.2f; ammo = 1.6f; steel = 2.8f; vehicles = 2.4f; oil = 1.8f; electronics = 1.2f;
        }
        else if (id.Contains("mechanized") || template.Hardness >= 0.35f)
        {
            arms = 1.9f; ammo = 1.4f; steel = 1.8f; vehicles = 1.9f; oil = 1.3f; electronics = 0.8f;
        }
        else if (id.Contains("motorized") || template.Speed >= 1.15f)
        {
            arms = 1.4f; ammo = 1.0f; steel = 0.9f; vehicles = 1.5f; oil = 1.0f; electronics = 0.3f;
        }
        else if (id.Contains("artillery") || template.SoftAttack >= 1.6f)
        {
            arms = 2.0f; ammo = 2.4f; steel = 1.5f; vehicles = 0.6f; oil = 0.5f; electronics = 0.4f;
        }
        else if (id.Contains("marine") || template.Amphibious >= 0.5f)
        {
            arms = 1.6f; ammo = 1.2f; steel = 0.7f; electronics = 0.5f;
        }

        return (arms, ammo, steel, vehicles, oil, electronics, food);
    }

    public static Dictionary<string, float> HullMaterialBill(int hulls, MobilisationMode mode, Campaign campaign = null)
    {
        var bill = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (hulls <= 0) return bill;
        var mult = mode switch
        {
            MobilisationMode.RapidCallUp => 1.25f,
            MobilisationMode.TotalMobilisation => 1.50f,
            _ => 1f
        };
        if (campaign?.Defines.HistoricalShipbuilding == true && campaign.Date.Year is > 0 and < 1945)
        {
            // The treasury covers timber, canvas and labour. Only draw goods actually held in depots.
            bill["Arms"] = StableMath.Round(.4f * hulls * mult, 2);
            bill["Ammunition"] = StableMath.Round(.3f * hulls * mult, 2);
            bill["Food"] = StableMath.Round(.6f * hulls * mult, 2);
            if (campaign.Date.Year >= 1850) bill["Steel"] = StableMath.Round(1.2f * hulls * mult, 2);
            if (campaign.Date.Year >= 1910) bill["Oil"] = StableMath.Round(.45f * hulls * mult, 2);
            return bill;
        }
        bill["Steel"] = StableMath.Round(2.2f * hulls * mult, 2);
        bill["Arms"] = StableMath.Round(1.1f * hulls * mult, 2);
        bill["Electronics"] = StableMath.Round(0.95f * hulls * mult, 2);
        bill["Oil"] = StableMath.Round(0.85f * hulls * mult, 2);
        bill["Ammunition"] = StableMath.Round(0.75f * hulls * mult, 2);
        return bill;
    }

    /// <summary>
    /// Read-only emergency import surcharge if physical stockpiles do not cover the full bill.
    /// Allows the player to still mobilise by buying missing equipment on the emergency market at a steep price,
    /// while draining whatever is in the depot to zero.
    /// </summary>
    public static float SurchargeForMissingStockpile(Campaign campaign, Nation nation, Dictionary<string, float> bill, out List<string> shortages) =>
        SurchargeForMissingStockpile(campaign, nation, bill, out shortages, null, false);

    internal static float SurchargeForMissingStockpile(Campaign campaign, Nation nation, Dictionary<string, float> bill,
        out List<string> shortages, Dictionary<string, float> projection, bool reserve)
    {
        shortages = new List<string>();
        if (campaign is null || nation is null || bill is null) return 0f;
        var surcharge = 0f;
        foreach (var (goodId, needed) in bill)
        {
            if (!DepotAvailable(campaign, goodId)) continue;
            var have = projection is not null && projection.TryGetValue(goodId, out var remaining)
                ? remaining : Peek(campaign, nation, goodId);
            if (reserve && projection is not null)
                projection[goodId] = AfterWithdrawal(have, needed);
            if (have >= needed) continue;
            var missing = needed - have;
            var price = EmergencyPrice(nation, goodId);
            // Emergency off-market procurement is expensive
            surcharge += missing * price * 2.2f;
            shortages.Add($"{Loc.Get(goodId)}{DealOrForce.Simulation.Loc.Colon}{have:0.#}/{needed:0.#}");
        }
        return StableMath.Round(surcharge, 3);
    }

    private static float EmergencyPrice(Nation n, string id)
    {
        if (!CommodityCatalog.TryParse(id, out var comm)) return 0.06f;
        return n.Market.TryGetValue(comm, out var quote) && quote.Price > 0f ? quote.Price : 0.06f;
    }

    private static float AfterWithdrawal(float have, float needed) =>
        MathF.Max(0f, StableMath.Round(have - needed, 3));

    public static void ConsumeBill(Campaign campaign, Nation nation, Dictionary<string, float> bill)
    {
        if (campaign is null || nation is null || bill is null) return;
        if (!nation.StockpilesSeeded) EnsureSeeded(campaign, nation);
        foreach (var (goodId, needed) in bill)
        {
            if (!DepotAvailable(campaign, goodId)) continue;
            var have = Get(campaign, nation, goodId);
            nation.Stockpiles[goodId] = AfterWithdrawal(have, needed);
        }
    }

    // A bounded tick can yield while another campaign runs on the same thread.
    // Keep its aggregates and bucket references until this campaign resumes.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, SupplyScratch> Scratch = new();
    private sealed class SupplyScratch
    {
        internal float[] TotalDivsDense;
        internal float[] MarchingMobileDense;
        internal float[] FightingDivsDense;
        internal int[] SeaHullsDense;
        internal int[] ActionHullsDense;
        internal List<Army>[] ArmiesByNationDense;
        internal List<Fleet>[] FleetsByNationDense;
        internal Dictionary<int, float> TotalDivsOverflow;
        internal Dictionary<int, float> MarchingMobileOverflow;
        internal Dictionary<int, float> FightingDivsOverflow;
        internal Dictionary<int, int> SeaHullsOverflow;
        internal Dictionary<int, int> ActionHullsOverflow;
        internal Dictionary<int, List<Army>> ArmiesByNationOverflow;
        internal Dictionary<int, List<Fleet>> FleetsByNationOverflow;
        internal StockpilePlanner Planner;
        internal readonly (bool HasComm, Commodity Comm, bool Closed)[] Goods = new (bool, Commodity, bool)[TrackedGoods.Length];
        private readonly string[] _keys = new string[TrackedGoods.Length];
        private CommodityCatalog.SnapshotData _catalog;

        // A mod can reload the commodity names, or replace a depot key
        // without changing the array's length. Resolve the current spelling
        // through the normal commodity catalogue, including its aliases.
        internal void BindMarkets(Campaign campaign)
        {
            var snapshot = CommodityCatalog.Snapshot;
            for (int i = 0; i < TrackedGoods.Length; i++)
            {
                var name = TrackedGoods[i];
                if (!ReferenceEquals(snapshot, _catalog) || !ReferenceEquals(name, _keys[i]))
                {
                    _keys[i] = name;
                    Goods[i] = (CommodityCatalog.TryParse(name, out var commodity), commodity, false);
                }
                Goods[i].Closed = !DepotAvailable(campaign, name);
            }
            _catalog = snapshot;
        }
    }

    private static T[] EnsureDenseBuffer<T>(ref T[] buf, int len)
    {
        if (buf is null || buf.Length < len) buf = new T[Math.Max(len, 64)];
        else Array.Clear(buf, 0, len);
        return buf;
    }

    /// <summary>
    /// Daily stockpile refill from national production and imports, followed by
    /// field, battle and naval consumption. Shortages affect forces in the field.
    /// </summary>
    public static void TickDay(Campaign campaign)
    {
        foreach (var _ in TickDayStages(campaign)) { }
    }

    /// <summary>The same daily stockpile pass, yielded between batches of armies and countries.</summary>
    public static IEnumerable<int> TickDayStages(Campaign campaign)
    {
        if (campaign is null || !campaign.Defines.StrategicStockpilesEnabled) yield break;
        var defines = campaign.Defines;

        var work = Scratch.GetOrCreateValue(campaign);
        var activeNations = campaign.ActiveNations;
        var maxNationId = 0;
        for (var i = 0; i < activeNations.Count; i++)
            if (activeNations[i].Id > maxNationId) maxNationId = activeNations[i].Id;
        var denseLen = Math.Min(Math.Max(maxNationId + 1, 64), 16384);

        var totalDivsArr = EnsureDenseBuffer(ref work.TotalDivsDense, denseLen);
        var marchingArr = EnsureDenseBuffer(ref work.MarchingMobileDense, denseLen);
        var fightingArr = EnsureDenseBuffer(ref work.FightingDivsDense, denseLen);
        var seaArr = EnsureDenseBuffer(ref work.SeaHullsDense, denseLen);
        var actionArr = EnsureDenseBuffer(ref work.ActionHullsDense, denseLen);

        var armyBuckets = work.ArmiesByNationDense;
        if (armyBuckets is null || armyBuckets.Length < denseLen)
            work.ArmiesByNationDense = armyBuckets = new List<Army>[Math.Max(denseLen, 64)];
        else
            for (var i = 0; i < denseLen; i++) armyBuckets[i]?.Clear();

        var fleetBuckets = work.FleetsByNationDense;
        if (fleetBuckets is null || fleetBuckets.Length < denseLen)
            work.FleetsByNationDense = fleetBuckets = new List<Fleet>[Math.Max(denseLen, 64)];
        else
            for (var i = 0; i < denseLen; i++) fleetBuckets[i]?.Clear();

        Dictionary<int, float> totalDivsOv = work.TotalDivsOverflow; totalDivsOv?.Clear();
        Dictionary<int, float> marchingOv = work.MarchingMobileOverflow; marchingOv?.Clear();
        Dictionary<int, float> fightingOv = work.FightingDivsOverflow; fightingOv?.Clear();
        Dictionary<int, int> seaOv = work.SeaHullsOverflow; seaOv?.Clear();
        Dictionary<int, int> actionOv = work.ActionHullsOverflow; actionOv?.Clear();
        Dictionary<int, List<Army>> armiesOv = work.ArmiesByNationOverflow;
        if (armiesOv is not null) foreach (var b in armiesOv.Values) b.Clear();
        Dictionary<int, List<Fleet>> fleetsOv = work.FleetsByNationOverflow;
        if (fleetsOv is not null) foreach (var b in fleetsOv.Values) b.Clear();

        var scanned = 0;
        var allArmies = campaign.Armies;
        for (var ai = 0; ai < allArmies.Count; ai++)
        {
            if (++scanned % 1024 == 0 && Campaign.StageOverdue()) yield return 0;
            var army = allArmies[ai];
            var nid = army.NationId;
            if ((uint)nid < (uint)denseLen)
            {
                (armyBuckets[nid] ??= new List<Army>()).Add(army);
                if (army.Divisions <= 0f) continue;
                totalDivsArr[nid] += army.Divisions;
                if (army.InBattle) fightingArr[nid] += army.Divisions;
                if (army.IsMoving)
                {
                    var tmpl = UnitTypeCatalog.Get(army.TemplateId);
                    var fuelWeight = tmpl.Hardness > 0.1f || tmpl.Speed > 1.05f ? 1.8f : 0.45f;
                    marchingArr[nid] += army.Divisions * fuelWeight;
                }
            }
            else
            {
                armiesOv ??= work.ArmiesByNationOverflow = new Dictionary<int, List<Army>>();
                if (!armiesOv.TryGetValue(nid, out var aList)) armiesOv[nid] = aList = new List<Army>();
                aList.Add(army);
                if (army.Divisions <= 0f) continue;
                totalDivsOv ??= work.TotalDivsOverflow = new Dictionary<int, float>();
                totalDivsOv[nid] = totalDivsOv.GetValueOrDefault(nid) + army.Divisions;
                if (army.InBattle)
                {
                    fightingOv ??= work.FightingDivsOverflow = new Dictionary<int, float>();
                    fightingOv[nid] = fightingOv.GetValueOrDefault(nid) + army.Divisions;
                }
                if (army.IsMoving)
                {
                    var tmpl = UnitTypeCatalog.Get(army.TemplateId);
                    var fuelWeight = tmpl.Hardness > 0.1f || tmpl.Speed > 1.05f ? 1.8f : 0.45f;
                    marchingOv ??= work.MarchingMobileOverflow = new Dictionary<int, float>();
                    marchingOv[nid] = marchingOv.GetValueOrDefault(nid) + army.Divisions * fuelWeight;
                }
            }
        }

        var allFleets = campaign.Fleets;
        for (var fi = 0; fi < allFleets.Count; fi++)
        {
            var fleet = allFleets[fi];
            var nid = fleet.NationId;
            if ((uint)nid < (uint)denseLen)
            {
                (fleetBuckets[nid] ??= new List<Fleet>()).Add(fleet);
                if (fleet.Hulls <= 0) continue;
                if (!fleet.InPort) seaArr[nid] += fleet.Hulls;
                if (fleet.InAction) actionArr[nid] += fleet.Hulls;
            }
            else
            {
                fleetsOv ??= work.FleetsByNationOverflow = new Dictionary<int, List<Fleet>>();
                if (!fleetsOv.TryGetValue(nid, out var fList)) fleetsOv[nid] = fList = new List<Fleet>();
                fList.Add(fleet);
                if (fleet.Hulls <= 0) continue;
                if (!fleet.InPort)
                {
                    seaOv ??= work.SeaHullsOverflow = new Dictionary<int, int>();
                    seaOv[nid] = seaOv.GetValueOrDefault(nid) + fleet.Hulls;
                }
                if (fleet.InAction)
                {
                    actionOv ??= work.ActionHullsOverflow = new Dictionary<int, int>();
                    actionOv[nid] = actionOv.GetValueOrDefault(nid) + fleet.Hulls;
                }
            }
        }

        if (Campaign.StageOverdue()) yield return 0;
        var baseMil = MathF.Max(0.01f, defines.BaselineMilitarySpending);
        var rootGdpWeight = MathF.Max(0f, defines.StockpileIndustryPerRootGdp);
        work.BindMarkets(campaign);
        // Compact only live stores. The full opening roster now benefits from
        // batches too. Small scenarios can still opt in for a parity check.
        var useBatch = activeNations.Count >= 256 || NativeKernelsLoader.StockpilesAllSizes || CheckNativeStockpiles;
        var planner = useBatch && StockpilePlanner.Available ? (work.Planner ??= new StockpilePlanner()) : null;
        int start = 0, end = 0;
        bool native = false;
        for (var ni = 0; ni < activeNations.Count; ni++)
        {
            var nation = activeNations[ni];
            if ((ni + 1) % 8 == 0 && Campaign.StageOverdue())
            {
                yield return 0;
                end = ni;
                work.BindMarkets(campaign);
                if (planner is not null && !StockpilePlanner.Available) planner = null;
                native = false;
            }
            if (planner != null && ni == end)
            {
                start = ni;
                // In bounded steps stop before the original yield boundary (indices 7, 15, ...).
                // No pending output may survive a player command between two steps.
                int room = Campaign.IsUnboundedStep ? StockpilePlanner.Batch : (ni == 0 ? 7 : 8);
                end = Math.Min(ni + room, activeNations.Count);
                var batch = new StockpilePlanner.Input
                {
                    Nations = activeNations, Start = start, End = end, DenseLength = denseLen,
                    BaseMilitary = baseMil, Industry = rootGdpWeight
                };
                native = planner.Prepare(campaign, work, batch);
            }
            if (nation.Population <= 0 || nation.Movement is not null) continue;
            if (!native)
            {
                if (!nation.StockpilesSeeded) EnsureSeeded(campaign, nation);
                else EnsureArsenal(campaign, nation);
            }
            nation.DailyStockpileBurn.Clear();
            nation.DailyStockpileGain.Clear();
            nation.DailyEquipmentReplacement.Clear();

            var nid = nation.Id;
            var inDense = (uint)nid < (uint)denseLen;
            var divs = inDense ? totalDivsArr[nid] : (totalDivsOv?.GetValueOrDefault(nid) ?? 0f);
            var afloat = inDense ? seaArr[nid] : (seaOv?.GetValueOrDefault(nid) ?? 0);

            if (!native || CheckNativeStockpiles)
            {
                var fighting = inDense ? fightingArr[nid] : (fightingOv?.GetValueOrDefault(nid) ?? 0f);
                var marching = inDense ? marchingArr[nid] : (marchingOv?.GetValueOrDefault(nid) ?? 0f);
                var navalCombat = inDense ? actionArr[nid] : (actionOv?.GetValueOrDefault(nid) ?? 0);
                ApplyDailyStores(campaign, nation, defines, baseMil, rootGdpWeight, divs, fighting, marching,
                    afloat, navalCombat, work.Goods);
            }
            if (native) planner.Apply(nation, ni - start, work);
            if (!(divs > 0f) && afloat <= 0) continue;

            // 2. The field pays for the part of the need that went unmet, in proportion to it.
            var direct = native && ReferenceEquals(nation.StockpileCoverage.Comparer, StringComparer.OrdinalIgnoreCase);
            var armsShort = direct ? planner.Shortage(ni - start, 0) : 1f - Coverage(nation, "Arms");
            var ammoShort = direct ? planner.Shortage(ni - start, 1) : 1f - Coverage(nation, "Ammunition");
            var oilShort = direct ? planner.Shortage(ni - start, 2) : 1f - Coverage(nation, "Oil");
            var foodShort = direct ? planner.Shortage(ni - start, 6) : 1f - Coverage(nation, "Food");
            var electronicsShort = direct ? planner.Shortage(ni - start, 5) : 1f - Coverage(nation, "Electronics");

            if (divs > 0f && (armsShort > 0f || ammoShort > 0f || oilShort > 0f || foodShort > 0f || electronicsShort > 0f))
            {
                var nationArmies = inDense ? armyBuckets[nid] : (armiesOv is not null && armiesOv.TryGetValue(nid, out var aOv) ? aOv : null);
                if (nationArmies is not null)
                {
                    for (var ai = 0; ai < nationArmies.Count; ai++)
                    {
                        var army = nationArmies[ai];
                        if (MilitaryAccess.MustReturn(campaign, army)) continue;
                        if (armsShort > 0f)
                            army.Equipment = MathF.Min(army.Equipment,
                                M.Clamp(army.Equipment - defines.StockpileShortArmsEquipmentLoss * armsShort, 0.20f, 1f));
                        if (ammoShort > 0f && army.InBattle)
                            army.Organisation = M.Clamp01(army.Organisation - defines.StockpileShortAmmunitionOrganisationLoss * ammoShort);
                        if (oilShort > 0f && army.IsMoving)
                            army.SupplyLevel = M.Clamp01(army.SupplyLevel - defines.StockpileShortOilSupplyLoss * oilShort);
                        if (foodShort > 0f)
                        {
                            army.Organisation = M.Clamp01(army.Organisation - defines.StockpileShortFoodOrganisationLoss * foodShort);
                            army.Cohesion = M.Clamp01(army.Cohesion - defines.StockpileShortFoodCohesionLoss * foodShort);
                        }
                        if (electronicsShort > 0f)
                            army.Recon = M.Clamp01(army.Recon - 0.01f * electronicsShort);
                    }
                }
            }

            if (afloat > 0 && (oilShort > 0f || ammoShort > 0f || electronicsShort > 0f))
            {
                var nationFleets = inDense ? fleetBuckets[nid] : (fleetsOv is not null && fleetsOv.TryGetValue(nid, out var fOv) ? fOv : null);
                if (nationFleets is not null)
                {
                    for (var fi = 0; fi < nationFleets.Count; fi++)
                    {
                        var fleet = nationFleets[fi];
                        if (fleet.InPort) continue;
                        if (oilShort > 0f)
                            fleet.Supply = M.Clamp01(fleet.Supply - 0.03f * oilShort);
                        if (ammoShort > 0f && fleet.InAction)
                            fleet.Organisation = M.Clamp01(fleet.Organisation - 0.04f * ammoShort);
                        if (electronicsShort > 0f && fleet.InAction)
                            fleet.Strength = M.Clamp01(fleet.Strength - 0.01f * electronicsShort);
                    }
                }
            }
        }
        if (Campaign.StageOverdue()) yield return 0;
        EquipmentLogistics.ReplenishDay(campaign);
    }

    private static void ApplyDailyStores(Campaign campaign, Nation nation, Defines defines, float baseMil,
        float rootGdpWeight, float divs, float fighting, float marching, int afloat, int navalCombat,
        (bool HasComm, Commodity Comm, bool Closed)[] goods)
    {
        // 1. Refill from national production and imports (single walk of owned states' buildings)
        ReadInfrastructure(campaign, nation, out var plants, out var baseCap, includeCapacity: true);
        var spendScale = M.Clamp(nation.MilitarySpending / baseMil, 0.35f, 2.5f);
        var baseGain = defines.StockpileMinimumTrickle * spendScale;
        var arms = plants.Arms + MathF.Sqrt(MathF.Max(0f, nation.Gdp)) * rootGdpWeight;

        for (var gi = 0; gi < TrackedGoods.Length; gi++)
        {
            var goodId = TrackedGoods[gi];
            var tc = goods[gi];
            if (Frozen(nation, goodId, tc.Closed)) continue;
            var cap = Capacity(baseCap, goodId);
            var current = OnHand(nation, goodId);
            var gain = IntakePrepared(defines, nation, goodId, plants, tc.HasComm, tc.Comm, spendScale, baseGain, arms);

            // Burn calculation
            var burn = goodId switch
            {
                "Arms" => divs * defines.StockpileDivisionDailyArms + fighting * defines.StockpileDivisionCombatDailyArms,
                "Ammunition" => divs * 0.004f + fighting * defines.StockpileDivisionCombatDailyAmmunition + navalCombat * defines.StockpileHullActionDailyAmmunition,
                "Oil" => marching * defines.StockpileDivisionMarchDailyFuel + fighting * 0.025f + afloat * defines.StockpileHullAtSeaDailyFuel,
                "Steel" => fighting * 0.018f + afloat * defines.StockpileHullDailySteel + navalCombat * 0.025f,
                "MotorVehicles" => marching * 0.008f + fighting * 0.014f,
                "Electronics" => fighting * 0.010f + navalCombat * 0.015f,
                "Food" => divs * defines.StockpileDivisionDailyRations + afloat * 0.005f,
                // The arsenal is spent in battle: armour and barrels wear out, drones and
                // aircraft are shot down, and missiles go to the ships and the air defence.
                "Tanks" => fighting * 0.010f,
                "Artillery" => fighting * 0.014f,
                "Drones" => fighting * 0.022f,
                "CombatAircraft" => fighting * 0.004f + navalCombat * 0.004f,
                "Missiles" => fighting * 0.006f + navalCombat * 0.012f,
                _ => 0f
            };

            // The army's fuel is bought on the national market like everybody's: the share
            // of it the market met arrives, and the depot is what covers a market that
            // fails - a blockade, an embargo, a refinery on fire.
            if (defines.StockpileFuelFromMarket && goodId == "Oil" && tc.HasComm &&
                nation.Market.TryGetValue(tc.Comm, out var fuelQuote))
                gain += burn * M.Clamp01(fuelQuote.Satisfaction);

            nation.DailyStockpileGain[goodId] = gain;
            nation.DailyStockpileBurn[goodId] = burn;

            // An empty depot is a ration, not a silence: the guns fire what arrived that
            // morning, and only the part of the need nothing arrived for goes unmet.
            var available = current + gain;
            if (burn > 0f && available < burn) nation.StockpileCoverage[goodId] = StableMath.Round(available / burn, 3);
            else nation.StockpileCoverage.Remove(goodId);

            var next = Math.Clamp(current + gain - burn, 0f, cap);
            nation.Stockpiles[goodId] = StableMath.Round(next, 3);
        }
    }

    /// <summary>The share of yesterday's need for a good that was met, 0 to 1.</summary>
    public static float Coverage(Nation nation, string goodId) =>
        nation is not null && nation.StockpileCoverage.TryGetValue(goodId, out var met) ? M.Clamp01(met) : 1f;

    /// <summary>
    /// Whole days the depot still covers at yesterday's draw: stock divided by
    /// <see cref="Nation.DailyStockpileBurn"/>. Null when nothing is being drawn, so a quiet
    /// depot is not reported as an endless stock. Coverage is the share of a need already
    /// met; it is not a second clock. This only reads the two dictionaries.
    /// </summary>
    public static int? DaysOnHand(Nation nation, string goodId)
    {
        if (nation is null || string.IsNullOrEmpty(goodId)) return null;
        if (!nation.DailyStockpileBurn.TryGetValue(goodId, out var burn) ||
            !float.IsFinite(burn) || burn <= 0.00001f)
            return null;
        var stock = nation.Stockpiles.GetValueOrDefault(goodId);
        if (!float.IsFinite(stock) || stock <= 0f) return 0;
        var days = stock / burn;
        if (!float.IsFinite(days) || days <= 0f) return 0;
        if (days >= int.MaxValue) return int.MaxValue;
        return (int)MathF.Floor(days);
    }

    /// <summary>
    /// Combat effectiveness from the munitions that reached the guns: full while the depots
    /// meet the need, down to 0.60 of it for ammunition and 0.75 for arms when nothing came.
    /// A side rationed to half its shells fights at eight tenths, not at six.
    /// </summary>
    public static float CombatMunitionsFactor(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || !campaign.Defines.StrategicStockpilesEnabled) return 1f;
        if (!nation.StockpilesSeeded) return 1f;
        var dryAmmo = M.Clamp01(campaign.Defines.StockpileDryAmmunitionCombat);
        var dryArms = M.Clamp01(campaign.Defines.StockpileDryArmsCombat);
        var ammoFactor = dryAmmo + (1f - dryAmmo) * Coverage(nation, "Ammunition");
        var armsFactor = dryArms + (1f - dryArms) * Coverage(nation, "Arms");
        return ammoFactor * armsFactor * ArsenalFactor(campaign, nation);
    }

    /// <summary>The share of its weight a force fights with for the arsenal it was short of yesterday.</summary>
    public static float ArsenalFactor(Campaign campaign, Nation nation)
    {
        var weight = MathF.Max(0f, campaign.Defines.StockpileArsenalCombatWeight);
        if (weight <= 0f) return 1f;
        var lost = 0f;
        foreach (var (good, share) in Arsenal)
            if (DepotAvailable(campaign, good)) lost += share * (1f - Coverage(nation, good));
        return MathF.Max(0.3f, 1f - weight * lost);
    }

    private static readonly string[] Shipped = { "Ammunition", "Arms", "Artillery", "Drones" };

    /// <summary>
    /// A backer's shipment from its own depots: this share of what its industry and market
    /// add to them a day, for each of the days since the last one, of ammunition, arms, guns and drones.
    /// Physical, not priced - the shells that reached Ukraine were drawn from the stocks of
    /// the countries that sent them. A backer short of a good itself sends none of it, and
    /// nothing goes past what the client's depots hold. Returns what was shipped.
    /// </summary>
    public static float Ship(Campaign campaign, Nation from, Nation to, float share, int days)
    {
        if (campaign is null || from is null || to is null || share <= 0f || days <= 0 ||
            !campaign.Defines.StrategicStockpilesEnabled) return 0f;
        if (!from.StockpilesSeeded) EnsureSeeded(campaign, from);
        if (!to.StockpilesSeeded) EnsureSeeded(campaign, to);
        var plants = PlantsOf(campaign, from);
        var shipped = 0f;
        foreach (var goodId in Shipped)
        {
            if (Coverage(from, goodId) < 1f) continue;
            var have = Get(campaign, from, goodId);
            var room = Capacity(campaign, to, goodId) - Get(campaign, to, goodId);
            var amount = MathF.Min(MathF.Min(have, room), Intake(campaign, from, goodId, plants) * M.Clamp01(share) * days);
            if (amount <= 0f) continue;
            from.Stockpiles[goodId] = StableMath.Round(have - amount, 3);
            to.Stockpiles[goodId] = StableMath.Round(Get(campaign, to, goodId) + amount, 3);
            shipped += amount;
        }
        return shipped;
    }

    private readonly record struct Plants(int Arms, int Refineries, int Smelters, int Farms, int Electronics);

    private static Plants PlantsOf(Campaign campaign, Nation nation)
    {
        ReadInfrastructure(campaign, nation, out var plants, out _, includeCapacity: false);
        return plants;
    }

    private static void ReadInfrastructure(Campaign campaign, Nation nation, out Plants plants, out float baseCapacity, bool includeCapacity = true)
    {
        int arms = 0, refineries = 0, smelters = 0, farms = 0, electronics = 0;
        int barracks = 0, ports = 0, infra = 0;
        if (campaign is not null)
        {
            var states = campaign.StatesOf(nation);
            for (var si = 0; si < states.Length; si++)
            {
                var buildings = states[si].Buildings;
                if (buildings.Count == 0) continue;
                foreach (var (kind, count) in buildings)
                {
                    if (count == 0) continue;
                    switch (kind)
                    {
                        case BuildingKind.ArmsIndustry: arms += count; break;
                        case BuildingKind.Refinery:
                        case BuildingKind.ExtractionIndustry: refineries += count; break;
                        case BuildingKind.Smelter: smelters += count; break;
                        case BuildingKind.Agriculture: farms += count; break;
                        case BuildingKind.ElectronicsPlant: electronics += count; break;
                        case BuildingKind.Barracks: if (includeCapacity) barracks += count; break;
                        case BuildingKind.Port:
                        case BuildingKind.Shipyard: if (includeCapacity) ports += count; break;
                        case BuildingKind.Infrastructure: if (includeCapacity) infra += count; break;
                    }
                }
            }
        }
        plants = new Plants(arms, refineries, smelters, farms, electronics);
        baseCapacity = includeCapacity
            ? 12f + barracks * 6f + arms * 10f + ports * 4f + infra * 2.5f + MathF.Sqrt(MathF.Max(1f, nation.Gdp)) * 3.5f
            : 0f;
    }

    private static float Intake(Campaign campaign, Nation nation, string goodId, Plants plants)
    {
        var defines = campaign.Defines;
        var spendScale = M.Clamp(nation.MilitarySpending / MathF.Max(0.01f, defines.BaselineMilitarySpending), 0.35f, 2.5f);
        var baseGain = defines.StockpileMinimumTrickle * spendScale;
        var arms = plants.Arms + MathF.Sqrt(MathF.Max(0f, nation.Gdp)) * MathF.Max(0f, defines.StockpileIndustryPerRootGdp);
        var hasComm = CommodityCatalog.TryParse(goodId, out var comm);
        return IntakePrepared(defines, nation, goodId, plants, hasComm, comm, spendScale, baseGain, arms);
    }

    /// <summary>What a day of national production and imports adds to a depot.</summary>
    private static float IntakePrepared(Defines defines, Nation nation, string goodId, Plants plants,
        bool hasComm, Commodity comm, float spendScale, float baseGain, float arms)
    {
        var gain = baseGain;
        if (hasComm && nation.Market.TryGetValue(comm, out var quote))
        {
            var surplus = MathF.Max(0f, quote.Production + quote.Imports - quote.Demand * 0.72f);
            gain += (surplus / 7f) * defines.StockpileSurplusCaptureShare * quote.Satisfaction;
        }
        gain += goodId switch
        {
            "Arms" => arms * 0.14f * spendScale,
            "Ammunition" => arms * 0.18f * spendScale,
            "Oil" => plants.Refineries * 0.08f * spendScale,
            "Steel" => plants.Smelters * 0.12f * spendScale,
            "Electronics" => plants.Electronics * 0.10f * spendScale,
            "Food" => plants.Farms * 0.09f,
            _ => arms * 0.05f * spendScale
        };
        return gain;
    }
}
