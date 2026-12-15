using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>A sparse style overlay. Loading and editing a draft never change live catalogues.</summary>
public sealed class AppearanceWorkbench
{
    public const string Terrain = "map_data/terrain_settings.json";
    public const string Palette = "interface/99_editor_palette.json";
    public sealed record Dial(string Key, float Min, float Max, float Current);
    public readonly Dial[] Dials =
    {
        new("relief_shading", 0, 2, TerrainCatalog.ReliefShading),
        new("relief_strength", 0, 8, TerrainCatalog.ReliefStrength),
        new("detail_strength", 0, 1, TerrainCatalog.DetailStrength),
        new("political_opacity", 0, 1, TerrainCatalog.PoliticalOpacity),
        new("relief_color_opacity", 0, 1, TerrainCatalog.ReliefColorOpacity),
        new("terrain_blend_texels", .2f, 8, TerrainCatalog.TerrainBlendTexels)
    };
    private static readonly string[] Favourites =
    {
        "shell.paper", "shell.paper_muted", "shell.brass_hi", "shell.plate_bottom",
        "text.accent", "state.positive", "state.warning", "state.negative"
    };
    public readonly string[] Colours;

    private readonly string _root;
    private readonly Dictionary<string, string> _baseline = new();
    private readonly Dictionary<string, JsonObject> _source = new();
    private readonly Dictionary<string, JsonNode> _changes = new();
    private static readonly JsonSerializerOptions Formatting = new() { WriteIndented = true };

    public AppearanceWorkbench(string root)
    {
        _root = root;
        Colours = Favourites.Concat(InterfaceSkin.Tokens.Select(pair => pair.Token))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(k => InterfaceSkin.Has(k) && !Dials.Any(d => d.Key == k)).ToArray();
        foreach (var relative in new[] { Terrain, Palette })
        {
            var path = ScenarioLibrary.SafePath(root, relative);
            ContentWorkbench.RejectLinks(path);
            var text = File.Exists(path) ? File.ReadAllText(path) : null;
            // Do not discard comments or duplicate properties in a hand-edited file.
            var doc = text is null ? new JsonObject() : JsonNode.Parse(text,
                documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException(relative);
            _baseline[relative] = text;
            _source[relative] = doc;
        }
        var palette = _source[Palette];
        if (palette.ContainsKey("colours") && palette["colours"] is not JsonObject)
            throw new InvalidDataException(Palette + " / colours");
        foreach (var dial in Dials)
        {
            var value = Number(dial);
            if (!float.IsFinite(value) || value < dial.Min || value > dial.Max)
                throw new InvalidDataException(Terrain + " / " + dial.Key);
        }
        foreach (var key in Colours) CheckColour(Colour(key));
    }

    public bool Dirty => _changes.Count > 0;
    public bool Changed(string key) => _changes.ContainsKey(key);
    public void Revert(string key) => _changes.Remove(key);

    public float Number(Dial dial) =>
        (_changes.GetValueOrDefault(dial.Key) ?? _source[Terrain][dial.Key])?.GetValue<float>() ?? dial.Current;

    public string Colour(string key) =>
        (_changes.GetValueOrDefault(key) ?? _source[Palette]["colours"]?[key])?.GetValue<string>() ?? InterfaceSkin.Colour(key);

    public void SetNumber(string key, float value)
    {
        var dial = Array.Find(Dials, d => d.Key == key);
        if (dial is null || !float.IsFinite(value) || value < dial.Min || value > dial.Max)
            throw new ArgumentOutOfRangeException(nameof(value), key);
        Revert(key);
        if (Number(dial) != value) _changes[key] = JsonValue.Create(value);
    }

    private static void CheckColour(string value)
    {
        if (value is null || value.Length is not (4 or 5 or 7 or 9) || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out _))
            throw new InvalidDataException("Expected #RRGGBB or #RRGGBBAA.");
    }

    public void SetColour(string key, string value)
    {
        if (Array.IndexOf(Colours, key) < 0) throw new ArgumentException(key);
        CheckColour(value);
        Revert(key);
        if (!string.Equals(Colour(key), value, StringComparison.OrdinalIgnoreCase))
            _changes[key] = JsonValue.Create(value);
    }

    public void Save()
    {
        if (!Dirty) return;
        var drafts = new Dictionary<string, JsonObject>();
        foreach (var (key, value) in _changes)
        {
            var relative = Array.IndexOf(Colours, key) >= 0 ? Palette : Terrain;
            if (!drafts.TryGetValue(relative, out var document))
                drafts[relative] = document = _source[relative].DeepClone().AsObject();
            var target = relative == Palette ? (document["colours"] ??= new JsonObject()).AsObject() : document;
            target[key] = value.DeepClone();
        }
        var files = new Dictionary<string, string>();
        foreach (var (relative, draft) in drafts)
            files[relative] = draft.ToJsonString(Formatting) + "\n";
        ContentWorkbench.EnsureMod(_root);
        ContentWorkbench.WriteBatch(_root, files, _baseline);
        foreach (var (relative, text) in files)
        {
            _source[relative] = drafts[relative];
            _baseline[relative] = text;
        }
        _changes.Clear();
    }
}
