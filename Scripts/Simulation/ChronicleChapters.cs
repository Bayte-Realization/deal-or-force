using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How many years one chapter of the chronicle covers (ChronicleChapters). Zero or less: the
    /// book has no chapters. Read when a chapter is due, so a change takes effect at the next one.
    /// </summary>
    public int ChapterYears { get; set; } = 25;
}

/// <summary>What one country held on the day a chapter opened. Saved with the open chapter.</summary>
public sealed class ChapterMark
{
    public int NationId;
    public string Name = "";

    /// <summary>Provinces owned; regions owned in a world without a province map.</summary>
    public int Land;
    public long Population;
    public float Gdp;
}

/// <summary>One country in a closed chapter: what it held when the chapter opened and when it closed.</summary>
public sealed class ChapterCountry
{
    public int NationId;

    /// <summary>The catalogue name on the closing day (a country gone by then: on the opening day).</summary>
    public string Name = "";
    public int LandBefore;
    public int LandAfter;
    public long PopulationBefore;
    public long PopulationAfter;

    /// <summary>Its part of the world's output, 0 to 1.</summary>
    public float ShareBefore;
    public float ShareAfter;
}

/// <summary>One war in a closed chapter, as it stood on the closing day.</summary>
public sealed class ChapterWar
{
    public int WarId;
    public string Name = "";
    public int AttackerId = -1;
    public string AttackerName = "";
    public int DefenderId = -1;
    public string DefenderName = "";
    public int StartedDay;

    /// <summary>The day it ended, or -1 for a war still being fought when the chapter closed.</summary>
    public int EndedDay = -1;
    public float Losses;
    public int AnnexedProvinces;
}

/// <summary>
/// One closed chapter: numbers and names, no sentences. The sentences are made when it is read
/// (CampaignChronicle.Describe), in the reader's language.
/// </summary>
public sealed class ChronicleChapter
{
    public int Number;
    public int FromDay;
    public int ToDay;
    public int FromYear;
    public int ToYear;

    /// <summary>Countries holding land.</summary>
    public int CountriesBefore;
    public int CountriesAfter;
    public long PopulationBefore;
    public long PopulationAfter;

    public int WarsBegun;
    public int WarsEnded;
    public int WarsOpen;

    /// <summary>How many countries held land at the start and none at the end; <see cref="Fallen"/> names the largest.</summary>
    public int FallenCount;
    public int BornCount;

    public List<ChapterCountry> Risen = new();
    public List<ChapterCountry> Declined = new();
    public List<ChapterCountry> Fallen = new();
    public List<ChapterCountry> Born = new();
    public List<ChapterCountry> Richer = new();
    public List<ChapterWar> Wars = new();
}

/// <summary>The chapters as a save holds them: the closed ones, and what the open one began with.</summary>
public sealed class ChapterBookSave
{
    public List<ChronicleChapter> Closed = new();
    public int OpenDay = -1;
    public int OpenYear;
    public List<ChapterMark> Open = new();
}

public sealed partial class WorldChronicle
{
    /// <summary>A thousand years of 25-year chapters is forty; this is room for a mod that closes one a decade.</summary>
    public const int ChapterCapacity = 256;

    // Replaced, never rewritten: the interface reads this list from its own thread while the
    // simulation closes a chapter on another. A closed chapter is not changed again.
    private volatile ChronicleChapter[] _chapters = Array.Empty<ChronicleChapter>();
    private ChapterMark[] _open;
    private int _openDay = -1, _openYear;

    /// <summary>Closed chapters, oldest first.</summary>
    public IReadOnlyList<ChronicleChapter> Chapters => _chapters;

    /// <summary>The year the open chapter began in, or null before the first day has been counted.</summary>
    public int? OpenChapterYear => _open is null ? null : _openYear;

    internal ChapterMark[] OpenMarks => _open;
    internal int OpenDay => _openDay;

    internal void OpenChapter(ChapterMark[] marks, int day, int year)
    {
        _open = marks ?? Array.Empty<ChapterMark>();
        _openDay = day;
        _openYear = year;
    }

    internal void CloseChapter(ChronicleChapter chapter)
    {
        var closed = _chapters;
        var keep = Math.Min(closed.Length, ChapterCapacity - 1);
        var next = new ChronicleChapter[keep + 1];
        Array.Copy(closed, closed.Length - keep, next, 0, keep);
        next[keep] = chapter;
        _chapters = next;
    }

    internal int NextChapterNumber => _chapters.Length == 0 ? 1 : _chapters[^1].Number + 1;

    internal ChapterBookSave ExportChapters() => new()
    {
        // Shared, not copied: a closed chapter and an opening mark are never written to again.
        Closed = new List<ChronicleChapter>(_chapters),
        OpenDay = _openDay,
        OpenYear = _openYear,
        Open = _open is null ? new List<ChapterMark>() : new List<ChapterMark>(_open)
    };

    /// <summary>
    /// A save from before chapters has none, and no open one: the first day after the load opens
    /// a chapter from the world as it is found.
    /// </summary>
    internal void RestoreChapters(ChapterBookSave saved)
    {
        var closed = new List<ChronicleChapter>();
        if (saved?.Closed is not null)
            foreach (var chapter in saved.Closed)
                if (chapter is not null) closed.Add(chapter);
        closed.Sort((left, right) => left.Number.CompareTo(right.Number));
        if (closed.Count > ChapterCapacity) closed.RemoveRange(0, closed.Count - ChapterCapacity);
        _chapters = closed.ToArray();
        if (saved is null || saved.OpenDay < 0)
        {
            _open = null;
            _openDay = -1;
            _openYear = 0;
            return;
        }
        var marks = new List<ChapterMark>();
        if (saved.Open is not null)
            foreach (var mark in saved.Open)
                if (mark is not null) marks.Add(mark);
        _open = marks.ToArray();
        _openDay = saved.OpenDay;
        _openYear = saved.OpenYear;
    }
}

/// <summary>
/// The chronicle's chapters: every <see cref="Defines.ChapterYears"/> years the book closes one
/// and says who grew, who is gone and which wars mattered.
///
/// The chronicle itself cannot answer that. It keeps its last 2,048 lines, which in a world of
/// two hundred countries is a few years, and a chapter is a quarter of a century. So a chapter is
/// not a reading of old lines: it is the world counted twice, on the day the chapter opens and on
/// the day it closes, and the two counts compared. The wars come from the war list, which never
/// loses a row.
///
/// It reads the world and writes only to the book. Nothing in the simulation reads a chapter, a
/// chapter is not a chronicle line (a line is witnessed by peoples and governments, and takes a
/// place in a buffer other passes search), and none of it is in the fingerprint: a world with
/// chapters and a world without them are the same world. And it asks nothing about who is
/// playing, so the watched world and the played one close the same chapters.
/// </summary>
public static class ChronicleChapters
{
    /// <summary>How many countries each list of a chapter names.</summary>
    public const int Top = 3;

    /// <summary>How many of the countries gone, and of the new ones, are named; the rest are a count.</summary>
    public const int TopChanged = 5;

    /// <summary>A share of world output has to move by this much to be worth a line: a tenth of a point.</summary>
    public const float ShareNoise = 0.001f;

    /// <summary>Once a day, at the end of it. On all but one day in nine thousand: two comparisons.</summary>
    internal static void Tick(Campaign c)
    {
        if (c is null) return;
        Step(c, c.ElapsedDays, c.Date.Year);
    }

    /// <summary>The same, on a day and a year the caller names (the test stand has no clock to run).</summary>
    internal static void Step(Campaign c, int day, int year)
    {
        var years = c.Defines?.ChapterYears ?? 0;
        if (years <= 0) return;
        var book = c.Chronicle;
        if (book.OpenMarks is null)
        {
            book.OpenChapter(Census(c), day, year);
            return;
        }
        if (year - (book.OpenChapterYear ?? year) < years) return;
        var now = Census(c);
        book.CloseChapter(Compose(c, book, now, day, year));
        book.OpenChapter(now, day, year);
    }

    /// <summary>Every country holding land, in id order, with what it holds today.</summary>
    internal static ChapterMark[] Census(Campaign c)
    {
        var land = new Dictionary<int, int>();
        var map = c.ProvinceMap;
        if (map?.ProvinceToNation is { } owners)
        {
            var last = Math.Min(map.ProvinceCount, owners.Length - 1);
            for (var province = 1; province <= last; province++)
            {
                var owner = owners[province];
                if (owner == 0) continue;
                land[owner] = land.TryGetValue(owner, out var held) ? held + 1 : 1;
            }
        }
        else
        {
            foreach (var state in c.States)
            {
                if (state is null || state.NationMapIndex <= 0) continue;
                land[state.NationMapIndex] = land.TryGetValue(state.NationMapIndex, out var held) ? held + 1 : 1;
            }
        }
        var marks = new List<ChapterMark>(land.Count);
        // The nations list is in id order (an id is a place in it), so the marks are too.
        foreach (var nation in c.Nations)
        {
            if (nation is null || !land.TryGetValue(nation.MapIndex, out var held) || held <= 0) continue;
            marks.Add(new ChapterMark
            {
                NationId = nation.Id, Name = nation.Name ?? "", Land = held,
                Population = Math.Max(0, nation.Population),
                Gdp = float.IsFinite(nation.Gdp) ? Math.Max(0f, nation.Gdp) : 0f
            });
        }
        return marks.ToArray();
    }

    private static ChronicleChapter Compose(Campaign c, WorldChronicle book, ChapterMark[] now, int day, int year)
    {
        var chapter = Compare(book.OpenMarks, now);
        chapter.Number = book.NextChapterNumber;
        (chapter.FromDay, chapter.ToDay) = (book.OpenDay, day);
        (chapter.FromYear, chapter.ToYear) = (book.OpenChapterYear ?? year, year);
        Wars(c, chapter);
        return chapter;
    }

    /// <summary>
    /// What two counts of the world say about the time between them. The numbers of a chapter
    /// without its dates and wars: the book gives it those, and so does the report of an absence
    /// (AbsenceReport), which is the same question over another stretch of time.
    /// </summary>
    internal static ChronicleChapter Compare(ChapterMark[] before, ChapterMark[] now)
    {
        var chapter = new ChronicleChapter { CountriesBefore = before.Length, CountriesAfter = now.Length };
        double outputBefore = 0, outputAfter = 0;
        foreach (var mark in before) { chapter.PopulationBefore += mark.Population; outputBefore += mark.Gdp; }
        foreach (var mark in now) { chapter.PopulationAfter += mark.Population; outputAfter += mark.Gdp; }

        var risen = new List<ChapterCountry>();
        var declined = new List<ChapterCountry>();
        var fallen = new List<ChapterCountry>();
        var born = new List<ChapterCountry>();
        var richer = new List<ChapterCountry>();
        // Both lists are in id order; walk them together.
        int left = 0, right = 0;
        while (left < before.Length || right < now.Length)
        {
            var was = left < before.Length ? before[left] : null;
            var isNow = right < now.Length ? now[right] : null;
            if (was is not null && isNow is not null && was.NationId != isNow.NationId)
            {
                if (was.NationId < isNow.NationId) isNow = null;
                else was = null;
            }
            if (was is not null) left++;
            if (isNow is not null) right++;
            var row = new ChapterCountry
            {
                NationId = (isNow ?? was).NationId, Name = (isNow ?? was).Name,
                LandBefore = was?.Land ?? 0, LandAfter = isNow?.Land ?? 0,
                PopulationBefore = was?.Population ?? 0, PopulationAfter = isNow?.Population ?? 0,
                ShareBefore = was is null || outputBefore <= 0 ? 0f : (float)(was.Gdp / outputBefore),
                ShareAfter = isNow is null || outputAfter <= 0 ? 0f : (float)(isNow.Gdp / outputAfter)
            };
            if (isNow is null) { fallen.Add(row); continue; }
            if (was is null) { born.Add(row); continue; }
            if (row.LandAfter > row.LandBefore) risen.Add(row);
            else if (row.LandAfter < row.LandBefore) declined.Add(row);
            if (row.ShareAfter - row.ShareBefore >= ShareNoise) richer.Add(row);
        }
        chapter.FallenCount = fallen.Count;
        chapter.BornCount = born.Count;
        // Every order ends on the id, so two machines never disagree about a tie.
        chapter.Risen = Leading(risen, Top, (a, b) => (b.LandAfter - b.LandBefore).CompareTo(a.LandAfter - a.LandBefore));
        chapter.Declined = Leading(declined, Top, (a, b) => (b.LandBefore - b.LandAfter).CompareTo(a.LandBefore - a.LandAfter));
        chapter.Fallen = Leading(fallen, TopChanged, (a, b) => b.LandBefore.CompareTo(a.LandBefore));
        chapter.Born = Leading(born, TopChanged, (a, b) => b.LandAfter.CompareTo(a.LandAfter));
        chapter.Richer = Leading(richer, Top, (a, b) => (b.ShareAfter - b.ShareBefore).CompareTo(a.ShareAfter - a.ShareBefore));
        return chapter;
    }

    private static List<ChapterCountry> Leading(List<ChapterCountry> rows, int take, Comparison<ChapterCountry> order)
    {
        rows.Sort((a, b) =>
        {
            var by = order(a, b);
            return by != 0 ? by : a.NationId.CompareTo(b.NationId);
        });
        if (rows.Count > take) rows.RemoveRange(take, rows.Count - take);
        return rows;
    }

    /// <summary>
    /// The wars alive at any time in the chapter: counted, and the costliest named. A war with no
    /// losses and no land taken is counted and not named - it was declared, not fought.
    /// With <paramref name="since"/> - what each war open on the first day had cost by then - a
    /// war is weighed by what it cost in this time alone.
    /// </summary>
    internal static void Wars(Campaign c, ChronicleChapter chapter, IReadOnlyDictionary<int, (float Losses, int Annexed)> since = null)
    {
        var named = new List<ChapterWar>();
        foreach (var war in c.Wars)
        {
            if (war is null || war.StartedDay >= chapter.ToDay) continue;
            // A save older than the end day keeps none: such a war ended, at the latest, when it began.
            var ended = war.Ended ? Math.Max(war.EndedDay, war.StartedDay) : -1;
            if (war.Ended && ended < chapter.FromDay) continue;
            if (war.StartedDay >= chapter.FromDay) chapter.WarsBegun++;
            if (war.Ended) chapter.WarsEnded++;
            else chapter.WarsOpen++;
            var losses = LossesOf(war);
            var annexed = Math.Max(0, war.AnnexedProvinces);
            if (since is not null && since.TryGetValue(war.Id, out var then))
                (losses, annexed) = (Math.Max(0f, losses - then.Losses), Math.Max(0, annexed - then.Annexed));
            if (losses <= 0f && annexed <= 0) continue;
            named.Add(new ChapterWar
            {
                WarId = war.Id, Name = war.Name ?? "",
                AttackerId = war.AttackerId, AttackerName = c.NationById(war.AttackerId)?.Name ?? "",
                DefenderId = war.DefenderId, DefenderName = c.NationById(war.DefenderId)?.Name ?? "",
                StartedDay = war.StartedDay, EndedDay = ended, Losses = losses,
                AnnexedProvinces = annexed
            });
        }
        named.Sort((a, b) =>
        {
            var by = b.Losses.CompareTo(a.Losses);
            if (by == 0) by = b.AnnexedProvinces.CompareTo(a.AnnexedProvinces);
            return by != 0 ? by : a.WarId.CompareTo(b.WarId);
        });
        if (named.Count > Top) named.RemoveRange(Top, named.Count - Top);
        chapter.Wars = named;
    }

    /// <summary>Both sides' losses, and zero for a number that is not one.</summary>
    internal static float LossesOf(StrategicWar war)
    {
        var losses = war.AttackerLosses + war.DefenderLosses;
        return float.IsFinite(losses) && losses > 0f ? losses : 0f;
    }
}
