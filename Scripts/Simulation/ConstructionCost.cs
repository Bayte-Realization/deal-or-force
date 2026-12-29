using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // A positive share opens local co-financing of a country's first civilian plant.
    public float FirstIndustryGdpShare { get; set; }
    public float FirstIndustryMinimumShare { get; set; } = .25f;

    /// <summary>
    /// Whether a building costs what building costs in that country (ConstructionCost). Off,
    /// every catalogue price is the same number of billions everywhere, as it was before.
    /// </summary>
    public bool ConstructionPriceLevelEnabled { get; set; } = true;
    /// <summary>The cheapest and dearest a country's price level can make a building, against the world's.</summary>
    public float ConstructionPriceFloor { get; set; } = 0.25f;
    public float ConstructionPriceCeiling { get; set; } = 4f;

    /// <summary>
    /// The weekly output (Nation.GrossOutput) one economy's worth of building is sized for. A
    /// country this size runs the catalogue's project limits; one ten times larger runs ten times
    /// as many, up to ConstructionSizeCap.
    /// </summary>
    public float ConstructionReferenceOutput { get; set; } = 12f;
    public float ConstructionSizeCap { get; set; } = 12f;

    /// <summary>
    /// Whether every open site works each day (true) or only a country's oldest one, the queue
    /// the construction system ran until 28 October 2026.
    /// </summary>
    public bool ConstructionSitesInParallel { get; set; } = true;


    /// <summary>
    /// The fastest a country's construction capacity can make its sites work, as days of work
    /// done per calendar day (ConstructionCost.Pace). 1.5 means a country with all the capacity in
    /// the world finishes a 240-day factory in 160 days, and never sooner. 1 turns the bonus off
    /// and gives back the rule before 1 November 2026, when capacity above one did nothing.
    /// </summary>
    public float ConstructionPaceCeiling { get; set; } = 1.5f;

    /// <summary>
    /// How much capacity above one buys half of the way to ConstructionPaceCeiling. At 1, a country
    /// with capacity 2 builds at 1.25 days a day, one with capacity 3 at about 1.33: every point of
    /// capacity is worth less than the one before it, so the stat stays worth having without ever
    /// letting a country with a long building history pour concrete at three times the speed.
    /// </summary>
    public float ConstructionPaceHalfway { get; set; } = 1f;
}

/// <summary>
/// What a building costs in a country, and how much building a country can run at once.
///
/// A catalogue price was the same number of billions in Delhi as in Milan, and every country,
/// China or Italy, ran the same four projects at a time. Together those made a small rich country
/// the fastest-growing economy on earth: a factory makes the same goods in both, but Italy pays a
/// smaller share of its GDP for it and, with a twentieth of China's industry, its four projects a
/// year are a fifth of everything it has, where China's are a rounding error. Over ten years Italy's
/// real output grew by half and China's by a twentieth.
///
/// Now a building is priced at the country's price level - its GDP per unit of real output against
/// the world's, so labour and land cost what they cost there - and a country runs projects in
/// proportion to the size of its economy. A share of GDP spent on building buys the same share of
/// new capacity anywhere; how fast a country grows is decided by how much it chooses to spend.
/// </summary>
public static class ConstructionCost
{
    private sealed class Frame
    {
        internal int Day = int.MinValue;
        internal float WorldScale = 1f;
    }
    private static readonly ConditionalWeakTable<Campaign, Frame> Frames = new();

    private static bool MissingOutput(Nation nation) =>
        nation.GrossOutput <= 0f || nation.Gdp <= 0f;

    /// <summary>The world's GDP per unit of weekly output, annualised, read once a day.</summary>
    private static float WorldScale(Campaign campaign)
    {
        var frame = Frames.GetOrCreateValue(campaign);
        if (frame.Day == campaign.ElapsedDays) return frame.WorldScale;
        frame.Day = campaign.ElapsedDays;
        double gdp = 0, output = 0;
        foreach (var nation in campaign.Nations)
        {
            if (nation.Population <= 0 || MissingOutput(nation)) continue;
            gdp += nation.Gdp;
            output += nation.GrossOutput * 52d;
        }
        frame.WorldScale = output > 0 ? (float)(gdp / output) : 1f;
        return frame.WorldScale;
    }

    /// <summary>How dear building is in this country against the world: 1 is the world's average.</summary>
    public static float PriceLevel(Campaign campaign, Nation nation)
    {
        if (campaign?.Defines is not { ConstructionPriceLevelEnabled: true } defines || nation is null) return 1f;
        if (MissingOutput(nation)) return 1f;
        var world = WorldScale(campaign);
        if (world <= 0f || !float.IsFinite(world)) return 1f;
        var own = nation.Gdp / (nation.GrossOutput * 52f);
        var level = own / world;
        if (!float.IsFinite(level)) return 1f;
        return M.Clamp(level, defines.ConstructionPriceFloor, MathF.Max(defines.ConstructionPriceFloor, defines.ConstructionPriceCeiling));
    }

    /// <summary>
    /// What this building costs this country now: catalogue price, the world's construction price
    /// scale (ConstructionCostScale), price level, modifiers.
    /// </summary>
    public static float Of(Campaign campaign, Nation nation, BuildingKind kind) =>
        Of(campaign, nation, null, kind);

    /// <summary>
    /// State-aware construction price factoring regional wage/development tier, historical era scale,
    /// and over-stacking congestion on top of <see cref="Of(Campaign, Nation, BuildingKind)"/>.
    /// </summary>
    public static float Of(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind) =>
        Quote(campaign, nation, state, kind).Cost;

    public readonly record struct SitePrice(float Standard, float Cost)
    {
        public float LevelSize { get; init; } = 1f;
        public float LocalContribution => Standard - Cost;
        public float Total(int sites) => sites <= 0 ? 0f : Cost + Standard * (sites - 1);

        public int Admitted(int slots, float treasury)
        {
            if (slots <= 0 || treasury < MathF.Min(.05f, Cost)) return 0;
            return treasury < MathF.Min(.05f, Standard) ? 1 : slots;
        }
    }

    public static SitePrice Quote(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind)
    {
        var size = CivilianSites.OrderSize(campaign, nation, state, kind);
        var standard = Price(campaign, nation, state, kind, countDelta: 0) * size;
        var domestic = state is null || state.NationMapIndex == nation?.MapIndex;
        var cost = kind == BuildingKind.CivilianIndustry && domestic
            ? PublicCost(campaign, nation, standard, removing: false)
            : standard;
        return new SitePrice(standard, cost) { LevelSize = size };
    }

    // The demolition command refunds the site at its replacement price after
    // removal. Project the lower congestion charge without touching the map.
    public static float DemolitionProceeds(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind)
    {
        if (state is null || state.Buildings.GetValueOrDefault(kind) <= 0) return 0f;
        var replacement = Price(campaign, nation, state, kind, countDelta: -1);
        if (kind != BuildingKind.CivilianIndustry) return replacement * campaign.Defines.DemolitionRefund;

        var standard = CivilianSites.DemolitionBasis(state, replacement);
        var basis = PublicCost(campaign, nation, standard, removing: true);
        var refund = basis * campaign.Defines.DemolitionRefund;
        if (nation is null || !(state.CivilianWorkshopUnits > 0f)) return refund;
        return CreditableRefund(nation.Treasury, refund);
    }

    private static float CreditableRefund(float balance, float refund)
    {
        if (!(refund > 0f)) return refund;
        // A conqueror's treasury can have a coarser currency step than the
        // workshop's entire scrap value. Quote exactly what can be credited
        // without ever rounding above the price cap.
        float after = balance + refund;
        if ((double)after - balance > refund) after = MathF.BitDecrement(after);
        return MathF.Max(0f, after - balance);
    }

    private static float PublicCost(Campaign campaign, Nation nation, float price, bool removing)
    {
        if (campaign?.Defines is not { FirstIndustryGdpShare: > 0 } rules) return price;
        if (nation is not { Population: > 0, Gdp: > 0, FirstWorkshopCompleted: false }) return price;

        var target = nation.Gdp * rules.FirstIndustryGdpShare;
        if (!float.IsFinite(target) || target >= price) return price;
        var floor = MathF.Max(rules.FirstIndustryMinimumShare, rules.DemolitionRefund);
        if (floor is not (> 0f and < 1f)) return price;
        if (HasOtherPlant(campaign, nation, removing)) return price;
        return MathF.Max(price * floor, target);
    }

    // An order claims the first-plant contribution immediately. Demolition
    // excludes the plant being removed and ignores every pending order.
    private static bool HasOtherPlant(Campaign campaign, Nation nation, bool removing)
    {
        var standing = CivilianIndustry(campaign, nation);
        if (removing) return standing > 1;
        return standing > 0 || AlreadyOrdered(campaign, nation);
    }

    private static bool AlreadyOrdered(Campaign campaign, Nation nation)
    {
        foreach (var site in campaign.Construction)
            if (site.NationId == nation.Id && site.Building == BuildingKind.CivilianIndustry) return true;
        return false;
    }

    private static float Price(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind, int countDelta) =>
        BuildingCatalog.Get(kind).Cost * CostScale(campaign) * LocalPrice(campaign, nation) *
        (nation is null ? 1f : NationalModifiers.Factor(nation, "construction_cost")) *
        EconomyValueAdded.EraCostScale(campaign) *
        EconomyValueAdded.RegionalDevelopmentCostFactor(campaign, nation, state, kind, countDelta);

    // PriceLevel is relative to the world, so a change in the currency unit
    // cancels out of it. Restore the common unit once. Multiplying by the
    // country's OutputScale here would count local purchasing power twice.
    private static float LocalPrice(Campaign campaign, Nation nation)
    {
        float relative = PriceLevel(campaign, nation);
        if (campaign?.Defines is not { AdaptiveBuildingScaleEnabled: true } ||
            !HistoricalMarkets.UsesHistoricalUnits(campaign)) return relative;
        float unit = WorldScale(campaign);
        return unit > 0f && float.IsFinite(unit) ? relative * unit : relative;
    }

    /// <summary>The catalogue price scale (ConstructionCostScale), 1 when unset or not a positive number.</summary>
    public static float CostScale(Campaign campaign)
    {
        var scale = campaign?.Defines?.ConstructionCostScale ?? 1f;
        return float.IsFinite(scale) && scale > 0f ? scale : 1f;
    }

    /// <summary>
    /// The days of work a new site of this kind is contracted for in this country: the catalogue
    /// time, scaled by ConstructionTimeScale and shortened by the construction_speed modifier. What
    /// QueueConstructionCommand writes on the site, what the AI's fiscal check prices, and what
    /// ExpectedDays divides by the pace - one rule, so the number on the list is the number built.
    /// </summary>
    public static int WorkDays(Campaign campaign, Nation nation, BuildingKind kind)
    {
        var definition = BuildingCatalog.Get(kind);
        var speed = nation is null ? 1f : NationalModifiers.Factor(nation, "construction_speed");
        if (!float.IsFinite(speed) || speed <= 0f) speed = 1f;
        var scale = campaign?.Defines?.ConstructionTimeScale ?? 1f;
        if (!float.IsFinite(scale) || scale <= 0f) scale = 1f;
        return Math.Max(1, (int)MathF.Round(definition.Days * scale / speed));
    }

    /// <summary>
    /// What one new site of this kind will draw from the treasury a week at this country's pace:
    /// its price over its work days, times the days of work it does a day, times seven. The figure
    /// the build list puts beside the price, so a player sees the weekly bill before queuing.
    /// </summary>
    public static float WeeklyPayment(Campaign campaign, Nation nation, BuildingKind kind) =>
        Of(campaign, nation, kind) / WorkDays(campaign, nation, kind) * Pace(campaign, nation) * 7f;

    public static float WeeklyPayment(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind) =>
        Of(campaign, nation, state, kind) / WorkDays(campaign, nation, kind) * Pace(campaign, nation) * 7f;

    /// <summary>How many economies of the reference size this one is, at least 1.</summary>
    public static float Size(Campaign campaign, Nation nation)
    {
        if (campaign?.Defines is not { ConstructionPriceLevelEnabled: true } defines || nation is null) return 1f;
        var size = nation.GrossOutput / MathF.Max(0.01f, defines.ConstructionReferenceOutput);
        return float.IsFinite(size) ? M.Clamp(size, 1f, MathF.Max(1f, defines.ConstructionSizeCap)) : 1f;
    }

    /// <summary>
    /// How many of a country's open sites work each day: ConstructionSitesBase, plus one for every
    /// so many civilian factories it has standing (ConstructionSitesPerCivilianIndustry), never more
    /// than ConstructionSitesMax. The civilian factories are the country's contractors - the cement,
    /// the cranes, the firms that bid for public works - as civilian factories are construction
    /// capacity in Hearts of Iron: a country builds as much at once as its industry can carry.
    ///
    /// Until 15 November 2026 this was the size of the economy times 0.7, rounded, which gave one
    /// site to every economy under 17 units of weekly output: Italy, France, Germany and Poland built
    /// one thing at a time and seventy per cent of the world's open sites stood in line. Every country
    /// is counted by the same rule; who plays it does not enter.
    /// </summary>
    public static int WorkingSites(Campaign campaign, Nation nation)
    {
        if (campaign?.Defines is not { ConstructionSitesInParallel: true } defines || nation is null) return 1;
        var perFactory = float.IsFinite(defines.ConstructionSitesPerCivilianIndustry) ? MathF.Max(0f, defines.ConstructionSitesPerCivilianIndustry) : 0f;
        var sites = (float.IsFinite(defines.ConstructionSitesBase) ? defines.ConstructionSitesBase : 1f) +
                    CivilianSites.Contractors(campaign, nation) * perFactory;
        var ceiling = Math.Max(1, defines.ConstructionSitesMax);
        return Math.Clamp((int)MathF.Floor(sites + 0.0001f), 1, ceiling);
    }

    /// <summary>The civilian factories standing in a country's own regions.</summary>
    public static int CivilianIndustry(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return 0;
        var total = 0;
        foreach (var state in campaign.StatesOf(nation))
            total += state.Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry);
        return total;
    }

    /// <summary>A per-country project limit, scaled to the size of the economy.</summary>
    public static int Limit(Campaign campaign, Nation nation, int perEconomy) =>
        Math.Max(perEconomy, (int)MathF.Round(perEconomy * Size(campaign, nation)));

    /// <summary>
    /// How many days of work each of a country's working sites does in one calendar day, and so
    /// also how many days' worth of its price the treasury pays for each site that day.
    ///
    /// Construction capacity is the country's builders: the cranes, contractors and crews every
    /// finished building adds a little to (BuildingDefinition.CapacityGain) and wear, war and
    /// demolition take away. Until 1 November 2026 it only scaled the daily payment, and a site's
    /// work clock still counted one day a day - so above one it paid the bill sooner and finished
    /// on the same date, which made the stat every building raised do nothing for most of the
    /// world. Now it is the speed of the work itself:
    ///
    ///   - below one, a site works that fraction of a day each day, never less than a quarter
    ///     (a country that has lost its builders still builds, slowly);
    ///   - at one, a day a day - the catalogue's build time;
    ///   - above one, faster, with diminishing returns towards ConstructionPaceCeiling: the first
    ///     point above one buys ConstructionPaceHalfway's half of the way there, the next a third
    ///     of what is left, and so on.
    ///
    /// The money follows the work: a site that works 1.25 days a day is paid 1.25 days of its price
    /// a day, so faster building costs exactly the same in total, only sooner. Every country runs on
    /// the same curve; nothing here asks who is playing it.
    /// </summary>
    public static float Pace(Defines defines, float capacity)
    {
        if (!float.IsFinite(capacity)) return 1f;
        if (capacity <= 1f) return MathF.Max(0.25f, capacity);
        var ceiling = MathF.Max(1f, defines?.ConstructionPaceCeiling ?? 1f);
        var halfway = MathF.Max(0.01f, defines?.ConstructionPaceHalfway ?? 1f);
        var above = capacity - 1f;
        return 1f + (ceiling - 1f) * above / (above + halfway);
    }

    /// <summary>The pace this country's sites work at today (Pace of its construction capacity).</summary>
    public static float Pace(Campaign campaign, Nation nation) =>
        nation is null ? 1f : Pace(campaign?.Defines, nation.ConstructionCapacity);

    /// <summary>
    /// The calendar days a new building of this kind would take this country at today's pace: its
    /// work days (WorkDays, as a queued site is contracted), divided by Pace. What the build list says, so the number a
    /// player reads is the number the site will actually take while capacity stays where it is.
    /// </summary>
    public static int ExpectedDays(Campaign campaign, Nation nation, BuildingKind kind) =>
        Math.Max(1, (int)MathF.Ceiling(WorkDays(campaign, nation, kind) / Pace(campaign, nation) - 0.001f));
}
