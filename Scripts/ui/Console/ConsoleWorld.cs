using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// What the console's newer commands need from the game, and nothing that needs the engine: the
/// campaign, what is selected, whether a network game is connected, a camera to point, and the
/// way into the world for a read or a write. The window fills it from <see cref="ConsoleContext"/>;
/// the test stand fills it with a bootstrap world.
/// </summary>
internal sealed class ConsoleWorld
{
    public Func<Campaign> GetCampaign { get; init; } = () => null;
    public Func<bool> IsNetworkGame { get; init; } = () => false;
    public Func<Nation> GetSelectedNation { get; init; } = () => null;
    public Action<Nation> SelectNation { get; init; } = _ => { };
    public Func<ScenarioState> GetSelectedState { get; init; } = () => null;
    public Action<ScenarioState> SelectState { get; init; } = _ => { };
    public Func<int> GetSelectedProvinceId { get; init; } = () => 0;

    /// <summary>Point the camera at a latitude and longitude from a distance. Null when there is no map.</summary>
    public Action<float, float, float> Focus { get; init; }

    public Action Refresh { get; init; } = () => { };
    public Func<string> ModFingerprint { get; init; } = () => "";
    public Func<IReadOnlyList<string>> Packages { get; init; } = () => Array.Empty<string>();
    public Func<string> EngineVersion { get; init; } = () => "";

    /// <summary>The frame counters <c>perf</c> measures between two calls. Null where there are no frames.</summary>
    public Func<ConsolePerfSample> TakePerfSample { get; init; }

    /// <summary>
    /// Run a change to the world under its write gate, on a step boundary, the way the window's
    /// runner does it while the simulation thread is going. Unset, the gate is taken here.
    /// </summary>
    public Action<Campaign, Action<Campaign>> RunWrite { get; init; } = WriteUnderGate;

    /// <summary>The last perf reading, so the next one can measure the stretch between them.</summary>
    internal ConsolePerfSample? LastPerf;

    public Campaign Campaign => GetCampaign();

    /// <summary>The country a command is about: the one named, else the selected, else yours.</summary>
    public Nation Nation(string text)
    {
        var campaign = Campaign;
        if (campaign is null) return null;
        var wanted = (text ?? "").Trim();
        if (wanted.Length == 0) return GetSelectedNation() ?? campaign.Player;
        return NationNamed(campaign, wanted);
    }

    /// <summary>A country by tag, then by its exact name, then by part of its name - a living one first.</summary>
    public static Nation NationNamed(Campaign campaign, string text)
    {
        var wanted = (text ?? "").Trim();
        if (campaign is null || wanted.Length == 0) return null;
        return campaign.NationByTag(wanted) ??
               campaign.Nations.FirstOrDefault(nation =>
                   string.Equals(nation.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(nation.DisplayName, wanted, StringComparison.OrdinalIgnoreCase)) ??
               campaign.Nations.Where(nation => nation.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                   .OrderByDescending(nation => campaign.StatesOf(nation).Length > 0)
                   .ThenByDescending(nation => nation.Population)
                   .FirstOrDefault();
    }

    /// <summary>The region a command is about: the one named, else the selected.</summary>
    public ScenarioState Region(string text)
    {
        var campaign = Campaign;
        if (campaign is null) return null;
        var wanted = (text ?? "").Trim();
        return wanted.Length == 0 ? GetSelectedState() : RegionNamed(campaign, wanted);
    }

    /// <summary>A region by its exact name or code, then by part of its name.</summary>
    public static ScenarioState RegionNamed(Campaign campaign, string text)
    {
        var wanted = (text ?? "").Trim();
        if (campaign is null || wanted.Length == 0) return null;
        return campaign.States.FirstOrDefault(state =>
                   string.Equals(state.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(state.DisplayName, wanted, StringComparison.OrdinalIgnoreCase)) ??
               campaign.States.FirstOrDefault(state =>
                   state.Iso.Length > 0 && string.Equals(state.Iso, wanted, StringComparison.OrdinalIgnoreCase)) ??
               campaign.States.Where(state => state.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                   .OrderByDescending(state => state.Population)
                   .FirstOrDefault();
    }

    /// <summary>A province typed as 1234 or #1234, if the map has it.</summary>
    public static bool TryProvince(Campaign campaign, string text, out int province)
    {
        province = 0;
        var wanted = (text ?? "").Trim().TrimStart('#');
        return campaign?.ProvinceMap is not null && int.TryParse(wanted, out province) &&
               province > 0 && province <= campaign.ProvinceMap.ProvinceCount;
    }

    /// <summary>The provinces a region is made of, water left out.</summary>
    public static List<int> ProvincesOf(Campaign campaign, ScenarioState state)
    {
        var provinces = new List<int>();
        var map = campaign?.ProvinceMap;
        if (map is null || state is null) return provinces;
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (map.ProvinceToState[province] == state.MapIndex && !map.IsWater(province)) provinces.Add(province);
        return provinces;
    }

    /// <summary>
    /// A last word that names a country, and the words before it: "cede Lower Saxony FRA" is
    /// the region "Lower Saxony" and France. Null when the last word is not a country.
    /// </summary>
    public static (string Text, Nation Nation) SplitTrailingNation(Campaign campaign, string[] words)
    {
        if (campaign is null || words.Length < 2) return (string.Join(' ', words), null);
        var nation = campaign.NationByTag(words[^1]);
        return nation is null ? (string.Join(' ', words), null) : (string.Join(' ', words[..^1]), nation);
    }

    /// <summary>
    /// Read the world between two steps. A read waits for the simulation to reach a boundary;
    /// if it does not within two seconds, the command says so instead of freezing the frame.
    /// </summary>
    public string Read(Func<Campaign, string> body)
    {
        var campaign = Campaign;
        if (campaign is null) return ConsoleText.L("No campaign.");
        if (!campaign.TryEnterRead(2000)) return ConsoleText.L("The world is busy finishing a step. Try again in a moment.");
        try { return body(campaign); }
        finally { campaign.ExitRead(); }
    }

    /// <summary>Change the world under its write gate, then let the interface redraw.</summary>
    public string Write(Func<Campaign, string> body)
    {
        var campaign = Campaign;
        if (campaign is null) return ConsoleText.L("No campaign.");
        var answer = "";
        RunWrite(campaign, world => answer = body(world));
        Refresh();
        return answer;
    }

    private static void WriteUnderGate(Campaign campaign, Action<Campaign> action)
    {
        campaign.AccessGate.EnterWrite();
        try
        {
            campaign.FinishStep();
            action(campaign);
        }
        finally { campaign.AccessGate.ExitWrite(); }
    }
}

/// <summary>One reading of the counters `perf` compares: time, frames, the campaign clock and the collector.</summary>
internal readonly record struct ConsolePerfSample(
    double Seconds,
    long Frames,
    int ElapsedDays,
    int Gen0,
    int Gen1,
    int Gen2,
    double PauseMilliseconds,
    long AllocatedBytes,
    long HeapBytes,
    double FrameProcessMilliseconds);
