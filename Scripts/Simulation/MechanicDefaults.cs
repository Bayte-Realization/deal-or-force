using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// Makes a choice of mechanics a mod's or a scenario's own, so its players start with it and nobody has to explain
/// what to switch. A mod gets <see cref="ModFile"/>, a defines file whose <c>Features</c> merge by id with every other
/// mod's; a scenario gets its manifest's <c>era_features</c> ("available" / "unavailable"). Both writes keep every
/// other field of the file, merge into what is already there (a switch the file named and the choice does not
/// mention stays as written), and go through <see cref="ContentWorkbench.WriteBatch"/>: a backup, and no writing
/// over a file changed on disk since it was read.
/// </summary>
public static class MechanicDefaults
{
    /// <summary>The mod's own mechanics file. A defines file: its <c>Features</c> merge by id across mods.</summary>
    public const string ModFile = "common/defines/90_world_mechanics.json";

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };

    private static JsonObject Parse(string text) =>
        string.IsNullOrWhiteSpace(text) ? new JsonObject()
        : JsonNode.Parse(text, NodeOptions, GameDataLoader.ForgivingJson) as JsonObject
          ?? throw new InvalidDataException("The file is not a JSON object.");

    /// <summary>A defines file's text with these switches in its <c>Features</c>, everything else as it was.</summary>
    public static string MergeIntoDefines(string existing, IReadOnlyDictionary<string, bool> switches)
    {
        var root = Parse(existing);
        if (root["Features"] is not JsonObject features)
        {
            features = new JsonObject();
            root["Features"] = features;
        }
        foreach (var (id, on) in Ordered(switches)) features[id] = on;
        return root.ToJsonString(Pretty) + "\n";
    }

    /// <summary>
    /// A scenario manifest's text with these switches in its <c>era_features</c>; a switch it now names is taken out of
    /// <c>disabled_features</c>, so the two never say different things.
    /// </summary>
    public static string MergeIntoScenario(string existing, IReadOnlyDictionary<string, bool> switches)
    {
        var root = Parse(existing);
        if (root["era_features"] is not JsonObject era)
        {
            era = new JsonObject();
            root["era_features"] = era;
        }
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, on) in Ordered(switches))
        {
            era[id] = on ? "available" : "unavailable";
            named.Add(id);
        }
        if (root["disabled_features"] is JsonArray disabled)
            for (var i = disabled.Count - 1; i >= 0; i--)
                if (disabled[i] is JsonValue value && value.TryGetValue<string>(out var id) && named.Contains(id))
                    disabled.RemoveAt(i);
        return root.ToJsonString(Pretty) + "\n";
    }

    private static IEnumerable<KeyValuePair<string, bool>> Ordered(IReadOnlyDictionary<string, bool> switches) =>
        (switches ?? new Dictionary<string, bool>())
            .Where(p => MechanicFeatures.ValidId(p.Key))
            .Select(p => new KeyValuePair<string, bool>(p.Key.ToLowerInvariant(), p.Value))
            .OrderBy(p => p.Key, StringComparer.Ordinal);

    /// <summary>Write the switches into the mod at <paramref name="modRoot"/>. Returns the file written.</summary>
    public static string SaveToMod(string modRoot, IReadOnlyDictionary<string, bool> switches)
    {
        if (switches is null || switches.Count == 0) throw new InvalidDataException("There is nothing to write.");
        ContentWorkbench.EnsureMod(modRoot);
        return Write(modRoot, ModFile, existing => MergeIntoDefines(existing, switches));
    }

    /// <summary>Whether a file lies inside the mod at <paramref name="modRoot"/>, so the workshop may write it.</summary>
    public static bool Within(string modRoot, string file)
    {
        if (string.IsNullOrWhiteSpace(modRoot) || string.IsNullOrWhiteSpace(file)) return false;
        var root = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Write the switches into a scenario manifest that lies in the mod at <paramref name="modRoot"/>.</summary>
    public static string SaveToScenario(string modRoot, string manifestFile, IReadOnlyDictionary<string, bool> switches)
    {
        if (switches is null || switches.Count == 0) throw new InvalidDataException("There is nothing to write.");
        if (!Within(modRoot, manifestFile) || !File.Exists(manifestFile))
            throw new InvalidDataException("This scenario is not in the mod you edit, so it cannot be written from here.");
        var relative = Path.GetRelativePath(modRoot, manifestFile).Replace('\\', '/');
        return Write(modRoot, relative, existing => MergeIntoScenario(existing, switches));
    }

    private static string Write(string modRoot, string relative, Func<string, string> merge)
    {
        var path = ScenarioLibrary.SafePath(modRoot, relative);
        var onDisk = File.Exists(path) ? File.ReadAllText(path) : null;
        var text = merge(onDisk);
        ContentWorkbench.WriteBatch(modRoot,
            new Dictionary<string, string> { [relative] = text },
            new Dictionary<string, string> { [relative] = onDisk! });
        return path;
    }

    /// <summary>
    /// The switches a scenario's manifest decides that decide how the world is built (<see cref="MechanicEntry.AtStart"/>),
    /// so a scenario built from the base map lays its history with them, as a player's start choice does.
    /// </summary>
    public static IReadOnlyDictionary<string, bool> ScenarioStartSwitches(ScenarioManifest manifest)
    {
        if (manifest is null || (manifest.EraFeatures.Count == 0 && manifest.DisabledFeatures.Count == 0)) return null;
        var resolved = EraFeatureRegistry.Resolve(manifest.DisabledFeatures, manifest.EraFeatures, new List<string>());
        var start = resolved
            .Where(p => MechanicCatalogue.Find(p.Key)?.AtStart == true)
            .ToDictionary(p => p.Key, p => p.Value == EraFeatureState.Available, StringComparer.OrdinalIgnoreCase);
        return start.Count == 0 ? null : start;
    }
}
