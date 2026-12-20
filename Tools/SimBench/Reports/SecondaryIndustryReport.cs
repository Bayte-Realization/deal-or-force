using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class SecondaryIndustryReport
{
    [SimBenchReport("--secondary-industry", SimBenchPhase.PostOpening, Order = 9381,
        Description = "Check bills, supply and AI roles for secondary production in the 2024 catalogue")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var n = c.NationByTag("DEU");
        if (n is null) return 2;
        var state = c.StatesOf(n).OrderByDescending(s => s.Population).First(s => !LakeRegions.IsWaterState(s));
        var prior = ProductionChains.Defines;
        var quotes = n.Market.Values.Select(q => (q, q.Satisfaction, q.Outlet, q.Price)).ToArray();
        var makes = new List<(Commodity Good, float Amount)>();
        var uses = new List<(Commodity Good, float Amount)>();
        var needs = new List<Commodity>();
        var active = new List<Commodity>();
        var products = new List<Commodity>();
        int failures = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine((ok ? "[ ok ] " : "[FAIL] ") + label);
            if (!ok) failures++;
        }
        Commodity Good(string id) => CommodityCatalog.TryParse(id, out var good) ? good : throw new Exception(id);
        void Inspect(string plant, string product, string main, string input, bool reclaim)
        {
            if (!BuildingCatalog.TryParse(plant, out var kind)) throw new Exception(plant);
            var good = Good(product);
            var feed = Good(input);
            var item = $"{plant} / {product}";
            ProductionChains.RolesOf(kind, products, needs);
            ProductionChains.RolesOf(kind, active, needs, primaryOnly: true);
            Check(products.Contains(good) && !active.Contains(good) && active.Contains(Good(main)),
                $"{item} appears on the plant but does not change its specialty");
            float Yield()
            {
                ProductionChains.Marginal(n, state, kind, 1f, makes, uses, needs, unfiltered: true);
                return makes.Where(x => x.Good == good).Sum(x => x.Amount);
            }
            var full = Yield();
            Check(full > 0 && uses.Exists(x => x.Good == feed && x.Amount > 0),
                $"{item} needs a paid input");
            var stock = n.Market[feed];
            stock.Satisfaction = 0;
            Check(Yield() == 0, $"{item} stops without {input}");
            stock.Satisfaction = 1;
            if (!reclaim) return;

            var demand = uses.Where(x => x.Good == good).Sum(x => x.Amount);
            Check(full < demand, $"{item} cannot sustain its own input at maximum output");
            var quote = n.Market[good];
            quote.Satisfaction = 0;
            Check(Yield() == 0, $"{item} returns nothing after a complete shortage");
            quote.Satisfaction = .5f;
            Check(MathF.Abs(Yield() - full * .5f) <= full * .0001f, $"{item} returns half after a half shipment");
            quote.Satisfaction = 1;
        }
        try
        {
            ProductionChains.Defines = c.Defines;
            foreach (var q in n.Market.Values)
            {
                q.Satisfaction = 1;
                q.Outlet = c.Defines.SupplyResponseMaximum;
                q.Price = CommodityCatalog.Get(q.Commodity).BasePrice;
            }
            Inspect("PowerPlant", "NuclearFuel", "Energy", "Uranium", true);
            Inspect("SemiconductorFab", "ChipTools", "Semiconductors", "PrecisionComponents", true);
            Inspect("ElectronicsPlant", "ChipTools", "Electronics", "Machinery", true);
            Inspect("ChemicalPlant", "NobleGases", "Chemicals", "NaturalGas", false);
            Inspect("Smelter", "Gallium", "Steel", "Bauxite", false);
        }
        finally
        {
            foreach (var (q, sat, outlet, price) in quotes)
            {
                q.Satisfaction = sat;
                q.Outlet = outlet;
                q.Price = price;
            }
            ProductionChains.Defines = prior;
        }

        // A mod may declare a co-product without adopting the new campaign rule.
        // An override can also turn that side line into a primary product.
        const string row = "simbench_secondary_probe";
        var errors = new List<string>();
        try
        {
            bool HasTin(bool primaryOnly)
            {
                ProductionChains.RolesOf(BuildingKind.ChemicalPlant, active, needs, primaryOnly, secondary: false);
                return active.Contains(Good("Tin"));
            }
            void Override(string flag) => ProductionChains.Merge(
                "{\"" + row + "\":{\"good\":\"Tin\",\"output\":{\"ChemicalPlant\":0.3},\"byproduct\":" + flag + "}}", errors);
            Check(!HasTin(false), "probe has a distinct recipe");
            Override("true");
            Check(errors.Count == 0 && HasTin(false) && !HasTin(true), "a mod co-product works in a legacy world");
            Override("false");
            Check(errors.Count == 0 && HasTin(true), "a mod may make it primary");
            Override("1");
            Check(errors.Count != 0 && HasTin(true), "an invalid flag cannot replace the active recipe");
        }
        finally { ProductionChains.Merge("{\"" + row + "\":{\"remove\":true}}"); }

        Campaign LoadWorld(bool enabled)
        {
            c.Defines.SecondaryIndustryEnabled = enabled;
            var save = SaveSystem.CampaignSave.Capture(c, "bench");
            Check(save.SecondaryIndustryActive == (enabled ? true : (bool?)null), $"save marker for enabled={enabled}");
            var bytes = SaveSystem.ExportNetworkSnapshot(c, "bench");
            var world = SaveSystem.ImportNetworkSnapshot(bytes, "bench").Campaign;
            if (world is null || !BenchChecks.AttachMap(world)) throw new InvalidOperationException("Snapshot did not restore");
            Check(ProductionChains.Secondary(world) == enabled, $"reload keeps enabled={enabled}");
            world.IsPaused = false;
            return world;
        }
        var old = LoadWorld(false);
        var modern = LoadWorld(true);
        c.IsPaused = false;
        var signature = ProductionChains.GetCompiledSnapshot(false);
        Check(signature.Version != ProductionChains.GetCompiledSnapshot(true).Version &&
            ReferenceEquals(signature, ProductionChains.GetCompiledSnapshot(false)), "native catalogues use separate cache entries");
        for (int day = 0; day < 10; day++)
        {
            c.TickDay();
            old.TickDay();
            modern.TickDay();
        }
        Check(c.ElapsedDays == 10 && old.ElapsedDays == 10 && modern.ElapsedDays == 10,
            "each world advances through a market week");
        Check(CampaignFingerprint.Of(c) == CampaignFingerprint.Of(modern), "a loaded campaign follows an uninterrupted one");
        Check(CampaignFingerprint.Of(old) != CampaignFingerprint.Of(modern), "the legacy world keeps different market outcomes");
        return failures == 0 ? 0 : 1;
    }
}
