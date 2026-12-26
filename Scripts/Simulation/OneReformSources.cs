using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Inspect ordinary event declarations in the same order as the game, without applying an overlay.</summary>
internal static class OneReformSources
{
    internal readonly record struct Source(string Layer, string File, int? Line, bool Removed)
    {
        internal string Display => Layer + "  " + File + (Line is int row ? ":" + row : "") +
            (Removed ? "  " + Loc.Get("studio.reform.removed") : "");
    }

    internal static IReadOnlyList<Source> Find(string id, IEnumerable<(string Id, string Root)> packages)
    {
        var result = new List<Source>();
        var scenario = ScenarioContent.Files(["events"]).ToHashSet(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in GameDataLoader.DataFiles("events"))
        {
            var layer = scenario.Contains(path) ? "studio.reform.scenario" : "studio.reform.base";
            Add(result, id, Loc.Get(layer), path);
        }
        foreach (var (package, root) in packages)
        {
            var folder = ScenarioLibrary.SafePath(root, "events");
            if (!Directory.Exists(folder)) continue;
            ContentWorkbench.RejectLinks(folder);
            foreach (var file in StructuredData.Files(folder, SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase))
                Add(result, id, Loc.Format("studio.reform.mod_fmt", package), file);
        }
        return result;
    }

    private static void Add(List<Source> result, string id, string layer, string path)
    {
        try
        {
            ContentWorkbench.RejectLinks(path);
            var json = StructuredData.ReadJson(path);
            using var doc = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var row in doc.RootElement.EnumerateObject())
            {
                if (!row.Name.Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
                // Line offsets in the converted JSON do not describe the original YAML.
                int? line = StructuredData.IsYaml(path) ? null : Line(json, row.Name);
                result.Add(new(layer, "events/" + Path.GetFileName(path), line, GameDataLoader.IsRemoved(row.Value)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // An unreadable third-party file must not lose the rest of the catalogue.
        }
    }

    internal static int Line(string json, string token, string field = null)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        string key = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                key = reader.GetString();
                if (field is null && reader.CurrentDepth == 1 && key == token) break;
            }
            else if (reader.TokenType == JsonTokenType.String && field is not null &&
                key == field && reader.ValueTextEquals(token)) break;
        }
        return 1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n');
    }
}
