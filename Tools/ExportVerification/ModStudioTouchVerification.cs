using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal bool VerificationStudioDirty => _authorDirty;
}

public partial class ExportVerification
{
    private async Task VerifyModStudioTouch(MainMenuScene menu)
    {
        Check(HasIsolatedDocuments, "Mod Studio verification uses an isolated documents directory");
        if (!HasIsolatedDocuments) return;
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
        }

        // A real multi-record mod with an additional option and an independently
        // translated answer. No package is activated and no campaign is started.
        var root = Path.Combine(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS")!,
            "isolated-studio-" + Guid.NewGuid().ToString("N"));
        var seed = ModStudioDocument.CreateFromTemplate(ModStudioCategory.Event, "port_vote", "Port council");
        seed.SetField("title_ru", "Портовый совет");
        seed.SetField("opt1_label_ru", "Открыть порт");
        var file = seed.SaveToMod(root);
        var original = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        original["port_vote"]!["options"]!.AsArray().Add(JsonNode.Parse("""{"title":"Postpone","effects":{"prestige":1}}"""));
        original["other_vote"] = JsonNode.Parse("""{"weight":3,"title":"Other vote","options":[]}""");
        var source = original.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(file, source);
        static void Press(Node parent, string name) =>
            ((Button)parent.FindChild(name, true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        Press(menu, "ScenariosEditor");
        await Wait(.5);
        Press(menu, "OpenModContentStudio");
        await Wait(.4);
        var host = menu.FindChild("FrontWorkshop", true, false) as DealOrForceGame;
        Check(host is not null && host.VerificationWorld is null, "mod studio opens directly from the menu");
        if (host is null) return;
        host.VerificationAuthorRoot(root);
        Press(host, "StudioCategory_Event");
        await Wait(.2);
        T Find<T>(string name) where T : Control => host.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing Mod Studio control " + name);
        var tabs = Find<TabContainer>("ModStudioTabs");
        var editor = Find<CodeEdit>("LiveJsonPreview");
        var form = Find<ScrollContainer>("GuidedForm");
        var save = Find<Button>("ModStudioSave");
        var load = Find<Button>("ModStudioLoadSaved");
        var reset = Find<Button>("ModStudioResetForm");
        var viewport = host.GetViewport();
        void Click(Control control, Vector2? local = null)
        {
            var point = control.GetGlobalTransformWithCanvas() * (local ?? control.Size * .5f);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                Pressed = false }, true);
        }
        async Task Tab(int index)
        {
            var bar = tabs.GetTabBar();
            Click(bar, bar.GetTabRect(index).GetCenter());
            await Wait(.2);
            Check(tabs.CurrentTab == index, "visible studio tab can be selected " + index);
        }
        async Task ReplaceJson(string text)
        {
            editor.GrabFocus();
            editor.SelectAll();
            editor.InsertTextAtCaret(text);
            await Wait(.2);
        }

        GD.Print($"MOD_STUDIO lang={Loc.Language} touch={Platform.PlatformProfile.Current.IsTouchPrimary} " +
            $"canvas={viewport.GetVisibleRect().Size} form={form.GetGlobalRect()} tabs={tabs.GetGlobalRect()} " +
            $"load={load.GetGlobalRect()} save={save.GetGlobalRect()}");
        CheckFits(save, "studio save");
        CheckFits(load, "studio open");
        CheckFits(tabs, "studio tabs");
        Check(form.Size.Y >= 200 && form.Size.X >= 290, "guided form has usable space");
        Click(load);
        await Wait(.3);
        Check(!host.VerificationStudioDirty && reset.Disabled && JsonNode.DeepEquals(original, JsonNode.Parse(editor.Text)),
            "opening the bundle does not register a raw override or unsaved changes");
        await Tab(1);
        await Tab(0);
        Check(!host.VerificationStudioDirty, "switching preview tabs leaves the clean draft untouched");
        await Capture("mod-studio-form");
        if (Platform.PlatformProfile.Current.IsTouchPrimary)
        {
            var scroll = Find<ScrollContainer>("ModStudioCategoryScroll");
            var button = Find<Button>("StudioCategory_Event");
            var start = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            var step = new Vector2(0, -14);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start, Pressed = true }, true);
            for (var i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start + step * 6, Pressed = false }, true);
            await Wait(.3);
            Check(scroll.ScrollVertical > 0 && !host.VerificationStudioDirty && JsonNode.DeepEquals(original, JsonNode.Parse(editor.Text)),
                "swiping a category scrolls the rail without replacing the open document");
        }

        await Tab(1);
        await ReplaceJson("{");
        Check(host.VerificationStudioDirty && save.Disabled && !reset.Disabled, "incomplete JSON blocks saving");
        await Tab(0);
        var recovery = Find<Button>("ModStudioEditJson");
        CheckFits(recovery, "JSON recovery");
        Check(Find<Label>("ModStudioRawIssue").Text == Loc.Get("studio.care.invalid_raw") &&
            !Loc.Get("studio.care.invalid_raw").StartsWith("studio.", StringComparison.Ordinal),
            "guided form explains how to recover in the current language");
        await Capture("mod-studio-recovery");
        Click(recovery);
        await Wait(.2);
        Check(tabs.CurrentTab == 1 && editor.Text == "{", "recovery returns to the intact JSON draft");
        Click(reset);
        await Wait(.2);
        Check(!host.VerificationStudioDirty && reset.Disabled && JsonNode.DeepEquals(original, JsonNode.Parse(editor.Text)),
            "reset restores a clean document with its extra records");
        await Tab(0);
        var title = Find<LineEdit>("StudioField_title");
        title.Text = "Open port council";
        title.EmitSignal(LineEdit.SignalName.TextChanged, title.Text);
        var translations = Find<CheckBox>("ModStudioWriteLocStubs");
        translations.ButtonPressed = false;
        Check(save.Disabled, "the editor will not discard pending translations when sidecars are disabled");
        translations.ButtonPressed = true;
        await Tab(1);

        var vote = original["port_vote"]!;
        vote["weight"] = 1.75;
        vote["options"]![0]!["ai_weight"] = 7;
        await ReplaceJson(original.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        await Tab(0);
        var weight = Find<SpinBox>("StudioField_weight");
        var label = Find<LineEdit>("StudioField_opt1_label_ru");
        Check(!save.Disabled && Math.Abs(weight.Value - 1.75) < 1e-6 && label.Text == "Открыть порт",
            "the form reflects JSON changes and keeps the separate Russian option");
        Check(Math.Abs(Find<SpinBox>("StudioField_opt2_gdp_share").Value + .002) < 1e-7,
            "small effects survive the form step size");
        form.EnsureControlVisible(weight);
        await Wait(.15);
        Check(form.GetGlobalRect().Grow(1).Encloses(weight.GetGlobalRect()), "event weight is reachable by scrolling");
        weight.Value = 2.375;
        vote["weight"] = 2.375;
        await Wait(.2);
        Check(JsonNode.DeepEquals(original, JsonNode.Parse(editor.Text)), "editing one number keeps the JSON additions and other record");
        await Capture("mod-studio-guided");
        Click(save);
        await Wait(.25);
        Check(!host.VerificationStudioDirty && JsonNode.DeepEquals(original, JsonNode.Parse(File.ReadAllText(file))) &&
            File.Exists(file + ".bak") && File.ReadAllText(file + ".bak") == source,
            "save publishes the edited bundle and backs up the original");
        var ru = Path.Combine(root, "localization", "russian", Path.GetFileName(file));
        var en = Path.Combine(root, "localization", "english", Path.GetFileName(file));
        Check(JsonNode.Parse(File.ReadAllText(en))!["studio.ev.port_vote.title"]!.GetValue<string>() == "Open port council" &&
            reset.Disabled, "saving after a JSON edit retains pending form translations and commits the new baseline");
        Check(JsonNode.Parse(File.ReadAllText(ru))!["studio.ev.port_vote.opt1"]!.GetValue<string>() == "Открыть порт",
            "saving from the form leaves Russian option text intact");
        await Tab(1);
        await Capture("mod-studio-saved");
        Press(host, "WorkshopScenarios");
        await Wait(.4);
        Check(menu.FindChild("FrontWorkshop", true, false) is null, "saved studio closes without a false discard prompt");
    }
}
