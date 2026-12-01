using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>One frame of the film: the year it shows, what is written under the map, and how long it stays.</summary>
public sealed class MapFilmShot
{
    public int Year;
    public string YearText = "";

    /// <summary>How many countries hold land in this frame, as a caption.</summary>
    public string Countries = "";

    /// <summary>The chapter of the chronicle this year belongs to, or nothing.</summary>
    public string Heading = "";

    /// <summary>What that chapter says, at most <see cref="MapFilmScript.ChapterLines"/> lines.</summary>
    public string[] Lines = Array.Empty<string>();

    /// <summary>The largest events of these years, <see cref="MapFilmScript.NewsSlots"/> of them; an empty slot is "".</summary>
    public string[] News = Array.Empty<string>();

    /// <summary>How long the frame is held, in hundredths of a second.</summary>
    public int HoldCs;
}

/// <summary>
/// Everything the film needs from a campaign, read once under the campaign's read gate. After
/// that the film asks the campaign nothing: a year of play may pass while it is being drawn.
/// </summary>
public sealed class MapFilmSource
{
    internal sealed record Chapter(int FromYear, int ToYear, string Title, IReadOnlyList<string> Lines);

    internal sealed record War(string Name, int Year, bool Ended, float Losses, int Score);

    internal MapTimeline Timeline;
    internal readonly Dictionary<int, string> Names = new();
    internal readonly Dictionary<int, uint> Colours = new();
    internal readonly List<Chapter> Chapters = new();
    internal readonly List<War> Wars = new();

    /// <summary>How many wars of one year are kept: the film has room for two lines.</summary>
    private const int WarsAYear = 2;

    /// <summary>Frames the film would have: the first map and one for each recorded year after it.</summary>
    public int ShotCount => Timeline.FrameCount + 1;

    /// <summary>Whether the campaign has recorded enough for a film: a first map and a year after it.</summary>
    public static bool Ready(Campaign c) => c?.ProvinceMap is not null && c.MapTimeline.FrameCount > 0;

    /// <summary>
    /// Read it all. The caller holds the read gate. Null while there is nothing to film: a world
    /// without a province map, or one whose record has not seen its second year.
    /// </summary>
    public static MapFilmSource Take(Campaign c)
    {
        if (!Ready(c)) return null;
        var source = new MapFilmSource { Timeline = c.MapTimeline };
        foreach (var nation in c.Nations)
        {
            if (nation is null || nation.MapIndex <= 0) continue;
            source.Names[nation.MapIndex] = nation.DisplayName ?? "";
            source.Colours[nation.MapIndex] = MapFilmStyle.Rgb(nation.Color, MapFilmStyle.Nobody);
        }
        foreach (var chapter in c.Chronicle.Chapters)
            source.Chapters.Add(new Chapter(chapter.FromYear, chapter.ToYear,
                CampaignChronicle.Describe(c, chapter).Title, CampaignChronicle.FilmLines(c, chapter)));
        source.TakeWars(c);
        return source;
    }

    /// <summary>
    /// The costliest wars of each year, when they begin and when they end. Counted first and named
    /// after: three hundred years leave thousands of wars, and a name is put together from several.
    /// </summary>
    private void TakeWars(Campaign c)
    {
        var years = new Dictionary<(int Year, bool Ended), List<(int Score, StrategicWar War)>>();
        void Keep(int year, bool ended, int score, StrategicWar war)
        {
            var key = (year, ended);
            if (!years.TryGetValue(key, out var list)) years[key] = list = new List<(int, StrategicWar)>(WarsAYear + 1);
            var at = list.Count;
            while (at > 0 && (list[at - 1].Score < score || list[at - 1].Score == score && list[at - 1].War.Id > war.Id)) at--;
            list.Insert(at, (score, war));
            if (list.Count > WarsAYear) list.RemoveAt(WarsAYear);
        }
        foreach (var war in c.Wars)
        {
            if (war is null) continue;
            var score = MapFilmScript.WarScore(ChronicleChapters.LossesOf(war), war.AnnexedProvinces);
            if (score < MapFilmScript.LeastScore) continue;
            Keep(CampaignChronicle.YearOfDay(c, war.StartedDay), false, score, war);
            if (war.Ended) Keep(CampaignChronicle.YearOfDay(c, Math.Max(war.EndedDay, war.StartedDay)), true, score, war);
        }
        foreach (var ((year, ended), list) in years)
            foreach (var (score, war) in list)
            {
                var name = WarNames.Of(c, war);
                if (string.IsNullOrEmpty(name) || NationNaming.LooksLikeKey(name)) continue;
                Wars.Add(new War(name, year, ended, ChronicleChapters.LossesOf(war), score));
            }
        Wars.Sort((a, b) =>
        {
            var by = a.Year.CompareTo(b.Year);
            if (by == 0) by = b.Score.CompareTo(a.Score);
            return by != 0 ? by : string.CompareOrdinal(a.Name, b.Name);
        });
    }
}

/// <summary>
/// The film as it will be shot: the first map, the changes of each year, and for every frame the
/// words under it.
///
/// The words come from two places. A chapter of the chronicle is the caption of the years it
/// covers: its title and what it says first. Between chapters speak the events, and those are
/// read from the record itself - who took how much, who is gone, who is new - and from the war
/// list, because the chronicle's own lines are forgotten within a few years. There are more
/// events in a year than a viewer can read, so an event has to earn its line (by provinces, or
/// by lives) and a line that is up stays up long enough to be read.
///
/// No engine here: composing runs on a worker and on the test stand.
/// </summary>
public sealed class MapFilmScript
{
    public const int NewsSlots = 2;
    public const int ChapterLines = 2;

    /// <summary>What an event must be worth to be told: a dozen provinces, or some tens of thousands of lives.</summary>
    public const int LeastScore = 12;

    /// <summary>How long a line has to stay up, in hundredths of a second.</summary>
    public const int ReadCs = 260;

    /// <summary>The length the film aims for, and the bounds of one frame, in hundredths of a second.</summary>
    private const int AimCs = 6000, FastestCs = 12, SlowestCs = 120;

    private const int FirstHoldCs = 160, ChapterHoldCs = 160, LastHoldCs = 400;

    /// <summary>A country that appears or disappears is worth a line even when it is small.</summary>
    private const int BirthAndDeathBonus = 10;

    public ushort[] FirstMap { get; private set; } = Array.Empty<ushort>();
    public IReadOnlyList<MapTimelineFrame> Frames { get; private set; } = Array.Empty<MapTimelineFrame>();
    public IReadOnlyList<MapFilmShot> Shots { get; private set; } = Array.Empty<MapFilmShot>();
    public IReadOnlyDictionary<int, uint> Colours { get; private set; } = new Dictionary<int, uint>();

    public int FirstYear => Shots.Count == 0 ? 0 : Shots[0].Year;
    public int LastYear => Shots.Count == 0 ? 0 : Shots[^1].Year;

    private readonly record struct Event(int Score, string Text);

    /// <summary>One frame's share of the film: a short record is slowed down, a long one sped up.</summary>
    public static int ShotCs(int shots) => Math.Clamp(AimCs / Math.Max(1, shots), FastestCs, SlowestCs);

    /// <summary>A war against a map: a hundred provinces weigh what a million casualties do.</summary>
    internal static int WarScore(float losses, int annexed) =>
        (int)Math.Min(1_000_000d, Math.Sqrt(Math.Max(0f, losses)) / 10d + Math.Max(0, annexed) * 0.5d);

    /// <summary>Null while there is nothing to film.</summary>
    public static MapFilmScript Compose(MapFilmSource source)
    {
        if (source is null) return null;
        var first = source.Timeline.FirstMap();
        var frames = source.Timeline.Frames();
        if (first.Length == 0 || frames.Count == 0) return null;

        var shots = new MapFilmShot[frames.Count + 1];
        var events = new List<Event>[shots.Length];
        var land = new Dictionary<int, int>();
        foreach (var owner in first)
            if (owner != 0) land[owner] = land.GetValueOrDefault(owner) + 1;
        var owners = (ushort[])first.Clone();
        shots[0] = Shot(source.Timeline.Years.First, land.Count);
        events[0] = new List<Event>();
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            // A frame is taken on the first day of its year: what it shows happened in the year before.
            var happened = frame.Year - shots[index].Year == 1 ? shots[index].Year : frame.Year;
            events[index + 1] = Moves(source, frame, owners, land, YearText(happened));
            shots[index + 1] = Shot(frame.Year, land.Count);
        }
        foreach (var war in source.Wars)
        {
            var at = ShotOf(shots, war.Year);
            if (at < 0) continue;
            events[at].Add(new Event(war.Score, war.Ended
                ? CampaignChronicle.OneStop(Loc.Format("film.war_ended", YearText(war.Year), war.Name, Fmt.People(war.Losses)))
                : Loc.Format("film.war_began", YearText(war.Year), war.Name)));
        }

        var shotCs = ShotCs(shots.Length);
        Pace(shots, events, Math.Max(1, (ReadCs + shotCs - 1) / shotCs));
        Captions(source, shots);
        for (var index = 0; index < shots.Length; index++)
        {
            var hold = shotCs;
            if (index == 0) hold += FirstHoldCs;
            else if (index == shots.Length - 1) hold += LastHoldCs;
            else if (shots[index].Heading.Length > 0 && shots[index].Heading != shots[index + 1].Heading) hold += ChapterHoldCs;
            shots[index].HoldCs = hold;
        }
        return new MapFilmScript { FirstMap = first, Frames = frames, Shots = shots, Colours = source.Colours };
    }

    private static MapFilmShot Shot(int year, int countries) => new()
    {
        Year = year, YearText = YearText(year), Countries = Loc.Format("film.countries", countries)
    };

    private static string YearText(int year) => new GameDate(year, 1, 1).DisplayYear;

    /// <summary>The first frame at or after a year; -1 for a year outside the record.</summary>
    private static int ShotOf(MapFilmShot[] shots, int year)
    {
        if (year < shots[0].Year || year > shots[^1].Year) return -1;
        int low = 0, high = shots.Length - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (shots[middle].Year < year) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>Applies one frame to the running map and tells what moved: who is gone, who is new, the largest gain.</summary>
    private static List<Event> Moves(MapFilmSource source, MapTimelineFrame frame, ushort[] owners, Dictionary<int, int> land, string year)
    {
        var told = new List<Event>();
        if (frame.Changes.Count == 0) return told;
        var before = new Dictionary<int, int>();
        var moved = new Dictionary<(int From, int To), int>();
        foreach (var change in frame.Changes)
        {
            if ((uint)change.Province >= (uint)owners.Length) continue;
            int from = owners[change.Province], to = change.Owner;
            if (from == to) continue;
            before.TryAdd(from, land.GetValueOrDefault(from));
            before.TryAdd(to, land.GetValueOrDefault(to));
            if (from != 0) land[from] = land.GetValueOrDefault(from) - 1;
            if (to != 0) land[to] = land.GetValueOrDefault(to) + 1;
            moved[(from, to)] = moved.GetValueOrDefault((from, to)) + 1;
            owners[change.Province] = change.Owner;
        }
        (int From, int To, int Count) largest = default;
        foreach (var ((from, to), count) in moved)
        {
            if (from == 0 || to == 0 || before[to] <= 0 || land.GetValueOrDefault(from) <= 0) continue;
            if (count > largest.Count || count == largest.Count && (from, to).CompareTo((largest.From, largest.To)) < 0)
                largest = (from, to, count);
        }
        if (largest.Count > 0 && Name(largest.From) is { Length: > 0 } loser && Name(largest.To) is { Length: > 0 } winner)
            Tell(largest.Count, Loc.Format("film.took", year, winner, largest.Count, loser));
        var touched = new List<int>(before.Keys);
        touched.Sort();
        foreach (var owner in touched)
        {
            if (owner == 0) continue;
            int was = before[owner], now = land.GetValueOrDefault(owner);
            if (now <= 0) land.Remove(owner);
            if (was > 0 && now <= 0 && Name(owner) is { Length: > 0 } gone)
            {
                var heir = Heir(owner);
                Tell(was + BirthAndDeathBonus, heir.Length == 0
                    ? Loc.Format("film.gone", year, gone)
                    : Loc.Format("film.gone_to", year, gone, heir));
            }
            else if (was <= 0 && now > 0 && Name(owner) is { Length: > 0 } born)
                Tell(now + BirthAndDeathBonus, Loc.Format("film.born", year, born));
        }
        return told;

        string Name(int owner) => source.Names.GetValueOrDefault(owner, "");
        void Tell(int score, string text) { if (score >= LeastScore) told.Add(new Event(score, text)); }
        string Heir(int owner)
        {
            int heir = 0, most = 0;
            foreach (var ((from, to), count) in moved)
                if (from == owner && to != 0 && (count > most || count == most && to < heir)) (heir, most) = (to, count);
            return heir == 0 ? "" : Name(heir);
        }
    }

    /// <summary>
    /// Puts the events under the frames. A line goes up in the slot that has been readable the
    /// longest, stays <paramref name="dwell"/> frames at least and twice that at most; an
    /// event that finds both slots taken waits for one, and is dropped when its time has passed.
    /// </summary>
    private static void Pace(MapFilmShot[] shots, List<Event>[] events, int dwell)
    {
        var text = new string[NewsSlots];
        var since = new int[NewsSlots];
        for (var slot = 0; slot < NewsSlots; slot++) { text[slot] = ""; since[slot] = -dwell * 4 + slot; }
        var waiting = new List<(Event Event, int Until)>();
        for (var index = 0; index < shots.Length; index++)
        {
            foreach (var one in events[index]) waiting.Add((one, index + dwell));
            waiting.RemoveAll(one => one.Until < index);
            waiting.Sort((a, b) =>
            {
                var by = b.Event.Score.CompareTo(a.Event.Score);
                if (by == 0) by = a.Until.CompareTo(b.Until);
                return by != 0 ? by : string.CompareOrdinal(a.Event.Text, b.Event.Text);
            });
            for (var slot = 0; slot < NewsSlots; slot++)
                if (text[slot].Length > 0 && index - since[slot] >= dwell * 2) text[slot] = "";
            while (waiting.Count > 0)
            {
                var oldest = 0;
                for (var slot = 1; slot < NewsSlots; slot++) if (since[slot] < since[oldest]) oldest = slot;
                if (index - since[oldest] < dwell) break;
                text[oldest] = waiting[0].Event.Text;
                since[oldest] = index;
                waiting.RemoveAt(0);
            }
            shots[index].News = (string[])text.Clone();
        }
    }

    /// <summary>The chapter a year belongs to stands over the events; a year in none has no heading.</summary>
    private static void Captions(MapFilmSource source, MapFilmShot[] shots)
    {
        foreach (var chapter in source.Chapters)
        {
            var lines = new List<string>(ChapterLines);
            foreach (var line in chapter.Lines)
                if (line.Length > 0 && lines.Count < ChapterLines) lines.Add(line);
            foreach (var shot in shots)
            {
                // The closing year is the next chapter's first, when there is a next one.
                if (shot.Year < chapter.FromYear || shot.Year > chapter.ToYear) continue;
                shot.Heading = chapter.Title;
                shot.Lines = lines.ToArray();
            }
        }
    }
}
