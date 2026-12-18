using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 1 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, 1.2 and Part III):
/// <see cref="PoliticsCore.SetRegime"/> is the only code that changes a country's form of
/// government or its ideology. Two suites: the static check that nothing else writes
/// <c>Nation.Government</c> or <c>Nation.Ideology</c>, and what the function itself does.
/// </summary>
public static class RegimeWriterTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("regime writers: " + label);
        Console.WriteLine("PASS regime writers: " + label);
    }

    /// <summary>
    /// Code that may still write the two fields itself, and why. Loaders put down the state a
    /// country starts with, before anything has happened to it; a preview is a copy that never
    /// joins the campaign. Everything else goes through SetRegime.
    /// </summary>
    private static readonly (string Site, string Why)[] AllowedInCode =
    {
        ("PoliticsCore.SetRegime", "the one door"),
        ("Nation..ctor", "the field initialisers: an empty string before anything is set"),
        ("HistoryDataLoader.*", "the history files' starting politics"),
        ("ScenarioCatalog.*", "a scenario's starting politics and the defaults it fills in"),
        ("ScenarioWorldBuilder.*", "a scenario's own countries, created with the catalogue defaults"),
        ("ScenarioMapDraft.NewCountry", "the blank map editor initialises a fresh country before adding it to a draft"),
        ("NewCountries.*", "a mod's new countries, created with the catalogue defaults"),
        ("ModLoader.ApplyNationValue", "a mod's campaign data, laid over a country before play"),
        ("Nation.FlagPoliticsPreview", "a MemberwiseClone that only picks a flag"),
    };

    /// <summary>
    /// Writes in the files the test stand does not compile (the interface), found by text. The
    /// receiver is named because the text has no types: these are not countries.
    /// </summary>
    private static readonly (string File, string Receiver, string Why)[] AllowedInText =
    {
        ("Scripts/ui/CountryEditorUI.cs", "edited", "a CountryEditorDocument, not a country"),
        ("Scripts/ui/CountryEditorUI.cs", "into", "a CountryEditorDocument, not a country"),
        ("Scripts/ui/SubjectsAndReleaseUI.cs", "new Nation", "the preview of a country to release, never added to the campaign"),
    };

    [TestSuite("--regime-writers-only", Order = 2930, IncludeInDefaultRun = true,
        Description = "Static check: only PoliticsCore.SetRegime (and the starting-state loaders) writes Nation.Government or Nation.Ideology, in compiled code (IL) and in the interface sources (text).")]
    public static void RunStatic()
    {
        // 1. Compiled simulation: every stfld/ldflda of the two fields, whatever the receiver is called.
        var sites = CompiledWriters();
        // Both normalisation and validated political orders must use the same
        // two stores. A second writer hidden in an overload would fail here.
        Check(SinglePairOfStores("PoliticsCore.SetRegime"),
            "the IL scan sees one shared store per regime field in SetRegime");
        var factory = typeof(ScenarioMapDraft).GetMethod("NewCountry", BindingFlags.NonPublic | BindingFlags.Static);
        Check(factory is { IsPrivate: true } && factory.ReturnType == typeof(Nation) &&
              factory.GetParameters().All(p => p.ParameterType.IsPrimitive || p.ParameterType == typeof(string)) &&
              SinglePairOfStores("ScenarioMapDraft.NewCountry"),
            "the blank-map factory takes only scalar draft data and initialises each field once");

        bool SinglePairOfStores(string site)
        {
            var writes = sites.Where(s => s.Site == site).ToArray();
            return writes.Length == 2 && writes.All(s => s.Op == OpCodes.Stfld.Name) &&
                   writes.Any(s => s.Field == nameof(Nation.Government)) &&
                   writes.Any(s => s.Field == nameof(Nation.Ideology));
        }
        var stray = sites.Where(s => !Allowed(s.Site)).ToList();
        foreach (var s in stray) Console.WriteLine($"  STRAY {s.Site}: {s.Detail}");
        Check(stray.Count == 0, $"no compiled code outside SetRegime and the loaders writes Nation.Government/Ideology ({stray.Count} stray: {string.Join(", ", stray.Select(s => s.Site).Distinct().Take(12))})");
        var unused = AllowedInCode.Where(a => !sites.Any(s => Matches(a.Site, s.Site))).Select(a => a.Site).ToList();
        Check(unused.Count == 0, "every allowed writer still writes (a stale permission is removed, not kept): " + string.Join(", ", unused));

        // 2. Sources the stand does not compile.
        Check(TextWriters("var n = campaign.Player; n.Government = \"x\";", "probe.cs").Count == 1 &&
              TextWriters("var b = new Nation\n{\n  Tag = \"X\",\n  Ideology = \"y\"\n};", "probe.cs").Count == 1 &&
              TextWriters("if (a.Government == b.Government) { var x = new Movement { Government = \"g\" }; } // n.Ideology = \"z\";", "probe.cs").Count == 0,
            "the text scan finds a member write and an initializer and ignores comparisons, other types and comments");
        var root = FindScriptsRoot();
        Check(root is not null, "Scripts/ is found from the test's working directory");
        var found = new List<(string File, string Receiver, string Line)>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = "Scripts/" + Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("Scripts/Simulation/", StringComparison.Ordinal) ||
                relative.StartsWith("Scripts/Modding/", StringComparison.Ordinal)) continue; // covered by the IL scan
            foreach (var (receiver, line) in TextWriters(File.ReadAllText(path), relative))
                found.Add((relative, receiver, line));
        }
        var strayText = found.Where(f => !AllowedInText.Any(a => a.File == f.File && a.Receiver == f.Receiver)).ToList();
        foreach (var s in strayText) Console.WriteLine($"  STRAY {s.File}: {s.Line}");
        Check(strayText.Count == 0, $"no interface source writes a country's Government/Ideology ({strayText.Count} stray)");
        var unusedText = AllowedInText.Where(a => !found.Any(f => f.File == a.File && f.Receiver == a.Receiver)).Select(a => a.File + ":" + a.Receiver).ToList();
        Check(unusedText.Count == 0, "every allowed interface write still exists: " + string.Join(", ", unusedText));
    }

    [TestSuite("--set-regime-only", Order = 2931, IncludeInDefaultRun = true,
        Description = "PoliticsCore.SetRegime: refuses unknown ids and writes nothing, keeps a field given as empty, changes nothing for the same value, the same for a player's and a computer's country; ChangePolitics is its wrapper.")]
    public static void RunSetRegime()
    {
        Check(new[] { "Election", "Coalition", "CourseChange", "Reform", "ConstituentElection", "Coup", "CovertCoup", "Ultimatum",
                      "Overlord", "CivilWar", "StateFailure", "Succession", "Transition", "Secession", "Console" }
                  .All(name => Enum.TryParse<RegimeCause>(name, out _)),
            "RegimeCause has every cause the design names");

        var c = Campaign.CreateBootstrap(7);
        var human = c.Player;
        var computer = c.Nations.First(n => !n.IsHuman && n.Population > 0 && n.Id != human.Id);
        foreach (var n in new[] { human, computer })
        {
            var who = n.IsHuman ? "player" : "computer";
            var government = GovernmentCatalog.All.First(g => !string.Equals(g.Id, n.Government, StringComparison.OrdinalIgnoreCase)).Id;
            var ideology = IdeologyCatalog.All.First(i => !string.Equals(i.Id, n.Ideology, StringComparison.OrdinalIgnoreCase)).Id;
            var (g0, i0, day0, stability0) = (n.Government, n.Ideology, n.PoliticsChangedDay, n.Stability);

            Check(PoliticsCore.SetRegime(c, n, "no_such_form", ideology, RegimeCause.Console).Length > 0 &&
                  n.Government == g0 && n.Ideology == i0, $"{who}: an unknown government is refused and neither field is written");
            Check(PoliticsCore.SetRegime(c, n, government, "no_such_creed", RegimeCause.Console).Length > 0 &&
                  n.Government == g0 && n.Ideology == i0, $"{who}: an unknown ideology is refused and neither field is written");
            Check(PoliticsCore.SetRegime(c, n, g0, i0, RegimeCause.Console) == "" && n.Government == g0 && n.Ideology == i0,
                $"{who}: the same regime again changes nothing");
            Check(PoliticsCore.SetRegime(c, n, null, ideology, RegimeCause.Election) == "" && n.Government == g0 && n.Ideology == ideology,
                $"{who}: a null government keeps the form and the ideology is written");
            Check(PoliticsCore.SetRegime(c, n, government, "", RegimeCause.Coup) == "" && n.Government == government && n.Ideology == ideology,
                $"{who}: an empty ideology keeps the creed and the government is written");
            // Step 1 moves the writes and nothing else: the cooling-off day, stability and the rest stay the callers' business.
            Check(n.PoliticsChangedDay == day0 && n.Stability == stability0, $"{who}: SetRegime touches only the two fields in step 1");
            Check(PoliticsCore.SetRegime(c, n, g0, i0, RegimeCause.Console) == "" && n.Government == g0 && n.Ideology == i0,
                $"{who}: the old regime is put back");
        }
        Check(PoliticsCore.SetRegime(c, null, "military_junta", "", RegimeCause.Console).Length > 0, "no country is a refusal, not an exception");

        // The exact string given is written, as the old writers did: a capitalised id stays capitalised.
        var probe = computer;
        var (pg, pi) = (probe.Government, probe.Ideology);
        var upper = GovernmentCatalog.All.First(g => !string.Equals(g.Id, pg, StringComparison.OrdinalIgnoreCase)).Id.ToUpperInvariant();
        Check(PoliticsCore.SetRegime(c, probe, upper, null, RegimeCause.Console) == "" && probe.Government == upper,
            "the id is written as given (the catalogues compare without case; the field keeps the caller's spelling)");
        PoliticsCore.SetRegime(c, probe, pg, pi, RegimeCause.Console);

        // ChangePolitics is the wrapper: the same refusal, cost and cooling-off as before.
        var target = c.Nations.First(n => !n.IsHuman && n.Population > 0 && n.Id != computer.Id && n.Id != human.Id);
        target.PoliticsChangedDay = -9999;
        var junta = GovernmentCatalog.All.First(g => !string.Equals(g.Id, target.Government, StringComparison.OrdinalIgnoreCase)).Id;
        var cost = PoliticsCore.ChangeCost(target, junta, "");
        var stability = target.Stability;
        Check(c.ChangePolitics(target.Id, junta, "", out var refusal) && refusal == "" && target.Government == junta &&
              target.PoliticsChangedDay == c.ElapsedDays &&
              MathF.Abs(target.Stability - Math.Clamp(stability - cost, 0.05f, 0.98f)) < 1e-6f,
            "ChangePolitics writes through SetRegime and still charges its price and starts the cooling-off");
        Check(!c.ChangePolitics(target.Id, "", IdeologyCatalog.All.First(i => i.Id != target.Ideology).Id, out refusal) && refusal.Length > 0,
            "ChangePolitics still refuses a second change inside the cooling-off");
    }

    // ---- the IL scan -------------------------------------------------------------------------

    private static readonly OpCode[] OneByte = new OpCode[256];
    private static readonly OpCode[] TwoByte = new OpCode[256];

    private static List<(string Site, string Detail, string Op, string Field)> CompiledWriters()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            if (op.Size == 1) OneByte[value & 0xFF] = op;
            else TwoByte[value & 0xFF] = op;
        }
        var government = typeof(Nation).GetField(nameof(Nation.Government))!.MetadataToken;
        var ideology = typeof(Nation).GetField(nameof(Nation.Ideology))!.MetadataToken;
        Type[] types;
        try { types = typeof(Nation).Assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t is not null).ToArray(); }
        var found = new List<(string, string, string, string)>();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in types)
        {
            // The game's code; the suites themselves sit in the global namespace and set up their worlds by hand.
            if (type.Namespace is null || !type.Namespace.StartsWith("DealOrForce", StringComparison.Ordinal)) continue;
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                byte[] il;
                try { il = method.GetMethodBody()?.GetILAsByteArray(); }
                catch { continue; }
                if (il is null) continue;
                foreach (var (offset, token, opName) in FieldWrites(il))
                    if (token == government || token == ideology)
                    {
                        var field = token == government ? nameof(Nation.Government) : nameof(Nation.Ideology);
                        found.Add((Site(method), $"{opName} {field} in {method.DeclaringType?.Name}.{method.Name} at IL_{offset:x4}", opName, field));
                    }
            }
        }
        return found;
    }

    /// <summary>Every stfld and ldflda (an address can be written through) with its field token.</summary>
    private static IEnumerable<(int Offset, int Token, string Op)> FieldWrites(byte[] il)
    {
        for (var i = 0; i < il.Length;)
        {
            var at = i;
            OpCode op;
            if (il[i] == 0xFE && i + 1 < il.Length) { op = TwoByte[il[i + 1]]; i += 2; }
            else { op = OneByte[il[i]]; i += 1; }
            var operand = i;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: i += 1; break;
                case OperandType.InlineVar: i += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: i += 8; break;
                case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(il, i); break;
                default: i += 4; break;
            }
            if ((op == OpCodes.Stfld || op == OpCodes.Ldflda) && operand + 4 <= il.Length)
                yield return (at, BitConverter.ToInt32(il, operand), op.Name);
        }
    }

    /// <summary>"Type.Method" as written in the source: lambdas, iterators and local functions folded into the method they sit in.</summary>
    private static string Site(MethodBase method)
    {
        var name = SourceName(method.Name);
        var type = method.DeclaringType!;
        while (type.Name.StartsWith('<') && type.DeclaringType is not null)
        {
            var inner = SourceName(type.Name);
            if (inner.Length > 0 && (name == "MoveNext" || name.Length == 0)) name = inner;
            type = type.DeclaringType;
        }
        var typeName = type.Name;
        for (var outer = type.DeclaringType; outer is not null; outer = outer.DeclaringType) typeName = outer.Name + "+" + typeName;
        return typeName + "." + name;
    }

    private static string SourceName(string name)
    {
        if (!name.StartsWith('<')) return name;
        var close = name.IndexOf('>');
        return close > 1 ? name.Substring(1, close - 1) : "";
    }

    private static bool Allowed(string site) => AllowedInCode.Any(a => Matches(a.Site, site));

    private static bool Matches(string pattern, string site) =>
        pattern.EndsWith(".*", StringComparison.Ordinal)
            ? site.StartsWith(pattern[..^1], StringComparison.Ordinal)
            : site == pattern;

    // ---- the text scan -----------------------------------------------------------------------

    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex MemberWrite = new(@"(?<recv>[A-Za-z_]\w*)\s*\??\.\s*(?:Government|Ideology)\s*(?:\?\?)?=(?![=>])", RegexOptions.Compiled);
    private static readonly Regex NationInitializer = new(@"new\s+Nation\s*(?:\(\s*\))?\s*\{", RegexOptions.Compiled);
    private static readonly Regex InitializerWrite = new(@"(?:^|[{,])\s*(?:Government|Ideology)\s*=(?![=>])", RegexOptions.Compiled);

    private static List<(string Receiver, string Line)> TextWriters(string source, string file)
    {
        var text = Comments.Replace(source, "");
        var found = new List<(string, string)>();
        foreach (Match m in MemberWrite.Matches(text))
            found.Add((m.Groups["recv"].Value, LineAt(text, m.Index)));
        foreach (Match m in NationInitializer.Matches(text))
        {
            // The members at the first level of this initializer only.
            var depth = 0;
            var start = m.Index + m.Length - 1;
            var end = start;
            for (; end < text.Length; end++)
            {
                if (text[end] == '{') depth++;
                else if (text[end] == '}' && --depth == 0) break;
            }
            var body = text.Substring(start, Math.Min(end, text.Length - 1) - start + 1);
            var flat = new System.Text.StringBuilder();
            depth = 0;
            foreach (var ch in body)
            {
                if (ch is '{' or '(' or '[') depth++;
                if (depth <= 1) flat.Append(ch);
                if (ch is '}' or ')' or ']') depth--;
            }
            foreach (Match w in InitializerWrite.Matches(flat.ToString()))
                found.Add(("new Nation", LineAt(text, m.Index)));
        }
        return found;
    }

    private static string LineAt(string text, int index)
    {
        var from = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        var to = text.IndexOf('\n', index);
        return text[from..(to < 0 ? text.Length : to)].Trim();
    }

    private static string FindScriptsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Scripts");
            if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
        }
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Scripts");
            if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
        }
        return null;
    }
}
