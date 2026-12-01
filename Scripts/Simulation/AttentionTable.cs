using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// The numbers behind "what deserves a look now" (common/attention): what each kind of matter
/// costs if it is left, for a player and for a watcher of the world, and which of the world's
/// events the director's camera goes to. Sections of `name: number` and of `name: "word"`, so a
/// mod changes one line without restating the rest. Presentation only: nothing in the simulation
/// reads it, and no fingerprint carries it.
/// </summary>
public static class AttentionTable
{
    private static Dictionary<string, Dictionary<string, float>> _numbers;
    private static Dictionary<string, Dictionary<string, string>> _words;
    private static readonly Dictionary<string, float> NoNumbers = new();
    private static readonly Dictionary<string, string> NoWords = new();

    /// <summary>Grows with every change of the tables, so a cached reading of them can tell.</summary>
    public static int Revision { get; private set; }

    public static float Number(string section, string key, float fallback)
    {
        EnsureLoaded();
        return _numbers.TryGetValue(section, out var table) && table.TryGetValue(key, out var value) ? value : fallback;
    }

    public static IReadOnlyDictionary<string, float> Numbers(string section)
    {
        EnsureLoaded();
        return _numbers.TryGetValue(section, out var table) ? table : NoNumbers;
    }

    public static IReadOnlyDictionary<string, string> Words(string section)
    {
        EnsureLoaded();
        return _words.TryGetValue(section, out var table) ? table : NoWords;
    }

    /// <summary>Read the base game's tables again; mods layer over them through <see cref="Merge"/>.</summary>
    public static void ResetCatalog()
    {
        _numbers = new(StringComparer.OrdinalIgnoreCase);
        _words = new(StringComparer.OrdinalIgnoreCase);
        Revision++;
        foreach (var document in GameDataLoader.DataDocuments("common", "attention"))
            using (document)
                Merge(document.RootElement);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        EnsureLoaded();
        if (root.ValueKind != JsonValueKind.Object) return;
        Revision++;
        foreach (var section in root.EnumerateObject())
        {
            if (section.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"common/attention: '{section.Name}' needs a table.");
                continue;
            }
            foreach (var entry in section.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetSingle(out var number) && float.IsFinite(number))
                    Table(_numbers, section.Name)[entry.Name] = Math.Clamp(number, 0f, 100000f);
                else if (entry.Value.ValueKind == JsonValueKind.String)
                    Table(_words, section.Name)[entry.Name] = entry.Value.GetString().Trim();
                else if (entry.Value.ValueKind == JsonValueKind.Null)
                {
                    Table(_numbers, section.Name).Remove(entry.Name);
                    Table(_words, section.Name).Remove(entry.Name);
                }
                else errors?.Add($"common/attention: '{section.Name}.{entry.Name}' needs a number or a word.");
            }
        }
    }

    private static Dictionary<string, T> Table<T>(Dictionary<string, Dictionary<string, T>> all, string section)
    {
        if (!all.TryGetValue(section, out var table)) all[section] = table = new(StringComparer.OrdinalIgnoreCase);
        return table;
    }

    private static void EnsureLoaded()
    {
        if (_numbers is null) ResetCatalog();
    }
}
