using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private static string WorkshopRoot => Path.Combine(GamePaths.Mods, "editor_workspace");

    private async Task<WorkshopProbe> PrepareScenarioWorkshop(MainMenuScene menu)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        var isolated = HasIsolatedDocuments && Path.IsPathFullyQualified(documents) &&
            Path.GetFullPath(WorkshopRoot).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(documents)) +
                Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison);
        Check(isolated, "scenario workshop verification requires isolated documents");
        if (!isolated) return null;
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
        }

        return new WorkshopProbe(this, menu);
    }

    private async Task VerifyScenarioRevenue(MainMenuScene menu)
    {
        var probe = await PrepareScenarioWorkshop(menu);
        if (probe is not null) await probe.Revenue();
    }

    private sealed partial class WorkshopProbe
    {
        private string OpeningYear { get; set; } = "2024";

        internal async Task Revenue()
        {
            OpeningYear = System.Environment.GetEnvironmentVariable("DOF_WORKSHOP_YEAR") ?? "1619";
            var tag = OpeningYear switch
            {
                "1619" => "HAB", "1854" => "GBR", "2024" => "KOR",
                _ => throw new ArgumentOutOfRangeException(nameof(OpeningYear))
            };
            await Open();
            Enter("HistorySheetCountrySearch", tag);
            var sheet = Find<ScrollContainer>("HistorySheetBody");
            var field = Find<LineEdit>("HistoryRate_corporate_tax");
            owner.Check(!field.IsVisibleInTree(), "revenue starts folded");
            await ToggleIncome(sheet);
            var actor = Find<Label>("HistorySheetActor");
            var partner = Find<Label>("HistorySheetPair");
            owner.Check(!partner.IsVisibleInTree(), "partner selector is hidden");
            owner.Check(sheet.GetGlobalRect().Grow(1).Encloses(actor.GetGlobalRect()), "country remains visible");
            owner.Check(actor.GlobalPosition.X < field.GlobalPosition.X, "income opens beside the country");
            await InspectRates(sheet);
            sheet.EnsureControlVisible(field);
            await owner.Wait(.15);
            await ApplyAndReset(field);
            await ToggleIncome(sheet);
            owner.Check(!field.IsVisibleInTree() && partner.IsVisibleInTree(), "toggle restores relations");
        }

        private async Task ToggleIncome(ScrollContainer sheet)
        {
            const string button = "HistoryRevenue";
            sheet.EnsureControlVisible(Find<Button>(button));
            await owner.Wait(.15);
            await Click(button);
        }

        private async Task ApplyAndReset(LineEdit field)
        {
            var original = field.PlaceholderText;
            Enter(field.Name.ToString(), "9,25");
            await Click("HistorySourceValidate");
            owner.Check(field.Text == 9.25f.ToString("0.##", Loc.Culture), "fractional percent survives apply");
            await owner.Capture("scenario-revenue-" + OpeningYear);
            Enter(field.Name.ToString(), "");
            await Click("HistorySourceValidate");
            owner.Check(field.Text.Length == 0 && field.PlaceholderText == original &&
                Find<Label>("HistorySourceStatus").Text == Loc.Get("scenario.sheet.applied"),
                "clearing restores inheritance without publishing");
        }

        private async Task InspectRates(ScrollContainer sheet)
        {
            var lines = ScenarioHistoryDraft.RevenueLines.ToArray();
            owner.Check(lines.Length == 5, "all five editable revenue lines");
            foreach (var line in lines)
            {
                var field = Find<LineEdit>("HistoryRate_" + line.Id);
                var label = Find<Label>("HistoryRateLabel_" + line.Id);
                var name = Loc.Get(OpeningYear == "2024" ? line.Name : line.HistoricalName);
                sheet.EnsureControlVisible(field.GetParent<Control>());
                await owner.Wait(.1);
                var area = sheet.GetGlobalRect().Grow(1);
                owner.Check(field.IsVisibleInTree() && field.Size.Y >= 34 && area.Encloses(field.GetGlobalRect()) &&
                    area.Encloses(label.GetGlobalRect()), "reachable label and input for " + line.Id);
                owner.Check(field.Text.Length == 0 && field.PlaceholderText.Length > 0 &&
                    label.Text.Contains(name, StringComparison.Ordinal), "inherited, era-specific " + line.Id);
            }
        }
    }
}
