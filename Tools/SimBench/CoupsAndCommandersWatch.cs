using System;
using System.Globalization;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// `--coups-commanders [days]` (step C0 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md): the two numbers the
/// characters must not move, measured before there are characters.
///
/// Coups are counted from the chronicle by sequence, a week at a time (it keeps the last
/// WorldChronicle.Capacity entries, so a long run must read it as it goes). A commander is any army
/// group whose Commander is not Generals.Unassigned; their mean StaffSkill is sampled every 30 days
/// and averaged over each decade. Read-only: it draws nothing from campaign.Random and writes
/// nothing to the campaign, so a run with it has the fingerprint of a run without it.
///
/// With `--aging` the same watch rides along the aging run (AgingReport), so one 30-year run gives
/// both the day's cost and these baselines.
/// </summary>
internal sealed class CoupsAndCommandersWatch
{
    private const int DecadeDays = 3650;
    private const int SkillSampleDays = 30;
    private const int ChronicleReadDays = 7;

    private readonly int _seed;
    private readonly int _startDay;
    private long _lastSequence;
    private int _decadeStart;

    private readonly Tally _decade = new();
    private readonly Tally _total = new();
    private int _decades;

    private sealed class Tally
    {
        public int Coups, Counter, Plots, Foiled, CoupCivilWars, CovertCoups, Missed;
        public double SkillSum;
        public long CommanderSum;
        public int Samples;
        public float SkillMin = float.MaxValue, SkillMax = float.MinValue;

        public void Add(Tally other)
        {
            Coups += other.Coups; Counter += other.Counter; Plots += other.Plots; Foiled += other.Foiled;
            CoupCivilWars += other.CoupCivilWars; CovertCoups += other.CovertCoups; Missed += other.Missed;
            SkillSum += other.SkillSum; CommanderSum += other.CommanderSum; Samples += other.Samples;
            SkillMin = Math.Min(SkillMin, other.SkillMin); SkillMax = Math.Max(SkillMax, other.SkillMax);
        }

        public double MeanSkill => Samples == 0 || CommanderSum == 0 ? 0 : SkillSum / CommanderSum;
        public double MeanCommanders => Samples == 0 ? 0 : CommanderSum / (double)Samples;
        public void Clear()
        {
            Coups = Counter = Plots = Foiled = CoupCivilWars = CovertCoups = Missed = 0;
            SkillSum = 0; CommanderSum = 0; Samples = 0;
            SkillMin = float.MaxValue; SkillMax = float.MinValue;
        }
    }

    public CoupsAndCommandersWatch(Campaign c, int seed)
    {
        _seed = seed;
        _startDay = c.ElapsedDays;
        _decadeStart = 0;
        var entries = c.Chronicle.Entries;
        _lastSequence = entries.Count == 0 ? 0 : entries[^1].Sequence;
        SampleCommanders(c, _decade);
    }

    /// <summary>Called after every simulated day.</summary>
    public void Day(Campaign c)
    {
        var day = c.ElapsedDays - _startDay;
        if (day % ChronicleReadDays == 0) ReadChronicle(c);
        if (day % SkillSampleDays == 0) SampleCommanders(c, _decade);
        if (day - _decadeStart >= DecadeDays) CloseDecade(c, day);
    }

    /// <summary>The part decade still open, then the whole run. Returns the summary line.</summary>
    public void Finish(Campaign c)
    {
        ReadChronicle(c);
        var day = c.ElapsedDays - _startDay;
        if (day > _decadeStart) CloseDecade(c, day);
        var years = day / 365.0;
        var perDecade = years <= 0 ? 0 : _total.Coups * 10.0 / years;
        Console.WriteLine(
            FormattableString.Invariant($"C0_SUMMARY seed={_seed} days={day} years={years:0.0} coups={_total.Coups} counter_coups={_total.Counter} ") +
            FormattableString.Invariant($"coups_per_decade={perDecade:0.00} seizures_per_decade={(years <= 0 ? 0 : (_total.Coups + _total.Counter) * 10.0 / years):0.00} ") +
            FormattableString.Invariant($"plots={_total.Plots} foiled={_total.Foiled} coup_civil_wars={_total.CoupCivilWars} covert_coups={_total.CovertCoups} ") +
            FormattableString.Invariant($"commander_skill_mean={_total.MeanSkill:0.0000} commanders_mean={_total.MeanCommanders:0.0} ") +
            FormattableString.Invariant($"skill_min={(_total.Samples == 0 ? 0 : _total.SkillMin):0.000} skill_max={(_total.Samples == 0 ? 0 : _total.SkillMax):0.000} ") +
            FormattableString.Invariant($"commanders_fallen={Generals.CommandersFallen} great_battles={Generals.GreatBattles} chronicle_missed={_total.Missed}"));
    }

    private void CloseDecade(Campaign c, int day)
    {
        _decades++;
        Console.WriteLine(
            FormattableString.Invariant($"C0_DECADE seed={_seed} n={_decades} days={_decadeStart}-{day} to={c.Date.Display()} coups={_decade.Coups} counter_coups={_decade.Counter} ") +
            FormattableString.Invariant($"plots={_decade.Plots} foiled={_decade.Foiled} coup_civil_wars={_decade.CoupCivilWars} covert_coups={_decade.CovertCoups} ") +
            FormattableString.Invariant($"commander_skill_mean={_decade.MeanSkill:0.0000} commanders_mean={_decade.MeanCommanders:0.0} ") +
            FormattableString.Invariant($"skill_samples={_decade.Samples} chronicle_missed={_decade.Missed}"));
        _total.Add(_decade);
        _decade.Clear();
        _decadeStart = day;
    }

    private void ReadChronicle(Campaign c)
    {
        var entries = c.Chronicle.Entries;
        if (entries.Count == 0) return;
        // Entries are kept in sequence order; walk back to the first one not yet read.
        var first = entries.Count;
        while (first > 0 && entries[first - 1].Sequence > _lastSequence) first--;
        if (first == 0 && entries[0].Sequence > _lastSequence + 1)
            _decade.Missed += (int)(entries[0].Sequence - _lastSequence - 1);
        for (var i = first; i < entries.Count; i++)
        {
            switch (entries[i].Kind)
            {
                case "coup": _decade.Coups++; break;
                case "coup_counter": _decade.Counter++; break;
                case "coup_plot": _decade.Plots++; break;
                case "coup_foiled": _decade.Foiled++; break;
                case "coup_civil_war": _decade.CoupCivilWars++; break;
                case "covert_coup_done": _decade.CovertCoups++; break;
            }
        }
        _lastSequence = entries[^1].Sequence;
    }

    private static void SampleCommanders(Campaign c, Tally into)
    {
        var count = 0;
        double sum = 0;
        foreach (var group in c.ArmyGroups)
        {
            if (string.IsNullOrWhiteSpace(group.Commander) || group.Commander == Generals.Unassigned) continue;
            if (c.NationById(group.NationId) is null) continue;
            count++;
            sum += group.StaffSkill;
            if (group.StaffSkill < into.SkillMin) into.SkillMin = group.StaffSkill;
            if (group.StaffSkill > into.SkillMax) into.SkillMax = group.StaffSkill;
        }
        into.SkillSum += sum;
        into.CommanderSum += count;
        into.Samples++;
    }

    /// <summary>The standalone report: run the days with the watch and nothing else.</summary>
    public static int Run(Campaign c, int days, int seed)
    {
        c.IsPaused = false;
        Console.WriteLine($"Coups and commanders (C0): {days} day(s), seed {seed}, step {c.TickHours}h.");
        var watch = new CoupsAndCommandersWatch(c, seed);
        var started = c.ElapsedDays;
        while (c.ElapsedDays - started < days)
        {
            if (!SimulationReportProgress.TickDay(c, out var failure))
            { Console.WriteLine("C0_FAIL " + failure); return 1; }
            watch.Day(c);
        }
        watch.Finish(c);
        Console.WriteLine("C0_FINGERPRINT " + CampaignFingerprint.Of(c).ToString(CultureInfo.InvariantCulture));
        return 0;
    }
}
