using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>The world as it stood when the player stopped watching it.</summary>
public sealed class AbsenceMark
{
    public int Day;
    public GameDate Date;
    internal ChapterMark[] Countries = Array.Empty<ChapterMark>();

    /// <summary>What each open war had cost by then.</summary>
    internal readonly Dictionary<int, (float Losses, int Annexed)> Wars = new();

    /// <summary>The open wars of the country the player sees through, and whose they are.</summary>
    internal int OwnId = -1, OwnWars;
}

/// <summary>
/// What happened while the player was not watching: the world counted on the day they looked away
/// and on the day they came back, and the two counts compared. The counting and the comparing are
/// the chronicle's (ChronicleChapters): a report of an absence is a chapter of another length,
/// and it says the same things in the same words - only shorter, and with the player's own
/// country at the end.
///
/// It reads the world and writes nothing: not into the chronicle, not into the campaign.
/// </summary>
public static class AbsenceReport
{
    /// <summary>A card, not a page: how many of each list are named.</summary>
    private const int Movers = 2, Changed = 3, WarsNamed = 2;

    /// <summary>The report as a reader meets it. <see cref="Own"/> is empty for a watcher of the whole world.</summary>
    public sealed record Card(string Title, string Span, IReadOnlyList<string> World, string OwnTitle, IReadOnlyList<string> Own);

    /// <summary>The world counted as the absence begins. Under the read gate.</summary>
    public static AbsenceMark Begin(Campaign c)
    {
        if (c is null) return null;
        var mark = new AbsenceMark
        {
            Day = c.ElapsedDays, Date = c.Date, Countries = ChronicleChapters.Census(c), OwnId = c.Player?.Id ?? -1
        };
        mark.OwnWars = OpenWars(c, mark.OwnId);
        foreach (var war in c.Wars)
            if (war is { Ended: false }) mark.Wars[war.Id] = (ChronicleChapters.LossesOf(war), Math.Max(0, war.AnnexedProvinces));
        return mark;
    }

    /// <summary>The report of the time since the mark. Under the read gate.</summary>
    public static Card Compose(Campaign c, AbsenceMark from)
    {
        if (c is null || from is null) return null;
        var now = ChronicleChapters.Census(c);
        var chapter = ChronicleChapters.Compare(from.Countries, now);
        (chapter.FromDay, chapter.ToDay) = (from.Day, c.ElapsedDays);
        (chapter.FromYear, chapter.ToYear) = (from.Date.Year, c.Date.Year);
        ChronicleChapters.Wars(c, chapter, from.Wars);
        Shorten(chapter.Risen, Movers);
        Shorten(chapter.Declined, Movers);
        Shorten(chapter.Fallen, Changed);
        Shorten(chapter.Born, Changed);
        Shorten(chapter.Wars, WarsNamed);

        var world = new List<string>();
        Add(world, CampaignChronicle.Risen(c, chapter));
        Add(world, CampaignChronicle.Declined(c, chapter));
        Add(world, CampaignChronicle.Fallen(c, chapter));
        Add(world, CampaignChronicle.Born(c, chapter));
        if (world.Count == 0) world.Add(Loc.Get("chapter.borders_still"));
        foreach (var war in chapter.Wars) Add(world, War(c, war));

        var (ownTitle, own) = Own(c, from, now);
        return new Card(Loc.Get("away.title"), from.Date.Display() + " – " + c.Date.Display(), world, ownTitle, own);
    }

    private static string War(Campaign c, ChapterWar war)
    {
        var name = CampaignChronicle.WarName(c, war);
        if (name.Length == 0) return "";
        var line = CampaignChronicle.OneStop(Loc.Format(war.EndedDay < 0 ? "away.war_open" : "away.war_ended", name, Fmt.People(war.Losses)));
        return war.AnnexedProvinces > 0 ? line + " " + Loc.Format("chapter.war_land", war.AnnexedProvinces) : line;
    }

    /// <summary>The country the player sees through: land, people, its part of the world's output, its wars.</summary>
    private static (string Title, IReadOnlyList<string> Lines) Own(Campaign c, AbsenceMark from, ChapterMark[] now)
    {
        var lines = new List<string>();
        // Another country than the one the absence began with is another story: say nothing of it.
        if (c.Player is not { } player || player.Id != from.OwnId) return ("", lines);
        var was = Of(from.Countries, player.Id, out var outputBefore);
        var isNow = Of(now, player.Id, out var outputNow);
        if (was is null && isNow is null) return ("", lines);
        if (isNow is null) lines.Add(Loc.Get("away.own_gone"));
        else
        {
            var landBefore = was?.Land ?? 0;
            lines.Add(landBefore == isNow.Land
                ? Loc.Format("away.own_land_same", isNow.Land)
                : Loc.Format("away.own_land", isNow.Land, landBefore));
            lines.Add(CampaignChronicle.OneStop(Loc.Format("away.own_people", Fmt.People(isNow.Population), Fmt.People(was?.Population ?? 0))));
            lines.Add(Loc.Format("away.own_output", Fmt.Percent(Share(isNow.Gdp, outputNow)), Fmt.Percent(Share(was?.Gdp ?? 0f, outputBefore))));
        }
        var wars = OpenWars(c, player.Id);
        if (wars > 0 || from.OwnWars > 0) lines.Add(Loc.Format("away.own_wars", wars, from.OwnWars));
        return (player.DisplayName ?? "", lines);
    }

    private static ChapterMark Of(ChapterMark[] marks, int nationId, out double output)
    {
        output = 0;
        ChapterMark found = null;
        foreach (var mark in marks)
        {
            output += mark.Gdp;
            if (mark.NationId == nationId) found = mark;
        }
        return found;
    }

    private static float Share(float part, double whole) => whole <= 0 ? 0f : (float)(part / whole);

    private static int OpenWars(Campaign c, int nationId)
    {
        if (nationId < 0) return 0;
        var count = 0;
        foreach (var war in c.Wars)
            if (war is { Ended: false } && war.Involves(nationId)) count++;
        return count;
    }

    private static void Shorten<T>(List<T> rows, int keep)
    {
        if (rows.Count > keep) rows.RemoveRange(keep, rows.Count - keep);
    }

    private static void Add(List<string> lines, string line)
    {
        if (!string.IsNullOrEmpty(line)) lines.Add(line);
    }
}
