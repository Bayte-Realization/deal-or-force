// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class PeaceShape
{
    [ThreadStatic] private static Dictionary<int, ScenarioState> _settleByIndexScratch;
    [ThreadStatic] private static Dictionary<int, Nation> _settleNationsByMapScratch;
    [ThreadStatic] private static Dictionary<int, List<int>> _settleLoserStatesScratch;
    [ThreadStatic] private static Stack<List<int>> _settleListPool;
    [ThreadStatic] private static HashSet<int> _settleWinnerRegionsScratch;

    // Rebuild from the live lists in their original order. Keeping these
    // scans out of the border solver lets a long campaign walk thousands
    // of entries without triggering recompilation of the entire solver.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static (Dictionary<int, ScenarioState> ByIndex, HashSet<int> WinnerRegions,
        Dictionary<int, List<int>> LoserStates) IndexSettlementRegions(
        Campaign campaign, Nation winner, HashSet<int> loserIndices)
    {
        var byIndex = _settleByIndexScratch ??= new Dictionary<int, ScenarioState>();
        byIndex.Clear();
        var winnerRegions = _settleWinnerRegionsScratch ??= new HashSet<int>();
        winnerRegions.Clear();
        var loserStates = _settleLoserStatesScratch ??= new Dictionary<int, List<int>>();
        var listPool = _settleListPool ??= new Stack<List<int>>();
        foreach (var existing in loserStates.Values)
        {
            existing.Clear();
            listPool.Push(existing);
        }
        loserStates.Clear();

        var winnerMap = winner is null ? int.MinValue : winner.MapIndex;
        var allStates = campaign.States;
        for (var si = 0; si < allStates.Count; si++)
        {
            var state = allStates[si];
            byIndex[state.MapIndex] = state;
            if (state.NationMapIndex == winnerMap) winnerRegions.Add(state.MapIndex);
            if (loserIndices.Contains(state.NationMapIndex))
            {
                if (!loserStates.TryGetValue(state.NationMapIndex, out var list))
                {
                    list = listPool.Count > 0 ? listPool.Pop() : new List<int>(8);
                    loserStates[state.NationMapIndex] = list;
                }
                list.Add(state.MapIndex);
            }
        }
        return (byIndex, winnerRegions, loserStates);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Dictionary<int, Nation> IndexDefeatedNations(Campaign campaign, HashSet<int> loserIndices)
    {
        var nationsByMap = _settleNationsByMapScratch ??= new Dictionary<int, Nation>();
        nationsByMap.Clear();
        var nations = campaign.Nations;
        for (var ni = 0; ni < nations.Count; ni++)
        {
            var n = nations[ni];
            if (loserIndices.Contains(n.MapIndex)) nationsByMap.TryAdd(n.MapIndex, n);
        }
        return nationsByMap;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AddHeldHomelands(Campaign campaign, Regions graph, Nation winner,
        HashSet<int> anchors, Kernels.NativePeaceAnchors.Survey survey, ushort[] control)
    {
        var states = campaign.States;
        if (winner is null) return;
        campaign.Homelands.TryGetValue(winner.Id, out var home);
        for (var si = 0; si < states.Count; si++)
        {
            var state = states[si];
            if (survey is not null)
            {
                // Region zero is absent from Graph, even when it has controlled provinces.
                if (state is not null && state.MapIndex > 0 && (uint)state.MapIndex < (uint)survey.Held.Length &&
                    survey.Held[state.MapIndex] > 0 &&
                    TerritorialClaims.TitleWithHomelands(winner, state, home) == TerritorialTitle.Homeland)
                    anchors.Add(state.MapIndex);
                continue;
            }
            if (TerritorialClaims.TitleWithHomelands(winner, state, home) != TerritorialTitle.Homeland ||
                !graph.Provinces.TryGetValue(state.MapIndex, out var provs)) continue;
            for (var pi = 0; pi < provs.Count; pi++)
                if (control[provs[pi]] == (ushort)winner.MapIndex)
                {
                    anchors.Add(state.MapIndex);
                    break;
                }
        }
    }
}
