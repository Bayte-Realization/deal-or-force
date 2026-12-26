using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyScenarioBorders(MainMenuScene menu)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        var root = Path.Combine(GamePaths.Mods, "editor_workspace");
        var isolated = HasIsolatedDocuments && Path.IsPathFullyQualified(documents) &&
            Path.GetFullPath(root).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(documents)) +
                Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison);
        Check(isolated, "border editor uses isolated documents");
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
        await probe.Borders(root);
    }

    private sealed partial class WorkshopProbe
    {
        private Label BorderStatus => Find<Label>("HistorySourceStatus");
        private ScenarioMapCanvas BorderCanvas => Find<ScenarioMapCanvas>("HistoryBorderCanvas");

        private async Task BorderReady()
        {
            for (var index = 0; index < 180 && Find<OptionButton>("HistoryMapFormat").Disabled; index++) await owner.Wait(.1);
            await owner.Wait(.2);
            if (!BorderCanvas.IsVisibleInTree() || BorderCanvas.Surface is null)
                throw new InvalidOperationException("Border preview did not open: " + BorderStatus.Text);
        }

        private void MapChoice(string name, string map)
        {
            var picker = Find<OptionButton>(name);
            var position = Enumerable.Range(0, picker.ItemCount).Single(index => picker.GetItemMetadata(index).AsString() == map);
            picker.Select(position);
            picker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)position);
        }

        private async Task<int> OpenIceland()
        {
            Enter("HistorySheetCountrySearch", "ISL");
            await Click("HistoryBorders");
            await BorderReady();
            if (BorderCanvas.Surface.MapId != MapCatalog.StandardId)
            {
                MapChoice("HistoryMapFormat", MapCatalog.StandardId);
                await BorderReady();
            }
            var province = BorderCanvas.SelectedProvince;
            owner.Check(province > 0 && BorderCanvas.Draft is null && Host.VerificationWorld is null,
                "a native Icelandic province opens without creating a world or attaching a snapshot");
            owner.Check(Find<OptionButton>("HistoryOwner").Text.StartsWith("ISL", StringComparison.Ordinal),
                "the selected island reads its opening owner");
            return province;
        }

        internal async Task Borders(string root)
        {
            var current = MapCatalog.ActiveMapId;
            var count = ProvinceOwnership.Count;
            var province = await OpenIceland();
            var view = Find<ScrollContainer>("HistoryBorderForm").GetGlobalRect().Grow(1);
            foreach (var name in new[] { "HistoryProvince", "HistoryOwner", "HistoryController",
                         "HistoryBorderUndo", "HistoryBorderRedo", "HistoryBorderSource", "HistoryPreviewTransfer" })
            {
                var control = Find<Control>(name);
                owner.Check(control.IsVisibleInTree() && view.Encloses(control.GetGlobalRect()) && control.Size.Y >= 34,
                    name + " is reachable alongside the canvas");
            }
            owner.Check(BorderCanvas.Size.X >= 450 && BorderCanvas.Size.Y >= 220, "the map has room for a phone tap");
            await Click("HistoryBorderOut");
            await Click("HistoryBorderIn");
            PressEventControl(Host, BorderCanvas);
            await owner.Wait(.2);
            owner.Check(BorderCanvas.SelectedProvince == province && Find<Button>("HistoryBorderUndo").Disabled,
                "tapping the focused province only selects it");
            await owner.Capture("scenario-borders-open");
            Enter("HistoryOwnerSearch", "DNK");
            Enter("HistoryControllerSearch", "NOR");
            await owner.Wait(.2);
            var comparison = Find<Label>("HistoryBorderComparison");
            owner.Check(comparison.Text.Contains("ISL") && comparison.Text.Contains("DNK") &&
                comparison.Text.Contains("NOR") && comparison.Text.Contains('→'), "the draft previews distinct owner and controller changes");
            await owner.Capture("scenario-borders-before");
            await Click("HistorySourceValidate");
            await Click("HistoryBorderUndo");
            owner.Check(Find<OptionButton>("HistoryOwner").Text.StartsWith("ISL", StringComparison.Ordinal),
                "Undo restores the untouched island");
            await Click("HistoryBorderRedo");
            owner.Check(Find<OptionButton>("HistoryController").Text.StartsWith("NOR", StringComparison.Ordinal),
                "Redo restores who controls it");
            await CopyBorders();
            await Click("HistoryBorderSource");
            owner.Check(Find<CodeEdit>("HistorySourceCode").Text.Contains(province + ";DNK;NOR"),
                "the exact standard CSV row is visible in the source editor");
            await owner.Capture("scenario-borders-file");
            await Click("HistorySourceSave");
            var id = Host.SavedSourceId;
            if (string.IsNullOrEmpty(id)) throw new InvalidOperationException("Border save failed: " + BorderStatus.Text);
            var folder = ScenarioHistorySource.PathIn(root, "history/provinces/" + id);
            owner.Check(new[] { MapCatalog.StandardId, MapCatalog.CompactId }.All(map =>
                File.ReadAllText(Path.Combine(folder, map, ScenarioBorderTable.Name)).Contains(";DNK;NOR")) &&
                !File.Exists(Path.Combine(root, "scenarios", id, "world.json")), "the two map-specific tables publish without a world snapshot");
            await Click("WorkshopScenarios");
            owner.Check((await Card(id)).ButtonPressed, "the saved bordered copy is selected");
            await Click("EditScenarioHistory");
            await Click("HistoryBorders");
            await BorderReady();
            MapChoice("HistoryMapFormat", MapCatalog.StandardId);
            await BorderReady();
            Enter("HistoryProvince", province.ToString());
            await Click("HistoryProvinceFind");
            owner.Check(Find<OptionButton>("HistoryOwner").Text.StartsWith("DNK", StringComparison.Ordinal) &&
                Find<OptionButton>("HistoryController").Text.StartsWith("NOR", StringComparison.Ordinal) &&
                Host.VerificationWorld is null && ProvinceOwnership.Count == count && MapCatalog.ActiveMapId == current,
                "the same province reopens with both tags while the active map and global table stay intact");
            await owner.Capture("scenario-borders-reopened");
            await Click("WorkshopScenarios");
        }

        private async Task CopyBorders()
        {
            MapChoice("HistoryBorderTarget", MapCatalog.CompactId);
            await Click("HistoryPreviewTransfer");
            var panel = Find<VBoxContainer>("HistoryTransferReview");
            for (var i = 0; i < 180 && Find<OptionButton>("HistoryMapFormat").Disabled; i++) await owner.Wait(.1);
            if (!panel.IsVisibleInTree()) throw new InvalidOperationException("Transfer review unavailable: " + BorderStatus.Text);
            owner.Check(Find<TextEdit>("HistoryTransferRows").Text.Contains("DNK / NOR") &&
                Find<Button>("HistorySourceSave").Disabled && string.IsNullOrEmpty(Host.SavedSourceId),
                "transfer review shows before and after without publishing");
            await owner.Capture("scenario-borders-review");
            await Click("HistoryCancelTransfer");
            owner.Check(!panel.Visible && string.IsNullOrEmpty(Host.SavedSourceId), "the transfer can be cancelled");
            await Click("HistoryPreviewTransfer");
            for (var i = 0; i < 180 && !panel.Visible; i++) await owner.Wait(.1);
            await Click("HistorySourceValidate");
            owner.Check(!panel.Visible && string.IsNullOrEmpty(Host.SavedSourceId), "accepting still changes only the draft");
        }
    }
}
