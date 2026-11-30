using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// The chronicle's chapters and the map timeline over a long run: each chapter as a reader meets
/// it, and what the timeline weighs - in memory, in a save as written, and in a save compressed -
/// every time a chapter closes and at the end. Then the world is saved to disk and loaded, and
/// both must come back as written. It fails on that, and on a simulation fault; the rest is
/// measurement.
/// </summary>
internal static class ChapterReport
{
    private static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };

    [SimBenchReport("--chapters", SimBenchPhase.PostOpening, Order = 396,
        Description = "Tick N years; print each closed chapter and the size of the map timeline")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        var years = ctx.IntArg("--chapters", 100);
        // "--chapter-years N": close a chapter every N years instead of the 25 the game ships with.
        var every = ctx.IntArg("--chapter-years", 0);
        if (every > 0) campaign.Defines.ChapterYears = every;
        campaign.IsPaused = false;
        var language = Loc.Language;
        Loc.Language = "english";
        var clock = Stopwatch.StartNew();
        try
        {
            var until = campaign.Date.Year + years;
            var closed = 0;
            var year = campaign.Date.Year;
            Console.WriteLine($"CHAPTERS run of {years} year(s) from {campaign.Date}, a chapter every {campaign.Defines.ChapterYears} year(s), " +
                              $"a map frame every {campaign.Defines.MapTimelineYears} year(s); {campaign.ProvinceMap?.ProvinceCount ?? 0:N0} provinces");
            while (campaign.Date.Year < until)
            {
                var day = campaign.ElapsedDays;
                campaign.TickDay();
                if (!string.IsNullOrEmpty(campaign.SimulationFault) || campaign.ElapsedDays != day + 1)
                {
                    Console.WriteLine($"CHAPTERS FAIL on day {day}: {campaign.SimulationFault}");
                    return 1;
                }
                if (campaign.Date.Year != year)
                {
                    year = campaign.Date.Year;
                    if (year % 5 == 0)
                        Console.WriteLine($"CHAPTERS year {year}: day {campaign.ElapsedDays}, {clock.Elapsed.TotalMinutes:0.0} min, " +
                                          $"fingerprint {CampaignFingerprint.Of(campaign):X16}, timeline frames {campaign.MapTimeline.FrameCount}, " +
                                          $"changes {campaign.MapTimeline.Changes:N0}, frame bytes {campaign.MapTimeline.FrameBytes:N0}");
                }
                var chapters = campaign.Chronicle.Chapters;
                if (chapters.Count == closed) continue;
                closed = chapters.Count;
                var text = CampaignChronicle.Describe(campaign, chapters[^1]);
                Console.WriteLine();
                Console.WriteLine("CHAPTER " + text.Title);
                Console.WriteLine("  " + text.Lead);
                foreach (var line in text.Lines) Console.WriteLine("  " + line);
                Weigh(campaign, "after " + text.Title);
                Console.WriteLine();
            }
            Weigh(campaign, $"after {years} year(s)");
            return Saved(campaign);
        }
        finally { Loc.Language = language; }
    }

    private static void Weigh(Campaign campaign, string when)
    {
        var timeline = campaign.MapTimeline;
        var blob = timeline.Export() ?? Array.Empty<byte>();
        // A save is JSON: the timeline goes into it as base64, and the file is then compressed.
        var text = Encoding.UTF8.GetBytes(Convert.ToBase64String(blob));
        var (first, last) = timeline.Years;
        Console.WriteLine($"TIMELINE {when}: years {first}-{last}, frames {timeline.FrameCount:N0}, province changes {timeline.Changes:N0}, " +
                          $"frame bytes {timeline.FrameBytes:N0}, in memory {timeline.MemoryBytes:N0} B, " +
                          $"in the save {text.Length:N0} B as written, {Packed(text, brotli: true):N0} B brotli, {Packed(text, brotli: false):N0} B gzip");
        var book = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(campaign.Chronicle.ExportChapters(), Fields));
        Console.WriteLine($"CHAPTER BOOK {when}: closed {campaign.Chronicle.Chapters.Count}, in the save about {book.Length:N0} B as written, " +
                          $"{Packed(book, brotli: true):N0} B brotli");
    }

    /// <summary>
    /// The world saved to disk the way the game saves it and loaded again: the chapters and the
    /// timeline must come back as they were written. Then the loaded world is saved again without
    /// the timeline, and again without the chapters, and the differences between the files are
    /// what each costs in a real save.
    /// </summary>
    private static int Saved(Campaign campaign)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-chapters-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            SaveSystem.Save(folder, "with", campaign, "bench");
            var with = Size(folder);
            var back = SaveSystem.Load(folder, "with", "bench");
            if (back.Campaign is null) { Console.WriteLine("CHAPTERS SAVE FAIL: reload failed: " + back.Warning); return 1; }
            var book = JsonSerializer.Serialize(campaign.Chronicle.ExportChapters(), Fields) ==
                       JsonSerializer.Serialize(back.Campaign.Chronicle.ExportChapters(), Fields);
            var map = (campaign.MapTimeline.Export() ?? Array.Empty<byte>()).AsSpan()
                .SequenceEqual(back.Campaign.MapTimeline.Export() ?? Array.Empty<byte>());
            back.Campaign.AttachProvinceTopology(campaign.ProvinceMap.CloneForOverrides());
            back.Campaign.MapTimeline.Restore(null);
            var noMap = Path.Combine(folder, "plain");
            Directory.CreateDirectory(noMap);
            SaveSystem.Save(noMap, "without", back.Campaign, "bench");
            var withoutMap = Size(noMap);
            back.Campaign.Chronicle.RestoreChapters(null);
            Directory.Delete(noMap, true);
            Directory.CreateDirectory(noMap);
            SaveSystem.Save(noMap, "without", back.Campaign, "bench");
            var without = Size(noMap);
            Console.WriteLine($"CHAPTERS SAVE: file {with:N0} B; without the timeline {withoutMap:N0} B (the timeline costs {with - withoutMap:N0} B); " +
                              $"without the chapters as well {without:N0} B (the chapters cost {withoutMap - without:N0} B)");
            // Whether the world itself survives a save is the default bench's question (a snapshot
            // carries the whole world); neither the chapters nor the timeline is in the fingerprint.
            Console.WriteLine($"CHAPTERS SAVE: chapters {(book ? "SAME" : "DIFFERENT")}, timeline {(map ? "SAME" : "DIFFERENT")} after a load");
            return book && map ? 0 : 1;
        }
        finally { Directory.Delete(folder, true); }
    }

    private static long Size(string folder)
    {
        long bytes = 0;
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly)) bytes += new FileInfo(file).Length;
        return bytes;
    }

    private static long Packed(byte[] data, bool brotli)
    {
        using var packed = new MemoryStream();
        using (Stream stream = brotli
                   ? new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true)
                   : new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            stream.Write(data, 0, data.Length);
        return packed.Length;
    }
}
