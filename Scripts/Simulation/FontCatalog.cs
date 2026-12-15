using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DealOrForce.Simulation;

/// <summary>Layered typefaces for the interface, map and launcher. A mod can
/// set one face for everything and then specialise the roles it cares about.</summary>
public static class FontCatalog
{
    /// <summary>One declared face.</summary>
    public readonly struct Face
    {
        public Face(string role, string file, string[] families = null, float scale = 1, string physicalFile = "")
        {
            Scale = scale;
            PhysicalFile = physicalFile;
            Role = role ?? "";
            File = file ?? "";
            Families = families ?? Array.Empty<string>();
        }

        public string Role { get; }
        public string PhysicalFile { get; }
        public float Scale { get; }

        /// <summary>The resolved path, ready for the engine to load.</summary>
        public string File { get; }
        public string[] Families { get; }
    }

    private sealed class Snapshot
    {
        public static readonly Snapshot Empty = new(
            new Dictionary<string, Face>(StringComparer.OrdinalIgnoreCase),
            baseLoaded: false, dirtyFromOverlay: false, loadedKey: "");

        public readonly Dictionary<string, Face> Faces;
        public readonly bool BaseLoaded;
        public readonly bool DirtyFromOverlay;
        public readonly string LoadedKey;

        public Snapshot(
            Dictionary<string, Face> faces,
            bool baseLoaded, bool dirtyFromOverlay, string loadedKey)
        {
            Faces = faces;
            BaseLoaded = baseLoaded;
            DirtyFromOverlay = dirtyFromOverlay;
            LoadedKey = loadedKey;
        }
    }

    private static readonly object SyncLock = new();
    private static Snapshot _state = Snapshot.Empty;

    /// <summary>Raised whenever the table is rebuilt, so a loaded face can be dropped.</summary>
    public static event Action Changed;

    public static int Count => Volatile.Read(ref _state).Faces.Count;

    public static IEnumerable<Face> All => Volatile.Read(ref _state).Faces.Values;

    /// <summary>The file for a role, or empty when nothing declares it and the engine's own is used.</summary>
    public static string FileOf(string role) =>
        !string.IsNullOrEmpty(role) && Volatile.Read(ref _state).Faces.TryGetValue(role, out var face) ? face.File : "";

    public static string PhysicalFileOf(string role) =>
        !string.IsNullOrEmpty(role) && Volatile.Read(ref _state).Faces.TryGetValue(role, out var face) ? face.PhysicalFile : "";

    public static float ScaleOf(string role) =>
        !string.IsNullOrEmpty(role) && Volatile.Read(ref _state).Faces.TryGetValue(role, out var face) ? face.Scale : 1f;

    public static string[] FamiliesOf(string role) =>
        !string.IsNullOrEmpty(role) && Volatile.Read(ref _state).Faces.TryGetValue(role, out var face)
            ? face.Families
            : Array.Empty<string>();

    /// <summary>Read the base game's own `fonts/` tree, replacing whatever was loaded.</summary>
    public static void Load() => Load(force: false, notify: true);

    public static void Load(bool force) => Load(force, notify: true);

    public static void Load(bool force, bool notify)
    {
        var root = GameDataLoader.DataFolder("fonts");
        var cacheKey = $"{ModOverlayPolicy.IsActive}|{root ?? ""}";
        lock (SyncLock)
        {
            var current = Volatile.Read(ref _state);
            if (!force && current.BaseLoaded && !current.DirtyFromOverlay &&
                string.Equals(current.LoadedKey, cacheKey, StringComparison.Ordinal))
                return;

            var faces = new Dictionary<string, Face>(StringComparer.OrdinalIgnoreCase);
            if (root is not null)
                DataCatalogLoader.LoadTree("fonts", root, null,
                    (json, origin) => MergeInto(faces, json, "res://game/fonts", origin, null, root), null);
            Volatile.Write(ref _state, new Snapshot(
                faces, baseLoaded: true, dirtyFromOverlay: false, loadedKey: cacheKey));
        }
        if (notify) Changed?.Invoke();
    }

    /// <summary>Layer one package's `fonts/` tree over what is already loaded.</summary>
    public static void LoadTree(string directory, string assetRoot, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        var loadedAny = false;
        lock (SyncLock)
        {
            var current = Volatile.Read(ref _state);
            var faces = new Dictionary<string, Face>(current.Faces, StringComparer.OrdinalIgnoreCase);
            DataCatalogLoader.LoadTree("fonts", directory, errors,
                (json, origin) => MergeInto(faces, json, assetRoot, origin, errors, directory),
                () => loadedAny = true);
            Volatile.Write(ref _state, new Snapshot(
                faces, current.BaseLoaded, dirtyFromOverlay: true, current.LoadedKey));
        }
        if (loadedAny) Changed?.Invoke();
    }

    /// <summary>Merge one declaration file. A role is a path, or an object holding one.</summary>
    public static void Merge(string json, string assetRoot, string origin, List<string> errors)
    {
        lock (SyncLock)
        {
            var current = Volatile.Read(ref _state);
            var faces = new Dictionary<string, Face>(current.Faces, StringComparer.OrdinalIgnoreCase);
            MergeInto(faces, json, assetRoot, origin, errors);
            Volatile.Write(ref _state, new Snapshot(
                faces, current.BaseLoaded, dirtyFromOverlay: true, current.LoadedKey));
        }
        Changed?.Invoke();
    }

    private static void MergeInto(Dictionary<string, Face> faces, string json, string assetRoot, string origin,
        List<string> errors, string directory = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"{origin}: expected an object");
            return;
        }

        var body = root;
        if (root.TryGetProperty("fonts", out var declared) && declared.ValueKind == JsonValueKind.Object)
            body = declared;

        // A more specific declaration wins within a file regardless of JSON order.
        // Later files and enabled packages still layer in the normal load order.
        foreach (var declaration in body.EnumerateObject().OrderBy(d => d.Name == "*" ? 0 :
                     d.Name.EndsWith(".*", StringComparison.Ordinal) ? 1 : 2))
        {
            var selector = declaration.Name;
            var value = declaration.Value;
            if (selector == "*" || selector.EndsWith(".*", StringComparison.Ordinal))
            {
                var prefix = selector[..^1];
                var keys = faces.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach (var key in keys) Apply(key, value);
            }
            else
            {
                Apply(selector, value);
                // Old map themes used map.cities for all place names. An explicit
                // map group or either new role switches to independent lettering.
                if (selector == "map.cities" && !body.TryGetProperty("map.*", out _) &&
                    !body.TryGetProperty("*", out _) && !body.TryGetProperty("map.regions", out _) &&
                    !body.TryGetProperty("map.rivers", out _) &&
                    !(value.ValueKind == JsonValueKind.Object && value.TryGetProperty("scale", out _)))
                {
                    Apply("map.regions", value);
                    Apply("map.rivers", value);
                }
            }
        }

        void Apply(string role, JsonElement value)
        {
            var obj = value.ValueKind == JsonValueKind.Object;
            if (obj && GameDataLoader.IsRemoved(value, $"{origin}:{role}"))
            {
                faces.Remove(role);
                return;
            }

            var path = value.ValueKind == JsonValueKind.String ? value.GetString() :
                obj && value.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.String ? file.GetString() : null;
            var names = obj && value.TryGetProperty("system_families", out var families) && families.ValueKind == JsonValueKind.Array
                ? families.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()).ToArray() : null;
            var scale = 1f;
            JsonElement number = default;
            var sized = obj && value.TryGetProperty("scale", out number);
            if (sized && (number.ValueKind != JsonValueKind.Number || !number.TryGetSingle(out scale) ||
                          !float.IsFinite(scale) || scale < 0.6f || scale > 1.8f))
            {
                errors?.Add($"{origin}: {role} scale must be between 0.6 and 1.8.");
                return;
            }
            if (path is null && names is null)
            {
                if (sized && faces.TryGetValue(role, out var prior))
                    faces[role] = new Face(role, prior.File, prior.Families, scale, prior.PhysicalFile);
                else errors?.Add($"{origin}: font role '{role}' is neither a path nor a declaration");
                return;
            }

            path = (path ?? "").Trim().Replace('\\', '/');
            if (path.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase) &&
                assetRoot?.TrimEnd('/', '\\').EndsWith("/fonts", StringComparison.OrdinalIgnoreCase) == true)
                path = path[6..];
            var physical = "";
            if (path.Length > 0 && !path.Contains("://"))
            {
                if (path.Contains(':') || path.StartsWith('/') || path.Split('/').Contains(".."))
                {
                    errors?.Add($"{origin}: font path must be relative to fonts/.");
                    return;
                }
                if (!string.IsNullOrWhiteSpace(directory))
                    physical = Path.GetFullPath(Path.Combine(directory, path));
            }
            faces[role] = new Face(role, GameDataLoader.ResolveAssetPath(path, assetRoot), names, scale, physical);
        }
    }
}
