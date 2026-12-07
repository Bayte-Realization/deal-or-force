using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>How a console command puts itself on the table: a name, where `help` lists it, how to type it, what it does.</summary>
internal delegate void RegisterConsoleCommand(
    string name,
    string category,
    string usage,
    string help,
    Func<string, string> run,
    params string[] aliases);

/// <summary>
/// Whether a command changes the world behind the simulation's back. Such a change is made on
/// this machine only: in a network game every other machine goes on without it, and the two
/// worlds part company for good. So a cheat is refused while a network game is connected.
/// </summary>
internal enum ConsoleCheat
{
    None,
    /// <summary>Changes the world whatever it is given.</summary>
    Always,
    /// <summary>Reads with no argument, changes the world with one (`budget`, `research`).</summary>
    WithArgument
}

internal sealed class ConsoleCommand
{
    public string Name = "";
    public string[] Aliases = Array.Empty<string>();
    public string Category = "";
    public string Usage = "";
    public string Help = "";
    public ConsoleCheat Cheat;
    public Func<string, string> Run = _ => "";
}

/// <summary>
/// The console's commands, without the window: registration, lookup, the cheat guard, help,
/// suggestions and completion. Kept free of the engine so the test stand can run every command
/// the way the console does.
/// </summary>
internal sealed class ConsoleCommandTable
{
    /// <summary>The order categories are printed in: what you reach for most, first.</summary>
    public static readonly string[] Categories =
    {
        "CONSOLE", "TIME", "PLAY", "COUNTRY", "PEOPLE", "WAR", "ARMIES",
        "MAP", "ECONOMY", "MONEY", "DIPLOMACY", "CONTENT", "DEBUG", "FUN"
    };

    /// <summary>
    /// The older commands that write to the world directly instead of through an order a network
    /// game carries to every machine. Run on one machine of a network game they split the world,
    /// so the table refuses them there, as it refuses the newer cheats.
    /// </summary>
    public static readonly string[] DirectWriters =
    {
        "skip", "advance", "tag", "observe", "money", "manpower", "stability", "warsupport", "notoriety",
        "literacy", "instabuild", "declare", "whitepeace", "warscore", "occupy", "annex", "ally", "unally",
        "guarantee", "puppet", "release", "integrate", "opinion", "spawn", "teleport", "heal", "kill",
        "event", "secede", "snowgrave", "weirdroute"
    };

    /// <summary>Read with no argument, write with one.</summary>
    public static readonly string[] DirectWritersWithArgument =
        { "step", "politics", "budget", "govfocus", "tradepolicy", "modifier", "research" };

    private readonly List<ConsoleCommand> _commands = new();
    private readonly Dictionary<string, ConsoleCommand> _byName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ConsoleCommand> Commands => _commands;

    /// <summary>Matches <see cref="RegisterConsoleCommand"/>. A later name or alias wins over an earlier alias.</summary>
    public void Add(string name, string category, string usage, string help,
        Func<string, string> run, params string[] aliases)
    {
        var command = new ConsoleCommand
        {
            Name = name,
            Category = category,
            Usage = usage,
            Help = help,
            Run = run,
            Aliases = aliases ?? Array.Empty<string>()
        };
        _commands.Add(command);
        _byName[name] = command;
        foreach (var alias in command.Aliases)
            if (!_byName.TryGetValue(alias, out var bound) || !string.Equals(bound.Name, alias, StringComparison.OrdinalIgnoreCase))
                _byName[alias] = command;
    }

    /// <summary>Take a command off the table, so a newer one can stand in its place.</summary>
    public void Remove(string name)
    {
        var command = Find(name);
        if (command is null) return;
        _commands.Remove(command);
        foreach (var key in _byName.Where(pair => pair.Value == command).Select(pair => pair.Key).ToArray())
            _byName.Remove(key);
    }

    public void MarkCheat(ConsoleCheat kind, params string[] names)
    {
        foreach (var name in names)
            if (Find(name) is { } command) command.Cheat = kind;
    }

    public ConsoleCommand Find(string name) =>
        name is not null && _byName.TryGetValue(name.Trim(), out var command) ? command : null;

    /// <summary>Whether this call of the command would change the world.</summary>
    public static bool Cheats(ConsoleCommand command, string argument) =>
        command.Cheat == ConsoleCheat.Always ||
        command.Cheat == ConsoleCheat.WithArgument && (argument ?? "").Trim().Length > 0;

    /// <summary>Run one command as typed, with the guard every cheat passes through.</summary>
    public string Run(ConsoleCommand command, string argument, bool networkGame)
    {
        if (command is null) return "";
        if (networkGame && Cheats(command, argument))
            return ConsoleText.Bb("state.warning") +
                   ConsoleText.L("{0} is a cheat. It changes the world on this machine only, and in a network game that splits the world in two. Refused.",
                       command.Name) + "[/color]";
        return command.Run(argument ?? "");
    }

    /// <summary>One whole line, as the console takes it: a name, then whatever follows it.</summary>
    public string Dispatch(string raw, bool networkGame)
    {
        var parts = (raw ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "";
        var command = Find(parts[0]);
        if (command is null)
            return ConsoleText.L("No command '{0}'.", ConsoleText.Escape(parts[0])) + Suggest(parts[0]);
        return Run(command, parts.Length > 1 ? parts[1] : "", networkGame);
    }

    public string Help(string argument)
    {
        var wanted = (argument ?? "").Trim();
        if (wanted.Length > 0)
        {
            var found = Find(wanted);
            if (found is null)
                return ConsoleText.L("No command called '{0}'.", ConsoleText.Escape(wanted)) + Suggest(wanted);
            var alsoKnownAs = found.Aliases.Length == 0
                ? ""
                : "\n  " + ConsoleText.L("also: {0}", string.Join(", ", found.Aliases));
            var cheat = found.Cheat == ConsoleCheat.None
                ? ""
                : "\n  " + ConsoleText.Bb("state.warning") +
                  (found.Cheat == ConsoleCheat.Always
                      ? ConsoleText.L("Cheat: it changes the world directly, so a network game refuses it.")
                      : ConsoleText.L("Cheat when given an argument: that changes the world directly, so a network game refuses it.")) +
                  "[/color]";
            return $"{ConsoleText.Bb("text.accent")}{found.Name}[/color]  ·  {found.Category}\n" +
                   $"  {ConsoleText.Escape(found.Usage)}\n  {ConsoleText.Escape(ConsoleText.L(found.Help))}{alsoKnownAs}{cheat}";
        }

        var lines = new List<string>
        {
            ConsoleText.L("{0} commands.", _commands.Count) + " " + ConsoleText.Bb("state.info") +
            ConsoleText.L("help NAME explains one; Tab completes names, countries and regions; Up and Down are the history.") + "[/color]"
        };
        var categories = Categories.Concat(_commands.Select(command => command.Category)
            .Where(category => !Categories.Contains(category)).Distinct()).ToArray();
        foreach (var category in categories)
        {
            var names = _commands.Where(command => command.Category == category)
                .Select(command => command.Cheat == ConsoleCheat.None ? command.Name : command.Name + "*")
                .ToArray();
            if (names.Length == 0) continue;
            lines.Add($"{ConsoleText.Bb("text.accent")}{category}[/color]  {string.Join(" · ", names)}");
        }
        lines.Add(ConsoleText.Bb("text.muted") + ConsoleText.L("* a cheat: it changes the world directly, and a network game refuses it.") + "[/color]");
        return string.Join("\n", lines);
    }

    public string CommandList(string argument)
    {
        var filter = (argument ?? "").Trim();
        var names = _commands
            .Where(command => filter.Length == 0 ||
                              command.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                              command.Help.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                              ConsoleText.L(command.Help).Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(command => command.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return names.Length == 0
            ? ConsoleText.L("Nothing matches '{0}'.", ConsoleText.Escape(filter))
            : string.Join(" ", names);
    }

    public string Suggest(string typed)
    {
        var close = _byName.Keys
            .Select(name => (Name: name, Distance: NameDistance(typed ?? "", name)))
            .Where(candidate => candidate.Distance <= 2)
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
            .Select(candidate => candidate.Name)
            .Take(4)
            .ToArray();
        return close.Length == 0
            ? " " + ConsoleText.L("Type help.")
            : " " + ConsoleText.L("Did you mean {0}?", string.Join(", ", close));
    }

    /// <summary>Command names that start with what was typed.</summary>
    public IReadOnlyList<string> CompleteName(string prefix) => _commands
        .Select(command => command.Name)
        .Where(name => name.StartsWith(prefix ?? "", StringComparison.OrdinalIgnoreCase))
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();

    /// <summary>
    /// What the last word of a line might be: a country's tag, or a region's name. Countries
    /// with no ground and regions nobody owns are left out, so Tab offers what can be acted on.
    /// </summary>
    public static IReadOnlyList<string> CompleteArgument(Campaign campaign, string prefix)
    {
        if (campaign is null || string.IsNullOrEmpty(prefix)) return Array.Empty<string>();
        var tags = campaign.Nations
            .Where(nation => nation.Tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                             campaign.StatesOf(nation).Length > 0)
            .Select(nation => nation.Tag);
        var regions = campaign.States
            .Where(state => state.NationMapIndex > 0 && !state.Name.Contains(' ') &&
                            state.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(state => state.Name);
        return tags.Concat(regions).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(word => word, StringComparer.Ordinal).Take(40).ToArray();
    }

    /// <summary>The longest beginning every candidate shares, ignoring case.</summary>
    public static string SharedPrefix(IReadOnlyList<string> matches)
    {
        if (matches is null || matches.Count == 0) return "";
        var shared = matches[0];
        foreach (var match in matches)
        {
            var length = 0;
            while (length < shared.Length && length < match.Length &&
                   char.ToLowerInvariant(shared[length]) == char.ToLowerInvariant(match[length])) length++;
            shared = shared[..length];
        }
        return shared;
    }

    private static int NameDistance(string typed, string name)
    {
        if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 1;
        var previous = new int[name.Length + 1];
        var current = new int[name.Length + 1];
        for (var index = 0; index <= name.Length; index++) previous[index] = index;
        for (var left = 1; left <= typed.Length; left++)
        {
            current[0] = left;
            for (var right = 1; right <= name.Length; right++)
                current[right] = Math.Min(Math.Min(current[right - 1] + 1, previous[right] + 1),
                    previous[right - 1] + (char.ToLowerInvariant(typed[left - 1]) ==
                                           char.ToLowerInvariant(name[right - 1]) ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[name.Length];
    }
}

/// <summary>Colour, escaping, translation and number parsing for console text.</summary>
internal static class ConsoleText
{
    /// <summary>BBCode markers that follow the skin, so the console recolours with the game.</summary>
    public static string Bb(string token) => "[color=" + InterfaceSkin.Colour(token) + "]";

    /// <summary>Text from the world (a name, a reason) cannot open a BBCode tag of its own.</summary>
    public static string Escape(string value) => (value ?? "").Replace("[", "[​");

    /// <summary>A console sentence in the language that is loaded. The key is the English sentence.</summary>
    public static string L(string key) => Loc.Get(key);

    public static string L(string key, params object[] arguments) => Loc.Format(key, arguments);

    public static string[] Words(string argument) =>
        (argument ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool TryFloat(string value, out float number) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
        float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out number);

    /// <summary>A percentage typed either way: 75 and 0.75 both mean three quarters.</summary>
    public static bool TryShare(string value, out float share)
    {
        share = 0f;
        if (!TryFloat((value ?? "").TrimEnd('%'), out var number)) return false;
        share = Math.Clamp(number > 1f ? number / 100f : number, 0f, 1f);
        return true;
    }
}
