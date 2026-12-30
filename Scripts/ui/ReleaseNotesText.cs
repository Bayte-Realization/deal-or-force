// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>One bundled document includes the history. Preserve order and duplicate headings.</summary>
internal static class ReleaseNotesText
{
    internal readonly record struct Section(int Level, string Title, string Body);

    internal static List<Section> Read(bool russian)
    {
        var language = russian ? "RU" : "EN";
        var file = $"CHANGELOG_{GameBuildInfo.Version}_{language}.md";
        try
        {
            var path = GameDataLoader.FindDataFile("changelogs", file);
            return path is null ? new() : Parse(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    // Keep literal text, including unmatched punctuation. The launcher also reads
    // paired inline code spans. A Godot Label needs only the name inside the span.
    internal static List<Section> Parse(string markdown)
    {
        var sections = new List<Section>();
        var body = new StringBuilder();
        var title = "";
        int level = 0;
        void Flush()
        {
            string text = body.ToString().Trim('\n');
            if (title.Length > 0 || !string.IsNullOrWhiteSpace(text)) sections.Add(new(level, title, text));
            body.Clear();
        }
        using var reader = new StringReader(markdown);
        while (reader.ReadLine() is { } source)
        {
            string line = source.Contains('`') ? Regex.Replace(source, @"`([^`]+)`", "$1") : source;
            int depth = HeadingLevel(line);
            if (depth > 0)
            {
                Flush();
                title = line[depth..].Trim();
                level = depth;
            }
            else body.Append(line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line).Append('\n');
        }
        Flush();
        return sections;
    }

    private static int HeadingLevel(string line)
    {
        int depth = 0;
        while (depth < line.Length && line[depth] == '#') depth++;
        if (depth is < 1 or > 6 || depth == line.Length) return 0;
        return line[depth] == ' ' && line.AsSpan(depth).Trim().Length > 0 ? depth : 0;
    }
}
