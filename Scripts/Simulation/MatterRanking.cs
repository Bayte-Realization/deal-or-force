using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// One thing that could want attention, as the ranking sees it: what kind it is (the key its stake
/// is written under in common/attention), how bad it is within its kind, how many days are left
/// before it decides itself (-1: none), and how new it is (0 to 1, the world's news only).
/// </summary>
public readonly record struct Matter(string Id, string Key, float Severity, int DaysLeft = -1, float Fresh = 0f);

/// <summary>The weights one ranking runs on. A plain value, so a test can write its own.</summary>
public sealed class MatterWeights
{
    /// <summary>How much of a kind's stake even its mildest case carries, 0 to 1.</summary>
    public float Floor { get; init; } = 0.35f;
    /// <summary>From how many days away a deadline begins to press.</summary>
    public float DeadlineDays { get; init; } = 30f;
    /// <summary>How much a deadline that is today adds, as a share of the matter's own cost.</summary>
    public float DeadlineBoost { get; init; } = 0.8f;
    /// <summary>How much brand-new adds, as a share of the matter's own cost.</summary>
    public float FreshBoost { get; init; }
    public float DefaultStake { get; init; } = 30f;
    public IReadOnlyDictionary<string, float> Stakes { get; init; } = new Dictionary<string, float>();

    /// <summary>
    /// What leaving a matter of this kind costs: its own line, else the line of the family it
    /// belongs to ("war" for "war.losing"), else the default.
    /// </summary>
    public float StakeOf(string key)
    {
        if (string.IsNullOrEmpty(key)) return DefaultStake;
        if (Stakes.TryGetValue(key, out var own)) return own;
        var dot = key.IndexOf('.');
        return dot > 0 && Stakes.TryGetValue(key[..dot], out var family) ? family : DefaultStake;
    }

    public static MatterWeights Player => Read("player");
    public static MatterWeights World => Read("world");

    private static MatterWeights Read(string section) => new()
    {
        Floor = AttentionTable.Number(section, "floor", 0.35f),
        DeadlineDays = AttentionTable.Number(section, "deadline_days", 30f),
        DeadlineBoost = AttentionTable.Number(section, "deadline_boost", 0.8f),
        FreshBoost = AttentionTable.Number(section, "fresh_boost", section == "world" ? 0.6f : 0f),
        DefaultStake = AttentionTable.Number(section, "default_stake", 30f),
        Stakes = AttentionTable.Numbers(section + "_stakes")
    };
}

/// <summary>
/// What counts first. A matter is worth what it costs if left - the stake of its kind, scaled by
/// how bad this one is - and the more the nearer its deadline or the newer the news. Pure: the
/// same matters and the same weights always come out in the same order, whoever asks and in
/// whatever order they were read.
/// </summary>
public static class MatterRanking
{
    public static float Score(Matter matter, MatterWeights weights)
    {
        var floor = Share(weights.Floor);
        var cost = MathF.Max(0f, weights.StakeOf(matter.Key)) * (floor + (1f - floor) * Share(matter.Severity));
        var near = matter.DaysLeft >= 0 && weights.DeadlineDays > 0f
            ? Share(1f - matter.DaysLeft / weights.DeadlineDays) : 0f;
        return cost * (1f + MathF.Max(0f, weights.DeadlineBoost) * near + MathF.Max(0f, weights.FreshBoost) * Share(matter.Fresh));
    }

    /// <summary>Which comes first: the costlier, then the nearer deadline, then by name, so a tie never flickers.</summary>
    public static int Compare(Matter a, Matter b, MatterWeights weights)
    {
        var byScore = Score(b, weights).CompareTo(Score(a, weights));
        if (byScore != 0) return byScore;
        var aDays = a.DaysLeft >= 0 ? a.DaysLeft : int.MaxValue;
        var bDays = b.DaysLeft >= 0 ? b.DaysLeft : int.MaxValue;
        return aDays != bDays ? aDays.CompareTo(bDays) : string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>The same things, what counts most first. Nothing is dropped.</summary>
    public static List<T> Rank<T>(IEnumerable<T> things, Func<T, Matter> matterOf, MatterWeights weights)
    {
        var ranked = new List<T>(things);
        ranked.Sort((a, b) => Compare(matterOf(a), matterOf(b), weights));
        return ranked;
    }

    private static float Share(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}
