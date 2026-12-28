using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyScenarioWorkshop(MainMenuScene menu)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        var root = Path.Combine(GamePaths.Mods, "editor_workspace");
        var isolated = HasIsolatedDocuments && Path.IsPathFullyQualified(documents) &&
            Path.GetFullPath(root).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(documents)) +
                Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison);
        Check(isolated, "scenario workshop verification requires isolated documents");
        if (!isolated) return;
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
        }

        var probe = new WorkshopProbe(this, menu);
        await probe.Open();
        await probe.Patronage();
        await probe.LatePartners();
        await probe.SetUpCountry();
        await probe.EditRelations();
        await probe.EditTerms();
        await probe.Browse();
        await probe.Translate();
        await probe.RoundTrip(root);
    }

    private sealed partial class WorkshopProbe(ExportVerification owner, MainMenuScene menu)
    {
        private T Find<T>(string name) where T : Control => menu.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing workshop control " + name);

        private DealOrForceGame Host => Find<DealOrForceGame>("FrontWorkshop");

        private async Task Click(string name)
        {
            var control = Find<BaseButton>(name);
            owner.CheckFits(control, name);
            owner.Check(control.IsVisibleInTree() && !control.Disabled, name + " is interactive");
            var point = control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
            var view = control.GetViewport();
            view.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            view.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                Pressed = false }, true);
            await owner.Wait(.2);
        }

        private void Enter(string name, string text)
        {
            var field = Find<LineEdit>(name);
            field.Text = text;
            field.EmitSignal(LineEdit.SignalName.TextChanged, text);
        }

        private void Brief(string name, string text)
        {
            var field = Find<TextEdit>(name);
            field.Text = text;
            field.EmitSignal(TextEdit.SignalName.TextChanged);
        }

        private void Select(string name, string prefix)
        {
            var control = Find<OptionButton>(name);
            var index = Enumerable.Range(0, control.ItemCount).Single(i =>
                control.GetItemText(i).StartsWith(prefix, StringComparison.Ordinal));
            control.Select(index);
            control.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
        }

        private async Task<Button> Card(string id)
        {
            for (var i = 0; i < 80 && menu.FindChild("ScenarioList", true, false) is null; i++) await owner.Wait(.1);
            await owner.Wait(.25);
            return Find<ScrollContainer>("ScenarioList").FindChildren("*", "Button", true, false)
                .OfType<Button>().Single(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == id);
        }

        internal async Task Open()
        {
            Find<Button>("ScenariosEditor").EmitSignal(BaseButton.SignalName.Pressed);
            (await Card("2024")).EmitSignal(BaseButton.SignalName.Pressed);
            await owner.Wait(.2);
            owner.Check(Find<Button>("EditScenarioHistory").Text == Loc.Get("scenario.sheet.editor"),
                "the country and history action is translated");
            await Click("EditScenarioHistory");
            owner.Check(Host.VerificationWorld is null, "country sheet opens without building a campaign");
            var panel = Find<ScrollContainer>("HistorySheetBody");
            owner.Check(panel.IsVisibleInTree(), "country sheet is the first page");
            foreach (var suffix in new[] { "Country", "CountrySearch", "Cash", "Tax", "Debt", "Army", "Seat",
                "Partner", "PartnerSearch", "Kind", "Title", "Add", "Edit", "Existing", "Remove", "File" })
            {
                var control = Find<Control>("HistorySheet" + suffix);
                owner.Check(panel.GetGlobalRect().Grow(1).Encloses(control.GetGlobalRect()) && control.Size.Y >= 34,
                    suffix + " is visible and reachable without scrolling");
            }
            await owner.Capture("scenario-workshop-open");
        }

        internal async Task SetUpCountry()
        {
            Enter("HistorySheetCountrySearch", "KOR");
            owner.Check(Find<LineEdit>("HistorySheetArmy").Text == "500000", "tag search reads the original army figure");
            Enter("HistorySheetCash", "145,75");
            Enter("HistorySheetDebt", "56.5");
            Enter("HistorySheetArmy", "76543");
            Enter("HistorySheetTax", "90");
            await Click("HistorySourceSave");
            owner.Check(string.IsNullOrEmpty(Host.SavedSourceId) &&
                Find<Label>("HistorySourceStatus").Text == Loc.Get("scenario.sheet.bad_tax"),
                "invalid tax preserves all edits and creates no copy");
            Enter("HistorySheetTax", "41");
            await Click("HistorySheetSeat");
            owner.Check(Find<Button>("HistorySheetSeat").Disabled, "Korea is the selected seat");
        }

        internal async Task EditRelations()
        {
            Enter("HistorySheetPartnerSearch", "JPN");
            await Click("HistorySheetAdd");
            owner.Check(Find<Button>("HistorySheetAdd").Disabled && !Find<Button>("HistorySheetRemove").Disabled,
                "a pact cannot be added twice");
            await Click("HistorySheetRemove");
            await Click("HistorySheetAdd");
            await owner.Capture("scenario-workshop-pact");
            await Click("HistorySheetFile");
            owner.Check(Find<CodeEdit>("HistorySourceCode").GetSelectedText() == "[\"KOR\",\"JPN\"]",
                "Open file selects the pact and skips an earlier unrelated guarantee");
        }

        internal async Task EditTerms()
        {
            await Click("HistorySheet");
            Select("HistorySheetExisting", Loc.Get("scenario.sheet.guarantee") + " · USA");
            await owner.Wait(.25);
            owner.Check(Find<LineEdit>("HistoryTie_to").Text.Contains("KOR") &&
                Find<LineEdit>("HistoryTie_to").Text.Contains("JPN"), "country list leads straight to a shared guarantee");
            await Click("HistoryTieLeave");
            owner.Check(Find<Control>("HistoryTies").Visible, "removing one recipient requires confirmation");
            await owner.Capture("scenario-workshop-guarantee");
            await Click("HistoryTieCancel");
            Enter("HistorySheetPartnerSearch", "PRK");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.tension"));
            await Click("HistorySheetEdit");
            owner.Check(Find<LineEdit>("HistoryTie_tension").Text == "66" &&
                Find<LineEdit>("HistoryTie_grievance").Text == "20 / 20", "existing tension is read from the original history");
            Enter("HistoryTie_grievance", "8 / 31");
            Enter("HistoryTie_tension", "101");
            await Click("HistorySourceValidate");
            owner.Check(Find<Control>("HistoryTies").IsVisibleInTree() && Find<LineEdit>("HistoryTie_grievance").Text == "8 / 31" &&
                string.IsNullOrEmpty(Host.SavedSourceId), "a bad value keeps the rest of the draft without publishing");
            Enter("HistoryTie_tension", "62");
            await owner.Capture("scenario-workshop-tension");
            await Click("HistoryTieBack");
            await Click("HistorySheetEdit");
            owner.Check(Find<LineEdit>("HistoryTie_tension").Text == "62" &&
                Find<LineEdit>("HistoryTie_grievance").Text == "8 / 31", "directional values read back after apply");
            await Click("HistoryTieCancel");
            Enter("HistorySheetPartnerSearch", "JPN");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.access"));
            await Click("HistorySheetAdd");
            await Click("HistoryTieFlip");
            owner.Check(Find<Label>("HistoryTieParties").Text.StartsWith("JPN", StringComparison.Ordinal), "swap shows the new granting country");
            await Click("HistoryTieBack");
            Select("HistorySheetKind", Loc.Get("scenario.sheet.trade"));
            await Click("HistorySheetAdd");
            Enter("HistoryTie_cuts", "0,25 / 0.75");
            Enter("HistoryTie_years", "3");
            Enter("HistoryTie_goods_first", "Oil, Steel");
            Enter("HistoryTie_goods_second", "Energy");
            await owner.Wait(.15);
            var scroll = Find<ScrollContainer>("HistoryTieScroll");
            owner.Check(scroll.GetGlobalRect().Grow(1).Encloses(Find<LineEdit>("HistoryTie_goods_second").GetGlobalRect()),
                "both tariff baskets are visible at once");
            await owner.Capture("scenario-workshop-trade");
            await Click("HistoryTieBack");
            await Click("HistorySheetEdit");
            owner.Check(Find<LineEdit>("HistoryTie_years").Text == "3" && Find<OptionButton>("HistoryTieList").ItemCount >= 3,
                "different kinds of commitments coexist between the same pair");
            await Click("HistoryTieFile");
            owner.Check(Find<CodeEdit>("HistorySourceCode").GetSelectedText().Contains("\"goods_first\""),
                "source points to this row even when several relations exist");
        }

        internal async Task Browse()
        {
            Select("HistorySourceCategory", Loc.Get("scenario.sheet.states"));
            Select("HistorySourceFile", "SRB.json");
            await owner.Wait(.2);
            owner.Check(Find<Label>("HistorySourcePath").Text.EndsWith("/SRB.json", StringComparison.Ordinal) &&
                Find<Label>("HistorySourceHint").Text == Loc.Get("scenario.sheet.inherited_hint"),
                "a region template is marked as inherited");
            await owner.Capture("scenario-workshop-states");
            await Click("HistorySheet");
            await Click("HistorySourceNeutral");
            owner.Check(Find<Button>("HistorySheetAdd").Disabled && Find<Button>("HistorySheetRemove").Disabled &&
                Find<Label>("HistorySheetRelation").Text == Loc.Get("scenario.sheet.neutral_action"),
                "neutral start protects stored agreements and explains how to change them");
            await owner.Capture("scenario-workshop-neutral");
        }

        private const string EnglishTitle = "Harbour council";
        private const string RussianTitle = "Совет гавани";
        private const string EnglishBrief = "Choose your first partner.";
        private const string RussianBrief = "Выберите первого партнёра.";

        internal async Task Translate()
        {
            await Click("HistoryLanguages");
            foreach (var name in new[] { "HistoryTitleEN", "HistoryTitleRU", "HistoryBriefEN", "HistoryBriefRU" })
            {
                var field = Find<Control>(name);
                owner.CheckFits(field, name);
                owner.Check(field.IsVisibleInTree() && field.Size.Y >= 34, name + " is readable");
            }
            Enter("HistoryTitleEN", EnglishTitle);
            Enter("HistoryTitleRU", RussianTitle);
            Brief("HistoryBriefEN", EnglishBrief);
            await Click("HistorySourceSave");
            owner.Check(string.IsNullOrEmpty(Host.SavedSourceId) &&
                Find<Label>("HistorySourceStatus").Text == Loc.Get("scenario.sheet.brief_required"),
                "an incomplete custom brief leaves the draft and source untouched");
            Brief("HistoryBriefRU", RussianBrief);
            await Click("HistorySourceValidate");
            owner.Check(Find<Label>("HistorySourceStatus").Text == Loc.Get("scenario.sheet.texts_valid"),
                "both languages validate together");
            await owner.Capture("scenario-workshop-texts");
        }

        internal async Task RoundTrip(string root)
        {
            await Click("HistorySourceSave");
            var id = Host.SavedSourceId;
            owner.Check(!string.IsNullOrEmpty(id), "a guided copy has a stable id");
            if (string.IsNullOrEmpty(id)) return;
            var manifest = Path.Combine(root, "scenarios", id, "scenario.json");
            var terms = Path.Combine(root, "history", "diplomacy", id, "zz_workshop.json");
            owner.Check(File.Exists(terms) && File.ReadAllText(terms).Contains("\"host\":\"JPN\"") &&
                File.ReadAllText(terms).Contains("\"trade_agreements\""), "the same native diplomacy file contains both new rows");
            owner.Check(File.Exists(Path.Combine(root, "history", "countries", id, "zz_workshop.json")) &&
                File.Exists(Path.Combine(root, "history", "units", id, "zz_workshop.json")),
                "the copy contains native country and personnel files");
            var data = ScenarioJsonFields.Object(File.ReadAllText(manifest));
            owner.Check(File.Exists(Path.Combine(root, "history", "states", id, "SRB.json")) &&
                !File.Exists(Path.Combine(root, "scenarios", id, "world.json")) &&
                data["history"]?.ToString() == id && !data.ContainsKey("workshop_history") && !data.ContainsKey("world"),
                "ordinary scenario has its own states, no snapshot and no workshop loader");
            await Click("WorkshopScenarios");
            owner.Check((await Card(id)).ButtonPressed, "the new bookmark stays selected");
            var russian = Loc.Language == "russian";
            owner.Check(Find<Label>("ScenarioDescription").Text.Contains(russian ? RussianBrief : EnglishBrief),
                "the local preview uses the new brief before package activation");
            await Click("EditScenarioHistory");
            owner.Check(Find<LineEdit>("HistorySourceName").Text == (russian ? RussianTitle : EnglishTitle),
                "the active-language scenario title is restored");
            owner.Check(Find<LineEdit>("HistorySheetTax").Text == "41" &&
                Find<LineEdit>("HistorySheetArmy").Text == "76543", "the reopened copy restores the visible figures");
            await RegionEdit();
            await Click("HistorySourceNeutral");
            Enter("HistorySheetPartnerSearch", "JPN");
            owner.Check(!Find<Button>("HistorySheetRemove").Disabled, "turning off neutrality restores the pact");
            CheckPatronRestored();
            await Click("HistoryLanguages");
            owner.Check(Find<LineEdit>("HistoryTitleEN").Text == EnglishTitle &&
                Find<LineEdit>("HistoryTitleRU").Text == RussianTitle, "both language files reopen together");
            Enter("HistoryTitleEN", EnglishTitle + " II");
            await Click("HistorySheet");
            await Click("HistorySourceSave");
            owner.Check(Host.SavedSourceId == id && File.Exists(manifest + ".bak"), "save-in-place keeps the id and backs up the manifest");
            var en = Path.Combine(root, ScenarioHistoryDraft.CaptionPath(id, "english"));
            var ru = Path.Combine(root, ScenarioHistoryDraft.CaptionPath(id, "russian"));
            owner.Check(File.Exists(en + ".bak") && File.ReadAllText(en).Contains(EnglishTitle + " II") &&
                !File.Exists(ru + ".bak") && File.ReadAllText(ru).Contains(RussianTitle),
                "only the edited translation is rewritten");
            owner.Check(File.Exists(Path.Combine(root, "history", "states", id, "zz_workshop.json")) &&
                File.Exists(Path.Combine(root, "history", "capitals", id, "zz_workshop.json")),
                "regional edits save to separate native state and capital files");
            await owner.Capture("scenario-workshop-reopened");
            await Click("WorkshopScenarios");
            owner.Check((await Card(id)).ButtonPressed, "no unsaved changes remain");
            await Click("EditScenarioHistory");
            await Click("HistoryRegions");
            Select("HistoryAreaRegions", "kr_42");
            owner.Check(Find<LineEdit>("HistoryAreaPopulation").Text == "3187100" &&
                Find<LineEdit>("HistoryAreaCapital").Text == "Northern port", "the new seat and population reopen together");
            await Click("WorkshopScenarios");
            owner.Check((await Card(id)).ButtonPressed, "browsing a saved region keeps its bookmark selected");
            VerifyPatronArchive(root, id);
        }

        private async Task RegionEdit()
        {
            await Click("HistoryRegions");
            Select("HistoryAreaRegions", "kr_42");
            var panel = Find<ScrollContainer>("HistoryAreaBody");
            foreach (var name in new[] { "Regions", "Population", "Literacy", "Urban", "Roads", "Industry",
                "Capital", "Latitude", "Longitude", "Undo", "Redo", "Source", "CapitalSource" })
            {
                var control = Find<Control>("HistoryArea" + name);
                owner.Check(control.IsVisibleInTree() && control.Size.Y >= 34 &&
                    panel.GetGlobalRect().Grow(1).Encloses(control.GetGlobalRect()), "region control visible: " + name);
            }
            owner.Check(Find<LineEdit>("HistoryAreaPopulation").Text == "3187089" &&
                Find<LineEdit>("HistoryAreaCapital").Text == "Seoul", "real state and capital figures load");
            Enter("HistoryAreaPopulation", "3187100");
            Enter("HistoryAreaLiteracy", "96");
            Enter("HistoryAreaRoads", "4");
            Enter("HistoryAreaIndustry", "2");
            Enter("HistoryAreaCapital", "Northern port");
            Enter("HistoryAreaLatitude", "94");
            await Click("HistorySourceValidate");
            owner.Check(Find<Label>("HistorySourceStatus").Text == Loc.Get("scenario.area.coordinates_error"),
                "invalid latitude keeps the whole edit pending");
            Enter("HistoryAreaLatitude", "37,5");
            Enter("HistoryAreaLongitude", "127.25");
            owner.Check(Find<Label>("HistoryAreaPreview").Text.Contains("3187089 → 3187100"),
                "the preview compares the regional change before applying it");
            await owner.Capture("scenario-workshop-region");
            await Click("HistorySourceValidate");
            await Click("HistoryAreaUndo");
            owner.Check(Find<LineEdit>("HistoryAreaPopulation").Text == "3187089" &&
                Find<LineEdit>("HistoryAreaCapital").Text == "Seoul", "undo restores the whole regional edit");
            await Click("HistoryAreaRedo");
            owner.Check(Find<LineEdit>("HistoryAreaPopulation").Text == "3187100" &&
                Find<LineEdit>("HistoryAreaCapital").Text == "Northern port", "redo reapplies both documents");
            await Click("HistoryAreaSource");
            owner.Check(Find<Label>("HistorySourcePath").Text.EndsWith("/zz_workshop.json", StringComparison.Ordinal) &&
                Find<CodeEdit>("HistorySourceCode").Text.Contains("3187100"), "regional source opens at the private change");
            await Click("HistorySheet");
        }
    }
}
