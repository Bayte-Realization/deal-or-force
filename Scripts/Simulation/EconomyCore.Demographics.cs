using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
#if NET9_0_OR_GREATER
using System.Numerics.Tensors;
#endif
using System.Runtime.InteropServices;
using System.Text.Json;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;
public static partial class EconomySystem
{
    // Weekly reads and writes of a region's peoples go to Campaign.Population (EconomyCore.SoA.cs)
    // while the region's managed list is not held; the list routines below stay for the regions
    // the interface has opened, with the same arithmetic.

    /// <summary>
    /// At the scenario's start this is zero everywhere: every region is populated by its
    /// own country. It becomes non-zero the moment a border moves, because people do not
    /// change nationality when a treaty is signed - and that is the whole point. A region
    /// taken by force is full of people who did not choose it, and it stays restive until
    /// a generation has passed.
    /// </summary>
    public static float ForeignShare(ScenarioState state, string ownerTag)
    {
        if (state is null || string.IsNullOrEmpty(ownerTag)) return 0f;
        if (TryForeignShareSoA(state, ownerTag, out var soaShare)) return soaShare;
        if (state.PopulationGroups.Count == 0) return 0f;
        // A minority is a people the state is not for. Which peoples those are is data:
        // Belgium has two of its own and Switzerland four, and a rule that assumed one would
        // make foreigners of half of both. Looked up once for the region, not per group.
        var primary = DemographyCatalog.PrimarySet(ownerTag);
        long total = 0;
        long foreign = 0;
        foreach (var group in state.PopulationGroups)
        {
            if (group.Size <= 0) continue;
            total += group.Size;
            if (!IsOwn(primary, group)) foreign += group.Size;
        }
        return total <= 0 ? 0f : foreign / (float)total;
    }

    /// <summary>What <see cref="DemographyCatalog.IsPrimary"/> answers, against a set already looked up.</summary>
    private static bool IsOwn(IReadOnlySet<string> primary, PopulationGroup group) =>
        primary is not null && group.Culture is not null && primary.Contains(group.Culture);

    private static readonly ImmutableArray<SocialClass> AllSocialClasses =
        ImmutableArray.Create(SocialClass.Lower, SocialClass.Middle, SocialClass.Upper);

    private static string SocialClassName(SocialClass rung) => rung switch
    {
        SocialClass.Lower => nameof(SocialClass.Lower),
        SocialClass.Middle => nameof(SocialClass.Middle),
        SocialClass.Upper => nameof(SocialClass.Upper),
        _ => rung.ToString()
    };

    private static string SectorName(Sector sector) => sector switch
    {
        Sector.Agriculture => nameof(Sector.Agriculture),
        Sector.Industry => nameof(Sector.Industry),
        Sector.Services => nameof(Sector.Services),
        Sector.Ownership => nameof(Sector.Ownership),
        _ => sector.ToString()
    };

    /// <summary>Every people living in a region, largest first.</summary>
    public static IReadOnlyList<(string Culture, long Size)> Cultures(ScenarioState state) =>
        Tally(state, static group => group.Culture);

    /// <summary>Every faith held in a region, largest first.</summary>
    public static IReadOnlyList<(string Religion, long Size)> Religions(ScenarioState state) =>
        Tally(state, static group => group.Religion);

    /// <summary>Every trade worked in a region, largest first.</summary>
    public static IReadOnlyList<(string Profession, long Size)> Professions(ScenarioState state) =>
        Tally(state, static group => group.Profession);

    /// <summary>Every social class in a region, largest first.</summary>
    public static IReadOnlyList<(string Class, long Size)> Classes(ScenarioState state) =>
        Tally(state, static group => SocialClassName(group.Class));

    /// <summary>Every sector worked in a region, largest first.</summary>
    public static IReadOnlyList<(string Sector, long Size)> Sectors(ScenarioState state) =>
        Tally(state, static group => SectorName(group.Sector));

    private static void AccumulateByKey(ScenarioState state, Func<PopulationGroup, string> of, Dictionary<string, long> totals)
    {
        var groups = state.PopulationGroups;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group.Size <= 0) continue;
            var key = of(group);
            if (string.IsNullOrEmpty(key)) key = "?";
            totals[key] = totals.GetValueOrDefault(key) + group.Size;
        }
    }

    [ThreadStatic] private static Dictionary<string, long> _tallyTotalsScratch;

    private static IReadOnlyList<(string Key, long Size)> Tally(ScenarioState state, Func<PopulationGroup, string> of)
    {
        if (state is null || state.PopulationGroups.Count == 0) return Array.Empty<(string, long)>();
        var totals = _tallyTotalsScratch ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        totals.Clear();
        AccumulateByKey(state, of, totals);
        if (totals.Count == 0) return Array.Empty<(string, long)>();
        var result = new List<(string Key, long Size)>(totals.Count);
        foreach (var entry in totals)
            result.Add((entry.Key, entry.Value));
        result.Sort(static (a, b) =>
        {
            var cmp = b.Size.CompareTo(a.Size);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Key, b.Key);
        });
        return result;
    }

    /// <summary>Largest culture living in a region with exact tie-breaking of <see cref="Cultures"/>, without List/Sort allocation.</summary>
    internal static (string Culture, long Size) DominantCulture(ScenarioState state)
    {
        if (state is null) return default;
        var totals = _tallyTotalsScratch ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        totals.Clear();
        if (!TryAccumulateCulturesSoA(state, totals))
        {
            if (state.PopulationGroups.Count == 0) return default;
            AccumulateByKey(state, static group => group.Culture, totals);
        }
        string bestKey = null;
        long bestSize = 0;
        foreach (var entry in totals)
        {
            var cmp = entry.Value.CompareTo(bestSize);
            if (bestKey is null || cmp > 0 || (cmp == 0 && string.CompareOrdinal(entry.Key, bestKey) < 0))
            {
                bestKey = entry.Key;
                bestSize = entry.Value;
            }
        }
        return bestKey is null ? default : (bestKey, bestSize);
    }

    /// <summary>Total population of one culture in a region, allocating nothing.</summary>
    internal static long CultureSize(ScenarioState state, string culture)
    {
        if (state is null || string.IsNullOrEmpty(culture)) return 0;
        if (TryCultureSizeSoA(state, culture, out var soaTotal)) return soaTotal;
        if (state.PopulationGroups.Count == 0) return 0;
        long total = 0;
        var groups = state.PopulationGroups;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group.Size > 0 && string.Equals(group.Culture, culture, StringComparison.OrdinalIgnoreCase))
                total += group.Size;
        }
        return total;
    }

    /// <summary>Total population belonging to any of the listed cultures in a region, allocating nothing.</summary>
    internal static long PeoplesSize(ScenarioState state, IReadOnlyList<string> peoples)
    {
        if (state is null || peoples is null || peoples.Count == 0) return 0;
        if (TryPeoplesSizeSoA(state, peoples, out var soaTotal)) return soaTotal;
        if (state.PopulationGroups.Count == 0) return 0;
        long total = 0;
        var groups = state.PopulationGroups;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group.Size <= 0 || string.IsNullOrEmpty(group.Culture)) continue;
            for (var pi = 0; pi < peoples.Count; pi++)
            {
                if (string.Equals(peoples[pi], group.Culture, StringComparison.OrdinalIgnoreCase))
                {
                    total += group.Size;
                    break;
                }
            }
        }
        return total;
    }

    /// <summary>Adds each population group's culture size in <paramref name="state"/> into a caller-owned dictionary.</summary>
    internal static void AccumulateCultures(ScenarioState state, Dictionary<string, long> into)
    {
        if (state is null || TryAccumulateCulturesSoA(state, into) || state.PopulationGroups.Count == 0) return;
        AccumulateByKey(state, static group => group.Culture, into);
    }

    /// <summary>
    /// A week of living under a flag that is not yours. Minorities are more restive than
    /// the people around them, and they slowly stop being minorities: schooling, a decent
    /// standard of living and time all assimilate, while anger slows it down. A conquest
    /// is therefore expensive for years and eventually is not - which is the difference
    /// between a border that has moved and one that is still moving.
    /// </summary>
    /// <summary>
    /// The weekly tidy of a region's peoples: a group nobody belongs to any more is dropped.
    /// This used to run a second assimilation of its own as well, at about five per cent of a
    /// minority a year into the first group of the state's people it found; DemographicCycle's
    /// assimilation is now the only one.
    /// </summary>
    private static void MinorityPressure(Campaign campaign, Nation nation, ScenarioState state) =>
        CompactEmptiedGroups(state);

    /// <summary>
    /// Removes emptied (size <= 0) population cohorts in place while preserving list order and avoiding allocations.
    /// </summary>
    internal static void CompactEmptiedGroups(ScenarioState state)
    {
        if (TryCompactEmptiedSoA(state)) return;
        var groups = state.PopulationGroups;
        var count = groups.Count;
        var kept = 0;
        while (kept < count && groups[kept].Size > 0) kept++;
        if (kept == count) return;
        for (var index = kept + 1; index < count; index++)
        {
            var group = groups[index];
            if (group.Size <= 0) continue;
            groups[kept++] = group;
        }
        groups.RemoveRange(kept, count - kept);
    }

    /// <summary>
    /// Strips any population group emptied on a shared weekly pass (migration, brain drain, war damage)
    /// when staggered economies defer a region's own demographic review to another weekday.
    /// </summary>
    internal static void CompactWorldEmptiedGroups(Campaign campaign, int first = 0, int endExclusive = int.MaxValue)
    {
        var states = campaign.States;
        var limit = Math.Min(endExclusive, states.Count);
        for (var i = first; i < limit; i++)
        {
            var state = states[i];
            if (state is null || state.Unclaimed || state.PopulationGroupCount == 0) continue;
            CompactEmptiedGroups(state);
        }
    }

    internal static void SeedState(Campaign campaign, ScenarioState state, Nation nation, long population) =>
        SeedState(campaign, state, nation, population, null, (1f, 1f), null);

    /// <summary>
    /// Fill one region with the people who live in it.
    ///
    /// Every people is crossed with every trade, so a region is a table rather than a total:
    /// Tatar peasants and Russian machinists are separate rows, they answer to the same
    /// market as before through the social class each trade belongs to, and the population
    /// screen has something true to draw. The trades are weighted by how urban the region
    /// is, which is why Bangladesh and Belgium come out differently without either being
    /// written down anywhere.
    ///
    /// Groups below a thousandth of the region are folded away. They are noise on any chart
    /// and they are a tenth of the simulation's population objects.
    ///
    /// <paramref name="buildings"/> is the region's part of its country's farms and factories
    /// (see SeedBuildings). Without it - one region seeded on its own - the region works out
    /// its own, the old way. <paramref name="urbanisation"/> likewise: how urban history says
    /// the region is, or null for the spread around the national figure.
    /// </summary>
    internal static void SeedState(Campaign campaign, ScenarioState state, Nation nation, long population,
        IReadOnlyList<(string Culture, float Share)> composition, (float Fields, float Town) farming,
        (int Farms, int Industry)? buildings, float? urbanisation = null)
    {
        var defines = campaign?.Defines ?? new Defines();
        state.Population = population;
        state.Literacy = M.Clamp01(nation.Literacy + (StableFraction(state.MapIndex + 17) - 0.5f) * 0.12f);
        state.StandardOfLiving = M.Clamp01(nation.StandardOfLiving + (StableFraction(state.MapIndex + 31) - 0.5f) * 0.10f);
        state.Radicalism = M.Clamp01((0.52f - state.StandardOfLiving) * 0.40f);
        state.Urbanization = urbanisation ?? StateUrbanisation(nation, state.MapIndex);
        state.PopulationGroups.Clear();
        BuildGroups(state, nation, population, composition, farming);
        state.Buildings[BuildingKind.Agriculture] = buildings?.Farms ??
            Math.Max(1, (int)(population / MathF.Max(1f, defines.SeedPeoplePerFarm)));
        state.Buildings[BuildingKind.CivilianIndustry] = buildings?.Industry ?? Math.Max(0, (int)(population *
            state.Urbanization / MathF.Max(1f, defines.SeedUrbanPeoplePerIndustry)));
        state.Buildings[BuildingKind.Infrastructure] =
            Math.Max(1, (int)(state.Urbanization * defines.SeedInfrastructurePerUrbanisation));
        SeedResources(state, nation);
    }

    /// <summary>
    /// How urban one region is.
    ///
    /// A country is not one place: some of its regions are the city and some are the land
    /// behind it, which is the whole reason the trades differ from region to region. The
    /// spread is fixed to the region's own index, so it is the same on every machine and
    /// can be worked out ahead of time - which the country-wide arithmetic needs.
    /// </summary>
    internal static float StateUrbanisation(Nation nation, int mapIndex) =>
        M.Clamp(NationalUrbanisation(nation) + (StableFraction(mapIndex + 53) - 0.5f) * 0.26f, 0.06f, 0.95f);

    /// <summary>
    /// How urban a country is, stated or implied.
    ///
    /// Implied logarithmically from income per head, because the step from four hundred
    /// dollars a year to four thousand empties far more villages than the step from forty
    /// thousand to eighty. The line this replaced divided billions by millions and made
    /// Germany twenty-seven per cent urban, which put half of Bavaria behind a plough.
    /// </summary>
    internal static float NationalUrbanisation(Nation nation)
    {
        if (nation.Urbanisation > 0f) return M.Clamp01(nation.Urbanisation);
        var perHead = nation.Gdp * 1_000_000_000f / Math.Max(1f, nation.Population);
        return M.Clamp(0.12f + 0.27f * StableMath.Log10(Math.Max(300f, perHead) / 300f), 0.10f, 0.90f);
    }

    /// <summary>
    /// The countries a world's history calls rich in each deposit (history/deposits/&lt;folder&gt;, 2024's in
    /// history/deposits/2024: a table in code until step E2b of the eras design), and the history they
    /// were read for. Swapped whole, so a reader never sees half of one.
    /// </summary>
    private sealed record RichDepositTables(string Key, FrozenSet<string> Coal, FrozenSet<string> Oil, FrozenSet<string> IronOre,
        FrozenSet<string> RareEarths, FrozenSet<string> NaturalGas, FrozenSet<string> Bauxite, FrozenSet<string> Uranium);

    private static RichDepositTables _richDeposits;

    /// <summary>The deposits a <c>history/deposits</c> file may list countries for.</summary>
    public static readonly IReadOnlyList<string> RichDepositKeys =
        new[] { "coal", "oil", "iron_ore", "rare_earths", "natural_gas", "bauxite", "uranium" };

    /// <summary>The countries the active world's history lists as rich in one deposit (empty for none).</summary>
    public static IReadOnlyCollection<string> RichInDeposit(string deposit)
    {
        var tables = RichDeposits();
        return deposit switch
        {
            "coal" => tables.Coal, "oil" => tables.Oil, "iron_ore" => tables.IronOre, "rare_earths" => tables.RareEarths,
            "natural_gas" => tables.NaturalGas, "bauxite" => tables.Bauxite, "uranium" => tables.Uranium,
            _ => FrozenSet<string>.Empty
        };
    }

    private static RichDepositTables RichDeposits()
    {
        var tables = _richDeposits;
        var key = ScenarioHistory.Key;
        if (tables is not null && (ReferenceEquals(tables.Key, key) || tables.Key == key)) return tables;
        var lists = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var deposit in RichDepositKeys) lists[deposit] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("deposits"))
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var entry in document.RootElement.EnumerateObject())
                {
                    if (!lists.TryGetValue(entry.Name, out var list) || entry.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var tag in entry.Value.EnumerateArray())
                        if (tag.ValueKind == JsonValueKind.String && tag.GetString() is { Length: > 0 } written) list.Add(written.Trim());
                }
            }
        FrozenSet<string> Of(string deposit) => lists[deposit].ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        tables = new RichDepositTables(key, Of("coal"), Of("oil"), Of("iron_ore"), Of("rare_earths"), Of("natural_gas"), Of("bauxite"), Of("uranium"));
        _richDeposits = tables;
        return tables;
    }

    private static void SeedResources(ScenarioState state, Nation nation)
    {
        var rich = RichDeposits();
        state.ResourceDeposits.Clear();
        var basePotential = 0.15f + StableFraction(state.MapIndex + 101) * 0.55f;
        state.ResourceDeposits[Commodity.Food] = 0.75f + StableFraction(state.MapIndex + 131) * 1.75f;
        state.ResourceDeposits[Commodity.Coal] = TaggedPotential(nation.Tag, rich.Coal, basePotential, state.MapIndex + 151);
        state.ResourceDeposits[Commodity.Oil] = TaggedPotential(nation.Tag, rich.Oil, basePotential * 0.55f, state.MapIndex + 181) * 2.85f;
        state.ResourceDeposits[Commodity.IronOre] = TaggedPotential(nation.Tag, rich.IronOre, basePotential * 0.75f, state.MapIndex + 211);
        state.ResourceDeposits[Commodity.RareEarths] = TaggedPotential(nation.Tag, rich.RareEarths, basePotential * 0.22f, state.MapIndex + 241);

        // The four the second tier of industry starts from. Gas and bauxite decide who can
        // run a chemical industry and a smelter at all; uranium decides who is watched.
        // Timber is deliberately not tagged to a short list - almost everywhere has some,
        // and a good that everybody has is a useful counterweight to four that they do not.
        state.ResourceDeposits[Commodity.NaturalGas] = TaggedPotential(nation.Tag, rich.NaturalGas, basePotential * 0.60f, state.MapIndex + 271) * 2.70f;
        state.ResourceDeposits[Commodity.Bauxite] = TaggedPotential(nation.Tag, rich.Bauxite, basePotential * 0.30f, state.MapIndex + 307);
        state.ResourceDeposits[Commodity.Uranium] = TaggedPotential(nation.Tag, rich.Uranium, basePotential * 0.14f, state.MapIndex + 337) * 0.23f;
        state.ResourceDeposits[Commodity.Timber] = (0.35f + StableFraction(state.MapIndex + 367) * 1.45f) * 1.90f;
    }

    private static float TaggedPotential(string tag, FrozenSet<string> richTags, float fallback, int seed)
    {
        var rich = !string.IsNullOrEmpty(tag) && richTags.Contains(tag);
        return rich
            ? 1.25f + StableFraction(seed) * 3.25f
            : fallback * (0.35f + StableFraction(seed) * 0.65f);
    }

    internal static void AdjustStatePopulation(ScenarioState state, long delta) =>
        AdjustStatePopulation(state, delta, knownGroupTotal: -1);

    /// <summary>
    /// <paramref name="knownGroupTotal"/>: the region's cohort total when the weekly batch already counted it
    /// (see <see cref="KnownGroupTotal"/>), or -1.
    /// </summary>
    internal static void AdjustStatePopulation(ScenarioState state, long delta, long knownGroupTotal)
    {
        if (state is null || delta == 0) return;
        var bounded = delta < 0 ? Math.Max(delta, -state.Population) : delta;
        state.Population = Math.Max(0, state.Population + bounded);
        if (TryGrowGroupsSoA(state, bounded, knownGroupTotal)) return;
        GrowGroups(state, bounded);
    }

    private static void BuildGroups(ScenarioState state, Nation nation, long population,
        IReadOnlyList<(string Culture, float Share)> composition, (float Fields, float Town) farming)
    {
        if (population <= 0) return;

        var fallback = composition is null || composition.Count == 0;
        var fallbackCulture = fallback ? nation.Tag.ToLowerInvariant() : null;
        var compCount = fallback ? 1 : composition!.Count;

        var trades = DemographyCatalog.Professions;
        if (trades.Count == 0)
        {
            SeedUnprofessedRungs(state, population, composition, fallback, fallbackCulture, compCount);
            return;
        }

        float[] rentedWeights = null;
        Span<float> weights = trades.Count <= 128
            ? stackalloc float[128].Slice(0, trades.Count)
            : (rentedWeights = ArrayPool<float>.Shared.Rent(trades.Count)).AsSpan(0, trades.Count);
        try
        {
            var weightTotal = ComputeTradeWeights(state, trades, farming, weights);
            if (weightTotal <= 0f) return;

            var floor = Math.Max(1L, population / 1000);
            long placed = 0;
            PopulationGroup largest = null;
            for (var c = 0; c < compCount; c++)
            {
                var (culture, share) = fallback ? (fallbackCulture!, 1f) : composition![c];
                var faith = OpeningFaithMix.For(culture, state.Id, nation);
                var people = (long)(population * share);
                if (people <= 0) continue;
                PlaceCultureGroups(state, trades, weights, weightTotal, culture, faith, people, floor, ref placed, ref largest);
            }

            if (largest is null)
            {
                var firstCulture = fallback ? fallbackCulture! : composition![0].Culture;
                largest = Add(state, firstCulture, OpeningFaithMix.For(firstCulture, state.Id, nation).Families[0].Religion,
                    trades[0].Id, trades[0].Class, trades[0].Sector, 0,
                    trades[0].Employment, trades[0].Wealth);
            }
            largest.Size += population - placed;
            if (largest.Size < 0) largest.Size = 0;
        }
        finally
        {
            if (rentedWeights is not null) ArrayPool<float>.Shared.Return(rentedWeights);
        }
    }

    private static void SeedUnprofessedRungs(
        ScenarioState state,
        long population,
        IReadOnlyList<(string Culture, float Share)> composition,
        bool fallback,
        string fallbackCulture,
        int compCount)
    {
        for (var c = 0; c < compCount; c++)
        {
            var (culture, share) = fallback ? (fallbackCulture!, 1f) : composition![c];
            for (var r = 0; r < AllSocialClasses.Length; r++)
            {
                var rung = AllSocialClasses[r];
                Add(state, culture, "", SocialClassName(rung), rung, Sector.Services,
                    (long)(population * share * rung switch
                    {
                        SocialClass.Upper => 0.06f,
                        SocialClass.Middle => 0.22f,
                        _ => 0.72f
                    }),
                    rung == SocialClass.Lower ? 0.86f : 0.90f,
                    rung switch
                    {
                        SocialClass.Upper => 0.86f,
                        SocialClass.Middle => 0.62f,
                        _ => 0.38f
                    });
            }
        }
    }

    private static float ComputeTradeWeights(
        ScenarioState state,
        IReadOnlyList<ProfessionDefinition> trades,
        (float Fields, float Town) farming,
        Span<float> weights)
    {
        double weightSum = 0;
        for (var index = 0; index < trades.Count; index++)
        {
            var weight = Math.Max(0f, trades[index].ShareAt(state.Urbanization));
            weights[index] = weight;
            weightSum += weight;
        }
        var weightTotal = (float)weightSum;
        if (weightTotal <= 0f) return 0f;
        if (farming.Fields == 1f && farming.Town == 1f) return weightTotal;

        weightSum = 0;
        for (var index = 0; index < trades.Count; index++)
        {
            var weight = weights[index] * (trades[index].Sector == Sector.Agriculture ? farming.Fields : farming.Town);
            weights[index] = weight;
            weightSum += weight;
        }
        return (float)weightSum;
    }

    private static void PlaceCultureGroups(
        ScenarioState state,
        IReadOnlyList<ProfessionDefinition> trades,
        ReadOnlySpan<float> weights,
        float weightTotal,
        string culture,
        OpeningFaithMix mix,
        long people,
        long floor,
        ref long placed,
        ref PopulationGroup largest)
    {
        for (var index = 0; index < trades.Count; index++)
        {
            var trade = trades[index];
            var ofTrade = (long)(people * (weights[index] / weightTotal));
            if (ofTrade < floor) continue;
            var faith = mix.Families;
            ofTrade = mix.Credited(ofTrade, floor);
            for (var f = 0; f < faith.Count; f++)
            {
                var religion = faith[f].Religion;
                var size = mix.Share(f, ofTrade, floor);
                if (size < floor) continue;
                var group = Add(state, culture, religion, trade.Id, trade.Class,
                    trade.Sector, size, trade.Employment, trade.Wealth);
                placed += size;
                if (largest is null || group.Size > largest.Size) largest = group;
            }
        }
    }

    /// <summary>
    /// Make a country's stated share of farm work come true, without flattening its regions.
    ///
    /// The curve gets the shape of a country right and the level only roughly - it has one
    /// national number to work from, and the real figure spans one and a half per cent in
    /// Germany to two thirds in Burundi. Where a scenario states the number, the farming
    /// trades are scaled by however much the curve missed it, and every region keeps its own
    /// position around that average: the fields near the city still hold fewer farmers than
    /// the ones three hundred kilometres out.
    ///
    /// Measured across the country's actual regions rather than at its average urbanisation,
    /// because the curve bends. The average of a bent line is not the line at the average -
    /// aiming at the midpoint left Rwanda ten points too agricultural and Liberia ten points
    /// too little, in opposite directions, which is exactly the signature of that mistake.
    ///
    /// And solved rather than divided. Each region is normalised on its own after the fields
    /// are scaled, so a region's share of farmers is k·f / (k·f + 1 − f) for its own f, not k·f:
    /// dividing the stated figure by the believed one is right only while every region sits
    /// near the same f. It did, while regions were spread a few points around the national
    /// urbanisation; once they carry their own - Moscow nearly all town, the steppe behind it
    /// nearly none - Guyana came out seven points more agricultural than it says it is. The
    /// ratio that actually delivers the stated figure is found by bisection instead.
    /// </summary>
    private static (float Fields, float Town) StatedAgricultureScale(Nation nation,
        IReadOnlyList<ScenarioState> states, IReadOnlyList<long> counts, IReadOnlyList<float> urbanisation)
    {
        var trades = DemographyCatalog.Professions;
        if (nation.AgricultureShare <= 0f || trades.Count == 0 || states.Count == 0) return (1f, 1f);

        var people = ArrayPool<double>.Shared.Rent(states.Count);
        var fieldShare = ArrayPool<double>.Shared.Rent(states.Count);
        var denomScratch = ArrayPool<double>.Shared.Rent(states.Count);
        var workScratch = ArrayPool<double>.Shared.Rent(states.Count);
        try
        {
            var activeCount = 0;
            double everything = 0;
            var anyPositiveField = false;
            for (var index = 0; index < states.Count; index++)
            {
                var here = Math.Max(0, counts[index]);
                if (here <= 0) continue;
                double all = 0, fields = 0;
                for (var t = 0; t < trades.Count; t++)
                {
                    var trade = trades[t];
                    var share = Math.Max(0f, trade.ShareAt(urbanisation[index]));
                    all += share;
                    if (trade.Sector == Sector.Agriculture) fields += share;
                }
                if (all <= 0) continue;
                var fs = fields / all;
                if (fs > 0) anyPositiveField = true;
                people[activeCount] = here;
                fieldShare[activeCount] = fs;
                activeCount++;
                everything += here;
            }
            if (everything <= 0 || !anyPositiveField) return (1f, 1f);

            var stated = M.Clamp(nation.AgricultureShare, 0.001f, 0.95f);
            var pSpan = people.AsSpan(0, activeCount);
            var fSpan = fieldShare.AsSpan(0, activeCount);
            var dSpan = denomScratch.AsSpan(0, activeCount);
            var wSpan = workScratch.AsSpan(0, activeCount);

            // Bisection on log-ratio using TensorPrimitives vector kernels on .NET 9+ (scalar fallback on net8.0 tools).
            double low = -12, high = 12;
            for (var step = 0; step < 60; step++)
            {
                var middle = (low + high) / 2;
                var ratio = Math.Exp(middle);
                var farmers = EvaluateAgrarianFarmers(pSpan, fSpan, dSpan, wSpan, ratio);
                if (farmers / everything < stated) low = middle; else high = middle;
            }
            return ((float)Math.Exp((low + high) / 2), 1f);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(people);
            ArrayPool<double>.Shared.Return(fieldShare);
            ArrayPool<double>.Shared.Return(denomScratch);
            ArrayPool<double>.Shared.Return(workScratch);
        }
    }

    private static double EvaluateAgrarianFarmers(
        ReadOnlySpan<double> pSpan,
        ReadOnlySpan<double> fSpan,
        Span<double> dSpan,
        Span<double> wSpan,
        double ratio)
    {
#if NET9_0_OR_GREATER
        TensorPrimitives.Multiply<double>(fSpan, ratio - 1.0, dSpan);
        TensorPrimitives.Add<double>(dSpan, 1.0, dSpan);
        TensorPrimitives.Divide<double>(pSpan, dSpan, wSpan);
        TensorPrimitives.Multiply<double>(wSpan, fSpan, wSpan);
        return ratio * TensorPrimitives.Sum<double>(wSpan);
#else
        var sum = 0.0;
        var ratioMinusOne = ratio - 1.0;
        for (var i = 0; i < pSpan.Length; i++)
        {
            var f = fSpan[i];
            sum += pSpan[i] / (f * ratioMinusOne + 1.0) * f;
        }
        return ratio * sum;
#endif
    }

    private static PopulationGroup Add(ScenarioState state, string culture, string religion,
        string profession, SocialClass socialClass, Sector sector, long size,
        float employment, float wealth)
    {
        var group = new PopulationGroup
        {
            Class = socialClass,
            Sector = sector,
            Culture = culture,
            Religion = religion,
            Profession = profession,
            Size = size,
            Employment = employment,
            Wealth = wealth,
            StandardOfLiving = M.Clamp01(state.StandardOfLiving + (wealth - 0.4f) * 0.5f),
            Radicalism = state.Radicalism
        };
        state.PopulationGroups.Add(group);
        return group;
    }

    /// <summary>Bring a region's groups back to its population, in proportion, if they have drifted from it.</summary>
    internal static void MatchGroups(ScenarioState state)
    {
        if (state is null) return;
        var soaTotal = SoASliceTotal(state, out var soaCount);
        if (soaTotal >= 0)
        {
            if (soaCount > 0 && soaTotal != state.Population && !TryGrowGroupsSoA(state, 1, soaTotal)) GrowGroups(state, 1);
            return;
        }
        if (state.PopulationGroups.Count == 0) return;
        long total = 0;
        foreach (var group in state.PopulationGroups) total += group.Size;
        if (total != state.Population) GrowGroups(state, 1);
    }

    private static void GrowGroups(ScenarioState state, long delta)
    {
        if (TryGrowGroupsSoA(state, delta, knownTotal: -1)) return;
        var groups = CollectionsMarshal.AsSpan(state.PopulationGroups);
        if (groups.Length == 0 || delta == 0) return;
        long total = 0;
        for (var i = 0; i < groups.Length; i++) total += groups[i].Size;
        long cumulative = 0, assigned = 0;
        var anyEmptied = false;
        for (var index = 0; index < groups.Length; index++)
        {
            cumulative += groups[index].Size;
            var through = index == groups.Length - 1 ? state.Population :
                (long)Math.Round(state.Population * (cumulative / (double)Math.Max(1, total)));
            var next = Math.Max(0, through - assigned);
            groups[index].Size = next;
            if (next == 0) anyEmptied = true;
            assigned = through;
        }
        if (anyEmptied) CompactEmptiedGroups(state);
    }

    internal static long SumLong(ReadOnlySpan<long> values)
    {
        if (values.IsEmpty) return 0L;
#if NET9_0_OR_GREATER
        return TensorPrimitives.Sum<long>(values);
#else
        long total = 0;
        for (var i = 0; i < values.Length; i++) total += values[i];
        return total;
#endif
    }
}
