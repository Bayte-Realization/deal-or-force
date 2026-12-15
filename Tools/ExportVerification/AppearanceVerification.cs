using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyAppearanceEditor(DealOrForceGame game)
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-appearance-" + Guid.NewGuid().ToString("N"));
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
                game.VerificationOpenStudio();
                await Wait(.25);
                T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T
                    ?? throw new InvalidOperationException("Missing " + name);
                void Click(string name) => Find<Button>(name).EmitSignal(BaseButton.SignalName.Pressed);
                var tool = Find<Button>("StudioToolAppearance");
                Check(tool.IsVisibleInTree() && !tool.Disabled && !tool.Text.Contains("studio.atlas"),
                    "studio exposes the translated appearance tool " + language);
                CheckFits(tool, "appearance launcher " + language);
                Click("StudioToolAppearance");
                await Wait(.3);
                var save = Find<Button>("AtlasSave");
                CheckFits(save, "appearance save " + language);
                Check(save.Disabled && !Directory.Exists(Path.Combine(directory, "map_data")), "opening creates no overrides");
                var slider = Find<HSlider>("AtlasSlider_relief_shading");
                var input = Find<SpinBox>("AtlasValue_relief_shading");
                var original = slider.Value;
                slider.Value = .77;
                Check(!save.Disabled && Math.Abs(input.Value - .77) < .001, "slider and number share an edit");
                Click("AtlasUndo_relief_shading");
                Check(save.Disabled && Math.Abs(slider.Value - original) < .001 && Math.Abs(input.Value - original) < .001,
                    "revert restores the value and removes the pending change");
                input.Value = .72;
                var picker = Find<ColorPickerButton>("AtlasColour");
                var scroll = Find<ScrollContainer>("AtlasScroll");
                var sections = Find<HBoxContainer>("AtlasSections");
                if (sections.Visible)
                {
                    CheckFits(Find<Button>("AtlasPaletteTab"), "palette tab " + language);
                    Click("AtlasPaletteTab");
                    await Wait(.15);
                    Check(picker.IsVisibleInTree() && !slider.IsVisibleInTree(), "palette is directly reachable on touch");
                    Click("AtlasTerrainTab");
                    Check(Math.Abs(slider.Value - .72) < .001 && slider.IsVisibleInTree(), "tab change preserves the terrain draft");
                    Click("AtlasPaletteTab");
                }
                else scroll.ScrollVertical = (int)scroll.GetVScrollBar().MaxValue;
                await Wait(.15);
                CheckFits(picker, "palette after scroll " + language);
                picker.Color = new Color("#dda955");
                picker.EmitSignal(ColorPickerButton.SignalName.ColorChanged, picker.Color);
                await Wait(.1);
                await Capture("atlas-editor-" + language);
                Click("AtlasSave");
                await Wait(.2);
                Check(IsInstanceValid(save) && save.Disabled && IsInstanceValid(picker), "saving keeps the current editor open");
                var file = Path.Combine(directory, AppearanceWorkbench.Terrain);
                var palette = Path.Combine(directory, AppearanceWorkbench.Palette);
                Check(File.Exists(file) && File.Exists(palette), "both overlays saved " + language);
                if (!File.Exists(file) || !File.Exists(palette)) throw new InvalidOperationException(game.VerificationAuthorStatus);
                using var map = JsonDocument.Parse(File.ReadAllText(file));
                using var ui = JsonDocument.Parse(File.ReadAllText(palette));
                Check(map.RootElement.EnumerateObject().Count() == 1 &&
                    Math.Abs(map.RootElement.GetProperty("relief_shading").GetDouble() - .72) < .001,
                    "map patch contains only the edited key");
                Check(ui.RootElement.GetProperty("colours").GetProperty("shell.paper").GetString() == "#dda955",
                    "the colour picker writes a real interface token");
                game.Call("CloseAuthorWindow", false);
                await Wait(.1);
            }
            Check(before == CampaignFingerprint.Of(world), "appearance changes do not modify the live campaign");
        }
        finally
        {
            game.Call("CloseAuthorWindow", false);
            game.VerificationAuthorRoot(null);
            Loc.Language = previousLanguage;
            Directory.Delete(root, true);
        }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenStudio() => OpenModContentStudio();
}
