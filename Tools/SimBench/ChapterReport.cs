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
/// every time a chapter closes and at the end. Measurement, not a check: it fails only on a
/// simulation fault.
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
            return 0;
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
