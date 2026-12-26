using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public enum ModSnippetTarget
{
    JsonEffect = 0,
    JsonTrigger = 1,
    GdScript = 2,
    Luau = 3
}

public sealed record ModStudioSnippet(
    string Id,
    string TitleKey,
    ModSnippetTarget Target,
    string Code);

/// <summary>
/// Curated validated JSON trigger/effect blocks and GDScript/Luau API hooks for 1-click insertion in Mod Content Studio.
/// </summary>
public static class ModStudioSnippets
{
    public static IReadOnlyList<ModStudioSnippet> All { get; } = Array.AsReadOnly(new ModStudioSnippet[]
    {
        new("trigger_war", "studio.snippet.trigger_war", ModSnippetTarget.JsonTrigger,
            "{\n  \"at_war\": true,\n  \"min_stability\": 0.45,\n  \"max_state.radicalism\": 0.35\n}"),
        new("trigger_treasury", "studio.snippet.trigger_treasury", ModSnippetTarget.JsonTrigger,
            "{\n  \"min_treasury\": 10.0,\n  \"min_prestige\": 100.0,\n  \"has_feature\": \"diplomatic_missions\"\n}"),
        new("trigger_course", "studio.snippet.trigger_course", ModSnippetTarget.JsonTrigger,
            "{\n  \"tags\": [\"GBR\", \"FRA\", \"DEU\"],\n  \"has_grand_project\": \"transcontinental_hsr\",\n  \"missing_feature\": \"nuclear_strikes\"\n}"),
        new("effect_modifier", "studio.snippet.effect_modifier", ModSnippetTarget.JsonEffect,
            "{\n  \"add_modifier\": { \"supply_diversification_pact\": 365 },\n  \"prestige\": 8.0\n}"),
        new("effect_fiscal_stability", "studio.snippet.effect_fiscal_stability", ModSnippetTarget.JsonEffect,
            "{\n  \"income_share\": -0.03,\n  \"stability\": 0.025,\n  \"war_support\": 0.015,\n  \"political_points\": -15\n}"),
        new("effect_prestige_shift", "studio.snippet.effect_prestige_shift", ModSnippetTarget.JsonEffect,
            "{\n  \"treasury\": 5.0,\n  \"prestige\": 12.0,\n  \"unlock_feature\": \"aviation\"\n}"),
        new("gdscript_hook", "studio.snippet.gdscript_hook", ModSnippetTarget.GdScript,
            "\tvar wars: Array = api.get_wars(\"\")\n" +
            "\tvar map_id: String = api.get_map_id()\n" +
            "\tif wars.size() > 0:\n" +
            "\t\tvar rel: float = api.get_relation(\"GBR\", \"FRA\")\n" +
            "\t\tapi.log(\"Map %s wars=%d rel=%.1f\" % [map_id, wars.size(), rel])\n" +
            "\t\tapi.add_modifier(\"GBR\", \"supply_diversification_pact\", 180)\n"),
        new("luau_hook", "studio.snippet.luau_hook", ModSnippetTarget.Luau,
            "local tags = api:Get(\"get_all_tags\"):Call()\n" +
            "local region = api:Get(\"get_region\"):Call(1)\n" +
            "api:Get(\"log\"):Call(\"Map=\" .. api:Get(\"get_map_id\"):Call() .. \" regions sample=\" .. tostring(region[\"name\"] or \"\"))\n" +
            "api:Get(\"trigger_event\"):Call(tags[1] or \"GBR\", \"industrial_bottlenecks\")\n")
    });

    public static ModStudioSnippet Find(string id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
}
