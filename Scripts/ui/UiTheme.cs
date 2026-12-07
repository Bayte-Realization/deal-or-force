using System;
using System.Collections.Generic;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The Godot side of <see cref="InterfaceSkin"/>: turns a named token into a real
/// <see cref="Color"/> and caches the result, so drawing code can ask for a role by name
/// on every frame without re-parsing a hex string each time.
///
/// The split matters. <see cref="InterfaceSkin"/> holds the data and knows nothing about
/// the engine, which is what lets the headless bench load and validate a mod's skin without
/// a renderer; this class is the only place that turns that data into engine types.
/// </summary>
internal static class Ui
{
    private static readonly Dictionary<string, Color> Cache = new();

    static Ui() => InterfaceSkin.Changed += Invalidate;

    /// <summary>A token's colour. Unknown tokens come back magenta, loudly and without throwing.</summary>
    internal static Color Colour(string token)
    {
        if (Cache.TryGetValue(token, out var cached)) return cached;
        var colour = new Color(InterfaceSkin.Colour(token));
        Cache[token] = colour;
        return colour;
    }

    /// <summary>A token's colour at a different opacity, without inventing a second token for it.</summary>
    internal static Color Colour(string token, float alpha)
    {
        var colour = Colour(token);
        colour.A = alpha;
        return colour;
    }

    internal static float Metric(string token, float fallback) => InterfaceSkin.Metric(token, fallback);

    /// <summary>
    /// Physical canvas-to-viewport scale for readability floors. Returns 1 when the viewport is
    /// zero-sized (Godot 4.8-beta5 headless or a minimized desktop window), instead of 0.01 which
    /// blows up gutters, flags, and minimum row heights by 100x.
    /// </summary>
    internal static float PixelScale(Control control)
    {
        if (control is null || !GodotObject.IsInstanceValid(control) || !control.IsInsideTree()) return 1f;
        var viewport = control.GetViewport();
        if (viewport is null) return 1f;
        var scale = (viewport.GetStretchTransform() * control.GetGlobalTransformWithCanvas()).Scale.Abs();
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y)) return 1f;
        var min = MathF.Min(scale.X, scale.Y);
        return min > 1e-4f ? MathF.Max(.01f, min) : 1f;
    }

    /// <summary>
    /// The steps the interface is allowed to set text in.
    ///
    /// Read from the skin's own type tokens rather than hard-coded, so a mod that retunes the
    /// scale retunes it everywhere. The fallback is the scale the base game ships, which is
    /// what a caller gets when the folder is missing or a token was renamed.
    /// </summary>
    private static readonly int[] FallbackSteps = { 10, 11, 12, 13, 16, 20, 24, 28, 34 };

    private static int[] _steps;

    internal static IReadOnlyList<int> TypeSteps => _steps ??= ReadSteps();

    private static int[] ReadSteps()
    {
        var names = new[]
        {
            "ui.font.micro", "ui.font.caption", "ui.font.body", "ui.font.button",
            "ui.font.heading", "ui.font.title", "ui.font.screen_title", "ui.font.heading_large",
            "ui.font.display", "ui.font.display_large"
        };
        var found = new List<int>();
        foreach (var name in names)
        {
            var value = (int)MathF.Round(Metric(name, 0f));
            if (value > 0 && !found.Contains(value)) found.Add(value);
        }
        found.Sort();
        return found.Count >= 4 ? found.ToArray() : FallbackSteps;
    }

    /// <summary>
    /// The nearest step of the scale to the size a call site asked for.
    ///
    /// The interface grew twenty-four text sizes one call at a time; a screen that asks for
    /// 17 px gets the 16 px step and the layout stops being a set of near-misses. Nothing is
    /// made unreadable by this: the scale's smallest step is ten.
    /// </summary>
    internal static int TypeStep(int requested)
    {
        var steps = TypeSteps;
        var best = steps[0];
        var distance = int.MaxValue;
        foreach (var step in steps)
        {
            var candidate = Math.Abs(step - requested);
            if (candidate >= distance) continue;
            distance = candidate;
            best = step;
        }
        return best;
    }

    /// <summary>Type steps at or above this are set in the display face: they are headings.</summary>
    internal const int DisplayThreshold = 16;

    /// <summary>
    /// The size a caption is set in on this device. Every font size the interface sets passes here.
    ///
    /// The interface was drawn for a monitor. On a phone held sideways one canvas pixel is half a
    /// dp, so the scale's smallest step (10) came out at 5 sp and body text (12-13) at 6-6.5 sp,
    /// against the 12 sp Android treats as a floor. The setting "Text size on a phone" lifts the
    /// smallest step to a floor and stretches the steps above it towards the headings, which keep
    /// their size: the order of the scale stays and its small end grows. Off a phone, and with the
    /// setting at "As on a PC", the size is the one asked for.
    /// </summary>
    internal static int Text(int px)
    {
        var floor = PhoneTextFloor;
        if (floor <= 0 || px <= 0 || px >= PhoneTextTop) return px;
        var smallest = TypeSteps[0];
        if (floor <= smallest) return px;
        if (px <= smallest) return Math.Max(px, (int)MathF.Round(floor * px / (float)smallest));
        var along = (px - smallest) / (float)(PhoneTextTop - smallest);
        return (int)MathF.Round(floor + along * (PhoneTextTop - floor));
    }

    /// <summary>
    /// The size of a caption in the campaign HUD's fixed chrome (the corner's figures, the army
    /// strip, the touch-mode switches), which keeps it on a phone too. Those cells have the width
    /// the PC gives them, and larger words there are cut to their first letters; they grow with the
    /// phone's own HUD layout (docs/ANDROID_UI_PASS_2026_12_03_RU.md, item 2), not with the scale.
    /// </summary>
    internal static int ChromeText(int px) => px;

    /// <summary>Headings at this size and above keep it on a phone.</summary>
    internal const int PhoneTextTop = 26;

    /// <summary>The setting that picks the floor; its values are canvas pixels, "0" meaning as on a PC.</summary>
    internal const string PhoneTextSetting = "phone_text_size";

    /// <summary>
    /// The floor when the setting is missing from the data (an older skin or a mod): as on a PC. A floor of 16 by
    /// default (0.9.3.6) overflowed every window still laid out for a monitor; a larger size is the player's choice
    /// until those windows have phone layouts.
    /// </summary>
    private const int PhoneTextDefault = 0;

    private static int _phoneTextFloor;
    private static ulong _phoneTextFrame = ulong.MaxValue;

    /// <summary>The canvas size of the smallest step on this device, or 0 for the size asked for. Read once a frame.</summary>
    internal static int PhoneTextFloor
    {
        get
        {
            if (PlatformProfile.Current?.IsTouchPrimary != true) return 0;
            var frame = Engine.GetProcessFrames();
            if (frame == _phoneTextFrame) return _phoneTextFloor;
            _phoneTextFrame = frame;
            var chosen = SettingsCatalog.Chosen(PhoneTextSetting);
            _phoneTextFloor = int.TryParse(chosen, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var floor)
                ? Math.Clamp(floor, 0, 24)
                : PhoneTextDefault;
            return _phoneTextFloor;
        }
    }

    /// <summary>
    /// How tightly the interface packs its rows: 1 is comfortable, below is compact.
    ///
    /// Read from `hud.density` in the skin so one number retunes every list in the game, and so
    /// a player on a 1280×720 screen can have the same content in less height without a second
    /// layout. Clamped, because a density of zero is an unreadable pile and a density of three
    /// is a page of air.
    /// </summary>
    internal static float Density => Math.Clamp(Metric("hud.density", 1f), 0.8f, 1.25f);

    /// <summary>A spacing value in pixels, scaled by the density and kept to whole pixels.</summary>
    internal static int Gap(float pixels) => Math.Max(0, (int)MathF.Round(pixels * Density));

    /// <summary>The serif the game uses for headings and document heads.</summary>
    internal static Font DisplayFont => PresentationFonts.For("ui.display");

    /// <summary>The interface face with tabular figures: digits that line up in a column.</summary>
    internal static Font NumberFont => PresentationFonts.Tabular();

    private static readonly Dictionary<string, Font> TrackedCache = new();

    /// <summary>
    /// Devanagari joins consonants under a continuous shirorekha bar and CJK glyphs already fill
    /// a fixed em square, so positive glyph tracking tears conjuncts or loosens micro-labels.
    /// </summary>
    internal static bool SuppressesGlyphTracking(string language) =>
        language is "hindi" or "chinese_simplified" or "chinese_traditional" or "cantonese";

    /// <summary>
    /// A letter-spaced face for upper-case micro-labels.
    ///
    /// Capitals are drawn to sit next to lower-case letters, so a word set entirely in them
    /// reads as crowded and slightly cheap. One pixel of tracking is the difference between a
    /// label that looks typeset and one that looks like a spreadsheet column header.
    /// </summary>
    internal static Font Tracked(string role = "ui.default")
    {
        var noTrack = SuppressesGlyphTracking(Loc.Language);
        var key = noTrack ? role + ":notrack" : role + ":track";
        if (TrackedCache.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
        var tracking = (int)MathF.Round(Metric("ui.font.track_caps", 1f));
        var variation = new FontVariation
        {
            BaseFont = PresentationFonts.For(role),
            SpacingGlyph = noTrack ? 0 : Math.Clamp(tracking, 0, 4)
        };
        return TrackedCache[key] = variation;
    }

    /// <summary>
    /// A tooltip, broken into lines a person can read.
    ///
    /// Godot draws a tooltip one line per line it is handed and never wraps on its own, so a
    /// sentence of any length arrives as a thousand pixels of text running off the side of
    /// the screen. Every tooltip in the game goes through here for that reason.
    ///
    /// The measure is counted in characters rather than in pixels because a tooltip is
    /// composed long before it is given a font, and because it has to survive translation:
    /// the Russian of one of these lines runs about a third longer than the English, so a
    /// measure tuned in pixels on the English would break in the language being read.
    /// </summary>
    /// <summary>
    /// How wide a tooltip may get before it wraps, in characters. A preference, because
    /// what is comfortable depends on the display and on the reader.
    /// </summary>
    internal static int TooltipMeasure { get; set; } = 84;

    internal static string Tip(string text) => Tip(text, TooltipMeasure);

    internal static string Tip(string text, int measure)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // A finger asks for a tooltip by holding (TooltipKeeper), and there it is wrapped to the screen's width:
        // nothing is laid out here for the many that are never asked for.
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true) return Loc.Get(text);
        // Looked up before it is wrapped, and only here: a good half of the tooltips in
        // the game are handed a string that arrived as a variable and so never passed a
        // Tr of their own. Text already translated, or composed at runtime out of several
        // pieces, misses the table and comes back unchanged.
        text = Loc.Get(text);
        var wrapped = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            if (paragraph.Length <= measure) { wrapped.Add(paragraph); continue; }
            var line = new System.Text.StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > measure)
                {
                    wrapped.Add(line.ToString());
                    line.Clear();
                }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            wrapped.Add(line.ToString());
        }
        return string.Join("\n", wrapped);
    }

    /// <summary>
    /// The key a panel is placed by on this device: the key with ".touch" added on a touch-first
    /// device when the panel data has one, the key itself everywhere else. A phone shows the PC's
    /// panels on a 720-line canvas where a pixel is half a dp; a few of them need another rectangle
    /// there, and a rectangle is data, so the phone's one is a second key beside the first.
    /// </summary>
    internal static string ForDevice(string key) =>
        key is not null && PlatformProfile.Current?.IsTouchPrimary == true && InterfaceSkin.HasLayout(key + ".touch")
            ? key + ".touch"
            : key;

    /// <summary>
    /// Put a panel where the layout says it goes. Sixty-four anchor and offset assignments
    /// used to be spread across a dozen files; a panel is a name now, and the rectangle
    /// behind the name is data a mod can move.
    /// </summary>
    internal static T Place<T>(T control, string key) where T : Control
    {
        control.SetMeta("skin_layout", key);
        var rect = InterfaceSkin.Layout(ForDevice(key));
        control.AnchorLeft = rect.AnchorLeft;
        control.AnchorTop = rect.AnchorTop;
        control.AnchorRight = rect.AnchorRight;
        control.AnchorBottom = rect.AnchorBottom;
        control.OffsetLeft = rect.OffsetLeft;
        control.OffsetTop = rect.OffsetTop;
        control.OffsetRight = rect.OffsetRight;
        control.OffsetBottom = rect.OffsetBottom;
        // A key may also name the material the panel is drawn in (game/interface/10_materials.json).
        // Keys that do not - every panel today - are left exactly as their own code styled them.
        MaterialStyles.ApplyLayout(control, key);
        return control;
    }

    /// <summary>A material role's surface: `plate`, `well`, `button.primary`... (MaterialStyles).</summary>
    internal static StyleBox Surface(string role,
        InterfaceMaterials.SurfaceState state = InterfaceMaterials.SurfaceState.Normal) =>
        MaterialStyles.Surface(role, state);

    /// <summary>
    /// Shared Sovereign Brass &amp; Obsidian flat chrome box for HUD plates, hover states, and
    /// framed cards. Every colour resolves through <see cref="Colour(string, float)"/>.
    /// </summary>
    internal static StyleBoxFlat ChromeBox(
        string bgToken,
        float bgAlpha,
        string borderToken,
        float borderAlpha = 1f,
        int cornerRadius = 3,
        int borderWidth = 1,
        int padX = 0,
        int padY = 0,
        int leftBorderWidth = -1)
    {
        var box = new StyleBoxFlat
        {
            BgColor = Colour(bgToken, bgAlpha),
            BorderColor = Colour(borderToken, borderAlpha),
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
        box.SetBorderWidthAll(borderWidth);
        if (leftBorderWidth >= 0) box.BorderWidthLeft = leftBorderWidth;
        box.SetCornerRadiusAll(cornerRadius);
        return box;
    }

    internal static string ColourToken(Color colour)
    {
        foreach (var entry in InterfaceSkin.Tokens)
            if (new Color(entry.Value).IsEqualApprox(colour)) return entry.Token;
        return "";
    }

    /// <summary>Drop every cached brush. Called automatically when a mod reloads the skin.</summary>
    internal static void Invalidate() => Cache.Clear();

    /// <summary>
    /// Focuses a search/text/numeric input on desktop while suppressing automatic virtual-keyboard
    /// popups on touch-primary devices (phones/tablets). On touch devices, configures LineEdit so
    /// the IME opens only on explicit user tap and closes on submit or focus exit.
    /// </summary>
    public static void FocusInputIfDesktop(Control input)
    {
        if (input is null || !GodotObject.IsInstanceValid(input)) return;
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        if (input is LineEdit edit) ConfigureTouchInput(edit, touch);
        if (touch)
        {
            if (input.HasFocus()) input.ReleaseFocus();
            // A touch screen on a computer has no on-screen keyboard to hide, and the engine says so in red.
            if (DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard)) DisplayServer.VirtualKeyboardHide();
            return;
        }
        // A panel built before it is added (the content editor opened from a package picker) asks for
        // focus while still outside the tree; Godot refuses that with an error. Focus it once it enters.
        if (!input.IsInsideTree())
        {
            input.Connect(Node.SignalName.TreeEntered, Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(input) && input.IsInsideTree()) input.GrabFocus();
            }), (uint)GodotObject.ConnectFlags.OneShot);
            return;
        }
        input.GrabFocus();
    }

    /// <summary>
    /// Ensures a <see cref="LineEdit"/> never auto-pops the mobile IME on programmatic focus and
    /// instead shows the virtual keyboard strictly on explicit tap release, hiding on submit/blur.
    /// </summary>
    public static void ConfigureTouchInput(LineEdit edit, bool? isTouch = null)
    {
        if (edit is null || !GodotObject.IsInstanceValid(edit)) return;
        var touch = isTouch ?? (PlatformProfile.Current?.IsTouchPrimary == true);
        if (!touch) return;
        edit.VirtualKeyboardShowOnFocus = false;
        edit.FocusMode = Control.FocusModeEnum.Click;
        if (edit.HasMeta("touch_ime_wired")) return;
        edit.SetMeta("touch_ime_wired", true);
        edit.GuiInput += ev =>
        {
            if ((ev is InputEventScreenTouch st && !st.Pressed) ||
                (ev is InputEventMouseButton mb && !mb.Pressed && mb.ButtonIndex == MouseButton.Left))
            {
                edit.GrabFocus();
                if (DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard))
                    DisplayServer.VirtualKeyboardShow(edit.Text, edit.GetGlobalRect(),
                    (DisplayServer.VirtualKeyboardType)(int)edit.VirtualKeyboardType, edit.MaxLength);
            }
        };
        edit.TextSubmitted += _ => { edit.ReleaseFocus(); HideVirtualKeyboard(); };
        edit.FocusExited += HideVirtualKeyboard;
    }

    private static void HideVirtualKeyboard()
    {
        if (DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard)) DisplayServer.VirtualKeyboardHide();
    }
}
