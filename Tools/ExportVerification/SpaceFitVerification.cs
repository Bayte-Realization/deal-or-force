using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// DOF_TOUR_FIT=1, beside DOF_TOUR_SCREENS: where each window's height goes.
///
/// Written for 0.9.4.2, after two photographs from the owner's phone: the settings window at a large
/// interface size, whose list had shrunk to a strip 15 pixels tall under its own tabs and buttons,
/// and Diplomacy, which gave the war it was showing 110 of the screen's 720 canvas pixels. Neither is
/// visible to a check that only asks whether a window opened, and both are plain numbers once the
/// window is measured: how tall its scrolling body is, how much of that body is hidden, and what
/// stands outside the screen.
///
/// For each screen it prints
///   FIT name scale= view= window= body= squeezed= offscreen=
///   FIT_SCROLL / FIT_SQUEEZED / FIT_OFFSCREEN lines with the controls behind the numbers.
/// A scroll is squeezed when it shows less than <see cref="FitSqueezedBody"/> canvas pixels of a
/// longer content: a list that has room for a line and a half. Run with DOF_EMULATE_PHONE=1,
/// --rendering-method gl_compatibility and --resolution 2340x1080 for the phone's geometry, and with DOF_TOUR_SCALES=1,1.2,1.75 for the
/// interface sizes; DOF_TOUR_FIT_STRICT=1 turns squeezed and offscreen into failures.
/// </summary>
public partial class ExportVerification
{
    private static readonly bool TourFit = System.Environment.GetEnvironmentVariable("DOF_TOUR_FIT") == "1";
    private static readonly bool TourFitStrict = System.Environment.GetEnvironmentVariable("DOF_TOUR_FIT_STRICT") == "1";

    /// <summary>A scrolling body showing less than this of a longer content is a window that failed to fit.</summary>
    private const float FitSqueezedBody = 120f;

    /// <summary>The interface sizes DOF_TOUR_SCALES asks for, or none (the size the profile has).</summary>
    private static float[] TourFitScales() =>
        (System.Environment.GetEnvironmentVariable("DOF_TOUR_SCALES") ?? "")
            // Commas or slashes: cmd.exe splits a batch file's arguments at commas.
            .Split(new[] { ',', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0f)
            .Where(v => v > 0f).ToArray();

    private async Task SetTourInterfaceScale(DealOrForceGame game, float scale)
    {
        SettingsCatalog.Store("interface_scale", scale);
        game.Call("ApplySetting", "interface_scale");
        await Wait(1.0);
        GD.Print($"TOUR_SCALE asked={scale:0.00} applied={GetWindow().ContentScaleFactor:0.00} view={GetViewport().GetVisibleRect().Size}");
    }

    /// <summary>The settings pages and the pause menu, measured and photographed at the current size.</summary>
    private async Task TourFitDialogs(DealOrForceGame game, string suffix)
    {
        foreach (var category in SettingsCatalog.Categories().Append("mods").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            game.VerificationShowSettings(category);
            await Wait(0.8);
            MeasureFit(game, "settings-" + category);
            await Capture("settings-" + category + suffix);
        }
        game.VerificationHideSettings();
        await Wait(0.4);
        game.VerificationShowPause();
        await Wait(0.8);
        MeasureFit(game, "pause");
        await Capture("pause" + suffix);
        game.VerificationHidePause();
        await Wait(0.4);
    }

    /// <summary>
    /// The release gate's share of the fit pass: at the largest interface size a monitor allows (175%,
    /// a canvas 617 pixels high - the short canvas a phone has too) the settings pages and the busiest
    /// workspaces have room: no scrolling body squeezed under 120 pixels, nothing past the screen.
    /// The phone's own geometry is the screens tour's (DOF_TOUR_FIT with DOF_EMULATE_PHONE).
    /// </summary>
    private async Task VerifyWindowsFit(DealOrForceGame game)
    {
        var scale = SettingsCatalog.Number(InterfaceScale.SettingId);
        var shell = SettingsCatalog.Chosen("ui_shell");
        try
        {
            SettingsCatalog.Store("ui_shell", "new");
            game.Call("ApplySetting", "ui_shell");
            await SetTourInterfaceScale(game, 1.75f);
            Check(InterfaceScale.CompactCanvas, "a large interface size gives a short canvas (the fit check measures the compact layout)");
            foreach (var screen in new[] { "Diplomacy", "Trade", "Ledger", "Situation", "Research", "Conflicts", "Laws" })
            {
                CloseTourScreens(game);
                await Wait(0.3);
                game.Call("OpenScreen", screen);
                await Wait(0.8);
                MeasureFit(game, screen, strict: true);
            }
            CloseTourScreens(game);
            foreach (var category in SettingsCatalog.Categories().Append("mods").Distinct(StringComparer.OrdinalIgnoreCase))
            {
                game.VerificationShowSettings(category);
                await Wait(0.5);
                MeasureFit(game, "settings-" + category, strict: true);
            }
            game.VerificationHideSettings();
            await Capture("fit-largest-size");
        }
        finally
        {
            CloseTourScreens(game);
            SettingsCatalog.Store(InterfaceScale.SettingId, scale);
            game.Call("ApplySetting", InterfaceScale.SettingId);
            SettingsCatalog.Store("ui_shell", shell);
            game.Call("ApplySetting", "ui_shell");
            await Wait(0.5);
        }
    }

    private void MeasureFit(DealOrForceGame game, string screen, bool strict = false)
    {
        var view = GetViewport().GetVisibleRect();
        var scale = GetWindow().ContentScaleFactor;
        var shown = game.FindChildren("*", "Control", true, false).OfType<Control>()
            .Where(c => c.IsVisibleInTree() && c.Size.X > 1f && c.Size.Y > 1f).ToList();

        // The window: the largest visible framed panel the screen placed (its layout key), or the
        // largest panel on screen when the screen keeps no key (the new shell's own workspaces).
        var window = shown.OfType<PanelContainer>()
            .Where(p => p.HasMeta("skin_layout") || p.Name.ToString().Contains("Workspace", StringComparison.Ordinal))
            .Where(p => !p.HasMeta("skin_layout") || p.GetMeta("skin_layout").AsString() is var key &&
                        (key.StartsWith("modal.", StringComparison.Ordinal) || key.StartsWith("workspace.", StringComparison.Ordinal)))
            .OrderByDescending(p => p.Size.X * p.Size.Y).FirstOrDefault();
        var windowRect = window?.GetGlobalRect() ?? view;

        var scrolls = shown.OfType<ScrollContainer>()
            .Where(s => windowRect.Intersects(s.GetGlobalRect()) && Area(s) > view.Size.X * view.Size.Y * 0.004f)
            .Select(s => (Scroll: s, Rect: s.GetGlobalRect(), Content: ContentHeight(s)))
            .OrderByDescending(s => s.Rect.Size.X * s.Rect.Size.Y).ToList();
        var squeezed = scrolls.Where(s => s.Rect.Size.Y < FitSqueezedBody && s.Content > s.Rect.Size.Y + 24f).ToList();
        var offscreen = shown.Where(c => c is Button or Label or LineEdit or Godot.Range or RichTextLabel)
            .Where(c => !InsideScroll(c))
            .Select(c => (Control: c, Rect: c.GetGlobalRect()))
            .Where(c => c.Rect.Position.X < view.Position.X - 4f || c.Rect.Position.Y < view.Position.Y - 4f ||
                        c.Rect.End.X > view.End.X + 4f || c.Rect.End.Y > view.End.Y + 4f)
            .ToList();
        var body = scrolls.Count > 0 ? scrolls[0].Rect.Size.Y : 0f;

        GD.Print(FormattableString.Invariant(
            $"FIT {screen} scale={scale:0.00} view={view.Size.X:0}x{view.Size.Y:0} window={windowRect.Size.X:0}x{windowRect.Size.Y:0}@{windowRect.Position.Y:0} ") +
            FormattableString.Invariant(
            $"window_share={windowRect.Size.Y / Math.Max(1f, view.Size.Y):0.00} body={body:0} body_share={body / Math.Max(1f, windowRect.Size.Y):0.00} ") +
            FormattableString.Invariant($"scrolls={scrolls.Count} squeezed={squeezed.Count} offscreen={offscreen.Count} drawn_at={window?.Scale.X ?? 1f:0.00}"));
        // The head's line, part by part: what each takes of the width and whether it asked to expand.
        foreach (var head in shown.OfType<PanelContainer>().Where(p => p.Name.ToString().StartsWith("ScreenHeader", StringComparison.Ordinal)).Take(2))
            if (head.GetNodeOrNull<MarginContainer>("ScreenHeaderMargin")?.GetChildOrNull<HBoxContainer>(0) is { } line)
                GD.Print($"FIT_HEAD {screen} " + string.Join(" | ", line.GetChildren().OfType<Control>().Where(c => c.Visible)
                    .Select(c => FormattableString.Invariant($"{c.Name}:{c.Size.X:0}x{c.Size.Y:0} min={c.GetCombinedMinimumSize().X:0} flags={(int)c.SizeFlagsHorizontal}"))));
        foreach (var s in scrolls.Take(6))
            GD.Print(FormattableString.Invariant($"FIT_SCROLL {screen} {Path(s.Scroll)} rect={s.Rect.Position.X:0},{s.Rect.Position.Y:0},{s.Rect.Size.X:0}x{s.Rect.Size.Y:0} content={s.Content:0}"));
        foreach (var s in squeezed)
            GD.Print(FormattableString.Invariant($"FIT_SQUEEZED {screen} {Path(s.Scroll)} h={s.Rect.Size.Y:0} content={s.Content:0}"));
        foreach (var c in offscreen.Take(12))
            GD.Print(FormattableString.Invariant($"FIT_OFFSCREEN {screen} {Path(c.Control)} rect={c.Rect.Position.X:0},{c.Rect.Position.Y:0},{c.Rect.Size.X:0}x{c.Rect.Size.Y:0}"));
        if (strict || TourFitStrict)
        {
            Check(squeezed.Count == 0, $"{screen} at interface size {scale:0.00}: no scrolling body is squeezed under {FitSqueezedBody:0} px");
            Check(offscreen.Count == 0, $"{screen} at interface size {scale:0.00}: nothing stands outside the screen");
        }

        static float Area(Control c) => c.Size.X * c.Size.Y;
        static float ContentHeight(ScrollContainer s) =>
            s.GetChildren().OfType<Control>().Where(c => c.Visible && c is not ScrollBar)
                .Select(c => c.GetCombinedMinimumSize().Y).DefaultIfEmpty(0f).Max();
        static bool InsideScroll(Node node)
        {
            for (var p = node.GetParent(); p is not null; p = p.GetParent())
                if (p is ScrollContainer) return true;
            return false;
        }
        static string Path(Node node) =>
            node.GetParent() is { } parent ? parent.Name + "/" + node.Name : node.Name.ToString();
    }
}

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_PROCLAIM=indochinese_federation (with DOF_TOUR_PLAY=VNM): the played country takes the
    /// formable's identity as a proclamation leaves it - same tag, a formed id - and the shell's corner
    /// must fly the flag the game now gives that country. On 5 December 2026 it kept the old one: the
    /// corner redrew its flag only when the tag changed. Photographs before and after.
    /// </summary>
    private async Task TourProclaimedFlag(DealOrForceGame game, string formable)
    {
        var world = game.VerificationWorld;
        var tag = System.Environment.GetEnvironmentVariable("DOF_TOUR_PLAY") is { Length: > 0 } played && played != "1" ? played : "VNM";
        var nation = world.NationByTag(tag.Trim().ToUpperInvariant()) ?? world.Player;
        if (nation is null) { Check(false, "the proclamation tour has a country to play"); return; }
        world.ConfigureSinglePlayer(nation.Id);
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationPause();
        await Wait(2.0);
        game.VerificationRefreshShell();
        await Wait(0.5);
        var corner = game.FindChild("ShellFlagTexture", true, false) as TextureRect;
        var before = corner?.Texture;
        await Capture("proclaim-before");
        nation.FormedNationId = formable;
        game.VerificationRefreshShell();
        await Wait(1.0);
        var expected = DealOrForceGame.FlagTextureFor(nation.Tag);
        GD.Print($"TOUR_PROCLAIM {nation.Tag} formed={formable} corner={(corner?.Texture?.ResourcePath ?? corner?.Texture?.ToString())} expected={(expected?.ResourcePath ?? expected?.ToString())}");
        Check(corner is not null && expected is not null && corner.Texture == expected && corner.Texture != before,
            $"the corner flies the proclaimed flag of {formable} (not the flag of {nation.Tag} before it)");
        // And the army strip's tags, which rebuilt only when the armies changed.
        var stripFlags = (game.FindChild("ShellBottomStripRow", true, false) as Node)?.FindChildren("*", "TextureRect", true, false)
            .OfType<TextureRect>().Count(t => t.Texture == expected) ?? 0;
        GD.Print($"TOUR_PROCLAIM strip tags with the new flag: {stripFlags}");
        Check(stripFlags > 0, $"the army strip flies the proclaimed flag of {formable} too");
        await Capture("proclaim-after");
    }
}

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_MODWINDOW=&lt;built template folder&gt; (e.g. mods/_templates/csharp_mod after its dotnet build):
    /// that compiled mod is bound to the played world through the production loader, its window is opened
    /// from "Mods", measured like every workspace, pressed, and photographed before and after the press.
    /// </summary>
    private async Task TourModWindow(DealOrForceGame game, string root)
    {
        var world = game.VerificationWorld;
        var tag = System.Environment.GetEnvironmentVariable("DOF_TOUR_PLAY") is { Length: > 0 } played && played != "1" ? played : "KOR";
        var nation = world.NationByTag(tag.Trim().ToUpperInvariant()) ?? world.Player;
        if (nation is null) { Check(false, "the mod window tour has a country to play"); return; }
        world.ConfigureSinglePlayer(nation.Id);
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationPause();
        await Wait(1.5);
        var errors = game.VerificationBindModPackage(root);
        Check(errors.Length == 0, "the compiled template binds to the played world" + (errors.Length == 0 ? "" : ": " + errors));
        Check(game.VerificationLivePanels().Contains("example_csharp_mod:overview"), "its declared window is offered");
        game.Call("OpenScreen", "Mods");
        await Wait(1.2);
        MeasureFit(game, "Mods", strict: true);
        var title = game.FindChild("ModPanelTitle", true, false) as Label;
        Check(title is { Visible: true } && title.IsVisibleInTree(), "the mod's window is drawn with its title");
        await Capture("mod-window");
        var press = game.FindChildren("*", "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.IsVisibleInTree() && b.Text.Contains("1", StringComparison.Ordinal) && b.GetParent()?.Name.ToString().StartsWith("ModPanel", StringComparison.Ordinal) == true);
        Check(press is not null, "the window's button is there");
        press?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(0.8);
        var note = game.FindChild("ModPanelNote", true, false) as Label;
        GD.Print($"TOUR_MODWINDOW note='{note?.Text}'");
        Check(note is { Visible: true } && note.Text.Length > 0, "a press answers in the window");
        await Capture("mod-window-pressed");
        game.VerificationCloseScreens();
    }
}

public partial class DealOrForceGame
{
    internal void VerificationRefreshShell() => RefreshNewShell(force: true);

    /// <summary>
    /// Bind a compiled mod package (its built folder) to the world being played, through the production loader:
    /// added to the enabled packages, its windows declared, its code started for this campaign. Returns the
    /// package's errors, empty when it bound.
    /// </summary>
    internal string VerificationBindModPackage(string root)
    {
        var manifest = System.Text.Json.JsonSerializer.Deserialize<DealOrForce.Modding.ModManifest>(
            System.IO.File.ReadAllText(System.IO.Path.Combine(root, "manifest.json")));
        var package = new DealOrForce.Modding.ModPackage { Manifest = manifest, PhysicalRoot = root, VirtualRoot = "user://mods/probe" };
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var packages = (System.Collections.Generic.List<DealOrForce.Modding.ModPackage>)typeof(DealOrForce.Modding.ModLoader)
            .GetField("_packages", flags)!.GetValue(_modLoader);
        packages.Add(package);
        var panels = (DealOrForce.Modding.ModPanelCatalog)typeof(DealOrForce.Modding.ModLoader).GetField("_panels", flags)!.GetValue(_modLoader);
        panels.ResetDeclarations(packages.Where(p => !p.IsContentPack)
            .Select(p => (p.Manifest.Id, (System.Collections.Generic.IEnumerable<DealOrForce.Modding.ModPanelDeclaration>)p.Manifest.Panels)));
        RebindCodeMods(fromSave: false);
        return string.Join(" | ", package.Errors);
    }

    internal string[] VerificationLivePanels() => _modLoader.LivePanels().Select(p => p.FullId).ToArray();

    /// <summary>
    /// Every campaign screen that is open, closed the way the game closes it (CampaignScreen's table).
    /// The closers the tour named by hand missed Laws, and a workspace left open over the map took the
    /// alert column and the camera from the release check that came next.
    /// </summary>
    internal void VerificationCloseScreens()
    {
        foreach (var screen in new[] { "Situation", "State Affairs", "Ledger", "Wars", "Diplomacy", "Laws", "Doctrines",
                     "Trade", "Production", "Support", "Research", "Conflicts", "Economy", "Nation", "Decisions", "Mods" })
        {
            var (open, close) = CampaignScreen(screen);
            if (open) close();
        }
    }

    // Seams for the fit pass: the settings pages and the pause menu by direct calls (see VerificationOpenLedger).
    internal void VerificationShowSettings(string category) { ShowSettings(); ShowSettingsCategory(category); }
    internal void VerificationHideSettings() => HideSettings();
    internal void VerificationShowPause() => ShowPauseMenu();
    internal void VerificationHidePause() => HidePauseMenu();
}
