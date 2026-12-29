using System;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

static class ScenarioMapExtensionTests
{
    [TestSuite("--scenario-map-extensions-only", IncludeInDefaultRun = false,
        Description = "A crosswalk only rewrites province fields declared by the scenario format.")]
    public static void Run()
    {
        var walk = ProvinceCrosswalk.Build("from", new ushort[] { 1, 2 }, 2, "to", new ushort[] { 2, 1 }, 2);
        var source = JsonNode.Parse("""
            {
              "ProvinceCount":2, "MapId":"from", "ProvinceOwner":[0,1,1], "ProvinceState":[0,1,1],
              "ProvinceController":[0,1,1], "ProvinceOccupation":[0,0,0],
              "Nations":[{"Tag":"ICE","MapIndex":1,"CapitalProvinceId":1,"GovernmentSeatProvinceId":2}],
              "Armies":[{"ProvinceId":2,"OrderProvinceId":1,"Route":[1,2],"PlannedRoute":[2],"PostBattleWaypoints":[1]}],
              "SupportFormations":[{"ProvinceId":1,"Route":[1]}],
              "Wars":[{"AttackerFront":[2],"DefenderFront":[1],"OriginalController":{"1":5},"UnopposedProgress":{"2":0.5}}],
              "Battles":[{"ProvinceId":1}], "SeaLifts":[1], "CrossoverScars":[2], "DestroyedProvinces":[2]
            }
            """);
        var extension = JsonNode.Parse("""
            {"Route":[2,1],"Battles":["display"],"SeaLifts":[42],"PlannedRoute":[8],"OriginalController":{"note":"private"},
             "CustomProvinces":["ISL","NOR"],"CapitalProvinceId":2,"ProvinceId":1,"FromProvince":1,"AttackerFront":[20]}
            """);
        source["Author"] = extension.DeepClone();
        source["Armies"][0]["Author"] = extension.DeepClone();
        source["Nations"][0]["Author"] = new JsonArray(extension.DeepClone());
        source["Nations[].CapitalProvinceId"] = 1;
        var converted = JsonNode.Parse(ScenarioMapConversion.Convert(source.ToJsonString(), walk, out var report));
        CheckAuthorExtensions(extension, converted);
        CheckReferences(converted);
        CheckFronts(converted["Wars"][0]);
        CheckRoutes(converted, report);
    }

    private static void CheckAuthorExtensions(JsonNode extension, JsonNode converted)
    {
        Check(JsonNode.DeepEquals(extension, converted["Author"]) &&
            JsonNode.DeepEquals(extension, converted["Armies"][0]["Author"]) &&
            JsonNode.DeepEquals(extension, converted["Nations"][0]["Author"][0]) &&
            converted["Nations[].CapitalProvinceId"].GetValue<int>() == 1, "unknown root, nested and array entries stay intact");
    }

    private static void CheckReferences(JsonNode converted)
    {
        Check(converted["Nations"][0]["CapitalProvinceId"].GetValue<int>() == 2 &&
            converted["Nations"][0]["GovernmentSeatProvinceId"].GetValue<int>() == 1 &&
            converted["Armies"][0]["ProvinceId"].GetValue<int>() == 1 &&
            converted["Armies"][0]["OrderProvinceId"].GetValue<int>() == 2 &&
            converted["SupportFormations"][0]["ProvinceId"].GetValue<int>() == 2 &&
            converted["DestroyedProvinces"][0].GetValue<int>() == 1,
            "known capital, government, army, support and terrain references still move");
    }

    private static void CheckFronts(JsonNode war)
    {
        Check(war["AttackerFront"][0].GetValue<int>() == 1 && war["DefenderFront"][0].GetValue<int>() == 2 &&
            war["OriginalController"]["2"].GetValue<int>() == 5 && war["UnopposedProgress"]["1"].GetValue<float>() == .5f,
            "known fronts and integer-keyed war data still move");
    }

    private static void CheckRoutes(JsonNode converted, ScenarioMapConversion.Report report)
    {
        var cleared = new[] { "Battles", "CrossoverScars", "PlannedRoute", "PostBattleWaypoints", "Route", "SeaLifts" };
        Check(report.Cleared.SequenceEqual(cleared) && converted["SupportFormations"][0]["Route"].AsArray().Count == 0 &&
            cleared.All(k => (converted[k] ?? converted["Armies"][0][k]).AsArray().Count == 0) &&
            report.Unknown.All(k => k.Contains("Author", StringComparison.Ordinal)),
            "only actual routes and operations in progress are cleared");
    }

    private static void Check(bool value, string what)
    {
        if (!value) throw new Exception("FAIL scenario extensions " + what);
        Console.WriteLine("PASS scenario extensions " + what);
    }
}
