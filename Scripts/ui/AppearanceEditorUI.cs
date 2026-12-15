using System;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void OpenAppearanceEditor()
    {
        void Back() => OpenModContentStudio(_studioDoc?.Category ?? ModStudioCategory.Event);
        var rows = AuthorWindow("studio.atlas.title", Back, "Back", OpenAppearanceEditor);
        var root = AuthorRoot;
        AppearanceWorkbench draft;
        try { draft = new AppearanceWorkbench(root); }
        catch (Exception e)
        {
            rows.AddChild(new Label { Text = e.Message, AutowrapMode = TextServer.AutowrapMode.WordSmart });
            return;
        }
        var status = _authorStatus = new Label { Name = "AtlasStatus", Text = Tr("studio.atlas.hint"),
            AutowrapMode = TextServer.AutowrapMode.WordSmart };
        rows.AddChild(status);
        var compact = Platform.PlatformProfile.Current?.IsTouchPrimary == true || InterfaceScale.CompactCanvas;
        var tabs = new HBoxContainer { Name = "AtlasSections", Visible = compact };
        rows.AddChild(tabs);
        var scroll = new ScrollContainer { Name = "AtlasScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        rows.AddChild(scroll);
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(body);

        Button save = null;
        save = ActionButton("Save to my mod", () =>
        {
            try
            {
                if (root != AuthorRoot || !draft.Dirty) return;
                draft.Save();
                Sync();
                status.Text = Tr("Saved. Previous version: .bak. Enable Editor workspace and restart for rules/UI changes.");
            }
            catch (Exception e) { status.Text = Tr(e.Message); }
        }, 200, 44, true);
        save.Name = "AtlasSave";
        save.Disabled = true;
        void Sync()
        {
            _authorDirty = draft.Dirty;
            save.Disabled = !_authorDirty;
            status.Text = Tr("studio.atlas.hint");
        }

        var terrain = new VBoxContainer { Name = "AtlasTerrain" };
        var palette = new VBoxContainer { Name = "AtlasPalette", Visible = !compact };
        foreach (var section in new[] { terrain, palette })
        {
            section.AddThemeConstantOverride("separation", 10);
            body.AddChild(section);
        }
        if (compact)
        {
            Button mapTab = null, colourTab = null;
            void ShowSection(bool colours)
            {
                terrain.Visible = !colours;
                palette.Visible = colours;
                scroll.ScrollVertical = 0;
                StyleButton(mapTab, !colours);
                StyleButton(colourTab, colours);
            }
            mapTab = ActionButton("studio.atlas.terrain", () => ShowSection(false), 0, 48, true);
            colourTab = ActionButton("studio.atlas.colours", () => ShowSection(true), 0, 48);
            mapTab.Name = "AtlasTerrainTab";
            colourTab.Name = "AtlasPaletteTab";
            foreach (var tab in new[] { mapTab, colourTab })
            {
                tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                tabs.AddChild(tab);
            }
        }
        else
        {
            terrain.AddChild(Title("studio.atlas.terrain", 17, Ui.Colour("text.accent")));
            palette.AddChild(Title("studio.atlas.colours", 17, Ui.Colour("text.accent")));
        }
        foreach (var dial in draft.Dials)
        {
            var line = new HBoxContainer { Name = "AtlasLine_" + dial.Key };
            line.AddThemeConstantOverride("separation", 12);
            terrain.AddChild(line);
            var label = new Label { Text = Tr("studio.atlas." + dial.Key), TooltipText = dial.Key,
                AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            line.AddChild(label);
            var slider = new HSlider { Name = "AtlasSlider_" + dial.Key,
                MinValue = dial.Min, MaxValue = dial.Max, Step = .01, Value = draft.Number(dial),
                CustomMinimumSize = new Vector2(90, 44), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var input = new SpinBox { Name = "AtlasValue_" + dial.Key, MinValue = dial.Min, MaxValue = dial.Max,
                Step = .01, Value = slider.Value, CustomMinimumSize = new Vector2(112, 44) };
            slider.Share(input);
            line.AddChild(slider);
            line.AddChild(input);
            var undo = ActionButton("↶", () =>
            {
                draft.Revert(dial.Key);
                slider.SetValueNoSignal(draft.Number(dial));
                Sync();
            }, 46, 44);
            undo.Name = "AtlasUndo_" + dial.Key;
            undo.TooltipText = Tr("studio.atlas.revert");
            line.AddChild(undo);
            slider.ValueChanged += v => { draft.SetNumber(dial.Key, (float)v); Sync(); };
        }

        var filter = new LineEdit { Name = "AtlasColourSearch", PlaceholderText = Tr("Search"),
            CustomMinimumSize = new Vector2(0, 44) };
        palette.AddChild(filter);
        var tools = new HBoxContainer();
        palette.AddChild(tools);
        var tokens = new OptionButton { Name = "AtlasColourList", FitToLongestItem = false, ClipText = true,
            CustomMinimumSize = new Vector2(0, 44), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var colour = new ColorPickerButton { Name = "AtlasColour", CustomMinimumSize = new Vector2(90, 44) };
        var hex = new Label { Name = "AtlasHex", CustomMinimumSize = new Vector2(106, 0) };
        tools.AddChild(tokens); tools.AddChild(colour); tools.AddChild(hex);
        var sample = new Label { Name = "AtlasSample", Text = Tr("studio.atlas.sample"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 48) };
        palette.AddChild(sample);
        var sampleBackground = new StyleBoxFlat();
        sample.AddThemeStyleboxOverride("normal", sampleBackground);
        string Token() => tokens.Selected >= 0 ? tokens.GetItemText(tokens.Selected) : "";
        void ShowSample()
        {
            var key = Token();
            if (key.Length == 0) return;
            hex.Text = draft.Colour(key);
            const string background = "shell.plate_bottom";
            var foreground = key == background ? "shell.paper" : key;
            sampleBackground.BgColor = Color.FromString(draft.Colour(background), Colors.Black);
            sample.AddThemeColorOverride("font_color", Color.FromString(draft.Colour(foreground), Colors.White));
        }
        void SelectColour()
        {
            if (Token().Length > 0) colour.Color = Color.FromString(draft.Colour(Token()), Colors.White);
            ShowSample();
        }
        var revert = ActionButton("↶", () => { draft.Revert(Token()); SelectColour(); Sync(); }, 46, 44);
        revert.Name = "AtlasUndoColour";
        revert.TooltipText = Tr("studio.atlas.revert");
        tools.AddChild(revert);
        void Filter(string text)
        {
            tokens.Clear();
            foreach (var key in draft.Colours)
                if (key.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)) tokens.AddItem(key);
            var empty = tokens.ItemCount == 0;
            revert.Disabled = colour.Disabled = tokens.Disabled = empty;
            sample.Visible = hex.Visible = !empty;
            if (!empty) { tokens.Select(0); SelectColour(); }
        }
        filter.TextChanged += Filter;
        tokens.ItemSelected += _ => SelectColour();
        colour.ColorChanged += value =>
        {
            if (Token().Length == 0) return;
            draft.SetColour(Token(), "#" + value.ToHtml(value.A < 1));
            ShowSample(); Sync();
        };
        Filter("");
        var bottom = new HFlowContainer();
        rows.AddChild(bottom);
        bottom.AddChild(save);
        bottom.AddChild(ActionButton("studio.atlas.revert", () => ConfirmAuthorExit(OpenAppearanceEditor), 160, 44));
        bottom.AddChild(ActionButton("studio.tool.layout_editor", () => ConfirmAuthorExit(OpenVisualLayoutEditor), 160, 44));
    }
}
