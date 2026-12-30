// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DealOrForce.Launcher;

internal readonly record struct GameExit(int ProcessId, DateTime StartedUtc, DateTime EndedUtc, int Code)
{
    internal string CodeText => FormattableString.Invariant($"{Code}  (0x{unchecked((uint)Code):X8})");
    internal bool Unexpected => Code != 0;
}

internal enum RecordKind { Error, Fatal, Envelope }

// No raw log messages, command arguments, exception text or paths leave the reader.
internal sealed record CrashEvidence(DateTime TimeUtc, int? Day, RecordKind Kind)
{
    internal bool MemoryFault { get; init; }
    internal bool Instance { get; init; }
}

internal static class CrashLog
{
    private const int Limit = 65536;
    private const string MemoryType = "System.OutOfMemoryException";

    internal static CrashEvidence? Read(GameExit run, string logs)
    {
        if (!run.Unexpected) return null;
        var folder = new DirectoryInfo(logs);
        var instance = new DirectoryInfo(Path.Combine(folder.FullName, "instance-" + run.ProcessId.ToString(CultureInfo.InvariantCulture)));
        return Session(run, instance) is { } own ? own with { Instance = true } : Session(run, folder);
    }

    private static CrashEvidence? Session(GameExit run, DirectoryInfo folder)
    {
        if (!Matches(run, folder)) return null;
        var last = LastError(run, folder);
        var envelope = Envelope(run, folder);
        // The per-session writer rotates these files at launch. Reject a
        // directory taken over by another process during the read.
        if (!Matches(run, folder)) return null;
        return Latest(envelope, last);
    }

    private enum Part { Header = 4096, Errors = Limit }

    private static string ReadPart(DirectoryInfo folder, Part part)
    {
        try
        {
            bool tail = part == Part.Errors;
            var path = Path.Combine(folder.FullName, tail ? "errors.log" : "system.log");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            int count = (int)Math.Min(length, (int)part);
            bool cut = tail && length > count;
            if (cut) file.Position = length - count;
            var bytes = new byte[count];
            file.ReadExactly(bytes);
            var text = Encoding.UTF8.GetString(bytes);
            if (!cut) return text;
            int newline = text.IndexOf('\n');
            return newline < 0 ? "" : text[(newline + 1)..];
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    private static bool Matches(GameExit run, DirectoryInfo folder)
    {
        var header = ReadPart(folder, Part.Header);
        var first = header.Split('\n', 2)[0].TrimStart('\uFEFF');
        var marker = "SESSION_START pid=" + run.ProcessId.ToString(CultureInfo.InvariantCulture) + " ";
        return Parse(run, first, out var fields, out _) && fields[4].StartsWith(marker, StringComparison.Ordinal);
    }

    private static bool Parse(GameExit run, string line, out string[] fields, out DateTime utc)
    {
        fields = line.Split(' ', 5);
        utc = default;
        return fields.Length == 5 && fields[1].StartsWith("seq=", StringComparison.Ordinal)
            && fields[2].StartsWith("day=", StringComparison.Ordinal) && fields[3].StartsWith("thread=", StringComparison.Ordinal)
            && Timestamp(run, fields[0], out utc);
    }

    private static bool Timestamp(GameExit run, string? value, out DateTime utc) =>
        DateTime.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out utc)
        && utc.Kind == DateTimeKind.Utc && utc >= run.StartedUtc && utc <= run.EndedUtc;

    private static bool IsMemory(string? type) => type == MemoryType ||
        type?.StartsWith(MemoryType + ":", StringComparison.Ordinal) == true;

    private static CrashEvidence? LastError(GameExit run, DirectoryInfo folder)
    {
        var errors = ReadPart(folder, Part.Errors);
        CrashEvidence? last = null;
        foreach (var line in errors.Split('\n'))
        {
            if (!Parse(run, line, out var fields, out var utc)) continue;
            var entry = ErrorEntry(fields, utc);
            last = Latest(last, entry);
        }
        return last;
    }

    private static CrashEvidence ErrorEntry(string[] fields, DateTime utc)
    {
        bool fatal = fields[4].StartsWith("FATAL ", StringComparison.Ordinal);
        bool memory = fatal && IsMemory(fields[4][6..].TrimEnd('\r'));
        int? day = int.TryParse(fields[2].AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;
        return new(utc, day, fatal ? RecordKind.Fatal : RecordKind.Error) { MemoryFault = memory };
    }

    private static CrashEvidence? Latest(CrashEvidence? prior, CrashEvidence? next)
    {
        if (next == null) return prior;
        if (prior == null) return next;
        var latest = prior.TimeUtc > next.TimeUtc ? prior : next;
        return latest with { MemoryFault = prior.MemoryFault || next.MemoryFault };
    }

    private static int? CampaignDay(JsonElement item) =>
        item.TryGetProperty("elapsed_days", out var d) && d.ValueKind == JsonValueKind.Number &&
        d.TryGetInt32(out var value) && value >= 0 ? value : null;

    private static CrashEvidence? Envelope(GameExit run, DirectoryInfo folder)
    {
        try
        {
            using var file = new FileStream(Path.Combine(folder.FullName, "crash_envelope_latest.json"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            if (length is <= 0 or > Limit) return null;
            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            using var data = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var item = data.RootElement;
            if (!Timestamp(run, Text(item, "timestamp_utc"), out var utc)) return null;
            var memory = IsMemory(Text(item, "exception_type")) || IsMemory(Text(item, "exception_message"));
            return new(utc, CampaignDay(item), RecordKind.Envelope) { MemoryFault = memory };
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
