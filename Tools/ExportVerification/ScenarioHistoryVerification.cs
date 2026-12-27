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
        await EditSnapshotTerms(editor, relations);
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

    private async Task EditSnapshotTerms(ScenarioMapEditor editor, Window relations)
    {
        T Find<T>(string key) where T : Node => relations.FindChild(key, true, false) as T;
        void Choose(string key, string tag)
        {
            var picker = Find<OptionButton>(key);
            int item = Enumerable.Range(0, picker.ItemCount).Single(i => picker.GetItemText(i).EndsWith("(" + tag + ")"));
            picker.Select(item);
            picker.EmitSignal(OptionButton.SignalName.ItemSelected, item);
        }
        void Press(string key) => Find<Button>(key).EmitSignal(BaseButton.SignalName.Pressed);
        Choose("RelationFirst", "PAK");
        Choose("RelationSecond", "IND");
        await Wait(.15);
        Check(Find<OptionButton>("SnapshotPartners").ItemCount > 1 && !Find<Button>("SnapshotPair").Disabled,
            "stored partners and a selected existing relationship are available");
        await Capture("scenario-saved-pairs");
        var old = editor.Draft.ReadSnapshotPair("PAK", "IND");
        Press("SnapshotPair");
        await Wait(.17);
        var row = Find<LineEdit>("Snapshot_opinion");
        var sourceText = Find<CodeEdit>("SnapshotJson").Text;
        Check(sourceText == old.Json.ReplaceLineEndings("\n"), $"saved pair loaded into CodeEdit without data edits {sourceText.Length}/{old.Json.Length}");
        var save = Find<Button>("ApplySnapshot");
        var box = new Rect2(Vector2.Zero, relations.Size);
        Check(row.IsVisibleInTree() && box.Encloses(row.GetGlobalRect()) && box.Encloses(save.GetGlobalRect()),
            $"pair editor fits its window {box} field={row.GetGlobalRect()} save={save.GetGlobalRect()}");
        row.Text = "37";
        Find<LineEdit>("Snapshot_tension").Text = "14,5";
        Find<CheckBox>("Snapshot_passage1").ButtonPressed = true;
        Find<CheckBox>("Snapshot_passage2").ButtonPressed = false;
        Find<OptionButton>("SnapshotStance").Select((int)DiplomaticStance.Friendly);
        await Wait(.18);
        await Capture("scenario-pair-form");
        row.Text = "500";
        Press("ApplySnapshot");
        for (int i = 0; i < 300 && relations.HasMeta("draft_busy"); ++i) await Wait(.1);
        Check(Find<Label>("SnapshotStatus")?.Text.Length > 0 && !editor.Draft.Dirty, "invalid relation keeps form and world");
        row.Text = "37";
        Press("ApplySnapshot");
        for (int i = 0; i < 300 && relations.HasMeta("draft_busy"); ++i) await Wait(.1);
        await Wait(.15);
        var after = editor.Draft.ReadSnapshotPair("PAK", "IND");
        Check(after.Terms.First.Passage && !after.Terms.Second.Passage && Math.Abs(after.Terms.Opinion - 37f) < .051f &&
            after.Terms.Tension == 14.5f && editor.Draft.Dirty && Find<Button>("SnapshotPair").IsVisibleInTree(),
            "changing an existing agreement returns to the list · " + Find<Label>("SnapshotStatus")?.Text);
        editor.Draft.Undo();
        Check(old == editor.Draft.ReadSnapshotPair("PAK", "IND") && !editor.Draft.Dirty, "undo recovers the original pair");
        if (!Find<Button>("SnapshotPair").IsVisibleInTree()) return;
        Press("SnapshotPair");
        await Wait(.15);
        Find<TabContainer>("SnapshotTabs").CurrentTab = 1;
        var source = Find<CodeEdit>("SnapshotJson");
        var data = System.Text.Json.Nodes.JsonNode.Parse(source.Text);
        data["GrievanceA"] = 17;
        source.Text = data.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await Wait(.2);
        Press("ApplySnapshot");
        for (int i = 0; i < 300 && relations.HasMeta("draft_busy"); ++i) await Wait(.1);
        await Wait(.2);
        var changed = editor.Draft.ReadSnapshotPair("PAK","IND");
        Check((int)System.Text.Json.Nodes.JsonNode.Parse(changed.Json)["GrievanceA"] == 17 && editor.Draft.Dirty,
            "advanced fields edit the same saved relationship · " + Find<Label>("SnapshotStatus")?.Text);
        editor.Draft.Undo();
        Check(old == editor.Draft.ReadSnapshotPair("PAK","IND") && !editor.Draft.Dirty, "JSON edits are independently reversible");
    }
}
