using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Names and a regional production preview for the active market.
/// Identifiers, orders and installed buildings survive a change of era.</summary>
public static class BuildingEraPresentation
{
    // At the midpoint the new method predominates. A bookmark already in
    // this period starts fully open. No year checks or per-building timers.
    private static string Period(LateModernEra era) => era?.Continuous != true ? null : era.Id switch
    {
        "confessional" or "absolutism" or "revolutions" => "hand",
        "industrial" => era.Transition < .5f ? "hand" : "steam",
        "imperialism" or "total_war" => "steam",
        "cold_war" when era.Transition < .5f => "steam",
        _ => null
    };

    public static BuildingDefinition Definition(Campaign c, BuildingKind kind) =>
        ForPeriod(kind, Period(c?.HistoricalEra));

    private static BuildingDefinition ForPeriod(BuildingKind kind, string period)
    {
        var def = BuildingCatalog.Get(kind);
        if (period is null || !BuildingCatalog.HasStockText(kind, def)) return def;
        var prefix = "works." + period + "." + BuildingCatalog.IdOf(kind);
        var name = prefix + ".name";
        var description = prefix + ".text";
        return Loc.Has(name) && Loc.Has(description) ? def with { Name = name, Description = description } : def;
    }

    public static string Transition(Campaign c, BuildingKind kind)
    {
        if (c?.HistoricalEra is not { Continuous: true, Transition: < 1f } era) return "";
        if (era.Id is not ("industrial" or "cold_war")) return "";
        var previous = ForPeriod(kind, era.Id == "industrial" ? "hand" : "steam");
        var target = ForPeriod(kind, era.Id == "industrial" ? "steam" : null);
        return target.Name == previous.Name ? "" :
            Loc.Format("works.transition", Loc.Get(target.Name), Fmt.Percent(era.Transition));
    }

    // The effect of one installed yard in this region. A mod may change the
    // number of slipways, the inland share or the requirement for water itself.
    internal static (string Amount, string Output, string Brief, string Detail) ShipyardPreview(
        Campaign c, ScenarioState state, BuildingKind kind)
    {
        if (kind != BuildingKind.Shipyard || c is null || state is null) return ("", "", "", "");
        static string Signed(float number) => Fmt.Number(number, "+0.####;-0.####;0");
        var full = c.Defines.SlipwaysPerShipyard;
        var needsWater = Waterfront.NeedsWater(kind);
        var access = needsWater ? Waterfront.OfRegion(c, state) : WaterAccess.Sea;
        if (access == WaterAccess.None)
        {
            var dry = Loc.Get("works.yard.dry");
            return ("", "", dry, dry);
        }
        var share = Waterfront.Yield(c, access);
        var amount = Signed(full * share);
        var output = Loc.Format("works.yard.slips", amount);
        if (!needsWater) return (amount, output, output, output);
        return access == WaterAccess.Inland
            ? (amount, output, Loc.Format("works.yard.inland", output, Signed(full)),
                Loc.Format("works.yard.inland_note", output, Fmt.Percent(share), Signed(full)))
            : (amount, output, Loc.Format("works.yard.ocean", output),
                Loc.Format("works.yard.ocean_note", output, Signed(full * Waterfront.Yield(c, WaterAccess.Inland))));
    }

    public static string GoodName(Campaign c, Commodity good)
    {
        var raw = CommodityCatalog.Get(good).Name;
        if (Period(c?.HistoricalEra) == "hand" && (good, raw) is
            (Commodity.Energy, "Energy") or (Commodity.ConsumerGoods, "Consumer goods") or
            (Commodity.IndustrialMaterials, "Industrial materials") or (Commodity.Coal, "Coal") or
            (Commodity.Machinery, "Machinery"))
            return Loc.GetOr("works.hand.good." + CommodityCatalog.IdOf(good), Loc.Get(raw));
        return Loc.Get(raw);
    }

    public static float Marginal(Campaign c, Nation nation, ScenarioState state, BuildingKind kind, float factor,
        List<(Commodity Good, float Amount)> makes, List<(Commodity Good, float Amount)> uses,
        List<Commodity> needs) => Marginal(c, nation, state, kind, factor, makes, uses, needs, out _);

    internal static float Marginal(Campaign c, Nation nation, ScenarioState state, BuildingKind kind, float factor,
        List<(Commodity Good, float Amount)> makes, List<(Commodity Good, float Amount)> uses,
        List<Commodity> needs, out float weeklyInputs)
    {
        var gross = ProductionChains.Marginal(nation, state, kind, factor, makes, uses, needs, unfiltered: true, secondary: ProductionChains.Secondary(c), preview: c);
        if (c?.HistoricalEra is { Continuous: true } era && nation is not null && state is not null)
            gross = HistoricalMarkets.Project(era, nation, gross, makes, uses, needs, unfiltered: true);

        // Price the current era's basket before rounding the card's quantities.
        // For example, a small industrial diamond order can still be expensive.
        weeklyInputs = 0f;
        foreach (var (good, amount) in uses)
            if (amount > 0f && nation.Market.TryGetValue(good, out var quote))
                weeklyInputs += amount * MathF.Max(0f, quote.Price);

        makes.RemoveAll(item => item.Amount <= 0.005f);
        uses.RemoveAll(item => item.Amount <= 0.005f);
        makes.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        uses.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        for (int i = needs.Count - 1; i >= 0; i--)
            foreach (var item in uses)
                if (item.Good == needs[i]) { needs.RemoveAt(i); break; }
        return MathF.Max(0f, gross);
    }

    public readonly record struct JobPreview(long Installed, long Added, long? Filled, long? Unemployed);

    // Allocate today's employed residents across the enlarged set of shifts.
    // Filled posts can include transfers. They are not a forecast of net hiring.
    public static JobPreview PreviewJobs(Campaign c, Nation nation, ScenarioState state, BuildingKind kind)
    {
        var added = Jobs(c, nation, state, kind);
        var installed = InstalledJobs(c, nation, state, kind);
        if (added <= 0 || state is null || !MarketSystem.HasHouseholdJobs(c, state))
            return new(installed, added, null, null);

        var staff = MarketSystem.StaffRegion(c, state, kind, nation);
        var coverage = kind is BuildingKind.University or BuildingKind.Hospital
            ? staff.ServiceCoverage : staff.PlantCoverage;
        var filled = (long)Math.Round(added * (double)coverage);
        return new(installed, added, Math.Clamp(filled, 0, added), Unemployed(staff));
    }

    internal static long Unemployed(MarketSystem.RegionStaffing staff) =>
        (long)MathF.Round(MathF.Max(0f, staff.Labour - staff.Employed) * 1_000_000f);

    public static long Jobs(Campaign c, Nation nation, ScenarioState state, BuildingKind kind) =>
        (long)MathF.Round(MarketSystem.DirectJobs(c, nation, state, kind, additional: true) * 1_000_000f);

    public static long InstalledJobs(Campaign c, Nation nation, ScenarioState state, BuildingKind kind) =>
        (long)MathF.Round(MarketSystem.DirectJobs(c, nation, state, kind, additional: false) * 1_000_000f);
}
