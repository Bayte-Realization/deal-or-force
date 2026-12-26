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
/// <summary>
/// The economy as a weekly pass: what each region makes, what the market clears it for,
/// what the government collects and spends, and what all of that does to the people.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — the five things you probably came here to change:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// 1. WHAT A REGION MAKES → `game/common/terrain/*.json` (what each terrain produces)
///    and `game/common/production/*.json` (what each building adds). A mod that wants
///    deserts to be rich in lithium adds a `"resource": "lithium"` there.
///
/// 2. WHAT THE GOVERNMENT CAN DO → `game/common/budget/00_budget.json`: every line
///    of the national budget, what it is charged against, what a slider may do,
///    and what moving it does to the country. A mod that wants a wealth tax adds
///    a line with `"player": true`.
///
/// 3. HOW MUCH THINGS COST → `game/common/defines/*.json`: `BaselineMilitarySpending`,
///    `ResearchBasePerWeek`, `SupplyPerInfrastructure`, and a hundred other tunables.
///    These are code defaults a mod may override; the game's own numbers are in the
///    partial classes in this file and its neighbours.
///
/// 4. WHO TRADED WHAT WITH WHOM → `game/common/trade/*.json` (what each country
///    wants to buy and sell). The clearing itself is MarketSystem (MarketCore.cs):
///    countries first satisfy demand from local production, then trade the rest.
///
/// 5. HOW THE PEOPLE LIVE → the two axes below: `SocialClass` (Lower / Middle /
///    Upper, by wealth) and `Sector` (what a trade lives off). These drive everything
///    from migration to revolution. A mod that wants a fourth class — say, a
///    precariat below Lower — adds it here and in `common/professions/*.json`.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public static partial class EconomySystem
{
    /// <summary>The living standard an economy of this size per head carries, 0.28 to 0.90.</summary>
    public static float EconomicLiving(Nation nation) =>
        M.Clamp(0.34f + StableMath.Log10(Math.Max(0.1f, nation.Gdp * 1_000_000_000f / Math.Max(1, nation.Population))) * 0.07f, 0.28f, 0.90f);

    public static void Seed(Campaign campaign)
    {
        var restingInflation = InflationCore.Weights.Base;
        var written = HistoryDataLoader.StatedRegions(campaign);

        foreach (var nation in campaign.Nations)
        {
            SeedNationBaseline(nation, restingInflation);
            var states = campaign.StatesOf(nation);
            if (states.Length == 0) continue;

            var counts = ComputeNationStatePopulations(nation, states, written, out var anyFixed);
            if (anyFixed) nation.Population = SumLong(counts);

            SeedRegionalEconomy(campaign, nation, states, counts, written);
        }
    }

    private static void SeedRegionalEconomy(Campaign campaign, Nation nation, ScenarioState[] states,
        long[] counts, IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        var urban = new float[states.Length];
        var peoples = new IReadOnlyList<(string Culture, float Share)>[states.Length];
        for (var index = 0; index < states.Length; index++)
        {
            var mapIdx = states[index].MapIndex;
            urban[index] = written.TryGetValue(mapIdx, out var figures) && figures.Urbanisation is { } share
                ? share
                : StateUrbanisation(nation, mapIdx);
            peoples[index] = written.TryGetValue(mapIdx, out figures) ? figures.Cultures : null;
        }

        var composition = DemographyCatalog.AllocateCultures(nation.Tag, states, counts, peoples);
        var farming = StatedAgricultureScale(nation, states, counts, urban);
        var buildings = SeedBuildings(campaign, nation, states, counts, urban);
        for (var index = 0; index < states.Length; index++)
        {
            var state = states[index];
            SeedState(campaign, state, nation, counts[index], composition[index], farming, buildings[index], urban[index]);
            if (written.TryGetValue(state.MapIndex, out var figures))
                ApplyStatedRegionFigures(state, figures);
        }
    }

    private static void SeedNationBaseline(Nation nation, float restingInflation)
    {
        nation.Inflation = restingInflation;
        var developed = M.Clamp(0.42f + StableMath.Log10(Math.Max(1f, nation.Gdp)) * 0.10f, 0.32f, 0.98f);
        if (!nation.StatedFigures.Contains("literacy")) nation.Literacy = developed;
        nation.LiteracyOffset = developed - nation.Literacy;
        if (!nation.StatedFigures.Contains("standard_of_living"))
            nation.StandardOfLiving = EconomicLiving(nation);
        nation.LivingOffset = nation.StandardOfLiving - EconomicLiving(nation);
        nation.Productivity = 0.72f + nation.HumanCapital * 0.50f;
        if (!nation.StatedFigures.Contains("stability"))
            nation.Stability = 0.58f + nation.StandardOfLiving * 0.25f;
    }

    private static long[] ComputeNationStatePopulations(
        Nation nation,
        ScenarioState[] states,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written,
        out bool anyFixed)
    {
        var stateCount = states.Length;
        var authored = ArrayPool<long>.Shared.Rent(stateCount);
        var fixedAt = ArrayPool<long>.Shared.Rent(stateCount);
        var isFixed = ArrayPool<bool>.Shared.Rent(stateCount);
        var free = ArrayPool<int>.Shared.Rent(stateCount);
        var weights = ArrayPool<double>.Shared.Rent(stateCount);
        Array.Clear(authored, 0, stateCount);
        Array.Clear(fixedAt, 0, stateCount);
        Array.Clear(isFixed, 0, stateCount);

        try
        {
            long claimed = 0, settled = 0;
            anyFixed = false;
            for (var index = 0; index < stateCount; index++)
            {
                if (written.TryGetValue(states[index].MapIndex, out var figures) && figures.Population is { } people)
                {
                    isFixed[index] = true;
                    anyFixed = true;
                    fixedAt[index] = people;
                    settled += people;
                }
                else if (TerritorialTopology.AuthoredPopulation(states[index].MapIndex, out var stated))
                {
                    authored[index] = stated;
                    claimed += stated;
                }
            }

            var remaining = nation.Population - settled - claimed;
            var scale = 1.0;
            if (remaining < 0 && claimed > 0)
            {
                scale = Math.Max(0, nation.Population - settled) / (double)claimed;
                remaining = 0;
            }
            remaining = Math.Max(0, remaining);

            var freeCount = CollectFreePopulationIndices(states, authored, isFixed, free);
            double totalWeight = 0;
            for (var slot = 0; slot < freeCount; slot++)
            {
                var weight = 0.75 + StableFraction(states[free[slot]].MapIndex) * 0.50;
                weights[slot] = weight;
                totalWeight += weight;
            }

            var counts = new long[stateCount];
            long assigned = 0;
            for (var slot = 0; slot < freeCount; slot++)
            {
                var index = free[slot];
                counts[index] = Math.Max(0, slot == freeCount - 1
                    ? remaining - assigned
                    : (long)(remaining * weights[slot] / totalWeight));
                assigned += counts[index];
            }
            for (var index = 0; index < stateCount; index++)
                if (isFixed[index]) counts[index] = Math.Max(0, fixedAt[index]);
                else if (authored[index] > 0) counts[index] = Math.Max(0, (long)(authored[index] * scale));
            return counts;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(authored);
            ArrayPool<long>.Shared.Return(fixedAt);
            ArrayPool<bool>.Shared.Return(isFixed);
            ArrayPool<int>.Shared.Return(free);
            ArrayPool<double>.Shared.Return(weights);
        }
    }

    private static int CollectFreePopulationIndices(ScenarioState[] states, long[] authored, bool[] isFixed, int[] free)
    {
        var freeCount = 0;
        for (var index = 0; index < states.Length; index++)
            if (authored[index] == 0 && !isFixed[index] && !LakeRegions.IsWaterState(states[index]))
                free[freeCount++] = index;
        if (freeCount > 0) return freeCount;
        for (var index = 0; index < states.Length; index++)
            if (authored[index] == 0 && !isFixed[index])
                free[freeCount++] = index;
        return freeCount;
    }

    private static void ApplyStatedRegionFigures(ScenarioState state, HistoryDataLoader.RegionFigures figures)
    {
        state.DealtCultures = figures.Cultures is { Count: > 0 } ? HistoryDataLoader.MixSignature(figures.Cultures) : null;
        if (figures.Buildings is not null)
        {
            state.Buildings.Clear();
            foreach (var (kind, level) in figures.Buildings)
                if (level > 0) state.Buildings[kind] = level;
        }
        if (figures.Resources is not null)
        {
            state.ResourceDeposits.Clear();
            foreach (var (commodity, amount) in figures.Resources)
                if (amount > 0f) state.ResourceDeposits[commodity] = amount;
        }
    }

    /// <summary>
    /// How many farms and factories each region opens with, decided for the country first.
    ///
    /// Each region used to work out its own and round down: a farm per four million people
    /// with at least one, and a factory per five million town-dwellers. That made the count
    /// depend on how finely the map happened to cut the country rather than on the country.
    /// Russia is seventy-nine regions of under two million, so it opened with seventy-nine
    /// farms - twice what its people call for - and not one factory; France, Britain, Turkey
    /// and Poland the same. China, in thirty-two regions of forty million, had a hundred and
    /// seventy-three. The total now comes from all of a country's people at once and is handed
    /// to its regions by largest remainder, so it is the same however the map is drawn and a
    /// region still gets the part of it its own people account for.
    ///
    /// Which people: the country's farms go where its countryside is and its factories where
    /// its towns are. The number of farms is still a farm per so many people - that is what
    /// the markets were tuned against - but a city region holds few of them.
    /// </summary>
    internal static (int Farms, int Industry)[] SeedBuildings(Campaign campaign, Nation nation,
        IReadOnlyList<ScenarioState> states, IReadOnlyList<long> counts, IReadOnlyList<float> urban = null)
    {
        var count = states.Count;
        var result = new (int Farms, int Industry)[count];
        if (count == 0) return result;

        var defines = campaign?.Defines ?? new Defines();
        var rural = ArrayPool<double>.Shared.Rent(count);
        var industry = ArrayPool<double>.Shared.Rent(count);
        var farms = ArrayPool<double>.Shared.Rent(count);
        var farmShares = ArrayPool<int>.Shared.Rent(count);
        var industryShares = ArrayPool<int>.Shared.Rent(count);
        try
        {
            double everyone = 0;
            double countryside = 0;
            double industrySum = 0;
            for (var index = 0; index < count; index++)
            {
                var people = Math.Max(0, counts[index]);
                everyone += people;
                var share = urban is null ? StateUrbanisation(nation, states[index].MapIndex) : urban[index];
                var ruralVal = people * (1.0 - share);
                var industryVal = people * (double)share / MathF.Max(1f, defines.SeedUrbanPeoplePerIndustry);
                rural[index] = ruralVal;
                industry[index] = industryVal;
                countryside += ruralVal;
                industrySum += industryVal;
            }

            // The old floor of one farm, kept for the country rather than for each of its regions:
            // a country with anybody in it farms somewhere, however small it is.
            var farmTotal = (int)Math.Round(everyone / MathF.Max(1f, defines.SeedPeoplePerFarm));
            if (farmTotal == 0 && everyone > 0) farmTotal = 1;
            for (var index = 0; index < count; index++)
                farms[index] = countryside > 0
                    ? farmTotal * rural[index] / countryside
                    : everyone > 0 ? farmTotal * Math.Max(0, counts[index]) / everyone : 0;

            FillLargestRemainder(farms.AsSpan(0, count), farmTotal, counts, farmShares.AsSpan(0, count));
            FillLargestRemainder(industry.AsSpan(0, count), (int)Math.Round(industrySum), counts, industryShares.AsSpan(0, count));

            for (var index = 0; index < count; index++) result[index] = (farmShares[index], industryShares[index]);
            return result;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rural);
            ArrayPool<double>.Shared.Return(industry);
            ArrayPool<double>.Shared.Return(farms);
            ArrayPool<int>.Shared.Return(farmShares);
            ArrayPool<int>.Shared.Return(industryShares);
        }
    }

    private readonly struct RemainderSlot
    {
        public readonly double Fraction;
        public readonly long People;
        public readonly int Index;

        public RemainderSlot(double fraction, long people, int index)
        {
            Fraction = fraction;
            People = people;
            Index = index;
        }
    }

    private static readonly Comparison<RemainderSlot> CompareRemainderSlot = static (a, b) =>
    {
        var cmp = b.Fraction.CompareTo(a.Fraction);
        if (cmp != 0) return cmp;
        cmp = b.People.CompareTo(a.People);
        return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
    };

    private static void FillLargestRemainder(ReadOnlySpan<double> exact, int total, IReadOnlyList<long> people, Span<int> shares)
    {
        var count = exact.Length;
        if (count == 0) return;
        var given = 0;
        for (var index = 0; index < count; index++)
        {
            var whole = (int)Math.Floor(Math.Max(0, exact[index]));
            shares[index] = whole;
            given += whole;
        }
        if (given >= total) return;
        var slots = ArrayPool<RemainderSlot>.Shared.Rent(count);
        try
        {
            for (var index = 0; index < count; index++)
                slots[index] = new RemainderSlot(Math.Max(0, exact[index]) - shares[index], people[index], index);
            var span = slots.AsSpan(0, count);
            span.Sort(CompareRemainderSlot);
            for (var step = 0; given < total; step++, given++)
                shares[span[step % count].Index]++;
        }
        finally
        {
            ArrayPool<RemainderSlot>.Shared.Return(slots);
        }
    }

    /// <summary>
    /// Ties the emergent economy to the scenario's historical figures. Run once, after
    /// states, buildings and pops exist: it prices one market pass and records, per
    /// nation, the factor that turns weekly gross output into the GDP the scenario was
    /// authored with. Day zero therefore still reads exactly 2024, and every week after
    /// that GDP moves because production moved.
    ///
    /// Without this the switch to emergent output would silently rewrite every country's
    /// GDP to whatever the building set happened to produce - accurate to the model and
    /// wrong against the world.
    /// </summary>
    public static void CalibrateOutput(Campaign campaign)
    {
        foreach (var n in campaign.Nations) ProductionCapacity.Initialize(n);
        MarketSystem.Prime(campaign);

        var gdpRegions = EconomyValueAdded.WeeklyRegions.Begin(campaign);
        foreach (var nation in campaign.Nations)
        {
            float commodityVa = 0f, servicesVa = 0f, burn = 0f;
            var weeklyVa = campaign.Defines.OrganicValueAddedGdpEnabled
                ? EconomyValueAdded.ComputeNationWeeklyValueAdded(
                    campaign, nation, out commodityVa, out servicesVa, out burn, true, gdpRegions)
                : nation.GrossOutput;
            if (campaign.Defines.OrganicValueAddedGdpEnabled)
            {
                nation.WeeklyCommodityValueAdded = commodityVa;
                nation.WeeklyServicesValueAdded = servicesVa;
                nation.WeeklyIntermediateBurn = burn;
            }
            var annualised = weeklyVa * 52f;
            nation.OutputScale = annualised > 0.0001f && nation.Gdp > 0f
                ? nation.Gdp / annualised
                : 1f;
        }

        MarketSystem.RevalueHistoricalTrade(campaign);
        LastCalibrationReport = BuildCalibrationReport(campaign);
    }

    /// <summary>
    /// Written by the last calibration pass, for the developer console. Verifying that
    /// day-zero emergent output still reproduces the authored 2024 figures is the whole
    /// point of the calibration, so the numbers that prove it stay readable in-game.
    /// </summary>
    public static string LastCalibrationReport { get; private set; } = "No calibration recorded.";

    internal static float AnnualisedOutput(Campaign campaign, Nation nation)
    {
        var weekly = campaign.Defines.OrganicValueAddedGdpEnabled
            ? nation.WeeklyCommodityValueAdded + nation.WeeklyServicesValueAdded
            : nation.GrossOutput;
        return weekly * 52f * nation.OutputScale;
    }

    private static string BuildCalibrationReport(Campaign campaign)
    {
        var lines = new List<string> { "Emergent output calibration (day zero):" };
        var top = new List<Nation>();
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
            if (nations[i].Gdp > 0f) top.Add(nations[i]);
        top.Sort(static (a, b) => b.Gdp.CompareTo(a.Gdp));
        var limit = Math.Min(10, top.Count);
        for (var i = 0; i < limit; i++)
        {
            var nation = top[i];
            // Net value-added (commodities after intermediate burn, plus services) is what GDP
            // calibrates against; gross output would double-count the production chains.
            var emergent = AnnualisedOutput(campaign, nation);
            var drift = nation.Gdp <= 0f ? 0f : (emergent - nation.Gdp) / nation.Gdp * 100f;
            lines.Add($"  {nation.Tag} {nation.Name}: authored {nation.Gdp:N1}B, emergent {emergent:N1}B " +
                      $"({drift:+0.00;-0.00;0.00}%), scale {nation.OutputScale:0.####}, staffed {nation.EmployedShare:P0}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// What a rate of taxation is worth to this country in a week.
    ///
    /// The interface offers a slider and has to say what moving it would do, and the only
    /// honest way to answer is with the expression the weekly tick actually uses. Two
    /// copies of a formula are two formulas: the second one is right until somebody edits
    /// the first, and then the panel quietly lies about the country's finances.
    /// </summary>
    public static float WeeklyTaxAt(Nation nation, float rate, bool atWar = false) =>
        BudgetCore.AmountAtRate(nation, BudgetCore.Find("income_tax"), nation.Gdp / 52f, atWar, rate);

    /// <summary>
    /// Fill in the weekly figures and the explanations behind them, without moving money.
    ///
    /// The weekly tick does this as a side effect of running the week, and it does not run
    /// on day zero and does not survive a save - a breakdown keeps its parts in a private
    /// list and the serialiser writes public fields. Between them that is a budget screen
    /// reading zero for the first week of every campaign and for up to six days after every
    /// load, which is what "the economy sometimes zeroes out" turned out to be.
    ///
    /// Everything here is a pure read of the state: BudgetCore.Evaluate and Itemise compute,
    /// StabilityCore.Target reports a target it does not apply. Nothing is added to a
    /// treasury, so calling it twice in a day is not a week run twice.
    ///
    /// Only for countries somebody is looking at. Composing seventeen labels for two hundred
    /// and sixty cabinets nobody reads is the cost the weekly tick already refuses to pay.
    /// </summary>
    public static void Explain(Campaign campaign) => Explain(campaign, restoring: false);

    internal static void Explain(Campaign campaign, bool restoring)
    {
        if (campaign is null) return;
        foreach (var nation in campaign.Nations)
        {
            if (!nation.IsHuman) continue;
            SovereignFinance.Prepare(campaign, nation, false);
            var atWar = false;
            var liveWars = Warfare.LiveWars(campaign);
            for (var wi = 0; wi < liveWars.Count; wi++)
            {
                var war = liveWars[wi];
                if (!war.Ended && war.Involves(nation.Id)) { atWar = true; break; }
            }

            var weeklyOutput = nation.Gdp / 52f;
            // Rebuilding an empty UI breakdown must not settle a second budget. Rates
            // may have changed since that week, and actual receipts can differ from plan.
            if (!restoring || !nation.SettledPlanKnown)
            {
                var budget = BudgetCore.Evaluate(nation, weeklyOutput, atWar);
                nation.WeeklyTaxIncome = budget.Taxation;
                nation.WeeklyExpenses = budget.Expenses;
                nation.WeeklyBalance = budget.Balance;
                nation.SettledPlanBalance = budget.Balance;
                nation.SettledPlanKnown = true;
                nation.SettledRatesSignature = BudgetCore.RatesSignature(nation);
            }
            BudgetCore.Itemise(nation, weeklyOutput, atWar, campaign);
            nation.Budget.Settle(nation.WeeklyBalance, Loc.Get("rounding"));

            StabilityCore.Target(campaign, nation, nation.StabilityDrivers);

            var scarcity = MathF.Max(0f, nation.ShortageIndex - campaign.Defines.ScarcityTolerance);
            InflationCore.Target(campaign, nation, weeklyOutput, atWar, scarcity, nation.InflationDrivers);

            var cabinet = GovernmentFocusCatalog.Of(nation.GovernmentFocus);
            var government = PoliticsCore.GovernmentOf(nation);
            var ideology = PoliticsCore.IdeologyOf(nation);
            var focusWarSupport = cabinet.WarSupport + government.WarSupport + ideology.WarSupport;
            nation.WarSupportDrivers.Begin("War support, weekly", "share");
            nation.WarSupportDrivers.Add("Government focus on national security", focusWarSupport);
            nation.WarSupportDrivers.Settle(0f, "held at its limit");
        }
    }

    /// <summary>
    /// The country-card line under the war-support percent. Peace says the figure does not
    /// apply. A war names the largest pieces already on <see cref="Nation.WarSupportDrivers"/>.
    /// Reading it does not refill the breakdown or move the number.
    /// </summary>
    public static string DescribeWarSupport(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return "";
        var atWar = false;
        var wars = Warfare.LiveWars(campaign);
        for (var i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war is not null && !war.Ended && war.Involves(nation.Id)) { atWar = true; break; }
        }
        if (!atWar)
            return Loc.Get("War support does not apply while the country is at peace.");

        var drivers = nation.WarSupportDrivers;
        if (drivers is null || !drivers.HasEntries)
            return Loc.Get("At war. This week's reasons for war support have not been drawn yet.");

        var entries = drivers.Entries;
        var first = -1;
        var second = -1;
        var third = -1;
        var firstMag = -1f;
        var secondMag = -1f;
        var thirdMag = -1f;
        for (var i = 0; i < entries.Count; i++)
        {
            var magnitude = MathF.Abs(entries[i].Value);
            if (magnitude < 0.0000005f) continue;
            if (magnitude > firstMag)
            {
                third = second; thirdMag = secondMag;
                second = first; secondMag = firstMag;
                first = i; firstMag = magnitude;
            }
            else if (magnitude > secondMag)
            {
                third = second; thirdMag = secondMag;
                second = i; secondMag = magnitude;
            }
            else if (magnitude > thirdMag)
            {
                third = i; thirdMag = magnitude;
            }
        }

        var lines = new List<string>(4) { Loc.Get("War support, this week.") };
        void Line(int index)
        {
            if (index < 0) return;
            var entry = entries[index];
            lines.Add(Loc.Get(entry.Source) + " " + Fmt.PercentDelta(entry.Value));
        }
        Line(first);
        Line(second);
        Line(third);
        return string.Join("\n", lines);
    }
}
