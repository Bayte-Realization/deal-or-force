using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    /// <summary>Safe pure-C# catalog hot-reload for base + active mod packages without clobbering mid-campaign buildings.</summary>
    public static int HotReloadCatalogs(string modRoot, IEnumerable<string> activePackageRoots, Campaign campaign, out List<string> errors)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRoot(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var full = Path.GetFullPath(raw.Trim());
            if (Directory.Exists(full) && seen.Add(full)) roots.Add(full);
        }
        if (activePackageRoots is not null)
            foreach (var r in activePackageRoots) AddRoot(r);
        AddRoot(modRoot);

        var loadErrors = PresentationReload.Reload(roots).ToList();
        errors = loadErrors;
        ScriptLibrary.ResetCatalog();
        foreach (var root in roots) ScriptLibrary.LoadDirectories(root, errors);

        EventCatalog.ResetCatalog();
        DecisionCatalog.ResetCatalog();
        ModifierCatalog.ResetCatalog();
        StrategicDoctrineCatalog.ResetCatalog();
        DiseaseCatalog.ResetCatalog(errors);
        DisasterCatalog.ResetCatalog(errors);
        TechnologyCatalog.ResetCatalog(errors);
        IdeologyCatalog.ResetCatalog(errors);
        PoliticalPolicyCatalog.ResetCatalog(errors);
        GrandProjectCatalog.ResetCatalog();
        FormableNations.ResetCatalog();
        if (campaign is null) BuildingCatalog.ResetCatalog();

        var reloaded = 0;
        foreach (var root in roots)
        {
            foreach (var file in DataFiles(root, "events"))
            {
                reloaded++;
                try { EventCatalog.Load(StructuredData.ToJson(file, File.ReadAllText(file)), errors); }
                catch (Exception ex) { errors.Add($"events/{Path.GetFileName(file)}: {ex.Message}"); }
            }
            foreach (var file in DataFiles(root, "common", "modifiers"))
            {
                reloaded++;
                try { ModifierCatalog.Load(StructuredData.ToJson(file, File.ReadAllText(file)), errors); }
                catch (Exception ex) { errors.Add($"common/modifiers/{Path.GetFileName(file)}: {ex.Message}"); }
            }
            foreach (var file in DataFiles(root, "common", "decisions"))
            {
                reloaded++;
                ParseEntries(file, "common/decisions", (id, val) => DecisionCatalog.Apply(id, val, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "strategic_doctrines"))
            {
                reloaded++;
                ParseRoot(file, "common/strategic_doctrines", r => StrategicDoctrineCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "diseases"))
            {
                reloaded++;
                ParseRoot(file, "common/diseases", r => DiseaseCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "disasters"))
            {
                reloaded++;
                ParseRoot(file, "common/disasters", r => DisasterCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "technologies"))
            {
                reloaded++;
                ParseRoot(file, "common/technologies", r => TechnologyCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "units"))
            {
                reloaded++;
                var localErrs = errors;
                ParseEntries(file, "common/units", (id, val) =>
                {
                    if (!UnitTypeCatalog.Override(id, val))
                        localErrs.Add($"common/units/{Path.GetFileName(file)}: invalid unit '{id}'.");
                }, errors);
            }
            foreach (var file in DataFiles(root, "common", "buildings"))
            {
                reloaded++;
                var localErrs = errors;
                ParseEntries(file, "common/buildings", (id, val) =>
                {
                    if (GameDataLoader.IsRemoved(val, $"common/buildings:{id}")) { BuildingCatalog.Remove(id); return; }
                    string Text(string key) => val.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    float? Num(string key) => val.TryGetProperty(key, out var e) && e.TryGetSingle(out var n) ? n : null;
                    int? Int(string key) => val.TryGetProperty(key, out var e) && e.TryGetInt32(out var n) ? n : null;
                    bool? Flag(string key) => val.TryGetProperty(key, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null;
                    if (!BuildingCatalog.Declare(id, Text("name"), Num("cost"), Int("days"), Num("capacity_gain"),
                        Text("description"), Flag("needs_water"), Num("jobs"), Flag("ai_check_input_costs")))
                        localErrs.Add($"common/buildings/{Path.GetFileName(file)}: invalid building '{id}'.");
                }, errors);
            }
            foreach (var file in DataFiles(root, "common", "ideologies"))
            {
                reloaded++;
                ParseRoot(file, "common/ideologies", r => IdeologyCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "laws"))
            {
                reloaded++;
                ParseRoot(file, "common/laws", r => PoliticalPolicyCatalog.MergeLaws(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "agendas"))
            {
                reloaded++;
                ParseRoot(file, "common/agendas", r => PoliticalPolicyCatalog.MergeAgendas(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "grand_projects"))
            {
                reloaded++;
                ParseRoot(file, "common/grand_projects", r => GrandProjectCatalog.Merge(r, loadErrors), errors);
            }
            foreach (var file in DataFiles(root, "common", "formable_nations"))
            {
                reloaded++;
                ParseRoot(file, "common/formable_nations", r => FormableNations.Merge(r, loadErrors), errors);
            }
            if (campaign is not null)
            {
                foreach (var file in DataFiles(root, "common", "countries"))
                {
                    reloaded++;
                    ParseRoot(file, "common/countries", r => CountryDefinitions.Apply(campaign, r), errors);
                }
            }
            if (campaign?.Defines is not null)
            {
                foreach (var file in DataFiles(root, "common", "defines"))
                {
                    reloaded++;
                    ApplyDefinesFile(file, campaign.Defines, errors);
                }
            }
        }

        MapCatalog.SetModRoots(roots);
        MapCatalog.Refresh();
        if (campaign is not null)
            foreach (var nation in campaign.Nations)
                NationalModifiers.Invalidate(nation);
        return reloaded;

        static IEnumerable<string> DataFiles(string root, params string[] parts)
        {
            var dir = Path.Combine(new[] { root }.Concat(parts).ToArray());
            if (!Directory.Exists(dir)) return Array.Empty<string>();
            return StructuredData.Files(dir, SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
        }
        static void ParseRoot(string file, string folder, Action<JsonElement> apply, List<string> errors)
        {
            try
            {
                using var doc = JsonDocument.Parse(StructuredData.ToJson(file, File.ReadAllText(file)), GameDataLoader.ForgivingJson);
                apply(doc.RootElement);
            }
            catch (Exception ex) { errors.Add($"{folder}/{Path.GetFileName(file)}: {ex.Message}"); }
        }
        static void ParseEntries(string file, string folder, Action<string, JsonElement> apply, List<string> errors) =>
            ParseRoot(file, folder, r =>
            {
                if (r.ValueKind != JsonValueKind.Object) return;
                foreach (var entry in r.EnumerateObject())
                    if (!entry.Name.StartsWith("//", StringComparison.Ordinal) && entry.Value.ValueKind == JsonValueKind.Object)
                        apply(entry.Name, entry.Value);
            }, errors);
        static void ApplyDefinesFile(string file, Defines defines, List<string> errors) =>
            ParseRoot(file, "common/defines", r =>
            {
                if (r.ValueKind != JsonValueKind.Object) return;
                static string Norm(string s) => (s ?? "").Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
                var props = typeof(Defines).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.CanWrite).ToList();
                foreach (var entry in r.EnumerateObject())
                {
                    if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                    var prop = props.FirstOrDefault(p => Norm(p.Name) == Norm(entry.Name));
                    if (prop is null) { errors.Add($"common/defines/{Path.GetFileName(file)}: unknown define '{entry.Name}'."); continue; }
                    try
                    {
                        var t = prop.PropertyType;
                        if (t == typeof(bool)) prop.SetValue(defines, entry.Value.GetBoolean());
                        else if (t == typeof(int)) prop.SetValue(defines, entry.Value.GetInt32());
                        else if (t == typeof(float)) prop.SetValue(defines, entry.Value.GetSingle());
                        else if (t == typeof(double)) prop.SetValue(defines, entry.Value.GetDouble());
                        else if (t == typeof(string)) prop.SetValue(defines, entry.Value.GetString());
                    }
                    catch (Exception ex) { errors.Add($"common/defines/{Path.GetFileName(file)}: `{entry.Name}` {ex.Message}"); }
                }
            }, errors);
    }
}
