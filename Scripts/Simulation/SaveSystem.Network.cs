// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using CommunityToolkit.HighPerformance;
using CommunityToolkit.HighPerformance.Buffers;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    /// <summary>Compact authoritative snapshot used for joining and resynchronising LAN peers.</summary>
    public static byte[] ExportNetworkSnapshot(Campaign campaign, string modFingerprint)
    {
        campaign?.FinishStep();
        if (campaign?.Player is null || campaign.ProvinceMap is null || campaign.ProvinceController is null ||
            campaign.ProvinceOccupation is null) return Array.Empty<byte>();
        var payload = CampaignSave.Capture(campaign, modFingerprint ?? "");
        payload.DeferredDecisions = null;
        WorldChronicle.OmitPrivatePorts(payload.ChronicleHandovers);
        if (campaign.Batches.Serial > 0) payload.NetworkBatches = campaign.Batches;
        SaveStringTable.Use(payload.StringTable);

        using var jsonBuffer = new ArrayPoolBufferWriter<byte>(DefaultIoBufferBytes);
        var writerOptions = new JsonWriterOptions
        {
            Encoder = JsonOptions.Encoder,
            MaxDepth = JsonOptions.MaxDepth
        };
        using (var writer = new Utf8JsonWriter(jsonBuffer, writerOptions))
            JsonSerializer.Serialize(writer, payload, JsonOptions);

        using var compressedBuffer = new ArrayPoolBufferWriter<byte>(Math.Max(ScanIoBufferBytes, jsonBuffer.WrittenCount / 4));
        using (var gzip = new GZipStream(compressedBuffer.AsStream(), CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(jsonBuffer.WrittenSpan);
        return compressedBuffer.WrittenSpan.ToArray();
    }

    public static SaveLoadResult ImportNetworkSnapshot(byte[] compressed, string activeModFingerprint)
    {
        if (compressed is null || compressed.Length == 0)
            return new(null, null, Loc.Get("save.load.empty_host"));
        try
        {
            var payload = ReadHostWorld(compressed);
            var map = PrepareMap(payload, null, 0);
            using var catalogs = new ScenarioCatalogScope();
            MapCatalog.RequireActiveMap(map);
            var campaign = payload.Restore();
            if (payload.NetworkBatches is not null) campaign.Batches = payload.NetworkBatches;
            ScenarioWorldBuilder.ReapplyDemography(campaign);
            var warning = SameMods(payload, activeModFingerprint) ? "" : Loc.Get("save.load.host_mods");
            catalogs.Commit();
            return new(campaign, null, warning);
        }
        catch (Exception exception)
        {
            return new(null, null, Loc.Format("save.load.host_error", exception.Message));
        }
    }

    private static CampaignSave ReadHostWorld(byte[] stored)
    {
        // The table normally comes first. Inflate just enough to read it, then
        // stream into the serializer. The packet belongs to the caller throughout.
        using (var scan = HostStream(stored))
            SaveStringTable.Use(SaveStringTableScanner.Read(scan));
        using var source = HostStream(stored);
        return JsonSerializer.Deserialize<CampaignSave>(source, JsonOptions);
    }

    private static Stream HostStream(byte[] stored)
    {
        var input = new MemoryStream(stored, writable: false);
        if (stored.AsSpan().StartsWith("BDF2"u8))
        {
            input.Position = 4;
            return new BrotliStream(input, CompressionMode.Decompress);
        }
        if (stored is [GzipMagic0, GzipMagic1, ..])
            return new GZipStream(input, CompressionMode.Decompress);
        return input;
    }
}
