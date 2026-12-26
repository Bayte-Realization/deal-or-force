using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    public ModStudioValidationReport Validate() => Validate(true, out _);
    public ModStudioValidationReport Validate(bool writeLocalizationStubs) => Validate(writeLocalizationStubs, out _);

    private ModStudioValidationReport Validate(bool withTranslations, out Dictionary<string, DraftFile> files)
    {
        files = null;
        var issues = new List<ModStudioIssue>();
        if (_invalidRaw is not null)
        {
            issues.Add(new(true, "JSON", _rawError));
        }
        else
        {
            if (_source?.Entry is string entry && _source.Root.Count(IsRecord) > 1)
                issues.Add(new(false, entry, "studio.care.selected_record"));
            foreach (var field in Template.Fields)
            {
                var raw = GetField(field.Key).Trim();
                if (field.Required && string.IsNullOrEmpty(raw))
                {
                    issues.Add(new ModStudioIssue(true, field.Key, $"Field '{field.Key}' is required."));
                    continue;
                }
                if (string.IsNullOrEmpty(raw)) continue;

                switch (field.Kind)
                {
                    case ModStudioFieldKind.Id:
                        if (!SafeIdRegex.IsMatch(raw))
                            issues.Add(new ModStudioIssue(true, field.Key, "Identifier must start with a lowercase letter and contain only a-z, 0-9, or _ (2–64 chars)."));
                        break;
                    case ModStudioFieldKind.Number:
                        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be an integer."));
                        else if (iv < field.Min || iv > field.Max)
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be between {field.Min:0} and {field.Max:0}."));
                        break;
                    case ModStudioFieldKind.Float:
                        if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv) || !float.IsFinite(fv))
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be a finite number."));
                        else if (fv < field.Min || fv > field.Max)
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be between {field.Min:0.###} and {field.Max:0.###}."));
                        break;
                    case ModStudioFieldKind.Bool:
                        if (!bool.TryParse(raw, out _))
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be true or false."));
                        break;
                    case ModStudioFieldKind.Choice:
                        if (field.Choices is { Length: > 0 } && !field.Choices.Contains(raw, StringComparer.OrdinalIgnoreCase))
                            issues.Add(new ModStudioIssue(true, field.Key, $"'{field.Key}' must be one of: {string.Join(", ", field.Choices)}."));
                        break;
                }
            }

            if (Category is ModStudioCategory.Disease or ModStudioCategory.Disaster)
            {
                var minLat = ParseFloat("min_abs_lat", 0f);
                var maxLat = ParseFloat("max_abs_lat", 90f);
                if (minLat > maxLat)
                    issues.Add(new ModStudioIssue(true, "min_abs_lat", "Minimum latitude cannot exceed maximum latitude."));
            }
            if (Category is ModStudioCategory.Ideology or ModStudioCategory.Country &&
                !HexColourRegex.IsMatch(GetField("colour").Trim()))
                issues.Add(new ModStudioIssue(true, "colour", "Colour must be a 6-digit hex literal such as #4B9CD3."));
            if (Category == ModStudioCategory.Country)
            {
                var tag = GetField("tag").Trim();
                if (!Regex.IsMatch(tag, "^[A-Za-z][A-Za-z0-9]{1,5}$"))
                    issues.Add(new ModStudioIssue(true, "tag", "Country tag must be 2–6 letters or digits (typically 3 uppercase ISO letters such as PRT)."));
                var gf = GetField("government_form").Trim();
                if (gf.Length > 0 && GovernmentCatalog.All.Count > 0 && !GovernmentCatalog.Knows(gf))
                    issues.Add(new ModStudioIssue(true, "government_form", $"Unknown government form '{gf}'."));
                var course = GetField("course").Trim();
                if (course.Length > 0 && NationalCourseCatalog.All.Any() && NationalCourseCatalog.Find(course) is null)
                    issues.Add(new ModStudioIssue(true, "course", $"Unknown national course '{course}'."));
            }
            if (Category == ModStudioCategory.MapPack)
            {
                var mapId = GetField("id").Trim();
                if (!Regex.IsMatch(mapId, "^[a-z0-9_]{2,48}$"))
                    issues.Add(new ModStudioIssue(true, "id", "Map pack id must be 2–48 lowercase letters, digits, or underscores."));
            }
            if (Category == ModStudioCategory.PolicyLaw &&
                string.Equals(GetField("scope").Trim(), "region", StringComparison.OrdinalIgnoreCase) &&
                GetField("modifier_key").Trim().ToLowerInvariant() is not ("radicalism_weekly" or "living_weekly" or "stability_weekly"))
                issues.Add(new ModStudioIssue(true, "modifier_key", "Regional policies support only radicalism_weekly, living_weekly, or stability_weekly."));
            if (Category == ModStudioCategory.GrandProject && !CommodityCatalog.TryParse(GetField("key_good").Trim(), out _))
                issues.Add(new ModStudioIssue(true, "key_good", "Unknown commodity id."));
        }

        var path = SuggestedRelativePath();
        var engineMsg = "";
        if (!issues.Any(i => i.IsError))
        {
            try
            {
                files = PrepareFiles(withTranslations);
                engineMsg = ContentWorkbench.Validate(path, files[path].Text);
            }
            catch (GuidedEditException ex)
            {
                issues.Add(new(true, ex.Field, ex.Message));
            }
            catch (Exception ex)
            {
                issues.Add(new ModStudioIssue(true, "document", ex.Message));
            }
        }

        return new ModStudioValidationReport(!issues.Any(i => i.IsError), issues, path, engineMsg);
    }

    /// <summary>Live pure-C# health check for a detached <see cref="ScenarioMapDraft"/>.</summary>
    public static ScenarioDraftAudit AuditDraft(ScenarioMapDraft draft, ProvinceTopology topology) =>
        AuditDraft(draft, topology?.WaterByProvince);

    /// <summary>The same check against the map the editor shows, which need not be the map the game is running.</summary>
    public static ScenarioDraftAudit AuditDraft(ScenarioMapDraft draft, ScenarioMapSurface surface) =>
        AuditDraft(draft, surface?.WaterByProvince);

    private static ScenarioDraftAudit AuditDraft(ScenarioMapDraft draft, bool[] waterByProvince)
    {
        if (draft is null)
            return new ScenarioDraftAudit(false, 0, 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(),
                new[] { new ModStudioIssue(true, "draft", "No active scenario draft.") });

        var totalLand = 0;
        var assignedLand = 0;
        var occupiedCountries = new HashSet<int>();
        var occupiedRegions = new HashSet<int>();
        for (var p = 1; p <= draft.ProvinceCount; p++)
        {
            if (waterByProvince is not null && p < waterByProvince.Length && waterByProvince[p]) continue;
            totalLand++;
            var owner = draft.OwnerAt(p);
            var state = draft.StateAt(p);
            if (owner > 0)
            {
                assignedLand++;
                occupiedCountries.Add(owner);
            }
            if (state > 0)
                occupiedRegions.Add(state);
        }

        var landless = new List<string>();
        foreach (var c in draft.Countries)
            if (!occupiedCountries.Contains(c.MapIndex))
                landless.Add($"{c.Name} [{c.Tag}]");

        var emptyRegions = new List<string>();
        foreach (var r in draft.Regions)
            if (!occupiedRegions.Contains(r.MapIndex))
                emptyRegions.Add(r.Name);

        var unassigned = Math.Max(0, totalLand - assignedLand);
        var issues = new List<ModStudioIssue>();
        if (draft.Countries.Length == 0)
            issues.Add(new ModStudioIssue(true, "countries", "Scenario has no countries."));
        if (assignedLand == 0)
            issues.Add(new ModStudioIssue(true, "provinces", "No land provinces are assigned to any country."));
        if (unassigned > 0)
            issues.Add(new ModStudioIssue(false, "provinces", $"{unassigned} land provinces are unassigned."));
        if (landless.Count > 0)
            issues.Add(new ModStudioIssue(false, "countries", $"{landless.Count} countries currently hold 0 provinces."));
        if (emptyRegions.Count > 0)
            issues.Add(new ModStudioIssue(false, "regions", $"{emptyRegions.Count} regions currently hold 0 provinces."));

        return new ScenarioDraftAudit(
            !issues.Any(i => i.IsError),
            totalLand,
            assignedLand,
            unassigned,
            draft.Countries.Length,
            draft.Regions.Length,
            landless,
            emptyRegions,
            issues);
    }
}
