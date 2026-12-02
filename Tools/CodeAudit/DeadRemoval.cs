using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>
/// <c>--remove-dead</c>: deletes the members the last full run marked <c>dead</c> (no use in code, tools, mods,
/// data, scenes or strings), except where a name can be reached in ways the model cannot see: the rules'
/// numbers (<c>Defines</c>, read from data by name), the modding and platform surface, anything carrying an
/// attribute, Godot's own callbacks, and types. Each member goes with its comments. Run the build and the
/// tests after it; the world's fingerprint must not move.
/// </summary>
static class DeadRemoval
{
    public static int Run(string root, bool dryRun)
    {
        var csv = Path.Combine(root, "tmp_logs", "code-audit", "out", "dead_candidates.csv");
        if (!File.Exists(csv)) { Console.WriteLine("Run the full audit first: no dead_candidates.csv."); return 1; }
        var rows = File.ReadAllLines(csv).Skip(1).Select(Split).Where(r => r.Length >= 13 && r[12] == "dead").ToList();
        bool Keep(string[] r)
        {
            var (kind, name, container, access, file, flags) = (r[0], r[1], r[2], r[3], r[4], r[6]);
            if (kind == "type" || flags.Length > 0) return true;
            if (container.EndsWith(".Defines", StringComparison.Ordinal)) return true;
            if (file.StartsWith("Scripts/Modding/", StringComparison.Ordinal) || file.StartsWith("Scripts/Platform/", StringComparison.Ordinal)) return true;
            if (name.StartsWith('_') && char.IsUpper(name.Length > 1 ? name[1] : 'a')) return true; // _Ready, _Process ...
            return false;
        }
        var chosen = rows.Where(r => !Keep(r)).ToList();
        Console.WriteLine($"dead: {rows.Count}, to remove: {chosen.Count}");
        var removed = 0;
        foreach (var group in chosen.GroupBy(r => r[4]))
        {
            var path = Path.Combine(root, group.Key.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) continue;
            var text = File.ReadAllText(path);
            var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Preview));
            var lines = tree.GetText().Lines;
            var victims = new List<SyntaxNode>();
            foreach (var r in group)
            {
                var line = int.Parse(r[5]) - 1;
                var node = tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>()
                    .Where(m => m is not BaseTypeDeclarationSyntax && m is not NamespaceDeclarationSyntax)
                    .FirstOrDefault(m => Names(m).Contains(r[1]) && lines.GetLinePosition(m.SpanStart).Line <= line &&
                                         lines.GetLinePosition(m.Span.End).Line >= line);
                if (node is null) { Console.WriteLine($"  not found: {r[1]} {group.Key}:{r[5]}"); continue; }
                // A field declaring several names loses only when every name in it is dead.
                if (node is BaseFieldDeclarationSyntax field && field.Declaration.Variables.Count > 1 &&
                    field.Declaration.Variables.Any(v => group.All(g => g[1] != v.Identifier.Text))) continue;
                if (!victims.Contains(node)) victims.Add(node);
                Console.WriteLine($"  {r[0]} {r[2].Split('.').Last()}.{r[1]}  {group.Key}:{r[5]}");
            }
            if (victims.Count == 0 || dryRun) { removed += victims.Count; continue; }
            var newRoot = tree.GetRoot().RemoveNodes(victims, SyntaxRemoveOptions.KeepNoTrivia | SyntaxRemoveOptions.KeepUnbalancedDirectives)!;
            var output = newRoot.ToFullString();
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            // Removing a member can leave its blank line behind twice over.
            while (output.Contains(newline + newline + newline)) output = output.Replace(newline + newline + newline, newline + newline);
            File.WriteAllText(path, output, new System.Text.UTF8Encoding(text.Length > 0 && File.ReadAllBytes(path)[0] == 0xEF));
            removed += victims.Count;
        }
        Console.WriteLine($"{(dryRun ? "would remove" : "removed")}: {removed}");
        return 0;
    }

    private static IEnumerable<string> Names(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax m => new[] { m.Identifier.Text },
        PropertyDeclarationSyntax p => new[] { p.Identifier.Text },
        BaseFieldDeclarationSyntax f => f.Declaration.Variables.Select(v => v.Identifier.Text),
        EventDeclarationSyntax e => new[] { e.Identifier.Text },
        IndexerDeclarationSyntax => new[] { "this[]" },
        _ => Array.Empty<string>()
    };

    private static string[] Split(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; } else quoted = !quoted; }
            else if (c == ',' && !quoted) { result.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        result.Add(current.ToString());
        return result.ToArray();
    }
}
