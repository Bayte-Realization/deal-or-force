using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyScenarioHistoryEditor(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            SettingsCatalog.Store("language", System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE"));
            menu.Call("ApplyMenuSetting", "language");
        }
        static void Click(Node parent, string name) =>
            ((Button)parent.FindChild(name, true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        Click(menu, "ScenariosEditor");
        await Wait(.8);
        var picker = menu.FindChild("ScenarioChooser", true, false);
        var cards = picker.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false)
            .OfType<Button>().Where(b => b.HasMeta("scenario_id")).ToArray();
        Check(cards.Any(b => b.GetMeta("scenario_id").AsString() == "2024_neutral"), "neutral 2024 is visible in the menu");
        cards.Single(b => b.GetMeta("scenario_id").AsString() == "2024").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.15);
        Click(picker, "OpenMapEditor");
        for (var i = 0; i < 500 && menu.FindChild("ScenarioEditorLoading", true, false) is not null; ++i) await Wait(.2);
        await Wait(.4);
        var editor = menu.FindChild("MenuMapWorkshop", true, false)?.GetChildren().OfType<ScenarioMapEditor>().FirstOrDefault();
        Check(editor is not null && !editor.Draft.HasSavedVersion, "independent 2024 draft opened");
        if (editor is null) return;
        var root = Path.Combine(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS"), "isolated-history");
        editor.ModRoot = root;
        var canvas = editor.FindChildren("*", "Control", true, false).OfType<ScenarioMapCanvas>().Single();
        for (int i = 0; i < 450 && !canvas.ReadyForEditing && canvas.EditorGlobe?.MapLoadingError.Length == 0; i++) await Wait(.2);
        Check(canvas.ReadyForEditing, "scenario map loaded");
        foreach (var name in new[] { "MapSave", "MapHistoryFiles", "MapRelations", "MapClose" })
            CheckFits(editor.FindChild(name, true, false) as Control, name);
        Click(editor, "MapRelations");
        await Wait(.3);
        var relations = (Window)editor.FindChild("ScenarioRelations", true, false);
        var neutral = (CheckButton)relations.FindChild("ScenarioNeutralStart", true, false);
        neutral.ButtonPressed = true;
        Check(editor.Draft.NeutralStart && editor.Draft.Dirty, "neutral start edits the draft");
        await Capture("scenario-opening");
        Click(relations, "CloseRelations");
        await Wait(.1);
        Click(editor, "MapHistoryFiles");
        await Wait(.2);
        var files = (Window)editor.FindChild("ScenarioHistoryFiles", true, false);
        var diplomacy = (CodeEdit)files.FindChild("StartingDiplomacy", true, false);
        var json = System.Text.Json.Nodes.JsonNode.Parse(diplomacy.Text).AsObject();
        json["pacts"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonArray("KOR", "JPN"));
        diplomacy.Text = json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await Capture("scenario-history");
        Click(files, "ApplyHistoryEdit");
        await Wait(.15);
        Check(editor.Draft.StartingRelations() is [{ Kind: "pact" }], "JSON editor changes the relation picker");
        Click(editor, "MapSave");
        await Wait(.4);
        var id = editor.Draft.Id;
        var manifest = Path.Combine(root, "scenarios", id, "scenario.json");
        var status = (Label)editor.FindChild("ScenarioSaveDestination", true, false);
        Check(editor.Draft.HasSavedVersion && !editor.Draft.Dirty && status.Text.Contains(id),
            "a completed save reports its actual location");
        Check(ScenarioManifestLoader.TryParseFile(manifest, out var saved, out _) &&
            saved.NeutralStart && saved.StartingDiplomacyJson.Contains("KOR"),
            "saved history is used by the game");
        await Capture("scenario-saved");
        Click(editor, "MapClose");
        await Wait(.4);
        Check(menu.FindChild("MenuMapWorkshop", true, false) is null, "saved scenario closes without a discard prompt");
    }
}
