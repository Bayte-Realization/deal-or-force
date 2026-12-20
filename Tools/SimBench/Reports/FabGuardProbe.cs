using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class FabGuardProbe
{
    [SimBenchReport("--fab-costs", SimBenchPhase.PostOpening, Order = 9377,
        Description = "Check optional factory investment rules on an isolated market")]
    public static int Run(SimBenchContext ctx)
    {
        const string id = "SemiconductorFab";
        if (!BuildingCatalog.TryParse(id, out var factory))
        {
            Console.Error.WriteLine("The fixture needs the base semiconductor foundry.");
            return 2;
        }
        var original = BuildingCatalog.Get(factory);
        bool Set(bool flag) => BuildingCatalog.Declare(id, null, null, null, null, null,
            needsWater: null, jobs: null, aiCheckInputCosts: flag);
        int failures = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine((ok ? "[ ok ] " : "[FAIL] ") + label);
            if (!ok) failures++;
        }
        try
        {
            Check(Set(true) && BuildingCatalog.Get(factory).AiCheckInputCosts, "a mod can opt in");
            Check(BuildingCatalog.Declare(id, null, null, null, null, null) &&
                BuildingCatalog.Get(factory).AiCheckInputCosts, "a partial declaration preserves true");
            Check(Set(false) && !BuildingCatalog.Get(factory).AiCheckInputCosts, "explicit false overrides true");
            Check(BuildingCatalog.Override(factory, null, null, null, null, null) &&
                !BuildingCatalog.Get(factory).AiCheckInputCosts, "a partial override preserves false");
            Check(Set(true), "the cost check is active for this fixture");

            var c = ctx.Campaign;
            var nation = c.NationByTag("DEU");
            if (nation is null || !CommodityCatalog.TryParse("Semiconductors", out var ordinary) ||
                !CommodityCatalog.TryParse("AdvancedChips", out var leading) ||
                !CommodityCatalog.TryParse("Silica", out var silica))
            {
                Console.Error.WriteLine("Use the unmodified 2024 roster and goods for --fab-costs.");
                return 2;
            }
            var states = c.StatesOf(nation);
            var site = states.OrderByDescending(s => s.Population).First(s => !LakeRegions.IsWaterState(s));
            // Synthetic orders for this standalone probe only. Keep the world
            // glut guard from masking the choice between two potential plants.
            foreach (var country in c.Nations)
                if (country.Market.TryGetValue(ordinary, out var q)) q.Production = 0f;
            foreach (var q in nation.Market.Values)
            {
                q.Demand = q.Production = q.Imports = q.Exports = q.Drawn = 0f;
                q.Satisfaction = 1f;
                q.Price = CommodityCatalog.Get(q.Commodity).BasePrice;
            }
            var chips = nation.Market[ordinary];
            var other = nation.Market[leading];
            var glass = nation.Market[silica];
            chips.Demand = .051f;
            chips.Satisfaction = .5f;
            glass.Demand = .01f;
            bool Viable() => AiBuilder.CoversScarceInputs(c, nation, site, factory);
            bool Chosen() => AiBuilder.Choose(c, nation, states, out var choice, out _) && choice == factory;
            var before = CampaignFingerprint.Of(c);
            Check(Viable(), "sufficient inputs do not veto a project");
            Check(before == CampaignFingerprint.Of(c), "a cost estimate does not alter the campaign");
            Check(Chosen(), "the cabinet can select a healthy specialist");
            glass.Satisfaction = .5f;
            Check(!Viable() && !Chosen(), "a small domestic market cannot pay a scarce input bill");
            Check(Set(false) && Chosen(), "opting out restores the ordinary decision");
            Check(Set(true), "the next check opts back in");
            chips.Demand = other.Demand = 10f;
            Check(Viable(), "profitable expansion remains possible during rationing");
            chips.Production = other.Production = 10f;
            Check(!Viable(), "surplus output does not count as a guaranteed sale");
            glass.Satisfaction = 1f;
            Check(Viable(), "the check clears when supplies recover");
        }
        finally
        {
            Check(Set(original.AiCheckInputCosts) && BuildingCatalog.Get(factory) == original,
                "the original building definition is restored");
        }
        return failures == 0 ? 0 : 1;
    }
}
