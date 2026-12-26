using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    public string RenderJson()
    {
        if (_invalidRaw is not null) return _invalidRaw;
        if (_source?.CommentedJson is string commented) return commented;
        try { return WriteIndentedJson(BuildRoot()); }
        catch (GuidedEditException)
        {
            // The UI requests a preview even for an invalid draft. Validate()
            // reports the conflict and blocks saving until it is resolved.
            return WriteIndentedJson(_source!.Root);
        }
    }

    private JsonObject BuildTemplateRoot()
    {
        var id = GetField("id").Trim();
        var root = new JsonObject();
        switch (Category)
        {
            case ModStudioCategory.Event: WriteEvent(root, id); break;
            case ModStudioCategory.Decision: WriteDecision(root, id); break;
            case ModStudioCategory.Modifier: WriteModifier(root, id); break;
            case ModStudioCategory.StrategicDoctrine: WriteStrategicDoctrine(root, id); break;
            case ModStudioCategory.Disease: WriteDisease(root, id); break;
            case ModStudioCategory.Disaster: WriteDisaster(root, id); break;
            case ModStudioCategory.Localization: WriteLocalization(root, id); break;
            case ModStudioCategory.Technology: WriteTechnology(root, id); break;
            case ModStudioCategory.UnitType: WriteUnitType(root, id); break;
            case ModStudioCategory.Building: WriteBuilding(root, id); break;
            case ModStudioCategory.Ideology: WriteIdeology(root, id); break;
            case ModStudioCategory.PolicyLaw: WritePolicyLaw(root, id); break;
            case ModStudioCategory.GrandProject: WriteGrandProject(root, id); break;
            case ModStudioCategory.DefinesOverride: WriteDefinesOverride(root, id); break;
            case ModStudioCategory.FormableNation: WriteFormableNation(root, id); break;
            case ModStudioCategory.Country: WriteCountry(root, id); break;
            case ModStudioCategory.MapPack: WriteMapPack(root, id); break;
        }
        return root;
    }

    private void WriteEvent(JsonObject root, string id)
    {
        var eff1 = new JsonObject();
        var inc1 = ParseFloat("opt1_income_share", -0.04f);
        if (MathF.Abs(inc1) > 1e-6f) eff1["income_share"] = inc1;
        eff1["stability"] = ParseFloat("opt1_stability", 0.025f);
        eff1["political_points"] = ParseFloat("opt1_pp", -10f);
        var p1 = ParseFloat("opt1_prestige", 6f);
        if (MathF.Abs(p1) > 1e-6f) eff1["prestige"] = p1;

        var eff2 = new JsonObject();
        var gdp2 = ParseFloat("opt2_gdp_share", -0.002f);
        if (MathF.Abs(gdp2) > 1e-6f) eff2["gdp_share"] = gdp2;
        eff2["stability"] = ParseFloat("opt2_stability", -0.01f);
        var p2 = ParseFloat("opt2_prestige", -4f);
        if (MathF.Abs(p2) > 1e-6f) eff2["prestige"] = p2;

        var opt1 = new JsonObject
        {
            ["title"] = $"studio.ev.{id}.opt1",
            ["consequence"] = $"studio.ev.{id}.con1",
            ["effects"] = eff1
        };
        var opt2 = new JsonObject
        {
            ["title"] = $"studio.ev.{id}.opt2",
            ["consequence"] = $"studio.ev.{id}.con2",
            ["effects"] = eff2
        };
        root[id] = new JsonObject
        {
            ["title"] = $"studio.ev.{id}.title",
            ["description"] = $"studio.ev.{id}.desc",
            ["trigger"] = new JsonObject { ["max_stability"] = ParseFloat("max_stability", 0.85f) },
            ["weight"] = ParseFloat("weight", 1.0f),
            ["options"] = new JsonArray { opt1, opt2 }
        };
    }

    private void WriteDecision(JsonObject root, string id)
    {
        var trigger = new JsonObject { ["min_stability"] = ParseFloat("min_stability", 0.35f) };
        var minPrestige = ParseFloat("min_prestige", 0f);
        if (minPrestige > 0f) trigger["min_prestige"] = minPrestige;

        var effects = new JsonObject
        {
            ["stability"] = ParseFloat("effect_stability", 0.03f),
            ["war_support"] = ParseFloat("effect_war_support", 0.02f)
        };
        var incShare = ParseFloat("effect_income_share", -0.02f);
        if (MathF.Abs(incShare) > 1e-6f) effects["income_share"] = incShare;
        var effPrestige = ParseFloat("effect_prestige", 8f);
        if (MathF.Abs(effPrestige) > 1e-6f) effects["prestige"] = effPrestige;

        var body = new JsonObject
        {
            ["name"] = $"studio.dec.{id}.name",
            ["description"] = $"studio.dec.{id}.desc",
            ["unavailable"] = $"studio.dec.{id}.unavail",
            ["resource_costs"] = new JsonObject { ["political_points"] = ParseInt("pp_cost", 20) },
            ["cooldown_days"] = ParseInt("cooldown_days", 365)
        };
        var gdpCost = ParseFloat("gdp_cost_share", 0.002f);
        if (gdpCost > 0f) body["gdp_cost_share"] = gdpCost;
        body["trigger"] = trigger;
        body["effects"] = effects;
        root[id] = body;
    }

    private void WriteModifier(JsonObject root, string id)
    {
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "output";
        root[id] = new JsonObject
        {
            ["name"] = $"studio.mod.{id}.name",
            ["description"] = $"studio.mod.{id}.desc",
            ["days"] = ParseInt("days", 365),
            ["positive"] = ParseBool("positive", true),
            ["effects"] = new JsonObject(),
            ["modifiers"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.08f) }
        };
    }

    private void WriteStrategicDoctrine(JsonObject root, string id)
    {
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "army_attack";
        root[id] = new JsonObject
        {
            ["name"] = $"studio.strat.{id}.name",
            ["description"] = $"studio.strat.{id}.desc",
            ["political_cost"] = ParseFloat("political_cost", 40f),
            ["training_slots"] = ParseFloat("training_slots", 1.0f),
            ["drill_experience"] = ParseFloat("drill_experience", 1.15f),
            ["battle_experience"] = ParseFloat("battle_experience", 1.10f),
            ["air_experience"] = ParseFloat("air_experience", 1.0f),
            ["naval_experience"] = ParseFloat("naval_experience", 1.0f),
            ["tactical_bias"] = GetField("tactical_bias").Trim(),
            ["modifiers"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.08f) }
        };
    }

    private void WriteDisease(JsonObject root, string id)
    {
        root[id] = new JsonObject
        {
            ["name"] = $"studio.dis.{id}.name",
            ["summary"] = $"studio.dis.{id}.summary",
            ["cause_summary"] = $"studio.dis.{id}.cause",
            ["category"] = GetField("category").Trim(),
            ["min_abs_lat"] = ParseFloat("min_abs_lat", 0f),
            ["max_abs_lat"] = ParseFloat("max_abs_lat", 90f),
            ["preferred_seasons"] = new JsonArray { "any" },
            ["annual_chance"] = ParseFloat("annual_chance", 0.04f),
            ["starting_severity"] = ParseFloat("starting_severity", 30f),
            ["weekly_severity_drift"] = ParseFloat("weekly_severity_drift", 3.5f),
            ["base_duration_days"] = ParseInt("base_duration_days", 90),
            ["cooldown_days"] = ParseInt("cooldown_days", 365),
            ["spread_rate"] = ParseFloat("spread_rate", 0.30f),
            ["mortality_annual_at_max"] = ParseFloat("mortality_annual_at_max", 0.004f),
            ["economy_cost_gdp_share"] = ParseFloat("economy_cost_gdp_share", 0.006f),
            ["recession_depth_max"] = 0.025f,
            ["stability_hit"] = 0.006f,
            ["weekly_stability_hit"] = 0.0015f,
            ["weekly_radicalism_hit"] = 0.0012f,
            ["weekly_living_hit"] = 0.0014f
        };
    }

    private void WriteDisaster(JsonObject root, string id)
    {
        root[id] = new JsonObject
        {
            ["name"] = $"studio.haz.{id}.name",
            ["summary"] = $"studio.haz.{id}.summary",
            ["cause_summary"] = $"studio.haz.{id}.cause",
            ["category"] = GetField("category").Trim(),
            ["min_abs_lat"] = ParseFloat("min_abs_lat", 0f),
            ["max_abs_lat"] = ParseFloat("max_abs_lat", 90f),
            ["preferred_seasons"] = new JsonArray { "any" },
            ["requires_coastal"] = ParseBool("requires_coastal", false),
            ["requires_inland_water"] = false,
            ["annual_chance"] = ParseFloat("annual_chance", 0.03f),
            ["starting_severity"] = ParseFloat("starting_severity", 52f),
            ["weekly_recovery_rate"] = ParseFloat("weekly_recovery_rate", 5.5f),
            ["base_duration_days"] = ParseInt("base_duration_days", 60),
            ["cooldown_days"] = ParseInt("cooldown_days", 320),
            ["instant_damage"] = ParseFloat("instant_damage", 0.14f),
            ["instant_deaths_share"] = 0.0002f,
            ["weekly_deaths_annual"] = 0.0012f,
            ["economy_cost_gdp_share"] = ParseFloat("economy_cost_gdp_share", 0.008f),
            ["stability_hit"] = 0.012f,
            ["weekly_stability_hit"] = 0.0014f,
            ["weekly_radicalism_hit"] = 0.0016f
        };
    }

    private void WriteLocalization(JsonObject root, string id)
    {
        var locKey = GetField("loc_key").Trim();
        root[string.IsNullOrEmpty(locKey) ? $"studio.custom.{id}" : locKey] = GetField("en_value");
    }

    private void WriteTechnology(JsonObject root, string id)
    {
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "output";
        var body = new JsonObject
        {
            ["name"] = $"studio.tech.{id}.name",
            ["description"] = $"studio.tech.{id}.desc",
            ["category"] = GetField("category").Trim(),
            ["cost"] = ParseInt("cost", 160),
            ["effects"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.04f) }
        };
        var reqRaw = GetField("requires").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        if (reqRaw.Length > 0)
        {
            var reqArr = new JsonArray();
            foreach (var r in reqRaw) reqArr.Add(r);
            body["requires"] = reqArr;
        }
        root[id] = body;
    }

    private void WriteUnitType(JsonObject root, string id)
    {
        root[id] = new JsonObject
        {
            ["name"] = $"studio.unit.{id}.name",
            ["counter_symbol"] = GetField("counter_symbol").Trim(),
            ["attack"] = ParseFloat("attack", 1.05f),
            ["soft_attack"] = ParseFloat("soft_attack", 1.10f),
            ["hard_attack"] = ParseFloat("hard_attack", 0.35f),
            ["defense"] = ParseFloat("defense", 1.25f),
            ["breakthrough"] = ParseFloat("breakthrough", 0.75f),
            ["organisation"] = ParseFloat("organisation", 1.02f),
            ["speed"] = ParseFloat("speed", 0.95f),
            ["combat_width"] = ParseFloat("combat_width", 18f),
            ["supply_use"] = ParseFloat("supply_use", 0.90f),
            ["recruitment_cost"] = ParseFloat("recruitment_cost", 1.15f),
            ["training_days"] = ParseInt("training_days", 55)
        };
    }

    private void WriteBuilding(JsonObject root, string id)
    {
        root[id] = new JsonObject
        {
            ["name"] = $"studio.bld.{id}.name",
            ["description"] = $"studio.bld.{id}.desc",
            ["cost"] = ParseFloat("cost", 2.20f),
            ["days"] = ParseInt("days", 240),
            ["capacity_gain"] = ParseFloat("capacity_gain", 0.12f),
            ["jobs"] = ParseFloat("jobs", 0.45f),
            ["needs_water"] = ParseBool("needs_water", false)
        };
    }

    private void WriteIdeology(JsonObject root, string id)
    {
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "research_speed";
        root[id] = new JsonObject
        {
            ["name"] = $"studio.ideo.{id}.name",
            ["description"] = $"studio.ideo.{id}.desc",
            ["colour"] = GetField("colour").Trim(),
            ["order"] = ParseInt("order", 95),
            ["economic"] = ParseFloat("economic", 0.15f),
            ["authority"] = ParseFloat("authority", 0.20f),
            ["militia"] = ParseFloat("militia", 0.95f),
            ["modifiers"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.06f) }
        };
    }

    private void WritePolicyLaw(JsonObject root, string id)
    {
        var scope = GetField("scope").Trim().ToLowerInvariant();
        if (scope.Length == 0) scope = "nation";
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "output";
        var body = new JsonObject
        {
            ["name"] = $"studio.law.{id}.name",
            ["description"] = $"studio.law.{id}.desc",
            ["category"] = GetField("category").Trim(),
            ["scope"] = scope,
            ["cost_share"] = ParseFloat("cost_share", 0.002f),
            ["cooldown_days"] = ParseInt("cooldown_days", 180),
            ["duration_days"] = ParseInt("duration_days", 730),
            ["requires_war"] = ParseBool("requires_war", false)
        };
        var trust = ParseFloat("foreign_trust", 0f);
        if (MathF.Abs(trust) > 1e-6f || scope == "foreign") body["foreign_trust"] = trust;
        if (scope != "foreign") body["modifiers"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.05f) };
        root[id] = body;
    }

    private void WriteGrandProject(JsonObject root, string id)
    {
        var modKey = GetField("modifier_key").Trim();
        if (string.IsNullOrEmpty(modKey)) modKey = "output";
        root[id] = new JsonObject
        {
            ["name"] = $"studio.gp.{id}.name",
            ["description"] = $"studio.gp.{id}.desc",
            ["category"] = GetField("category").Trim(),
            ["order"] = 120,
            ["stage_days"] = new JsonArray
            {
                ParseInt("stage_1_days", 90),
                ParseInt("stage_2_days", 150),
                ParseInt("stage_3_days", 90)
            },
            ["base_cost_billions"] = ParseFloat("base_cost_billions", 1.5f),
            ["gdp_cost_share"] = ParseFloat("gdp_cost_share", 0.0025f),
            ["political_cost"] = ParseFloat("political_cost", 15f),
            ["key_goods"] = new JsonArray { GetField("key_good").Trim() },
            ["host_modifiers"] = new JsonObject { [modKey] = ParseFloat("modifier_value", 0.06f) }
        };
    }

    private void WriteDefinesOverride(JsonObject root, string id)
    {
        root["MaxMonthlyGrowth"] = ParseFloat("max_monthly_growth", 0.006f);
        root["GdpConvergenceRate"] = ParseFloat("gdp_convergence_rate", 0.10f);
        root["ShortageAnnualGrowthPenalty"] = ParseFloat("shortage_annual_growth_penalty", 0.08f);
        root["DefaultTaxRate"] = ParseFloat("default_tax_rate", 0.21f);
        root["AiMaximumTaxRate"] = ParseFloat("ai_maximum_tax_rate", 0.46f);
        root["NotorietyPerUnjustifiedWar"] = ParseFloat("notoriety_per_unjustified_war", 18f);
        root["AiNotorietyCaution"] = ParseFloat("ai_notoriety_caution", 1.30f);
        root["PeaceWearinessAfterDays"] = ParseInt("peace_weariness_after_days", 450);
        root["PeaceWearinessPerYear"] = ParseFloat("peace_weariness_per_year", 15f);
        root["AiWarWearinessCaution"] = ParseFloat("ai_war_weariness_caution", 1.60f);
        root["AiAggression"] = ParseFloat("ai_aggression", 1.0f);
        root["AiWarChance"] = ParseFloat("ai_war_chance", 0.08f);
        root["MainlandReclamationEnabled"] = ParseBool("mainland_reclamation_enabled", true);
        root["AiMainlandReturnChance"] = ParseFloat("ai_mainland_return_chance", 0.12f);
        root["PrestigeEnabled"] = ParseBool("prestige_enabled", true);
        root["PrestigeWeeklyDriftRate"] = ParseFloat("prestige_weekly_drift_rate", 0.015f);
    }

    private void WriteFormableNation(JsonObject root, string id)
    {
        static string[] SplitList(string raw, bool upper) => (raw ?? "")
            .Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => upper ? s.Trim().ToUpperInvariant() : s.Trim().ToLowerInvariant())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var tags = SplitList(GetField("tag"), upper: true);
        var regions = SplitList(GetField("required_regions"), upper: false);
        var cultures = SplitList(GetField("allowed_cultures"), upper: false);
        var stabBonus = ParseFloat("stability_bonus", 0.04f);
        var prestigeBonus = ParseFloat("prestige_bonus", 20f);
        var unlocksEvent = GetField("unlocks_event").Trim();

        var tagArr = new JsonArray();
        foreach (var t in tags) tagArr.Add(t);
        var regionArr = new JsonArray();
        foreach (var r in regions) regionArr.Add(r);

        var body = new JsonObject
        {
            ["name"] = $"studio.form.{id}.name",
            ["description"] = $"studio.form.{id}.desc",
            ["tag"] = string.Join(", ", tags),
            ["eligible_tags"] = tagArr,
            ["required_regions"] = regionArr,
            ["minimum_stability"] = 0.65f,
            ["gdp_cost_share"] = 0.02f,
            ["governance_gain"] = Math.Clamp(stabBonus, 0f, 1f),
            ["productivity_gain"] = 0.02f,
            ["prestige_bonus"] = prestigeBonus,
            ["stability_bonus"] = stabBonus
        };
        if (regions.Length == 0 && tags.Length > 0)
        {
            var reqTags = new JsonArray();
            foreach (var t in tags) reqTags.Add(t);
            body["required_tags"] = reqTags;
        }
        if (cultures.Length > 0)
        {
            var culArr = new JsonArray();
            foreach (var c in cultures) culArr.Add(c);
            body["eligible_cultures"] = culArr;
        }
        if (!string.IsNullOrEmpty(unlocksEvent))
            body["unlocks_event"] = unlocksEvent;
        root[id] = body;
    }

    private void WriteCountry(JsonObject root, string id)
    {
        var tag = GetField("tag").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(tag)) tag = "PRT";
        var colour = GetField("colour").Trim();
        if (string.IsNullOrWhiteSpace(colour)) colour = "#3A7CA5";
        var treasury = ParseFloat("starting_treasury", 25f);
        root[tag] = new JsonObject
        {
            ["name"] = $"studio.ctry.{id}.name",
            ["description"] = $"studio.ctry.{id}.desc",
            ["color"] = colour,
            ["colour"] = colour,
            ["government_form"] = GetField("government_form").Trim(),
            ["course"] = GetField("course").Trim(),
            ["capital_region"] = GetField("capital_region").Trim(),
            ["starting_treasury"] = treasury,
            ["treasury"] = treasury
        };
    }

    private void WriteMapPack(JsonObject root, string id)
    {
        var mapName = GetField("name").Trim();
        if (string.IsNullOrWhiteSpace(mapName)) mapName = id;
        var hydro = ParseBool("inherits_base_hydrology", true);
        root["id"] = id;
        root["name"] = mapName;
        root["description"] = GetField("description").Trim();
        root["author"] = GetField("author").Trim();
        root["cells_per_province"] = ParseInt("cells_per_province", 40);
        root["disputed_cells_per_province"] = ParseInt("disputed_cells_per_province", 36);
        root["siberia_multiplier"] = ParseFloat("siberia_multiplier", 1.35f);
        root["polar_multiplier"] = ParseFloat("polar_multiplier", 2.4f);
        root["inherit_base_hydrology"] = hydro;
        root["inherits_base_hydrology"] = hydro;
    }
}
