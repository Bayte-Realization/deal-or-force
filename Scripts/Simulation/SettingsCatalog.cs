using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>What kind of thing an option is, which is what decides how it is drawn.</summary>
public enum SettingKind
{
    /// <summary>On or off.</summary>
    Toggle,

    /// <summary>One of a written list - a language, a window mode, a resolution.</summary>
    Choice,

    /// <summary>A number between two numbers, stepped.</summary>
    Slider
}

public sealed class SettingDefinition
{
    public string Id = "";
    public string Category = "game";
    public string Name = "";
    public string Description = "";
    public int Order;
    public SettingKind Kind = SettingKind.Toggle;

    /// <summary>Toggles.</summary>
    public bool Default;
    public bool? TouchDefault;
    public bool ToggleDefault => SettingsCatalog.TouchDevice ? TouchDefault ?? Default : Default;

    /// <summary>Choices: the values, and the words shown for them.</summary>
    public readonly List<string> Values = new();
    public readonly List<string> Labels = new();

    /// <summary>
    /// Whether the labels are already in the language they name, and must NOT be looked up.
    ///
    /// True for exactly one setting in the base game: the language picker, whose labels are
    /// each language's own name for itself. Putting those through the table offered
    /// "Англичане" - Russian for the English people - because English is also a culture on
    /// the map with sixty million people in it, and the table is flat.
    /// </summary>
    public bool LabelsAreLiteral;
    public string DefaultValue = "";

    /// <summary>Sliders.</summary>
    public float Minimum;
    public float Maximum = 1f;
    public float Step = 0.1f;
    public float DefaultNumber;

    /// <summary>How a slider's number is written: a percentage, a plain number, or seconds.</summary>
    public string Unit = "percent";

    /// <summary>
    /// Whether changing this takes effect now or at the next start. Godot can do most things
    /// live; the ones it cannot should say so rather than looking broken.
    /// </summary>
    public bool NeedsRestart;

    /// <summary>
    /// Coarser steps further up a slider (`"step_bands": [[1.0, 0.1], [2.0, 0.25]]`): from each number
    /// on, the slider moves by that step. One step for a range of a quarter to four times is either
    /// too fine at the top (77 positions of 5%) or too coarse at the bottom (25% to 50% in one move).
    /// </summary>
    public readonly List<(float From, float Step)> StepBands = new();

    /// <summary>
    /// Whether this is an option of a touch device only (`"touch_only": true`): something a phone's
    /// renderer has and a computer's has not. A computer does not list it.
    /// </summary>
    public bool TouchOnly;

    /// <summary>
    /// Whether this is an option of a computer only (`"desktop_only": true`): the window, the renderer
    /// the game never switches on a phone, the mouse. A phone does not list it; it is still kept.
    /// </summary>
    public bool DesktopOnly;

    /// <summary>
    /// Every value a slider with <see cref="StepBands"/> can stand at, from its minimum to its maximum;
    /// empty for an evenly stepped slider. Rounded to a ten-thousandth, so 0.25 plus fifteen steps of
    /// 0.05 is 1 and not 1.0000001.
    /// </summary>
    public IReadOnlyList<float> Stops()
    {
        if (Kind != SettingKind.Slider || StepBands.Count == 0 || !(Maximum > Minimum)) return Array.Empty<float>();
        var bands = StepBands.Where(band => band.Step > 0f && band.From > Minimum && band.From < Maximum)
            .OrderBy(band => band.From).ToList();
        var stops = new List<float>();
        var start = (double)Minimum;
        var step = (double)Step;
        for (var band = 0; band <= bands.Count; band++)
        {
            var end = band < bands.Count ? bands[band].From : (double)Maximum;
            for (var i = 0; stops.Count < 10000; i++)
            {
                var value = Math.Round(start + i * step, 4);
                if (value > end + 1e-6) break;
                if (stops.Count == 0 || value > stops[^1] + 1e-6) stops.Add((float)value);
            }
            if (stops[^1] < end - 1e-6) stops.Add((float)Math.Round(end, 4));
            if (band < bands.Count) { start = bands[band].From; step = bands[band].Step; }
        }
        return stops;
    }

    /// <summary>The position on <see cref="Stops"/> nearest to a value.</summary>
    public static int NearestStop(IReadOnlyList<float> stops, float value)
    {
        var best = 0;
        for (var i = 1; i < stops.Count; i++)
            if (MathF.Abs(stops[i] - value) < MathF.Abs(stops[best] - value)) best = i;
        return best;
    }

    /// <summary>
    /// A slider whose change is applied when the finger or the mouse lets go (`"apply_on_release": true`),
    /// not at every step of the drag. For an option whose effect moves the slider itself: the interface
    /// size redrew the whole screen at each of the drag's steps, and the slider ran away from the hand
    /// that was moving it. The value is written and shown as it changes; only the game is told later.
    /// </summary>
    public bool ApplyOnRelease;

    /// <summary>
    /// Whether this belongs to a campaign rather than to the player (item 55 on the list).
    ///
    /// Most options are the player's: a volume, a language, a window. A few are the
    /// campaign's - how long a step of the world is, how often it saves itself - and those
    /// used to be the player's too, so a campaign played at a daily step came back from a
    /// save at whatever step the player had set since. A campaign option is kept on the
    /// campaign and in its save; the value set from the main menu is only what a new
    /// campaign starts with.
    /// </summary>
    public bool Campaign;
}

/// <summary>
/// Data-driven options catalogue loaded from `common/settings`.
/// </summary>
public static class SettingsCatalog
{
    private static readonly List<SettingDefinition> Definitions = new();

    public static IReadOnlyList<SettingDefinition> All => Definitions;

    /// <summary>Whether this is a touch device: set by the platform layer, read by <see cref="In"/>.</summary>
    public static bool TouchDevice;

    static SettingsCatalog() => ResetCatalog();

    public static SettingDefinition Of(string id)
    {
        foreach (var definition in Definitions)
            if (string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase)) return definition;
        return null;
    }

    /// <summary>
    /// Every section that has something to show on this device, in the order of the table of contents
    /// (<see cref="SettingsSections"/>): declared sections by their order, a category a mod invents
    /// after them in the order the files gave it, and never the hidden one.
    /// </summary>
    public static IReadOnlyList<string> Categories()
    {
        var seen = new List<string>();
        foreach (var definition in Definitions)
            if (Shown(definition) && !SettingsSections.IsHidden(definition.Category) &&
                !seen.Contains(definition.Category, StringComparer.OrdinalIgnoreCase))
                seen.Add(definition.Category);
        // A stable sort: categories nobody declared keep the files' order among themselves.
        return seen.OrderBy(SettingsSections.OrderOf).ToList();
    }

    /// <summary>Whether this device lists an option: a phone has no window to size, a computer no phone ground.</summary>
    public static bool Shown(SettingDefinition definition) =>
        definition is not null && (TouchDevice ? !definition.DesktopOnly : !definition.TouchOnly);

    public static IEnumerable<SettingDefinition> In(string category)
    {
        foreach (var definition in Definitions)
            if (string.Equals(definition.Category, category, StringComparison.OrdinalIgnoreCase) && Shown(definition))
                yield return definition;
    }

    /// <summary>
    /// Whether a number is one a slider option can hold: a number, inside its range. Outside it the
    /// option is not that number - it is stored at the nearest end (<see cref="Store(string, float)"/>)
    /// and read back there (<see cref="Number"/>), from a hand-edited file and an old save alike.
    /// </summary>
    public static bool Accepts(string id, float value) =>
        Of(id) is { Kind: SettingKind.Slider } definition && float.IsFinite(value) &&
        value >= definition.Minimum - 1e-6f && value <= definition.Maximum + 1e-6f;

    public static void ResetCatalog(List<string> errors = null)
    {
        Definitions.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "settings"))
            using (document)
                Merge(document.RootElement, errors);
        Sort();

        // Naming options are declared here and read there, so a reloaded catalogue - a mod
        // enabled, a file edited with the game running - must not leave the map spelling a
        // country the way the old file said to.
        CountryNames.Refresh();
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
        Sort();
    }

    /// <summary>
    /// Add or replace options from one file. Later wins by id, so a mod that only wants the
    /// autosave interval to go further names `autosave_interval` and inherits the rest - and
    /// a mod that wants an option gone can set its category to something the screen does not
    /// show rather than having to fork the file.
    /// </summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            var definition = Of(entry.Name);
            if (definition is null)
            {
                definition = new SettingDefinition { Id = entry.Name };
                Definitions.Add(definition);
            }
            Read(definition, entry.Value, errors);
        }
    }

    private static void Read(SettingDefinition definition, JsonElement element, List<string> errors)
    {
        foreach (var field in element.EnumerateObject())
            switch (field.Name.ToLowerInvariant())
            {
                case "category": definition.Category = Text(field.Value, definition.Category); break;
                case "name": definition.Name = Text(field.Value, definition.Name); break;
                case "description": definition.Description = Text(field.Value, definition.Description); break;
                case "order": definition.Order = (int)Number(field.Value, definition.Order); break;
                case "unit": definition.Unit = Text(field.Value, definition.Unit); break;
                case "needs_restart": definition.NeedsRestart = Flag(field.Value, definition.NeedsRestart); break;
                case "touch_default":
                    definition.TouchDefault = field.Value.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => null
                    };
                    break;
                case "touch_only": definition.TouchOnly = Flag(field.Value, definition.TouchOnly); break;
                case "desktop_only": definition.DesktopOnly = Flag(field.Value, definition.DesktopOnly); break;
                case "step_bands" when field.Value.ValueKind == JsonValueKind.Array:
                    definition.StepBands.Clear();
                    foreach (var band in field.Value.EnumerateArray())
                        if (band.ValueKind == JsonValueKind.Array && band.GetArrayLength() == 2 &&
                            band[0].ValueKind == JsonValueKind.Number && band[1].ValueKind == JsonValueKind.Number &&
                            band[1].GetSingle() > 0f)
                            definition.StepBands.Add((band[0].GetSingle(), band[1].GetSingle()));
                        else errors?.Add($"common/settings: '{definition.Id}.step_bands' wants pairs of [from, step].");
                    break;
                case "apply_on_release": definition.ApplyOnRelease = Flag(field.Value, definition.ApplyOnRelease); break;
                case "scope":
                    definition.Campaign = string.Equals(Text(field.Value, "player"), "campaign",
                        StringComparison.OrdinalIgnoreCase);
                    break;
                case "kind":
                    definition.Kind = Text(field.Value, "toggle").ToLowerInvariant() switch
                    {
                        "choice" => SettingKind.Choice,
                        "slider" => SettingKind.Slider,
                        _ => SettingKind.Toggle
                    };
                    break;
                case "default":
                    // One field, three meanings, decided by what is written there: `true`
                    // for a toggle, a number for a slider, a string for a choice. A file
                    // that says `"default": 0.7` has said everything it needs to.
                    switch (field.Value.ValueKind)
                    {
                        case JsonValueKind.True:
                        case JsonValueKind.False:
                            definition.Default = field.Value.ValueKind == JsonValueKind.True;
                            break;
                        case JsonValueKind.Number:
                            definition.DefaultNumber = Number(field.Value, definition.DefaultNumber);
                            break;
                        case JsonValueKind.String:
                            definition.DefaultValue = field.Value.GetString() ?? "";
                            break;
                    }
                    break;
                case "minimum": definition.Minimum = Number(field.Value, definition.Minimum); break;
                case "maximum": definition.Maximum = Number(field.Value, definition.Maximum); break;
                case "step": definition.Step = MathF.Max(0.0001f, Number(field.Value, definition.Step)); break;
                case "values" when field.Value.ValueKind == JsonValueKind.Array:
                    definition.Values.Clear();
                    foreach (var item in field.Value.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String)
                            definition.Values.Add(item.GetString() ?? "");
                    break;
                case "labels" when field.Value.ValueKind == JsonValueKind.Array:
                    definition.Labels.Clear();
                    foreach (var item in field.Value.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String)
                            definition.Labels.Add(item.GetString() ?? "");
                    break;
                default:
                    errors?.Add($"common/settings: '{definition.Id}.{field.Name}' is not something this game reads.");
                    break;
            }
    }

    private static void Sort() =>
        Definitions.Sort((left, right) =>
        {
            var order = left.Order.CompareTo(right.Order);
            return order != 0 ? order : string.CompareOrdinal(left.Id, right.Id);
        });

    private static string Text(JsonElement element, string fallback) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() ?? fallback : fallback;

    private static float Number(JsonElement element, float fallback) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out var value) ? value : fallback;

    private static bool Flag(JsonElement element, bool fallback) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => fallback
    };

    // ---- the campaign's own options --------------------------------------------------------

    /// <summary>
    /// The campaign whose options are being read, if one is running. Asked rather than
    /// remembered, so it can never go on pointing at the campaign before the one on screen;
    /// the main menu, which has no campaign, sets it to nothing.
    /// </summary>
    public static Func<Campaign> CurrentCampaign;

    /// <summary>Whether campaign options are being read from and written to a campaign right now.</summary>
    public static bool CampaignBound => CurrentCampaign?.Invoke() is not null;

    /// <summary>
    /// The campaign's own value for one of its options, as text. A campaign that has never
    /// been asked - a new one, or a save written before campaigns kept their options - takes
    /// the player's current value there and then, and keeps it.
    /// </summary>
    private static string CampaignValue(SettingDefinition definition, string playerValue)
    {
        var campaign = CurrentCampaign?.Invoke();
        if (campaign is null || definition is null || !definition.Campaign) return null;
        if (campaign.Settings.TryGetValue(definition.Id, out var kept)) return kept;
        campaign.Settings[definition.Id] = playerValue;
        return playerValue;
    }

    /// <summary>Maps legacy saved choice tokens to neutral canonical identifiers.</summary>
    public static string NormalizeChoice(string id, string value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        if (string.Equals(id, "mouse_scheme", StringComparison.OrdinalIgnoreCase))
            return value.Trim().ToLowerInvariant() switch
            {
                "aoh" or "direct_pan" => "direct_pan",
                "paradox" or "box_select" => "box_select",
                _ => value
            };
        if (string.Equals(id, "ui_shell_message_preset", StringComparison.OrdinalIgnoreCase))
            return value.Trim().ToLowerInvariant() switch
            {
                "paradox" or "focus" => "focus",
                "aoh" or "dispatch" => "dispatch",
                "calm" => "calm",
                _ => value
            };
        return value;
    }

    /// <summary>Write an option where it lives: on the campaign if it is the campaign's, otherwise for the player.</summary>
    public static void Store(string id, string value)
    {
        value = NormalizeChoice(id, value);
        var definition = Of(id);
        var campaign = CurrentCampaign?.Invoke();
        if (definition is { Campaign: true } && campaign is not null) campaign.Settings[id] = value;
        else
        {
            PlayerSettings.Set(id, value);
            if (id == MapLook.Setting && PlayerSettings.Located)
                PlayerSettings.Set(MapLook.MigrationKeyV3, true);
        }
    }

    public static void Store(string id, bool value) =>
        Store(id, value ? "true" : "false", () => PlayerSettings.Set(id, value));

    /// <summary>
    /// A slider's number, kept inside its range: a value past an end is stored at that end, and one
    /// that is not a number at all is not stored (<see cref="Accepts"/>).
    /// </summary>
    public static void Store(string id, float value)
    {
        if (Of(id) is { Kind: SettingKind.Slider } slider)
        {
            if (!float.IsFinite(value)) return;
            if (slider.Maximum >= slider.Minimum) value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        }
        Store(id, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), () => PlayerSettings.Set(id, value));
    }

    private static void Store(string id, string text, Action player)
    {
        var definition = Of(id);
        var campaign = CurrentCampaign?.Invoke();
        if (definition is { Campaign: true } && campaign is not null) campaign.Settings[id] = text;
        else player();
    }

    /// <summary>Put an option back to what the game ships with, where it lives.</summary>
    public static void Reset(string id)
    {
        var definition = Of(id);
        var campaign = CurrentCampaign?.Invoke();
        if (definition is { Campaign: true } && campaign is not null) campaign.Settings.Remove(id);
        else PlayerSettings.Clear(id);
        // A campaign option reset inside a campaign goes back to the game's default, not to
        // the player's: it is removed here and the next read writes the default back.
        if (definition is { Campaign: true } && campaign is not null)
            campaign.Settings[id] = definition.Kind switch
            {
                SettingKind.Toggle => definition.ToggleDefault ? "true" : "false",
                SettingKind.Slider => definition.DefaultNumber.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                _ => definition.DefaultValue
            };
    }

    // ---- what the player has actually chosen -------------------------------------------

    public static bool Flag(string id)
    {
        var definition = Of(id);
        var player = definition is null
            ? PlayerSettings.Bool(id, false)
            : PlayerSettings.Bool(id, definition.ToggleDefault);
        var kept = CampaignValue(definition, player ? "true" : "false");
        return kept is null ? player : string.Equals(kept, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static string Chosen(string id)
    {
        var definition = Of(id);
        var fallback = definition?.DefaultValue ?? "";
        var value = PlayerSettings.Text(id, fallback);
        value = CampaignValue(definition, value) ?? value;
        value = NormalizeChoice(id, value);
        // A value the option no longer offers - a resolution a new monitor does not have, a
        // language a mod stopped shipping - is not a value.
        if (definition is not null && definition.Values.Count > 0 &&
            !definition.Values.Contains(value, StringComparer.Ordinal))
            return definition.Values.Contains(fallback, StringComparer.Ordinal) ? fallback : definition.Values[0];
        return value;
    }

    public static float Number(string id)
    {
        var definition = Of(id);
        if (definition is null) return PlayerSettings.Float(id, 0f);
        var value = PlayerSettings.Float(id, definition.DefaultNumber);
        var kept = CampaignValue(definition, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        if (kept is not null && float.TryParse(kept, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var campaignValue))
            value = campaignValue;
        // "NaN" parses, and a NaN clamps to NaN: a hand-edited save is not a number the game can use.
        if (!float.IsFinite(value)) value = definition.DefaultNumber;
        return definition.Maximum >= definition.Minimum ? Math.Clamp(value, definition.Minimum, definition.Maximum) : value;
    }
}
