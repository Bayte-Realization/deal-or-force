using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// Compact weekly telemetry used by the ledger, tooltips, AI diagnostics and saves.
/// It deliberately stores values instead of presentation-ready strings so mods and
/// alternative frontends can reuse the same deterministic history.
///
/// Saved as a row of numbers rather than an object: see <see cref="NationHistorySampleConverter"/>.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(NationHistorySampleConverter))]
public readonly record struct NationHistorySample(
    int Day,
    float Gdp,
    float Treasury,
    float PopulationMillions,
    float WeeklyIncome,
    float WeeklyExpenses,
    float WeeklyBalance,
    float Productivity,
    float StandardOfLiving,
    float Literacy,
    float Stability,
    float MarketAccess,
    float ShortageIndex,
    float TradeBalance,
    float MilitaryPower,
    float ManpowerMillions,
    float WarSupport,
    float FoodPriceIndex,
    float ConsumerPriceIndex,
    float IndustrialPriceIndex,
    float EnergyPriceIndex,
    float ArmsPriceIndex)
{
    public float PriceIndex(Commodity commodity) => commodity switch
    {
        Commodity.Food => FoodPriceIndex,
        Commodity.ConsumerGoods => ConsumerPriceIndex,
        Commodity.IndustrialMaterials => IndustrialPriceIndex,
        Commodity.Energy => EnergyPriceIndex,
        Commodity.Arms => ArmsPriceIndex,
        _ => 100f
    };
}

public sealed class CampaignHistory
{
    // Kept by age rather than by count, the way a ledger is: every week of the last three
    // years, every fourth week back to ten, a point a quarter beyond that, and nothing older
    // than forty. Fifteen years of every week was 780 points a country and most of every
    // save - 47 MB of an 80 MB save in a long campaign - for charts that draw a decade in a
    // few hundred pixels. This keeps forty years in under half the points.
    //
    // These three are the rule as shipped; a campaign reads its own from the defines
    // (HistoryWeeklyDays, HistoryMonthlyDays, HistoryKeptDays, HistoryOldSampleDays in
    // 95_long_campaign.json), which start at the same values.
    public const int WeeklyDays = 3 * 364;
    public const int MonthlyDays = 10 * 364;
    public const int KeptDays = 50 * 364;
    public const int OldSampleDays = 91;

    /// <summary>
    /// Beyond KeptDays (step D1, the century strip): one sample of each StripDays instead of none,
    /// so a four-hundred-year campaign keeps the whole of its charts at thirty-odd points more a
    /// country and not a point more per week. Zero or less: nothing older than KeptDays, as before.
    /// </summary>
    public const int StripDays = 10 * 364;

    /// <summary>The ledger's resolution by age, as one campaign has it set.</summary>
    internal readonly record struct Bands(int Weekly, int Monthly, int Kept, int OldSpan, int Strip = 0)
    {
        public static readonly Bands Shipped = new(WeeklyDays, MonthlyDays, KeptDays, OldSampleDays, StripDays);

        /// <summary>
        /// Read from the defines and put in order: the stretches cannot overlap backwards, and the
        /// oldest spacing is whole weeks and no finer than the four-week stretch before it.
        /// </summary>
        public static Bands Of(Defines rules)
        {
            if (rules is null) return Shipped;
            var weekly = Math.Max(0, rules.HistoryWeeklyDays);
            var monthly = Math.Max(weekly, rules.HistoryMonthlyDays);
            var kept = Math.Max(monthly, rules.HistoryKeptDays);
            var span = Math.Max(28, rules.HistoryOldSampleDays / 7 * 7);
            // Whole weeks like the old stretch, and no finer than it: a strip of a quarter is no strip.
            var strip = rules.HistoryStripDays <= 0 ? 0 : Math.Max(span, rules.HistoryStripDays / 7 * 7);
            return new Bands(weekly, monthly, kept, span, strip);
        }

        /// <summary>
        /// The same rule without its weekly stretch: how a landless country's ledger is kept.
        /// No stretch at all, not one of no days: ages are counted from the last turn of a year
        /// (ThinAll), so this year's samples have ages below zero and would pass for weekly.
        /// </summary>
        public Bands Coarse() => this with { Weekly = int.MinValue };
    }
    /// <summary>An upper bound on what one country keeps, for whatever reads a count.</summary>
    public const int MaximumSamplesPerNation = WeeklyDays / 7 + (MonthlyDays - WeeklyDays) / 28 + (KeptDays - MonthlyDays) / 91 + 4;
    private readonly Dictionary<int, List<NationHistorySample>> _samples = new();
    private int _lastCapturedDay = -1;

    public IReadOnlyList<NationHistorySample> ForNation(int nationId) =>
        _samples.TryGetValue(nationId, out var values) ? values : Array.Empty<NationHistorySample>();

    public void Reset()
    {
        _samples.Clear();
        _lastCapturedDay = -1;
    }

    /// <summary>The day of a country's newest sample, or -1 when it has none.</summary>
    public int LastDay(int nationId) =>
        _samples.TryGetValue(nationId, out var values) && values.Count > 0 ? values[^1].Day : -1;

    /// <summary>How many countries have a ledger, and how many samples there are in all (for the bench).</summary>
    public (int Series, int Samples) Size()
    {
        var samples = 0;
        foreach (var values in _samples.Values) samples += values.Count;
        return (_samples.Count, samples);
    }

    /// <summary>A retired country's ledger goes with it (LongCampaign). True when there was one.</summary>
    internal bool Forget(int nationId) => _samples.Remove(nationId);

    internal Dictionary<int, List<NationHistorySample>> Export()
    {
        var copy = new Dictionary<int, List<NationHistorySample>>(_samples.Count);
        foreach (var entry in _samples)
            copy.Add(entry.Key, new List<NationHistorySample>(entry.Value));
        return copy;
    }

    internal void Restore(Dictionary<int, List<NationHistorySample>> samples, Defines rules = null)
    {
        _samples.Clear();
        if (samples is not null)
            foreach (var entry in samples)
            {
                if (entry.Value is not { Count: > 0 } src)
                {
                    _samples[entry.Key] = new List<NationHistorySample>();
                    continue;
                }
                var copy = new List<NationHistorySample>(src.Count);
                copy.AddRange(src);
                _samples[entry.Key] = copy;
            }
        var lastCapturedDay = -1;
        foreach (var values in _samples.Values)
            for (var i = 0; i < values.Count; i++)
                if (values[i].Day > lastCapturedDay) lastCapturedDay = values[i].Day;
        _lastCapturedDay = lastCapturedDay;
        // A save from before the thinning keeps all fifteen years of every week; thinned on
        // load, so the file it is saved back into is the smaller one. Against the same yearly
        // mark the campaign last thinned at, so a save made since loads exactly as it was.
        if (_lastCapturedDay >= 0)
        {
            var bands = Bands.Of(rules);
            foreach (var values in _samples.Values) Thin(values, _lastCapturedDay / 364 * 364, bands);
        }
    }

    private float[] _captureMilitaryPower = Array.Empty<float>();
    private float[] _captureWarSupport = Array.Empty<float>();

    public void Capture(Campaign campaign, bool force = false)
    {
        foreach (var _ in CaptureStages(campaign, force)) { }
    }

    /// <summary>Staged weekly history sampling, yielding on <see cref="Campaign.StageOverdue"/> between countries.</summary>
    public IEnumerable<int> CaptureStages(Campaign campaign, bool force = false)
    {
        if (campaign is null || (!force && campaign.ElapsedDays % 7 != 0) || _lastCapturedDay == campaign.ElapsedDays)
            yield break;

        var nationCount = campaign.Nations.Count;
        var militaryPower = _captureMilitaryPower;
        if (militaryPower.Length < nationCount) _captureMilitaryPower = militaryPower = new float[Math.Max(nationCount, 256)];
        var warSupport = _captureWarSupport;
        if (warSupport.Length < nationCount) _captureWarSupport = warSupport = new float[Math.Max(nationCount, 256)];
        if (nationCount > 0) Array.Clear(militaryPower, 0, nationCount);
        var armies = campaign.Armies;
        for (var ai = 0; ai < armies.Count; ai++)
        {
            var army = armies[ai];
            if ((uint)army.NationId < (uint)nationCount)
                militaryPower[army.NationId] += army.Power;
        }
        var fleets = campaign.Fleets;
        for (var fi = 0; fi < fleets.Count; fi++)
        {
            var fleet = fleets[fi];
            if ((uint)fleet.NationId < (uint)nationCount)
                militaryPower[fleet.NationId] += fleet.Hulls * 0.32f;
        }

        for (var i = 0; i < nationCount; i++) warSupport[i] = campaign.Nations[i].WarSupport;
        // Once a week, with the sample itself. This is a country's ledger, not a chart of
        // finished wars, so the war-support line reads wars still going. The six days
        // between samples do not walk the record at all.
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war is null || war.Ended) continue;
            if ((uint)war.AttackerId < (uint)nationCount)
                warSupport[war.AttackerId] = MathF.Min(warSupport[war.AttackerId], war.AttackerWarSupport);
            if ((uint)war.DefenderId < (uint)nationCount)
                warSupport[war.DefenderId] = MathF.Min(warSupport[war.DefenderId], war.DefenderWarSupport);
        }

        // A country without ground has no economy to chart: a movement's ledger is its cadres
        // and its purse, and a point every four weeks draws the same line as one every week. In
        // a save 107 years long the landless movements' weekly rows were 117,000 of 395,000.
        var landlessEvery = Math.Max(7, campaign.Defines.HistoryLandlessSampleDays / 7 * 7);
        var landlessDue = campaign.ElapsedDays % landlessEvery == 0;
        var active = campaign.ActiveNations;
        var sampled = 0;
        for (var ai = 0; ai < active.Count; ai++)
        {
            if (sampled > 0 && sampled % 32 == 0 && Campaign.StageOverdue()) yield return 0;
            var nation = active[ai];
            // A retired country (LongCampaign) has no ledger at all and is not given one.
            if (campaign.IsRetired(nation)) continue;
            // A country that is no more has no week to record. Its history ends where it
            // did, which is what its chart should show - and sixty dead countries writing a
            // row of zeros every week was a fifth of the table. A movement that has dissolved
            // is the same: it was sampled every week for as long as the campaign ran.
            var landless = campaign.ProvinceMap is not null && !campaign.HasOwnedLand(nation);
            if (landless && (nation.Movement is null || nation.Movement.Dissolved) && _samples.ContainsKey(nation.Id))
                continue;
            if (landless && !force && !landlessDue && _samples.ContainsKey(nation.Id)) continue;
            sampled++;
            if (!_samples.TryGetValue(nation.Id, out var values))
            {
                // Room for a year, not for forty: a list grows as it is filled, and a movement
                // born yesterday was handed 32 kB for a ledger it may never write a line of.
                values = new List<NationHistorySample>(landless ? 8 : 32);
                _samples[nation.Id] = values;
            }

            // At the precision a chart can show: four significant figures. Nine digits of a
            // GDP read by nothing but a line two hundred pixels tall were half of every row.
            values.Add(new NationHistorySample(
                campaign.ElapsedDays,
                Chart(nation.Gdp),
                Chart(nation.Treasury),
                Chart(nation.Population / 1_000_000f),
                Chart(nation.WeeklyTaxIncome + nation.WeeklyTariffIncome),
                Chart(nation.WeeklyExpenses),
                Chart(nation.WeeklyBalance),
                Chart(nation.Productivity),
                Chart(nation.StandardOfLiving),
                Chart(nation.Literacy),
                Chart(nation.Stability),
                Chart(nation.MarketAccess),
                Chart(nation.ShortageIndex),
                Chart(nation.WeeklyTradeBalance),
                Chart(militaryPower[nation.Id]),
                Chart(nation.ManpowerReserve / 1_000_000f),
                Chart(warSupport[nation.Id]),
                Chart(PriceIndex(nation, Commodity.Food)),
                Chart(PriceIndex(nation, Commodity.ConsumerGoods)),
                Chart(PriceIndex(nation, Commodity.IndustrialMaterials)),
                Chart(PriceIndex(nation, Commodity.Energy)),
                Chart(PriceIndex(nation, Commodity.Arms))));
        }

        // Thinned once a year rather than every week: the cost is a pass over each list. Every
        // list, not only those that took a sample today: a country that had stopped being
        // sampled was never thinned again and never aged out, so the dead kept the ledger of
        // their last three years at one point a week for the rest of the campaign - 148,600 of
        // 395,000 samples in a save 107 years long.
        if (campaign.ElapsedDays % 364 == 0)
        {
            if (Campaign.StageOverdue()) yield return 0;
            ThinAll(campaign);
        }

        _lastCapturedDay = campaign.ElapsedDays;
    }

    /// <summary>Four significant figures - what a chart, a tooltip or a ledger line can show.</summary>
    internal static float Chart(float value)
    {
        if (!float.IsFinite(value) || value == 0f) return value;
        var magnitude = (int)MathF.Floor(MathF.Log10(MathF.Abs(value)));
        var digits = Math.Clamp(3 - magnitude, 0, 7);
        return (float)Math.Round(value, digits, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The ledger's resolution by age: every sample of the last three years, the first of
    /// each four-week span back to ten, the first of each quarter back to forty, and none
    /// older. Spans are counted from day zero, so the same sample survives every pass and a
    /// thinned list thinned again is the same list.
    ///
    /// Compaction happens in the list itself, write index behind read index. It used to build
    /// the kept samples in a second list and copy them back, and once a campaign had forty
    /// years of them that was **19 MB allocated in one frame** - the single largest allocation
    /// in a day's tick, in the one place that runs once a year and therefore never showed up as
    /// a weekly cost. The predicate, the order and the surviving samples are exactly what they
    /// were; only the second list is gone.
    /// </summary>
    internal static void Thin(List<NationHistorySample> values, int today, int weeklyDays = WeeklyDays) =>
        Thin(values, today, Bands.Shipped with { Weekly = weeklyDays, Strip = 0 });

    private const int StripBucketBase = int.MinValue / 2;

    internal static void Thin(List<NationHistorySample> values, int today, Bands bands)
    {
        if (values.Count == 0) return;
        var weeklyDays = bands.Weekly;
        var kept = 0;
        var lastBucket = int.MinValue;
        for (var read = 0; read < values.Count; read++)
        {
            var sample = values[read];
            var age = today - sample.Day;
            if (age > bands.Kept && bands.Strip <= 0) continue;
            if (age <= weeklyDays)
            {
                values[kept++] = sample;
                lastBucket = int.MinValue;
                continue;
            }
            // The old spans (quarters as shipped) are numbered below zero so they never meet a
            // four-week span's number; the strip beyond them is numbered below those.
            var bucket = age <= bands.Monthly ? sample.Day / 28
                : age <= bands.Kept ? -1 - sample.Day / bands.OldSpan
                : StripBucketBase - sample.Day / bands.Strip;
            if (bucket == lastBucket) continue;
            lastBucket = bucket;
            values[kept++] = sample;
        }
        // The last point of a ledger is never thinned away: a country that stopped being sampled
        // forty years ago keeps the one row that says when its books closed. The chart of a dead
        // country ends on it, and it is how long it has been gone (LongCampaign reads the day).
        if (kept == 0) values[kept++] = values[^1];
        // Nor when it shares a span with the point before it: a country that fell in the second
        // week of a four-week span would otherwise have its chart end three weeks early once
        // those weeks aged out of the weekly stretch. The ledger of a country still being
        // sampled ends inside the weekly stretch, so this never adds a point to it.
        else if (values[kept - 1].Day != values[^1].Day && (today - values[^1].Day <= bands.Kept || bands.Strip > 0))
            values[kept++] = values[^1];
        if (kept < values.Count)
        {
            values.RemoveRange(kept, values.Count - kept);
            if (values.Capacity > Math.Max(64, kept * 2)) values.TrimExcess();
        }
    }

    /// <summary>
    /// The yearly thinning of every ledger there is. A landless country's is kept one step
    /// coarser throughout (no weekly stretch: it is sampled every four weeks, see Capture). A
    /// ledger whose last point has aged out stays as an empty list: that is how Capture knows
    /// the country has been seen, and does not start a dead one a new ledger of zeros.
    /// </summary>
    internal void ThinAll(Campaign campaign)
    {
        // Ages are counted from the last turn of a year, whenever this is asked - the same mark a
        // load thins against (Restore). So the running game, a save of it and whoever loads that
        // save all keep the same points, however often the long-campaign sweep comes by.
        var today = campaign.ElapsedDays / 364 * 364;
        var coarse = campaign.Defines.HistoryLandlessSampleDays > 7 && campaign.ProvinceMap is not null;
        var bands = Bands.Of(campaign.Defines);
        var landlessBands = bands.Coarse();
        foreach (var (id, values) in _samples)
        {
            var landless = coarse && campaign.NationById(id) is { } nation && !campaign.HasOwnedLand(nation);
            Thin(values, today, landless ? landlessBands : bands);
        }
    }

    private static float PriceIndex(Nation nation, Commodity commodity)
    {
        var basePrice = MathF.Max(0.0001f, CommodityCatalog.Get(commodity).BasePrice);
        return nation.Market.TryGetValue(commodity, out var quote) ? quote.Price / basePrice * 100f : 100f;
    }
}
