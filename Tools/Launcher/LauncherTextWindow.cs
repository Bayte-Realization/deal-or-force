using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DealOrForce.Launcher;

/// <summary>The half of the launcher's languages that walks a window. See LauncherText.cs.</summary>
public static partial class L
{
    /// <summary>
    /// Translate every literal the window was built with. The XAML is written in English, which
    /// is the key; this swaps each literal for its translation, and can be run again after the
    /// language changes. Anything bound to data - a mod's name, its version - is not in the table
    /// and is left alone.
    /// </summary>
    public static void TranslateTree(DependencyObject node)
    {
        if (node is Window window) window.Title = Caption(window, "title", window.Title);
        // A bound value is data, and writing to it would cut the binding - only literals move.
        if (node is TextBlock block && !string.IsNullOrEmpty(block.Text) &&
            !BindingOperations.IsDataBound(block, TextBlock.TextProperty)) block.Text = Caption(block, "text", block.Text);
        if (node is ContentControl control && control.Content is string content &&
            !BindingOperations.IsDataBound(control, ContentControl.ContentProperty))
            control.Content = Caption(control, "content", content);
        if (node is FrameworkElement element)
        {
            if (element.ToolTip is string tip) element.ToolTip = Caption(element, "tip", tip);
            var spoken = AutomationProperties.GetName(element);
            if (!string.IsNullOrEmpty(spoken) && !BindingOperations.IsDataBound(element, AutomationProperties.NameProperty))
                AutomationProperties.SetName(element, Caption(element, "name", spoken));
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            TranslateTree(child);
    }

    // The launcher catalog discovers unpacked packages only. In an enabled mod put
    // {"fonts":{"*":"Body.ttf","launcher.heading":{"file":"Display.otf"}}}
    // in fonts/10_faces.json. Both Body.ttf and fonts/Body.ttf refer to fonts/Body.ttf.
    // Later active packages win; a document's specific roles follow its wildcards.
    private static string? _bodyOverride, _headingOverride;

    internal static void ReadLauncherFonts(IEnumerable<string> activeMods)
    {
        _bodyOverride = _headingOverride = null;
        foreach (var root in activeMods)
        {
            try
            {
                var folder = Path.Combine(root, "fonts");
                if (!LocalPath(folder) || !Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (!LocalPath(file) || new FileInfo(file).Length > 256 * 1024) continue;
                        using var data = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file),
                            new() { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
                        var roles = data.RootElement;
                        if (roles.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        if (roles.TryGetProperty("fonts", out var enclosed)) roles = enclosed;
                        if (roles.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var choices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in roles.EnumerateObject())
                        {
                            var role = item.Name.ToLowerInvariant();
                            if (role is not ("*" or "launcher.*" or "ui.default" or "ui.display" or
                                "launcher.default" or "launcher.heading")) continue;
                            var value = item.Value;
                            if (value.ValueKind == System.Text.Json.JsonValueKind.Object &&
                                value.TryGetProperty("file", out var path)) value = path;
                            if (value.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                            var relative = value.GetString()!.Replace('\\', '/');
                            if (relative.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase)) relative = relative[6..];
                            if (FileFace(folder, relative) is { } family) choices[role] = family;
                        }
                        var all = choices.GetValueOrDefault("launcher.*") ?? choices.GetValueOrDefault("*");
                        _bodyOverride = choices.GetValueOrDefault("launcher.default") ??
                            choices.GetValueOrDefault("ui.default") ?? all ?? _bodyOverride;
                        _headingOverride = choices.GetValueOrDefault("launcher.heading") ??
                            choices.GetValueOrDefault("ui.display") ?? all ?? _headingOverride;
                    }
                    catch (Exception ex) when (BadFont(ex) || ex is System.Text.Json.JsonException) { }
                }
            }
            catch (Exception ex) when (BadFont(ex)) { }
        }
    }

    private static bool BadFont(Exception ex) => ex is IOException or UnauthorizedAccessException or
        FormatException or NotSupportedException or ArgumentException or InvalidOperationException or
        System.Security.SecurityException or System.Runtime.InteropServices.COMException;

    // Reject UNC, mapped network drives, junctions and links before entering a directory.
    private static bool LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || path.StartsWith('/')) return false;
        var current = Path.GetPathRoot(path)!;
        if (new DriveInfo(current).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        foreach (var segment in path[current.Length..].Split('\\', '/'))
        {
            if (string.IsNullOrEmpty(segment) || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            current = Path.Combine(current, segment);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private static bool SafeFamily(string name) => name.Length is > 0 and <= 128 &&
        name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')');

    private static string? FileFace(string folder, string relative)
    {
        if (string.IsNullOrEmpty(folder) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            !(relative.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
              relative.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))) return null;
        try
        {
            var path = Path.Combine(folder, relative);
            if (!LocalPath(path) || new FileInfo(path).Length is <= 0 or > 32 * 1024 * 1024) return null;
            var uri = new Uri(path, UriKind.Absolute);
            var family = new GlyphTypeface(uri).FamilyNames.Values.FirstOrDefault(SafeFamily);
            // An exact file URI avoids discovering an unrelated face elsewhere in the directory.
            return family is null ? null : uri.AbsoluteUri.Replace(",", "%2C") + "#" + family;
        }
        catch (Exception ex) when (BadFont(ex)) { return null; }
    }

    public const string WindowFace = "Segoe UI";
    public static FontFamily FontFor(LanguageInfo language) => CompositeFace(language, _bodyOverride);
    public static FontFamily DisplayFace => CompositeFace(Current, _headingOverride ?? _bodyOverride);

    private static FontFamily CompositeFace(LanguageInfo language, string? replacement)
    {
        var names = new List<string>();
        if (replacement is not null) names.Add(replacement);
        names.Add("./Fonts/#BayteSaybo");
        foreach (var font in language.Fonts)
        {
            if (font.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || font.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
            {
                if (FileFace(language.FontsFolder, font) is { } face) names.Add(face);
            }
            else if (SafeFamily(font)) names.Add(font);
        }
        names.Add(WindowFace);
        names.Add("Segoe UI Symbol");
        return new FontFamily(new Uri("pack://application:,,,/"), string.Join(", ", names));
    }

    /// <summary>
    /// The flag of a language: the file the game keeps (`gfx/flags/flag_&lt;tag&gt;.png`), a mod's
    /// first, then the copy compiled into the launcher; null when there is neither.
    /// </summary>
    public static ImageSource? FlagOf(LanguageInfo language)
    {
        if (language.Flag.Length == 0) return null;
        var file = "flag_" + language.Flag.ToLowerInvariant() + ".png";
        try
        {
            foreach (var folder in LooseFlagFolders.Reverse())
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) continue;
                var loose = new BitmapImage();
                loose.BeginInit(); loose.UriSource = new Uri(path); loose.CacheOption = BitmapCacheOption.OnLoad;
                loose.DecodePixelWidth = 96; loose.EndInit(); loose.Freeze();
                return loose;
            }
            var packed = new BitmapImage();
            packed.BeginInit(); packed.UriSource = new Uri("pack://application:,,,/Flags/" + file); packed.CacheOption = BitmapCacheOption.OnLoad;
            packed.DecodePixelWidth = 96; packed.EndInit(); packed.Freeze();
            return packed;
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or NotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>One row of the language picker: a language in its own name, with its flag.</summary>
    public sealed class LanguageChoice
    {
        public string Id { get; init; } = "";
        public string NativeName { get; init; } = "";
        public string EnglishName { get; init; } = "";
        public ImageSource? Flag { get; init; }
        public FontFamily Font { get; init; } = new(WindowFace);
        public bool Current { get; init; }
    }

    /// <summary>Every language there is, for the picker, the current one marked.</summary>
    public static LanguageChoice Choice(LanguageInfo l) => new()
    {
        Id = l.Id, NativeName = l.NativeName, EnglishName = l.EnglishName, Flag = FlagOf(l), Font = FontFor(l),
        Current = string.Equals(l.Id, Language, StringComparison.OrdinalIgnoreCase),
    };

    public static IReadOnlyList<LanguageChoice> Choices() => Available.Select(Choice).ToList();

    /// <summary>The current language's typeface and direction, put on the window.</summary>
    public static void Dress(Window window)
    {
        window.FontFamily = FontFor(Current);
        window.Resources["BodyFont"] = window.FontFamily;
        window.Resources["HeadingFont"] = DisplayFace;
        window.FlowDirection = Current.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    /// <summary>
    /// The English a caption was written in and the translation last put on it, per element.
    ///
    /// Translating in place loses the English, and then a second language has nothing left to
    /// translate from - which is why the window could only ever be translated once, at start.
    /// And a caption the code has rewritten since - the status line, the play button while the
    /// game runs - is not the XAML's any more, so it is only touched while it still shows exactly
    /// what was last written onto it; the window puts the rest back itself.
    /// </summary>
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, (string Source, string Applied)>> Written = new();

    private static string Caption(DependencyObject node, string slot, string current)
    {
        var captions = Written.GetOrCreateValue(node);
        if (!captions.TryGetValue(slot, out var caption)) caption = (current, current);
        else if (!string.Equals(current, caption.Applied, StringComparison.Ordinal)) return current;
        var translated = T(caption.Source);
        captions[slot] = (caption.Source, translated);
        return translated;
    }
}

/// <summary>
/// For the few strings that live inside a template, where the window's tree does not reach at
/// load time because a template is only built per row: {local:T 'English text'}.
/// </summary>
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string key) => Key = key;
    public string Key { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Key);
}
