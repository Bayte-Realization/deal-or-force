using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The language setting, drawn as the languages themselves: each one a button with its flag,
/// its name in itself and, under it in smaller type, its name in English.
///
/// A drop-down of twelve names in twelve scripts says nothing to the player who opened it by
/// mistake in one he cannot read; a flag and an English name beside "简体中文" do. The list is
/// a flowing row of buttons like the graphics sets (<see cref="PresetRows"/>), so it wraps to
/// as many columns as the window has room for - two on a phone, five on a desktop - and is
/// never squeezed. The language being read is lit. Both settings screens draw it, and the
/// "Language: ..." buttons of the menus open the settings on it.
///
/// Which languages there are is the catalogue's business (<see cref="Loc.Languages"/>): every
/// folder in `localization/` of the base game and of every enabled mod with a `_language.json`
/// or a table in it. A translation that is not finished (its descriptor's `coverage` under 100)
/// carries that figure at the right of its button and says in its tooltip that the rest of the
/// game reads in English: it is offered, never hidden, and never passed off as complete.
/// </summary>
public static class LanguageRows
{
    public const string SettingId = "language";

    private static readonly List<(Control Root, Action Show)> Live = new();

    public static bool IsLanguageSetting(string id) =>
        string.Equals(id, SettingId, StringComparison.OrdinalIgnoreCase);

    public static void Build(SettingDefinition definition, Container parent, Action<string> applied)
    {
        var block = new VBoxContainer { Name = "LanguageRows", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 6);
        parent.AddChild(block);

        var name = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Name), 16, MenuChromeTheme.BrassHi);
        MenuChromeTheme.StyleExistingLabel(name, 16, MenuChromeTheme.BrassHi);
        block.AddChild(name);
        if (definition.Description.Length > 0)
        {
            var note = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Description), 12, MenuChromeTheme.PaperFaint);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(note);
        }

        var flow = new HFlowContainer { Name = "LanguageChoices", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 6);
        flow.AddThemeConstantOverride("v_separation", 6);
        block.AddChild(flow);

        var touch = SettingsCatalog.TouchDevice;
        // Two lines of text at whatever size the phone's text floor makes them, and never
        // shorter than the screen's other controls (SettingsRows: 32, and 52 on a phone).
        var height = MathF.Max(touch ? 52f : 40f, MathF.Ceiling((Ui.Text(NativeSize) + Ui.Text(EnglishSize)) * 1.3f) + 10f);
        // Wide enough for "Português (Brasil)" beside its flag and a coverage figure.
        var width = MathF.Max(touch ? 236f : 220f, Ui.Text(NativeSize) * 14f);
        var flagHeight = touch ? 24f : 20f;

        var buttons = new List<(Button Button, Label Native, string Id)>();
        var languages = definition.Values.Count > 0 ? (IReadOnlyList<string>)definition.Values : Loc.Languages;
        foreach (var language in languages)
        {
            var info = Loc.Describe(language);
            var chosen = info.Id;
            var sameName = string.Equals(info.NativeName, info.EnglishName, StringComparison.Ordinal);
            var button = new Button
            {
                Name = "Language_" + info.Id,
                CustomMinimumSize = new Vector2(width, height),
                ClipContents = true,
                // Names, not phrases: set as they are, never through the table (which would make
                // "German" a nationality in Russian) and so never through Ui.Tip either.
                TooltipText = (sameName ? info.NativeName : info.NativeName + " · " + info.EnglishName) +
                    (info.Partial ? "\n" + Loc.Format(PartialTip, info.Coverage) : "")
            };
            button.Pressed += () =>
            {
                SettingsCatalog.Store(definition.Id, chosen);
                applied?.Invoke(definition.Id);
                Refresh();
            };

            var inner = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            inner.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            inner.OffsetLeft = 10;
            inner.OffsetRight = -8;
            inner.AddThemeConstantOverride("separation", 8);
            button.AddChild(inner);

            var flag = DealOrForceGame.FlagFrame(FlagTexture(info.Flag), flagHeight);
            flag.MouseFilter = Control.MouseFilterEnum.Ignore;
            foreach (var child in flag.GetChildren())
                if (child is Control control) control.MouseFilter = Control.MouseFilterEnum.Ignore;
            inner.AddChild(flag);

            var words = new VBoxContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                Alignment = BoxContainer.AlignmentMode.Center
            };
            words.AddThemeConstantOverride("separation", -2);
            inner.AddChild(words);

            // Each name is shaped in its own language, so "繁體中文" takes a Traditional face and
            // "हिन्दी" its conjuncts whatever language the screen around it is in.
            var native = Words(info.NativeName, NativeSize, MenuChromeTheme.PaperDim, info.TextLocale);
            words.AddChild(native);
            if (!sameName) words.AddChild(Words(info.EnglishName, EnglishSize, MenuChromeTheme.PaperFaint, "en"));
            if (info.Partial)
            {
                var share = Words(Loc.Format("fmt.percent", info.Coverage), EnglishSize, MenuChromeTheme.PaperFaint, "");
                share.Name = "Coverage";
                share.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
                share.ClipText = false;
                share.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
                inner.AddChild(share);
            }

            flow.AddChild(button);
            buttons.Add((button, native, info.Id));
        }
        parent.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));

        void Show()
        {
            foreach (var (button, native, id) in buttons)
            {
                var lit = string.Equals(id, Loc.Language, StringComparison.OrdinalIgnoreCase);
                MenuChromeTheme.StylePlateButton(button, lit, NativeSize);
                native.AddThemeColorOverride("font_color", lit ? MenuChromeTheme.Paper : MenuChromeTheme.PaperDim);
            }
        }
        DealOrForceGame.WhileInTree(block, () => Live.Add((block, Show)), () => Live.Remove((block, Show)));
        Show();
    }

    private const int NativeSize = 13;
    private const string PartialTip = "Partial translation: {0}% of the text. The rest reads in English.";
    private const int EnglishSize = 11;

    /// <summary>
    /// A language's name as it is written: a plain label that no translation pass touches
    /// (RowLabel and Title look their text up and mark it for the next language switch).
    /// </summary>
    private static Label Words(string text, int size, Color colour, string language)
    {
        var label = new Label
        {
            Text = text ?? "",
            AutowrapMode = TextServer.AutowrapMode.Off,
            VerticalAlignment = VerticalAlignment.Center
        };
        MenuChromeTheme.StyleExistingLabel(label, size, colour);
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (!string.IsNullOrEmpty(language)) label.Language = language;
        return label;
    }

    /// <summary>Lights the language being read, on every screen that shows the list.</summary>
    public static void Refresh()
    {
        Live.RemoveAll(row => !GodotObject.IsInstanceValid(row.Root) || row.Root.IsQueuedForDeletion());
        foreach (var row in Live) row.Show();
    }

    /// <summary>
    /// A language's flag: the plain picture of the country its descriptor names
    /// (`gfx/flags/flag_fra.png`), never that country's flag of the moment in a campaign - French
    /// does not change its flag when France has a revolution.
    /// </summary>
    internal static Texture2D FlagTexture(string tag) =>
        string.IsNullOrWhiteSpace(tag) ? null : DealOrForceGame.FlagSpriteTexture("flag_" + tag.Trim().ToLowerInvariant());

    /// <summary>
    /// The current language's flag on a menu's "Language: ..." button, in the place its icon
    /// stands, so the way back to a readable language can be found in a script one cannot read.
    /// Falls back to the menu's own language icon when the language names no flag.
    /// </summary>
    internal static void MarkMenuButton(Button button)
    {
        if (button is null || !GodotObject.IsInstanceValid(button)) return;
        // The skin's switch for the menu's icons covers this one too (ChromePlateArt).
        button.Icon = null;
        if (InterfaceSkin.Metric("shell.menu_icons_enabled", 1.0f) < 0.5f) return;
        var texture = FlagTexture(Loc.Describe(Loc.Language).Flag);
        if (texture is null)
        {
            ChromePlateArt.ApplyMenuButtonIcon(button, "icon_menu_language");
            return;
        }
        // The same slot as the other menu icons: 20 wide, 10 to the caption.
        button.Icon = texture;
        button.ExpandIcon = true;
        button.AddThemeConstantOverride("icon_max_width", 20);
        button.AddThemeConstantOverride("h_separation", 10);
    }

    /// <summary>The settings category the language list is on, for the menus to open.</summary>
    internal static string Category() => SettingsCatalog.Of(SettingId)?.Category is { Length: > 0 } category ? category : "interface";
}
