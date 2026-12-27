using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

static class Program
{
    static void Check(bool ok, string label)
    { if (!ok) throw new Exception("FAIL " + label); Console.WriteLine("PASS " + label); }
    static bool Near(float a, float b) => Math.Abs(a - b) < .001f;
    static Commodity Good(string id)
    { if (!CommodityCatalog.TryParse(id, out var good)) throw new Exception("Missing good " + id); return good; }
    static void Clear(Nation n)
    { foreach (var q in n.Market.Values) { q.Production = q.Demand = 0; q.Satisfaction = 1; } }
    static void Main()
    {
        var ids = new[] { "Copper", "Lithium", "Nickel", "Cobalt", "Phosphates", "Silica", "Rubber", "Sulfur",
            "Steel", "Batteries", "Semiconductors", "MotorVehicles", "Ammunition", "PrecisionComponents" };
        var errors = new List<string>();
        ProductionChains.ResetCatalog(errors); ProductionProgramme.ResetCatalog(errors);
        Check(errors.Count == 0, "shipped recipes and production pools validate: " + string.Join("; ", errors));
        Check(ids.All(id => CommodityCatalog.TryParse(id, out _)), "14 strategic goods registered with stable data IDs");
        // Semiconductors are the one manufactured good with a map of their own: the foundries of
        // Taiwan, Korea and the rest are written as clusters in the 2024 deposits
        // (zz_world_resources.json), so the atlas shows where the fabs stand.
        Check(ids.Take(8).All(id => ProductionChains.ResourceGoods.Contains(Good(id))) &&
            ids.Skip(8).Where(id => id != "Semiconductors").All(id => !ProductionChains.ResourceGoods.Contains(Good(id))) &&
            ProductionChains.ResourceGoods.Contains(Good("Semiconductors")),
            "resource selector discovers all raw materials and industrial clusters from recipes, excluding other finished goods");
        SurveyTests();
        var copperPrice = CommodityCatalog.Get(Good("Copper")).BasePrice;
        Check(!CommodityCatalog.Override("Copper", "corrupted", null, float.PositiveInfinity, null, null) &&
            Near(CommodityCatalog.Get(Good("Copper")).BasePrice, copperPrice) && CommodityCatalog.Get(Good("Copper")).Name == "Copper",
            "non-finite goods patch cannot poison prices or partially rename a good");
        var produced = ProductionChains.GoodsProduced().ToHashSet();
        var consumed = ProductionChains.GoodsConsumed().ToHashSet();
        Check(ids.All(id => produced.Contains(Good(id)) && consumed.Contains(Good(id))), "every new good has a source and a use");
        Check(ProductionProgramme.PoolOf(Good("Ammunition")) == ProductionPool.Military &&
            ids.Skip(8).All(id => ProductionProgramme.IsLineable(Good(id))) &&
            ids.Skip(8).Where(id => id != "Ammunition").All(id => ProductionProgramme.PoolOf(Good(id)) == ProductionPool.Civilian),
            "six finished goods can be assigned to the correct factory pool");
        var c = new Campaign(96);
        var n = c.AddNation(new Nation { MapIndex = 1, Tag = "KOR", Gdp = 100, OutputScale = 1 });
        c.ConfigureSinglePlayer(n.Id);
        var s = new ScenarioState { MapIndex = 1, NationMapIndex = 1, Id = "cl_an", Iso = "CL-AN", Population = 100000 };
        c.States.Add(s); c.InvalidateStateIndex();
        s.Buildings[BuildingKind.CivilianIndustry] = 2;
        s.Buildings[BuildingKind.ArmsIndustry] = 1;
        s.Buildings[BuildingKind.ElectronicsPlant] = 1;
        s.Buildings[BuildingKind.ExtractionIndustry] = 1;
        s.ResourceDeposits[Good("Copper")] = 10;
        foreach (var good in CommodityCatalog.All)
            n.Market[good] = new MarketQuote { Commodity = good, Price = CommodityCatalog.Get(good).BasePrice, Satisfaction = 1 };
        ProductionChains.RunRegion(n, s, 1);
        Check(n.Market[Good("Copper")].Production > 10 && n.Market[Good("Batteries")].Production > 0,
            "mines and existing factories actually produce the new goods");
        var full = n.Market[Good("Batteries")].Production;
        Clear(n); n.Market[Good("Lithium")].Satisfaction = 0;
        ProductionChains.RunRegion(n, s, 1);
        Check(n.Market[Good("Batteries")].Production > 0 && n.Market[Good("Batteries")].Production < full,
            "lithium shortage reduces battery output without poisoning the economy");
        // What the build list says one more building does, worked out by the market's own arithmetic.
        Clear(n);
        var made = new List<(Commodity Good, float Amount)>(); var burned = new List<(Commodity Good, float Amount)>();
        var needed = new List<Commodity>();
        var smelterValue = ProductionChains.Marginal(n, s, BuildingKind.Smelter, 1f, made, burned, needed);
        float Of(List<(Commodity Good, float Amount)> list, string id) => list.Where(e => e.Good == Good(id)).Sum(e => e.Amount);
        Check(Near(Of(made, "Steel"), 2f) && Near(Of(made, "Aluminium"), 1.9f) && Near(Of(made, "IndustrialMaterials"), 1.15f) &&
              smelterValue > 0f, "a smelter's marginal output is its recipe weights at full staffing and supply");
        // Include metal recovery in 40_secondary_industry alongside the primary bill.
        Check(Near(Of(burned, "Bauxite"), 2.542f + .063f) && Near(Of(burned, "IronOre"), .605f) && Near(Of(burned, "Energy"), 1.6f + .1594f) &&
              !needed.Contains(Good("Energy")) && !needed.Contains(Good("IronOre")),
              $"a smelter's bill names what it buys, energy included (energy {Of(burned, "Energy"):0.###})");
        ProductionChains.Marginal(n, s, BuildingKind.Refinery, 1f, made, burned, needed);
        Check(Near(Of(burned, "Oil"), 1f) && Near(Of(burned, "NaturalGas"), .2f) && Near(Of(made, "Energy"), 2.3f) &&
              Near(Of(made, "Chemicals"), .8f) && Near(Of(made, "Sulfur"), .3f),
              $"a refinery burns crude and some gas for its energy, chemicals and sulphur (oil {Of(burned, "Oil"):0.###}, gas {Of(burned, "NaturalGas"):0.###})");
        ProductionChains.Marginal(n, s, BuildingKind.ElectronicsPlant, 1f, made, burned, needed);
        Check(Near(Of(burned, "RareEarths"), .7f) && Near(Of(burned, "Energy"), .6f + .04882f),
              $"an electronics plant buys the rare earths and energy it cannot work without (rare earths {Of(burned, "RareEarths"):0.###})");
        var fullRefinery = 0f;
        Clear(n); ProductionChains.RunRegion(n, s, 1); fullRefinery = n.Market[Good("Energy")].Production;
        s.Buildings[BuildingKind.Refinery] = 2;
        Clear(n); ProductionChains.RunRegion(n, s, 1); var withRefinery = n.Market[Good("Energy")].Production;
        Clear(n); n.Market[Good("Oil")].Satisfaction = 0; ProductionChains.RunRegion(n, s, 1);
        var starved = n.Market[Good("Energy")].Production;
        s.Buildings.Remove(BuildingKind.Refinery);
        Check(Near(withRefinery - fullRefinery, 4.6f) && Near(starved - fullRefinery, 4.6f * .4f),
              $"a refinery without crude keeps only its floor of output ({(starved - fullRefinery):0.###} of {(withRefinery - fullRefinery):0.###})");
        Clear(n);
        ProductionChains.Marginal(n, s, BuildingKind.ExtractionIndustry, 1f, made, burned, needed);
        Check(Near(Of(made, "Copper"), 7.2f) && Of(made, "Bauxite") == 0f, "one more mine digs only what lies under the region");
        ProductionChains.Marginal(n, s, BuildingKind.Smelter, .5f, made, burned, needed);
        Check(Near(Of(made, "Steel"), 1f), "half-staffed plant makes half as much");
        Check(Near(MarketSystem.JobsDemanded(s), 2 * .072f + .024f + .030f + .036f), "jobs come from the buildings catalogue");
        Check(Near(BuildingCatalog.Get(BuildingKind.Refinery).Jobs, .011f) && Near(BuildingCatalog.Get(BuildingKind.University).Jobs, .012f)
              && BuildingCatalog.Get(BuildingKind.Barracks).Jobs == 0f,
              "common/buildings declares the jobs every building asks for");
        Clear(n);
        new SetProductionProgrammeCommand { IssuerId = n.Id, ConvertedCivilianUnits = 0,
            Lines = new() { new() { Good = Good("MotorVehicles"), Units = 10 }, new() { Good = Good("Ammunition"), Units = 5 } } }.Apply(c);
        ProductionChains.RunRegion(n, s, 1, ProductionProgramme.Allocate(c, n));
        Check(Near(n.Market[Good("MotorVehicles")].Production, 2 * .65f) && Near(n.Market[Good("Ammunition")].Production, 2.75f),
            "an unassigned half-pool remains available to each specialised line");
        Clear(n);
        new SetProductionProgrammeCommand { IssuerId = n.Id, ConvertedCivilianUnits = 0, Lines = new()
        {
            new() { Good = Good("MotorVehicles"), Units = 10 }, new() { Good = Good("Machinery"), Units = 10 },
            new() { Good = Good("Ammunition"), Units = 5 }, new() { Good = Good("Arms"), Units = 5 }
        } }.Apply(c);
        ProductionChains.RunRegion(n, s, 1, ProductionProgramme.Allocate(c, n));
        Check(Near(n.Market[Good("MotorVehicles")].Production, .65f) && Near(n.Market[Good("Ammunition")].Production, 1.375f),
            $"ten civilian units and five military units make the proportional line output (vehicles {n.Market[Good("MotorVehicles")].Production:0.###}, ammunition {n.Market[Good("Ammunition")].Production:0.###})");
        Clear(n); ProductionChains.RunNation(n, 2, 10, 0, false);
        var peace = n.Market[Good("Ammunition")].Demand;
        // Two projects at 0.342 steel each (10_strategic_industry construction_steel_bill).
        Check(Near(n.Market[Good("Steel")].Demand, .684f), $"construction projects demand steel ({n.Market[Good("Steel")].Demand:0.###})");
        Clear(n); ProductionChains.RunNation(n, 2, 10, 0, true);
        Check(n.Market[Good("Ammunition")].Demand > peace * 3, "war increases army ammunition demand");
        var makes = new List<Commodity>(); var uses = new List<Commodity>();
        ProductionChains.RolesOf(BuildingKind.ExtractionIndustry, makes, uses);
        Check(makes.Contains(Good("Copper")) && makes.Contains(Good("Lithium")), "AI builder and building tooltips discover the new mining chains");
        ProductionChains.RolesOf(BuildingKind.Agriculture, makes, uses);
        Check(makes.Contains(Good("Rubber")), "rubber plantations are discoverable as agriculture output");

        var before = ProductionChains.RecipeCount;
        foreach (var bad in new[] {
            """{"steel_chain":{"good":"Steel","output":{"Smelter":"oops"}}}""",
            """{"steel_chain":{"good":"Steel","output":{"Smelter":1e99}}}""",
            """{"steel_chain":{"good":"Steel","output":{"Smelter":1},"needs":{"Coal":{}}}}""",
            """{"steel_chain":{"good":"Steel","output":{"Smelter":1},"needs":{"Coal":2}}}""",
            """{"steel_chain":{"good":"Steel","output":{"**":1}}}""",
            """{"steel_chain":{"good":"Steel","output":{"missing_factor":1}}}""",
            """{"steel_chain":{"good":"Steel","scope":"planet","output":{"Smelter":1}}}""" })
        {
            errors.Clear(); ProductionChains.Merge(bad, errors);
            Check(errors.Count > 0 && ProductionChains.RecipeCount == before, "invalid override diagnosed and previous recipe preserved");
        }
        Clear(n); n.ProductionLines.Clear(); ProductionChains.RunRegion(n, s, 1);
        Check(Near(n.Market[Good("Steel")].Production, 1), "rejected mods did not partially rewrite steel output");
        var rejected = false;
        try { ContentWorkbench.Validate("common/production/50_test.json", """{"bad":{"good":"Steel","needs":[]}}"""); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && ProductionChains.RecipeCount == before, "in-game editor rejects invalid recipes without changing live catalogues");
        ContentWorkbench.Validate("common/production/50_test.json", """{"test":{"good":"Steel","output":{"Smelter":5}}}""");
        Check(ProductionChains.RecipeCount == before, "valid editor preview is also non-mutating");
        foreach (var bad in new[] { "[]", "{\"conversion\":[]}", "{\"lines\":[]}" })
        {
            rejected = false;
            try { ContentWorkbench.Validate("common/programme/50_test.json", bad); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "in-game editor rejects malformed programme containers");
        }
        ProductionChains.Merge("""{"steel_chain":{"good":"Steel","scope":"nation","output":{"gdp":1}}}""");
        Check(ProductionChains.RecipeCount == before, "scope change replaces rather than duplicates a recipe");
        ProductionChains.ResetCatalog();

        // Same region ID as the 2024 overlay, but independent authored world data.
        var map = ProvinceTopology.Build(Enumerable.Repeat((ushort)1, 128).ToArray(),
            Enumerable.Repeat((ushort)1, 128).ToArray(), 16, 8, _ => false);
        c.AttachProvinceTopology(map);
        s.ResourceDeposits[Good("Copper")] = 2;
        new SetProductionProgrammeCommand { IssuerId = n.Id, ConvertedCivilianUnits = 0,
            Lines = new() { new() { Good = Good("Ammunition"), Units = 4 } } }.Apply(c);
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "resources"), "resources");
        Check(saved.Success && Near(saved.Campaign.States[0].ResourceDeposits[Good("Copper")], 2) &&
            saved.Campaign.Player.ProductionLines.Any(l => l.Good == Good("Ammunition") && l.Units == 4),
            "actual save roundtrip preserves dynamic resource IDs and production allocations");
        var other = SaveSystem.ImportScenarioJson(SaveSystem.ExportScenarioJson(c, "independent"), "independent", map.ProvinceCount);
        Check(Near(other.States[0].ResourceDeposits[Good("Copper")], 2) && !other.States[0].ResourceDeposits.ContainsKey(Good("Lithium")),
            "2024 deposits do not bleed into independent scenarios with the same region ID");
        foreach (var good in ids.Select(Good)) n.Market.Remove(good);
        MarketSystem.Prime(c);
        Check(ids.All(id => n.Market.ContainsKey(Good(id))), "old campaign markets acquire new goods on recalculation");

        var world = Campaign.CreateBootstrap(96);
        var path = Path.Combine(GameDataLoader.DataFolder(), "history", "states", "2024", "zz_strategic_deposits.json");
        using var deposits = JsonDocument.Parse(File.ReadAllText(path), GameDataLoader.ForgivingJson);
        var count = 0;
        foreach (var entry in deposits.RootElement.EnumerateObject())
        {
            var region = world.States.FirstOrDefault(r => string.Equals(r.Id, entry.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Iso.Replace('-', '_'), entry.Name, StringComparison.OrdinalIgnoreCase));
            Check(region != null, "deposit region resolves: " + entry.Name);
            foreach (var good in entry.Value.GetProperty("resources").EnumerateObject())
                Check(Near(region.ResourceDeposits.GetValueOrDefault(Good(good.Name)), good.Value.GetSingle()), "authored deposit reaches live region: " + good.Name);
            count++;
        }
        Check(count == 45, "45 resource overlays loaded without overwriting older region fields");
        var chile = world.States.First(r => r.Id == "cl_an");
        Check(chile.Population == 940443 && chile.ResourceDeposits[Commodity.Oil] > 0, "new deposit overlay preserves authored population and old oil deposit");
        Check(ids.All(id => world.Nations.Sum(country => country.Market[Good(id)].Production) > 0), "all 14 goods have positive global production at campaign start");
        for (var day = 0; day < 14; day++) { MarketSystem.Tick(world); }
        Check(world.Nations.All(country => country.Market.Values.All(q => float.IsFinite(q.Price) && float.IsFinite(q.Production) && float.IsFinite(q.Demand))),
            "repeated market clearing stays finite across all countries and goods");
        WorldResourceMigrationTests();
    }

    /// <summary>
    /// A save made before history/states/2024/zz_world_resources.json existed has none of its
    /// deposits. Loading one must seed them (WorldResourceMigration) so the world's grain, fabs
    /// and mines are where a new game has them, and a month later it must be feeding itself
    /// about as well as a new game does.
    /// </summary>
    static void WorldResourceMigrationTests()
    {
        var overlay = WorldResourceMigration.ReadOverlay();
        var goods = overlay.Values.SelectMany(table => table.Keys).ToHashSet();
        Check(overlay.Count > 900 && goods.Contains(Good("Grain")) && goods.Contains(Good("AdvancedChips")),
            "world resource overlay reads back (" + overlay.Count + " regions, " + goods.Count + " goods)");

        const int seed = 20241111;
        // A save needs the tactical map and a player; both worlds get the same, so the month
        // after is compared like with like.
        static Campaign World()
        {
            var world = Campaign.CreateBootstrap(seed);
            HydrologyCatalog.ResetCatalog();
            if (MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                    WorldMapSource.Width, WorldMapSource.Height, out var topology, out var problem))
                world.AttachProvinceTopology(topology);
            else throw new Exception("province map unavailable: " + problem);
            world.ConfigureSinglePlayer(world.NationByTag("EGY").Id);
            return world;
        }
        var fresh = World();
        Check(WorldResourceMigration.Apply(fresh, overlay) == 0, "a new campaign is never migrated");
        var expected = fresh.States.ToDictionary(state => state.MapIndex,
            state => state.ResourceDeposits.Where(pair => goods.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
        fresh.IsPaused = false;
        for (var day = 0; day < 30; day++) fresh.TickDay();
        var freshGrain = fresh.Nations.Where(n => n.Population > 0).Sum(n => (double)n.Market[Good("Grain")].Production);

        // What an old save holds: the same world, without any of the new deposits.
        var old = World();
        foreach (var state in old.States)
            foreach (var good in goods) state.ResourceDeposits.Remove(good);
        var folder = Path.Combine(Path.GetTempPath(), "dof_world_resource_migration_" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        try
        {
            SaveSystem.Save(folder, "pre_resources", old, "");
            var loaded = SaveSystem.Load(folder, "pre_resources", "");
            Check(loaded.Success, "a save without the world's resources loads: " + loaded.Warning);
            var restored = loaded.Campaign;
            var differing = restored.States.Where(state => expected.TryGetValue(state.MapIndex, out var want) &&
                (want.Count != state.ResourceDeposits.Count(pair => goods.Contains(pair.Key)) ||
                 want.Any(pair => Math.Abs(state.ResourceDeposits.GetValueOrDefault(pair.Key) - pair.Value) > 0.001f)))
                .Select(state => $"{state.Id} (parent {state.ParentMapIndex}): " +
                    string.Join(" ", expected[state.MapIndex].Select(pair => $"{CommodityCatalog.IdOf(pair.Key)} {pair.Value:0.###}->{state.ResourceDeposits.GetValueOrDefault(pair.Key):0.###}")))
                .ToList();
            Check(differing.Count == 0, $"every region gets back the deposits a new game gives it ({differing.Count} differ: {string.Join("; ", differing)})");
            Check(WorldResourceMigration.Apply(restored, overlay) == 0, "a migrated campaign is not migrated twice");
            restored.IsPaused = false;
            for (var day = 0; day < 30; day++) restored.TickDay();
            var loadedGrain = restored.Nations.Where(n => n.Population > 0).Sum(n => (double)n.Market[Good("Grain")].Production);
            Check(freshGrain > 0 && Math.Abs(loadedGrain / freshGrain - 1) < 0.05,
                $"30 days on, the migrated world grows as much grain as a new one ({loadedGrain:0.0} against {freshGrain:0.0})");
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }

        // A region cut out of another in play shares its original's deposits with the rest of
        // the family, by the people in each piece.
        var cut = Campaign.CreateBootstrap(seed);
        foreach (var state in cut.States)
            foreach (var good in goods) state.ResourceDeposits.Remove(good);
        var original = cut.States.First(state => state.Id == "ua_65");
        var piece = new ScenarioState
        {
            MapIndex = cut.States.Max(state => state.MapIndex) + 1, NationMapIndex = original.NationMapIndex,
            Id = original.Id + "_9001", Iso = original.Iso + "-9001", ParentMapIndex = original.MapIndex,
            Population = original.Population / 3
        };
        original.Population -= piece.Population;
        cut.States.Add(piece);
        WorldResourceMigration.Apply(cut, overlay);
        var whole = overlay["ua_65"][Good("Grain")];
        Check(piece.ResourceDeposits.GetValueOrDefault(Good("Grain")) > 0 &&
              Math.Abs(piece.ResourceDeposits[Good("Grain")] + original.ResourceDeposits[Good("Grain")] - whole) < 0.001f &&
              piece.ResourceDeposits[Good("Grain")] < original.ResourceDeposits[Good("Grain")],
            "a region cut from another shares its original's grain by population");

        void RecoverSplit(float secondShare)
        {
            foreach (var state in cut.States) foreach (var good in goods) state.ResourceDeposits.Remove(good);
            original.ResourceDeposits[Good("Coal")] = 1;
            piece.ResourceDeposits[Good("Coal")] = 3;
            original.ResourceDeposits[Good("Oil")] = 10 * (1 - secondShare);
            piece.ResourceDeposits[Good("Oil")] = 10 * secondShare;
            WorldResourceMigration.Apply(cut, overlay);
        }
        RecoverSplit(.75f);
        Check(Near(piece.ResourceDeposits[Good("Grain")], whole * .75f),
            "two surviving deposits preserve the territorial share through later displacement");
        RecoverSplit(.20f);
        Check(Near(piece.ResourceDeposits[Good("Grain")], whole / 3),
            "contradictory geological evidence falls back to the population split");

        // An authored scenario is not the 2024 bookmark and keeps its own ground.
        cut.ScenarioId = "authored";
        foreach (var state in cut.States) foreach (var good in goods) state.ResourceDeposits.Remove(good);
        Check(WorldResourceMigration.Apply(cut, overlay) == 0, "authored scenarios are never seeded from the 2024 overlay");
    }

    static void SurveyTests()
    {
        var good = Good("Copper");
        var c = new Campaign(97);
        var own = c.AddNation(new Nation { MapIndex = 1, Name = "Northland", Tag = "AAA" });
        var foreign = c.AddNation(new Nation { MapIndex = 2, Name = "Southland", Tag = "BBB" });
        c.ConfigureSinglePlayer(own.Id);
        var a = new ScenarioState { MapIndex = 1, NationMapIndex = 1, Id = "copper_a", Name = "Amber coast" };
        var b = new ScenarioState { MapIndex = 2, NationMapIndex = 2, Id = "copper_b", Name = "Blue mountains" };
        c.States.Add(a); c.States.Add(b);
        a.ResourceDeposits[good] = 2; b.ResourceDeposits[good] = 10;
        var survey = ResourceAtlas.Read(c, good);
        Check(Near(survey.Total, 12) && Near(survey.Maximum, 10) && survey.Regions[0].MapIndex == 2,
            "foreign public deposits are ranked with our own on a shared global scale");
        Check(ResourceAtlas.Filter(survey, "  BLUE ").Single().MapIndex == 2 &&
            ResourceAtlas.Filter(survey, "copper_a").Single().MapIndex == 1 &&
            ResourceAtlas.Filter(survey, "", own.Id).Single().MapIndex == 1 &&
            ResourceAtlas.Filter(survey, "", foreign.Id).Single().MapIndex == 2,
            "atlas supports case-insensitive names, IDs and ownership filters");
        Check(ResourceAtlas.Filter(survey, "", own.Id).Single().Intensity == survey.Regions[1].Intensity,
            "filtering does not rescale colour intensities");
        Check(Near(ResourceAtlas.Intensity(10, 10), 1) && ResourceAtlas.Intensity(2, 10) > .2f &&
            ResourceAtlas.Intensity(float.NaN, 10) == 0 && ResourceAtlas.Intensity(2, float.PositiveInfinity) == 0 &&
            ResourceAtlas.Intensity(0, 10) == 0 && Near(ResourceAtlas.Intensity(20, 10), 1),
            "logarithmic scale preserves small deposits and rejects non-finite inputs");
        a.ResourceDeposits[good] = float.NaN;
        Check(ResourceAtlas.Read(c, good).Regions.Length == 1 && survey.Regions[1].Potential == 2,
            "atlas omits corrupt potentials and previously returned snapshots stay detached");
        Check(ResourceAtlas.Read(c, Commodity.Food).Regions.Length == 0 && ResourceAtlas.FocusProvince(c, 1) == 0,
            "absent deposits and a map not yet loaded are safe");
        a.ResourceDeposits[good] = .01f;
        Check(ResourceAtlas.Read(c, good).Regions.Length == 1 && ResourceAtlas.Read(c, good, 0).Regions.Length == 2,
            "moddable minimum potential applies consistently");
        var map = ProvinceTopology.Build(Enumerable.Repeat((ushort)1, 128).ToArray(),
            Enumerable.Repeat((ushort)1, 128).ToArray(), 16, 8, _ => false);
        c.AttachProvinceTopology(map);
        var province = ResourceAtlas.FocusProvince(c, 1);
        Check(province > 0 && map.ProvinceToState[province] == 1, "region locator chooses real land");
        map.WaterByProvince[province] = true;
        Check(ResourceAtlas.FocusProvince(c, 1) != province, "region locator never targets lake provinces");
        map.WaterByProvince[province] = false;
        map.ProvinceToState[province] = 2;
        Check(ResourceAtlas.FocusProvince(c, 2) == province && ResourceAtlas.FocusProvince(c, 1) != province,
            "region locator follows live edited or split borders, not the authored raster");
    }
}
