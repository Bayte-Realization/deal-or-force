using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Modding;

/// <summary>
/// The player's list of which mods and content packs are on, and the mod order.
/// Shared by the game and the standalone launcher, with no Godot type in this file,
/// so the launcher can show the same order the loader will use.
/// Schema version 1. A missing file means every package keeps its manifest default.
/// This file does not store campaign state and is not part of the save or the fingerprint.
/// </summary>
public sealed class ContentSelection
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, bool> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Dlc { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ModOrder { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement> ExtraSettings { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true, AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip, WriteIndented = true,
        AllowDuplicateProperties = false
    };

    public static ContentSelection Load(string path)
    {
        if (!File.Exists(path)) return new();
        var value = JsonSerializer.Deserialize<ContentSelection>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Empty content selection.");
        value.Normalize();
        return value;
    }

    private void Normalize()
    {
        if (SchemaVersion != 1 || Mods is null || Dlc is null || ModOrder is null)
            throw new InvalidDataException("Unsupported or invalid content selection.");
        Mods = new(Mods, StringComparer.OrdinalIgnoreCase);
        Dlc = new(Dlc, StringComparer.OrdinalIgnoreCase);
    }

    // Writes this profile only. Never rewrites a mod manifest, a dlc.json, or entitlements.
    // Atomic replacement keeps the previous file as a .bak if the replace fails halfway.
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, this, JsonOptions);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Launcher choice when the profile names this id; otherwise the manifest's own enabled flag.</summary>
    public bool IsEnabled(string id, bool dlc, bool defaultValue = true) =>
        (dlc ? Dlc : Mods).TryGetValue(id, out var enabled) ? enabled : defaultValue;

    // The launcher can edit this file while Settings is open. Keep unrelated
    // changes and refuse stale switches instead of reversing someone else's choice.
    internal readonly record struct ModChange(string Id, bool ManifestDefault, bool Expected, bool Enabled);

    internal static bool TryChangeMod(string path, ModChange change)
    {
        var current = Load(path);
        if (current.IsEnabled(change.Id, false, change.ManifestDefault) != change.Expected) return false;
        if (change.Expected == change.Enabled) return true;
        current.Mods[change.Id] = change.Enabled;
        current.Save(path);
        return true;
    }

    /// <summary>Index in <see cref="ModOrder"/>, or the manifest load_order when the player has not arranged this id.</summary>
    public int Order(string id, int fallback)
    {
        var index = ModOrder.FindIndex(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? fallback : index;
    }
}

public sealed record ContentRequirement(string Id, bool Enabled, IReadOnlyList<string> Dependencies);

/// <summary>
/// One dependency walk for the launcher preview and the runtime loader.
/// A cycle, a missing id, or a dependency the player turned off drops the package and records why.
/// The returned list is the order later packages overlay earlier ones. Do not sort it again by file name.
/// </summary>
public static class ContentDependencies
{
    // DFS rejects cycles and propagates missing/disabled dependencies through every level.
    // The resulting order is shared by the launcher preview and the runtime loader.
    public static List<string> Resolve(IEnumerable<ContentRequirement> entries, out Dictionary<string, string> errors)
    {
        var ordered = entries.ToList();
        var walk = new DependencyWalk(ordered);
        foreach (var item in ordered) walk.Visit(item);
        errors = walk.Failures;
        return walk.Result;
    }

    private sealed class DependencyWalk(List<ContentRequirement> entries)
    {
        private readonly Dictionary<string, ContentRequirement> _byId =
            entries.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _done = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> Failures = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Result = new();

        internal bool Visit(ContentRequirement item) => Visit(item.Id);

        private bool Visit(string id)
        {
            if (!_byId.TryGetValue(id, out var item) || !item.Enabled) return false;
            if (_done.Contains(id)) return !Failures.ContainsKey(id);
            if (!_active.Add(id))
            {
                Failures[id] = "Dependency cycle / цикл зависимостей";
                return false;
            }
            foreach (var dependency in item.Dependencies)
                if (!Visit(dependency)) Failures[id] = "Unavailable dependency / недоступна зависимость: " + dependency;
            _active.Remove(id);
            _done.Add(id);
            if (Failures.ContainsKey(id)) return false;
            Result.Add(id);
            return true;
        }
    }
}
