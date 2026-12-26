using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Replace only the selected top-level values. Comments, formatting,
/// unknown sections and numeric tokens outside those values stay untouched.</summary>
internal static class ScenarioJsonFields
{
    internal static JsonObject Object(string text)
    {
        var options = GameDataLoader.ForgivingJson;
        options.AllowDuplicateProperties = false;
        return JsonNode.Parse(text, documentOptions: options) as JsonObject
            ?? throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
    }

    internal static string Set(string original, JsonObject fields)
    {
        var current = Object(original);
        var changes = fields.Where(p => !current.ContainsKey(p.Key) || !JsonNode.DeepEquals(p.Value, current[p.Key]))
            .ToDictionary(p => p.Key, p => p.Value?.ToJsonString() ?? "null", StringComparer.Ordinal);
        if (changes.Count == 0) return original;
        var bytes = Encoding.UTF8.GetBytes(original);
        var options = new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        var reader = new Utf8JsonReader(bytes, options);
        reader.Read();
        var last = (int)reader.BytesConsumed;
        var copied = 0;
        var output = new StringBuilder(original.Length + 256);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = reader.GetString()!;
            reader.Read();
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            last = (int)reader.BytesConsumed;
            if (!changes.Remove(key, out var value)) continue;
            // Editing an array through a picker cannot preserve inline comments
            // inside that array. Keep the original file safe and explain why.
            var tokens = new Utf8JsonReader(bytes.AsSpan(start, last - start),
                new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow });
            while (tokens.Read())
                if (tokens.TokenType == JsonTokenType.Comment)
                    throw new InvalidDataException(Loc.Format("scenario.source.commented_fmt", key));
            output.Append(Encoding.UTF8.GetString(bytes, copied, start - copied)).Append(value);
            copied = last;
        }
        output.Append(Encoding.UTF8.GetString(bytes, copied, last - copied));
        var comma = current.Count > 0;
        foreach (var (key, value) in changes)
        {
            if (comma) output.Append(',');
            output.Append("\n  ").Append(JsonSerializer.Serialize(key)).Append(": ").Append(value);
            comma = true;
        }
        output.Append(Encoding.UTF8.GetString(bytes, last, bytes.Length - last));
        var text = output.ToString();
        Object(text);
        return text;
    }
}
