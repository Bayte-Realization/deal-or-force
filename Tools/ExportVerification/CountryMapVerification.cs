using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class MainMenuScene
{
    internal string[] VerificationScenarioIds() => ScenarioLibrary.Discover(
        _menuMods.Packages.Select(p => p.PhysicalRoot), Path.Combine(ScenarioWorkspace, "scenarios"))
        .Select(e => e.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
}

public partial class ExportVerification
{
    private static void ClickMapAction(Node parent, string name) =>
        ((Button)parent.FindChild(name, true, false)).EmitSignal(BaseButton.SignalName.Pressed);

    private async Task VerifyMenuMapEntry(MainMenuScene menu)
    {
        ClickMapAction(menu, "ScenariosEditor");
        await Wait(.6);
        var library = menu.FindChild("ScenarioChooser", true, false) as Control;
        var catalogue = menu.VerificationScenarioIds();
        foreach (var pilot in new[] { "1619", "1854" }.Where(catalogue.Contains))
            await VerifyPilotPreview(menu, library, pilot);
        foreach (var (action, expected) in new[]
        {
            ("OpenModContentStudio", "ModStudioToolStrip"),
            ("OpenFlagEditor", "FlagEditorPattern"),
            ("OpenContentEditor", "ContentFileList"),
            ("OpenLayoutEditor", "ContentSave")
        })
            await VerifyWorkshopTool(menu, action, expected);
        foreach (var id in new[] { "1986", "2024" })
            await VerifyMapWorkshop(menu, id);
    }

    private async Task VerifyPilotPreview(MainMenuScene menu, Control library, string pilot)
    {
        var card = library.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false)
            .OfType<Button>().Single(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == pilot);
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        var hero = library.FindChild("ScenarioHero", true, false);
        CheckPilotPreview((menu, library), card, hero, pilot);
        if (hero.FindChild("ScenarioCalendar", true, false) is Control { Visible: true })
            Check(((Label)hero.FindChild("ScenarioDate", true, false)).Text.Contains(pilot) &&
                ((Label)hero.FindChild("ScenarioEra", true, false)).Text.Length > 0,
                "historical preview shows its own date and era " + pilot);
        await Capture("editor-preview-" + pilot);
    }

    private void CheckPilotPreview((MainMenuScene Menu, Control Library) screen, Button card, Node hero, string pilot)
    {
        var (menu, library) = screen;
        var title = ((Label)hero.FindChild("ScenarioName", true, false)).Text;
        var intro = ((Label)library.FindChild("ScenarioDescription", true, false)).Text;
        Check(title.Contains(pilot) && !title.StartsWith("era.pilot.") && !intro.StartsWith("era.pilot.") &&
            intro.Length > 0 && ((Label)card.FindChild("ScenarioCardTitle", true, false)).Text == title &&
            PilotActionsReady(menu, library),
            "localized historical preview offers both play and edit without loading a campaign " + pilot);
    }

    private static bool PilotActionsReady(MainMenuScene menu, Control library) =>
        library.FindChild("EditSelectedScenario", true, false) is Button { Visible: true, Disabled: false } &&
        library.FindChild("StartSelectedScenario", true, false) is Button { Disabled: false } &&
        menu.GetTree().CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None;

    private async Task VerifyWorkshopTool(MainMenuScene menu, string action, string expected)
    {
        ClickMapAction(menu, action);
        await Wait(.2);
        var host = menu.FindChild("FrontWorkshop", true, false) as DealOrForceGame;
        Check(menu.GetTree().CurrentScene == menu && host is not null && host.VerificationWorld is null &&
            host.FindChild(expected, true, false) is Control { Visible: true }, action + " opens without a game");
        if (host is null) throw new InvalidOperationException(action + " did not mount");
        if (action == "OpenContentEditor")
            await VerifyContentFiles(host, expected);
        ClickMapAction(host, "WorkshopScenarios");
        await Wait(.12);
        ConfirmWorkshopDialogs(host);
        await Wait(.4);
        Check(menu.FindChild("ScenarioChooser", true, false) is Control { Visible: true } &&
            menu.FindChild("FrontWorkshop", true, false) is null, action + " returns to menu");
    }

    private async Task VerifyContentFiles(DealOrForceGame host, string expected)
    {
        var list = (ItemList)host.FindChild(expected, true, false);
        for (int i = 0; i < 80 && list.ItemCount == 0; i++) await Wait(.2);
        Check(list.ItemCount > 0, "content files populate after the window opens");
    }

    private static void ConfirmWorkshopDialogs(DealOrForceGame host)
    {
        foreach (var dialog in !IsInstanceValid(host) || host.IsQueuedForDeletion()
            ? Array.Empty<ConfirmationDialog>()
            : host.FindChildren("*", "ConfirmationDialog", true, false).OfType<ConfirmationDialog>().ToArray())
            if (dialog.Visible) dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
    }

    private async Task VerifyMapWorkshop(MainMenuScene menu, string id)
    {
        var chooser = menu.FindChild("ScenarioChooser", true, false) as Control;
        var editor = await OpenMenuMapDraft(menu, chooser, id);
        CheckMenuMapDraft(menu, editor, id);
        var canvas = await VerifyEditorCanvas(editor, id);
        var listed = CheckEditorScenarios(menu, editor, id);
        if (id == "1986")
            await VerifyMapFlags(editor);
        var point = await VerifyMapPainting(editor, canvas, id);
        if (id == "1986")
        {
            foreach (var destination in new[] { "2024", "1619", "1854" }.Where(listed.Contains))
            {
                editor = await SwitchEditorScenario(menu, editor, destination);
                await VerifySwitchedScenario(menu, editor, destination);
            }
        }
        if (id == "2024")
            await VerifyBlankWorld(editor, canvas, point);
        var refresh = editor.Draft.HasSavedVersion;
        ClickMapAction(editor, "MapClose");
        await Wait(.15);
        var discard = editor.FindChild("DiscardMapDraft", true, false) as ConfirmationDialog;
        Check(discard is { Visible: true }, "unsaved scenario remains protected " + id);
        discard?.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
        await VerifyReturnedScenario(menu, chooser, id, refresh);
    }

    private async Task<ScenarioMapEditor> OpenMenuMapDraft(MainMenuScene menu, Control chooser, string id)
    {
        var choice = chooser.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false)
            .OfType<Button>().First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == id);
        choice.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.15);
        var action = id == "1986" ? "EditSelectedScenario" : "OpenMapEditor";
        CheckFits(chooser.FindChild(action, true, false) as Control, "front-end map action " + id);
        ClickMapAction(chooser, action);
        for (var i = 0; i < 300 && IsInstanceValid(menu) &&
            menu.FindChild("ScenarioEditorLoading", true, false) is not null; i++) await Wait(.2);
        await Wait(.4);
        return FindOpenedMenuMap(menu, chooser, id);
    }

    private static ScenarioMapEditor FindOpenedMenuMap(MainMenuScene menu, Control chooser, string id)
    {
        var plate = IsInstanceValid(menu) ? menu.FindChild("MenuMapWorkshop", true, false) : null;
        var editor = plate?.GetChildren().OfType<ScenarioMapEditor>().FirstOrDefault();
        if (editor is null)
            throw new InvalidOperationException("Standalone editor absent for " + id + " " +
                (IsInstanceValid(chooser) ? (chooser.FindChild("ScenarioOpenError", true, false) as Label)?.Text : "scene changed"));
        return editor;
    }

    private void CheckMenuMapDraft(MainMenuScene menu, ScenarioMapEditor editor, string id)
    {
        Check(menu.GetTree().CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None,
            "scenario editor stays on the menu without starting a campaign " + id);
        Check(editor.Draft.Settings.Year.ToString() == id && editor.Draft.Countries.Length > 150 &&
            editor.Draft.ProvinceCount == editor.Surface.ProvinceCount && !editor.Draft.HasSavedVersion,
            "independent draft uses the selected year and province geometry " + id);
        foreach (var name in new[] { "MapClose", "MapSave", "MapRelations" })
            CheckFits(editor.FindChild(name, true, false) as Control, name + " " + id);
    }

    private async Task<ScenarioMapCanvas> VerifyEditorCanvas(ScenarioMapEditor editor, string id)
    {
        var canvas = editor.FindChildren("*", "Control", true, false).OfType<ScenarioMapCanvas>().Single();
        for (var i = 0; i < 450 && !canvas.ReadyForEditing && canvas.EditorGlobe?.MapLoadingError.Length == 0; i++)
            await Wait(.2);
        Check(canvas.EditorGlobe is { IsMapPresentationReady: true }, "actual game renderer in editor " + id);
        if (!canvas.ReadyForEditing) throw new InvalidOperationException(canvas.EditorGlobe?.MapLoadingError);
        await Wait(1.2);
        await Capture("map-entry-" + id);
        return canvas;
    }

    private string[] CheckEditorScenarios(MainMenuScene menu, ScenarioMapEditor editor, string id)
    {
        var scenarioChoices = (OptionButton)editor.FindChild("MapScenarioPicker", true, false);
        CheckFits(scenarioChoices, "editor scenario catalogue " + id);
        CheckFits(editor.FindChild("MapScenarioOpen", true, false) as Button, "open scenario in editor " + id);
        var listed = menu.VerificationScenarioIds();
        Check(Enumerable.Range(0, scenarioChoices.ItemCount).Select(i => scenarioChoices.GetItemMetadata(i).AsString())
            .OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(listed),
            "editor offers every listed scenario including workspace mods " + string.Join(", ", listed));
        return listed;
    }

    private static void PickScenario(ScenarioMapEditor editor, string destination)
    {
        var scenarioChoices = (OptionButton)editor.FindChild("MapScenarioPicker", true, false);
        var item = Enumerable.Range(0, scenarioChoices.ItemCount)
            .First(i => scenarioChoices.GetItemMetadata(i).AsString() == destination);
        scenarioChoices.Select(item);
        scenarioChoices.EmitSignal(OptionButton.SignalName.ItemSelected, (long)item);
        ClickMapAction(editor, "MapScenarioOpen");
    }

    private async Task VerifyMapFlags(ScenarioMapEditor editor)
    {
        var originalDraft = editor.Draft;
        ClickMapAction(editor, "EditMapTargetFlag");
        await Wait(.25);
        var direct = (Window)editor.FindChild("WorkshopFlagOverlay", true, false);
        Check(direct.Visible, "target flag opens from the map");
        ClickMapAction(direct, "WorkshopFlagClose");
        await Wait(.25);
        Check(!IsInstanceValid(direct) && editor.Draft == originalDraft, "flag close returns to the same map");

        ClickMapAction(editor, "EditScenarioCountry");
        await Wait(.25);
        var inspector = (Window)editor.FindChild("CountryInspector", true, false);
        var edit = (LineEdit)inspector.FindChild("EntityName", true, false);
        edit.Text = "Unfinished country name";
        foreach (var exit in new[] { "WorkshopPreviousEditor", "native", "dirty" })
        {
            ClickMapAction(inspector, "EditScenarioFlag");
            await Wait(.25);
            var flag = (Window)editor.FindChild("WorkshopFlagOverlay", true, false);
            Check(flag.Visible && !inspector.Visible && flag.Size.X > inspector.Size.X,
                "flag uses the map viewport instead of the inspector " + exit);
            ExitMapFlag(flag, exit);
            await Wait(.25);
            Check(!IsInstanceValid(flag) && inspector.Visible && edit.Text == "Unfinished country name" &&
                editor.Draft == originalDraft, "leaving flag preserves country fields " + exit);
        }
        ClickMapAction(inspector, "CancelScenarioEntity");
        await Wait(.2);
    }

    private void ExitMapFlag(Window flag, string exit)
    {
        if (exit == "native") flag.EmitSignal(Window.SignalName.CloseRequested);
        else if (exit == "dirty")
        {
            var pattern = (OptionButton)flag.FindChild("FlagEditorPattern", true, false);
            int another = (pattern.Selected + 1) % pattern.ItemCount;
            pattern.Select(another);
            pattern.EmitSignal(OptionButton.SignalName.ItemSelected, (long)another);
            ClickMapAction(flag, "WorkshopPreviousEditor");
            Check(flag.FindChild("WorkshopFlagWarning", true, false) is Control { Visible: true },
                "real flag changes ask for confirmation");
            ClickMapAction(flag, "WorkshopFlagCancel");
            Check(flag.Visible && pattern.Selected == another, "cancel keeps the redesigned flag");
            ClickMapAction(flag, "WorkshopFlagClose");
            ClickMapAction(flag, "WorkshopFlagDiscard");
        }
        else ClickMapAction(flag, exit);
    }

    private static void MapFinger(ScenarioMapCanvas canvas, int index, bool down, Vector2 at) =>
        canvas._GuiInput(new InputEventScreenTouch { Index = index, Position = at, Pressed = down });

    private static bool SkipPaintTarget(ScenarioMapEditor editor, ScenarioMapCanvas canvas, int p) =>
        p <= 0 || canvas.Surface.WaterByProvince[p] || editor.Draft.OwnerAt(p) <= 0 ||
        editor.Draft.OwnerAt(p) == canvas.TargetOwner;

    private static (Vector2 Point, int Province) FindPaintTarget(ScenarioMapEditor editor, ScenarioMapCanvas canvas)
    {
        var point = Vector2.Zero;
        var province = 0;
        for (float y = .2f; y < .85f && province == 0; y += .04f)
        for (float x = .2f; x < .85f; x += .04f)
        {
            var pos = canvas.Size * new Vector2(x, y);
            var p = canvas.ProvinceAt(pos);
            if (SkipPaintTarget(editor, canvas, p)) continue;
            point = pos;
            province = p;
            break;
        }
        if (province == 0) throw new InvalidOperationException("No editable point on the scenario map.");
        return (point, province);
    }

    private async Task<Vector2> VerifyMapPainting(ScenarioMapEditor editor, ScenarioMapCanvas canvas, string id)
    {
        var (point, province) = FindPaintTarget(editor, canvas);
        MapFinger(canvas, 0, true, point);
        MapFinger(canvas, 0, false, point);
        Check(canvas.SelectedProvince == province, "single touch selects a province " + id);
        var previous = editor.Draft.OwnerAt(province);
        ClickMapAction(editor, "MapPaint");
        MapFinger(canvas, 0, true, point);
        MapFinger(canvas, 1, true, point + new Vector2(30, 0));
        canvas._GuiInput(new InputEventScreenDrag { Index = 1, Position = point + new Vector2(45, 0) });
        MapFinger(canvas, 1, false, point + new Vector2(45, 0));
        MapFinger(canvas, 0, false, point);
        Check(editor.Draft.OwnerAt(province) == previous && !editor.Draft.Dirty, "pinch cancels a stroke " + id);
        canvas.Fit();
        await Wait(.5);
        for (float y = .2f; y < .85f; y += .035f)
        {
            var test = canvas.Size * new Vector2(.51f, y);
            var current = canvas.ProvinceAt(test);
            if (SkipPaintTarget(editor, canvas, current)) continue;
            point = test;
            province = current;
            previous = editor.Draft.OwnerAt(current);
            break;
        }
        MapFinger(canvas, 0, true, point);
        MapFinger(canvas, 0, false, point);
        Check(editor.Draft.OwnerAt(province) == canvas.TargetOwner && editor.Draft.CanUndo, "tap paints one stroke " + id);
        if (id == "1986")
            await CheckMapSwitchCancellation(editor, canvas, province);
        ClickMapAction(editor, "MapUndo");
        Check(editor.Draft.OwnerAt(province) == previous && !editor.Draft.Dirty, "one undo restores the draft " + id);
        return point;
    }

    private async Task CheckMapSwitchCancellation(ScenarioMapEditor editor, ScenarioMapCanvas canvas, int province)
    {
        var untouched = editor.Draft;
        PickScenario(editor, "2024");
        await Wait(.15);
        var confirm = (ConfirmationDialog)editor.FindChild("MapScenarioConfirm", true, false);
        Check(confirm.Visible, "scenario switch protects the active stroke");
        confirm.EmitSignal(ConfirmationDialog.SignalName.Canceled);
        await Wait(.15);
        Check(editor.Draft == untouched && editor.Draft.CanUndo &&
            editor.Draft.OwnerAt(province) == canvas.TargetOwner, "cancel retains the entire draft and undo history");
    }

    private async Task<ScenarioMapEditor> SwitchEditorScenario(MainMenuScene menu, ScenarioMapEditor editor, string destination)
    {
        PickScenario(editor, destination);
        for (int i = 0; i < 450 && IsInstanceValid(editor) &&
            editor.FindChild("MapScenarioLoading", true, false) is not null; i++) await Wait(.2);
        await Wait(.3);
        var replacement = menu.FindChild("MenuMapWorkshop", true, false)?.GetChildren()
            .OfType<ScenarioMapEditor>().FirstOrDefault();
        if (replacement is null || replacement == editor)
            throw new InvalidOperationException("Editor did not switch to " + destination);
        return replacement;
    }

    private async Task VerifySwitchedScenario(MainMenuScene menu, ScenarioMapEditor editor, string destination)
    {
        Check(editor.Draft.Settings.Year.ToString() == destination && editor.ScenarioSource == destination &&
            editor.Draft.Countries.Length > 0 && editor.Draft.ProvinceCount == editor.Surface.ProvinceCount &&
            menu.GetTree().CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None,
            "switching scenarios replaces only the draft with the selected year " + destination);
        await VerifyReplacementCanvas(editor, destination);
    }

    private async Task VerifyReplacementCanvas(ScenarioMapEditor editor, string destination)
    {
        var switchedCanvas = editor.FindChildren("*", "Control", true, false).OfType<ScenarioMapCanvas>().Single();
        for (int i = 0; i < 450 && !switchedCanvas.ReadyForEditing &&
            switchedCanvas.EditorGlobe?.MapLoadingError.Length == 0; i++) await Wait(.2);
        Check(switchedCanvas.ReadyForEditing, "scenario switch renders playable geometry " + destination);
        await Wait(.5);
        await Capture("editor-switched-" + destination);
    }

    private async Task VerifyBlankWorld(ScenarioMapEditor editor, ScenarioMapCanvas canvas, Vector2 point)
    {
        var blank = (MenuButton)editor.FindChild("MapBlankWorld", true, false);
        CheckFits(blank, "blank template");
        for (int blankAction = 0; blankAction < 3; blankAction++)
        {
            blank.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, (long)blankAction);
            await Wait(.15);
            if (blankAction == 0)
            {
                var confirm = (ConfirmationDialog)editor.FindChild("MapBlankDiscard", true, false);
                Check(confirm.Visible, "blank creation protects unsaved work");
                confirm.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
                await Wait(.15);
            }
            FillBlankWorld(editor, blankAction);
            await Wait(.65);
            Check(editor.Draft.IsBlankWorld && editor.Draft.Countries.Length == Math.Min(2, blankAction + 1) &&
                editor.Draft.Regions.Length == blankAction + 1 && canvas.EditorGlobe.EditorDraft == editor.Draft,
                "blank globe and draft follow creation " + blankAction);
            if (blankAction != 0) continue;
            await VerifyFirstBlankCountry(editor, canvas, point);
        }
    }

    private static void FillBlankWorld(ScenarioMapEditor editor, int blankAction)
    {
        var dialog = (Window)editor.FindChild("MapCountrySetup", true, false);
        void Field(string key, string value) => ((LineEdit)dialog.FindChild(key, true, false)).Text = value;
        if (blankAction != 2)
        {
            Field("MapNewTag", blankAction == 0 ? "LOR" : "FIV");
            Field("MapNewCountryName", blankAction == 0 ? "Lorica" : "Fivia");
        }
        Field("MapNewRegionName", "Coast " + blankAction);
        ClickMapAction(dialog, "MapNewApply");
    }

    private async Task VerifyFirstBlankCountry(ScenarioMapEditor editor, ScenarioMapCanvas canvas, Vector2 point)
    {
        var land = canvas.ProvinceAt(point);
        Check(land > 0 && editor.Draft.OwnerAt(land) == 0, "blank template clears prior ownership");
        MapFinger(canvas, 0, true, point);
        MapFinger(canvas, 0, false, point);
        await Wait(.4);
        Check(editor.Draft.OwnerAt(land) == canvas.TargetOwner && canvas.TargetOwner > 0,
            "a tap assigns unowned land to the first country");
        ClickMapAction(editor, "MapProjection");
        await Wait(.4);
        await Capture("blank-world");
        await VerifyEditorIsland(editor, canvas);
    }

    private async Task VerifyReturnedScenario(MainMenuScene menu, Control previous, string id, bool refresh)
    {
        // After a save the picker reloads its library. Wait for the selected
        // card in the live menu, never read properties on its retired nodes.
        for (int i = 0; i < 80; ++i)
        {
            await Wait(.1);
            var (picker, cards) = FindReturnedScenario(menu);
            if (cards is null) continue;
            Check(ReferenceEquals(picker, previous) != refresh, "library is replaced only after saving " + id);
            Check(cards.Length == 1 && cards[0].GetMeta("scenario_id").AsString() == id &&
                picker.FindChild("StartSelectedScenario", true, false) is Button { Disabled: false } play && play.IsVisibleInTree(),
                "back preserves selection " + id);
            await Capture("editor-return-" + id);
            return;
        }
        Check(false, "back did not restore an interactive scenario list " + id);
    }

    private static (Control Picker, Button[] Cards) FindReturnedScenario(MainMenuScene menu)
    {
        if (menu.FindChild("MenuMapWorkshop", true, false) is not null) return default;
        if (menu.FindChild("ScenarioChooser", true, false) is not Control picker || !picker.IsVisibleInTree()) return default;
        if (picker.FindChild("ScenarioList", true, false) is not Control list) return default;
        var cards = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(b => b.HasMeta("scenario_id") && b.ButtonPressed).ToArray();
        if (cards.Length == 0) return default;
        return (picker, cards);
    }

    private async Task VerifyCountryMap(DealOrForceGame game)
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-country-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousLanguage = Loc.Language;
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var before = CampaignFingerprint.Of(world);
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                var directory = Path.Combine(root, language);
                game.VerificationAuthorRoot(directory);
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                await VerifyCountryDock(game, world, language);
                Check(before == CampaignFingerprint.Of(world), "editing and writing a mod leaves the live game untouched");
            }

            await VerifyInGameDraft(game, world, before);
        }
        finally
        {
            game.Call("CloseAuthorWindow", false);
            game.VerificationAuthorRoot(null);
            Loc.Language = previousLanguage;
            Directory.Delete(root, true);
        }
    }

    private async Task VerifyCountryDock(DealOrForceGame game, Campaign world, string language)
    {
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing " + name);
        void Click(string name) => Find<Button>(name).EmitSignal(BaseButton.SignalName.Pressed);

        game.VerificationOpenCountryEditor("SRB");
        await Wait(.7);
        CheckCountryMapInput(game, world);
        var panel = Find<PanelContainer>("CountryInspector");
        Check(panel.Size.X < panel.GetViewportRect().Size.X * .60f, "more than 40% of the map stays open");
        CheckFits(Find<Button>("CountrySave"), "save country " + language);
        CheckFits(Find<Button>("CountryTabRegions"), "country regions " + language);
        Check(!Find<Label>("CountryMapHint").Text.Contains("editor.map."), "translated map instructions");
        await Capture("country-map-" + language);
        Click("CountryEditFlag");
        await Wait(.3);
        var flagWindow = (Window)game.FindChild("WorkshopFlagOverlay", true, false);
        Check(flagWindow.Visible, "country dock opens an overlay " + language);
        ((Button)flagWindow.FindChild("WorkshopPreviousEditor", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        Check(!IsInstanceValid(flagWindow) && panel.IsVisibleInTree() && Find<PanelContainer>("CountryInspector") == panel,
            "back from flag retains the same dock " + language);
        var other = game.VerificationGlobe.VerificationClickOtherCountry("SRB");
        await Wait(.25);
        Check(other is not null && Find<LineEdit>("CountryTag").Text == other.Tag, "globe click opens that country");
        if (other is null) throw new InvalidOperationException("No other country visible");
        Click("CountryTabPolitics");
        Check(Find<LineEdit>("CountryStartingStability").IsVisibleInTree(), "politics and initial values are reachable");
        Check(Find<OptionButton>("CountryStatePortrait").IsVisibleInTree(), "portrait selector preserved");
        Click("CountryTabRegions");
        await Wait(.15);
        var region = world.NationByTag("SRB");
        var state = world.StatesOf(region).First();
        var count = Find<Label>("CountryRegionCount");
        var initial = count.Text;
        game.VerificationRecruitmentPick(region, state);
        Check(count.Text != initial && world.IsPaused, "region click changes the draft");
        await Wait(.2);
        await Capture("country-regions-" + language);
        game.VerificationRecruitmentPick(region, state);
        Check(count.Text == initial, "a second click restores the region");
        Click("CountryPickRecipient");
        game.VerificationRecruitmentPick(region, state);
        Check(Find<LineEdit>("CountryRecipient").Text == "SRB", "receiver chosen from globe");
        Click("CountryTabIdentity");
        Click("CountryPickCapital");
        game.VerificationMarkCapital(other, world.StatesOf(other).First());
        Click("CountrySave");
        await Wait(.2);
        CheckSavedCountryCapital(game, other);
        game.Call("CloseAuthorWindow", false);
        await Wait(.1);
    }

    private void CheckCountryMapInput(DealOrForceGame game, Campaign world)
    {
        Check(game.VerificationGlobe.CountrySelectionOnly && !game.VerificationGlobe.LoadingInputBlocked &&
            world.IsPaused, "map input is dedicated to a paused editor");
    }

    private void CheckSavedCountryCapital(DealOrForceGame game, Nation other)
    {
        var saved = game.VerificationEditedCountry(other.Tag);
        Check(saved is not null && saved.Ownership.Count == 0 && saved.CapitalLatitude == 44.25f &&
            saved.CapitalLongitude == 19.5f, "only the selected mod receives new coordinates");
    }

    // The workshop can also be opened above a running game. The historical draft
    // must not replace the live campaign, even if its content layer differs.
    private async Task VerifyInGameDraft(DealOrForceGame game, Campaign world, ulong before)
    {
        var history = ScenarioHistory.Folder;
        var mapId = MapCatalog.ActiveMapId;
        game.VerificationOpenScenarioLibrary();
        await Wait(.5);
        var browser = game.FindChild("ScenarioList", true, false);
        var bookmarks = browser.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(b => b.HasMeta("scenario_id")).ToDictionary(b => b.GetMeta("scenario_id").AsString());
        var selected = bookmarks.ContainsKey("1619") ? "1619" : "1986";
        bookmarks[selected].EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        var edit = (Button)game.FindChild("EditSelectedScenario", true, false);
        Check(edit.IsVisibleInTree() && !edit.Disabled, "historical draft available from the in-game workshop");
        edit.EmitSignal(BaseButton.SignalName.Pressed);
        for (int i = 0; i < 450 && game.FindChild("MapScenarioLoading", true, false) is not null; i++)
            await Wait(.2);
        await Wait(.6);
        var editor = game.FindChild("MapScenarioPicker", true, false) as OptionButton;
        CheckHistoricalDraft(editor, selected);
        CheckUnchangedMap(game, world, before, (history, mapId));
        await Capture("workshop-historical-draft");
    }

    private void CheckHistoricalDraft(OptionButton editor, string selected)
    {
        Check(editor is { Selected: >= 0 } && editor.GetItemMetadata(editor.Selected).AsString() == selected,
            "in-game workshop opens the selected historical scenario");
    }

    private void CheckUnchangedMap(DealOrForceGame game, Campaign world, ulong before,
        (string History, string MapId) catalogues)
    {
        var (history, mapId) = catalogues;
        Check(ReferenceEquals(game.VerificationWorld, world) && world.IsPaused &&
            ScenarioHistory.Folder == history && MapCatalog.ActiveMapId == mapId && before == CampaignFingerprint.Of(world),
            "historical draft preserves the live world, its clock and catalogues");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationMarkCapital(Nation nation, ScenarioState state) =>
        OnCountryPicked(new GlobePick(nation, state, -1, 44.25f, 19.5f));
}

public sealed partial class GlobePresentation
{
    internal Nation VerificationClickOtherCountry(string tag)
    {
        for (var y = .4f; y < .85f; y += .055f)
            for (var x = .38f; x > .06f; x -= .03f)
            {
                var point = Size * new Vector2(x, y);
                if (TryClickNeighbour(point, tag) is { } n) return n;
            }
        return null;
    }

    private Nation TryClickNeighbour(Vector2 point, string tag)
    {
        if (TryPick(point, out var pick, updateSelection: false) && pick.Nation is { } n)
        {
            if (n.Tag != tag && TryDispatchPrimaryClick(point, 100)) return n;
        }
        return null;
    }
}
