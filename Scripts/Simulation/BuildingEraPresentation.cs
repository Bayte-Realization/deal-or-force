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
        List<Commodity> needs)
    {
        if (c?.HistoricalEra is not { Continuous: true } era || nation is null || state is null)
            return ProductionChains.Marginal(nation, state, kind, factor, makes, uses, needs);
        // Price even tiny deltas before applying the ordinary display floor.
        var gross = ProductionChains.Marginal(nation, state, kind, factor, makes, uses, needs, unfiltered: true);
        return HistoricalMarkets.Project(era, nation, gross, makes, uses, needs);
    }

    public static long Jobs(Campaign c, Nation nation, ScenarioState state, BuildingKind kind) =>
        (long)MathF.Round(MathF.Max(0f, EconomyValueAdded.AdaptiveStaffingJobs(
            c, nation, state, BuildingCatalog.Get(kind).Jobs)) * 1_000_000f);
}
