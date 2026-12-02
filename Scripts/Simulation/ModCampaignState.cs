using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DealOrForce.Simulation;

/// <summary>
/// What a code mod keeps in the world it runs in: text values by key, one table per package. Saved with
/// the campaign and part of its fingerprint, but only when something is in it, so a world without mods
/// saves and hashes exactly as before. Before 2 December a compiled mod had nowhere to put a counter that
/// should outlive a save: whatever it counted was gone when the save was loaded.
///
/// Write only from a day hook or a pass replacement (the simulation's write window); a frame hook reads.
/// A package that is not enabled keeps its table in the save untouched, and gets it back when it is enabled again.
/// </summary>
public sealed class ModCampaignState
{
    /// <summary>Keys one package may keep. A mod that needs more is keeping a database, not a campaign's state.</summary>
    public const int MaxKeysPerMod = 4096;
    /// <summary>Characters in one key.</summary>
    public const int MaxKeyLength = 128;
    /// <summary>Characters in one value.</summary>
    public const int MaxValueLength = 65536;

    private readonly SortedDictionary<string, SortedDictionary<string, string>> _byMod = new(StringComparer.Ordinal);

    public bool IsEmpty => _byMod.Count == 0;

    /// <summary>The value a package stored under this key, or null.</summary>
    public string Get(string modId, string key) =>
        modId is not null && key is not null && _byMod.TryGetValue(modId, out var table) && table.TryGetValue(key, out var value) ? value : null;

    /// <summary>Store a value; null removes the key. A key or value past the limits is refused with the reason.</summary>
    public void Set(string modId, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("A mod's state needs the mod's id.", nameof(modId));
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength)
            throw new InvalidDataException($"A state key is 1 to {MaxKeyLength} characters.");
        if (value is null)
        {
            if (_byMod.TryGetValue(modId, out var existing) && existing.Remove(key) && existing.Count == 0) _byMod.Remove(modId);
            return;
        }
        if (value.Length > MaxValueLength) throw new InvalidDataException($"A state value is at most {MaxValueLength} characters.");
        if (!_byMod.TryGetValue(modId, out var table)) _byMod[modId] = table = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!table.ContainsKey(key) && table.Count >= MaxKeysPerMod)
            throw new InvalidDataException($"A mod keeps at most {MaxKeysPerMod} state keys.");
        table[key] = value;
    }

    /// <summary>A number stored by <see cref="SetNumber"/>, or the fallback.</summary>
    public double GetNumber(string modId, string key, double fallback = 0) =>
        double.TryParse(Get(modId, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>A number, written in the invariant culture so a save reads the same on every machine. NaN and infinity are refused.</summary>
    public void SetNumber(string modId, string key, double value)
    {
        if (!double.IsFinite(value)) throw new InvalidDataException("A state number must be finite.");
        Set(modId, key, value.ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>The keys a package keeps, in order.</summary>
    public IReadOnlyCollection<string> Keys(string modId) =>
        modId is not null && _byMod.TryGetValue(modId, out var table) ? table.Keys : Array.Empty<string>();

    /// <summary>Everything, in order: for the save and the fingerprint.</summary>
    internal IEnumerable<KeyValuePair<string, SortedDictionary<string, string>>> Tables => _byMod;

    internal Dictionary<string, Dictionary<string, string>> Export()
    {
        if (IsEmpty) return null;
        var copy = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (mod, table) in _byMod) copy[mod] = new Dictionary<string, string>(table, StringComparer.Ordinal);
        return copy;
    }

    /// <summary>Read a save's tables. A row past the limits is dropped rather than loaded: a save is not trusted input.</summary>
    internal void Import(Dictionary<string, Dictionary<string, string>> saved)
    {
        _byMod.Clear();
        if (saved is null) return;
        foreach (var (mod, table) in saved)
        {
            if (string.IsNullOrWhiteSpace(mod) || table is null) continue;
            foreach (var (key, value) in table)
            {
                if (value is null || string.IsNullOrEmpty(key) || key.Length > MaxKeyLength || value.Length > MaxValueLength) continue;
                if (_byMod.TryGetValue(mod, out var existing) && existing.Count >= MaxKeysPerMod) break;
                Set(mod, key, value);
            }
        }
    }
}

public sealed partial class Campaign
{
    /// <summary>What code mods keep in this world; see <see cref="ModCampaignState"/>.</summary>
    public ModCampaignState ModState { get; } = new();
}
