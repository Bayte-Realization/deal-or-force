using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Called after the blank-world touch test, with exactly one painted mainland province.
    private async Task VerifyEditorIsland(ScenarioMapEditor editor, ScenarioMapCanvas canvas)
    {
        var documents = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        if (string.IsNullOrWhiteSpace(documents)) throw new InvalidOperationException("Island test needs isolated documents.");
        var original = editor.ModRoot;
        editor.ModRoot = Path.Combine(documents, "editor-islands-" + Guid.NewGuid().ToString("N"));
        try
        {
            canvas.EditorGlobe.FocusOn(64.85f, -18.95f, 5.55f);
            await Wait(1.2);
            var view = new IslandControls(editor, canvas);
            view.PaintAndSelect();
            await Wait(.2);
            Check(canvas.SelectedProvince == view.Island && editor.Draft.StateAt(view.Island) == 1,
                "touch selects a painted Icelandic province");
            await VerifyIslandForm(view);
            await VerifyIslandReview(view);
            // The following verification adds a country and another region to the original draft.
            view.Click("MapUndo");
            view.Click("MapUndo");
            await Wait(.4);
        }
        finally { editor.ModRoot = original; }
    }

    private sealed class IslandControls(ScenarioMapEditor editor, ScenarioMapCanvas canvas)
    {
        public ScenarioMapDraft Draft => editor.Draft;
        public string Root => editor.ModRoot;
        public int Island { get; private set; }

        public T Find<T>(string name) where T : Node => editor.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing island control " + name);

        public void Click(string name)
        {
            var button = Find<Button>(name);
            if (button.Disabled) throw new InvalidOperationException("Disabled island control " + name);
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }

        public void PaintAndSelect()
        {
            var point = FindIsland();
            Click("MapPaint");
            Tap(point);
            Click("MapSelect");
            Tap(point);
        }

        private Vector2 FindIsland()
        {
            for (int y = -8; y <= 8; y++)
            for (int x = -8; x <= 8; x++)
            {
                var point = canvas.Size * new Vector2(.5f + .023f * x, .5f + .023f * y);
                var p = canvas.ProvinceAt(point);
                if (!AvailableIsland(p)) continue;
                Island = p;
                return point;
            }
            throw new InvalidOperationException("No visible Icelandic island province.");
        }

        private bool AvailableIsland(int province)
        {
            if (province <= 0 || canvas.Surface.WaterByProvince[province]) return false;
            return Draft.OwnerAt(province) == 0 && InIceland(canvas.Surface, province);
        }

        private static bool InIceland(ScenarioMapSurface surface, int province)
        {
            var cell = surface.ProvinceCenterCell[province];
            var lat = 90f - (cell / surface.Width + .5f) * 180f / surface.Height;
            var lon = (cell % surface.Width + .5f) * 360f / surface.Width - 180f;
            return lat is >= 63.5f and <= 66.5f && lon is >= -24.5f and <= -13.6f;
        }

        private void Tap(Vector2 point)
        {
            canvas._GuiInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true });
            canvas._GuiInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false });
        }

        public ScenarioMapDraft Reopen()
        {
            var entry = ScenarioLibrary.Discover(new[] { Root }, null).Single(e => e.Id == Draft.Id);
            return ScenarioMapDraft.OpenForEditing(entry, canvas.Surface.ProvinceCount, Root, "other");
        }
    }

    private async Task VerifyIslandForm(IslandControls view)
    {
        view.Click("MapRegionActions");
        await Wait(.2);
        view.Find<LineEdit>("MapRegionName").Text = "East coast";
        view.Find<LineEdit>("MapRegionResidents").Text = "1000000";
        view.Click("MapRegionApply");
        Check(view.Find<Label>("MapRegionError").Text.Length > 0 && view.Draft.Regions.Length == 1,
            "removing the entire population keeps the form and region intact");
        view.Find<LineEdit>("MapRegionResidents").Text = "20311";
        await Capture("editor-island-split");
        view.Click("MapRegionApply");
        await Wait(.5);
        Check(view.Draft.Regions.Length == 2 && view.Draft.StateAt(view.Island) == 2, "one tap splits the selected province");

        view.Click("MapRegionActions");
        await Wait(.2);
        var mode = view.Find<OptionButton>("MapRegionMode");
        mode.Select(1);
        mode.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        view.Find<LineEdit>("MapRegionName").Text = "East port";
        view.Click("MapRegionApply");
        await Wait(.5);
        Check(view.Draft.CompareMap().Countries.Single().After.CapitalProvince == view.Island, "place an island capital");
        view.Click("MapUndo");
        view.Click("MapUndo");
        Check(view.Draft.Regions.Length == 1 && view.Draft.StateAt(view.Island) == 1, "undo split and seat separately");
        view.Click("MapRedo");
        view.Click("MapRedo");
        await Wait(.5);
    }

    private async Task VerifyIslandReview(IslandControls view)
    {
        var sidebar = view.Find<ScrollContainer>("MapInspectorScroll");
        sidebar.EnsureControlVisible(view.Find<Button>("MapCompare"));
        await Wait(.2);
        view.Click("MapCompare");
        await Wait(.25);
        CheckFits(view.Find<Button>("MapReviewSave"), "island review confirmation");
        Check(view.Find<Label>("MapReviewSummary").Text == Loc.Format("editor.region.summary", 2, 1, 2, 1000000, 1000000),
            "review counts only net changes, without creating residents");
        await Capture("editor-island-review");
        view.Click("MapReviewCancel");
        await Wait(.2);
        Check(!Directory.Exists(view.Root) && view.Draft.Dirty, "cancel review leaves disk untouched");
        view.Click("MapCompare");
        await Wait(.2);
        view.Click("MapReviewSave");
        await Wait(.35);
        var reloaded = view.Reopen();
        var snapshot = reloaded.CreateMapPreview();
        Check(reloaded.StateAt(view.Island) == 2 && snapshot.Nations.Single().CapitalProvinceId == view.Island &&
            snapshot.States.Single(s => s.MapIndex == 2).Population == 20311, "reopen the exact mod written by the review dialog");
        view.Click("MapCompare");
        await Wait(.2);
        Check(view.Find<Label>("MapReviewSummary").Text == Loc.Get("editor.region.unchanged"), "saved map explicitly reports no changes");
        view.Click("MapReviewCancel");
        await Wait(.15);
    }
}
