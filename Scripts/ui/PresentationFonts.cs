using Godot;
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

internal static class PresentationFonts
{
    internal const int MapMsdfPixelRange = 40;
    private static readonly Dictionary<string, Font> Faces = new(StringComparer.OrdinalIgnoreCase);

    private static int _revision = 1;
    internal static int Revision => System.Threading.Volatile.Read(ref _revision);
    internal static float Scale(string role) => FontCatalog.ScaleOf(role);
    internal static bool IsMapLabelRole(string role) =>
        role.StartsWith("map.", StringComparison.OrdinalIgnoreCase);

    static PresentationFonts()
    {
        // Catalogue changes may come from the loader thread. Only invalidate here.
        FontCatalog.Changed += () =>
        {
            lock (Faces)
            {
                Faces.Clear();
                LanguageFaces.Clear();
                System.Threading.Interlocked.Increment(ref _revision);
            }
        };
    }

    // A Control's local override only affects that Control. Apply a theme to
    // its descendants, preserving more specific overrides and icon fonts.
    internal static int ApplyTheme(Control root)
    {
        var revision = Revision;
        // Merge once. Writing individual roles on the live theme makes every
        // control reflow for every role after the loading screen closes.
        var theme = new Theme();
        theme.DefaultFont = For("ui.default");
        foreach (var type in new[] { "Button", "CheckButton", "CheckBox", "MenuButton", "OptionButton", "PopupMenu" })
            theme.SetFont("font", type, For("ui.buttons"));
        foreach (var type in new[] { "LineEdit", "TextEdit" })
            theme.SetFont("font", type, For("ui.inputs"));
        theme.SetFont("font", "TooltipLabel", For("ui.tooltips"));
        theme.SetFont("normal_font", "RichTextLabel", For("ui.default"));
        theme.SetFont("bold_font", "RichTextLabel", For("shell.serif_bold"));
        if (root.Theme is { } current)
        {
            using (theme)
            {
                current.MergeWith(theme);
                if (current.DefaultFont != theme.DefaultFont) current.DefaultFont = theme.DefaultFont;
            }
        }
        else root.Theme = theme;
        return revision;
    }

    public static Font For(string role)
    {
        lock (Faces)
        {
            if (Faces.TryGetValue(role, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
            var font = Load(role);
            SetLanguageFallbacks(font, IsMapLabelRole(role));
            return Faces[role] = font;
        }
    }

    // ---- the language's own typefaces -------------------------------------------------------

    private static readonly Dictionary<string, Font> LanguageFaces = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Put the current language's typefaces (its descriptor's `fonts`) first among every
    /// interface face's fallbacks, and drop the previous language's.
    ///
    /// The faces the interface is set in carry Latin and Cyrillic and nothing else. A letter they
    /// lack goes down the face's fallbacks and then to the system's own choice
    /// (`allow_system_fallback`, on for every face here), which the engine makes by the text's
    /// locale. The descriptor's list is what makes that choice deterministic on a desktop -
    /// Microsoft YaHei UI for Simplified Chinese rather than whichever CJK face Windows offers
    /// first, Nirmala UI for Devanagari - and the only way to bring a face of one's own: a mod's
    /// font file listed there is loaded and used before any system face.
    ///
    /// Only the current language's faces are loaded: a CJK system face is twenty megabytes, and
    /// a player reading English should not hold three of them for the language list's sake (its
    /// native names still render, through the system fallback). Android has no family names to
    /// ask for - its CJK and Devanagari faces are reached by locale alone - so only font files
    /// are loaded there.
    /// </summary>
    internal static void ApplyLanguageFallbacks()
    {
        lock (Faces)
        {
            LanguageFaces.Clear();
            System.Threading.Interlocked.Increment(ref _revision);
            foreach (var (role, font) in Faces)
                if (GodotObject.IsInstanceValid(font)) SetLanguageFallbacks(font, IsMapLabelRole(role));
            if (ThemeDB.FallbackFont is { } engine && GodotObject.IsInstanceValid(engine)) SetLanguageFallbacks(engine, false);
        }
    }

    private static void SetLanguageFallbacks(Font font, bool msdf)
    {
        // A variation draws with its base face's fallbacks; the base gets them itself.
        if (font is null || font is FontVariation) return;
        var chain = new Godot.Collections.Array<Font>();
        foreach (var face in LanguageChain(msdf))
            if (!ReferenceEquals(face, font)) chain.Add(face);
        if (font.Fallbacks.Count == chain.Count)
        {
            var same = true;
            for (var i = 0; i < chain.Count && same; i++) same = ReferenceEquals(font.Fallbacks[i], chain[i]);
            if (same) return;
        }
        font.Fallbacks = chain;
    }

    private static List<Font> LanguageChain(bool msdf)
    {
        var chain = new List<Font>();
        var systemFamilies = OS.HasFeature("android") || OS.HasFeature("web") ? null : new List<string>();
        foreach (var entry in Loc.FontsOf(Loc.Language))
        {
            if (LanguageDescriptor.IsFontFile(entry))
            {
                Flush();
                if (FileFace(entry, msdf) is { } file) chain.Add(file);
            }
            else systemFamilies?.Add(entry);
        }
        Flush();
        return chain;

        void Flush()
        {
            if (systemFamilies is not { Count: > 0 }) return;
            var key = (msdf ? "msdf|" : "") + string.Join("|", systemFamilies);
            if (!LanguageFaces.TryGetValue(key, out var face) || !GodotObject.IsInstanceValid(face))
            {
                var system = new SystemFont { FontNames = systemFamilies.ToArray() };
                if (msdf)
                {
                    system.MultichannelSignedDistanceField = true;
                    system.MsdfPixelRange = MapMsdfPixelRange;
                }
                LanguageFaces[key] = face = system;
            }
            chain.Add(face);
            systemFamilies.Clear();
        }
    }

    private static Font FileFace(string path, bool msdf)
    {
        var key = (msdf ? "msdf|" : "") + path;
        if (LanguageFaces.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
        Font face = null;
        try
        {
            if (path.StartsWith("res://", StringComparison.Ordinal) || path.StartsWith("user://", StringComparison.Ordinal))
                face = ResourceLoader.Exists(path) ? GD.Load<Font>(path) : null;
            else if (System.IO.File.Exists(path))
            {
                var file = new FontFile();
                face = file.LoadDynamicFont(path) == Error.Ok ? file : null;
            }
            if (face is FontFile loaded && msdf)
            {
                var clone = (FontFile)loaded.Duplicate();
                clone.MultichannelSignedDistanceField = true;
                clone.MsdfPixelRange = MapMsdfPixelRange;
                face = clone;
            }
        }
        catch (Exception exception)
        {
            GD.PushWarning($"[fonts] {path}: {exception.Message}");
            face = null;
        }
        if (face is not null) LanguageFaces[key] = face;
        return face;
    }

    public static Font Tabular(string role = "ui.numbers")
    {
        var key = role + ":tnum";
        lock (Faces)
        {
            if (Faces.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
            var baseFont = For(role);
            var variation = new FontVariation
            {
                BaseFont = baseFont,
                OpentypeFeatures = new Godot.Collections.Dictionary { { "tnum", 1 } }
            };
            return Faces[key] = variation;
        }
    }

    private static Font Load(string role)
    {
        var isMap = IsMapLabelRole(role);
        var msdfSize = string.Equals(role, "map.countries", StringComparison.OrdinalIgnoreCase) ? 64 : 48;
        var file = FontCatalog.FileOf(role);
        var families = FontCatalog.FamiliesOf(role);
        if (file.Length > 0)
        {
            var key = (isMap ? $"map.file/{msdfSize}/" : "file/") + file;
            if (Faces.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached)) return cached;
            // Loose mods and fonts added after the PCK was exported have no
            // Godot import. Load their actual TTF/OTF with a shared FontFile.
            var physical = FontCatalog.PhysicalFileOf(role);
            Font face = null;
            if (System.IO.File.Exists(physical) &&
                System.IO.Path.GetExtension(physical).ToLowerInvariant() is ".ttf" or ".otf")
            {
                var external = new FontFile();
                if (external.LoadDynamicFont(physical) == Error.Ok) face = external;
                else external.Dispose();
            }
            if (face is null && ResourceLoader.Exists(file)) face = GD.Load<Font>(file);
            if (face is FontFile supplied && isMap)
            {
                if (supplied.ResourcePath.Length > 0) supplied = (FontFile)supplied.Duplicate();
                supplied.MultichannelSignedDistanceField = true;
                supplied.MsdfPixelRange = MapMsdfPixelRange;
                supplied.MsdfSize = msdfSize;
                face = supplied;
            }
            if (face is not null) return Faces[key] = face;
        }
        if (families.Length == 0 && role != "ui.default" && role.StartsWith("ui.", StringComparison.Ordinal))
            return For("ui.default");
        if (families.Length > 0)
        {
            var sys = new SystemFont { FontNames = families };
            if (isMap)
            {
                sys.MultichannelSignedDistanceField = true;
                sys.MsdfPixelRange = MapMsdfPixelRange;
                sys.MsdfSize = msdfSize;
            }
            return sys;
        }
        return ThemeDB.FallbackFont;
    }
}
