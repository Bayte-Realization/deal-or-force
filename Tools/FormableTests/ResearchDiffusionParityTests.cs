using System;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;
using BuyerSurvey = DealOrForce.Simulation.ResearchSystem.BuyerSurvey;
using DiffusionBreakdown = DealOrForce.Simulation.ResearchSystem.DiffusionBreakdown;

public static class ResearchDiffusionParityTests
{
    // Frozen before the shared pricing refactor. Deliberately independent of the new
    // weighting helpers, era rules and survey. Only the standard 2024 world uses this oracle.
    private static DiffusionBreakdown Legacy(Campaign campaign, Nation nation, TechnologyDefinition technology)
    {
        if (campaign is null || nation is null || technology is null) return default;
        var world = 0f;
        var having = 0f;
        var neighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex);
        var borderCount = 0;
        var borderHaving = 0;
        var partnerWeight = 0f;
        var partnerHaving = 0f;
        foreach (var other in campaign.Nations)
        {
            var knows = other != nation && other.HasTechnology(technology.Id);
            if (other.Gdp > 0f)
            {
                world += other.Gdp;
                if (knows) having += other.Gdp;
            }
            if (other == nation || other.Population <= 0 || other.Landless) continue;
            var relation = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id);
            var isolated = relation is { Stance: DiplomaticStance.AtWar or DiplomaticStance.Rival } ||
                relation?.EmbargoBy(nation.Id) == true || relation?.EmbargoBy(other.Id) == true;
            if (isolated) continue;
            if (neighbours.Contains(other.MapIndex))
            {
                borderCount++;
                if (knows) borderHaving++;
            }
            var weight = relation is { Stance: DiplomaticStance.Allied } ? 2f
                : relation?.TradeAgreement == true ? 1f
                : relation?.NonAggressionPact == true ? 0.5f : 0f;
            partnerWeight += weight;
            if (knows) partnerHaving += weight;
        }
        var defines = campaign.Defines;
        var global = M.Clamp01(defines.ResearchDiffusion) * (world <= 0f ? 0f : having / world);
        var border = M.Clamp01(defines.ResearchNeighbourDiffusion) * (borderCount == 0 ? 0f : borderHaving / (float)borderCount);
        var partners = M.Clamp01(defines.ResearchPartnerDiffusion) * (partnerWeight <= 0f ? 0f : partnerHaving / partnerWeight);
        var discount = MathF.Min(M.Clamp01(defines.ResearchMaximumDiscount), global + border + partners);
        return new DiffusionBreakdown(global, border, partners, discount, technology.Cost * (1f - discount));
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Research diffusion: " + detail);
    }

    private static void Same(float expected, float actual, string field, string context)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"Research diffusion {context} {field}: expected {expected:R}, got {actual:R}");
    }

    private static void Equal(DiffusionBreakdown a, DiffusionBreakdown b, string context)
    {
        Same(a.World, b.World, nameof(a.World), context);
        Same(a.Neighbours, b.Neighbours, nameof(a.Neighbours), context);
        Same(a.Partners, b.Partners, nameof(a.Partners), context);
        Same(a.Total, b.Total, nameof(a.Total), context);
        Same(a.EffectiveCost, b.EffectiveCost, nameof(a.EffectiveCost), context);
    }

    public static void Run()
    {
        TechnologyCatalog.ResetCatalog();
        var c = Campaign.CreateBootstrap(42);
        MapRasterCatalog.ResetCatalog();
        Require(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var error), "map: " + error);
        c.AttachProvinceTopology(map);
        var buyer = c.NationByTag("POL");
        var technologies = TechnologyCatalog.All.ToArray();
        Require(c.Date.Year == 2024 && buyer != null && technologies.Length >= 2, "standard 2024 fixture");
        var fingerprint = CampaignFingerprint.Of(c);
        var awake = c.Relations.Count;
        var asleep = c.DormantRelations.Count;
        var reused = BuyerSurvey.Take(c, buyer);
        foreach (var country in new[] { buyer, c.NationByTag("JPN"), c.NationByTag("USA"), buyer })
        {
            Require(country != null, "mapped reference countries");
            CheckQuotes(c, country, technologies, reused, country.Tag);
        }
        if (Environment.GetEnvironmentVariable("DOF_RESEARCH_BENCH") == "1")
        {
            Require(technologies.Length >= 18, "benchmark requires at least one full page");
            Benchmark(c, buyer, technologies.Take(18).ToArray());
            Benchmark(c, buyer, technologies);
        }
        Require(awake == c.Relations.Count && asleep == c.DormantRelations.Count &&
            fingerprint == CampaignFingerprint.Of(c), "reading 2024 prices changed campaign or relations");
        Console.WriteLine($"PASS research diffusion: {technologies.Length} prices, 2024 parity and read-only previews");
        if (Environment.GetEnvironmentVariable("DOF_RESEARCH_BENCH") == "1")
        {
            Console.WriteLine("SYNTHETIC late knowledge on the 2024 map");
            foreach (var other in c.Nations)
                if (other != buyer)
                    for (int i = 0; i < technologies.Length; i++)
                        if ((other.Id + i) % 4 != 0) other.Technologies.Add(technologies[i].Id);
            Benchmark(c, buyer, technologies.Take(18).ToArray());
            Benchmark(c, buyer, technologies);
        }
        CheckEdges(c, buyer, technologies[0], technologies[1], reused);
    }

    private static void CheckQuotes(Campaign c, Nation buyer, TechnologyDefinition[] techs, BuyerSurvey reused, string label)
    {
        var fresh = BuyerSurvey.Take(c, buyer);
        reused.Refresh(c, buyer);
        foreach (var tech in techs)
        {
            var expected = Legacy(c, buyer, tech);
            var context = label + " " + tech.Id;
            Equal(expected, ResearchSystem.DiffusionFor(c, buyer, tech), "direct " + context);
            Equal(expected, ResearchSystem.DiffusionFor(c, fresh, tech), "fresh " + context);
            Equal(expected, ResearchSystem.DiffusionFor(c, reused, tech), "refresh " + context);
            Same(expected.EffectiveCost, ResearchSystem.CostFor(c, fresh, tech), "CostFor", context);
        }
    }

    private static void CheckEdges(Campaign c, Nation buyer, TechnologyDefinition tech, TechnologyDefinition other, BuyerSurvey reused)
    {
        var borders = CampaignDiplomacy.Neighbours(c, buyer.MapIndex);
        var candidates = c.Nations.Where(n => n != buyer && n.Population > 0 && !n.Landless).ToArray();
        var adjacent = candidates.Where(n => borders.Contains(n.MapIndex)).Take(2).ToArray();
        var distant = candidates.Where(n => !borders.Contains(n.MapIndex)).Take(2).ToArray();
        Require(adjacent.Length == 2 && distant.Length == 2, "two border and two distant countries");
        var ally = adjacent[0];
        var pact = adjacent[1];
        var trader = distant[0];
        var inactive = distant[1];
        // Mutations below are fixture setup on this local world, never timed.
        foreach (var n in c.Nations)
        {
            n.Technologies.Clear();
            n.Gdp = 0;
            if (n != buyer && n != ally && n != pact && n != trader) n.Population = 0;
        }
        DiplomaticRelation Relation(Nation n, DiplomaticStance stance, bool trade)
        {
            var relation = CampaignDiplomacy.Get(c, buyer.Id, n.Id);
            relation.Stance = stance;
            relation.TradeAgreement = trade;
            relation.NonAggressionPact = true;
            relation.EmbargoByA = relation.EmbargoByB = false;
            return relation;
        }
        var link = Relation(ally, DiplomaticStance.Allied, true);
        Relation(pact, DiplomaticStance.Neutral, false);
        Relation(trader, DiplomaticStance.Friendly, true);
        Relation(inactive, DiplomaticStance.Allied, true);
        buyer.Gdp = 10;
        ally.Gdp = 7;
        pact.Gdp = 3;
        trader.Gdp = -1;
        inactive.Gdp = 5;
        buyer.Technologies.Add(tech.Id);
        ally.Technologies.AddRange(new[] { tech.Id, tech.Id, tech.Id.ToUpperInvariant() });
        inactive.Technologies.Add(tech.Id);
        trader.Technologies.Add(tech.Id);
        var d = c.Defines;
        d.ResearchDiffusion = .5f;
        d.ResearchNeighbourDiffusion = .1f;
        d.ResearchPartnerDiffusion = .12f;
        d.ResearchMaximumDiscount = .7f;
        var prices = new[] { tech, other, tech };
        void Test(string context) => CheckQuotes(c, buyer, prices, reused, context);

        // A buyer counts only in the world denominator. An empty country still has GDP;
        // a loss-making trader contributes only to partners. Each country votes once.
        Test("overlapping agreements and duplicate IDs");
        var value = ResearchSystem.DiffusionFor(c, reused, tech);
        Same(.5f * (12f / 25f), value.World, "GDP", "weighted fixture");
        Same(.1f * .5f, value.Neighbours, "border share", "weighted fixture");
        Same(.12f * (3f / 3.5f), value.Partners, "partner share", "weighted fixture");
        link.Stance = DiplomaticStance.AtWar;
        Test("war");
        link.Stance = DiplomaticStance.Rival;
        Test("rival");
        link.Stance = DiplomaticStance.Allied;
        link.EmbargoByA = true;
        Test("embargo A");
        link.EmbargoByA = false;
        link.EmbargoByB = true;
        Test("embargo B");
        link.EmbargoByB = false;
        trader.Technologies[0] = other.Id;
        Test("same-length replacement and reopening");
        d.ResearchMaximumDiscount = .001f;
        Test("discount ceiling");
        foreach (var n in c.Nations) { n.Gdp = 0; if (n != buyer) n.Population = 0; }
        Test("zero denominators");
        Equal(new DiffusionBreakdown(0, 0, 0, 0, tech.Cost),
            ResearchSystem.DiffusionFor(c, reused, tech), "empty survey");
        Console.WriteLine("PASS research diffusion: borders, isolation, weights, duplicate knowledge, refresh, cap and zero totals");
    }

    private static void Benchmark(Campaign c, Nation n, TechnologyDefinition[] techs)
    {
        const int rounds = 24, batch = 12;
        var expected = techs.Select(tech => Legacy(c, n, tech)).ToArray();
        var output = new DiffusionBreakdown[techs.Length];
        var times = new[] { new double[rounds], new double[rounds] };
        var bytes = new[] { new long[rounds], new long[rounds] };
        int wins = 0;
        void Quotes(bool useSurvey)
        {
            if (useSurvey)
            {
                var survey = BuyerSurvey.Take(c, n);
                for (int i = 0; i < techs.Length; i++)
                    output[i] = ResearchSystem.DiffusionFor(c, survey, techs[i]);
            }
            else
                for (int i = 0; i < techs.Length; i++) output[i] = Legacy(c, n, techs[i]);
        }

        for (int round = -12; round < rounds; round++)
        {
            for (int pos = 0; pos < 2; pos++)
            {
                int mode = (round + pos) & 1;
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int j = 0; j < batch; j++) Quotes(mode == 1);
                long elapsed = Stopwatch.GetTimestamp() - start;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
                if (round >= 0)
                {
                    times[mode][round] = elapsed * 1_000_000d / Stopwatch.Frequency / batch;
                    bytes[mode][round] = allocated;
                }
                for (int i = 0; i < output.Length; i++) Equal(expected[i], output[i], techs[i].Id);
            }
            if (round >= 0 && times[1][round] < times[0][round]) wins++;
        }
        foreach (var values in times) Array.Sort(values);
        foreach (var values in bytes) Array.Sort(values);
        double Median(int m) => (times[m][11] + times[m][12]) * .5;
        double Alloc(int m) => (bytes[m][11] + bytes[m][12]) * .5 / batch;
        Console.WriteLine(FormattableString.Invariant(
            $"RESEARCH_BENCH 2024 seed=42 buyer={n.Tag} prices={techs.Length} rounds={rounds} batch={batch} legacy_us={Median(0):F2} survey_us={Median(1):F2} legacy_B={Alloc(0):F1} survey_B={Alloc(1):F1} speedup={Median(0) / Median(1):F3} wins={wins}/{rounds}"));
    }
}
