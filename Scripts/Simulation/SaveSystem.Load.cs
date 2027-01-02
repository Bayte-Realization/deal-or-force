// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    public static SaveLoadResult Load(string root, string slot, string activeModFingerprint, int activeProvinceCount = 0) =>
        LoadVersion(root, slot, activeModFingerprint, activeProvinceCount, previous: false);

    public static SaveLoadResult LoadPrevious(string root, string slot, string activeModFingerprint, int activeProvinceCount = 0) =>
        LoadVersion(root, slot, activeModFingerprint, activeProvinceCount, previous: true);

    private static SaveLoadResult LoadVersion(string root, string slot, string activeModFingerprint, int activeProvinceCount, bool previous)
    {
        SaveMetadata metadata = null;
        try
        {
            if (!FindSlot(root, slot, previous, out var selected))
                return new(null, null, Loc.Get(previous ? "save.archive.gone" : "save.load.empty_slot"));
            using var file = new FileStream(selected.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                DefaultIoBufferBytes, FileOptions.SequentialScan);
            var storedLength = file.Length;
            if (!previous) metadata = ReadMetadata(root, selected.Slot);
            var format = DetectContainerFormat(file);
            var payload = ReadSlot(file, metadata, format);
            var map = PrepareMap(payload, metadata, activeProvinceCount);
            metadata = payload.EmbeddedMetadata ?? metadata;
            if (metadata is not null)
            {
                metadata.Slot = selected.Slot;
                metadata.MapId = map;
                metadata.CompressedBytes = storedLength;
                metadata.FormatLabel = format;
            }

            ShareLoadedNationKeys(payload.Nations);
            using var catalogs = new ScenarioCatalogScope();
            MapCatalog.RequireActiveMap(map);
            var samePackages = SameMods(payload, activeModFingerprint);
            var campaign = RestoreFromDisk(payload, samePackages);
            var warning = samePackages ? "" : Loc.Get("save.load.different_mods");
            catalogs.Commit();
            return new(campaign, metadata, warning);
        }
        catch (Exception exception)
        {
            return new(null, metadata, Loc.Format("save.load.error", exception.Message));
        }
    }

    private static CampaignSave ReadSlot(FileStream file, SaveMetadata metadata, string format)
    {
        using var rows = new SaveRowStrings();
        if (format == "DOF3") return ReadBinary(file, reserveHistory: true);
        if (format == "GZIP" && !string.IsNullOrEmpty(metadata?.Checksum))
            VerifySidecar(file, metadata.Checksum);

        var scan = OpenPayloadStream(file, format, leaveOpen: true);
        try { SaveStringTable.Use(SaveStringTableScanner.Read(scan)); }
        finally { if (!ReferenceEquals(scan, file)) scan.Dispose(); }
        file.Position = 0;
        using var source = OpenPayloadStream(file, format, leaveOpen: true);
        return JsonSerializer.Deserialize<CampaignSave>(source, JsonOptions);
    }

    private static void VerifySidecar(FileStream file, string expected)
    {
        var checksum = Convert.ToHexString(SHA256.HashData(file));
        file.Position = 0;
        // A self-contained newer save can sit beside a stale legacy sidecar.
        if (!string.Equals(expected, checksum, StringComparison.OrdinalIgnoreCase) && ReadEmbeddedMetadata(file.Name) is null)
            throw new InvalidDataException(Loc.Get("save.load.checksum"));
    }

    private static Campaign RestoreFromDisk(CampaignSave payload, bool samePackages)
    {
        // Keep the saved score and reasons. The map and diplomacy panels ask
        // Explain for the pair they show, after migrations and in the current language.
        var campaign = payload.RestoreDiskPayload();
        ScenarioWorldBuilder.ReapplyDemography(campaign);
        SecessionColours.MigrateLegacy(campaign);
        NationNaming.MigrateSaved(campaign, payload.GameVersion);
        if (samePackages && payload.ScenarioRules is not null)
            HistoricalServiceFees.Restore(campaign, payload.ModFingerprint);
        WorldResourceMigration.Apply(campaign);
        foreach (var n in campaign.Nations) TacticalDoctrines.EnsureShelves(n);
        campaign.RequestDiskMigrations(payload.GameVersion);
        // Movement status is reconciled when the saved province owners
        // have been applied. This early pass only repairs non-movements.
        var returned = MovementFall.ReturnTheLanded(campaign);
        if (returned > 0) DiagnosticLogs.Write("simulation", $"SAVE_REPAIR fallen_with_ground={returned}");
        Factions.SettleDefenselessRebelRemnants(campaign);
        ScenarioWorldBuilder.ReapplyDemography(campaign);
        return campaign;
    }

    // A fresh JSON dictionary owns a separate copy of each key. Share the country's
    // immutable key across observers before the campaign can see these dictionaries.
    // Keep the dictionaries, comparers, insertion order and PublicImage objects.
    internal static void ShareLoadedNationKeys(List<Nation> nations)
    {
        if (nations is null || nations.Count == 0) return;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nation in nations)
            if (!string.IsNullOrWhiteSpace(nation?.Tag)) keys.Add(SocialMemory.NationKey(nation));

        var rows = new List<KeyValuePair<string, PublicImage>>();
        foreach (var nation in nations)
        {
            if (nation?.PublicImages is not { Count: > 0 } images) continue;
            if (!ReferenceEquals(images.Comparer, StringComparer.Ordinal) &&
                !ReferenceEquals(images.Comparer, EqualityComparer<string>.Default)) continue;
            RebuildLoadedImages(images, keys, rows);
        }
    }

    private static void RebuildLoadedImages(Dictionary<string, PublicImage> images, HashSet<string> keys,
        List<KeyValuePair<string, PublicImage>> rows)
    {
        rows.Clear();
        var changed = false;
        foreach (var pair in images)
        {
            if (keys.TryGetValue(pair.Key, out var key) && !ReferenceEquals(key, pair.Key))
            {
                rows.Add(new(key, pair.Value));
                changed = true;
            }
            else rows.Add(pair);
        }
        if (!changed) return;

        // JSON grows each audience independently. Resize only tables with substantial
        // slack while empty, leaving room for new stories during the next reviews.
        images.Clear();
        if (images.Capacity - rows.Count > Math.Max(32, rows.Count / 4))
            images.TrimExcess(rows.Count + Math.Max(8, rows.Count / 32));
        foreach (var row in rows) images.Add(row.Key, row.Value);
    }
}
