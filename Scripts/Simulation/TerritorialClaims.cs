using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioState
{
    /// <summary>Authored homeland titles, independent of the actual owner/controller.
    /// They are game rules, not a claim that every territorial demand is lawful.</summary>
    public List<string> CoreTags = new();
}

public sealed partial class Nation
{
    // Original region identities, so giving up a title also covers every partition.
    public HashSet<int> RenouncedTerritoryOrigins = new();

    /// <summary>The country renamed itself in play - a proclamation, a formable, a rising -
    /// so its name no longer answering the shipped roster means the world moved, not the data.</summary>
    public bool NameProclaimed;
}

public sealed partial class Defines
{
    public bool AiPrioritisesLostHomeland { get; set; } = true;
    public float PeaceCostHomelandFactor { get; set; } = .65f;
    public float TerritorialClaimWeight { get; set; } = .3f;
}

public enum TerritorialTitle { None, Claim, Homeland }
public readonly record struct TerritorialDispute(ScenarioState Region, Nation Claimant, Nation Holder, TerritorialTitle Title);

/// <summary>Title, ownership and occupation answer three different questions. A treaty
/// changes ownership; it does not silently erase homeland memory. Partitioned regions
/// retain the original identity, including claims on the smaller piece.</summary>
public static class TerritorialClaims
{
    public static int Origin(ScenarioState state) => state.ParentMapIndex > 0 ? state.ParentMapIndex : state.MapIndex;

    private static bool ContainsTag(List<string> tags, string target)
    {
        for (var i = 0; i < tags.Count; i++)
            if (string.Equals(tags[i], target, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static TerritorialTitle TitleOf(Campaign c, Nation nation, ScenarioState region)
    {
        if (c is null || nation is null) return TerritorialTitle.None;
        c.Homelands.TryGetValue(nation.Id, out var home);
        return TitleWithHomelands(nation, region, home);
    }

    // A caller scanning several states can look up the claimant's list once.
    // The list is live and is never retained between decisions or yields.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TerritorialTitle TitleWithHomelands(Nation nation, ScenarioState region, List<int> home)
    {
        if (region is null || region.Unclaimed) return TerritorialTitle.None;
        ReadOnlySpan<int> titles = CollectionsMarshal.AsSpan(home);
        var origin = Origin(region);
        if (nation.RenouncedTerritoryOrigins.Count != 0 && nation.RenouncedTerritoryOrigins.Contains(origin))
            return TerritorialTitle.None;
        if (Named(region.CoreTags, nation.Tag) || titles.Contains(region.MapIndex) ||
            (origin != region.MapIndex && titles.Contains(origin))) return TerritorialTitle.Homeland;
        return Named(region.Claims, nation.Tag) ? TerritorialTitle.Claim : TerritorialTitle.None;
    }

    private static bool Named(List<string> tags, string target) => tags.Count != 0 && ContainsTag(tags, target);

    public static bool HoldsOurHomeland(Campaign c, Nation nation, Nation holder)
    {
        if (nation is null || holder is null || nation.Id == holder.Id ||
            holder.AnswersTo(nation.Id) || nation.AnswersTo(holder.Id)) return false;
        var states = c.StatesOf(holder);
        for (var i = 0; i < states.Length; i++)
            if (TitleOf(c, nation, states[i]) == TerritorialTitle.Homeland) return true;
        return false;
    }

    public static ScenarioState RecoveryGoal(Campaign c, Nation nation, Nation holder)
    {
        var states = c.StatesOf(holder);
        ScenarioState best = null;
        for (var i = 0; i < states.Length; i++)
        {
            var s = states[i];
            if (TitleOf(c, nation, s) != TerritorialTitle.Homeland) continue;
            if (best is null || s.Population > best.Population ||
                (s.Population == best.Population && s.MapIndex < best.MapIndex))
                best = s;
        }
        return best;
    }

    /// <summary>Recovery takes precedence only among affordable, reachable positive
    /// judgements. A claim neither breaks a truce nor removes military deterrence.</summary>
    internal static bool PreferTarget(Campaign c, Nation nation, Nation candidate, float judgement,
        Nation current, float currentJudgement)
    {
        if (judgement <= 0) return current is null && judgement > currentJudgement;
        if (c.Defines.AiPrioritisesLostHomeland && current is not null && currentJudgement > 0)
        {
            var candidateHome = HoldsOurHomeland(c, nation, candidate);
            var currentHome = HoldsOurHomeland(c, nation, current);
            if (candidateHome != currentHome) return candidateHome;
        }
        return current is null || judgement > currentJudgement;
    }

    public static IReadOnlyList<TerritorialDispute> Disputes(Campaign c)
    {
        var rows = new List<TerritorialDispute>();
        if (c is null) return rows;
        // Claimants are named on the region. Walking every country for every region made
        // opening this list a scan of the whole world, and that scan was the freeze.
        var byTag = new Dictionary<string, Nation>(StringComparer.OrdinalIgnoreCase);
        var byMap = new Dictionary<int, Nation>();
        foreach (var nation in c.Nations)
        {
            if (nation.MapIndex > 0 && !byMap.ContainsKey(nation.MapIndex)) byMap[nation.MapIndex] = nation;
            if (!string.IsNullOrEmpty(nation.Tag) && !byTag.ContainsKey(nation.Tag)) byTag[nation.Tag] = nation;
        }
        var homeByRegion = new Dictionary<int, List<int>>();
        foreach (var (id, regions) in c.Homelands)
        {
            if (regions is null) continue;
            foreach (var regionId in regions)
            {
                if (!homeByRegion.TryGetValue(regionId, out var list))
                    homeByRegion[regionId] = list = new List<int>();
                list.Add(id);
            }
        }
        var stateCount = c.States.Count;
        var byMapIndex = System.Buffers.ArrayPool<ScenarioState>.Shared.Rent(stateCount);
        try
        {
            for (var i = 0; i < stateCount; i++) byMapIndex[i] = c.States[i];
            Array.Sort(byMapIndex, 0, stateCount, Comparer<ScenarioState>.Create(static (left, right) => left.MapIndex.CompareTo(right.MapIndex)));
            for (var i = 0; i < stateCount; i++)
            {
                var region = byMapIndex[i];
                if (region.Unclaimed || region.Population <= 0) continue;
                if (!byMap.TryGetValue(region.NationMapIndex, out var holder)) continue;
                var seen = new HashSet<int>();
                void Consider(Nation nation, TerritorialTitle title)
                {
                    if (nation is null || title == TerritorialTitle.None || !seen.Add(nation.Id)) return;
                    if (nation.Id == holder.Id || nation.Movement is not null || nation.Population <= 0) return;
                    if (holder.AnswersTo(nation.Id) || nation.AnswersTo(holder.Id)) return;
                    if (nation.RenouncedTerritoryOrigins.Contains(Origin(region))) return;
                    rows.Add(new TerritorialDispute(region, nation, holder, title));
                }
                if (region.CoreTags is not null)
                    foreach (var tag in region.CoreTags)
                        if (byTag.TryGetValue(tag, out var nation)) Consider(nation, TerritorialTitle.Homeland);
                void Homes(int id)
                {
                    if (!homeByRegion.TryGetValue(id, out var claimants)) return;
                    foreach (var claimantId in claimants) Consider(c.NationById(claimantId), TerritorialTitle.Homeland);
                }
                Homes(region.MapIndex);
                var origin = Origin(region);
                if (origin != region.MapIndex) Homes(origin);
                if (region.Claims is not null)
                    foreach (var tag in region.Claims)
                        if (byTag.TryGetValue(tag, out var nation)) Consider(nation, TerritorialTitle.Claim);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<ScenarioState>.Shared.Return(byMapIndex, clearArray: true);
        }
        return rows;
    }

    public static void Renounce(Campaign c, Nation nation, ScenarioState region)
    {
        if (c is null || nation is null || region is null) return;
        var origin = Origin(region);
        nation.RenouncedTerritoryOrigins.Add(origin);
        if (c.Homelands.TryGetValue(nation.Id, out var home))
            home.RemoveAll(id => id == origin || c.States.Find(s => s.MapIndex == id) is { } s && Origin(s) == origin);
        c.MarkStrategicChange();
    }
}
