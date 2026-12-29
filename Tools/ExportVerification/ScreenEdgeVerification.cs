// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class TouchSafeFrame
{
    // Only the emulated phone calls this partial hook. No preference or device
    // profile is rewritten. The next ordinary poll sees a 180-degree rotation.
    internal static (Vector2I Screen, SafeAreaInsets Edges)? VerificationDisplay;
    static partial void ReadEmulatedDisplay(Vector2 canvas, ref SafeAreaInsets insets)
    {
        if (VerificationDisplay is { } sample)
            insets = sample.Edges.OnCanvas(sample.Screen.X, sample.Screen.Y, canvas.X, canvas.Y);
    }
}

public partial class ExportVerification
{
    private Rect2 _safeCanvas;
    private string _edgeName;

    private async Task WithScreenEdges(Node host, Func<Task> exercise)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("Screen edges require isolated verification documents.");
        if (DisplayServer.GetName() == "headless" || !GodotPlatformBridge.EmulatedPhone)
            throw new InvalidOperationException("Screen edges require the emulated phone and a rendered private profile.");
        var profile = PlatformProfile.Current;
        var text = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        var language = SettingsCatalog.Chosen("language");
        var shell = SettingsCatalog.Chosen("ui_shell");
        void ApplyLanguage(string value)
        {
            SettingsCatalog.Store("language", value);
            host.Call(host is MainMenuScene ? "ApplyMenuSetting" : "ApplySetting", "language");
        }
        try
        {
            await ConfigureVerificationWindow();
            var root = GetTree().Root;
            root.Size = GodotPlatformBridge.EmulatedCanvas;
            if (root.Size == new Vector2I(1024, 768))
            {
                var tablet = new PlatformSnapshot(OS.GetName(), true, true, 1024, 768, 160, default,
                    profile.SystemMemoryMb, ViewportHeightLogical: 768);
                PlatformProfile.SetCurrent(PlatformProfile.Evaluate(tablet));
                Check(PlatformProfile.Current.FormFactor == PlatformFormFactor.AndroidTablet, "narrow tablet touch profile");
            }
            SettingsCatalog.Store(Ui.PhoneTextSetting, "18");
            ApplyLanguage("russian");
            await Wait(.25);
            Check(Ui.PhoneTextFloor == 18 && Loc.Language == "russian", "Russian with the largest phone text");
            await exercise();
        }
        finally
        {
            TouchSafeFrame.VerificationDisplay = null;
            PlatformProfile.SetCurrent(profile);
            SettingsCatalog.Store(Ui.PhoneTextSetting, text);
            ApplyLanguage(language);
            if (host is DealOrForceGame game) game.ApplySettingChoice("ui_shell", shell);
        }
    }

    private static IEnumerable<Vector2I> EdgeDisplays()
    {
        var canvas = GodotPlatformBridge.EmulatedCanvas;
        yield return canvas;
        if (canvas == new Vector2I(1560, 720)) yield return new Vector2I(2340, 1080);
    }

    private async Task RotateCutout(Vector2I screen, bool right)
    {
        int notch = screen.X == 2340 ? 96 : screen.X < 1100 ? 48 : 64;
        int bottom = screen.X == 2340 ? 30 : 20;
        int top = screen.X == 2340 ? 12 : 8;
        var raw = SafeAreaInsets.FromRects(screen.X, screen.Y, right ? 0 : notch, top, screen.X - notch, screen.Y - top - bottom);
        TouchSafeFrame.VerificationDisplay = (screen, raw);
        // Wait for the ordinary edge poll and Control sorting. No forced resize or layout.
        await Wait(.65);
        var canvas = GetTree().Root.GetVisibleRect().Size;
        var scale = canvas.Y / screen.Y;
        var pos = new Vector2(right ? 0 : notch, top) * scale;
        var size = new Vector2(screen.X - notch, screen.Y - top - bottom) * scale;
        _safeCanvas = new Rect2(pos, size).Grow(1f);
        _edgeName = $"{screen.X}x{screen.Y}-" + (right ? "right" : "left");
        GD.Print($"SAFE_EDGES {_edgeName} logical={canvas} usable={_safeCanvas}");
    }

    private static Rect2 EdgeRect(Control c) => c.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, c.Size);

    private Control SafeControl(Node root, string name)
    {
        var control = root.FindChild(name, true, false) as Control;
        if (control is null || !control.IsVisibleInTree())
            throw new InvalidOperationException(_edgeName + " missing visible control " + name);
        var rect = EdgeRect(control);
        Check(rect.HasArea() && _safeCanvas.Encloses(rect), $"{_edgeName} {name} full target {rect}");
        if (control is Button { Text.Length: > 0 } button)
            Check(SafeCaptionFits(button), $"{_edgeName} {name} translated caption fits");
        return control;
    }

    private static bool SafeCaptionFits(Button button)
    {
        var font = button.GetThemeFont("font");
        int pixels = button.GetThemeFontSize("font_size");
        if (button.AutowrapMode == TextServer.AutowrapMode.Off)
            return font.GetStringSize(button.Text, fontSize: pixels).X <= button.Size.X + 1;
        var room = button.Size - button.GetThemeStylebox("normal").GetMinimumSize();
        var text = font.GetMultilineStringSize(button.Text, button.Alignment, room.X, pixels);
        return text.X <= room.X + 1 && text.Y <= room.Y + 1;
    }

    private void CheckWorkshopActions(MainMenuScene menu)
    {
        foreach (var (name, key) in new[]
        {
            ("StartSelectedScenario", "scenario.source.choose"),
            ("EditScenarioBorders", "scenario.border.tab"),
            ("EditScenarioHistory", "scenario.sheet.editor"),
            ("EditSelectedScenario", "scenario.border.snapshot")
        })
            CheckTouchCommand(menu, name, Loc.Get(key));
        var grid = SafeControl(menu, "WorkshopActions");
        var actions = grid.GetChildren().OfType<Button>().ToArray();
        Check(actions.Length == 9, _edgeName + " nine workshop actions");
        foreach (var action in actions)
            CheckTouchCommand(grid, action.Name.ToString(), action.TooltipText);
    }

    private void CheckTouchCommand(Node parent, string name, string expected)
    {
        var action = (Button)SafeControl(parent, name);
        Check(!action.ClipText && action.Size.Y >= 46 && action.GetThemeFontSize("font_size") >= Ui.PhoneTextFloor,
            $"{_edgeName} {name} touch size {action.Size} without clipping or shrinking");
        Check(!string.IsNullOrWhiteSpace(expected) && action.Text == expected,
            $"{_edgeName} {name} complete command '{expected}' without hover");
    }

    private async Task TouchScenarioBookmarks(MainMenuScene menu)
    {
        var list = SafeControl(menu, "ScenarioList");
        var cards = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(b => b.HasMeta("scenario_id")).ToDictionary(b => b.GetMeta("scenario_id").AsString());
        if (GodotPlatformBridge.EmulatedCanvas == new Vector2I(1024, 768))
            Check(cards.Values.All(card => EdgeRect(list).Grow(1).Encloses(EdgeRect(card))),
                _edgeName + " all six stock bookmarks fit the tablet before scrolling");
        var preview = (Label)SafeControl(menu, "ScenarioName");
        // Finish on the historical opening, with all four commands available.
        foreach (var (id, key) in new[]
        {
            ("2024_neutral", "2024 · Neutral start"), ("1986", "The world in 1986"),
            ("1986_neutral", "1986 · Neutral start"), ("1854", "era.pilot.1854.name"),
            ("1619", "era.pilot.1619.name"), ("2024", "The world in 2024")
        })
        {
            var card = cards[id];
            var expected = Loc.Get(key);
            await PressRosterTarget(card, _edgeName + " bookmark " + id, true);
            CheckBookmarkTitle(card, expected);
            Check(card.ButtonPressed && cards.Values.Count(b => b.ButtonPressed) == 1 && preview.Text == expected,
                $"{_edgeName} {Loc.Language} touch selects only {id} and previews '{expected}'");
        }
        Check(GetTree().CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None,
            _edgeName + " browsing bookmarks stays in the menu");
    }

    private void CheckBookmarkTitle(Button card, string expected)
    {
        var title = (Label)SafeControl(card, "ScenarioCardTitle");
        var picture = SafeControl(card, "ScenarioMiniature");
        var box = EdgeRect(title);
        var lines = title.GetLineCount();
        Check(card.Size.Y >= 58 && EdgeRect(card).Grow(1).Encloses(box) && EdgeRect(picture).End.X < box.Position.X,
            $"{_edgeName} {expected} full touch card with title beside the picture");
        Check(title.Text == expected && title.GetThemeFontSize("font_size") >= Ui.PhoneTextFloor,
            $"{_edgeName} {Loc.Language} complete title '{expected}' at the chosen text size");
        Check(lines > 0 && title.GetVisibleLineCount() == lines && title.GetCharacterBounds(expected.Length - 1).HasArea(),
            $"{_edgeName} '{expected}' {box} lines={title.GetVisibleLineCount()}/{lines} through the last glyph");
    }

    private static Rect2 ActiveButtonBounds(BaseButton button)
    {
        if (!button.IsVisibleInTree() || button.Disabled) return default;
        if (button.MouseFilter == Control.MouseFilterEnum.Ignore) return default;
        var rect = EdgeRect(button);
        for (var parent = button.GetParent() as Control; parent != null; parent = parent.GetParent() as Control)
            if (parent.ClipContents) rect = rect.Intersection(EdgeRect(parent));
        return rect;
    }

    private void CheckSafeButtons(Control host)
    {
        var outside = new List<string>();
        foreach (var b in host.FindChildren("*", "BaseButton", true, false).OfType<BaseButton>())
        {
            var rect = ActiveButtonBounds(b);
            if (rect.HasArea() && !_safeCanvas.Encloses(rect)) outside.Add($"{b.Name} {rect}");
        }
        Check(outside.Count == 0, $"{_edgeName} {host.Name} active buttons outside={outside.Count} {string.Join(", ", outside.Take(6))}");
    }

    private async Task TapSafe(Node parent, string name)
    {
        var button = (Button)SafeControl(parent, name);
        await PressRosterTarget(button, _edgeName + " " + name, true);
        await Wait(.15);
    }

    private Task VerifySafeEdges(DealOrForceGame game) => WithScreenEdges(game, async () =>
    {
        CloseTourScreens(game);
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        game.VerificationResetArmyOrdersPanel();
        game.ApplySettingChoice("ui_shell", "new");
        var world = game.VerificationWorld;
        var region = world.States.First(s => s.Id == "hr_13");
        var owner = world.Nations.First(n => n.MapIndex == region.NationMapIndex);
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(owner.Id);
            c.IsPaused = true;
        }, refreshHud: false);
        game.Call("Refresh");
        var map = world.ProvinceMap;
        var province = Enumerable.Range(1, map.ProvinceCount).First(p => map.ProvinceToState[p] == region.MapIndex &&
            map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p));
        game.VerificationFocusProvince(province);
        var centre = map.CenterOf(province);
        var pick = new GlobePick(owner, region, province, centre.Latitude, centre.Longitude);
        await Wait(.55);
        var stamp = CampaignFingerprint.Of(world);
        foreach (var screen in EdgeDisplays())
        {
            foreach (var right in new[] { false, true })
            {
                await RotateCutout(screen, right);
                await CheckSafeClock(game);
                await CheckSafeGuide(game);
                await CheckSafeDossier(game, pick, screen, right);
            }
        }
        Check(world.IsPaused && stamp == CampaignFingerprint.Of(world), "timing, hints and dossier inspection preserve the paused campaign");
    });

    private async Task CheckSafeClock(DealOrForceGame game)
    {
        var panel = SafeControl(game, "ShellDatePlate");
        Check(Math.Abs(EdgeRect(panel).End.X - _safeCanvas.End.X + 9) < 2, _edgeName + " date uses the active edge");
        SafeControl(game, "ShellMenuButton");
        SafeControl(game, "ShellDatePauseButton");
        var date = (Label)SafeControl(game, "ShellClockDate");
        Check(date.GetThemeFont("font").GetStringSize(date.Text, fontSize: date.GetThemeFontSize("font_size")).X <= date.Size.X + 1,
            _edgeName + " full date readable");
        var well = SafeControl(game, "ShellSpeedWell");
        var speed = game.VerificationClockSpeed == 2 ? 3 : 2;
        var p = EdgeRect(well);
        var pos = well.GetViewport().GetFinalTransform() * (p.Position + p.Size * new Vector2((speed - .5f) / 8, .5f));
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = pos, Pressed = true });
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = pos, Pressed = false });
        await Wait(.2);
        Check(game.VerificationClockSpeed == speed && game.VerificationWorld.IsPaused, _edgeName + " speed selection leaves pause intact");
    }

    private async Task CheckSafeGuide(DealOrForceGame game)
    {
        const string toggle = "ShellTouchGuide";
        if (((Button)SafeControl(game, toggle)).Text != "?") await TapSafe(game, toggle);
        await TapSafe(game, toggle);
        var hint = SafeControl(game, "ShellTouchModeToast");
        var label = (Label)SafeControl(game, "ShellTouchModeToastLabel");
        Check(label.GetVisibleLineCount() > 0 && !string.IsNullOrWhiteSpace(label.Text), _edgeName + " first help text is visible");
        await Capture("edges-guide-" + _edgeName);
        await TapSafe(game, "ShellTouchGuideNext");
        Check(label.GetVisibleLineCount() > 0, _edgeName + " next help text is visible");
        await TapSafe(game, toggle);
        Check(!hint.Visible, _edgeName + " close help");
    }

    private async Task CheckSafeDossier(DealOrForceGame game, GlobePick pick, Vector2I screen, bool right)
    {
        game.VerificationInspectPick(pick);
        await Wait(.4);
        var dossier = SafeControl(game, "ShellWorkPanel");
        var close = SafeControl(dossier, "CloseShellWorkPanel");
        var x = EdgeRect(close).Position.X;
        await RotateCutout(screen, !right);
        Check(dossier.IsVisibleInTree() && Math.Abs(EdgeRect(close).Position.X - x) >= 30, _edgeName + " open dossier follows the new safe origin");
        CheckSafeButtons(dossier);
        await Capture("edges-dossier-" + _edgeName);
        await TapSafe(dossier, "CloseShellWorkPanel");
        Check(!dossier.Visible, _edgeName + " tap closes the same dossier");
    }

    private Task VerifySafeEditor(MainMenuScene menu) => WithScreenEdges(menu, async () =>
    {
        ((Button)menu.FindChild("ScenariosEditor", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.7);
        foreach (var display in EdgeDisplays())
        {
            await RotateCutout(display, true);
            await TouchScenarioBookmarks(menu);
            CheckWorkshopActions(menu);
            await Capture("edges-commands-" + _edgeName);
            await TapSafe(menu, "OpenFlagEditor");
            await Wait(.35);
            var workshop = SafeControl(menu, "WorkshopSurface");
            SafeControl(workshop, "WorkshopCloseButton");
            SafeControl(workshop, "WorkshopScenarios");
            await CheckFlagRotation(workshop, display);
            CheckSafeButtons(workshop);
            await Capture("edges-flag-editor-" + _edgeName);
            await TapSafe(workshop, "WorkshopScenarios");
            var active = menu.FindChild("FrontWorkshop", true, false);
            var prompt = active?.FindChildren("*", "ConfirmationDialog", true, false)
                .OfType<ConfirmationDialog>().FirstOrDefault(d => d.Visible);
            prompt?.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            await Wait(.3);
            Check(menu.FindChild("FrontWorkshop", true, false) == null, _edgeName + " back from flag editor");
            CheckWorkshopActions(menu);
            await Capture("edges-workshop-" + _edgeName);
        }
        await CheckSafeMapEditor(menu);
        await TapSafe(menu, "ScenarioBack");
        await CheckEnglishScenarioCommands(menu);
    });

    private async Task CheckEnglishScenarioCommands(MainMenuScene menu)
    {
        // WithScreenEdges restores the original language and phone settings.
        SettingsCatalog.Store("language", "english");
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.25);
        Check(Loc.Language == "english", "English scenario captions");
        ((Button)menu.FindChild("ScenariosEditor", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.7);
        await RotateCutout(GodotPlatformBridge.EmulatedCanvas, true);
        await TouchScenarioBookmarks(menu);
        CheckWorkshopActions(menu);
        await Capture("edges-commands-en-" + _edgeName);
        await TapSafe(menu, "ScenarioBack");
    }

    private async Task CheckFlagRotation(Control workshop, Vector2I display)
    {
        var pattern = (OptionButton)SafeControl(workshop, "FlagEditorPattern");
        var save = (Button)SafeControl(workshop, "WorkshopFlagSave");
        var tag = (LineEdit)SafeControl(workshop, "FlagEditorTag");
        var before = pattern.Selected;
        tag.GrabFocus();
        await RotateCutout(display, false);
        Check(tag.HasFocus() && pattern.Selected == before, _edgeName + " turn keeps the editing field and pattern");
        Check(ReferenceEquals(save, SafeControl(workshop, "WorkshopFlagSave")) && save.Size.Y >= 44f,
            _edgeName + " the same save button remains on the screen");
        // Exercise real input only on the empty-tag validation path. This probe cannot publish a flag.
        if (tag.Text.Length != 0 || FlagDesignCatalog.IsValidId(""))
            throw new InvalidOperationException("The private workshop needs a blank tag for the validation tap.");
        await TapSafe(workshop, "WorkshopFlagSave");
        var message = (Label)SafeControl(workshop, "FlagEditorStatus");
        Check(message.Text == Loc.Get("Enter a country tag of letters and digits."),
            _edgeName + " the visible footer reaches validation without a write");
    }

    private void CheckMapFlagControls(Window flag)
    {
        foreach (var name in new[] { "WorkshopPreviousEditor", "WorkshopScenarios", "WorkshopFlagClose", "WorkshopFlagSave" })
        {
            var button = (Button)flag.FindChild(name, true, false);
            var target = EdgeRect(button);
            target.Position += flag.Position;
            Check(button.IsVisibleInTree() && !button.Disabled && target.Size.Y >= 44 && _safeCanvas.Encloses(target),
                $"{_edgeName} embedded {name} full target {target}");
        }
    }

    private async Task TapMapFlagClose(Window flag)
    {
        var close = (Button)flag.FindChild("WorkshopFlagClose", true, false);
        var root = GetTree().Root;
        var point = EdgeRect(close).GetCenter() + flag.Position;
        root.PushInput(new InputEventMouseMotion { Position = point }, true);
        bool hit = flag.GuiGetHoveredControl() == close && _safeCanvas.HasPoint(point);
        Check(hit, _edgeName + " close at " + point + " reaches the embedded flag");
        if (!hit) return;
        var position = root.GetFinalTransform() * point;
        foreach (var down in new[] { true, false })
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = position, Pressed = down });
        await Wait(.25);
    }

    private async Task CheckMapFlagWindow(ScenarioMapEditor editor)
    {
        var draft = editor.Draft;
        var edit = (Button)editor.FindChild("EditMapTargetFlag", true, false);
        await PressRosterTarget(edit, _edgeName + " edit target flag", true);
        await Wait(.3);
        var flag = (Window)editor.FindChild("WorkshopFlagOverlay", true, false);
        Check(flag is { Visible: true }, _edgeName + " open the map flag editor");
        if (flag is not { Visible: true }) return;
        CheckMapFlagControls(flag);
        await Capture("edges-embedded-flag-" + _edgeName);
        var display = EdgeDisplays().Last();
        await RotateCutout(display, false);
        CheckMapFlagControls(flag);
        await RotateCutout(display, true);
        await TapMapFlagClose(flag);
        Check(!IsInstanceValid(flag) && ReferenceEquals(editor.Draft, draft),
            _edgeName + " leaving the flag returns to the same map draft");
        if (IsInstanceValid(flag)) flag.EmitSignal(Window.SignalName.CloseRequested);
        await Wait(.15);
    }

    private async Task<ScenarioMapEditor> WaitForSafeMapEditor(MainMenuScene menu)
    {
        for (int i = 0; i < 300 && menu.FindChild("ScenarioEditorLoading", true, false) is not null; i++) await Wait(.2);
        await Wait(.5);
        var editor = menu.FindChild("MenuMapWorkshop", true, false)?.GetChildren().OfType<ScenarioMapEditor>().FirstOrDefault();
        return editor ?? throw new InvalidOperationException("No scenario map editor");
    }

    private async Task CheckSafeMapEditor(MainMenuScene menu)
    {
        var chooser = menu.FindChild("ScenarioChooser", true, false) as Control;
        var card = chooser.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024");
        Check(card.ButtonPressed, "return from the workshop keeps the touched 2024 bookmark");
        await TapSafe(chooser, "OpenMapEditor");
        var editor = await WaitForSafeMapEditor(menu);
        var draft = editor.Draft;
        foreach (var display in EdgeDisplays())
        foreach (var right in new[] { false, true })
        {
            await RotateCutout(display, right);
            Check(ReferenceEquals(draft, editor.Draft), _edgeName + " same unsaved draft");
            foreach (var name in new[] { "MapSelect", "MapHelp", "MapClose" }) SafeControl(editor, name);
            CheckSafeButtons(editor);
            await Capture("edges-map-editor-" + _edgeName);
        }
        await CheckMapFlagWindow(editor);
        await TapSafe(editor, "MapClose");
        var discard = editor.FindChild("DiscardMapDraft", true, false) as ConfirmationDialog;
        Check(discard is { Visible: true }, _edgeName + " close honours the unsaved draft");
        discard?.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
        await Wait(.4);
        Check(chooser.IsVisibleInTree() && card.ButtonPressed && menu.FindChild("MenuMapWorkshop", true, false) is null,
            "return keeps the selected scenario and does not save it");
    }
}
