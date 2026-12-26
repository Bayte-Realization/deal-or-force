using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyOneReform(MainMenuScene menu)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        Check(HasIsolatedDocuments && Path.IsPathFullyQualified(documents), "one reform uses isolated documents");
        if (!HasIsolatedDocuments || !Path.IsPathFullyQualified(documents)) return;
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
        }

        var root = ScenarioLibrary.SafePath(documents, "reform-" + Guid.NewGuid().ToString("N"));
        var run = new ReformProbe(this, menu, root);
        await run.Open();
        await run.Settings();
        await run.Save();
        await run.ContinueEditing();
    }

    private sealed class ReformProbe(ExportVerification owner, MainMenuScene menu, string root)
    {
        private const string Id = "weeknight_review";
        private string Package => Path.Combine(root, "packages", Id);
        private string EventPath => Path.Combine(Package, "events", "99_studio_" + Id + ".json");
        private DealOrForceGame Host => Field<DealOrForceGame>("FrontWorkshop");
        private T Field<T>(string name) where T : Control => menu.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing reform control " + name);

        private async Task Press(string name)
        {
            var button = Field<Button>(name);
            owner.CheckFits(button, name);
            var view = button.GetViewport();
            var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            owner.Check(!button.Disabled && button.IsVisibleInTree(), name + " accepts input");
            foreach (var down in new[] { true, false })
                view.PushInput(new InputEventMouseButton
                {
                    Position = point, Pressed = down, ButtonIndex = MouseButton.Left,
                    ButtonMask = down ? MouseButtonMask.Left : 0
                }, true);
            await owner.Wait(.24);
        }

        private void Enter(string name, string text)
        {
            var field = Field<LineEdit>(name);
            owner.CheckFits(field, name);
            field.Text = text;
            field.EmitSignal(LineEdit.SignalName.TextChanged, text);
        }

        private void Select(string name, int index)
        {
            var choice = Field<OptionButton>(name);
            owner.CheckFits(choice, name);
            choice.Select(index);
            choice.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
        }

        internal async Task Open()
        {
            Field<Button>("ScenariosEditor").EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.5);
            Field<Button>("OpenModContentStudio").EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.4);
            Host.VerificationAuthorRoot(root);
            owner.Check(Host.VerificationWorld is null && !Host.VerificationStudioDirty,
                "the editor opens without creating a world or a dirty document");
            await Press("StudioToolReform");
            owner.Check(!Host.VerificationStudioDirty && Field<LineEdit>("ReformEnglish").Text.Length > 0 &&
                Field<LineEdit>("ReformRussian").Text.Length > 0, "the fresh bilingual form is clean");
            var body = Field<ScrollContainer>("ReformBody").GetGlobalRect().Grow(1);
            foreach (var name in new[] { "ReformId", "ReformCountry", "ReformGrant", "ReformAi", "ReformFull" })
                owner.Check(body.Encloses(Field<Control>(name).GetGlobalRect()), name + " is in the visible form");
            await owner.Capture("one-reform-start");
        }

        internal async Task Settings()
        {
            Enter("ReformSearch", "UNKNOWN_TAG");
            owner.Check(Field<Button>("ReformCreate").Disabled, "no country match prevents an accidental publication");
            Enter("ReformSearch", "KOR");
            owner.Check(Field<OptionButton>("ReformCountry").Text.Contains("KOR"), "typing a tag chooses the matching country");
            Enter("ReformId", "year_of_elections_2024");
            await Press("ReformCheck");
            var note = Field<Label>("ReformStatus");
            owner.Check(note.Text.Contains("60_dated_history.json") && !note.Text.Contains(root) && !Directory.Exists(Package),
                "a native event ID shows a relative conflict before writing");
            await owner.Capture("one-reform-conflict");
            Enter("ReformId", Id);
            Enter("ReformEnglish", "Lessons at the depot");
            Enter("ReformRussian", "Курсы в депо");
            Select("ReformGrant", 2);
            Select("ReformAi", 0);
            owner.Check(Field<Label>("ReformFull").Text.Contains("3%") && Host.VerificationStudioDirty,
                "the grant preview and unsaved state update together");
            await Press("ReformCheck");
            owner.Check(note.Text.Contains("99_studio_" + Id) && !Directory.Exists(Package),
                "checking lists the target event and writes nothing");
        }

        internal async Task Save()
        {
            await Press("ReformCreate");
            owner.Check(!Host.VerificationStudioDirty && File.Exists(EventPath) &&
                Directory.GetFiles(Package, "*", SearchOption.AllDirectories).Length == 4,
                "one action creates the four native files and clears the dirty state");
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Package, "manifest.json")))!;
            owner.Check(!manifest["enabled"]!.GetValue<bool>() && EventCatalog.Find(Id) is null && Host.VerificationWorld is null,
                "creation leaves the mod off and the live catalogue intact");
            var authored = File.ReadAllText(EventPath);
            var body = JsonNode.Parse(authored)![Id]!;
            owner.Check(body["trigger"]!["tags"]![0]!.GetValue<string>() == "KOR" &&
                body["ai_option"]!.GetValue<int>() == 0 && body["options"]!.AsArray().Count == 2,
                "the game file contains the selected country, AI option and both choices");
            await owner.Capture("one-reform-saved");
            File.WriteAllText(EventPath, authored.Replace("\"KOR\"", "\"BAD_TAG\""));
            await Press("ReformCheck");
            var report = Field<Label>("ReformStatus").Text;
            owner.Check(report.Contains("BAD_TAG") && report.Contains(Path.GetFileName(EventPath)) && !report.Contains(root),
                "checking a hand edit names the bad reference without exposing a host path");
            File.WriteAllText(EventPath, authored);
            await Press("ReformCheck");
            owner.Check(!Field<Label>("ReformStatus").Text.Contains("BAD_TAG"), "checking again sees the repaired file");
        }

        internal async Task ContinueEditing()
        {
            await Press("ReformOpen");
            owner.Check(Field<LineEdit>("StudioField_title_ru").Text == "Курсы в депо" &&
                Field<LineEdit>("StudioField_title").Text == "Lessons at the depot",
                "ordinary Event Studio opens the new document with both languages");
            Enter("StudioField_title", "Lessons after work");
            await Press("ModStudioSave");
            var key = "studio.ev." + Id + ".title";
            string Translation(string language) => JsonNode.Parse(File.ReadAllText(Path.Combine(Package, "localization",
                language, Path.GetFileName(EventPath))))![key]!.GetValue<string>();
            owner.Check(Translation("english") == "Lessons after work" && Translation("russian") == "Курсы в депо" &&
                File.Exists(EventPath + ".bak") && File.ReadAllText(EventPath).Contains("state.literacy"),
                "the normal save keeps the extra effect, backup and untranslated sibling");
            await owner.Capture("one-reform-studio");
            await Press("WorkshopScenarios");
            owner.Check(menu.FindChild("FrontWorkshop", true, false) is null, "saved Studio returns without a false discard prompt");
        }
    }
}
