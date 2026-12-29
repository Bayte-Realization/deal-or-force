// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

// Captions are a property of the saved moment. Never look up a tag in the
// current campaign: another world can have assigned it to a different nation.
public sealed partial class SaveMetadata
{
    // Null means that the writer predates the distinction between typed and
    // suggested names. False means a player explicitly chose the exact text.
    public bool? AutomaticTitle { get; set; }
    public int? GameHour { get; set; }
    public bool Observer { get; set; }

    [JsonIgnore] public string ArchiveTitle { get; private set; }
    [JsonIgnore] public string ArchiveSubject { get; private set; }
    [JsonIgnore] public bool RefreshOnOverwrite { get; private set; }

    [JsonIgnore] public string ArchiveDate => GameHour is >= 0 and < 24
        ? $"{DisplayDate}, {GameHour.Value:00}:00" : DisplayDate;

    private string LegacyNameDate => global::DealOrForce.Simulation.GameDate.LegacyStored(GameDate);

    internal static string Suggest(Campaign campaign, bool world, bool forHeader = false)
    {
        var player = world ? null : campaign.Player;
        var date = forHeader ? campaign.Date.HeaderDate() : campaign.Date.Display(withTime: true);
        return Caption(player?.DisplayName, campaign.ObserverMode, date);
    }

    private static string Caption(string name, bool observing, string date)
    {
        var subject = string.IsNullOrEmpty(name) ? Loc.Get("obs.ui.save.world_name") :
            observing ? Loc.Format("save.archive.observing", name) : name;
        return subject + " · " + date;
    }

    internal static void PrepareArchive(IReadOnlyList<SaveMetadata> rows)
    {
        foreach (var row in rows) row.PrepareCaption();
        // Number collisions from oldest to newest, before filtering or
        // highlighting a recovery file, without changing titles on disk.
        foreach (var group in rows.GroupBy(row => row.ArchiveTitle, StringComparer.OrdinalIgnoreCase))
        {
            var count = group.Count();
            if (count < 2) continue;
            var index = count;
            foreach (var row in group) row.ArchiveTitle = $"{index--}/{count}  ·  {row.ArchiveTitle}";
        }
    }

    private void PrepareCaption()
    {
        var subject = Loc.Get(NationName ?? "");
        var generated = AutomaticTitle == true;
        if (AutomaticTitle is null && TryLegacySubject(out var prefix, out var savedDate))
        {
            if (prefix == NationName || prefix == subject) generated = true;
            // Same founding name under two forms of government. Treat it as
            // a suggestion only when the old date also matches the snapshot.
            else if ((savedDate == GameDate || savedDate == LegacyNameDate) &&
                     !string.IsNullOrEmpty(subject) &&
                     NationNaming.WithoutFormOfState(prefix) == NationNaming.WithoutFormOfState(subject))
            {
                subject = prefix;
                generated = true;
            }
        }
        var observing = Observer || Slot == SaveSystem.ObserverAutoSlot;
        ArchiveSubject = observing && string.IsNullOrEmpty(NationTag) ? Loc.Get("obs.ui.save.world_name") : subject;
        var kind = Slot switch
        {
            SaveSystem.AutoSlot or SaveSystem.ObserverAutoSlot => Loc.Get("AUTOSAVE"),
            SaveSystem.QuickSlot => Loc.Get("QUICKSAVE"),
            SaveSystem.SuspendSlot => Loc.Get("LAST SESSION"),
            _ => ""
        };
        RefreshOnOverwrite = generated || kind.Length > 0;
        var title = string.IsNullOrWhiteSpace(DisplayName) ? Slot : DisplayName;
        if (generated) title = Caption(ArchiveSubject, observing && !string.IsNullOrEmpty(NationTag), ArchiveDate);
        if (kind.Length > 0)
        {
            title = kind;
            if (observing) title += " · " + (string.IsNullOrEmpty(NationTag)
                ? Loc.Get("obs.ui.save.world_name") : Loc.Format("save.archive.observing", subject));
        }
        ArchiveTitle = title;
    }

    private string GeneratedCaption() => Caption(string.IsNullOrEmpty(NationTag) && Observer
        ? "" : Loc.Get(NationName ?? ""), Observer, ArchiveDate);

    // Repair only the game's old timestamped slots with a 'country · date'
    // heading. A custom name or a file imported under another name stays literal.
    private bool TryLegacySubject(out string prefix, out string date)
    {
        prefix = date = "";
        if (string.IsNullOrEmpty(DisplayName) || string.IsNullOrEmpty(GameDate) ||
            string.IsNullOrEmpty(Slot) || !TimestampedSlot(Slot) && Slot != SaveSystem.ObserverAutoSlot)
            return false;
        int split = DisplayName.LastIndexOf(" · ", StringComparison.Ordinal);
        if (split <= 0) return false;
        prefix = DisplayName[..split];
        date = DisplayName[(split + 3)..];
        if (date.Length >= 7 && date[^7..^5] == ", " &&
            TimeOnly.TryParseExact(date[^5..], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            date = date[..^7];
        return global::DealOrForce.Simulation.GameDate.IsArchiveDate(date);
    }

    private static bool TimestampedSlot(string slot) =>
        slot.StartsWith("campaign_", StringComparison.Ordinal) &&
        DateTime.TryParseExact(slot.AsSpan(9), slot.Length == 24 ? "yyyyMMdd_HHmmss" : "yyyyMMdd_HHmmss_fff",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
