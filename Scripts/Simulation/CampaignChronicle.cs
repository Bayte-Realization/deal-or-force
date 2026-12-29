using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// The latest chronicle lines a country can read: its own visible entries, and entries
/// about a war it is still fighting. Opening the list does not record a line.
/// </summary>
public static class CampaignChronicle
{
    public const int Limit = 12;
    public const string Title = "Campaign chronicle";
    public const string Empty = "Nothing has been written yet.";

    public readonly record struct Line(long Sequence, string Kind, string Subject, string Text);

    /// <summary>
    /// Newest first, at most <see cref="Limit"/>. An empty book is one sentence, not a blank.
    /// <paramref name="viewer"/> defaults to the player. Opening another country's ledger
    /// does not grant that country's access to private entries.
    /// </summary>
    public static IReadOnlyList<Line> Read(Campaign campaign, Nation country, Nation viewer = null)
    {
        if (campaign?.Chronicle is null || country is null)
            return new[] { Blank() };
        viewer ??= campaign.Player;
        if (!campaign.IsHumanControlled(viewer)) viewer = null;
        var wars = OpenWars(campaign, country.Id);
        var found = new List<Line>(Limit);
        var entries = campaign.Chronicle.Entries;
        for (var index = entries.Count - 1; index >= 0 && found.Count < Limit; index--)
        {
            var entry = entries[index];
            if (entry is null || !Visible(viewer, entry) || !Concerns(country.Id, entry, wars)) continue;
            // A save re-written by a v2 reader predating the optional detail table can
            // retain the private row without the facts needed to describe it.
            if (entry.Kind == SuccessionBrief.Kind && entry.Handover is null) continue;
            if (entry.Handover?.Port is not null && !ReferenceEquals(campaign.Player, viewer)) continue;
            found.Add(Describe(campaign, entry));
        }
        return found.Count == 0 ? new[] { Blank() } : found;
    }

    private static Line Blank() => new(0, "", "", Loc.Get(Empty));

    private static bool Visible(Nation viewer, ChronicleEntry entry) =>
        entry.Public || viewer is not null && entry.ActorId == viewer.Id;

    private static List<StrategicWar> OpenWars(Campaign campaign, int countryId)
    {
        var wars = new List<StrategicWar>();
        foreach (var war in Warfare.OpenWars(campaign))
            if (war is not null && !war.Ended && war.Involves(countryId)) wars.Add(war);
        return wars;
    }

    private static bool Concerns(int countryId, ChronicleEntry entry, List<StrategicWar> wars)
    {
        if (entry.ActorId == countryId || entry.TargetId == countryId) return true;
        var subject = entry.Subject ?? "";
        foreach (var war in wars)
        {
            if (subject.Length > 0 && string.Equals(subject, war.Name, StringComparison.Ordinal))
                return true;
            if (entry.TargetId >= 0 && war.Involves(entry.ActorId) && war.Involves(entry.TargetId))
                return true;
        }
        return false;
    }

    private static Line Describe(Campaign campaign, ChronicleEntry entry)
    {
        if (entry.Handover is { } handover)
            return new Line(entry.Sequence, entry.Kind, handover.Decision, handover.Describe(campaign, entry));
        var stored = entry.Subject ?? "";
        var kind = KindText(campaign, entry);
        var text = entry.Date.Display() + " · " + kind;
        var shown = ShownSubject(campaign, entry);
        if (shown.Length > 0 && text.IndexOf(shown, StringComparison.Ordinal) < 0)
            text += " · " + shown;
        // A stored subject that is a translation key (a party's name, "party_name.…") is shown
        // translated above; the key itself is never text for the reader.
        if (stored.Length > 0 && !Loc.Has(stored) && text.IndexOf(stored, StringComparison.Ordinal) < 0)
            text += " · " + stored;
        return new Line(entry.Sequence, entry.Kind ?? "", stored, text);
    }

    /// <summary>The chronicle sentence when a translation exists; otherwise the stored kind.</summary>
    private static string KindText(Campaign campaign, ChronicleEntry entry)
    {
        var kind = entry.Kind ?? "";
        var key = "chronicle." + kind;
        return Loc.Has(key) ? NewsFeed.TextFor(campaign, entry) : kind;
    }

    /// <summary>The kind a closed chapter carries where it is shown among the news (NewsFeed.ChapterLine).</summary>
    public const string ChapterKind = "chapter_closed";

    /// <summary>
    /// One closed chapter as a reader meets it: a title, its years, one sentence about the world, and a line
    /// for each thing the chapter has to say. A chapter with nothing under a heading has no such line.
    /// </summary>
    public sealed record ChapterText(int Number, string Title, string Years, string Lead, IReadOnlyList<string> Lines);

    /// <summary>
    /// Every closed chapter, newest first. The same for whoever reads: a chapter is made of what
    /// the whole world could see - borders, populations, wars - so there is no viewer to ask about.
    /// Reading does not record.
    /// </summary>
    public static IReadOnlyList<ChapterText> Chapters(Campaign campaign)
    {
        var closed = campaign?.Chronicle?.Chapters;
        if (closed is null || closed.Count == 0) return Array.Empty<ChapterText>();
        var texts = new List<ChapterText>(closed.Count);
        for (var index = closed.Count - 1; index >= 0; index--)
            texts.Add(Describe(campaign, closed[index]));
        return texts;
    }

    /// <summary>The chapter in the reader's language. The chapter stores numbers and names; the words are found here.</summary>
    public static ChapterText Describe(Campaign campaign, ChronicleChapter chapter)
    {
        if (chapter is null) return new ChapterText(0, "", "", "", Array.Empty<string>());
        var years = Loc.Format("chapter.years", Year(chapter.FromYear), Year(chapter.ToYear));
        var title = Loc.Format("chapter.title", chapter.Number, years);
        var lead = Loc.Format("chapter.world", chapter.CountriesAfter, chapter.CountriesBefore,
            Fmt.People(chapter.PopulationAfter), Fmt.People(chapter.PopulationBefore));
        var lines = new List<string>();
        Add(lines, Risen(campaign, chapter));
        Add(lines, Declined(campaign, chapter));
        Add(lines, Fallen(campaign, chapter));
        Add(lines, Born(campaign, chapter));
        if (lines.Count == 0) lines.Add(Loc.Get("chapter.borders_still"));
        Add(lines, Countries("chapter.richer", chapter.Richer, 0, row =>
        {
            var name = Name(campaign, row);
            return name.Length == 0 ? "" : Loc.Format("chapter.share", name, Fmt.Percent(row.ShareBefore), Fmt.Percent(row.ShareAfter));
        }));
        lines.Add(Loc.Format("chapter.wars", chapter.WarsBegun, chapter.WarsEnded, chapter.WarsOpen));
        if (chapter.Wars is not null)
            foreach (var war in chapter.Wars) Add(lines, WarLine(campaign, war));
        return new ChapterText(chapter.Number, title, years, lead, lines);
    }

    /// <summary>What a chapter says as the caption of a film, the weightiest first: who gained, who lost, the costliest war.</summary>
    internal static IReadOnlyList<string> FilmLines(Campaign campaign, ChronicleChapter chapter)
    {
        var lines = new List<string>(3);
        if (chapter is null) return lines;
        Add(lines, Risen(campaign, chapter));
        Add(lines, Declined(campaign, chapter));
        if (chapter.Wars is { Count: > 0 } wars) Add(lines, WarLine(campaign, wars[0]));
        if (lines.Count == 0) lines.Add(Loc.Get("chapter.borders_still"));
        return lines;
    }

    internal static string Risen(Campaign campaign, ChronicleChapter chapter) =>
        Countries("chapter.risen", chapter.Risen, 0, row => Named(Name(campaign, row), "chapter.gain", row.LandAfter - row.LandBefore));

    internal static string Declined(Campaign campaign, ChronicleChapter chapter) =>
        Countries("chapter.declined", chapter.Declined, 0, row => Named(Name(campaign, row), "chapter.loss", row.LandBefore - row.LandAfter));

    internal static string Fallen(Campaign campaign, ChronicleChapter chapter) =>
        Countries("chapter.fallen", chapter.Fallen, chapter.FallenCount, row => Name(campaign, row));

    internal static string Born(Campaign campaign, ChronicleChapter chapter) =>
        Countries("chapter.born", chapter.Born, chapter.BornCount, row => Name(campaign, row));

    /// <summary>The countries of one list as a sentence, or nothing when the list names none.</summary>
    private static string Countries(string key, List<ChapterCountry> rows, int total, Func<ChapterCountry, string> item)
    {
        if (rows is not { Count: > 0 }) return "";
        var names = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            var text = item(row);
            if (!string.IsNullOrEmpty(text)) names.Add(text);
        }
        if (names.Count == 0) return "";
        var joined = string.Join(", ", names);
        if (total > rows.Count) joined = Loc.Format("{0} and {1} more", joined, total - rows.Count);
        return Loc.Format(key, joined);
    }

    private static string Name(Campaign campaign, ChapterCountry row) => NewsFeed.CountryText(campaign, row.NationId, row.Name);

    private static void Add(List<string> lines, string line)
    {
        if (!string.IsNullOrEmpty(line)) lines.Add(line);
    }

    private static string Named(string name, string key, int amount) =>
        name.Length == 0 ? "" : Loc.Format(key, name, amount);

    private static string Year(int year) => new GameDate(year, 1, 1).DisplayYear;

    internal static string WarLine(Campaign campaign, ChapterWar war)
    {
        var name = WarName(campaign, war);
        if (name.Length == 0) return "";
        var losses = Fmt.People(war.Losses);
        var began = Year(YearOfDay(campaign, war.StartedDay));
        string line;
        if (war.EndedDay < 0) line = Loc.Format("chapter.war_open", name, began, losses);
        else
        {
            var ended = Year(YearOfDay(campaign, war.EndedDay));
            line = began == ended
                ? Loc.Format("chapter.war_year", name, began, losses)
                : Loc.Format("chapter.war_ended", name, began, ended, losses);
        }
        line = OneStop(line);
        return war.AnnexedProvinces > 0 ? line + " " + Loc.Format("chapter.war_land", war.AnnexedProvinces) : line;
    }

    /// <summary>A sentence that ends in a shortened word ("753 тыс.") has its full stop already.</summary>
    internal static string OneStop(string sentence) => sentence.EndsWith("..", StringComparison.Ordinal) ? sentence[..^1] : sentence;

    /// <summary>
    /// The name the game gives the war today, while the war is still in the list; a name made
    /// of the two countries as the chapter recorded them when it is not.
    /// </summary>
    internal static string WarName(Campaign campaign, ChapterWar war)
    {
        // By index: the interface reads this while the simulation may be adding a war to the list.
        var wars = campaign?.Wars;
        for (var index = 0; wars is not null && index < wars.Count; index++)
        {
            var live = wars[index];
            if (live is null || live.Id != war.WarId) continue;
            var current = WarNames.Of(campaign, live);
            if (current.Length > 0) return current;
            break;
        }
        if (war.Name.Length > 0 && Loc.Has(war.Name)) return Loc.Get(war.Name);
        var attacker = NewsFeed.CountryText(campaign, war.AttackerId, war.AttackerName);
        var defender = NewsFeed.CountryText(campaign, war.DefenderId, war.DefenderName);
        if (attacker.Length > 0 && defender.Length > 0) return Loc.Format("{0}–{1} War", attacker, defender);
        return NationNaming.LooksLikeKey(war.Name) ? "" : war.Name;
    }

    internal static string OpeningTitle(Campaign campaign, Nation n) =>
        HistoricalCountryTitles.Chronicle(campaign, n);

    /// <summary>The calendar year a campaign day falls in, counted back from the date today.</summary>
    internal static int YearOfDay(Campaign campaign, int day)
    {
        if (campaign is null) return 0;
        var today = campaign.Date;
        var start = new HistoricalDate(today.Year, today.Month, today.Day).AddDays(-campaign.ElapsedDays);
        return start.AddDays(Math.Clamp(day, -365000, 3650000)).Year;
    }

    private static string ShownSubject(Campaign campaign, ChronicleEntry entry)
    {
        var stored = entry.Subject ?? "";
        if (stored.Length == 0) return "";
        if (entry.Kind is "ultimatum_accepted" or "ultimatum_refused" or
                "mainland_campaign_launched" or "mainland_bridgehead" or "mainland_rally" or "mainland_defection" &&
            campaign.States is not null)
            foreach (var state in campaign.States)
                if (state is not null && state.Name == stored && !string.IsNullOrEmpty(state.DisplayName))
                    return state.DisplayName;
        var recorded = CountryNames.Recorded(stored);
        return recorded.Length > 0 ? recorded : stored;
    }
}
