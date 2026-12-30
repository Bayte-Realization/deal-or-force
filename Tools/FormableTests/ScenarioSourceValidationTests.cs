// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class ScenarioSourceValidationTests
{
    private const string Id = "scenario_validation";

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS scenario source " + message);
    }

    [TestSuite("--scenario-source-validation-only", Order = 3685, IncludeInDefaultRun = true,
        Description = "Streamed worlds, legacy encodings, editable UTF-8 previews and broken map references")]
    internal static void Run()
    {
        var running = ExclaveSupplyTests.Rack();
        var count = running.ProvinceMap.ProvinceCount;
        const string name = "Мой регион 山";
        running.States[0].Name = name;
        var before = CampaignFingerprint.Of(running);
        var source = SaveSystem.ExportScenarioJson(running, Id);
        // Keep real non-ASCII bytes in the file, even when the serializer escaped the Cyrillic name.
        source = source.Replace("Exclave holder", "Приморье");
        var expected = SaveSystem.ImportScenarioJson(source, Id, count, 42);
        var fingerprint = CampaignFingerprint.Of(expected);
        var draft = new ScenarioMapDraft(source, count, Id);
        var preview = draft.PreviewWorld();
        var copy = SaveSystem.PreviewScenarioJson(draft.Export(), Id, count);
        Check(preview.States[0].Name == name && CampaignFingerprint.Of(preview) == CampaignFingerprint.Of(copy)
            && !draft.Dirty, "saving and previewing use the same intact, clean draft");
        using var sandbox = new SaveFixtureDirectory("scenario-source");
        var path = Path.Combine(sandbox.Folder, "world.json");
        var entry = new ScenarioEntry(Id, "Test", "", path);
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode,
                     Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            File.WriteAllText(path, source, encoding);
            var direct = SaveSystem.ImportScenarioFile(path, Id, count, 42);
            var launched = ScenarioLibrary.Create(entry, 42, count);
            Check(direct.States[0].Name == name && launched.Nations[0].Name == "Приморье"
                && CampaignFingerprint.Of(direct) == fingerprint && CampaignFingerprint.Of(launched) == fingerprint,
                "same world and seed via file, library and text " + encoding.WebName + " BOM bytes " + encoding.GetPreamble().Length);
        }
        CheckBadRows(source, count, path);
        CheckUndeployedArmy();
        Check(CampaignFingerprint.Of(running) == before, "the running campaign is unchanged");
        sandbox.Passed();
    }

    private static void CheckUndeployedArmy()
    {
        var running = ExclaveSupplyTests.Rack();
        var army = running.Armies[0];
        army.ProvinceId = army.StateMapIndex = -1;
        var before = CampaignFingerprint.Of(running);
        var text = SaveSystem.ExportScenarioJson(running, Id);
        Check(ReferenceEquals(army, running.Armies[0]) && army.ProvinceId == -1 && army.StateMapIndex == -1 &&
            CampaignFingerprint.Of(running) == before, "export leaves the live unit untouched");
        var draft = new ScenarioMapDraft(text, running.ProvinceMap.ProvinceCount, Id);
        var row = draft.PreviewWorld().Armies[0];
        Check(row.ProvinceId == 0 && row.StateMapIndex == -1 && row.Id == army.Id, "unplaced unit opens in the editor");
    }

    private static void CheckBadRows(string source, int count, string path)
    {
        var world = JsonNode.Parse(source);
        void Reject(string field, Action<JsonNode> damage)
        {
            var broken = world.DeepClone();
            damage(broken);
            File.WriteAllText(path, broken.ToJsonString());
            try
            {
                SaveSystem.ImportScenarioFile(path, Id, count, 42);
                throw new InvalidOperationException("Accepted malformed " + field);
            }
            catch (InvalidDataException e)
            {
                Check(!string.IsNullOrWhiteSpace(e.Message) && (!field.Contains('[') && !field.Contains('.')
                    || e.Message.Contains(field, StringComparison.Ordinal)), field + " rejected with a diagnostic " + e.Message);
            }
        }
        Reject("PlayerId", w => w["PlayerId"] = int.MaxValue);
        Reject("Nations", w => w["Nations"] = null);
        Reject("Nations[0]", w => w["Nations"][0] = null);
        Reject("Nations[1].Tag", w => w["Nations"][1]["Tag"] = "ex0");
        Reject("Nations[1].MapIndex", w => w["Nations"][1]["MapIndex"] = 100);
        Reject("Nations[0].Id", w => w["Nations"][0]["Id"] = 7);
        Reject("States[1].Id", w => w["States"][1]["Id"] = "exclave_1");
        Reject("States[0].NationMapIndex", w => w["States"][0]["NationMapIndex"] = 904);
        Reject("Armies[0].NationId", w => w["Armies"][0]["NationId"] = -1);
        Reject("Armies[0].ProvinceId", w => w["Armies"][0]["ProvinceId"] = count + 1);
        Reject("Armies[0].ProvinceId", w => w["Armies"][0]["ProvinceId"] = -1);
        Reject("Armies[1].Id", w => w["Armies"].AsArray().Add(w["Armies"][0].DeepClone()));
        Reject("Wars[0]", w => w["Wars"] = new JsonArray((JsonNode)null));
        Reject("ScenarioTerritories.EX0", w => w["ScenarioTerritories"]["EX0"] = null);
        Reject("ScenarioTerritories.EX0", w => w["ScenarioTerritories"]["EX0"] = new JsonArray(0));
        Reject("ProvinceOwner[1]", w => w["ProvinceOwner"][1] = 77);
        Reject("ProvinceState[1]", w => w["ProvinceState"][1] = 77);
        Reject("ProvinceController[1]", w => w["ProvinceController"][1] = 77);
        Reject("ProvinceOccupation", w => w["ProvinceOccupation"] = null);
        Reject("calendar", w => w["Date"]["Hour"] = 24);
        Reject("leap day", w => { w["Date"]["Year"] = 1900; w["Date"]["Month"] = 2; w["Date"]["Day"] = 29; });
    }
}
