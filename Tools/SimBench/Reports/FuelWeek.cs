// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Compare methods and interrupt each input on a disposable copy
/// of the same production week. The main campaign never sees the trial orders.</summary>
internal static class FuelWeek
{
    private const BuildingKind Plant = BuildingKind.PowerPlant;
    private readonly record struct Result(float Demand, float Power, double Base, double Households, double Extra,
        double Returned, double Uranium, double Energy, double Chemicals, float Response);

    [SimBenchReport("--fuel-week", SimBenchPhase.PostOpening, Order = 9431,
        Description = "K02/K04: compare a permitted switch and four interruptions after the requested day.")]
    public static int Run(SimBenchContext ctx)
    {
        if (!CommodityCatalog.TryParse("NuclearFuel", out var fuel) || ctx.Has("--fuel-control") || ctx.Has("--fuel-trace"))
            return 2;
        int code = FuelSeries.Advance(ctx, null);
        if (code != 0) return code;
        var source = ctx.Campaign;
        ulong before = CampaignFingerprint.Of(source);
        var rng = source.Random.State;
        var bytes = SaveSystem.ExportNetworkSnapshot(source, "supply");
        var copy = SaveSystem.ImportNetworkSnapshot(bytes, "supply").Campaign;
        if (CampaignFingerprint.Of(copy) != before || copy.Random.State != rng)
            throw new InvalidDataException("The selected week did not survive the round trip.");
        Compare(copy, fuel);
        if (CampaignFingerprint.Of(source) != before || source.Random.State != rng)
            throw new InvalidDataException("An isolated trial changed the campaign.");
        return 0;
    }

    private static void Compare(Campaign c, Commodity fuel)
    {
        var baseline = ProductionMethods.DefaultFor(Plant);
        var grid = ProductionMethods.Find("pm_power_clean_grid");
        var pair = c.Nations.Where(n => !n.Landless && n.RetiredDay < 0 && n.Population > 0 &&
                ProductionMethods.CanUse(c, n, grid, out _) && ProductionMethods.CanUse(c, n, baseline, out _))
            .SelectMany(n => c.StatesOf(n).ToArray().Select(s => (Owner: n, Site: s)))
            .Where(x => x.Site.Buildings.GetValueOrDefault(Plant) > 0 &&
                x.Site.ResourceDeposits.GetValueOrDefault(fuel) <= 0f &&
                HeldRegions.WorkedAt(c, x.Owner, x.Site) == 1f && WarDamage.OutputFactor(c, x.Owner, x.Site) == 1f)
            .OrderByDescending(x => x.Site.Buildings[Plant]).ThenBy(x => x.Site.MapIndex).First();
        var n = pair.Owner;
        var site = pair.Site;
        var observer = new ProductionChains.FuelInspection(c, fuel);
        Console.WriteLine($"SUPPLY_SITE seed={c.Seed} day={c.ElapsedDays} tag={n.Tag} state={site.MapIndex} levels={site.Buildings[Plant]}");
        Result Sample(string name)
        {
            foreach (var q in n.Market.Values) q.Production = q.Demand = 0;
            ProductionChains.RunRegion(n, site, 1, null, null, c.Defines);
            observer.Observe(c, n, new[] { site }, 1f);
            var data = observer.Read(n, c.ElapsedDays);
            var r = new Result(data.Order, n.Market[Commodity.Energy].Production, data.Plants, data.People,
                data.Methods, data.Recovered, data.OreBill, data.PowerBill, data.ChemicalBill, data.PriceFactor);
            Match(r.Base + r.Households + r.Extra, r.Demand);
            Match(r.Returned, data.Output);
            Console.WriteLine(FormattableString.Invariant(
                $"SUPPLY_CASE name={name} order={r.Demand:R} regular={r.Base:R} people={r.Households:R} extra={r.Extra:R} recovered={r.Returned:R} power={r.Power:R} uranium={r.Uranium:R} energy={r.Energy:R} chemicals={r.Chemicals:R} response={r.Response:R}"));
            return r;
        }

        void Set(ProductionMethodDefinition method)
        {
            new SetProductionMethodCommand { IssuerId = n.Id, BuildingId = BuildingCatalog.IdOf(Plant), MethodId = method.Id }.Apply(c);
            if (ProductionMethods.ActiveFor(n, Plant)?.Id != method.Id)
                throw new InvalidDataException("The method command was refused.");
        }

        Set(baseline);
        var start = Sample("baseline");
        Set(grid);
        var clean = Sample("grid");
        Set(baseline);
        var back = Sample("back");
        if (start != back || start.Extra != 0 || clean.Base <= start.Base || start.Households != clean.Households)
            throw new InvalidDataException("The method did not restore its bill or changed household demand.");
        // A mod may deliberately require a fixed delivery on top of the output bill.
        Match(clean.Extra, site.Buildings[Plant] * grid.ExtraInputs.Where(t => t.Good == fuel).Sum(t => t.PerBuilding));

        var inputs = new[] { Commodity.Uranium, Commodity.Chemicals, Commodity.Energy, fuel };
        foreach (var good in inputs) n.Market[good].Satisfaction = 1;
        n.Market[fuel].Outlet = c.Defines.SupplyResponseMaximum;
        var full = Sample("all");
        Match(full.Response, c.Defines.SupplyResponseMaximum);
        if (full.Returned <= 0 || full.Returned >= full.Base || full.Uranium <= 0 || full.Energy <= 0 || full.Chemicals <= 0)
            throw new InvalidDataException("Maximum recycling needs a positive bill and a net fuel input.");
        foreach (var good in inputs)
        {
            n.Market[good].Satisfaction = 0;
            var cut = Sample("without_" + CommodityCatalog.IdOf(good));
            if (cut.Returned != 0) throw new InvalidDataException("Recovered output survived a cut to " + good);
            n.Market[good].Satisfaction = 1;
        }
        if (Sample("restored") != full) throw new InvalidDataException("Restoring supplies did not restore the output.");
    }

    private static void Match(double a, double b)
    {
        if (!double.IsFinite(a - b) || Math.Abs(a - b) > .00001 * Math.Max(1, Math.Abs(a)))
            throw new InvalidDataException($"Production mismatch: {a:R} vs {b:R}");
    }
}
