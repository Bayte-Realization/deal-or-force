using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DealOrForce.Tools;

/// <summary>Inspect literal spans, including interpolated raw strings and nested
/// expressions. A logging call beside a UI assignment must not silence its caption.</summary>
internal static class PresentationCopyAudit
{
    public static IEnumerable<int> Lines(string source)
    {
        if (!source.Contains('$')) yield break;
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var seen = new HashSet<int>();
        foreach (var phrase in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
        {
            if (IsInternal(phrase)) continue;
            foreach (var text in phrase.Contents.OfType<InterpolatedStringTextSyntax>())
            {
                var span = text.TextToken.ValueText;
                var count = 0;
                foreach (var c in span)
                {
                    if (!char.IsLetter(c)) { count = 0; continue; }
                    if (++count < 3) continue;
                    var line = text.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    if (seen.Add(line)) yield return line;
                    break;
                }
            }
        }
    }

    private static bool IsInternal(InterpolatedStringExpressionSyntax phrase)
    {
        if (phrase.Contents.FirstOrDefault() is InterpolatedStringTextSyntax first)
        {
            var prefix = first.TextToken.ValueText;
            if (prefix.StartsWith("res://", StringComparison.Ordinal) ||
                prefix.StartsWith("user://", StringComparison.Ordinal)) return true;
        }
        // Distinguish machine fields such as "tex|...|bytes=..." from a
        // caption such as "Trade | {quantity} tons". Never discard an entire
        // diagnostics file; its status panel can still contain real prose.
        var literal = string.Concat(phrase.Contents.OfType<InterpolatedStringTextSyntax>()
            .Select(t => t.TextToken.ValueText));
        if (!literal.Any(char.IsWhiteSpace))
        {
            if (literal.Contains('|') && literal.Contains('=')) return true;
            if (literal.StartsWith("icon_", StringComparison.Ordinal) ||
                literal.StartsWith("flag_", StringComparison.Ordinal)) return true;
        }
        foreach (var node in phrase.Ancestors())
        {
            if (node is StatementSyntax or AnonymousFunctionExpressionSyntax) break;
            if (node is ArgumentSyntax argument && argument.NameColon?.Name.Identifier.ValueText is "confirmKey" or "cacheKey")
                return true;
            if (node is AssignmentExpressionSyntax write && write.Left is MemberAccessExpressionSyntax member &&
                member.Name.Identifier.ValueText == "Name") return true;
            if (node is InvocationExpressionSyntax invocation)
            {
                var callee = invocation.Expression.ToString();
                if (callee is "GD.Print" or "GD.PrintErr" or "GD.PrintRich" or "GD.PushWarning" or "GD.PushError"
                    or "Console.WriteLine" or "DiagnosticLogs.Write" or "DiagnosticLogs.Trace"
                    or "File.WriteAllText" or "File.AppendAllText" or "Path.Combine" or "System.IO.Path.Combine"
                    or "BootCrashDiagnostics.Mark" or "BootCrashDiagnostics.Note" or "BootCrashDiagnostics.Record")
                    return true;
            }
            if (node is ObjectCreationExpressionSyntax created &&
                created.Type.ToString().EndsWith("Exception", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static bool SelfCheck()
    {
        const string example = """"
            class Window {
                void Update() {
                    // $"A comment {n}"
                    GD.PushError($"Missing {id}"); label.Text = $"Lost {n} divisions";
                    DiagnosticLogs.Write("test",
                        $"Hello {name}");
                    icon.Name = $"Marker{n}";
                    label.Text = $"{n:N0} / {max:N0}";
                    title.Text = $"{n} refugees";
                    var path = $"res://game/{art}.png";
                    help.Text = $"""Check the menu {n}""";
                    body.Text = $"{(active ? $"Choose {option}" : other)}";
                    Log($"tex|{n}|bytes={count}"); message.Text = $"Trade | {count} tons";
                    var icon = $"icon_good_{id}";
                    label.Text = $"Flag {n}";
                    var state = $"probe|bytes={count}|rows={rows}";
                }
            }
            """";
        return Lines(example).SequenceEqual(new[] { 4, 9, 11, 12, 13, 15 });
    }
}
