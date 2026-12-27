// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    // One priority order for the archive, loading and the previous-version tab.
    // The usual .dofsave wins a timestamp tie. A backup is never a Continue target.
    private static readonly string[] SlotSuffixes =
        { Extension, PreviousExtension, LegacyExtension, LegacyJsonExtension, Extension + ".json", PreviousExtension + ".json" };

    private readonly record struct SlotFile(string Path, string Slot, int Priority, DateTime WriteUtc)
    {
        public bool NewerThan(SlotFile other) =>
            WriteUtc != other.WriteUtc ? WriteUtc > other.WriteUtc :
            Priority != other.Priority ? Priority < other.Priority :
            string.CompareOrdinal(Path, other.Path) < 0;
    }

    public static IReadOnlyList<SaveMetadata> List(string root) => Archive(root, previous: false);
    public static IReadOnlyList<SaveMetadata> ListPrevious(string root) => Archive(root, previous: true);

    // A recovery hint must belong to this exact slot. Never offer an unrelated
    // import whose display name happens to normalise to the same spelling.
    public static SaveMetadata PreviousCard(string root, string slot)
    {
        if (string.IsNullOrEmpty(slot)) return null;
        try
        {
            return LatestFiles(root, previous: true).TryGetValue(slot, out var file)
                ? ReadSlotCard(root, file, previous: true) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static IReadOnlyList<SaveMetadata> Archive(string root, bool previous)
    {
        var entries = new List<SaveMetadata>();
        foreach (var file in LatestFiles(root, previous).Values)
        {
            var metadata = ReadSlotCard(root, file, previous);
            if (metadata is not null) entries.Add(metadata);
        }
        var ordered = entries.OrderByDescending(s => s.SavedUtc).ThenBy(s => s.Slot, StringComparer.Ordinal).ToArray();
        SaveMetadata.PrepareArchive(ordered);
        return ordered;
    }

    private static SaveMetadata ReadSlotCard(string root, SlotFile file, bool previous)
    {
        try
        {
            var metadata = ReadEmbeddedMetadata(file.Path);
            if (metadata is null && !previous) metadata = SidecarCard(root, file);
            if (metadata is null) return null;
            metadata.Slot = file.Slot;
            metadata.CanOverwrite = !previous && file.Priority == 0 &&
                file.Slot.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') &&
                file.Slot.Equals(file.Slot.ToLowerInvariant(), StringComparison.Ordinal);
            metadata.MapId = MapCatalog.ResolveSaveMapId(metadata.MapId, metadata.ProvinceCount);
            return metadata;
        }
        // One unreadable or concurrently rotated file must not hide the rest of the archive.
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static SaveMetadata SidecarCard(string root, SlotFile slot)
    {
        var header = ReadMetadata(root, slot.Slot);
        if (header is null) return null;
        using var file = new FileStream(slot.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64);
        header.CompressedBytes = file.Length;
        header.FormatLabel = DetectContainerFormat(file);
        return header;
    }

    public static bool Delete(string root, string slot)
    {
        // Only a named archive entry can be deleted. In particular a missing
        // imported name such as "Azores 1" must never resolve to "azores1".
        if (!LatestFiles(root, previous: false).TryGetValue(slot ?? "", out var selected)) return false;
        File.Delete(selected.Path);
        if (LatestFiles(root, previous: true).TryGetValue(selected.Slot, out var previous))
            File.Delete(previous.Path);
        File.Delete(MetaPath(root, selected.Slot));
        return true;
    }

    public static string SlotFromPath(string path)
    {
        var name = Path.GetFileName(path);
        return TrySlot(name, out var slot, out _) ? slot : Path.GetFileNameWithoutExtension(name);
    }

    private static bool TrySlot(string name, out string slot, out int priority)
    {
        for (priority = 0; priority < SlotSuffixes.Length; priority++)
        {
            var ending = SlotSuffixes[priority];
            if (!name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) continue;
            slot = name[..^ending.Length];
            return !string.IsNullOrWhiteSpace(slot);
        }
        slot = "";
        return false;
    }

    private static Dictionary<string, SlotFile> LatestFiles(string root, bool previous)
    {
        var slots = new Dictionary<string, SlotFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in SlotFiles(root, previous))
            if (!slots.TryGetValue(file.Slot, out var existing) || file.NewerThan(existing))
                slots[file.Slot] = file;
        return slots;
    }

    private static IEnumerable<SlotFile> SlotFiles(string root, bool previous)
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var info in new DirectoryInfo(root).EnumerateFiles())
        {
            var name = info.Name;
            if (previous != name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
            if (previous) name = name[..^4];
            if (TrySlot(name, out var slot, out int priority))
                yield return new(info.FullName, slot, priority, info.LastWriteTimeUtc);
        }
    }

    private static bool FindSlot(string root, string slot, bool previous, out SlotFile file)
    {
        var slots = LatestFiles(root, previous);
        if (slots.TryGetValue(slot ?? "", out file)) return true;
        return slots.TryGetValue(SafeSlot(slot), out file);
    }
}
