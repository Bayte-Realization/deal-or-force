using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace DealOrForce.Simulation;

/// <summary>Replace only the selected top-level values. Comments, formatting,
/// unknown sections and numeric tokens outside those values stay untouched.</summary>
internal static class ScenarioJsonFields
{
    private static readonly JsonSerializerOptions Readable = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    // Fresh documents use the same LF convention as game/scenarios and
    // game/history. Set() keeps the author's line breaks on existing files.
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };
    internal static string NewDocument(JsonObject doc) => doc.ToJsonString(Indented);

    internal static JsonObject Object(string text)
    {
        var options = GameDataLoader.ForgivingJson;
        options.AllowDuplicateProperties = false;
        return JsonNode.Parse(text, documentOptions: options) as JsonObject
            ?? throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
    }

    // Work in UTF-8 byte offsets from the JSON reader. A matching string in
    // an author's comment or in another tag must never become the edit target.
    private static (int Start, int End) Find(byte[] bytes, string field)
    {
        var property = Locate(bytes, field);
        return (property.Start, property.Row.Last);
    }

    private readonly record struct PropertySpan(
        (int Previous, int First, int Last) Row, int AfterColon, int Start, bool Leading);

    private static PropertySpan Locate(byte[] bytes, string field)
    {
        var reader = new Utf8JsonReader(bytes, ReaderOptions);
        reader.Read();
        var leading = true;
        var previous = (int)reader.BytesConsumed;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var first = (int)reader.TokenStartIndex;
            var matches = reader.ValueTextEquals(field);
            var colon = (int)reader.BytesConsumed;
            reader.Read();
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            var last = (int)reader.BytesConsumed;
            if (matches) return new((previous, first, last), colon, start, leading);
            previous = last;
            leading = false;
        }
        throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
    }

    // Move the original value, including any notes between the colon and the list.
    internal static string TakeValue(ref string original, string field)
    {
        var bytes = Encoding.UTF8.GetBytes(original);
        var property = Locate(bytes, field);
        original = DropRow(bytes, field, property.Row, property.Leading);
        return Encoding.UTF8.GetString(bytes, property.AfterColon, property.Row.Last - property.AfterColon);
    }

    internal static string EditObject(string original, string field, Func<string, string> change)
    {
        var parent = Object(original);
        if (!parent.ContainsKey(field))
            return Set(original, new JsonObject { [field] = Object(change("{}")) });
        if (parent[field] is not JsonObject) throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
        var bytes = Encoding.UTF8.GetBytes(original);
        var (start, end) = Find(bytes, field);
        var next = change(Encoding.UTF8.GetString(bytes, start, end - start));
        Object(next);
        return Replace(bytes, start, end, next);
    }

    internal static string Append(string original, string field, IEnumerable<JsonNode> rows)
    {
        var additions = rows.ToArray();
        if (additions.Length == 0) return original;
        var parent = Object(original);
        if (!parent.ContainsKey(field))
            return Set(original, new JsonObject { [field] = new JsonArray(additions) });
        if (parent[field] is not JsonArray list) throw new InvalidDataException(Loc.Format("Expected a list in {0}.", field));
        var bytes = Encoding.UTF8.GetBytes(original);
        var (start, end) = Find(bytes, field);
        var reader = new Utf8JsonReader(bytes.AsSpan(start, end - start), ReaderOptions);
        reader.Read();
        var last = (int)reader.BytesConsumed;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            reader.Skip();
            last = (int)reader.BytesConsumed;
        }
        var comma = list.Count > 0 ? "," : "";
        var indent = NewLine(original) + "    ";
        var values = string.Join("," + indent, additions.Select(n => n.ToJsonString(Readable)));
        return Replace(bytes, start + last, start + last, comma + indent + values);
    }

    private static string NewLine(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static JsonReaderOptions ReaderOptions =>
        new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    internal static string RemoveItem(string original, string field, int index)
    {
        var bytes = Encoding.UTF8.GetBytes(original);
        return DropRow(bytes, field, FindItem(bytes, field, index), index == 0);
    }

    internal static string ReplaceItem(string original, string field, int index, string value)
    {
        // A pasted fragment must be exactly one value, never a comma and more rows.
        using var parsed = JsonDocument.Parse(value, GameDataLoader.ForgivingJson);
        var bytes = Encoding.UTF8.GetBytes(original);
        var row = FindItem(bytes, field, index);
        return Replace(bytes, row.First, row.Last, parsed.RootElement.GetRawText().ReplaceLineEndings(NewLine(original)));
    }

    internal static (string Before, string Row) RowText(string original, string field, int index)
    {
        var bytes = Encoding.UTF8.GetBytes(original);
        var row = FindItem(bytes, field, index);
        return (Encoding.UTF8.GetString(bytes, 0, row.First), Encoding.UTF8.GetString(bytes, row.First, row.Last - row.First));
    }

    private static (int Previous, int First, int Last) FindItem(byte[] bytes, string field, int index)
    {
        var (start, end) = Find(bytes, field);
        var reader = new Utf8JsonReader(bytes.AsSpan(start, end - start), ReaderOptions);
        reader.Read();
        var previous = start + (int)reader.BytesConsumed;
        var i = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            var first = start + (int)reader.TokenStartIndex;
            reader.Skip();
            var last = start + (int)reader.BytesConsumed;
            if (i++ == index) return (previous, first, last);
            previous = last;
        }
        throw new InvalidDataException(Loc.Get("scenario.source.invalid_object"));
    }

    private static string DropRow(byte[] bytes, string field, (int Previous, int First, int Last) row, bool first)
    {
        var separator = first ? row.Last : row.Previous;
        while (separator < bytes.Length && bytes[separator] is 9 or 10 or 13 or 32) separator++;
        if (first && bytes[separator] is (byte)']' or (byte)'}') return Replace(bytes, row.First, row.Last, "");
        if (bytes[separator] != ',') throw new InvalidDataException(Loc.Format("scenario.source.commented_fmt", field));
        // Remove exactly the element and one comma. Comments between elements,
        // including their original indentation and line endings, stay in place.
        if (first) return Replace(bytes, row.First, separator + 1, "");
        var notes = Encoding.UTF8.GetString(bytes, separator + 1, row.First - separator - 1);
        return Replace(bytes, separator, row.Last, string.IsNullOrWhiteSpace(notes) ? "" : notes);
    }

    private static string Replace(byte[] bytes, int start, int end, string value)
    {
        var text = Encoding.UTF8.GetString(bytes, 0, start) + value +
            Encoding.UTF8.GetString(bytes, end, bytes.Length - end);
        Object(text);
        return text;
    }

    internal static string Set(string original, JsonObject fields)
    {
        var current = Object(original);
        var changes = fields.Where(p => !current.ContainsKey(p.Key) || !JsonNode.DeepEquals(p.Value, current[p.Key]))
            .ToDictionary(p => p.Key, p => p.Value?.ToJsonString(Readable) ?? "null", StringComparer.Ordinal);
        if (changes.Count == 0) return original;
        var bytes = Encoding.UTF8.GetBytes(original);
        var reader = new Utf8JsonReader(bytes, ReaderOptions);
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
            output.Append(NewLine(original)).Append("  ").Append(JsonSerializer.Serialize(key)).Append(": ").Append(value);
            comma = true;
        }
        output.Append(Encoding.UTF8.GetString(bytes, last, bytes.Length - last));
        var text = output.ToString();
        Object(text);
        return text;
    }
}
