using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Presentation;
using DealOrForce.Simulation;

// These paths are part of the published exclude_paths and patch contracts.
// Each form has a schema and a layer or model identity. None exempts the contents.
static partial class ContentShapeTests
{
    private enum NamedFormat { None, ServiceEligibility, ServicePool, ArmyLayout, Queues, District }

    private const string Eligibility = "common/defines/112_service_eligibility.json";
    private const string Pool = "common/defines/113_service_pool.json";
    private const string ArmyLayout = "gui/zz_821_army_roster.json";
    private const string QueueSample = "placement_queues/gui/placement_queues.json";
    private static readonly Regex DistrictName = new(
        @"^gfx/models/districts/(capital|town)_(sail|steam|container)\.json\z", RegexOptions.Compiled);

    private static NamedFormat StructuredName(string rel, string path, bool template)
    {
        if (template) return rel == QueueSample && path == "gui/placement_queues.json" ? NamedFormat.Queues : NamedFormat.None;
        if (rel != path) return NamedFormat.None;
        return path switch
        {
            Eligibility => NamedFormat.ServiceEligibility,
            Pool => NamedFormat.ServicePool,
            ArmyLayout => NamedFormat.ArmyLayout,
            _ => DistrictName.IsMatch(path) ? NamedFormat.District : NamedFormat.None
        };
    }

    private static void CheckLayerOrder(string root, string templates, List<string> errors)
    {
        // Match BaseDataFiles. File names sort ordinally inside a category, not by
        // their numeric prefix. Check that the actual files occupy the intended slots.
        void InOrder(string category, params string[] layers)
        {
            var files = StructuredData.Files(Path.Combine(root, category), SearchOption.TopDirectoryOnly)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            int previous = -1;
            foreach (var layer in layers)
            {
                var index = Array.IndexOf(files, layer);
                if (index <= previous || index == -1)
                    errors.Add($"{category}: missing or misordered layer {layer}");
                previous = index;
            }
        }
        InOrder("common/defines", "common/defines/111_frontier_peace.json", Eligibility, Pool, "common/defines/11_research.json");
        InOrder("gui", "gui/90_shell.json", "gui/94_placement_queues.json", ArmyLayout);
        foreach (var role in new[] { "capital", "town" })
        foreach (var period in new[] { "sail", "steam", "container" })
        {
            var path = $"gfx/models/districts/{role}_{period}.json";
            if (!File.Exists(Path.Combine(root, path))) errors.Add($"missing district pair {path}");
        }
        if (!File.Exists(Path.Combine(templates, QueueSample))) errors.Add($"missing GUI example {QueueSample}");
    }

    private static void ValidateNamedFile(string rel, JsonElement root, NamedFormat format, List<string> errors)
    {
        static void Fields(JsonElement item, params string[] names)
        {
            var remaining = new HashSet<string>(names, StringComparer.Ordinal);
            foreach (var field in item.EnumerateObject())
                if (!remaining.Remove(field.Name)) throw new FormatException($"unknown or repeated field {field.Name}");
            if (remaining.Count != 0) throw new FormatException($"missing {string.Join(", ", remaining)}");
        }
        static float Number(JsonElement item)
        {
            var number = item.GetSingle();
            if (!float.IsFinite(number)) throw new FormatException("expected finite number");
            return number;
        }
        try
        {
            switch (format)
            {
                case NamedFormat.ServiceEligibility:
                case NamedFormat.ServicePool:
                    if (format == NamedFormat.ServiceEligibility)
                        Fields(root, nameof(Defines.ServiceReferenceWorkingShare), nameof(Defines.ServiceFitShare),
                            nameof(Defines.ServiceLocalLevyWorkingLimit));
                    else
                        Fields(root, nameof(Defines.ServicePoolEnabled), nameof(Defines.ServiceMajorCeiling),
                            nameof(Defines.ServiceTotalCeiling), nameof(Defines.ServiceMajorIntake));
                    foreach (var entry in root.EnumerateObject())
                    {
                        if (entry.Name == nameof(Defines.ServicePoolEnabled)) _ = entry.Value.GetBoolean();
                        else if (Number(entry.Value) < 0 || format == NamedFormat.ServiceEligibility && Number(entry.Value) > 1)
                            throw new FormatException($"invalid service value {entry.Name}");
                    }
                    break;
                case NamedFormat.ArmyLayout:
                    Fields(root, "layout");
                    var layout = root.GetProperty("layout");
                    Fields(layout, "hud.army_panel.touch");
                    var panel = layout.GetProperty("hud.army_panel.touch");
                    Fields(panel, "anchors", "offsets");
                    var anchors = panel.GetProperty("anchors").EnumerateArray().Select(Number).ToArray();
                    var offsets = panel.GetProperty("offsets").EnumerateArray().Select(Number).ToArray();
                    if (anchors.Length != 4 || offsets.Length != 4 || anchors.Any(v => v < 0 || v > 1) ||
                        anchors[0] > anchors[2] || anchors[1] > anchors[3] ||
                        anchors[0] == anchors[2] && offsets[0] >= offsets[2] ||
                        anchors[1] == anchors[3] && offsets[1] >= offsets[3])
                        throw new FormatException("invalid anchor or offset rectangle");
                    break;
                case NamedFormat.Queues:
                    Fields(root, "colors", "metrics");
                    var colors = root.GetProperty("colors");
                    var metrics = root.GetProperty("metrics");
                    Fields(colors, "map.placement_plate", "map.placement_build", "map.placement_recruit", "map.placement_wait");
                    Fields(metrics, "map.placement_font", "map.placement_touch_font", "map.placement_spacing", "map.placement_progress");
                    foreach (var entry in colors.EnumerateObject())
                        if (!Regex.IsMatch(entry.Value.GetString() ?? "", @"^#[0-9A-Fa-f]{6}\z"))
                            throw new FormatException($"invalid color {entry.Name}");
                    foreach (var entry in metrics.EnumerateObject())
                        if (Number(entry.Value) <= 0) throw new FormatException($"invalid metric {entry.Name}");
                    break;
                case NamedFormat.District:
                    var match = DistrictName.Match(rel);
                    if (root.GetProperty("kind").GetString() != match.Groups[1].Value ||
                        root.GetProperty("period").GetString() != match.Groups[2].Value)
                        throw new FormatException("district identity differs from filename");
                    if (root.TryGetProperty("enabled", out var enabled) && !enabled.GetBoolean())
                        throw new FormatException("base district disabled");
                    var role = match.Groups[1].Value == "capital" ? CityMiniatureKind.CapitalMonument : CityMiniatureKind.CityCluster;
                    var key = new CityDistricts.Key(Enum.Parse<HarborPeriod>(match.Groups[2].Value, true), role, false);
                    _ = CityDistricts.Compile(root, key);
                    _ = CityDistricts.Compile(root, key with { Detail = true });
                    break;
            }
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FormatException or InvalidOperationException or
            IndexOutOfRangeException or OverflowException)
        {
            errors.Add($"{rel}: invalid {format} data: {ex.Message}");
        }
    }

    private static void CheckNamedFormats()
    {
        AssertRejects(Eligibility, """{"ServiceFitShare":0.5}""", "missing");
        AssertRejects(Pool, """{"ServicePoolEnabled":1,"ServiceMajorCeiling":1,"ServiceTotalCeiling":1,"ServiceMajorIntake":1}""",
            "invalid ServicePool");
        AssertRejects("other/" + Pool, "{}", "NN_topic", Pool, true);
        AssertRejects(ArmyLayout, """{"layout":{"hud.army_panel.touch":{"anchors":[0,0],"offsets":[0,0,1,1]}}}""",
            "rectangle");
        AssertRejects("gui/zz_822_new.json", "{}", "NN_topic");
        AssertRejects(QueueSample, """{"colors":{},"metrics":{}}""", "missing", "gui/placement_queues.json", true);
        AssertRejects("other/gui/placement_queues.json", "{}", "NN_topic", "gui/placement_queues.json", true);
        AssertRejects("gfx/models/districts/town_future.json", "{}", "NN_topic");
        AssertRejects("gfx/models/districts/town_sail.json", """{"kind":"capital","period":"sail"}""", "district identity");
        AssertRejects("gfx/models/districts/town_sail.json", """{"kind":"town","period":"sail","palette":[],"mesh":{}}""",
            "invalid District");
    }
}
