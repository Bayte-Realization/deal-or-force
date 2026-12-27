using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private static bool ExampleTruce(string text)
    {
        var row = ScenarioJsonFields.Object(text)["factions"].AsArray().Single(r => r["tag"].ToString() == "GZA");
        return row["relation"]?.ToString() == "truce" && row["truce_days"]?.GetValue<int>() == 157;
    }

    private async Task VerifyFactionSheet(MainMenuScene menu, CodeEdit editor)
    {
        var window = (Window)menu.FindChild("WorldRecords", true, false);
        if (window is null) throw new InvalidOperationException("Faction form missing " +
            ((Label)menu.FindChild("HistorySourceStatus", true, false))?.Text);
        T Find<T>(string name) where T : Control => (T)window.FindChild(name, true, false);
        void Enter(string key, string text)
        {
            var field = Find<LineEdit>(key);
            field.Text = text;
            field.EmitSignal(LineEdit.SignalName.TextChanged, text);
        }
        Enter("RecordSearch", "GZA / ISR");
        await Wait(.2);
        var bounds = new Rect2(Vector2.Zero, window.Size);
        foreach (var key in new[] { "RecordChoice0", "Record_relation", "Record_truce_days", "Record_patrons", "ApplyRecord" })
        {
            var item = Find<Control>(key);
            Check(item.IsVisibleInTree() && bounds.Encloses(item.GetGlobalRect()),
                "opening faction editor fits " + key + " " + item.GetGlobalRect());
        }
        var picker = Find<OptionButton>("Record_relation");
        Check(picker.Selected == 0, "the current parent conflict is visible in the selector");
        picker.Select(1);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        Enter("Record_truce_days", "157");
        await Capture("scenario-faction-truce");
        Find<Button>("ApplyRecord").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Check(ExampleTruce(editor.Text) && editor.Text.Contains("Harbour council"),
            "guided faction terms preserve manual changes · " + Find<Label>("RecordStatus").Text);
        Find<Button>("CloseRecords").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.1);
    }

    private async Task VerifyScenarioSourceEditor(MainMenuScene menu)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        var root = Path.Combine(GamePaths.Mods, "editor_workspace");
        var isolated = HasIsolatedDocuments && Path.IsPathFullyQualified(documents) &&
            Path.GetFullPath(root).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(documents)) +
                Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison);
        Check(isolated, "scenario source verification needs an isolated workspace");
        if (!isolated) return;
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
        }

        T Find<T>(string name) where T : Control => menu.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing history editor control " + name);
        async Task Click(string name)
        {
            var control = Find<BaseButton>(name);
            CheckFits(control, name);
            var point = control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
            var viewport = control.GetViewport();
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                Pressed = false }, true);
            await Wait(.2);
        }
        async Task AwaitBrowser()
        {
            for (var i = 0; i < 80 && menu.FindChild("ScenarioList", true, false) is null; ++i) await Wait(.1);
            await Wait(.2);
        }
        Button Card(string id) => Find<ScrollContainer>("ScenarioList").FindChildren("*", "Button", true, false)
            .OfType<Button>().Single(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == id);
        async Task ReplaceText(string value)
        {
            var code = Find<CodeEdit>("HistorySourceCode");
            code.GrabFocus();
            code.SelectAll();
            code.InsertTextAtCaret(value);
            await Wait(.2);
        }

        Find<Button>("ScenariosEditor").EmitSignal(BaseButton.SignalName.Pressed);
        await AwaitBrowser();
        var list = Find<ScrollContainer>("ScenarioList");
        var original86 = Card("1986");
        var neutral86 = Card("1986_neutral");
        list.EnsureControlVisible(neutral86);
        neutral86.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        Check(original86.GetParent() == neutral86.GetParent() && original86.GetIndex() + 1 == neutral86.GetIndex() &&
              original86.GetGlobalRect().End.Y <= neutral86.GetGlobalRect().Position.Y &&
              Card("2024").GetIndex() + 1 == Card("2024_neutral").GetIndex(),
            "neutral cards are immediately below the historical openings in " + Loc.Language);
        Check(Find<Label>("ScenarioDescription").Text.Contains(Loc.Get("scenario.brief.1986_neutral")) &&
              Find<TextureRect>("ScenarioPlate").Texture?.GetWidth() == 1550 &&
              Find<Button>("EditScenarioHistory").IsVisibleInTree(),
            "neutral 1986 has the period plate, its own brief and editable history");
        await Capture("scenario-1986-neutral");
        list.ScrollVertical = 0;
        Card("2024_neutral").EmitSignal(BaseButton.SignalName.Pressed);
        Check(Find<Button>("EditScenarioHistory").Visible, "neutral 2024 also exposes source history");
        Card("2024").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        CheckFits(Find<Button>("StartSelectedScenario"), "choose country beside history");
        CheckFits(Find<Button>("EditSelectedScenario"), "map beside history");
        await Capture("scenario-source-chooser");
        await Click("EditScenarioHistory");
        var host = menu.FindChild("FrontWorkshop", true, false) as DealOrForceGame;
        Check(host is not null && host.VerificationWorld is null, "history files open in the menu without generating a campaign");
        if (host is null) return;
        var editor = Find<CodeEdit>("HistorySourceCode");
        if (!editor.Visible) await Click("HistoryDiplomacy");
        var file = Find<OptionButton>("HistorySourceFile");
        var path = Find<Label>("HistorySourcePath");
        var status = Find<Label>("HistorySourceStatus");
        foreach (var control in new Control[] { editor, file, path, status, Find<LineEdit>("HistorySourceName"),
            Find<LineEdit>("HistorySourceSearch"), Find<Label>("HistorySourceHint") })
            CheckFits(control, control.Name.ToString());
        Check(path.Size.Y >= 20 && path.Size.X >= 300 && path.GetLineCount() == 1, "full relative path has a readable line");
        Check(editor.Size.Y >= 145 && file.ItemCount == 5 && path.Text.StartsWith("history/diplomacy/") &&
            editor.Text.Contains("\"pacts\""), "five editable diplomacy files and a usable code area");
        Check(!Find<Button>("HistorySourceSave").Text.Contains("scenario.source.") &&
            Find<Button>("HistorySourceSave").Text == Loc.Get("scenario.source.create"), "translated copy action");
        GD.Print($"SCENARIO_SOURCE lang={Loc.Language} touch={Platform.PlatformProfile.Current.IsTouchPrimary} " +
            $"canvas={menu.GetViewport().GetVisibleRect().Size} editor={editor.GetGlobalRect()} status={status.GetGlobalRect()} path={path.GetGlobalRect()}");
        await Capture("scenario-source-diplomacy");
        await Click("HistoryFactions");
        Check(file.ItemCount == 1 && path.Text.StartsWith("history/factions/"), "factions use their own source folder");
        Find<LineEdit>("HistorySourceSearch").Text = "Ansar Allah";
        await Click("HistorySourceFind");
        Check(editor.GetSelectedText() == "Ansar Allah", "the search button selects a named faction");
        await Capture("scenario-source-search");
        await ReplaceText(editor.Text.Replace("Ansar Allah", "Harbour council"));
        await Click("HistoryFactionRecords");
        await VerifyFactionSheet(menu, editor);
        await Click("HistoryConflicts");
        Check(file.ItemCount == 2 && path.Text.StartsWith("history/conflicts/"), "the conflicts folder contains both documents");
        file.Select(1);
        file.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        await Wait(.15);
        var original = editor.Text;
        Check(original.Contains("Russo-Ukrainian War"), "the second conflict document contains the original opening war");
        await ReplaceText("{");
        await Click("HistorySourceSave");
        Check(string.IsNullOrEmpty(host.SavedSourceId) && status.Text.Contains("05_opening_wars.json"),
            "invalid JSON names the file and keeps all edits in the draft");
        await ReplaceText(original.Replace("Russo-Ukrainian War", "Harbour conflict"));
        await Click("HistorySourceValidate");
        Check(status.Text == Loc.Format("scenario.source.valid_fmt", "05_opening_wars.json"), "the corrected file validates");
        await Click("HistoryDiplomacy");
        await Click("HistoryConflicts");
        Check(file.Selected == 1 && editor.Text.Contains("Harbour conflict"), "document choice and unsaved edits survive tab changes");
        await Click("HistorySourceNeutral");
        Check(Find<CheckButton>("HistorySourceNeutral").ButtonPressed &&
            Find<Label>("HistorySourceHint").Text == Loc.Get("scenario.source.neutral_hint"),
            "the neutral start explains home control and retains editable files");
        await Click("HistorySourceSave");
        var id = host.SavedSourceId;
        Check(!string.IsNullOrEmpty(id), "a new history copy has a stable id");
        if (string.IsNullOrEmpty(id)) return;
        var manifest = Path.Combine(root, "scenarios", id, "scenario.json");
        var wars = Path.Combine(root, "history", "conflicts", id, "05_opening_wars.json");
        var factions = Path.Combine(root, "history", "factions", id, "00_factions.json");
        Check(ScenarioManifestLoader.TryParseFile(manifest, out var saved, out _) &&
            saved.NeutralStart && saved.WorkshopFiles is null && saved.IsGenerated && saved.HistoryFolder == id && saved.World.Length == 0 &&
            File.ReadAllText(wars).Contains("Harbour conflict") && File.ReadAllText(factions).Contains("Harbour council") &&
            ExampleTruce(File.ReadAllText(factions)) &&
            !File.Exists(Path.Combine(root, "scenarios", id, "world.json")), "the copy saves two edited source files without a world snapshot");
        await Capture("scenario-source-saved");
        await Click("WorkshopScenarios");
        await AwaitBrowser();
        Check(Card(id).ButtonPressed, "the new copy is selected after closing the editor");
        Check(Find<TextureRect>("ScenarioPlate").Texture is not null, "the saved copy can use the original picture");
        Check(Find<Label>("ScenarioDescription").Text == Loc.Get("scenario.brief.2024_neutral"),
            "a neutral copy displays a peaceful opening brief");
        if (Platform.PlatformProfile.Current.IsTouchPrimary)
            CheckScenarioRows(Find<ScrollContainer>("ScenarioList"), Find<GridContainer>("WorkshopActions"));
        await Capture("scenario-source-copy");
        await Click("EditScenarioHistory");
        Check(Find<CheckButton>("HistorySourceNeutral").ButtonPressed &&
            Find<Button>("HistorySourceSave").Text == Loc.Get("scenario.source.save"), "reopening the copy restores its settings");
        await Click("HistoryFactions");
        Check(Find<CodeEdit>("HistorySourceCode").Text.Contains("Harbour council"), "custom history reopens without falling back to stock");
        await Click("WorkshopScenarios");
        await Wait(.4);
        Check(menu.FindChild("FrontWorkshop", true, false) is null && Card(id).ButtonPressed,
            "browsing a saved file closes without a discard warning or creating another copy");
        Card("1986").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        await Click("EditScenarioHistory");
        await Click("HistoryFactions");
        await Click("HistoryFactionRecords");
        await VerifyContingents(menu);
        await Click("HistorySourceSave");
        var copy86 = (menu.FindChild("FrontWorkshop", true, false) as DealOrForceGame)?.SavedSourceId;
        if (string.IsNullOrEmpty(copy86) || copy86 == id)
            throw new InvalidOperationException("The edited 1986 scenario must have its own native history.");
        await Click("WorkshopScenarios");
        await AwaitBrowser();
        await Click("EditScenarioHistory");
        await Click("HistoryFactions");
        var faction = ScenarioJsonFields.Object(Find<CodeEdit>("HistorySourceCode").Text)["factions"]
            .AsArray().Single(row => row["tag"].ToString() == "UNI");
        Check(ScenarioTieAllies.Display(faction["allies"]) == "ZAF, SWE=2500" &&
            ScenarioTieAllies.Display(faction["parent_allies"]) == "CUB=22000",
            "reopening the second scenario preserves both contingents in their native forms");
        await Click("WorkshopScenarios");
    }

    private async Task VerifyContingents(MainMenuScene menu)
    {
        var window = (Window)menu.FindChild("WorldRecords", true, false);
        T Field<T>(string name) where T : Control => (T)window.FindChild(name, true, false);
        void Set(string name, string text)
        {
            var input = Field<LineEdit>(name);
            input.Text = text;
            input.EmitSignal(LineEdit.SignalName.TextChanged, text);
        }
        Set("RecordSearch", "CUB");
        await Wait(.2);
        var choices = window.FindChildren("RecordChoice*", "Button", true, false).OfType<Button>()
            .Where(b => b.IsVisibleInTree()).ToArray();
        foreach (var choice in choices)
        {
            var space = choice.Size - choice.GetThemeStylebox("normal").GetMinimumSize();
            var text = choice.GetThemeFont("font").GetMultilineStringSize(choice.Text,
                choice.Alignment, space.X, choice.GetThemeFontSize("font_size"));
            Check(!choice.ClipText && text.X <= space.X + 1 && text.Y <= space.Y + 1,
                $"full faction name fits the results list {choice.Text} ({text} in {space})");
        }
        var match = choices.First(b => b.Text.StartsWith("UNI / AGO", StringComparison.Ordinal));
        match.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        var area = Field<ScrollContainer>("RecordFields");
        var left = Field<LineEdit>("Record_allies");
        var right = Field<LineEdit>("Record_parent_allies");
        area.EnsureControlVisible(right);
        await Wait(.2);
        Check(left.Text == "ZAF" && right.Text == "CUB=35000", "search by troop contributor finds both sides of the Angolan war");
        var visible = area.GetGlobalRect().Grow(1);
        foreach (var row in new[] { Field<LineEdit>("Record_patrons"), left, right })
            Check(row.IsVisibleInTree() && visible.Encloses(row.GetGlobalRect()),
                "patrons and both sides can be read together " + row.Name + " " + row.GetGlobalRect() + " in " + visible);
        await Capture("scenario-faction-contingents");
        Set("Record_allies", "ZAF, SWE=2500");
        Set("Record_parent_allies", "CUB=22000");
        Field<Button>("ApplyRecord").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Field<Button>("CloseRecords").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.1);
    }

    private void CheckScenarioRows(ScrollContainer list, GridContainer actions)
    {
        var viewport = list.GetGlobalRect().Grow(1);
        var cards = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(item => item.HasMeta("scenario_id")).ToArray();
        var visible = cards.Where(item => viewport.Encloses(item.GetGlobalRect())).ToArray();
        Check(visible.Length >= 6, $"six full touch bookmarks after making a copy ({visible.Length}/{cards.Length}, {list.Size.Y}px high)");
        foreach (var item in visible.Take(6))
        {
            var title = item.FindChild("ScenarioCardTitle", true, false) as Label;
            var picture = item.FindChild("ScenarioMiniature", true, false) as TextureRect;
            Check(item.Size.Y >= 44 && picture is not null && title is not null && title.Size.Y >= 22 &&
                picture.GetGlobalRect().End.X < title.GetGlobalRect().Position.X &&
                item.GetGlobalRect().Grow(1).Encloses(title.GetGlobalRect()) && !string.IsNullOrEmpty(title.Text),
                item.GetMeta("scenario_id").AsString() + " has a readable name beside its picture");
        }
        Check(actions.GetChildren().OfType<Button>().All(button => button.Size.Y >= 44),
            "all workshop actions retain full touch height");
        CheckFits(actions, "all workshop rows");
    }
}
