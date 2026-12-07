using Godot;
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

internal static class PresentationFonts
{
    internal const int MapMsdfPixelRange = 40;
    private static readonly Dictionary<string, Font> Faces = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsMapLabelRole(string role) =>
        string.Equals(role, "map.countries", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "map.cities", StringComparison.OrdinalIgnoreCase);

    static PresentationFonts()
    {
        // Loading a new campaign/mod catalog invalidates roles, not live users of the old
        // fonts. Do not Dispose fonts that existing Controls/Label3Ds still reference.
        FontCatalog.Changed += () => { lock (Faces) Faces.Clear(); };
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

    public static Font Tabular(string role = "ui.default")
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
        if (file.Length > 0 && ResourceLoader.Exists(file))
        {
            var supplied = GD.Load<Font>(file);
            if (supplied is not null)
            {
                if (isMap && supplied is FontFile fileFont)
                {
                    var clone = (FontFile)fileFont.Duplicate();
                    clone.MultichannelSignedDistanceField = true;
                    clone.MsdfPixelRange = MapMsdfPixelRange;
                    clone.MsdfSize = msdfSize;
                    return clone;
                }
                return supplied;
            }
        }
        var families = FontCatalog.FamiliesOf(role);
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
