using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Presentation;
using DealOrForce.Simulation;

/// <summary>
/// Stage A4 gate (<c>--content-shape-only</c>): enforces <c>docs/modding/DATA_RULES_RU.md</c>
/// across <c>game/</c> and <c>mods/_templates/</c> with an explicit, closed allowlist for shipped
/// historical exceptions, zero tolerance for new unprefixed files / wrappers / non-snake_case ids /
/// legacy deletion aliases (<c>removed</c>, <c>disabled</c>), plus negative self-tests.
/// </summary>
static partial class ContentShapeTests
{
    private const string AtlasTerrain = "atlas_style/" + AppearanceWorkbench.Terrain;
    private static readonly Regex FileNameRule = new(@"^\d{2}_[a-z0-9_]+\.(json|yml|yaml)$", RegexOptions.Compiled);
    private static readonly Regex StateIsoFileRule = new(@"^history/states/[^/]+/[A-Z0-9]{3}\.json$", RegexOptions.Compiled);
    private static readonly Regex SnakeCaseIdRule = new(@"^[a-z0-9_]+(\.[a-z0-9_]+)*$", RegexOptions.Compiled);
    private static readonly Regex EraSkinFileRule = new(@"^skins/[a-z0-9_]+/skin\.json$", RegexOptions.Compiled);
    private static readonly Regex MapPackJsonFileRule = new(@"^maps/(?:[a-z0-9_]+|world_(?:compact|tactical)/1619|world_compact/1986|world_(?:standard|compact|tactical|geographic)/2024)/(map|compiled)\.json\z", RegexOptions.Compiled);
    private static readonly Regex TradeModelFileRule = new(@"^gfx/models/trade/[a-z0-9_]+\.json$", RegexOptions.Compiled);
    private static readonly Regex CrosswalkFileRule = new(@"^common/map_crosswalks/world_standard-(world_(?:compact|tactical)(?:_1619)?|world_compact_1986|world_geographic|world_(?:standard|compact|tactical|geographic)_2024)\.json\z", RegexOptions.Compiled);
    private static readonly Regex TagRule = new(@"^[A-Z0-9]{3}\z", RegexOptions.Compiled);
    private static readonly Regex ScenarioContentPrefixRule = new(@"^scenarios/(?:_eras/)?[a-z0-9_]+/content/(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> SkippedMetaNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "manifest.json", "scenario.json", "dlc.json"
    };

    private static readonly HashSet<string> LegacyGameFileNames = new(StringComparer.Ordinal)
    {
        "common/defines/100_peace_beneficiary.json",
        "common/defines/101_formable_proclamation_ai.json",
        "common/defines/102_parliamentary_politics.json",
        "common/defines/103_reintegration_recovery.json",
        "common/defines/104_arms_shipments.json",
        "common/defines/105_strait_crossings.json",
        "common/defines/106_money_drains.json",
        "common/defines/107_pockets_partisans.json",
        "common/defines/108_conquest_aftermath.json",
        "common/defines/108_long_range_movement.json",
        "common/defines/109_political_mandates.json",
        "common/defines/110_regional_politics.json",
        "common/defines/111_frontier_peace.json",
        "common/modifiers/49b_diplomatic_acts_extra.json",
        "common/modifiers/49c_ultimatum_terms.json",
        "common/opinion_modifiers/100_kin_statecraft.json",
        "common/opinion_modifiers/101_expeditions.json",
        "gfx/interface/icons/minimal_palette.json",
        "gfx/interface/icons/shell_palette.json",
        "gfx/leaders/anonymous_portrait.source.json",
        "gfx/models/trade/container_ship.json",
        "gfx/models/trade/lorry_blue.json",
        "gfx/models/trade/lorry_red.json",
        "gfx/models/trade/tanker.json",
        "history/states/2024/lakes.json",
        "history/states/2024/unclaimed.json",
        "history/states/2024/zz_strategic_deposits.json",
        "history/states/2024/zz_world_resources.json",
        "map_data/compiled.json",
        "map_data/hydrography/lakes.json",
        "map_data/hydrography/rivers.json",
        "map_data/source_tables.json",
        "map_data/terrain_provenance.json",
        "map_data/terrain_settings.json",
        "map_data/water_settings.json",
    };

    private static readonly HashSet<string> LegacyTemplateFileNames = new(StringComparer.Ordinal)
    {
        "balance_and_script/common/countries/korea.json",
        "balance_and_script/common/defines/balance.json",
        "balance_and_script/common/goods/market.json",
        "budget_and_taxes/common/budget/taxes.json",
        "cabinet_and_trade/common/government_focus/cabinets.json",
        "cabinet_and_trade/common/trade_policies/stances.json",
        "politics/common/governments/forms.json",
        "politics/common/ideologies/beliefs.json",
        "production_chains/common/buildings/new_building.json",
        "production_chains/common/buildings/works.json",
        "production_chains/common/defines/market.json",
        "production_chains/common/goods/chains.json",
        "production_chains/common/goods/new_good.json",
        "production_chains/common/production/chains.json",
        "production_chains/common/production/new_chain.json",
        "recruitment_workbench/interface/roomier.json",
        "statecraft/common/defines/statecraft.json",
        "statecraft/common/opinion_modifiers/memory.json",
    };

    // Categories whose files legitimately contain scalar settings, arrays, or historical wrappers.
    private static readonly HashSet<string> NonEntityObjectCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "common/attention", "common/coups", "common/deals", "common/defines", "common/deterrence", "common/diagnostics",
        "common/flags", "common/governance", "common/inflation", "common/militia", "common/news",
        "common/performance", "common/programme", "common/secession", "common/stability",
        "common/world_layers", "history/conflicts", "history/diplomacy", "history/factions",
        "history/provinces", "history/units", "history/deposits", "map_data", "maps", "interface", "gui", "fonts", "sound",
        "music", "gfx", "presentation", "skins"
    };

    private static readonly HashSet<string> WrapperAllowedCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "common/ai_strategy", "common/budget", "common/coups", "common/deals", "common/deal_terms",
        "common/deterrence", "common/dynasties", "common/editor", "common/event_pictures",
        "common/flag_designs", "common/flags",
        "common/governance", "common/handbook", "common/naming", "common/news",
        "common/organizations", "common/peace_terms", "common/programme", "common/rulers",
        "history/conflicts", "history/diplomacy", "history/factions", "history/faiths", "history/pops",
        "history/deterrence", "history/dynasties",
        "map_data", "maps", "interface", "gui", "fonts", "sound", "music", "gfx", "presentation", "skins"
    };

    private static readonly HashSet<string> ForbiddenWrapperKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "items", "entries", "records", "definitions", "list", "catalog",
        "governments", "ideologies", "technologies", "tactical_doctrines", "strategic_doctrines",
        "support", "subjects", "trade", "events", "decisions", "promises", "goals", "modifiers",
        "opinion_modifiers", "religions", "cultures", "professions", "movements", "laws", "agendas",
        "national_courses", "social_memory", "public_outreach", "alliance_programs",
        "formable_nations", "escalation", "addresses", "covert_operations", "generals",
        "dynasties", "character_names", "economic_shocks", "buildings", "goods", "units",
        "states", "countries"
    };

    private static readonly HashSet<string> NonSnakeKeyCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "common/buildings", "common/countries", "common/country_merges", "common/defines",
        "common/editor", "common/goods", "history/countries", "history/units", "history/capitals"
    };

    // Shipped legacy keys preserved temporarily on individual files in game/ or templates.
    private static readonly HashSet<string> AllowedNonSnakeFiles = new(StringComparer.Ordinal)
    {
        "common/countries/05_faction_states.json",
        "gfx/leaders/anonymous_portrait.source.json",
    };

    private static readonly HashSet<string> AllowedLegacyKeyTokens = new(StringComparer.Ordinal)
    {
        "_comment"
    };

    private static readonly string[] ForbiddenTemplateCompetitorWords =
    {
        "Paradox", "Age of History", "HOI4", "Victoria 3", "Europa Universalis", "Crusader Kings"
    };

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("content shape: " + label);
        Console.WriteLine("PASS content shape: " + label);
    }

    [TestSuite("--content-shape-only", Description = "Enforces DATA_RULES_RU.md naming, snake_case IDs, wrapper rules, and competitor checks across game/ and mods/_templates/.")]
    public static void Run()
    {
        var gameRoot = Path.GetFullPath(GameDataLoader.DataFolder());
        var repoRoot = Path.GetDirectoryName(gameRoot)!;
        var templatesRoot = Path.Combine(repoRoot, "mods", "_templates");

        var acceptedExceptions = new Dictionary<string, int>(StringComparer.Ordinal);
        var violations = new List<string>();

        int gameCount = ScanTree(gameRoot, isTemplateTree: false, acceptedExceptions, violations);
        int templateCount = ScanTree(templatesRoot, isTemplateTree: true, acceptedExceptions, violations);
        CheckLayerOrder(gameRoot, templatesRoot, violations);
        if (!File.Exists(Path.Combine(templatesRoot, AtlasTerrain)))
            violations.Add($"{AtlasTerrain}: missing terrain overlay from the atlas style example");
        ScanTemplatesCompetitorMentions(templatesRoot, violations);

        foreach (var pair in acceptedExceptions.OrderBy(p => p.Key, StringComparer.Ordinal))
            Console.WriteLine($"INFO content shape exception [{pair.Key}]: {pair.Value}");

        if (violations.Count > 0)
        {
            foreach (var v in violations.Take(20))
                Console.WriteLine("FAIL content shape: " + v);
            throw new Exception($"content shape: {violations.Count} violation(s) found; first: {violations[0]}");
        }

        Check(gameCount >= 300, $"validated {gameCount} data files under game/");
        Check(templateCount >= 30, $"validated {templateCount} data files under mods/_templates/");
        RunNegativeSelfTests();
    }

    private static int ScanTree(
        string root,
        bool isTemplateTree,
        Dictionary<string, int> acceptedExceptions,
        List<string> violations)
    {
        int count = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var ext = Path.GetExtension(path);
            if (!ext.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".yml", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase))
                continue;

            var relFromTree = Path.GetRelativePath(root, path).Replace('\\', '/');
            var dataRel = isTemplateTree ? StripTemplatePrefix(relFromTree) : StripScenarioContentPrefix(relFromTree);
            if (ShouldSkipNonDataFile(dataRel, isTemplateTree)) continue;

            count++;
            var content = File.ReadAllText(path);
            ValidateDataFile(relFromTree, dataRel, isTemplateTree, content, acceptedExceptions, violations, path);
        }
        return count;
    }

    private static string StripTemplatePrefix(string relFromTemplates)
    {
        var slash = relFromTemplates.IndexOf('/');
        return slash > 0 ? relFromTemplates[(slash + 1)..] : relFromTemplates;
    }

    internal static string StripScenarioContentPrefix(string relFromGame)
    {
        var match = ScenarioContentPrefixRule.Match(relFromGame);
        return match.Success ? match.Groups[1].Value : relFromGame;
    }

    private static bool ShouldSkipNonDataFile(string dataRel, bool isTemplateTree)
    {
        var name = Path.GetFileName(dataRel);
        if (SkippedMetaNames.Contains(name)) return true;
        if (dataRel.StartsWith("localization/", StringComparison.OrdinalIgnoreCase)) return true;
        if (isTemplateTree && (dataRel.StartsWith("corecode/", StringComparison.OrdinalIgnoreCase) ||
                               dataRel.StartsWith("csharp/", StringComparison.OrdinalIgnoreCase) ||
                               dataRel.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ||
                               dataRel.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                               dataRel.Contains("/obj/", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    internal static void ValidateDataFile(
        string relFromTree,
        string dataRel,
        bool isTemplateTree,
        string rawContent,
        Dictionary<string, int> acceptedExceptions,
        List<string> violations,
        string sourcePath = null)
    {
        var fileName = Path.GetFileName(dataRel);
        var category = CategoryOf(dataRel);
        var format = StructuredName(relFromTree, dataRel, isTemplateTree);

        // 1. File naming: NN_topic.{json,yml,yaml} (or skins/<id>/skin.json)
        if (!FileNameRule.IsMatch(fileName) && format == NamedFormat.None)
        {
            if (EraSkinFileRule.IsMatch(dataRel))
                CountException(acceptedExceptions, "filename:skins/<id>/skin.json");
            else if (MapPackJsonFileRule.IsMatch(dataRel))
                CountException(acceptedExceptions, "filename:maps/<id>/(map|compiled).json");
            else if (StateIsoFileRule.IsMatch(dataRel))
                CountException(acceptedExceptions, "filename:history/states/<TAG>");
            else if (TradeModelFileRule.IsMatch(dataRel))
                CountException(acceptedExceptions, "filename:gfx/models/trade/<id>.json");
            else if (CrosswalkFileRule.IsMatch(dataRel))
                CountException(acceptedExceptions, "filename:common/map_crosswalks/<from>-<to>.json");
            else if (isTemplateTree && relFromTree == AtlasTerrain && dataRel == AppearanceWorkbench.Terrain)
                CountException(acceptedExceptions, "filename:atlas_style/map_data/terrain_settings.json");
            else if (!isTemplateTree && LegacyGameFileNames.Contains(dataRel) &&
                     (category != "common/defines" || dataRel == relFromTree))
                CountException(acceptedExceptions, "filename:legacy_game");
            else if (isTemplateTree && LegacyTemplateFileNames.Contains(relFromTree))
                CountException(acceptedExceptions, "filename:legacy_template");
            else
                violations.Add($"{relFromTree}: file name '{fileName}' must follow NN_topic.json|yml|yaml");
        }

        // 2. Parse via game's own StructuredData parser (supports JSON + comments/trailing commas + YAML)
        JsonDocument doc;
        try
        {
            doc = StructuredData.ParseDocument(relFromTree, rawContent);
        }
        catch (Exception ex)
        {
            violations.Add($"{relFromTree}: parse failed: {ex.Message}");
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                violations.Add($"{relFromTree}: root must be JSON object (got {root.ValueKind})");
                return;
            }

            // 3. No legacy deletion keys ("removed" / "disabled") anywhere; only "remove": bool
            CheckDeletionKeys(relFromTree, root, violations);
            if (format != NamedFormat.None) ValidateNamedFile(relFromTree, root, format, violations);

            if (isTemplateTree && relFromTree == AtlasTerrain && dataRel == AppearanceWorkbench.Terrain)
            {
                // This template demonstrates exactly three of AppearanceWorkbench's terrain dials.
                // Check the sparse overlay itself: missing values must not silently use the base map.
                var limits = new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["relief_shading"] = 2, ["political_opacity"] = 1, ["detail_strength"] = 1
                };
                foreach (var field in root.EnumerateObject())
                {
                    if (!limits.Remove(field.Name, out var max))
                        violations.Add($"{relFromTree}: unknown or repeated terrain dial '{field.Name}'");
                    else if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetDouble(out var value) ||
                             !double.IsFinite(value) || value < 0 || value > max)
                        violations.Add($"{relFromTree}: '{field.Name}' must be a number in 0..{max}");
                }
                foreach (var missing in limits.Keys)
                    violations.Add($"{relFromTree}: missing terrain dial '{missing}'");
                return;
            }

            if (category == "common/map_crosswalks")
            {
                ValidateCrosswalk(relFromTree, dataRel, root, sourcePath, violations);
                return;
            }
            if (category == "common/starting_technologies")
            {
                ValidateStartingTechnologies(relFromTree, root, violations);
                return;
            }
            if (category == "common/availability")
            {
                // This catalogue is keyed by kind, even when it contains only one or two kinds.
                foreach (var group in root.EnumerateObject())
                {
                    if (group.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (!Availability.Kinds.Contains(group.Name, StringComparer.Ordinal) || group.Value.ValueKind != JsonValueKind.Object)
                    {
                        violations.Add($"{relFromTree}: invalid availability group '{group.Name}'");
                        continue;
                    }
                    foreach (var item in group.Value.EnumerateObject())
                        if (!item.Name.StartsWith("//", StringComparison.Ordinal))
                            new AvailabilityRule().Apply(item.Value, $"{relFromTree}/{group.Name}/{item.Name}", violations);
                }
                return;
            }
            if (dataRel.StartsWith("gfx/models/harbor_detail/", StringComparison.Ordinal) ||
                dataRel.StartsWith("gfx/models/trade_detail/", StringComparison.Ordinal))
                ValidateDetailedModel(relFromTree, dataRel, root, violations);

            // 4. Value shape & wrapper & top-level key rules
            var topKeys = new List<(string Name, JsonValueKind Kind)>();
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                topKeys.Add((prop.Name, prop.Value.ValueKind));

                if (category == "common/defines" && LegacyGameFileNames.Contains(dataRel) &&
                    prop.Value.ValueKind is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                    violations.Add($"{relFromTree}: numbered define '{prop.Name}' must be numeric or boolean");

                if (!SnakeCaseIdRule.IsMatch(prop.Name) && !AllowedLegacyKeyTokens.Contains(prop.Name))
                {
                    if (NonSnakeKeyCategories.Contains(category) || AllowedNonSnakeFiles.Contains(dataRel))
                        CountException(acceptedExceptions, $"key_casing:{category}");
                    else
                        violations.Add($"{relFromTree}: top-level key '{prop.Name}' must be snake_case");
                }

                if (prop.Value.ValueKind != JsonValueKind.Object)
                {
                    bool allowedScalarOrList =
                        NonEntityObjectCategories.Contains(category) ||
                        (dataRel == "common/countries/05_faction_states.json" && prop.Name == "_comment");
                    if (allowedScalarOrList)
                        CountException(acceptedExceptions, $"non_object_value:{category}");
                    else
                        violations.Add($"{relFromTree}: entry '{prop.Name}' must be an object (got {prop.Value.ValueKind})");
                }
            }

            // 5. Reject new wrapper keys in flat catalog folders
            if (!WrapperAllowedCategories.Contains(category) && topKeys.Count > 0 && topKeys.Count <= 2)
            {
                foreach (var (k, kind) in topKeys)
                {
                    if (kind == JsonValueKind.Object && ForbiddenWrapperKeys.Contains(k))
                        violations.Add($"{relFromTree}: disallowed wrapper key '{k}' (use flat id -> object entries)");
                }
            }
        }
    }

    private static void ValidateCrosswalk(string rel, string dataRel, JsonElement root, string sourcePath, List<string> violations)
    {
        var match = CrosswalkFileRule.Match(dataRel);
        const string from = MapCatalog.StandardId;
        var to = match.Groups[1].Value;
        var expected = new HashSet<string>(StringComparer.Ordinal)
            { "format", "from", "to", "inputs_sha256", "tables_sha256", "tables" };
        if (!match.Success || root.EnumerateObject().Any(p => !expected.Remove(p.Name) || p.Value.ValueKind != JsonValueKind.String) ||
            expected.Count != 0 || root.GetProperty("format").GetString() != ProvinceCrosswalk.PreparedFormat ||
            root.GetProperty("from").GetString() != from || root.GetProperty("to").GetString() != to)
        {
            violations.Add($"{rel}: expected a prepared crosswalk matching its map pair and format");
            return;
        }
        try
        {
            var input = ProvinceCrosswalk.InputDigest(MapProvinceGrid.FilesOf(from), MapProvinceGrid.FilesOf(to));
            if (root.GetProperty("inputs_sha256").GetString() != Convert.ToHexString(input) ||
                root.GetProperty("tables_sha256").GetString() != Convert.ToHexString(SHA256.HashData(root.GetProperty("tables").GetBytesFromBase64())))
                throw new FormatException("crosswalk checksum mismatch");
            // Use the reader itself: no cache or runtime fallback to a regenerated table.
            if (sourcePath != null && (!ProvinceCrosswalk.TryPrepared(sourcePath, from, to, input, out var walk) ||
                !MapCatalog.TryGet(from, out var source) || !MapCatalog.TryGet(to, out var target) ||
                walk.FromCount != source.CompiledProvinceCount || walk.ToCount != target.CompiledProvinceCount))
                throw new FormatException("invalid crosswalk table lengths, indices or encoding");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            violations.Add($"{rel}: {ex.Message}");
        }
    }

    private static void ValidateStartingTechnologies(string rel, JsonElement root, List<string> violations)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!TagRule.IsMatch(entry.Name) || !tags.Add(entry.Name))
                violations.Add($"{rel}: expected a unique uppercase country tag, got '{entry.Name}'");
            // HistoricalProgression uses null to cancel an override and [] to retain just the basics.
            if (entry.Value.ValueKind == JsonValueKind.Null) continue;
            if (entry.Value.ValueKind != JsonValueKind.Array)
            {
                violations.Add($"{rel}/{entry.Name}: expected an array of technology ids or null");
                continue;
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in entry.Value.EnumerateArray())
                if (value.ValueKind != JsonValueKind.String || !SnakeCaseIdRule.IsMatch(value.GetString()) || !ids.Add(value.GetString()))
                    violations.Add($"{rel}/{entry.Name}: expected unique snake_case technology ids");
        }
    }

    private static void ValidateDetailedModel(string rel, string dataRel, JsonElement root, List<string> violations)
    {
        try
        {
            var harbor = dataRel.StartsWith("gfx/models/harbor_detail/", StringComparison.Ordinal);
            var period = root.GetProperty("period").GetString();
            if (period != "sail" && !(harbor && period is "steam" or "container"))
                throw new FormatException("unknown detail period");
            if (root.TryGetProperty("enabled", out var enabled) && !enabled.GetBoolean()) return;
            if (harbor)
            {
                HarborArchitecture.Compile(root, detail: true);
                return;
            }
            if (root.GetProperty("role").GetString() != "ship" || string.IsNullOrWhiteSpace(root.GetProperty("name").GetString()) ||
                !(root.GetProperty("length_m").GetSingle() > 0))
                throw new FormatException("invalid trade ship metadata");
            var size = root.GetProperty("positions").GetArrayLength();
            if (size == 0 || size % 3 != 0) throw new FormatException("invalid vertex count");
            foreach (var field in new[] { "positions", "normals", "colors" })
            {
                var values = root.GetProperty(field);
                if (values.GetArrayLength() != size) throw new FormatException($"invalid {field} length");
                foreach (var item in values.EnumerateArray())
                {
                    var value = item.GetSingle();
                    if (!float.IsFinite(value) || (field == "colors" && value is < 0 or > 1))
                        throw new FormatException($"invalid {field} value");
                }
            }
            var indices = root.GetProperty("indices");
            int count = indices.GetArrayLength();
            if (count is < 3 or > 27000 || count % 3 != 0 || root.GetProperty("triangles").GetInt32() != count / 3)
                throw new FormatException("invalid triangle count");
            foreach (var index in indices.EnumerateArray())
                if (!index.TryGetInt32(out int i) || i < 0 || i >= size / 3) throw new FormatException("invalid vertex index");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FormatException or InvalidOperationException or IndexOutOfRangeException or OverflowException)
        {
            violations.Add($"{rel}: invalid detailed model: {ex.Message}");
        }
    }

    private static void CheckDeletionKeys(string relFromTree, JsonElement element, List<string> violations)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Name.Equals("removed", StringComparison.OrdinalIgnoreCase) ||
                    prop.Name.Equals("disabled", StringComparison.OrdinalIgnoreCase))
                {
                    // Note: common/settings defines real field keys? Verify: earlier LEGACY_DEL was literally []!
                    violations.Add($"{relFromTree}: legacy deletion alias '{prop.Name}' is forbidden; use \"remove\": true");
                }
                else if (prop.Name.Equals("remove", StringComparison.Ordinal) &&
                         prop.Value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
                {
                    violations.Add($"{relFromTree}: \"remove\" value must be boolean");
                }
                CheckDeletionKeys(relFromTree, prop.Value, violations);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CheckDeletionKeys(relFromTree, item, violations);
        }
    }

    private static string CategoryOf(string dataRel)
    {
        var parts = dataRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            (parts[0].Equals("common", StringComparison.OrdinalIgnoreCase) ||
             parts[0].Equals("history", StringComparison.OrdinalIgnoreCase)))
            return parts[0].ToLowerInvariant() + "/" + parts[1].ToLowerInvariant();
        return parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
    }

    private static void CountException(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.TryGetValue(key, out var existing) ? existing + 1 : 1;

    private static void ScanTemplatesCompetitorMentions(string templatesRoot, List<string> violations)
    {
        foreach (var path in Directory.EnumerateFiles(templatesRoot, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(path);
            if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".yml", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(path);
            foreach (var forbidden in ForbiddenTemplateCompetitorWords)
            {
                if (text.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                    violations.Add($"{Path.GetRelativePath(templatesRoot, path)}: contains forbidden third-party reference '{forbidden}'");
            }
        }
    }

    private static void RunNegativeSelfTests()
    {
        AssertRejects("common/governments/bad_name.json", "{\"valid_id\":{\"name\":\"Ok\"}}", "NN_topic");
        AssertRejects("common/governments/90_bad_id.json", "{\"CamelId\":{\"name\":\"Ok\"}}", "snake_case");
        AssertRejects("common/governments/90_wrapper.json", "{\"governments\":{\"my_gov\":{\"name\":\"Ok\"}}}", "wrapper");
        AssertRejects("common/governments/90_scalar.json", "{\"my_gov\":42}", "must be an object");
        AssertRejects("common/governments/90_legacy_del.json", "{\"theocracy\":{\"disabled\":true}}", "forbidden");
        AssertRejects("common/governments/90_legacy_del2.json", "{\"theocracy\":{\"removed\":true}}", "forbidden");
        AssertAccepts("common/defines/109_political_mandates.json", "{\"PoliticalMandatesEnabled\":true}");
        AssertRejects("common/defines/109_political_mandates.json", "{\"Unexpected\":[]}", "numeric or boolean");
        AssertRejects("common/defines/112_unlisted.json", "{\"Option\":1}", "NN_topic");
        CheckNamedFormats();
        AssertRejects("common/governments/109_unlisted.json", "{\"valid_id\":{}}", "NN_topic");
        AssertRejects("common/map_crosswalks/world_standard-world_compact.json", "{\"format\":\"DOFXWALK1\"}", "crosswalk");
        AssertRejects("common/map_crosswalks/world_standard-example.json", "{}", "NN_topic");
        AssertRejects("common/map_crosswalks/world_standard-world_compact_1619.json", "{}", "crosswalk");
        AssertRejects("common/map_crosswalks/world_standard-world_compact_1986.json", "{}", "crosswalk");
        AssertRejects("common/map_crosswalks/world_standard-world_tactical_1986.json", "{}", "NN_topic");
        AssertRejects("maps/world_tactical/1986/map.json", "{}", "NN_topic");
        AssertRejects("common/map_crosswalks/world_standard-world_geographic_1619.json", "{}", "NN_topic");
        AssertRejects("maps/world_standard/1619/map.json", "{}", "NN_topic");
        foreach (var family in MapCatalog.WorldIds)
        {
            AssertAccepts($"maps/{family}/2024/map.json", "{}");
            AssertAccepts($"maps/{family}/2024/compiled.json", "{}");
            AssertRejects($"common/map_crosswalks/world_standard-{family}_2024.json", "{}", "crosswalk");
        }
        AssertRejects("maps/world_tactical/2024_neutral/compiled.json", "{}", "NN_topic");
        AssertRejects("maps/world_custom/2024/map.json", "{}", "NN_topic");
        AssertRejects("common/map_crosswalks/world_standard-world_custom_2024.json", "{}", "NN_topic");
        const string tech = "common/starting_technologies/00_countries.json";
        AssertAccepts(tech, "{\"BRA\":[\"steam_power\"],\"CAN\":[],\"PER\":null}");
        AssertRejects(tech, "{\"bra\":[\"steam_power\"]}", "country tag");
        AssertRejects(tech, "{\"BRA\":\"steam_power\"}", "array");
        AssertRejects(tech, "{\"BRA\":[42]}", "technology ids");
        AssertRejects(tech, "{\"BRA\":[\"steam_power\",\"steam_power\"]}", "technology ids");
        const string availability = "common/availability/20_politics.json";
        AssertAccepts(availability, "{\"governments\":{\"one_party_state\":{\"from_era\":\"total_war\"}}}");
        AssertRejects(availability, "{\"items\":{}}", "availability group");
        AssertRejects(availability, "{\"governments\":{\"republic\":[]}}", "object");
        AssertRejects("gfx/models/harbor_detail/20_steam.json", "{\"period\":\"steam\",\"palette\":{},\"parts\":[]}", "detailed model");
        AssertRejects("gfx/models/trade_detail/10_ship.json", "{\"period\":\"sail\",\"role\":\"ship\"}", "detailed model");
        const string terrain = "{\"relief_shading\":0.73,\"political_opacity\":0.76,\"detail_strength\":0.42}";
        AssertRejects(AtlasTerrain, terrain.Replace("0.73", "2.1"), "number in", AppearanceWorkbench.Terrain, true);
        AssertRejects(AtlasTerrain, terrain.Replace("0.76", "true"), "number in", AppearanceWorkbench.Terrain, true);
        AssertRejects(AtlasTerrain, "{}", "missing terrain dial", AppearanceWorkbench.Terrain, true);
        AssertRejects(AtlasTerrain, "{\"other\":0}", "unknown or repeated", AppearanceWorkbench.Terrain, true);
        AssertRejects("other/" + AppearanceWorkbench.Terrain, terrain, "NN_topic", AppearanceWorkbench.Terrain, true);
        AssertAccepts("common/governments/90_good_remove.json", "{\"theocracy\":{\"remove\":true}}");
        AssertAccepts("skins/classic/skin.json", "{\"id\":\"classic\",\"name\":\"Classic\"}");
        AssertAccepts(
            "scenarios/_eras/modern_history/content/gfx/models/trade/galleon.json",
            "{\"name\":\"Galleon\",\"role\":\"ship\",\"positions\":[0,0,0]}",
            StripScenarioContentPrefix("scenarios/_eras/modern_history/content/gfx/models/trade/galleon.json"));
        AssertRejects(
            "scenarios/_eras/modern_history/content/common/governments/bad_name.json",
            "{\"valid_id\":{\"name\":\"Ok\"}}",
            "NN_topic",
            StripScenarioContentPrefix("scenarios/_eras/modern_history/content/common/governments/bad_name.json"));
        Console.WriteLine("PASS content shape: negative self-tests reject bad filename, bad key, wrapper, scalar, legacy delete");
    }

    private static void AssertRejects(string rel, string json, string expectedFragment, string dataRel = null, bool isTemplateTree = false)
    {
        var violations = new List<string>();
        ValidateDataFile(rel, dataRel ?? rel, isTemplateTree, json, new Dictionary<string, int>(), violations);
        if (!violations.Any(v => v.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase)))
            throw new Exception($"content shape self-test: expected rejection containing '{expectedFragment}' for {rel}, got: {string.Join("; ", violations)}");
    }

    private static void AssertAccepts(string rel, string json, string dataRel = null)
    {
        var violations = new List<string>();
        ValidateDataFile(rel, dataRel ?? rel, isTemplateTree: false, json, new Dictionary<string, int>(), violations);
        if (violations.Count > 0)
            throw new Exception($"content shape self-test: unexpected violation for {rel}: {string.Join("; ", violations)}");
    }
}
