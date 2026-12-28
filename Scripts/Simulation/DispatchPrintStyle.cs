using System;
using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>Presentation only. Player preference and the document's recorded era choose a set of skin tokens.</summary>
internal readonly record struct DispatchPrintStyle(string Id, string Paper, string Ink, string Accent, string Rule,
    string HeadingFace, string BodyFace, bool Capitals, int Frame)
{
    internal const string Setting = "dispatch_print";
    internal bool Styled => !string.IsNullOrEmpty(Id);

    // Distinguish an entry in the reader's own chronicle from a general feature.
    // A letter, a request or a story the author kept off the record has no newspaper title.
    internal static string MastheadToken(CampaignEventDefinition story) => story switch
    {
        { Record: true, Era.Length: > 0, ChronicleKind: "era_choice" } => "masthead",
        { Record: true, Era.Length: > 0, ChronicleKind: "historical_event" } => "review",
        _ => null
    };

    internal static string OriginalEra(Campaign world, int day, string authored = null)
    {
        if (!string.IsNullOrWhiteSpace(authored)) return authored;
        if (world is null || day < 0 || day > world.ElapsedDays) return "";
        string opening = world.ScenarioMeta?.Era ?? "";
        return world.HistoricalEra is { } history ? history.DispatchEra(day, opening) : opening;
    }

    internal static DispatchPrintStyle Current(string era) =>
        Resolve(era, SettingsCatalog.Chosen(Setting), SettingsCatalog.Chosen(SkinOverlays.SettingKey));

    internal static DispatchPrintStyle Resolve(string era, string choice, string overlay)
    {
        if (choice == "neutral") return default;
        if (choice != "period") return Read(choice);
        if (string.IsNullOrEmpty(era) || overlay == "none") return default;
        // A mod can introduce a new period or override a period's priority without
        // requiring a new scenario, layout, date threshold or entry in C#.
        var choices = SettingsCatalog.Of(Setting)?.Values;
        if (choices is null) return default;
        DispatchPrintStyle found = default;
        float best = 0;
        foreach (var id in choices)
        {
            if (id is "period" or "neutral") continue;
            var priority = InterfaceSkin.Metric($"dispatch.{id}.era.{era}", 0);
            if (!(priority > best) || !float.IsFinite(priority)) continue;
            var candidate = Read(id);
            if (!candidate.Styled) continue;
            best = priority;
            found = candidate;
        }
        return found;
    }

    private static DispatchPrintStyle Read(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return default;
        string stem = "dispatch." + id + ".";
        string Colour(string name) => InterfaceSkin.Has(stem + name) ? InterfaceSkin.Colour(stem + name) : "";
        string Face(string name) => InterfaceSkin.Metric(stem + name, 0) switch
        {
            1 => "shell.serif_bold",
            2 => "shell.serif",
            3 => "shell.sans",
            4 => "ui.display",
            _ => ""
        };
        var paper = Colour("paper");
        var ink = Colour("ink");
        var accent = Colour("accent");
        var rule = Colour("rule");
        var heading = Face("heading_face");
        var body = Face("body_face");
        var frame = InterfaceSkin.Metric(stem + "frame", 0);
        // No partially painted or unreadable paper when a package is incomplete.
        if (frame is not (1 or 2 or 3 or 4) || heading.Length == 0 || body.Length == 0 ||
            !Contrast(paper, ink) || !Contrast(paper, accent) || !Luminance(rule, out _)) return default;
        return new(id, paper, ink, accent, rule, heading, body,
            InterfaceSkin.Metric(stem + "capitals", 0) == 1, (int)frame);
    }

    internal bool Legible(string ink) => Styled && Contrast(Paper, ink);

    private static bool Contrast(string a, string b) =>
        Luminance(a, out var light) && Luminance(b, out var dark) &&
        (Math.Max(light, dark) + .05) / (Math.Min(light, dark) + .05) >= 4.5;

    private static bool Luminance(string rgb, out double result)
    {
        result = 0;
        if (rgb.Length != 7 || rgb[0] != '#' ||
            !int.TryParse(rgb.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value)) return false;
        static double Channel(int bits)
        {
            double n = (bits & 255) / 255d;
            return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4);
        }
        result = .2126 * Channel(value >> 16) + .7152 * Channel(value >> 8) + .0722 * Channel(value);
        return true;
    }
}

public sealed partial class LateModernEra
{
    // A clipped or pinned report can predate today's era. Only a continuous
    // chain of recorded crossings establishes which stage applied earlier.
    internal string DispatchEra(int day, string opening)
    {
        if (day >= Clock.EnteredDay) return Id;
        int index = Clock.Index;
        for (int i = _journal.Count - 1; i >= 0; --i)
        {
            var row = _journal[i];
            if (row.EnteredDay < 0) continue;
            if (index < 0 || Ladder[index].Id != row.Stage) return "";
            if (day >= row.EnteredDay) return row.Stage;
            --index;
        }
        return index >= 0 && Ladder[index].Id == opening ? opening : "";
    }
}
