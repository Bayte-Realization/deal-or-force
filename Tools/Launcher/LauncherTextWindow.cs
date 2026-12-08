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

    /// <summary>
    /// The typefaces for a language's script, first choice first, with the window's own face
    /// last: system families as the descriptor names them (`"Microsoft YaHei UI"`) and font
    /// files lying beside it (`"fonts/MyScript.ttf"`). WPF takes the list as a composite family
    /// and, for a letter none of them has, falls back to a system face by itself - which is why
    /// Chinese and Devanagari are letters and not boxes even for a language whose list is empty.
    /// </summary>
    public static FontFamily FontFor(LanguageInfo language)
    {
        var names = new List<string>();
        Uri? baseUri = null;
        foreach (var font in language.Fonts)
        {
            if (!font.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) && !font.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
            {
                names.Add(font);
                continue;
            }
            try
            {
                var file = Path.GetFullPath(Path.Combine(language.FontsFolder, font));
                if (!File.Exists(file)) continue;
                var face = new GlyphTypeface(new Uri(file));
                var family = face.FamilyNames.Values.FirstOrDefault();
                if (family is null) continue;
                baseUri = new Uri(Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar);
                names.Add("./#" + family);
            }
            catch (Exception ex) when (ex is IOException or UriFormatException or NotSupportedException or ArgumentException) { }
        }
        names.Add(WindowFace);
        return baseUri is null ? new FontFamily(string.Join(", ", names)) : new FontFamily(baseUri, string.Join(", ", names));
    }

    /// <summary>The face the window is written in.</summary>
    public const string WindowFace = "Segoe UI";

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
    public static IReadOnlyList<LanguageChoice> Choices() => Available.Select(l => new LanguageChoice
    {
        Id = l.Id, NativeName = l.NativeName, EnglishName = l.EnglishName, Flag = FlagOf(l), Font = FontFor(l),
        Current = string.Equals(l.Id, Language, StringComparison.OrdinalIgnoreCase),
    }).ToList();

    /// <summary>The current language's typeface and direction, put on the window.</summary>
    public static void Dress(Window window)
    {
        window.FontFamily = FontFor(Current);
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
