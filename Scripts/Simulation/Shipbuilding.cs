using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// What a hull costs from keel to commissioning, in billions like every sum in the game,
    /// paid day by day while it is built. A frigate or a destroyer, averaged with everything
    /// smaller: about half again a division of line infantry.
    /// </summary>
    public float HullCost { get; set; } = 0.9f;

    /// <summary>Days a hull spends on the slipway.</summary>
    public float HullBuildDays { get; set; } = 540f;

    /// <summary>
    /// Facilities attached to commissioned ships, including yards that survive a battle loss.
    /// A planned expansion consumes capacity until its first ships are in service.
    /// </summary>
    public float SlipwaysPerEstablishedHull { get; set; } = 0.06f;

    /// <summary>Slipways each shipyard adds - on the sea; a yard on a lake or a river adds its share.</summary>
    public float SlipwaysPerShipyard { get; set; } = 2f;

    /// <summary>The smallest navy an AI keeps, against the one it began with.</summary>
    public float NavalTargetFloor { get; set; } = 0.6f;

    /// <summary>The largest navy an AI builds toward, against the one it began with.</summary>
    public float NavalTargetCeiling { get; set; } = 1.4f;

    /// <summary>Days between one AI country's looks at the size of its navy.</summary>
    public int AiNavalReviewDays { get; set; } = 30;

    /// <summary>
    /// The navy a country's economy can carry, in hulls per square root of its GDP (billions):
    /// 2.5 gives the United States and China about the fleets they have, Turkey about fifty and
    /// a country of twenty billion about ten. An AI country with a coast and no fleet founds one
    /// towards a quarter of it; a navy below it grows by a hull a quarter. 0 turns both off.
    /// </summary>
    public float AiNavalAmbition { get; set; } = 2.5f;
    /// <summary>The smallest economy (billions) that founds a navy of its own.</summary>
    public float AiNavyFoundingGdp { get; set; } = 15f;
    /// <summary>
    /// The hulls a squadron is kept at before a country nobody plays raises its next one, in a
    /// harbour on another stretch of its coast. 0 keeps every navy in the fleets it has.
    /// </summary>
    public int AiSquadronHulls { get; set; } = 40;
}

/// <summary>
/// Building ships.
///
/// There was no way to. The fleets of 2024 were all the navy the world would ever have, so
/// a hull sunk in March was a hull gone for the rest of the century, a country's shipyards
/// added tonnage to a national total nothing read, and `NavalResponse` - "doubling the
/// budget roughly doubles the navy, eventually, at shipyard pace" - was a line in the
/// defines with no code behind it.
///
/// Now a country's yards are slipways: some for every hull of the navy it began with,
/// because that navy was built somewhere, and more for every shipyard it has put up since.
/// A hull on a slipway takes a year and a half and costs the treasury a share of its price
/// every day it is there; a treasury that cannot pay leaves the yards idle rather than
/// running up debt. Hulls are laid down for a fleet and join it when they are finished,
/// new and green - whole, but with nothing learned.
///
/// A country nobody plays builds toward the navy its budget says it keeps: the one it began
/// with, scaled by what it spends on its forces against what it spent in 2024, within a
/// floor and a ceiling. It never scraps what it has. A player can order a single ship,
/// commission a squadron or cancel the unfinished part of an order.
/// </summary>
public static class Shipbuilding
{
    /// <summary>Slipways a port adds, against Defines.SlipwaysPerShipyard for a yard: a quay can fit out a hull, not lay one down.</summary>
    public const float SlipwaysPerPort = 0.35f;

    /// <summary>Days a hull takes for this country: the define, over its shipbuilding speed.</summary>
    public static float BuildDays(Campaign campaign, Nation nation) =>
        MathF.Max(1f, campaign.Defines.HullBuildDays * ShipPrices.Read(campaign).Time) / NationalModifiers.Factor(nation, "shipbuilding_speed");

    /// <summary>Once a day.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same shipbuilding pass, yielded between batches of countries.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(Shipbuilding))) yield break;
        using (SimProfiler.Measure("  ship:review")) Review(campaign);
        yield return 0;
        using (SimProfiler.Measure("  ship:ambitions")) Ambitions(campaign);
        yield return 0;

        // Fleets with hulls on order, once: the per-country passes below used to walk the
        // whole fleet list twice for every nation - nations times fleets, every day.
        var ordersByNation = new Dictionary<int, List<Fleet>>();
        foreach (var fleet in campaign.Fleets)
        {
            if (fleet.HullsOrdered <= 0) continue;
            if (!ordersByNation.TryGetValue(fleet.NationId, out var list))
                ordersByNation[fleet.NationId] = list = new List<Fleet>();
            list.Add(fleet);
        }
        if (ordersByNation.Count == 0) yield break;

        var ticked = 0;
        foreach (var nation in campaign.Nations)
        {
            if (++ticked % 8 == 0 || Campaign.StageOverdue()) yield return 0;
            if (!ordersByNation.TryGetValue(nation.Id, out var orderedFleets)) continue;
            using (SimProfiler.Measure("  ship:progress"))
                Build(campaign, nation, orderedFleets);
        }
    }

    private static void Build(Campaign c, Nation n, List<Fleet> queue)
    {
        var cost = YardShift.Forecast(c, n, queue).Cost;
        if (!YardSettlement.Pay(n, cost)) return;
        var shift = new YardShift();
        foreach (var fleet in queue)
            Advance(c, n, fleet, shift.Reserve(c, n, fleet));
    }

    private static void Advance(Campaign c, Nation n, Fleet fleet, float advance)
    {
        if (advance <= 0f) return;
        fleet.HullProgress += advance;
        while (fleet.HullProgress >= 1f && fleet.HullsOrdered > 0)
        {
            fleet.HullProgress -= 1f;
            if (fleet.Hulls == 0) FleetRebuilding.Dock(c, n, fleet);
            Commission(fleet);
        }
        if (fleet.HullsOrdered == 0) ClearOrder(fleet);
    }

    internal static void ClearOrder(Fleet fleet)
    {
        fleet.HullProgress = 0f;
        fleet.HullOrderMode = MobilisationMode.Standard;
    }

    /// <summary>A new hull joins: whole, stored, and green.</summary>
    private static void Commission(Fleet fleet)
    {
        var hulls = MathF.Max(0, fleet.Hulls);
        fleet.Strength = (fleet.Strength * hulls + 1f) / (hulls + 1f);
        fleet.Supply = (fleet.Supply * hulls + 1f) / (hulls + 1f);
        fleet.Organisation = (fleet.Organisation * hulls + 1f) / (hulls + 1f);
        fleet.Experience = fleet.Experience * hulls / (hulls + 1f);
        fleet.Hulls++;
        fleet.HullsOrdered--;
    }

    /// <summary>
    /// How many hulls a country can have on the slipways at once: its old yards and its new
    /// ones. Worked out for every country once a day, from one pass over the regions.
    /// </summary>
    public static float Slipways(Campaign campaign, Nation nation, MobilisationMode mode = MobilisationMode.Standard) =>
        YardCapacity.Read(campaign, nation, mode);

    /// <summary>Today's cash withdrawal after applying prepaid change, or the funds needed to resume.</summary>
    public static float DailyCost(Campaign campaign, Nation nation) =>
        YardSettlement.For(nation, YardShift.Forecast(campaign, nation, campaign.Fleets).Cost).Cash;

    /// <summary>At today's funding and priority. A negative result means there is no active slip.</summary>
    public static int DaysToNextHull(Campaign campaign, Fleet fleet)
    {
        if (fleet.HullsOrdered <= 0) return -1;
        var nation = campaign.NationById(fleet.NationId);
        if (nation is null) return -1;
        var speed = YardShift.Forecast(campaign, nation, campaign.Fleets, fleet).Progress;
        return YardCompletion.Days(fleet.HullProgress, speed);
    }

    public static int Ambition(Campaign campaign, Nation nation) =>
        (int)MathF.Round(MathF.Max(0f, campaign.Defines.AiNavalAmbition) * ShipPrices.Read(campaign).Ambition * MathF.Sqrt(MathF.Max(0f, nation.Gdp)));

    // A mod may want one ship per harbour. The order must fit the
    // configured squadron as well as the command's queue limit.
    internal static int SquadronOrder(int growth, int size) =>
        Math.Min(Math.Max(2, growth), Math.Clamp(size / 2, 1, 2000));

    private static void Ambitions(Campaign campaign)
    {
        var d = campaign.Defines;
        if (!campaign.StepOpensNewDay || d.AiNavalAmbition <= 0f || campaign.ProvinceMap is null) return;
        var quarter = Math.Max(1L, d.AiNavalReviewDays) * 3;
        var threshold = d.AiNavyFoundingGdp * ShipPrices.Read(campaign).Founding;
        var reserve = ShipPrices.HullCost(campaign) * 2f;
        List<Fleet> owned = null;
        foreach (var n in campaign.Nations)
        {
            if ((campaign.ElapsedDays + n.Id * 11L) % quarter != 0) continue;
            if (n.Movement is not null || n.Population <= 0 || n.Gdp < threshold) continue;
            if (!Delegation.ComputerRuns(n, Delegation.Navy)) continue;
            Expand(campaign, n, owned ??= new List<Fleet>(), n.Treasury >= reserve);
        }
    }

    private static Fleet Collect(Campaign c, Nation n, List<Fleet> owned, out long strength)
    {
        owned.Clear();
        Fleet largest = null;
        strength = 0;
        foreach (var fleet in c.Fleets)
        {
            if (fleet.NationId != n.Id) continue;
            owned.Add(fleet);
            strength += fleet.Establishment;
            if (largest is null || Larger(fleet, largest)) largest = fleet;
        }
        return largest;
    }

    private static bool Larger(Fleet a, Fleet b) =>
        a.Establishment == b.Establishment ? a.Id < b.Id : a.Establishment > b.Establishment;

    private static void Expand(Campaign c, Nation n, List<Fleet> owned, bool canLaunch)
    {
        var largest = Collect(c, n, owned, out var strength);
        var ambition = Ambition(c, n);
        if (largest is null)
        {
            var hulls = Math.Clamp(ambition / 4, 2, 8);
            if (canLaunch && Launch(c, n, -1, hulls))
                DiagnosticLogs.Write("simulation", $"NAVY_FOUNDED {n.Tag} hulls={hulls} ambition={ambition}");
            return;
        }
        if (strength >= ambition) return;
        // An eighth of the gap each quarter. Keep the existing fleet when the
        // new harbour is ineligible or the founding order cannot be paid.
        var grow = (int)Math.Clamp((ambition - strength) / 8, 1, int.MaxValue);
        var size = c.Defines.AiSquadronHulls;
        var largeEnough = size > 0 && largest.Establishment >= size;
        if (!canLaunch || !largeEnough || !FormSquadron(c, n, owned, grow))
            largest.Establishment += grow;
    }

    private static bool FormSquadron(Campaign c, Nation n, List<Fleet> owned, int grow)
    {
        int hulls = SquadronOrder(grow, c.Defines.AiSquadronHulls);
        int port = NewSquadronHarbour(c, n, owned);
        if (port <= 0 || !Launch(c, n, port, hulls)) return false;
        DiagnosticLogs.Write("simulation", $"NAVY_SQUADRON {n.Tag} hulls={hulls} fleets={owned.Count + 1}");
        return true;
    }

    private static bool Launch(Campaign c, Nation n, int port, int hulls)
    {
        var order = new CommissionNewFleetCommand
        { IssuerId = n.Id, ProvinceId = port, Hulls = hulls, Mode = MobilisationMode.Standard };
        order.Apply(c);
        return order.Refusal.Length == 0;
    }

    /// <summary>
    /// A harbour of the country's own on a piece of sea none of its fleets calls home, as far
    /// as can be from the ones they do - the Pacific coast for a navy based on the Atlantic - or
    /// -1 when every stretch of its coast already has a squadron.
    /// </summary>
    private static int NewSquadronHarbour(Campaign campaign, Nation nation, List<Fleet> fleets)
    {
        var map = campaign.ProvinceMap;
        var used = new HashSet<int>();
        foreach (var fleet in fleets) used.Add(SeaLanes.HarbourOf(map, fleet.HomeProvinceId));
        var best = -1;
        var bestDistance = 0f;
        foreach (var coast in SeaLanes.CoastalProvinces(map))
        {
            if (coast >= campaign.ProvinceController.Length || campaign.ProvinceController[coast] != nation.MapIndex ||
                map.ProvinceToNation[coast] != nation.MapIndex) continue;
            var sea = SeaLanes.HarbourOf(map, coast);
            if (sea < 0 || used.Contains(sea) || !SeaLanes.TryHarbourPoint(map, coast, out var lat, out var lon)) continue;
            var nearest = float.MaxValue;
            foreach (var fleet in fleets)
                nearest = MathF.Min(nearest, NavalOperations.Distance(lat, lon, fleet.HomeLatitude, fleet.HomeLongitude));
            // Another basin, not the next bay along the same coast.
            if (nearest < 8f || nearest <= bestDistance) continue;
            bestDistance = nearest;
            best = coast;
        }
        return best;
    }

    /// <summary>
    /// Whether a country's yards are the bottleneck of its navy: the hulls it has ordered are
    /// more than a year and a half of what its slipways lay down. Such a country builds a
    /// shipyard on its coast (AiEconomicPolicy) - the same test for every country.
    /// </summary>
    public static bool YardsShort(Campaign campaign, Nation nation)
    {
        var ordered = 0;
        foreach (var fleet in campaign.Fleets)
            if (FleetRebuilding.HasWork(campaign, nation, fleet))
                ordered += fleet.HullsOrdered;
        if (ordered <= 0) return false;
        var perYear = Slipways(campaign, nation) * 365f / BuildDays(campaign, nation);
        return ordered > perYear * 1.5f;
    }

    /// <summary>The navy an AI keeps for this fleet: what it began with, scaled by the budget.</summary>
    public static int TargetHulls(Campaign campaign, Nation nation, Fleet fleet)
    {
        var defines = campaign.Defines;
        var voted = nation.MilitarySpending / MathF.Max(0.0001f, defines.BaselineMilitarySpending);
        var scale = M.Clamp(MathF.Pow(MathF.Max(0.05f, voted), defines.NavalResponse),
            defines.NavalTargetFloor, defines.NavalTargetCeiling);
        return (int)MathF.Round(fleet.Establishment * scale);
    }

    /// <summary>
    /// An AI country looks at each of its fleets once a month and orders what it is short,
    /// or cancels what it no longer wants. Nothing already afloat is ever given up.
    /// </summary>
    private static void Review(Campaign campaign)
    {
        var interval = Math.Max(1, campaign.Defines.AiNavalReviewDays);
        foreach (var fleet in campaign.Fleets)
        {
            // A fleet sunk to the last hull is rebuilt, not given up: it keeps its establishment.
            if (fleet.Establishment <= 0) continue;
            if ((campaign.ElapsedDays + fleet.Id * 7) % interval != 0) continue;
            var nation = campaign.NationById(fleet.NationId);
            if (nation is null || nation.Population <= 0) continue;
            if (!Delegation.ComputerRuns(nation, Delegation.Navy)) continue;

            AdjustOrders(campaign, nation, fleet);
        }
    }

    internal const int OrderLimit = 2000;

    // Fractions already paid for are work, not a second order. Compatible queues
    // can finish a hull between them without a new debit or a second depot bill.
    internal static void JoinWork(Fleet into, Fleet other)
    {
        if (other.HullsOrdered <= 0) return;
        into.HullOrderMode = other.HullOrderMode;
        into.HullsOrdered += other.HullsOrdered;
        into.HullProgress += other.HullProgress;
        while (into.HullProgress >= 1f && into.HullsOrdered > 0)
        {
            into.HullProgress -= 1f;
            Commission(into);
        }
        if (into.HullsOrdered == 0) ClearOrder(into);
    }

    private static void AdjustOrders(Campaign campaign, Nation nation, Fleet fleet)
    {
        var target = TargetHulls(campaign, nation, fleet);
        if (fleet.Hulls == 0)
        {
            FleetRebuilding.Order(campaign, nation, fleet, target);
            return;
        }
        var planned = fleet.Hulls + fleet.HullsOrdered;
        // An automatic standard order must not extend a paid emergency programme.
        if (planned < target && fleet.HullOrderMode == MobilisationMode.Standard)
            OrderHullsCommand.Replenish(campaign, nation, fleet, target - planned);
        else if (fleet.HullsOrdered > 0 && planned > target)
            fleet.HullsOrdered = Math.Max(0, fleet.HullsOrdered - (planned - target));
        if (fleet.HullsOrdered == 0) ClearOrder(fleet);
    }
}

/// <summary>Lay hulls down for a fleet, or with a negative count, cancel ones not yet finished.</summary>
public sealed class OrderHullsCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int FleetId { get; init; }
    public int Count { get; init; }
    public MobilisationMode Mode { get; init; } = MobilisationMode.Standard;

    // Replenishment uses exactly the admission and depot bill of a manual extension.
    // Charge only the missing hulls that still fit in this queue.
    internal static void Replenish(Campaign c, Nation n, Fleet f, int missing)
    {
        int count = Math.Min(missing, Shipbuilding.OrderLimit - f.HullsOrdered);
        if (count <= 0) return;
        new OrderHullsCommand { IssuerId = n.Id, FleetId = f.Id, Count = count, Mode = MobilisationMode.Standard }.Apply(c);
    }

    /// <summary>Why nothing was ordered, or empty when it was.</summary>
    public string Refusal { get; private set; } = "";

    private static void FinishOrder(Campaign c, Fleet fleet)
    {
        Shipbuilding.ClearOrder(fleet);
        if (fleet is { Hulls: 0, HullsLost: 0 }) c.Fleets.Remove(fleet);
    }

    private string Admission(Campaign c, Nation n, Fleet f)
    {
        if (Count < 0) return "";
        if (f.HullsOrdered > 0 && f.HullOrderMode != Mode) return Loc.Get("yards.same_mode");
        if (!FleetRebuilding.CanWork(c, n, f))
            return Loc.Get("No controlled coastal harbour available to commission a new fleet.");
        return Shipbuilding.Slipways(c, n, Mode) <= 0f
            ? Loc.Get("Your country has no naval yards. Build a shipyard on the coast first.")
            : NavalMobilisation.Refusal(n, NavalMobilisation.Cost(Mode, Count));
    }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var fleet = campaign.Fleets.Find(candidate => candidate.Id == FleetId);
        var nation = campaign.NationById(IssuerId);
        if (fleet is null || nation is null || fleet.NationId != IssuerId) { Refusal = Loc.Get("That fleet is not yours to order."); return; }
        if (Count > Math.Max(0, Shipbuilding.OrderLimit - fleet.HullsOrdered) || !Enum.IsDefined(Mode)) { Refusal = Loc.Get("Invalid naval order."); return; }
        if (Count == 0) { Refusal = Loc.Get("Nothing to order."); return; }
        Refusal = Admission(campaign, nation, fleet);
        if (Refusal.Length != 0) return;
        if (Count > 0)
        {
            var bill = StrategicStockpiles.HullMaterialBill(Count, Mode, campaign);
            StrategicStockpiles.ConsumeBill(campaign, nation, bill);
            nation.Stability -= NavalMobilisation.Cost(Mode, Count);
            fleet.HullOrderMode = Mode;
        }
        fleet.HullsOrdered = Math.Max(0, fleet.HullsOrdered + Count);
        if (fleet.HullsOrdered == 0) FinishOrder(campaign, fleet);
        campaign.MarkStrategicChange();
    }
}

/// <summary>Commission a brand-new squadron in any controlled coastal harbour.</summary>
public sealed class CommissionNewFleetCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int ProvinceId { get; init; }
    public int Hulls { get; init; } = 5;
    public MobilisationMode Mode { get; init; } = MobilisationMode.RapidCallUp;
    public string CustomName { get; init; } = "";
    private bool ValidOrder => Hulls is >= 1 and <= Shipbuilding.OrderLimit && Enum.IsDefined(Mode);
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        Refusal = "";
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        if (nation is null || !ValidOrder)
        {
            Refusal = Loc.Get("Invalid naval order.");
            return;
        }
        var quote = FleetQuote.For(campaign, nation, this);
        Refusal = quote.Refusal(nation);
        if (Refusal.Length != 0) return;
        var portProvince = quote.Harbour;
        if (!SeaLanes.TryHarbourPoint(campaign.ProvinceMap, portProvince, out var lat, out var lon))
        {
            Refusal = Loc.Get("No controlled coastal harbour available to commission a new fleet.");
            return;
        }
        if (!YardSettlement.Pay(nation, quote.Advance))
        {
            Refusal = quote.Refusal(nation);
            return;
        }
        StrategicStockpiles.ConsumeBill(campaign, nation, StrategicStockpiles.HullMaterialBill(Hulls, Mode, campaign));
        nation.Stability -= quote.StabilityCost;

        var nextId = campaign.Fleets.Count == 0 ? 1 : campaign.Fleets.Max(f => f.Id) + 1;
        var countOwned = campaign.Fleets.Count(f => f.NationId == nation.Id) + 1;
        var fleet = new Fleet
        {
            Id = nextId,
            NationId = nation.Id,
            Name = string.IsNullOrWhiteSpace(CustomName) ? $"{countOwned}. {nation.Tag} Squadron" : CustomName.Trim(),
            Hulls = quote.Ready,
            HullsOrdered = quote.Ordered,
            HullOrderMode = quote.Ordered == 0 ? MobilisationMode.Standard : Mode,
            Establishment = Hulls,
            HomeProvinceId = portProvince,
            BerthProvinceId = quote.InitialBerth,
            HomeLatitude = lat,
            HomeLongitude = lon,
            Latitude = lat,
            Longitude = lon,
            Strength = 0.85f,
            Organisation = 0.70f,
            Supply = 0.90f,
            Readiness = 0.85f,
            Mission = FleetMission.Anchored
        };
        campaign.Fleets.Add(fleet);
        nation.CharteredHulls = quote.Charter.After;
        campaign.Caches.ShipbuildingSlipways.Day = -1;
        campaign.MarkStrategicChange();
    }
}
