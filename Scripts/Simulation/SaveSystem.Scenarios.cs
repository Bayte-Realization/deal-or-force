// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.HighPerformance.Buffers;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    /// <summary>Independent, readable scenario; no contemporary bootstrap is used on import.</summary>
    public static string ExportScenarioJson(Campaign campaign, string scenarioId)
    {
        if (campaign.ProvinceMap is null) throw new InvalidOperationException("Wait for the map to finish loading.");
        var payload = CampaignSave.Capture(campaign, "");
        EncodeUndeployedArmies(payload);
        SaveStringTable.Use(payload.StringTable);
        payload.ScenarioId = scenarioId;
        // A scenario names the country it opens on; one exported from a world nobody is looking at opens on the first.
        if (payload.PlayerId < 0) payload.PlayerId = 0;
        payload.ScenarioRules = DefinesLayers.ForSave(campaign);
        payload.IsPaused = true;
        payload.History.Clear();
        payload.Chronicle.Clear();
        payload.ChronicleHandovers = null;
        payload.DeferredDecisions = null;
        payload.Chapters = null;
        payload.MapTimeline = null;
        payload.ScenarioTerritories = ScenarioTerritoriesForExport(campaign, payload.ProvinceOwner);
        var interned = SaveStringTable.InternIds;
        SaveStringTable.InternIds = false;
        try { return JsonSerializer.Serialize(payload, ScenarioOptions); }
        finally { SaveStringTable.InternIds = interned; }
    }

    // A unit with neither a province nor a region is undeployed. Scenario files use
    // province 0 for that case. Capture owns the list but shares its rows with the game.
    private static void EncodeUndeployedArmies(CampaignSave payload)
    {
        for (int i = 0; i < payload.Armies.Count; i++)
        {
            if (payload.Armies[i] is not { ProvinceId: -1, StateMapIndex: -1 } army) continue;
            var row = (Army)SaveSnapshotCloner.CloneObject(army);
            row.ProvinceId = 0;
            payload.Armies[i] = row;
        }
    }

    public static Campaign ImportScenarioJson(string json, string scenarioId, int expectedProvinceCount = 0,
        int? seedOverride = null) =>
        StartScenario(ReadScenario(json, scenarioId, expectedProvinceCount, seedOverride));

    // A playable file on its original map is already UTF-8. Avoid a full UTF-16
    // string followed by another complete UTF-8 copy on a phone.
    internal static Campaign ImportScenarioFile(string path, string scenarioId, int expectedProvinceCount, int seed)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            DefaultIoBufferBytes, FileOptions.SequentialScan);
        int first = file.ReadByte();
        file.Position = 0;
        if (first is 0 or 0xff or 0xfe)
        {
            // File.ReadAllText also accepted Unicode files saved with a UTF-16 or UTF-32 BOM.
            using var text = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return ImportScenarioJson(text.ReadToEnd(), scenarioId, expectedProvinceCount, seed);
        }
        SaveStringTable.Use(SaveStringTableScanner.Read(file));
        file.Position = 0;
        var payload = JsonSerializer.Deserialize<CampaignSave>(file, JsonOptions);
        return StartScenario(PrepareScenario(payload, scenarioId, expectedProvinceCount, seed));
    }

    private static Campaign StartScenario(CampaignSave payload)
    {
        using var catalogs = new ScenarioCatalogScope();
        var campaign = payload.Restore();
        ScenarioWorldBuilder.ReapplyDemography(campaign);
        catalogs.Commit();
        return campaign;
    }

    // Only a real launch publishes the scenario's identities. These paths can
    // also run next to the campaign the author is currently playing.
    internal static Campaign PreviewScenarioJson(string json, string scenarioId, int expectedProvinceCount = 0) =>
        Preview(ReadScenario(json, scenarioId, expectedProvinceCount, null));

    // Keep an author's extra JSON properties while carrying the same province
    // cuts into the editable document that were validated for the preview.
    internal static JsonObject ReadDraftWorld(string json, string id, int expected)
    {
        var payload = ReadScenario(json, id, expected, null);
        var world = JsonNode.Parse(json, documentOptions: GameDataLoader.ForgivingJson).AsObject();
        if (world["ProvinceCount"]?.GetValue<int>() != payload.ProvinceCount) CopyProvinceCuts(payload, world);
        Preview(payload);
        return world;
    }

    private static void CopyProvinceCuts(CampaignSave payload, JsonObject world)
    {
        world["ProvinceCount"] = payload.ProvinceCount;
        world["ProvinceOwner"] = JsonSerializer.SerializeToNode(payload.ProvinceOwner);
        world["ProvinceState"] = JsonSerializer.SerializeToNode(payload.ProvinceState);
        world["ProvinceController"] = JsonSerializer.SerializeToNode(payload.ProvinceController);
        world["ProvinceOccupation"] = JsonSerializer.SerializeToNode(payload.ProvinceOccupation);
        world["ScenarioTerritories"] = JsonSerializer.SerializeToNode(payload.ScenarioTerritories);
        for (int i = 0; i < payload.Wars.Count; i++)
            world["Wars"][i]["OriginalController"] = JsonSerializer.SerializeToNode(payload.Wars[i].OriginalController);
    }

    private static Campaign Preview(CampaignSave payload)
    {
        using var catalogs = new ScenarioCatalogScope(declarePeoples: false);
        return payload.Restore(declarePeoples: false);
    }

    internal static Campaign PreviewDraft(JsonObject world, string id, int provinces, bool export, out string json)
    {
        using var buffer = new ArrayPoolBufferWriter<byte>(DefaultIoBufferBytes);
        using (var writer = new Utf8JsonWriter(buffer)) world.WriteTo(writer);
        var payload = ReadScenarioBytes(buffer.WrittenSpan, id, provinces, null);
        json = export ? Encoding.UTF8.GetString(buffer.WrittenSpan) : null;
        return Preview(payload);
    }

    private static CampaignSave ReadScenario(string json, string scenarioId, int expectedProvinceCount, int? seedOverride)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Empty scenario.");
        var rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(json));
        try
        {
            var length = Encoding.UTF8.GetBytes(json, rented);
            return ReadScenarioBytes(rented.AsSpan(0, length), scenarioId, expectedProvinceCount, seedOverride);
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private static CampaignSave ReadScenarioBytes(ReadOnlySpan<byte> bytes, string id, int provinces, int? seed)
    {
        var json = StripUtf8Bom(bytes);
        SaveStringTable.Use(SaveStringTableScanner.Read(json));
        return PrepareScenario(JsonSerializer.Deserialize<CampaignSave>(json, JsonOptions), id, provinces, seed);
    }

    private static CampaignSave PrepareScenario(CampaignSave payload, string id, int provinces, int? seed)
    {
        if (payload is null) throw new InvalidDataException("Empty scenario.");
        CarryOverCuts(payload, provinces);
        ValidateScenarioPayload(payload, provinces);
        ApplyScenarioSeedOverride(payload, seed);
        payload.ScenarioId = id;
        payload.IsPaused = true;
        return payload;
    }

    private static void ApplyScenarioSeedOverride(CampaignSave payload, int? seedOverride)
    {
        if (!seedOverride.HasValue) return;
        if (seedOverride.Value <= 0) throw new InvalidDataException("Scenario seed must be positive.");
        payload.Seed = seedOverride.Value;
        payload.RandomState = new SimRandom(seedOverride.Value).State;
    }
}
