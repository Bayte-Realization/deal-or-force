using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;

namespace DealOrForce.Simulation;

/// <summary>
/// What every good is made out of, and who eats it - as data rather than as code.
///
/// This used to be a hundred and thirty lines of hand-written arithmetic in the middle of
/// the market pass: `Add(nation, Commodity.Aluminium, industry * 0.65f + smelter * 1.90f +
/// bauxiteOutput * 0.30f) * poweredWorks, ...)`, twenty-five times over. Every number in it
/// was a design decision and not one of them could be reached from a mod. A modder could
/// rename aluminium, reprice it and rewrite its description; what aluminium actually *was*
/// - bauxite, a smelter and cheap electricity - was compiled in.
///
/// That is the wrong way round. The prices are the least interesting thing about a good and
/// the chain is the most: a chain is what makes a trade partner matter, and a partner who
/// matters is what makes an embargo a weapon and a war a decision. So the chains moved out
/// here, into `common/production/`, where the same folder rule applies as everywhere else -
/// files read in name order, later files win, a mod drops `50_my_chains.json` beside the
/// base game's and retunes three recipes without forking anything.
///
/// The format is deliberately small. A recipe names the good it makes, a sum of weighted
/// terms that make it, a sum of weighted terms that consume it, and the goods whose supply
/// last week scales it. A term is a product of named factors, written with `*`, so
/// `population*standard_of_living` means what it looks like. That is enough to say
/// everything the compiled version said, and it does not need an expression parser or a
/// scripting language to do it.
/// </summary>
public static partial class ProductionChains
{
    // ---------------------------------------------------------------- factors -----------

    /// <summary>
    /// Everything a recipe is allowed to be made out of, and the only vocabulary there is.
    ///
    /// Deliberately a fixed list rather than an open one. A factor is a quantity the
    /// simulation actually tracks; letting a mod invent a new one would mean letting it ask
    /// the simulation a question the simulation cannot answer. What is open is how they are
    /// combined, which is where all the design is.
    /// </summary>
    private const int SlotPopulation = 0;
    private const int SlotUrbanization = 1;
    private const int SlotStandardOfLiving = 2;
    private const int SlotExtractionEfficiency = 3;
    private const int SlotOutputFactor = 4;
    private const int SlotProjects = 5;
    private const int SlotDivisions = 6;
    private const int SlotDivisionsAtWar = 7;
    private const int SlotHulls = 8;
    private const int SlotGdp = 9;
    private const int SlotArmsProductivity = 10;

    /// <summary>
    /// Two compound quantities that are concepts rather than expressions: how good this
    /// region is at getting things out of its own ground, and how good it is at forestry.
    /// Every deposit in every recipe is written against one of them, so they are worked out
    /// once here instead of being spelled out twenty times over in the data.
    /// </summary>
    private const int SlotTimberYield = 11;
    private const int SlotProductionCapacity = 12;
    /// <summary>How far the country's households' appetite has grown with its income (Nation.IncomeFactor).</summary>
    private const int SlotIncome = 13;
    private const int FixedSlots = 14;

    // Sized for what a mod might add rather than for what the enums name, because a good or
    // a building declared in data is a number past the last one the enum has a name for, and
    // it indexes this table like any other. Sixty-four spare of each is a table of a few
    // hundred floats - nothing next to being unable to add a twenty-first good.
    private const int ModdedHeadroom = 64;
    private static int BuildingKinds = Enum.GetValues<BuildingKind>().Length + ModdedHeadroom;
    private static int CommodityKinds = Enum.GetValues<Commodity>().Length + ModdedHeadroom;

    /// <summary>Staffed building count: the count times the nation's output factor.</summary>
    private static int StaffedSlot(BuildingKind kind) => FixedSlots + (int)kind;

    /// <summary>The raw count, unstaffed. Infrastructure and extraction are read this way.</summary>
    private static int RawSlot(BuildingKind kind) => FixedSlots + BuildingKinds + (int)kind;

    /// <summary>What is in the ground here, before anybody digs it up.</summary>
    private static int DepositSlot(Commodity commodity) =>
        FixedSlots + BuildingKinds * 2 + (int)commodity;

    private static int SlotCount => FixedSlots + BuildingKinds * 2 + CommodityKinds;

    [ThreadStatic] private static float[] _slots;

    private static float[] SlotsBuffer()
    {
        var count = SlotCount;
        if (_slots is null || _slots.Length < count) _slots = new float[count];
        return _slots;
    }

    /// <summary>The initial headroom is an allocation hint, not a mod-content limit.
    /// Grow at catalogue load, never per region/tick. Remap already compiled raw/deposit
    /// factors when the building stride changes: otherwise a large late-loading mod
    /// would quietly reinterpret an old mine's deposit as another building.</summary>
    private static void EnsureSlotCapacity()
    {
        var buildings = BuildingKinds; var goods = CommodityKinds;
        foreach (var kind in BuildingCatalog.All) while ((int)kind >= buildings) buildings = checked(buildings * 2);
        foreach (var good in CommodityCatalog.All) while ((int)good >= goods) goods = checked(goods * 2);
        if (buildings == BuildingKinds && goods == CommodityKinds) return;
        foreach (var recipes in new[] { Regional, National })
            foreach (var recipe in recipes)
                foreach (var terms in new[] { recipe.Output, recipe.Demand })
                    foreach (var term in terms)
                        for (var i = 0; i < term.Factors.Length; i++)
                        {
                            var slot = term.Factors[i];
                            if (slot >= FixedSlots + BuildingKinds * 2)
                                term.Factors[i] = slot + (buildings - BuildingKinds) * 2;
                            else if (slot >= FixedSlots + BuildingKinds)
                                term.Factors[i] = slot + buildings - BuildingKinds;
                        }
        BuildingKinds = buildings; CommodityKinds = goods;
    }

    // ---------------------------------------------------------------- recipes -----------

    /// <summary>One weighted product of factors: the `industry*0.65` in a recipe's sum.</summary>
    private readonly struct Term
    {
        public readonly int[] Factors;
        public readonly float Weight;
        public readonly bool IsIntermediateInput;
        public Term(int[] factors, float weight)
        {
            Factors = factors;
            Weight = weight;
            IsIntermediateInput = false;
            for (var i = 0; i < factors.Length; i++)
            {
                var slot = factors[i];
                if (slot >= FixedSlots ||
                    slot == SlotExtractionEfficiency ||
                    slot == SlotTimberYield ||
                    slot == SlotProductionCapacity)
                {
                    IsIntermediateInput = true;
                    break;
                }
            }
        }

        public float Of(float[] slots)
        {
            var value = Weight;
            foreach (var slot in Factors) value *= slots[slot];
            return value;
        }
    }

    private sealed class Recipe
    {
        public string Id = "";
        public Commodity Good;

        /// <summary>Whether this is worked out per region and summed, or once for the country.</summary>
        public bool National;

        // Useful co-products may help pay for a plant without being a reason
        // to build that plant or changing which producer is the specialist.
        public bool Byproduct;
        public bool SecondaryIndustry;

        public Term[] Output = Array.Empty<Term>();
        public Term[] Demand = Array.Empty<Term>();

        /// <summary>Goods whose supply scales the output, with the floor a shortage cannot pass.</summary>
        public (Commodity Good, float Floor)[] Needs = Array.Empty<(Commodity, float)>();

        /// <summary>
        /// Goods whose *shortage* is subtracted from the output.
        ///
        /// The difference from `Needs` matters. A recipe that needs electricity makes less
        /// of its own good when the lights go out. A recipe with a shortfall term makes a
        /// *negative* contribution to somebody else's good - which is how a country cut off
        /// from fertiliser loses a quarter of a harvest it was already growing. Output with
        /// a shortfall term is allowed below zero; output without one is not.
        /// </summary>
        public (Commodity Good, float Floor)[] Shortfall = Array.Empty<(Commodity, float)>();

        public float Sum(Term[] terms, float[] slots)
        {
            var total = 0f;
            foreach (var term in terms) total += term.Of(slots);
            return total;
        }
    }

    private static readonly List<Recipe> Regional = new();
    private static readonly List<Recipe> National = new();
    // Compiled side by side at catalogue load. Saves and simultaneous campaigns
    // choose a view without changing the recipes of any other world.
    private static List<Recipe> _primaryRegions = new();
    private static List<Recipe> Regions(bool secondary) => secondary ? Regional : _primaryRegions;
    internal static bool Secondary(Campaign campaign) => campaign?.Defines.SecondaryIndustryEnabled == true &&
        (campaign.HistoricalEra is not { Continuous: true } era || HistoricalMarkets.FullyOpen(era));

    // A week's wear pass holds one read-only view, even if another world uses
    // different recipes. Publish both views together and never edit them in place.
    private sealed record ProducerMasks(bool[] Primary, bool[] All);
    private static ProducerMasks _producerMasks;
    internal static ReadOnlySpan<bool> ProductiveBuildings(Campaign campaign)
    {
        var masks = Volatile.Read(ref _producerMasks);
        return Secondary(campaign) ? masks.All : masks.Primary;
    }

    /// <summary>Which slots any recipe actually asks about, so the rest are never filled.</summary>
    private static readonly List<int> UsedBuildingsStaffed = new();
    private static readonly List<int> UsedBuildingsRaw = new();
    private static readonly List<Commodity> UsedDeposits = new();

    public static int RecipeCount => Regional.Count + National.Count;
    /// <summary>Raw resources named by live recipes, including mod-added goods.</summary>
    public static IReadOnlyList<Commodity> ResourceGoods => UsedDeposits.AsReadOnly();

    /// <summary>Every good some recipe makes, for anything that wants to check coverage.</summary>
    public static IEnumerable<Commodity> GoodsProduced()
    {
        foreach (var recipe in Regional) if (recipe.Output.Length > 0) yield return recipe.Good;
        foreach (var recipe in National) if (recipe.Output.Length > 0) yield return recipe.Good;
    }

    // A rule of the active catalogue, not a reconstruction of last week's buyers.
    // Read one region set under the publication lock so a mod reload cannot mix versions.
    internal static bool HasUrbanPowerDemand(Campaign campaign, Commodity good)
    {
        bool secondary = Secondary(campaign);
        lock (CatalogSync)
        {
            bool demand = false, power = false;
            foreach (var row in Regions(secondary))
            {
                if (row.Good == good) demand |= HasUrbanTerm(row.Demand);
                if (row.Good == Commodity.Energy) power |= UrbanPowerLoss(row, good);
            }
            return demand && power;
        }
    }

    private static bool UrbanPowerLoss(Recipe row, Commodity good)
    {
        if (row.Shortfall.Length != 1 || row.Needs.Length != 0) return false;
        var (input, floor) = row.Shortfall[0];
        return input == good && floor < 1f && HasUrbanTerm(row.Output);
    }

    private static bool HasUrbanTerm(Term[] terms)
    {
        bool found = false;
        foreach (var term in terms)
        {
            if (term.Weight < 0f) return false; // A subtraction may cancel the urban term.
            if (term.Weight == 0f) continue;
            ReadOnlySpan<int> factors = term.Factors;
            if (factors.IndexOfAnyExcept(SlotPopulation, SlotUrbanization, SlotIncome) >= 0) continue;
            found |= factors.Contains(SlotPopulation) && factors.Contains(SlotUrbanization);
        }
        return found;
    }

    /// <summary>And every good some recipe wants. A good nobody wants is worth nothing.</summary>
    public static IEnumerable<Commodity> GoodsConsumed()
    {
        foreach (var recipe in Regional) if (recipe.Demand.Length > 0) yield return recipe.Good;
        foreach (var recipe in National) if (recipe.Demand.Length > 0) yield return recipe.Good;
        foreach (var recipe in Regional) foreach (var need in recipe.Needs) yield return need.Good;
        foreach (var recipe in Regional) foreach (var lack in recipe.Shortfall) yield return lack.Good;
    }

    /// <summary>
    /// What a building makes and what it burns, read out of the recipes rather than written
    /// beside them, so a tooltip cannot disagree with the economy and a mod's new chain
    /// describes itself. A good is made when the building is a factor in a term of its
    /// output - a mine through the efficiency its deposits are dug at - and used when the
    /// building is a factor in its demand, or the good is a need of something it makes.
    /// </summary>
    public static void RolesOf(BuildingKind kind, List<Commodity> makes, List<Commodity> uses) =>
        RolesOf(kind, makes, uses, primaryOnly: false);

    internal static void RolesOf(BuildingKind kind, List<Commodity> makes, List<Commodity> uses, bool primaryOnly, bool secondary = true)
    {
        makes.Clear();
        uses.Clear();
        var staffed = StaffedSlot(kind);
        var raw = RawSlot(kind);
        var compound = kind == BuildingKind.ExtractionIndustry ? SlotExtractionEfficiency : -1;
        foreach (var recipes in new[] { Regions(secondary), National })
            foreach (var recipe in recipes)
            {
                if (Mentions(recipe.Output, staffed, raw, compound))
                {
                    if ((!primaryOnly || !recipe.Byproduct) && !makes.Contains(recipe.Good)) makes.Add(recipe.Good);
                    foreach (var need in recipe.Needs)
                        if (!uses.Contains(need.Good)) uses.Add(need.Good);
                }
                if (Mentions(recipe.Demand, staffed, raw, -1) && !uses.Contains(recipe.Good)) uses.Add(recipe.Good);
            }
    }

    private static bool Mentions(Term[] terms, int staffed, int raw, int compound)
    {
        foreach (var term in terms)
            foreach (var slot in term.Factors)
                if (slot == staffed || slot == raw || slot == compound) return true;
        return false;
    }

    // ---------------------------------------------------------------- loading -----------

    static ProductionChains() => ResetCatalog();

    /// <summary>Back to what the game ships, before any mod is read.</summary>
    public static void ResetCatalog(List<string> errors = null)
    {
        lock (CatalogSync)
        {
            Volatile.Write(ref _compiledSnap, null);
            Regional.Clear();
            National.Clear();
            UsedBuildingsStaffed.Clear();
            UsedBuildingsRaw.Clear();
            UsedDeposits.Clear();
            ProductionMethods.ResetCatalog();

            foreach (var document in GameDataLoader.DataDocuments("common", "production"))
                using (document)
                    MergeLocked(document.RootElement, errors, bumpVersion: false);

            if (RecipeCount == 0)
                errors?.Add("common/production describes no recipes, so nothing in the world is made.");

            PublishCatalogVersionLocked();
        }
    }

    /// <summary>
    /// Add or replace recipes from one file's worth of JSON.
    ///
    /// Later wins, by recipe name, which is the rule the rest of the data follows and the
    /// whole reason a mod can retune one chain and inherit the other thirty-nine.
    /// </summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        lock (CatalogSync)
        {
            MergeLocked(root, errors, bumpVersion: true);
        }
    }

    private static void MergeLocked(JsonElement root, List<string> errors, bool bumpVersion)
    {
        Volatile.Write(ref _compiledSnap, null);
        EnsureSlotCapacity();
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("Production recipes must be an object keyed by recipe ID.");
            if (bumpVersion) PublishCatalogVersionLocked();
            return;
        }
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"Production recipe '{entry.Name}' must be an object.");
                continue;
            }
            if (ProductionMethods.IsMethodEntry(entry.Value))
            {
                ProductionMethods.MergeEntry(entry.Name, entry.Value, errors);
                continue;
            }
            if (GameDataLoader.IsRemoved(entry.Value, $"common/production:{entry.Name}"))
            {
                Regional.RemoveAll(existing => string.Equals(existing.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
                National.RemoveAll(existing => string.Equals(existing.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
                continue;
            }
            var recipe = Read(entry.Name, entry.Value, errors);
            if (recipe is null) continue;
            // An override may move a recipe between scopes. Keep one ID, not both copies.
            Regional.RemoveAll(existing => existing.Id == recipe.Id);
            National.RemoveAll(existing => existing.Id == recipe.Id);
            (recipe.National ? National : Regional).Add(recipe);
        }

        UsedBuildingsStaffed.Clear();
        UsedBuildingsRaw.Clear();
        UsedDeposits.Clear();
        // Derive the slots from accepted recipes only. Validation and rejected overrides
        // cannot change the live runner's metadata or retain abandoned mod factors.
        foreach (var recipes in new[] { Regional, National })
            foreach (var recipe in recipes)
                foreach (var terms in new[] { recipe.Output, recipe.Demand })
                    foreach (var term in terms)
                        foreach (var slot in term.Factors)
                        {
                            if (slot >= FixedSlots + BuildingKinds * 2)
                            {
                                var good = (Commodity)(slot - FixedSlots - BuildingKinds * 2);
                                if (!UsedDeposits.Contains(good)) UsedDeposits.Add(good);
                            }
                            else if (slot >= FixedSlots)
                            {
                                var staffed = slot < FixedSlots + BuildingKinds;
                                var kind = slot - FixedSlots - (staffed ? 0 : BuildingKinds);
                                if (staffed && !UsedBuildingsStaffed.Contains(kind)) UsedBuildingsStaffed.Add(kind);
                                if (!UsedBuildingsRaw.Contains(kind)) UsedBuildingsRaw.Add(kind);
                            }
                        }

        if (bumpVersion) PublishCatalogVersionLocked();
    }

    /// <summary>
    /// Read a file's recipes and report what is wrong with them, without keeping any.
    ///
    /// For the bench, and for anything else that wants to know a mod is sound before the
    /// mod is live. Does not alter recipes or the runner's slot metadata.
    /// </summary>
    public static void Validate(JsonElement root, List<string> problems)
    {
        EnsureSlotCapacity();
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add("Production recipes must be an object keyed by recipe ID.");
            return;
        }
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                problems.Add($"Production recipe '{entry.Name}' must be an object.");
                continue;
            }
            if (ProductionMethods.IsMethodEntry(entry.Value))
            {
                ProductionMethods.ValidateEntry(entry.Name, entry.Value, problems);
                continue;
            }
            Read(entry.Name, entry.Value, problems);
        }
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
    }

    private static Recipe Read(string id, JsonElement value, List<string> errors)
    {
        if (!value.TryGetProperty("good", out var good) || good.ValueKind != JsonValueKind.String ||
            !CommodityCatalog.TryParse(good.GetString(), out var commodity))
        {
            errors?.Add($"Production recipe '{id}' does not name a good that exists.");
            return null;
        }

        var problems = new List<string>();
        var recipe = new Recipe { Id = id, Good = commodity };
        if (value.TryGetProperty("scope", out var scope))
        {
            if (scope.ValueKind != JsonValueKind.String ||
                !(string.Equals(scope.GetString(), "nation", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(scope.GetString(), "region", StringComparison.OrdinalIgnoreCase)))
                problems.Add($"Production recipe '{id}' scope must be 'region' or 'nation'.");
            else recipe.National = string.Equals(scope.GetString(), "nation", StringComparison.OrdinalIgnoreCase);
        }
        if (value.TryGetProperty("byproduct", out var secondary))
        {
            if (secondary.ValueKind is JsonValueKind.True or JsonValueKind.False)
                recipe.Byproduct = secondary.GetBoolean();
            else problems.Add($"Production recipe '{id}' expects a boolean byproduct.");
        }
        if (value.TryGetProperty("secondary_industry", out var industry))
        {
            if (industry.ValueKind is JsonValueKind.True or JsonValueKind.False)
                recipe.SecondaryIndustry = industry.GetBoolean();
            else problems.Add($"Production recipe '{id}' expects a boolean secondary_industry.");
            if (recipe.SecondaryIndustry && recipe.National)
                problems.Add($"Production recipe '{id}' must be regional for secondary_industry.");
        }
        recipe.Output = Terms(id, value, "output", problems);
        recipe.Demand = Terms(id, value, "demand", problems);
        recipe.Needs = Inputs(id, value, "needs", problems);
        recipe.Shortfall = Inputs(id, value, "shortfall", problems);
        if (recipe.Output.Length == 0 && recipe.Demand.Length == 0)
            problems.Add($"Production recipe '{id}' neither makes nor consumes anything.");
        errors?.AddRange(problems);
        return problems.Count == 0 ? recipe : null;
    }

    private static Term[] Terms(string id, JsonElement value, string property, List<string> errors)
    {
        if (!value.TryGetProperty(property, out var table)) return Array.Empty<Term>();
        if (table.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"Production recipe '{id}' {property} must be a factor-to-weight object.");
            return Array.Empty<Term>();
        }

        var terms = new List<Term>();
        foreach (var entry in table.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetSingle(out var weight) || !float.IsFinite(weight))
            {
                errors.Add($"Production recipe '{id}' {property}.{entry.Name} must be a finite number.");
                continue;
            }
            var factors = Factors(id, entry.Name, errors);
            if (factors is null) continue;
            terms.Add(new Term(factors, weight));
        }
        return terms.ToArray();
    }

    /// <summary>
    /// One term's factors, from `population*standard_of_living` to a bare building name.
    ///
    /// Multiplication is the only operator, which is not a limitation worth apologising for:
    /// every sum in the compiled version was a sum of products, and a sum of products is
    /// what the recipe's own table already is.
    /// </summary>
    private static int[] Factors(string id, string term, List<string> errors)
    {
        var pieces = term.Split('*', StringSplitOptions.TrimEntries);
        var slots = new int[pieces.Length];
        for (var index = 0; index < pieces.Length; index++)
        {
            var slot = Factor(pieces[index]);
            if (slot < 0)
            {
                errors?.Add($"Production recipe '{id}' asks for '{pieces[index]}', which is not a factor.");
                return null;
            }
            slots[index] = slot;
        }
        return slots;
    }

    private static int Factor(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "population": return SlotPopulation;
            case "urbanization": return SlotUrbanization;
            case "standard_of_living": return SlotStandardOfLiving;
            case "extraction_efficiency": return SlotExtractionEfficiency;
            case "timber_yield": return SlotTimberYield;
            case "output_factor": return SlotOutputFactor;
            case "projects": return SlotProjects;
            case "divisions": return SlotDivisions;
            case "divisions_at_war": return SlotDivisionsAtWar;
            case "hulls": return SlotHulls;
            case "gdp": return SlotGdp;
            case "production_capacity": return SlotProductionCapacity;
            case "arms_productivity": return SlotArmsProductivity;
            case "income": return SlotIncome;
        }

        if (name.StartsWith("deposit:", StringComparison.OrdinalIgnoreCase) &&
            CommodityCatalog.TryParse(name["deposit:".Length..], out var commodity))
        {
            if ((int)commodity >= CommodityKinds) return -1;
            return DepositSlot(commodity);
        }
        if (name.StartsWith("raw:", StringComparison.OrdinalIgnoreCase) &&
            BuildingCatalog.TryParse(name["raw:".Length..], out var unstaffed))
        {
            if ((int)unstaffed >= BuildingKinds) return -1;
            return RawSlot(unstaffed);
        }
        if (BuildingCatalog.TryParse(name, out var kind))
        {
            if ((int)kind >= BuildingKinds) return -1;
            return StaffedSlot(kind);
        }
        return -1;
    }

    private static (Commodity, float)[] Inputs(string id, JsonElement value, string property,
        List<string> errors)
    {
        if (!value.TryGetProperty(property, out var table)) return Array.Empty<(Commodity, float)>();
        if (table.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"Production recipe '{id}' {property} must be a good-to-floor object.");
            return Array.Empty<(Commodity, float)>();
        }

        var inputs = new List<(Commodity, float)>();
        foreach (var entry in table.EnumerateObject())
        {
            if (!CommodityCatalog.TryParse(entry.Name, out var commodity))
            {
                errors?.Add($"Production recipe '{id}' {property} names '{entry.Name}', which is not a good.");
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetSingle(out var floor) ||
                !float.IsFinite(floor) || floor < 0f || floor > 1f)
            {
                errors.Add($"Production recipe '{id}' {property}.{entry.Name} must be a finite floor between 0 and 1.");
                continue;
            }
            inputs.Add((commodity, floor));
        }
        return inputs.ToArray();
    }

    // ---------------------------------------------------------------- running -----------

    /// <summary>
    /// Every regional recipe, for one region.
    ///
    /// The slot table is filled first and only where some recipe asked: a world with no
    /// shipyards in any recipe never reads a shipyard count. Then each recipe is a sum of
    /// products over that table, which is the same arithmetic the compiled version did in
    /// the same order, through one level of indirection.
    /// </summary>
    public static void RunRegion(Nation nation, ScenarioState state, float outputFactor, ProductionAllocation allocation = null) =>
        RunRegion(nation, state, outputFactor, allocation, null);

    /// <summary>
    /// What every region of one country multiplies its recipes by, worked out once for the
    /// country instead of once for each of its regions: which quote a recipe's good has, how
    /// well each need turned up, what the price says about making more, and each shortfall.
    ///
    /// None of it is the region's. It is read from the country's quotes - last week's price
    /// and satisfaction, which the balance pass does not write (it writes production and
    /// demand) - and yet every recipe looked it all up again for every region: a quote by
    /// good, one more quote per need, a base price and a power for the supply response. Ten
    /// microseconds a region, 1,937 regions, and 90 ms of a market fortnight's 130 on a save
    /// from 2050. The factors are kept in the order OutputOf multiplies them in, so a region's
    /// output is the same product of the same numbers.
    ///
    /// Good for one country, between one <see cref="PrepareRegions"/> and the next, while
    /// nobody writes that country's prices or satisfaction. Scratch of the thread.
    /// </summary>
    internal sealed class RegionFactors
    {
        internal Nation Nation;
        internal int Recipes;
        internal bool Secondary;
        internal bool Matches(Nation nation, int count) => ReferenceEquals(Nation, nation) && Recipes == count;
        internal MarketQuote[] Quote = Array.Empty<MarketQuote>();
        /// <summary>Recipe i multiplies its output by Factor[First[i]] .. Factor[First[i + 1] - 1], in that order.</summary>
        internal int[] First = Array.Empty<int>();
        internal float[] Factor = Array.Empty<float>();
    }

    [ThreadStatic] private static RegionFactors _regionFactors;

    /// <summary>The country's factors for every regional recipe, as this week's quotes stand.</summary>
    internal static RegionFactors PrepareRegions(Nation nation, Defines defines = null, bool secondary = true,
        RegionFactors prepared = null)
    {
        prepared ??= _regionFactors ??= new RegionFactors();
        prepared.Nation = null;
        if (nation is null) return prepared;
        prepared.Secondary = secondary;
        var regions = Regions(secondary);
        var count = regions.Count;
        // Each table by its own length. First has one place more than there are recipes, for
        // the end of the last one, and it is written even when there are none: a catalogue a
        // mod has moved wholly to the country's scope has no regional recipe, and sized
        // together with Quote the two would both stay empty and the write below would fall
        // off the end - where RunRegion has always just returned.
        if (prepared.Quote.Length < count) prepared.Quote = new MarketQuote[count];
        if (prepared.First.Length < count + 1) prepared.First = new int[count + 1];
        var used = 0;
        for (var index = 0; index < count; index++)
        {
            var recipe = regions[index];
            prepared.First[index] = used;
            if (!nation.Market.TryGetValue(recipe.Good, out var quote)) { prepared.Quote[index] = null; continue; }
            prepared.Quote[index] = quote;
            if (recipe.Output.Length == 0) continue;
            var room = used + recipe.Needs.Length + recipe.Shortfall.Length + 1;
            if (prepared.Factor.Length < room) Array.Resize(ref prepared.Factor, Math.Max(room + 64, prepared.Factor.Length * 2));
            // The order of OutputOf: needs, then the supply response, then shortfalls.
            foreach (var need in recipe.Needs) prepared.Factor[used++] = Supplied(nation, need.Good, need.Floor);
            if (recipe.Shortfall.Length == 0) prepared.Factor[used++] = SupplyResponse(nation, quote, defines);
            foreach (var lack in recipe.Shortfall) prepared.Factor[used++] = Supplied(nation, lack.Good, lack.Floor) - 1f;
        }
        prepared.First[count] = used;
        prepared.Recipes = count;
        prepared.Nation = nation;
        return prepared;
    }

    /// <summary>
    /// The same pass for a caller that runs every region of one country in a row and has asked
    /// <see cref="PrepareRegions"/> for that country first. A row prepared for somebody else,
    /// or for another catalogue, is not used.
    /// </summary>
    internal static void RunRegion(Nation nation, ScenarioState state, float outputFactor, ProductionAllocation allocation,
        RegionFactors prepared, Defines defines = null)
    {
        var regions = Regions(prepared?.Secondary ?? true);
        if (regions.Count == 0) return;
        var slots = SlotsBuffer();
        var site = new ProductionSite(nation, state, outputFactor);
        FillRegion(slots, site, null);

        // ---- the government's hand on the economy -----------------------------------------
        //
        // War industry conversion: a share of the civilian industry counted above is
        // re-counted as arms industry, at the conversion efficiency the programme
        // declares. What is converted stops contributing to the recipes it used to and
        // starts contributing to the ones an arms plant feeds, which is the entire trade
        // in one move: the same week's clearing shows the arms rising and the consumer
        // goods falling, and nobody has to be told the country is on a war footing.
        //
        // The national market pass computes one allocation and shares it across regions.
        // Distribute converted capacity proportionally; never round once per province.
        allocation ??= ProductionProgramme.Allocate(new[] { state }, nation);
        ApplyConversion(slots, allocation);

        bool standalone = prepared is null;
        if (prepared is not null && !prepared.Matches(nation, regions.Count)) prepared = null;
        var gross = Run(regions, nation, slots, out var intermediateBurn, allocation, prepared, defines);
        if (nation?.ActiveProductionMethods is { Count: > 0 })
            gross += ProductionMethods.ApplyRegionMethodDeltas(nation, state, outputFactor, defines);
        state.RegionalOutputValue = gross;
        state.RegionalIntermediateBurn = intermediateBurn;
        if (standalone) site.ChargeOrders(slots, true);
    }

    private static void ApplyConversion(float[] slots, ProductionAllocation allocation)
    {
        if (allocation.Converted > 0 && allocation.RawCivilian > 0)
        {
            var civilian = slots[StaffedSlot(BuildingKind.CivilianIndustry)];
            slots[StaffedSlot(BuildingKind.CivilianIndustry)] = civilian * (1f - allocation.Converted / (float)allocation.RawCivilian);
            slots[StaffedSlot(BuildingKind.ArmsIndustry)] +=
                civilian * (allocation.ConvertedMilitary / (float)allocation.RawCivilian);
        }
    }

    // Match a method to purchases of its own building. Household terms,
    // other plants and a method's separate extra orders stay untouched.
    private static bool DirectInput(Term term, out BuildingKind kind)
    {
        kind = default;
        bool found = false;
        foreach (var factor in term.Factors)
        {
            int slot = factor - FixedSlots;
            if ((uint)slot >= (uint)(2 * BuildingKinds)) continue;
            var building = (BuildingKind)(slot % BuildingKinds);
            // A joint bill has no unique owner. Never apply two reductions
            // to it, nor the same reduction twice to a squared term.
            if (found && building != kind) return false;
            kind = building;
            found = true;
        }
        return found;
    }

    private static Dictionary<(BuildingKind, Commodity), List<Recipe>> _inputRows = new();

    private static void IndexInputRows()
    {
        var index = new Dictionary<(BuildingKind, Commodity), List<Recipe>>();
        foreach (var row in Regional)
            foreach (var term in row.Demand)
            {
                if (!DirectInput(term, out var kind)) continue;
                if (!index.TryGetValue((kind, row.Good), out var rows))
                    index[(kind, row.Good)] = rows = new();
                if (rows.Count == 0 || rows[^1] != row) rows.Add(row);
            }
        Volatile.Write(ref _inputRows, index);
    }

    private static float AdjustedInput(Nation nation, Commodity good, Term term, float amount)
    {
        if (amount <= 0f || nation.ActiveProductionMethods is not { Count: > 0 } ||
            !DirectInput(term, out var kind)) return amount;
        var method = ProductionMethods.ActiveFor(nation, kind);
        if (method is null || method.IsDefault) return amount;
        foreach (var (item, scale) in method.DemandScales)
            if (item == good) return amount * scale;
        return amount;
    }

    private static float DemandOf(Recipe row, Nation nation, float[] slots)
    {
        float sum = 0f;
        foreach (var term in row.Demand)
            sum += AdjustedInput(nation, row.Good, term, term.Of(slots));
        return MathF.Max(0f, sum);
    }

    // Method-specific orders are separate from recipe terms. The two
    // production engines already request the positive quantities. Price
    // those once, at the same opening quotes as regular intermediate goods.
    private readonly record struct MethodOrder(ProductionMethodDefinition Method, float Staffed, float Energy)
    {
        public float Quantity(Commodity good)
        {
            float amount = good == Commodity.Energy ? Energy : 0f;
            foreach (var (item, unit) in Method.ExtraInputs)
                if (item == good) amount += Staffed * unit;
            return amount;
        }

        public float ChargeTo(Nation nation)
        {
            var order = this;
            if (Energy < 0f && nation.Market.TryGetValue(Commodity.Energy, out var energy))
            {
                if (-Energy > energy.Demand) order = this with { Energy = -MathF.Max(0f, energy.Demand) };
                energy.Demand = MathF.Max(0f, energy.Demand + order.Energy);
            }
            return order.Price(nation);
        }

        public float Price(Nation nation, List<(Commodity Good, float Amount)> uses = null)
        {
            if (Method is null) return 0f;
            float bill = 0f;
            void Add(Commodity good, float amount)
            {
                if (amount == 0f || !nation.Market.TryGetValue(good, out var quote)) return;
                if (uses is not null) Accumulate(uses, good, amount);
                bill += amount * MathF.Max(0f, quote.Price);
            }
            Add(Commodity.Energy, Energy);
            foreach (var (good, unit) in Method.ExtraInputs) Add(good, Staffed * unit);
            return bill;
        }
    }

    // The same regional staffing and quotes drive the weekly pass and its previews.
    private readonly struct ProductionSite
    {
        public readonly Nation Nation;
        public readonly ScenarioState State;
        public readonly float Factor;

        public ProductionSite(Nation nation, ScenarioState state, float factor)
        {
            Nation = nation;
            State = state;
            Factor = factor;
        }

        public MethodOrder OrderFor(ProductionMethodDefinition method, float staffed, float[] slots, bool secondary)
        {
            float energy = staffed * ProductionMethods.BaseEnergyLoad(method.Building) * (method.EnergyMultiplier - 1f);
            if (energy >= 0f) return new(method, staffed, energy);

            // An efficiency saving cannot cancel household power or another plant's bill.
            float own = PurchasedEnergy(method.Building, slots, secondary);
            return new(method, staffed, MathF.Max(-own, energy));
        }

        private float PurchasedEnergy(BuildingKind building, float[] slots, bool secondary)
        {
            var index = Volatile.Read(ref _inputRows);
            if (!index.TryGetValue((building, Commodity.Energy), out var rows)) return 0f;
            float own = 0f;
            foreach (var row in rows)
            {
                if (row.SecondaryIndustry && !secondary) continue;
                own = AddIntermediateInputs(row, slots, own, building);
            }
            return own;
        }

        // Carry the running sum across energy recipes to preserve the original order of additions.
        public float AddIntermediateInputs(Recipe row, float[] slots, float quantity, BuildingKind? owner = null)
        {
            foreach (var term in row.Demand)
            {
                if (!term.IsIntermediateInput) continue;
                if (owner.HasValue && !BelongsTo(term, owner.Value)) continue;
                quantity += MathF.Max(0f, AdjustedInput(Nation, row.Good, term, term.Of(slots)));
            }
            return quantity;
        }

        private static bool BelongsTo(Term term, BuildingKind building) =>
            DirectInput(term, out var owner) && owner == building;

        public void ChargeOrders(float[] slots, bool secondary)
        {
            if (Factor <= 0f || Nation?.ActiveProductionMethods is not { Count: > 0 } active) return;
            if (Regions(secondary).Count == 0) return;
            float bill = State.RegionalIntermediateBurn;
            foreach (var id in active.Values)
                if (TryOrder(id, slots, secondary, out var order)) bill += order.ChargeTo(Nation);
            State.RegionalIntermediateBurn = MathF.Max(0f, bill);
        }

        private bool TryOrder(string id, float[] slots, bool secondary, out MethodOrder order)
        {
            order = default;
            if (ProductionMethods.Find(id) is not { IsDefault: false } method) return false;
            int count = State.Buildings.GetValueOrDefault(method.Building);
            if (count <= 0) return false;
            float staffed = count * CivilianSites.LevelSize(State, method.Building) * Factor;
            order = OrderFor(method, staffed, slots, secondary);
            return true;
        }

        public void AdjustDemand(Recipe row, float[] slots)
        {
            if (!Nation.Market.TryGetValue(row.Good, out var quote)) return;
            float before = 0f, after = 0f, useDelta = 0f;
            foreach (var term in row.Demand)
            {
                float amount = term.Of(slots);
                float adjusted = AdjustedInput(Nation, row.Good, term, amount);
                before += amount;
                after += adjusted;
                if (term.IsIntermediateInput) useDelta += adjusted - amount;
            }
            float delta = MathF.Max(0f, after) - MathF.Max(0f, before);
            if (delta != 0f) quote.Demand = MathF.Max(0f, quote.Demand + delta);
            if (useDelta != 0f)
                State.RegionalIntermediateBurn = MathF.Max(0f, State.RegionalIntermediateBurn + useDelta * MathF.Max(0f, quote.Price));
        }

        public double Balance(Campaign campaign, Commodity good, MarketQuote quote, float[] slots)
        {
            double balance = 0;
            foreach (var recipe in Regions(Secondary(campaign)))
            {
                if (recipe.Good != good) continue;
                if (recipe.Output.Length != 0)
                    balance += OutputOf(recipe, Nation, quote, slots, campaign.Defines);
                if (recipe.Demand.Length != 0)
                    balance -= DemandOf(recipe, Nation, slots);
            }
            return balance;
        }
    }

    // Previews own both tables so a market calculation on another thread cannot overwrite them.
    private readonly struct BuildingPreview
    {
        public readonly float[] Before, After;
        private readonly Campaign _campaign;
        private readonly ProductionSite _site;
        private readonly BuildingKind _kind;

        public BuildingPreview(Campaign campaign, ProductionSite site, BuildingKind kind)
        {
            _campaign = campaign;
            _site = site;
            _kind = kind;
            Before = new float[SlotCount];
            After = new float[SlotCount];
            FillRegion(Before, site, null, campaign);
            FillRegion(After, site, kind, campaign);
        }

        public void AddNeeds(Recipe recipe, float made, List<Commodity> needs)
        {
            // A farm still depends on fertiliser in a week when all its delivery arrived.
            if (!(MathF.Abs(made) > 1e-5f || Mentions(recipe.Output, StaffedSlot(_kind), RawSlot(_kind), -1))) return;
            IncludeGoods(recipe.Needs, needs);
            IncludeGoods(recipe.Shortfall, needs);
        }

        private static void IncludeGoods((Commodity Good, float Floor)[] inputs, List<Commodity> goods)
        {
            foreach (var input in inputs)
                if (!goods.Contains(input.Good)) goods.Add(input.Good);
        }

        public void AddDemand(Recipe recipe, List<(Commodity Good, float Amount)> uses)
        {
            if (recipe.Demand.Length == 0) return;
            var used = DemandOf(recipe, _site.Nation, After) - DemandOf(recipe, _site.Nation, Before);
            if (MathF.Abs(used) > 1e-5f) Accumulate(uses, recipe.Good, used);
        }

        public MethodOrder NextOrder(bool secondary)
        {
            if (Regions(secondary).Count == 0 || _site.Nation.ActiveProductionMethods is not { Count: > 0 }) return default;
            if (ProductionMethods.ActiveFor(_site.Nation, _kind) is not { IsDefault: false } method) return default;
            float factor = After[SlotOutputFactor];
            float extra = CivilianSites.OrderSize(_campaign, _site.Nation, _site.State, _kind) * factor;
            if (method.EnergyMultiplier >= 1f) return _site.OrderFor(method, extra, After, secondary);

            float existing = _site.State.Buildings.GetValueOrDefault(_kind) * CivilianSites.LevelSize(_site.State, _kind) * factor;
            var current = _site.OrderFor(method, existing, Before, secondary);
            var next = _site.OrderFor(method, existing + extra, After, secondary);
            return new(method, extra, next.Energy - current.Energy);
        }
    }

    [ThreadStatic] private static List<Recipe> _changedInputs;
    [ThreadStatic] private static List<BuildingKind> _changedKinds;

    // Both production engines have completed the ordinary regional and national
    // calculations. Apply each affected row once using the same staffed slots,
    // including diminishing returns, conversion, war damage and method bonuses.
    internal static void ApplyDemandScales(Campaign campaign, Nation nation,
        ReadOnlySpan<ScenarioState> states, float outputFactor, ProductionAllocation allocation)
    {
        if (nation.ActiveProductionMethods is { Count: > 0 })
            ScaleMethodInputs(campaign, nation, states, outputFactor, allocation);
        TraceProduction(campaign, nation, states, outputFactor);
    }

    // Implemented by SimBench alone. The compilers for the game and regular
    // test assemblies omit this call and its arguments, including on Android.
    static partial void TraceProduction(Campaign campaign, Nation nation,
        ReadOnlySpan<ScenarioState> states, float outputFactor);

    // The lists belong to this thread and are reused. Keep first-match order for
    // both methods and recipes so the floating-point additions stay deterministic.
    private readonly struct MethodChanges
    {
        public readonly List<Recipe> Rows;
        private readonly List<BuildingKind> _buildings;
        public readonly bool Bills;
        private readonly bool _savings;
        public bool HasWork => Rows.Count != 0 || Bills;
        public bool NeedsSlots => _savings || Rows.Count > 0;

        public MethodChanges(Campaign campaign, Nation nation)
        {
            var active = nation.ActiveProductionMethods;
            var index = Volatile.Read(ref _inputRows);
            Rows = _changedInputs ??= new();
            _buildings = _changedKinds ??= new();
            Rows.Clear();
            _buildings.Clear();
            Bills = false;
            _savings = false;
            foreach (var (_, id) in active)
            {
                if (ProductionMethods.Find(id) is not { IsDefault: false } method) continue;
                if (method.EnergyMultiplier != 1f || method.ExtraInputs.Length > 0)
                {
                    Bills = true;
                    _savings |= method.EnergyMultiplier < 1f;
                    Include(method.Building);
                }
                IncludeScales(campaign, method, index);
            }
        }

        private void IncludeScales(Campaign campaign, ProductionMethodDefinition method,
            Dictionary<(BuildingKind, Commodity), List<Recipe>> index)
        {
            foreach (var (item, _) in method.DemandScales)
                if (index.TryGetValue((method.Building, item), out var rows))
                    IncludeRows(campaign, method.Building, rows);
        }

        private void Include(BuildingKind building)
        {
            if (!_buildings.Contains(building)) _buildings.Add(building);
        }

        private void IncludeRows(Campaign campaign, BuildingKind building, List<Recipe> rows)
        {
            Include(building);
            foreach (var row in rows)
            {
                if (row.SecondaryIndustry && !Secondary(campaign)) continue;
                if (!Rows.Contains(row)) Rows.Add(row);
            }
        }

        public bool Affects(ScenarioState state, ProductionAllocation allocation)
        {
            if (state.Buildings.Count == 0) return false;
            foreach (var kind in _buildings)
            {
                if (state.Buildings.ContainsKey(kind)) return true;
                if (kind != BuildingKind.ArmsIndustry) continue;
                if (allocation.Converted > 0 && state.Buildings.ContainsKey(BuildingKind.CivilianIndustry)) return true;
            }
            return false;
        }
    }

    private static void ScaleMethodInputs(Campaign campaign, Nation nation,
        ReadOnlySpan<ScenarioState> states, float outputFactor, ProductionAllocation allocation)
    {
        var changes = new MethodChanges(campaign, nation);
        if (!changes.HasWork) return;
        var slots = SlotsBuffer();
        foreach (var state in states)
        {
            if (!changes.Affects(state, allocation)) continue;
            var factor = outputFactor * WarDamage.OutputFactor(campaign, nation, state) *
                HeldRegions.WorkedAt(campaign, nation, state);
            var site = new ProductionSite(nation, state, factor);
            if (changes.NeedsSlots)
            {
                FillRegion(slots, site, null);
                ApplyConversion(slots, allocation);
            }
            foreach (var row in changes.Rows) site.AdjustDemand(row, slots);
            if (changes.Bills) site.ChargeOrders(slots, Secondary(campaign));
        }
        changes.Rows.Clear();
    }

    private static float IncomeFactor(Nation nation) =>
        nation is not null && float.IsFinite(nation.IncomeFactor) && nation.IncomeFactor > 0f ? nation.IncomeFactor : 1f;

    /// <summary>
    /// The region's half of the slot table: its people, its buildings - with
    /// <paramref name="plusOne"/> counted once more, for the build list's "what would one more
    /// do" - its deposits, and the two compound factors built out of them. Everything but the
    /// government's hand, which RunRegion applies on top.
    /// </summary>
    private static void FillRegion(float[] slots, ProductionSite site, BuildingKind? plusOne, Campaign preview = null)
    {
        var nation = site.Nation;
        var state = site.State;
        float outputFactor = site.Factor;
        // National inputs in the shared buffer must not carry into regional recipes.
        // Every building and deposit a live recipe reads is written below, including zeros.
        // Conversion and production lines can also use these two unlisted building inputs.
        Array.Clear(slots, 0, FixedSlots);
        slots[StaffedSlot(BuildingKind.CivilianIndustry)] = 0f;
        slots[StaffedSlot(BuildingKind.ArmsIndustry)] = 0f;
        int Count(BuildingKind kind) =>
            state.Buildings.GetValueOrDefault(kind) + (plusOne == kind ? 1 : 0);

        slots[SlotPopulation] = state.Population / 1_000_000f;
        slots[SlotUrbanization] = state.Urbanization;
        slots[SlotStandardOfLiving] = state.StandardOfLiving;
        slots[SlotOutputFactor] = outputFactor;
        slots[SlotIncome] = IncomeFactor(nation);

        var hasMethods = nation?.ActiveProductionMethods is { Count: > 0 };
        var scale = new EconomyValueAdded.BuildingScale(state, preview?.Defines ?? _defines, proposed: CivilianSites.OrderSize(preview, nation, state, plusOne));
        foreach (var kind in UsedBuildingsRaw)
            slots[FixedSlots + BuildingKinds + kind] = scale.EffectiveUnits((BuildingKind)kind, Count((BuildingKind)kind));
        foreach (var kind in UsedBuildingsStaffed)
        {
            var methodFactor = hasMethods ? ProductionMethods.EffectiveOutputFactor(nation, (BuildingKind)kind) : 1f;
            slots[FixedSlots + kind] = slots[FixedSlots + BuildingKinds + kind] * outputFactor * methodFactor;
        }
        foreach (var commodity in UsedDeposits)
            slots[DepositSlot(commodity)] = state.ResourceDeposits.GetValueOrDefault(commodity);

        // Read straight from the region (with regional diminishing returns) rather than from the table,
        // because the two compound factors below are built out of them whether or not any recipe named them.
        var infrastructure = scale.EffectiveUnits(BuildingKind.Infrastructure, Count(BuildingKind.Infrastructure));
        var extraction = scale.EffectiveUnits(BuildingKind.ExtractionIndustry, Count(BuildingKind.ExtractionIndustry));
        var agriculture = scale.EffectiveUnits(BuildingKind.Agriculture, Count(BuildingKind.Agriculture));
        var extractionMethod = hasMethods
            ? ProductionMethods.EffectiveOutputFactor(nation, BuildingKind.ExtractionIndustry)
            : 1f;
        slots[SlotExtractionEfficiency] =
            (0.32f + extraction * 0.72f * extractionMethod + infrastructure * 0.11f) * outputFactor;
        slots[SlotTimberYield] =
            0.55f + agriculture * outputFactor * 0.06f +
            extraction * 0.20f;
    }

    private static bool CanPreview(Nation nation, ScenarioState state, BuildingKind kind) =>
        nation is not null && state is not null && (int)kind < BuildingKinds;

    /// <summary>
    /// What one more of a building would make and burn in this region each week, at this week's
    /// staffing, prices and supply: every regional recipe worked out twice - as the region
    /// stands, and with the building added - and the difference kept. The same arithmetic the
    /// market runs (OutputOf), so an input in short supply, a glutted price or a mine's richer
    /// seams all show up in the answer, and a recipe a mod adds describes itself.
    ///
    /// Before the government's hand: a war-industry conversion or a production line moves what
    /// a factory makes between goods, and this is the plant at its own footing.
    ///
    /// <paramref name="makes"/> gets every good whose output rises, <paramref name="uses"/>
    /// every good whose demand rises, largest first; <paramref name="needs"/> the goods it does
    /// not consume but cannot work without (a recipe's needs and shortfalls), which is how a
    /// smelter "drinks electricity" without buying any. Returns the weekly market value of what
    /// it makes, at this week's prices.
    /// </summary>
    public static float Marginal(Nation nation, ScenarioState state, BuildingKind kind, float outputFactor,
        List<(Commodity Good, float Amount)> makes, List<(Commodity Good, float Amount)> uses, List<Commodity> needs,
        bool unfiltered = false, bool secondary = true) =>
        Marginal(nation, state, kind, outputFactor, makes, uses, needs, unfiltered, secondary, null);

    internal static float Marginal(Nation nation, ScenarioState state, BuildingKind kind, float outputFactor,
        List<(Commodity Good, float Amount)> makes, List<(Commodity Good, float Amount)> uses, List<Commodity> needs,
        bool unfiltered, bool secondary, Campaign preview)
    {
        makes.Clear();
        uses.Clear();
        needs.Clear();
        if (!CanPreview(nation, state, kind)) return 0f;
        var addition = new BuildingPreview(preview, new ProductionSite(nation, state, outputFactor), kind);
        var before = addition.Before;
        var after = addition.After;

        var value = 0f;
        foreach (var recipe in Regions(secondary))
        {
            if (!nation.Market.TryGetValue(recipe.Good, out var quote)) continue;
            if (recipe.Output.Length > 0)
            {
                var made = OutputOf(recipe, nation, quote, after) - OutputOf(recipe, nation, quote, before);
                if (MathF.Abs(made) > 1e-5f)
                {
                    Accumulate(makes, recipe.Good, made);
                    value += made * MathF.Max(0f, quote.Price);
                }
                addition.AddNeeds(recipe, made, needs);
            }
            addition.AddDemand(recipe, uses);
        }
        addition.NextOrder(secondary).Price(nation, uses);
        // Era previews apply their own units and restrictions before formatting the rows.
        if (unfiltered) return value;
        makes.RemoveAll(entry => entry.Amount <= 0.005f);
        uses.RemoveAll(entry => entry.Amount <= 0.005f);
        makes.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        uses.Sort((a, b) => b.Amount.CompareTo(a.Amount));
        // A need it also buys is already on the bill; name it once.
        needs.RemoveAll(good => uses.Exists(entry => entry.Good == good));
        return MathF.Max(0f, value);
    }

    /// <summary>
    /// Weekly market value of intermediate inputs burned by one additional building in this region
    /// (excluding household final demand terms). Strictly read-only for <see cref="ConstructionRoiEstimate"/>.
    /// </summary>
    public static float MarginalIntermediateBurn(Nation nation, ScenarioState state, BuildingKind kind, float outputFactor, bool secondary = true) =>
        MarginalIntermediateBurn(nation, state, kind, outputFactor, secondary, null);

    internal static float MarginalIntermediateBurn(Nation nation, ScenarioState state, BuildingKind kind, float outputFactor, bool secondary, Campaign preview)
    {
        if (!CanPreview(nation, state, kind)) return 0f;
        var site = new ProductionSite(nation, state, outputFactor);
        var addition = new BuildingPreview(preview, site, kind);
        var burnBefore = ComputeIntermediateBurn(Regions(secondary), site, addition.Before);
        var burnAfter = ComputeIntermediateBurn(Regions(secondary), site, addition.After);
        var orders = addition.NextOrder(secondary);
        return MathF.Max(0f, burnAfter - burnBefore + orders.Price(nation));
    }

    private static float ComputeIntermediateBurn(List<Recipe> recipes, ProductionSite site, float[] slots)
    {
        var nation = site.Nation;
        var burn = 0f;
        for (var i = 0; i < recipes.Count; i++)
        {
            var recipe = recipes[i];
            if (recipe.Demand.Length == 0) continue;
            if (!nation.Market.TryGetValue(recipe.Good, out var quote)) continue;
            var price = MathF.Max(0f, quote.Price);
            if (price <= 0f) continue;
            var units = site.AddIntermediateInputs(recipe, slots, 0f);
            burn += units * price;
        }
        return MathF.Max(0f, burn);
    }

    // The builder must distinguish producing a good from relieving its shortage.
    // Compare the same two regional states as Marginal, before UI rounding or its
    // 0.005 display cutoff. No quote, recipe or regional data is written.
    internal static double ShortageRelief(Campaign campaign, Nation nation, ScenarioState state,
        BuildingKind kind, Commodity good)
    {
        if (!nation.Market.TryGetValue(good, out var quote)) return 0;
        var factor = MarketSystem.RegionOutputFactor(campaign, nation, state);
        var site = new ProductionSite(nation, state, factor);
        var slots = SlotsBuffer();
        double Balance(BuildingKind? extra)
        {
            FillRegion(slots, site, extra, campaign);
            double balance = site.Balance(campaign, good, quote, slots);
            if (nation.ActiveProductionMethods is { Count: > 0 } &&
                ProductionMethods.ActiveFor(nation, kind) is { IsDefault: false } method)
            {
                float units = state.Buildings.GetValueOrDefault(kind) * CivilianSites.LevelSize(state, kind);
                if (extra.HasValue) units += CivilianSites.OrderSize(campaign, nation, state, kind);
                balance -= site.OrderFor(method, units * factor, slots, Secondary(campaign)).Quantity(good);
            }
            return balance;
        }
        return Balance(kind) - Balance(null);
    }

    private static void Accumulate(List<(Commodity Good, float Amount)> list, Commodity good, float amount)
    {
        for (var index = 0; index < list.Count; index++)
        {
            if (list[index].Good != good) continue;
            list[index] = (good, list[index].Amount + amount);
            return;
        }
        list.Add((good, amount));
    }

    // Use the physical scale of upkeep once. The historical market already
    // replaces part of the full order with a cheaper basket. Correct the
    // project input before that transfer, using base prices, once per pass.
    internal static float SiteMaterialShare(Campaign campaign)
    {
        if (campaign?.Defines is not { AdaptiveBuildingScaleEnabled: true, HistoricalSiteMaterialsEnabled: true } ||
            !HistoricalMarkets.UsesHistoricalUnits(campaign)) return 1f;
        var target = MathF.Min(1f, EconomyValueAdded.EraProductivityScale(campaign));
        var era = campaign.HistoricalEra;
        if (target >= 1f || HistoricalMarkets.FullyOpen(era)) return target;

        return ProjectInputShare(era, target);
    }

    private static float ProjectInputShare(LateModernEra era, float target)
    {
        double full = 0d, opened = 0d;
        foreach (var recipe in National)
            foreach (var term in recipe.Demand)
            {
                if (term.Factors is not [SlotProjects] || term.Weight <= 0f) continue;
                float price = CommodityCatalog.Get(recipe.Good).BasePrice;
                full += (double)term.Weight * price;
                opened += (double)term.Weight * HistoricalMarkets.OpeningBasePrice(era, recipe.Good, price);
            }
        return opened > 0d ? (float)Math.Min(1d, target * full / opened) : 1f;
    }

    /// <summary>What a country as a whole makes and spends, once, after its regions.</summary>
    public static void RunNation(Nation nation, float projects, float divisions, float hulls, bool atWar, Defines defines = null)
    {
        if (National.Count == 0) return;
        var slots = SlotsBuffer();
        Array.Clear(slots, 0, SlotCount);
        slots[SlotProjects] = projects;
        slots[SlotDivisions] = divisions;
        slots[SlotDivisionsAtWar] = atWar ? divisions : 0f;
        slots[SlotHulls] = hulls;
        slots[SlotGdp] = nation.Gdp;
        slots[SlotProductionCapacity] = ProductionCapacity.Of(nation);
        slots[SlotArmsProductivity] = M.Clamp(nation.Productivity, 0.55f, 1.55f);
        Run(National, nation, slots, out _, null, null, defines);
    }

    private static float Run(List<Recipe> recipes, Nation nation, float[] slots, out float intermediateBurn, ProductionAllocation allocation = null,
        RegionFactors prepared = null, Defines defines = null)
    {
        // Production lines, worked out here because this is the one place every recipe of a
        // pass goes through. A line scales its pool's factory term of its own good's
        // recipes; a good with no line scales by what the lines have left; a country with
        // no lines at all skips the whole step and runs exactly as it always did. The
        // national pass never applies lines - the recipes there are a country's upkeep and
        // its construction bill, not its industry.
        var applyLines = allocation is not null && nation.ProductionLines.Count > 0;
        var civilianSlot = StaffedSlot(BuildingKind.CivilianIndustry);
        var civilianBase = applyLines ? slots[civilianSlot] : 0f;
        var militarySlot = StaffedSlot(BuildingKind.ArmsIndustry);
        var militaryBase = applyLines ? slots[militarySlot] : 0f;
        var grossValue = 0f;
        var regional = !ReferenceEquals(recipes, National);
        intermediateBurn = 0f;

        for (var index = 0; index < recipes.Count; index++)
        {
            var recipe = recipes[index];
            MarketQuote quote;
            if (prepared is not null)
            {
                quote = prepared.Quote[index];
                if (quote is null) continue;
            }
            else if (!nation.Market.TryGetValue(recipe.Good, out quote)) continue;

            if (applyLines)
            {
                slots[civilianSlot] = civilianBase * allocation.Fraction(recipe.Good, ProductionPool.Civilian);
                slots[militarySlot] = militaryBase * allocation.Fraction(recipe.Good, ProductionPool.Military);
            }

            if (recipe.Output.Length > 0)
            {
                float output;
                if (prepared is not null)
                {
                    // OutputOf, with its factors read from the country's row instead of looked up.
                    output = recipe.Sum(recipe.Output, slots);
                    for (var factor = prepared.First[index]; factor < prepared.First[index + 1]; factor++)
                        output *= prepared.Factor[factor];
                    if (recipe.Shortfall.Length == 0) output = MathF.Max(0f, output);
                }
                else output = OutputOf(recipe, nation, quote, slots, defines);
                quote.Production += output;
                grossValue += output * MathF.Max(0f, quote.Price);
            }

            if (applyLines)
            {
                slots[civilianSlot] = civilianBase;
                slots[militarySlot] = militaryBase;
            }
            // Input recipes describe all working factories, not a production line for
            // that input. Assigning machinery must not erase their coal/iron demand.
            if (recipe.Demand.Length == 0) continue;
            if (!regional)
            {
                quote.Demand += MathF.Max(0f, recipe.Sum(recipe.Demand, slots));
                continue;
            }

            // Share the prepared quote and the exact term values with regional GDP.
            // Clamp total demand once, but intermediate inputs individually, in recipe order.
            var demand = 0f;
            var units = 0f;
            foreach (var term in recipe.Demand)
            {
                var amount = term.Of(slots);
                // Standalone regional calls have no national post-pass.
                if (prepared is null) amount = AdjustedInput(nation, recipe.Good, term, amount);
                demand += amount;
                if (term.IsIntermediateInput) units += MathF.Max(0f, amount);
            }
            quote.Demand += MathF.Max(0f, demand);
            var price = MathF.Max(0f, quote.Price);
            if (price > 0f) intermediateBurn += units * price;
        }
        return MathF.Max(0f, grossValue);
    }

    /// <summary>
    /// One recipe's output this week: its terms, scaled by how well its needs turned up, by what
    /// the price says about making more (SupplyResponse), and by any shortfall it suffers.
    /// </summary>
    private static float OutputOf(Recipe recipe, Nation nation, MarketQuote quote, float[] slots, Defines defines = null)
    {
        var output = recipe.Sum(recipe.Output, slots);
        foreach (var need in recipe.Needs) output *= Supplied(nation, need.Good, need.Floor);
        // What the price says about making more of it (SupplyResponse).
        if (recipe.Shortfall.Length == 0 && nation is not null) output *= SupplyResponse(nation, quote, defines);
        foreach (var lack in recipe.Shortfall) output *= Supplied(nation, lack.Good, lack.Floor) - 1f;
        // A recipe with a shortfall term is a penalty by construction and may go
        // below zero; anything else may not, because a factory does not un-make
        // things when it is short of coal.
        return recipe.Shortfall.Length > 0 ? output : MathF.Max(0f, output);
    }

    /// <summary>
    /// How hard a country's producers work a good: last week's price against the good's base, to
    /// SupplyResponseElasticity, within SupplyResponseMinimum and SupplyResponseMaximum. Every
    /// plant used to run flat out whatever the price, so a glut fed itself - the world made four
    /// times the missiles and twice the phosphates it wanted at the floor price for years. Now a
    /// glutted good idles part of its plant and a scarce one runs it past its rating, which is
    /// what keeps a market near clearing and a price worth reading.
    /// </summary>
    /// <summary>The campaign's defines for the market pass under way, set by MarketSystem; null runs every plant flat out.</summary>
    [ThreadStatic] private static Defines _defines;
    internal static Defines Defines { get => _defines; set => _defines = value; }

    internal static float SupplyResponse(Nation nation, MarketQuote quote, Defines defines = null)
    {
        var d = defines ?? _defines;
        // The outlet rule's factor for the week, where it has run (ProductionOutlet): never below
        // the price response, and above it while the output pays and has somewhere to go.
        if (d is not null && d.OutletEnabled && quote.Outlet > 0f) return quote.Outlet;
        return ProductionOutlet.PriceResponse(d, quote);
    }

    /// <summary>
    /// The goods each good's recipes need or fall short of, by good: what its plants buy in, for
    /// the outlet rule's margin. Built once per catalogue, on the market week's single thread.
    /// </summary>
    internal static Commodity[][] InputsByGood(int size, bool secondary = true)
    {
        ref var cache = ref (secondary ? ref _inputsByGood : ref _primaryInputs);
        var existing = Volatile.Read(ref cache);
        if (existing is not null && existing.Length >= size) return existing;
        var sets = new List<Commodity>[size];
        foreach (var list in new[] { Regions(secondary), National })
            foreach (var recipe in list)
            {
                var g = (int)recipe.Good;
                if ((uint)g >= (uint)size || recipe.Output.Length == 0) continue;
                var set = sets[g] ??= new List<Commodity>();
                foreach (var need in recipe.Needs) if (need.Good != recipe.Good && !set.Contains(need.Good)) set.Add(need.Good);
                foreach (var lack in recipe.Shortfall) if (lack.Good != recipe.Good && !set.Contains(lack.Good)) set.Add(lack.Good);
            }
        var table = new Commodity[size][];
        for (var g = 0; g < size; g++) table[g] = sets[g]?.ToArray() ?? Array.Empty<Commodity>();
        Volatile.Write(ref cache, table);
        return table;
    }

    private static Commodity[][] _inputsByGood;
    private static Commodity[][] _primaryInputs;
    private static int _catalogVersion;
    private static readonly object CatalogSync = new();
    private static CompiledCatalogSnapshot _compiledSnap, _primarySnapshot;

    internal static int CatalogVersion => Volatile.Read(ref _catalogVersion);
    internal static int CurrentSlotCount => SlotCount;
    internal static int RegionalRecipeCount => Regional.Count;

    internal sealed class CompiledCatalogSnapshot
    {
        public int Version;
        public bool IsNativeCompatible;
        public string FallbackReason = "";
        public int SlotCount;
        public int BuildingKinds;
        public int CommodityKinds;
        public ushort[] UsedRaw = Array.Empty<ushort>();
        public ushort[] UsedStaffed = Array.Empty<ushort>();
        public ushort[] UsedDeposits = Array.Empty<ushort>();
        public ushort[] RegionalGoods = Array.Empty<ushort>();
        public bool[] GoodNeedsSupplyResponse = Array.Empty<bool>();
        public Kernels.NativeProductionStage.CompiledRecipeDesc[] RegionalRecipes = Array.Empty<Kernels.NativeProductionStage.CompiledRecipeDesc>();
        public Kernels.NativeProductionStage.CompiledRecipeDesc[] NationalRecipes = Array.Empty<Kernels.NativeProductionStage.CompiledRecipeDesc>();
        public Kernels.NativeProductionStage.CompiledTermDesc[] Terms = Array.Empty<Kernels.NativeProductionStage.CompiledTermDesc>();
        public ushort[] TermFactors = Array.Empty<ushort>();
        public Kernels.NativeProductionStage.CompiledGoodFloor[] Needs = Array.Empty<Kernels.NativeProductionStage.CompiledGoodFloor>();
        public Kernels.NativeProductionStage.CompiledGoodFloor[] Shortfalls = Array.Empty<Kernels.NativeProductionStage.CompiledGoodFloor>();
    }

    private static void PublishCatalogVersionLocked()
    {
        // Writers have already invalidated the old snapshot under CatalogSync.
        // Compile at first use only, so C#-only worlds pay no native catalog cost.
        _primaryRegions = Regional.FindAll(static r => !r.SecondaryIndustry);
        IndexInputRows();
        ProductionMethods.PublishAiChoices();
        var producers = new ProducerMasks(new bool[BuildingKinds], new bool[BuildingKinds]);
        // Match RolesOf: a staffed or raw output factor counts, as does a mine's
        // extraction efficiency. Input bills and deposits alone do not make a producer.
        foreach (var recipes in new[] { Regional, National })
            foreach (var recipe in recipes)
                foreach (var term in recipe.Output)
                    foreach (var slot in term.Factors)
                    {
                        int kind;
                        if (slot == SlotExtractionEfficiency) kind = (int)BuildingKind.ExtractionIndustry;
                        else if (slot >= FixedSlots && slot < FixedSlots + 2 * BuildingKinds)
                            kind = (slot - FixedSlots) % BuildingKinds;
                        else continue;
                        producers.All[kind] = true;
                        if (!recipe.SecondaryIndustry) producers.Primary[kind] = true;
                    }
        Volatile.Write(ref _producerMasks, producers);
        Volatile.Write(ref _primarySnapshot, null);
        Volatile.Write(ref _inputsByGood, null);
        Volatile.Write(ref _primaryInputs, null);
        Interlocked.Increment(ref _catalogVersion);
    }

    // Native uploads and construction caches must distinguish the two
    // views, including when the same worker alternates between worlds.
    internal static int VersionFor(bool secondary) => secondary ? CatalogVersion : CatalogVersion ^ (1 << 30);

    internal static CompiledCatalogSnapshot GetCompiledSnapshot(bool secondary = true)
    {
        ref var cache = ref (secondary ? ref _compiledSnap : ref _primarySnapshot);
        var snap = Volatile.Read(ref cache);
        if (snap is not null && snap.Version == VersionFor(secondary))
            return snap;

        lock (CatalogSync)
        {
            var ver = VersionFor(secondary);
            snap = cache;
            if (snap is not null && snap.Version == ver)
                return snap;

            snap = BuildCompiledSnapshotLocked(ver, secondary);
            Volatile.Write(ref cache, snap);
            return snap;
        }
    }

    /// <summary>
    /// Internal test hook to verify pre-u16 bounds validation on oversized mod expressions
    /// without permanently mutating the live recipe lists.
    /// </summary>
    internal static CompiledCatalogSnapshot CompileSyntheticOverflowForTest(int factorCount, int overrideSlotCount = 0)
    {
        var factors = new int[factorCount];
        var recipe = new Recipe
        {
            Id = "test_overflow",
            Good = Commodity.Food,
            Output = new[] { new Term(factors, 1f) }
        };
        return BuildCompiledSnapshotFromLists(
            ver: CatalogVersion + 1,
            slotCount: overrideSlotCount > 0 ? overrideSlotCount : SlotCount,
            buildingKinds: BuildingKinds,
            commodityKinds: CommodityKinds,
            usedRawList: Array.Empty<int>(),
            usedStaffedList: Array.Empty<int>(),
            usedDepList: Array.Empty<Commodity>(),
            regionalList: new[] { recipe },
            nationalList: Array.Empty<Recipe>());
    }

    private static CompiledCatalogSnapshot BuildCompiledSnapshotLocked(int ver, bool secondary) =>
        BuildCompiledSnapshotFromLists(ver, SlotCount, BuildingKinds, CommodityKinds,
            UsedBuildingsRaw, UsedBuildingsStaffed, UsedDeposits, Regions(secondary), National);

    private static CompiledCatalogSnapshot BuildCompiledSnapshotFromLists(
        int ver, int slotCount, int buildingKinds, int commodityKinds,
        IReadOnlyList<int> usedRawList, IReadOnlyList<int> usedStaffedList, IReadOnlyList<Commodity> usedDepList,
        IReadOnlyList<Recipe> regionalList, IReadOnlyList<Recipe> nationalList)
    {
        CompiledCatalogSnapshot Incompatible(string reason) => new()
        {
            Version = ver,
            IsNativeCompatible = false,
            FallbackReason = reason,
            SlotCount = slotCount,
            BuildingKinds = buildingKinds,
            CommodityKinds = commodityKinds
        };

        const int MaxFlatEntries = 1_000_000;
        if (slotCount <= 0 || slotCount > Kernels.NativeProductionStage.MaxNativeSlotCount || slotCount > ushort.MaxValue)
            return Incompatible("slot_count_out_of_range");
        if (buildingKinds <= 0 || buildingKinds > ushort.MaxValue)
            return Incompatible("building_kinds_out_of_range");
        if (commodityKinds <= 0 || commodityKinds > ushort.MaxValue)
            return Incompatible("commodity_kinds_out_of_range");
        if (regionalList.Count > ushort.MaxValue || nationalList.Count > ushort.MaxValue)
            return Incompatible("recipe_count_exceeds_u16");

        var usedRaw = new ushort[usedRawList.Count];
        for (var i = 0; i < usedRawList.Count; i++)
        {
            var k = usedRawList[i];
            if ((uint)k >= (uint)buildingKinds) return Incompatible("used_raw_index_out_of_range");
            usedRaw[i] = (ushort)k;
        }
        var usedStaffed = new ushort[usedStaffedList.Count];
        for (var i = 0; i < usedStaffedList.Count; i++)
        {
            var k = usedStaffedList[i];
            if ((uint)k >= (uint)buildingKinds) return Incompatible("used_staffed_index_out_of_range");
            usedStaffed[i] = (ushort)k;
        }
        var usedDeposits = new ushort[usedDepList.Count];
        for (var i = 0; i < usedDepList.Count; i++)
        {
            var g = (int)usedDepList[i];
            if ((uint)g >= (uint)commodityKinds) return Incompatible("used_deposit_index_out_of_range");
            usedDeposits[i] = (ushort)g;
        }

        var terms = new List<Kernels.NativeProductionStage.CompiledTermDesc>(256);
        var termFactors = new List<ushort>(512);
        var needs = new List<Kernels.NativeProductionStage.CompiledGoodFloor>(64);
        var shortfalls = new List<Kernels.NativeProductionStage.CompiledGoodFloor>(32);
        var goodNeedsSr = new bool[commodityKinds];

        bool TryCompileList(IReadOnlyList<Recipe> list,
            out Kernels.NativeProductionStage.CompiledRecipeDesc[] compiled,
            out string failReason)
        {
            compiled = new Kernels.NativeProductionStage.CompiledRecipeDesc[list.Count];
            failReason = "";
            for (var ri = 0; ri < list.Count; ri++)
            {
                var r = list[ri];
                var rg = (int)r.Good;
                if ((uint)rg > ushort.MaxValue)
                {
                    failReason = "recipe_good_exceeds_u16";
                    return false;
                }
                if (r.Output.Length > ushort.MaxValue || r.Demand.Length > ushort.MaxValue ||
                    r.Needs.Length > ushort.MaxValue || r.Shortfall.Length > ushort.MaxValue)
                {
                    failReason = "recipe_clause_length_exceeds_u16";
                    return false;
                }

                var outStart = (uint)terms.Count;
                for (var ti = 0; ti < r.Output.Length; ti++)
                {
                    var t = r.Output[ti];
                    if (t.Factors is null || t.Factors.Length > ushort.MaxValue)
                    {
                        failReason = "term_factors_length_exceeds_u16";
                        return false;
                    }
                    if (terms.Count >= MaxFlatEntries || termFactors.Count + t.Factors.Length > MaxFlatEntries)
                    {
                        failReason = "flat_term_limit_exceeded";
                        return false;
                    }
                    var fStart = (uint)termFactors.Count;
                    for (var fi = 0; fi < t.Factors.Length; fi++)
                    {
                        var slot = t.Factors[fi];
                        if ((uint)slot >= (uint)slotCount)
                        {
                            failReason = "term_factor_slot_out_of_range";
                            return false;
                        }
                        termFactors.Add((ushort)slot);
                    }
                    terms.Add(new Kernels.NativeProductionStage.CompiledTermDesc
                    {
                        Weight = t.Weight,
                        FacStart = fStart,
                        FacLen = (ushort)t.Factors.Length,
                        IsIntermediate = t.IsIntermediateInput ? (byte)1 : (byte)0
                    });
                }
                var outEnd = (uint)terms.Count;

                var demStart = (uint)terms.Count;
                for (var ti = 0; ti < r.Demand.Length; ti++)
                {
                    var t = r.Demand[ti];
                    if (t.Factors is null || t.Factors.Length > ushort.MaxValue)
                    {
                        failReason = "term_factors_length_exceeds_u16";
                        return false;
                    }
                    if (terms.Count >= MaxFlatEntries || termFactors.Count + t.Factors.Length > MaxFlatEntries)
                    {
                        failReason = "flat_term_limit_exceeded";
                        return false;
                    }
                    var fStart = (uint)termFactors.Count;
                    for (var fi = 0; fi < t.Factors.Length; fi++)
                    {
                        var slot = t.Factors[fi];
                        if ((uint)slot >= (uint)slotCount)
                        {
                            failReason = "term_factor_slot_out_of_range";
                            return false;
                        }
                        termFactors.Add((ushort)slot);
                    }
                    terms.Add(new Kernels.NativeProductionStage.CompiledTermDesc
                    {
                        Weight = t.Weight,
                        FacStart = fStart,
                        FacLen = (ushort)t.Factors.Length,
                        IsIntermediate = t.IsIntermediateInput ? (byte)1 : (byte)0
                    });
                }
                var demEnd = (uint)terms.Count;

                var needStart = (uint)needs.Count;
                if (needs.Count + r.Needs.Length > MaxFlatEntries)
                {
                    failReason = "flat_needs_limit_exceeded";
                    return false;
                }
                for (var ni = 0; ni < r.Needs.Length; ni++)
                {
                    var ng = (int)r.Needs[ni].Good;
                    if ((uint)ng > ushort.MaxValue)
                    {
                        failReason = "need_good_exceeds_u16";
                        return false;
                    }
                    needs.Add(new Kernels.NativeProductionStage.CompiledGoodFloor
                    {
                        Good = (ushort)ng,
                        Floor = r.Needs[ni].Floor
                    });
                }
                var needEnd = (uint)needs.Count;

                var sfStart = (uint)shortfalls.Count;
                if (shortfalls.Count + r.Shortfall.Length > MaxFlatEntries)
                {
                    failReason = "flat_shortfalls_limit_exceeded";
                    return false;
                }
                for (var si = 0; si < r.Shortfall.Length; si++)
                {
                    var sg = (int)r.Shortfall[si].Good;
                    if ((uint)sg > ushort.MaxValue)
                    {
                        failReason = "shortfall_good_exceeds_u16";
                        return false;
                    }
                    shortfalls.Add(new Kernels.NativeProductionStage.CompiledGoodFloor
                    {
                        Good = (ushort)sg,
                        Floor = r.Shortfall[si].Floor
                    });
                }
                var sfEnd = (uint)shortfalls.Count;

                if (r.Output.Length > 0 && r.Shortfall.Length == 0 && (uint)rg < (uint)goodNeedsSr.Length)
                    goodNeedsSr[rg] = true;

                compiled[ri] = new Kernels.NativeProductionStage.CompiledRecipeDesc
                {
                    Good = (ushort)rg,
                    OutStart = outStart,
                    OutEnd = outEnd,
                    DemStart = demStart,
                    DemEnd = demEnd,
                    NeedStart = needStart,
                    NeedEnd = needEnd,
                    ShortfallStart = sfStart,
                    ShortfallEnd = sfEnd
                };
            }
            return true;
        }

        if (!TryCompileList(regionalList, out var regCompiled, out var regErr))
            return Incompatible(regErr);
        if (!TryCompileList(nationalList, out var natCompiled, out var natErr))
            return Incompatible(natErr);

        var regGoodSet = new HashSet<ushort>();
        for (var i = 0; i < regionalList.Count; i++)
            regGoodSet.Add((ushort)regionalList[i].Good);
        var regGoods = new ushort[regGoodSet.Count];
        regGoodSet.CopyTo(regGoods);

        return new CompiledCatalogSnapshot
        {
            Version = ver,
            IsNativeCompatible = true,
            SlotCount = slotCount,
            BuildingKinds = buildingKinds,
            CommodityKinds = commodityKinds,
            UsedRaw = usedRaw,
            UsedStaffed = usedStaffed,
            UsedDeposits = usedDeposits,
            RegionalGoods = regGoods,
            GoodNeedsSupplyResponse = goodNeedsSr,
            RegionalRecipes = regCompiled,
            NationalRecipes = natCompiled,
            Terms = terms.ToArray(),
            TermFactors = termFactors.ToArray(),
            Needs = needs.ToArray(),
            Shortfalls = shortfalls.ToArray()
        };
    }

    /// <summary>
    /// How much of an input actually turned up, floored so that a chain starved of one thing
    /// slows rather than stops. Read from last week's clearing, which is the only honest
    /// answer available while this week's is still being worked out - and which is what
    /// gives an embargo a lag before it bites, exactly as one has in life.
    /// </summary>
    private static float Supplied(Nation nation, Commodity commodity, float floor) =>
        nation.Market.TryGetValue(commodity, out var quote)
            ? floor + (1f - floor) * M.Clamp01(quote.Satisfaction)
            : 1f;
}
