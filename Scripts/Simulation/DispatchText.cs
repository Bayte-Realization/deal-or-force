// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>A cached dispatch carries a sequence number, not a permanent choice of language.</summary>
internal static class DispatchText
{
    internal static string Present(Campaign c, NewsFeed.Line line) => Present(c, line, out _);

    internal static string Present(Campaign c, NewsFeed.Line line, out int revision)
    {
        revision = Loc.Revision;
        if (line.Sequence <= 0 || c == null) return line.Text;
        if (c.AccessGate.IsHeldByCurrentThread) return Current(c, line);
        if (!c.TryEnterRead(0, requestWindowOnMiss: false))
        {
            revision = -1;
            return line.Text;
        }
        try { return Current(c, line); }
        finally { c.ExitRead(); }
    }

    private static string Current(Campaign c, NewsFeed.Line line)
    {
        var entry = Find(c, line);
        if (entry == null) return line.Text;
        var recipient = c.ObserverMode ? null : c.Player;
        return NewsFeed.Told(recipient, entry) ? NewsFeed.TextFor(c, entry) : "";
    }

    private static ChronicleEntry Find(Campaign c, NewsFeed.Line line)
    {
        var entries = c.Chronicle.Entries;
        // The restored ring is ordered but can have gaps. An old clipping may no longer be present.
        int lower = 0, upper = entries.Count - 1;
        while (lower <= upper)
        {
            int i = lower + (upper - lower) / 2;
            var entry = entries[i];
            if (entry.Sequence == line.Sequence) return Matches(line, entry) ? entry : null;
            if (entry.Sequence < line.Sequence) lower = i + 1;
            else upper = i - 1;
        }
        // Manually composed items and dispatches older than the ring have no live record.
        return null;
    }

    private static bool Matches(NewsFeed.Line line, ChronicleEntry entry) =>
        line.Kind == entry.Kind && line.Day == entry.Day &&
        line.ActorId == entry.ActorId && line.TargetId == entry.TargetId;

    internal static string Render(string key, string actor, string target, (string Subject, string Place) detail)
    {
        var text = Loc.Format(key, actor, target, detail.Subject, detail.Place);
        if (!Missing(text, key)) return text;
        var parties = ParticipantLine(actor, target);
        var label = Loc.GetOr("chronicle.recorded", "Dispatch");
        return parties.Length == 0 ? label : label + " · " + parties;
    }

    private static bool Missing(string text, string key) =>
        string.IsNullOrWhiteSpace(text) || text == key || text.Contains('{') && Loc.Placeholders(text).Count != 0;

    private static string ParticipantLine(string actor, string target)
    {
        if (string.IsNullOrWhiteSpace(actor)) return target ?? "";
        return string.IsNullOrWhiteSpace(target) ? actor : actor + " — " + target;
    }
}
