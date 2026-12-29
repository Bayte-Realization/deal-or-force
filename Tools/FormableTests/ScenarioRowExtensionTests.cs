using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DealOrForce.Simulation;

static class ScenarioRowExtensionTests
{
    [TestSuite("--scenario-row-extensions-only", IncludeInDefaultRun = false,
        Description = "Streamed legacy rows with unknown columns, oversized extensions and truncation in scenario and save loaders.")]
    public static void Run()
    {
        Rows(new NationHistorySampleConverter(), "Day");
        Rows(new PopulationGroupConverter(), "Size");
        Rows(new PublicImageConverter(), "LastReviewDay");
        Rows(new MarketQuoteConverter(), "Price");
        Rows(new OpinionReasonConverter(), "Stacks");
        Rows(new ChronicleEntryConverter(), "Day");
        Rows(new LandBattleRoundConverter(), "Day");

        var incomplete = new Utf8JsonReader("[1,{"u8, isFinalBlock: false, state: default);
        incomplete.Read();
        try { SaveRowReader.SkipValue(ref incomplete); throw new Exception("incomplete extension accepted"); }
        catch (JsonException) { Check(incomplete.TokenType == JsonTokenType.StartArray, "incomplete nested value rejected without consuming a partial row"); }
        try { JsonSerializer.Deserialize<PopulationGroup>("[0,0,\"\",\"\",\"\",1,1,1,1,1,{}]"); throw new Exception("too many population fields accepted"); }
        catch (JsonException) { Check(true, "compact population rows still require exactly ten fields"); }

        var temp = Path.Combine(Path.GetTempPath(), "dof-streamed-rows-" + Guid.NewGuid().ToString("N"));
        var before = MapCatalog.ActiveMapId;
        using var catalogs = new ScenarioCatalogScope();
        try
        {
            Directory.CreateDirectory(temp);
            MapCatalog.SetActiveMap(MapCatalog.StandardId);
            OnDisk(temp);
        }
        finally
        {
            MapCatalog.SetActiveMap(before);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static void Rows<T>(JsonConverter<T> converter, string key)
    {
        var options = new JsonSerializerOptions { DefaultBufferSize = 512, Converters = { converter } };
        var baseline = JsonSerializer.Deserialize<T>("{\"" + key + "\":17}", options);
        var row = JsonSerializer.Serialize(baseline, options);
        var unknown = "{\"extra\":true,\"numbers\":[1,2],\"nested\":{\"note\":\"author\"},\"" + key + "\":17}";
        // A complete first row inside a non-final input block used to fail at reader.Skip().
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("[" + string.Join(',', Enumerable.Repeat(unknown, 40)) + "," + row + "]"));
        var rows = JsonSerializer.Deserialize<T[]>(stream, options);
        Check(rows.Length == 41 && rows.All(r => JsonSerializer.Serialize(r, options) == row),
            typeof(T).Name + " streamed extra primitive, array and object keep the following known field and compact row");
    }

    private static void OnDisk(string temp)
    {
        var payload = SaveSystem.CampaignSave.Capture(new Campaign(42), "");
        payload.ScenarioId = "isle";
        payload.PlayerId = 0;
        payload.MapId = MapCatalog.StandardId;
        payload.ProvinceCount = 1;
        payload.ProvinceOwner = new ushort[] { 0, 1 };
        payload.ProvinceState = new ushort[] { 0, 1 };
        payload.ProvinceController = new ushort[] { 0, 1 };
        payload.ProvinceOccupation = new float[2];
        payload.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "ICE", Name = "Ice", Population = 100 });
        payload.States.Add(new ScenarioState { Id = "ice", Name = "Ice", MapIndex = 1, NationMapIndex = 1, NationId = "ICE", Population = 100 });
        var world = SaveSystem.BlankScenarioNode(payload);
        var groups = new JsonArray(
            new JsonObject { ["note"] = "author", ["Size"] = 52 },
            new JsonObject { ["array"] = new JsonArray(1, 2, 3), ["size"] = 23 },
            new JsonObject { ["extra"] = new JsonObject { ["text"] = new string('x', 98304) }, ["Size"] = 25 });
        world["States"][0]["PopulationGroups"] = groups;
        world["trailing"] = new string('y', 262144);
        var raw = world.ToJsonString();
        var draft = new ScenarioMapDraft(raw, 1, "isle");
        var exported = draft.Export();
        Check(JsonNode.DeepEquals(groups, JsonNode.Parse(exported)["States"][0]["PopulationGroups"]),
            "the editor preserves an extension larger than the 64 KiB game buffer");
        var path = Path.Combine(temp, "rows.bdfsave.json");
        File.WriteAllText(path, exported);
        static bool Intact(Campaign c) => c.States.Single().PopulationGroups.Select(g => g.Size).SequenceEqual(new long[] { 52, 23, 25 });
        Check(Intact(SaveSystem.ImportScenarioFile(path, "isle", 1, 42)), "game scenario importer reads the editor's large document");
        var saved = SaveSystem.Load(temp, "rows", "", 1);
        Check(saved.Success && Intact(saved.Campaign), "legacy JSON slot reads the same groups " + saved.Warning);
        var cut = exported[..(exported.IndexOf(new string('x', 200), StringComparison.Ordinal) + 70000)];
        var broken = Path.Combine(temp, "broken.bdfsave.json");
        File.WriteAllText(broken, cut);
        try { SaveSystem.ImportScenarioFile(broken, "isle", 1, 42); throw new Exception("truncated scenario accepted"); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            Check(!SaveSystem.Load(temp, "broken", "", 1).Success && File.ReadAllText(path) == exported,
                "a document truncated inside the unknown object fails both reads without altering the intact slot");
        }
    }

    private static void Check(bool ok, string action)
    {
        if (!ok) throw new Exception("FAIL streamed rows " + action);
        Console.WriteLine("PASS streamed rows " + action);
    }
}
