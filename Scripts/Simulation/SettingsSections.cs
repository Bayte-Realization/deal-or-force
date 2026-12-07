using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>One section of the settings screen: an entry in its table of contents and a page.</summary>
public sealed class SettingSection
{
    public string Id = "";

    /// <summary>The English name, which is also its localisation key.</summary>
    public string Name = "";

    /// <summary>One sentence under the name: what the section is for.</summary>
    public string Description = "";
    public int Order;

    /// <summary>Never listed: an option put here is kept and applied, and not shown (a folded duplicate).</summary>
    public bool Hidden;
}

/// <summary>
/// The sections of the settings screen, as data (`common/settings_sections`): their order, their
/// names and the sentence under each name. A setting names its section in its own `category`, so a
/// mod moves an option by changing one word and adds a section with one entry here.
///
/// Until 0.9.4 the screen had four tabs - Game, Interface, Display, Sound - and ninety options in
/// them: the map's clouds under Interface, the map's colours under Display, the mouse under
/// Interface, the saves under Game. The owner asked for "more order: sections, a table of contents"
/// (7 December 2026). A category nobody declared is still shown, under its own id, after the
/// declared ones; `hidden` is the one that is not.
/// </summary>
public static class SettingsSections
{
    /// <summary>The section a mod's options and the game's own folded duplicates go to so that they are not listed.</summary>
    public const string HiddenId = "hidden";

    /// <summary>The page of mods: no options of its own, rows drawn by the mod manager.</summary>
    public const string ModsId = "mods";

    private static readonly List<SettingSection> Sections = new();

    public static IReadOnlyList<SettingSection> All => Sections;

    static SettingsSections() => ResetCatalog();

    public static SettingSection Of(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var section in Sections)
            if (string.Equals(section.Id, id, StringComparison.OrdinalIgnoreCase)) return section;
        return null;
    }

    public static void ResetCatalog(List<string> errors = null)
    {
        Sections.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "settings_sections"))
            using (document)
                Merge(document.RootElement, errors);
        // The two the code itself relies on, whatever the files say.
        if (Of(HiddenId) is null) Sections.Add(new SettingSection { Id = HiddenId, Hidden = true, Order = int.MaxValue });
        if (Of(ModsId) is null) Sections.Add(new SettingSection { Id = ModsId, Name = "Mods", Order = 100000 });
        Sort();
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
    }

    /// <summary>Add or replace sections from one file; later wins by id, field by field.</summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            var section = Of(entry.Name);
            if (section is null)
            {
                section = new SettingSection { Id = entry.Name, Name = entry.Name };
                Sections.Add(section);
            }
            foreach (var field in entry.Value.EnumerateObject())
                switch (field.Name.ToLowerInvariant())
                {
                    case "name" when field.Value.ValueKind == JsonValueKind.String:
                        section.Name = field.Value.GetString() ?? section.Name; break;
                    case "description" when field.Value.ValueKind == JsonValueKind.String:
                        section.Description = field.Value.GetString() ?? ""; break;
                    case "order" when field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var order):
                        section.Order = order; break;
                    case "hidden" when field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        section.Hidden = field.Value.ValueKind == JsonValueKind.True; break;
                    default:
                        errors?.Add($"common/settings_sections: '{section.Id}.{field.Name}' is not something this game reads.");
                        break;
                }
        }
        Sort();
    }

    private static void Sort() =>
        Sections.Sort((left, right) =>
        {
            var order = left.Order.CompareTo(right.Order);
            return order != 0 ? order : string.CompareOrdinal(left.Id, right.Id);
        });

    /// <summary>Where a category stands in the table of contents: a declared section by its order, any other after them all.</summary>
    internal static int OrderOf(string category) => Of(category)?.Order ?? int.MaxValue - 1;

    public static bool IsHidden(string category) => Of(category)?.Hidden == true;

    /// <summary>
    /// The table of contents, in order: every section with an option this device shows
    /// (<see cref="SettingsCatalog.Categories"/>), and the mods.
    /// </summary>
    public static IReadOnlyList<string> Contents()
    {
        var list = SettingsCatalog.Categories().ToList();
        if (!IsHidden(ModsId) && !list.Contains(ModsId, StringComparer.OrdinalIgnoreCase)) list.Add(ModsId);
        return list.OrderBy(OrderOf).ToList();
    }

    /// <summary>
    /// The options a search finds, grouped by section in the table's order: every word of the query in
    /// the option's name, its description, its section's name or its id (for a modder who knows it),
    /// read in the language the screen is in (`translate`) and in English. Case and accents are
    /// ignored the culture-neutral way, so a Turkish screen finds "Interface" as well.
    /// </summary>
    public static IReadOnlyList<(string Section, IReadOnlyList<SettingDefinition> Found)> Search(
        string query, Func<string, string> translate = null)
    {
        var words = (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<(string, IReadOnlyList<SettingDefinition>)>();
        if (words.Length == 0) return result;
        translate ??= text => text;
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;
        foreach (var category in SettingsCatalog.Categories())
        {
            var sectionName = Of(category)?.Name ?? category;
            var haystackOfSection = translate(sectionName) + "\n" + sectionName;
            var found = new List<SettingDefinition>();
            foreach (var definition in SettingsCatalog.In(category))
            {
                var haystack = string.Join("\n", translate(definition.Name), translate(definition.Description),
                    definition.Name, definition.Description, definition.Id, haystackOfSection);
                if (words.All(word => compare.IndexOf(haystack, word, loose) >= 0)) found.Add(definition);
            }
            if (found.Count > 0) result.Add((category, found));
        }
        return result;
    }
}
