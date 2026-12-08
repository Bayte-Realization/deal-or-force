using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace DealOrForce.Simulation;

/// <summary>The six layers a campaign's defines come from, bottom to top (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md 3.2).</summary>
public enum DefinesLayer
{
    /// <summary><c>common/defines</c> of the game.</summary>
    Base = 1,
    /// <summary>The mods' <c>common/defines</c>, in load order.</summary>
    Mods = 2,
    /// <summary>The scenario's patch: its add-ons' <c>common/defines</c> in list order, then its manifest's <c>defines</c>. Saved (as <c>ScenarioRules</c>).</summary>
    ScenarioPatch = 3,
    /// <summary>What the world's era names, blended over its entry. Not saved: worked out again on load.</summary>
    Era = 4,
    /// <summary>Defines bound to a mechanic's switch (<see cref="MechanicFeatures.SyncDefine"/>): a mechanic that is off beats the era.</summary>
    FeatureBound = 5,
    /// <summary>A name fixed from outside (<c>SimBench --define</c>): no layer below changes it. Not saved.</summary>
    Pinned = 6,
}

/// <summary>What sits over a campaign's saved defines; see <see cref="DefinesLayers"/>.</summary>
internal sealed class DefinesLayerState
{
    /// <summary>Layer 3, as JSON objects in the order they apply. Re-laid after the mods have been read.</summary>
    public readonly List<string> ScenarioPatches = new();
    /// <summary>Layer 4: the values the world's era gives now, by define name.</summary>
    public Dictionary<string, object> Era = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Layer 6: the values fixed from outside.</summary>
    public readonly Dictionary<string, object> Pins = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>For each name layers 4 and 6 have written, the value that was there before them: what a save holds.</summary>
    public readonly Dictionary<string, object> Under = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The order in which a campaign's defines are made, and what of them is saved.
///
/// A save holds layers 1 to 3 as they stand (<c>ScenarioRules</c>) - the scenario's patch is part of
/// them, so a loaded game needs neither the add-ons nor the manifest. Layers 4 and 6 are written
/// over those values while the game runs and taken back off for a save: the era layer is worked
/// out again on load from the era's state (<see cref="EraSource"/>), a pin is a bench's business.
/// Layer 5 is what <see cref="MechanicFeatures"/> already did and is unchanged.
///
/// 2024 has none of this: no patch, no era, no pin, <see cref="DefinesLayerState"/> stays null and
/// every call here returns at its first line.
/// </summary>
public static class DefinesLayers
{
    /// <summary>The layers bottom to top: the later one wins where both name a define.</summary>
    public static readonly IReadOnlyList<DefinesLayer> Order = new[]
    {
        DefinesLayer.Base, DefinesLayer.Mods, DefinesLayer.ScenarioPatch,
        DefinesLayer.Era, DefinesLayer.FeatureBound, DefinesLayer.Pinned,
    };

    /// <summary>
    /// Where the era layer comes from: the world's era state to the defines it names now (name to a
    /// number or a switch). Set by the era code; null while there is none, which is every world today.
    /// </summary>
    public static Func<Campaign, IReadOnlyDictionary<string, object>> EraSource { get; set; }

    // ---- layer 3 -----------------------------------------------------------------------------

    /// <summary>
    /// Lays the scenario's patch: <paramref name="patches"/> (JSON objects of define names) in the order
    /// given - the add-ons', then the scenario's own - over what the base and the mods made. Kept, so it
    /// can be laid again over a mod read after it (<see cref="AfterMods"/>).
    /// </summary>
    public static void SetScenarioPatches(Campaign campaign, IEnumerable<string> patches, ICollection<string> errors)
    {
        if (campaign is null || patches is null) return;
        var list = patches.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0) return;
        var state = campaign.DefinesLayerState ??= new DefinesLayerState();
        state.ScenarioPatches.Clear();
        state.ScenarioPatches.AddRange(list);
        LayScenarioPatches(campaign, state, errors);
    }

    private static void LayScenarioPatches(Campaign campaign, DefinesLayerState state, ICollection<string> errors)
    {
        foreach (var patch in state.ScenarioPatches)
        {
            try { GameDataLoader.ApplyDefinesPatch(campaign.Defines, patch, errors); }
            catch (System.Text.Json.JsonException e) { errors?.Add("defines: " + e.Message); }
        }
    }

    /// <summary>
    /// After the mods' defines are in (<c>ModLoader.ApplyCampaignData</c>): the scenario's patch goes over them
    /// again, as layer 3 stands above layer 2, and the layers over it are laid once more.
    /// </summary>
    public static void AfterMods(Campaign campaign, ICollection<string> errors = null)
    {
        var state = campaign?.DefinesLayerState;
        if (state is null) return;
        state.Under.Clear(); // the mods have written over whatever was saved here
        LayScenarioPatches(campaign, state, errors);
        LayOverlay(campaign, state);
    }

    // ---- layers 4 to 6 -----------------------------------------------------------------------

    /// <summary>Fixes <paramref name="name"/> to <paramref name="value"/> above every other layer; false when there is no such define.</summary>
    public static bool Pin(Campaign campaign, string name, object value)
    {
        if (campaign is null || !GameDataLoader.DefinesProperties.TryGetValue(name ?? "", out var property) || !property.CanWrite) return false;
        object converted;
        try { converted = Convert.ChangeType(value, property.PropertyType, CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { return false; }
        var state = campaign.DefinesLayerState ??= new DefinesLayerState();
        state.Pins[property.Name] = converted;
        state.Era.Remove(property.Name);
        LayOverlay(campaign, state);
        return true;
    }

    /// <summary>
    /// Works the era layer out from <see cref="EraSource"/> and lays it. Called when the era's weekly step moves
    /// and on load; a world with no era source (or one that names nothing) leaves its defines as they were.
    /// </summary>
    public static void RecomputeEra(Campaign campaign)
    {
        if (campaign is null) return;
        var state = campaign.DefinesLayerState;
        var values = EraSource?.Invoke(campaign);
        if (state is null && (values is null || values.Count == 0)) return;
        state ??= campaign.DefinesLayerState = new DefinesLayerState();
        state.Era = values is null ? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, object>(values, StringComparer.OrdinalIgnoreCase);
        LayOverlay(campaign, state);
    }

    /// <summary>For the load of a save: layers 1 to 3 were read from it, layers 4 to 6 are made again.</summary>
    public static void AfterLoad(Campaign campaign) => RecomputeEra(campaign);

    private static void LayOverlay(Campaign campaign, DefinesLayerState state)
    {
        TakeOff(campaign, state);
        if (state.Era.Count == 0 && state.Pins.Count == 0) return;
        var defines = campaign.Defines;
        foreach (var (name, value) in state.Era.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (state.Pins.ContainsKey(name) || !Writable(name, out var property)) continue;
            Write(defines, property, value, state.Under);
        }
        // Layer 5: a mechanic that is off wins over the era's value for its define.
        MechanicFeatures.SyncDefines(campaign);
        foreach (var (name, value) in state.Pins.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (Writable(name, out var property)) Write(defines, property, value, state.Under);
    }

    /// <summary>Gives layers 4 and 6 back the values they stood on.</summary>
    private static void TakeOff(Campaign campaign, DefinesLayerState state)
    {
        if (state.Under.Count == 0) return;
        foreach (var (name, under) in state.Under)
            if (Writable(name, out var property)) property.SetValue(campaign.Defines, under);
        state.Under.Clear();
    }

    private static bool Writable(string name, out PropertyInfo property) =>
        GameDataLoader.DefinesProperties.TryGetValue(name, out property) && property.CanWrite;

    private static void Write(Defines defines, PropertyInfo property, object value, Dictionary<string, object> under)
    {
        object converted;
        try { converted = value is null ? null : Convert.ChangeType(value, property.PropertyType, CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { return; }
        if (converted is null) return;
        under.TryAdd(property.Name, property.GetValue(defines));
        property.SetValue(defines, converted);
    }

    // ---- the save ----------------------------------------------------------------------------

    /// <summary>
    /// The defines a save writes: layers 1 to 3 (and 5, as before). The campaign's own object while nothing
    /// sits over it; otherwise a copy with the era's and the pins' values taken off.
    /// </summary>
    public static Defines ForSave(Campaign campaign)
    {
        var defines = campaign.Defines;
        var state = campaign.DefinesLayerState;
        if (state is null || state.Under.Count == 0) return defines;
        var copy = (Defines)SaveSnapshotCloner.CloneObject(defines);
        foreach (var (name, under) in state.Under)
            if (Writable(name, out var property)) property.SetValue(copy, under);
        return copy;
    }
}
