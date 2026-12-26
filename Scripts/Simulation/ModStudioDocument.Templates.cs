using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    private static IReadOnlyDictionary<ModStudioCategory, ModStudioTemplate> BuildTemplates()
    {
        var map = new Dictionary<ModStudioCategory, ModStudioTemplate>
        {
            [ModStudioCategory.Event] = new(
                ModStudioCategory.Event, "events", "studio.cat.event", "studio.cat.event_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "industrial_reform_debate", Required: true, HelpKey: "studio.help.id"),
                    new("title", "studio.field.title", ModStudioFieldKind.Text, "Industrial Reform Debate"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Дебаты о промышленной реформе", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Parliament debates whether to subsidize domestic manufacturing or preserve fiscal reserves."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Парламент обсуждает субсидирование отечественной промышленности и сохранение резервов.", Required: false),
                    new("max_stability", "studio.field.max_stability", ModStudioFieldKind.Float, "0.85", 0.05f, 1.0f),
                    new("weight", "studio.field.weight", ModStudioFieldKind.Float, "1.2", 0.05f, 20f),
                    new("opt1_label", "studio.field.opt1_label", ModStudioFieldKind.Text, "Back the industrial compact"),
                    new("opt1_label_ru", "studio.field.opt1_label_ru", ModStudioFieldKind.Text, "", Required: false),
                    new("opt1_consequence", "studio.field.opt1_consequence", ModStudioFieldKind.Text, "Funds subsidies via annual revenue share and lifts stability & prestige."),
                    new("opt1_consequence_ru", "studio.field.opt1_consequence_ru", ModStudioFieldKind.Text, "", Required: false),
                    new("opt1_income_share", "studio.field.opt1_income_share", ModStudioFieldKind.Float, "-0.04", -0.5f, 0.5f, Required: false, HelpKey: "studio.help.income_share"),
                    new("opt1_stability", "studio.field.opt1_stability", ModStudioFieldKind.Float, "0.025", -0.25f, 0.25f),
                    new("opt1_pp", "studio.field.opt1_pp", ModStudioFieldKind.Float, "-10", -100f, 100f),
                    new("opt1_prestige", "studio.field.opt1_prestige", ModStudioFieldKind.Float, "6", -200f, 200f, Required: false, HelpKey: "studio.help.prestige"),
                    new("opt2_label", "studio.field.opt2_label", ModStudioFieldKind.Text, "Protect emergency liquidity"),
                    new("opt2_label_ru", "studio.field.opt2_label_ru", ModStudioFieldKind.Text, "", Required: false),
                    new("opt2_consequence", "studio.field.opt2_consequence", ModStudioFieldKind.Text, "Cuts outlays relative to GDP with a slight prestige & stability penalty."),
                    new("opt2_consequence_ru", "studio.field.opt2_consequence_ru", ModStudioFieldKind.Text, "", Required: false),
                    new("opt2_gdp_share", "studio.field.opt2_gdp_share", ModStudioFieldKind.Float, "-0.002", -0.25f, 0.25f, Required: false, HelpKey: "studio.help.gdp_share"),
                    new("opt2_stability", "studio.field.opt2_stability", ModStudioFieldKind.Float, "-0.01", -0.25f, 0.25f),
                    new("opt2_prestige", "studio.field.opt2_prestige", ModStudioFieldKind.Float, "-4", -200f, 200f, Required: false, HelpKey: "studio.help.prestige")
                }, ModStudioSection.EventsAndDecisions),
            [ModStudioCategory.Decision] = new(
                ModStudioCategory.Decision, "common/decisions", "studio.cat.decision", "studio.cat.decision_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "national_grid_modernization", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "National Grid Modernization"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Модернизация энергосети", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Invest public funds into nationwide high-voltage transmission and reliability."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Инвестировать средства бюджета в магистральные линии электропередач.", Required: false),
                    new("pp_cost", "studio.field.pp_cost", ModStudioFieldKind.Number, "20", 0f, 200f),
                    new("cooldown_days", "studio.field.cooldown_days", ModStudioFieldKind.Number, "365", 7f, 3650f),
                    new("gdp_cost_share", "studio.field.gdp_cost_share", ModStudioFieldKind.Float, "0.002", 0f, 0.15f, Required: false),
                    new("min_stability", "studio.field.min_stability", ModStudioFieldKind.Float, "0.35", 0f, 1.0f),
                    new("min_prestige", "studio.field.min_prestige", ModStudioFieldKind.Float, "0", 0f, 1000f, Required: false),
                    new("effect_income_share", "studio.field.effect_income_share", ModStudioFieldKind.Float, "-0.02", -0.5f, 0.5f, Required: false, HelpKey: "studio.help.income_share"),
                    new("effect_prestige", "studio.field.effect_prestige", ModStudioFieldKind.Float, "8", -200f, 200f, Required: false, HelpKey: "studio.help.prestige"),
                    new("effect_stability", "studio.field.effect_stability", ModStudioFieldKind.Float, "0.03", -0.25f, 0.25f),
                    new("effect_war_support", "studio.field.effect_war_support", ModStudioFieldKind.Float, "0.02", -0.25f, 0.25f)
                }, ModStudioSection.EventsAndDecisions),
            [ModStudioCategory.Disease] = new(
                ModStudioCategory.Disease, "common/diseases", "studio.cat.disease", "studio.cat.disease_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "alpine_respiratory_strain", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Alpine Respiratory Strain"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Альпийский респираторный штамм", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Seasonal outbreak stressing urban clinics across northern basins."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Сезонная вспышка, создающая нагрузку на городские больницы.", Required: false),
                    new("category", "studio.field.category", ModStudioFieldKind.Choice, "respiratory", Choices: new[] { "respiratory", "vector_borne", "waterborne", "zoonotic" }),
                    new("min_abs_lat", "studio.field.min_lat", ModStudioFieldKind.Float, "15", 0f, 90f),
                    new("max_abs_lat", "studio.field.max_lat", ModStudioFieldKind.Float, "85", 0f, 90f),
                    new("annual_chance", "studio.field.annual_chance", ModStudioFieldKind.Float, "0.04", 0.001f, 0.5f),
                    new("starting_severity", "studio.field.severity", ModStudioFieldKind.Float, "32", 5f, 95f),
                    new("weekly_severity_drift", "studio.field.severity_drift", ModStudioFieldKind.Float, "3.5", -10f, 20f),
                    new("base_duration_days", "studio.field.duration_days", ModStudioFieldKind.Number, "90", 14f, 730f),
                    new("cooldown_days", "studio.field.cooldown_days", ModStudioFieldKind.Number, "365", 30f, 2000f),
                    new("spread_rate", "studio.field.spread_rate", ModStudioFieldKind.Float, "0.30", 0f, 1.0f),
                    new("mortality_annual_at_max", "studio.field.mortality", ModStudioFieldKind.Float, "0.004", 0f, 0.05f),
                    new("economy_cost_gdp_share", "studio.field.gdp_cost_share", ModStudioFieldKind.Float, "0.006", 0f, 0.1f)
                }, ModStudioSection.EventsAndDecisions),
            [ModStudioCategory.Disaster] = new(
                ModStudioCategory.Disaster, "common/disasters", "studio.cat.disaster", "studio.cat.disaster_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "monsoon_basin_flood", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Monsoon Basin Flood"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Муссонное наводнение", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Extreme seasonal rainfall inundates river corridors and rail depots."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Экстремальные ливни затапливают речные долины и узлы снабжения.", Required: false),
                    new("category", "studio.field.category", ModStudioFieldKind.Choice, "hydrological", Choices: new[] { "geological", "meteorological", "hydrological", "climatological" }),
                    new("min_abs_lat", "studio.field.min_lat", ModStudioFieldKind.Float, "0", 0f, 90f),
                    new("max_abs_lat", "studio.field.max_lat", ModStudioFieldKind.Float, "55", 0f, 90f),
                    new("requires_coastal", "studio.field.requires_coastal", ModStudioFieldKind.Bool, "false"),
                    new("annual_chance", "studio.field.annual_chance", ModStudioFieldKind.Float, "0.035", 0.001f, 0.5f),
                    new("starting_severity", "studio.field.severity", ModStudioFieldKind.Float, "54", 10f, 95f),
                    new("weekly_recovery_rate", "studio.field.recovery_rate", ModStudioFieldKind.Float, "5.5", 0.5f, 25f),
                    new("base_duration_days", "studio.field.duration_days", ModStudioFieldKind.Number, "56", 7f, 365f),
                    new("cooldown_days", "studio.field.cooldown_days", ModStudioFieldKind.Number, "300", 30f, 2000f),
                    new("instant_damage", "studio.field.instant_damage", ModStudioFieldKind.Float, "0.14", 0f, 0.6f),
                    new("economy_cost_gdp_share", "studio.field.gdp_cost_share", ModStudioFieldKind.Float, "0.008", 0f, 0.1f)
                }, ModStudioSection.EventsAndDecisions),
            [ModStudioCategory.Technology] = new(
                ModStudioCategory.Technology, "common/technologies", "studio.cat.tech", "studio.cat.tech_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "modular_grid_storage", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Modular Grid Storage"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Модульные накопители энергии", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Utility-scale battery buffers steady industrial output during peak demand."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Промышленные накопители сглаживают пиковые нагрузки на энергосистему.", Required: false),
                    new("category", "studio.field.category", ModStudioFieldKind.Choice, "industry", Choices: ValidTechCategories),
                    new("cost", "studio.field.tech_cost", ModStudioFieldKind.Number, "160", 20f, 5000f),
                    new("requires", "studio.field.requires", ModStudioFieldKind.Text, "", Required: false, HelpKey: "studio.help.comma_list"),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "output", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.04", -0.5f, 1.0f)
                }, ModStudioSection.EconomyAndTech),
            [ModStudioCategory.Building] = new(
                ModStudioCategory.Building, "common/buildings", "studio.cat.building", "studio.cat.building_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "synthetic_fertiliser_plant", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Synthetic Fertiliser Plant"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Завод синтетических удобрений", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Produces agricultural fertiliser and industrial chemicals to stabilise crop yields."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Производит минеральные удобрения и реагенты для стабильного урожая.", Required: false),
                    new("cost", "studio.field.building_cost", ModStudioFieldKind.Float, "2.20", 0.05f, 100f),
                    new("days", "studio.field.duration_days", ModStudioFieldKind.Number, "240", 7f, 1825f),
                    new("capacity_gain", "studio.field.capacity_gain", ModStudioFieldKind.Float, "0.12", 0f, 5f),
                    new("jobs", "studio.field.jobs", ModStudioFieldKind.Float, "0.45", 0f, 10f),
                    new("needs_water", "studio.field.needs_water", ModStudioFieldKind.Bool, "false")
                }, ModStudioSection.EconomyAndTech),
            [ModStudioCategory.Modifier] = new(
                ModStudioCategory.Modifier, "common/modifiers", "studio.cat.modifier", "studio.cat.modifier_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "strategic_industrial_surge", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Strategic Industrial Surge"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Стратегический промышленный рывок", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Coordinated state procurement lifts factory productivity."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Координированные госзаказы повышают выпуск заводов.", Required: false),
                    new("days", "studio.field.duration_days", ModStudioFieldKind.Number, "365", 7f, 3650f),
                    new("positive", "studio.field.positive", ModStudioFieldKind.Bool, "true"),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "output", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.08", -1.0f, 2.0f)
                }, ModStudioSection.EconomyAndTech),
            [ModStudioCategory.UnitType] = new(
                ModStudioCategory.UnitType, "common/units", "studio.cat.unit", "studio.cat.unit_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "mountain_brigade", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Mountain Brigade"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Горнострелковая бригада", Required: false),
                    new("counter_symbol", "studio.field.counter_symbol", ModStudioFieldKind.Choice, "infantry", Choices: ValidUnitSymbols),
                    new("attack", "studio.field.attack", ModStudioFieldKind.Float, "1.05", 0.1f, 20f),
                    new("soft_attack", "studio.field.soft_attack", ModStudioFieldKind.Float, "1.10", 0f, 20f),
                    new("hard_attack", "studio.field.hard_attack", ModStudioFieldKind.Float, "0.35", 0f, 20f),
                    new("defense", "studio.field.defense", ModStudioFieldKind.Float, "1.25", 0.1f, 20f),
                    new("breakthrough", "studio.field.breakthrough", ModStudioFieldKind.Float, "0.75", 0.05f, 20f),
                    new("organisation", "studio.field.organisation", ModStudioFieldKind.Float, "1.02", 0.1f, 10f),
                    new("speed", "studio.field.speed", ModStudioFieldKind.Float, "0.95", 0.1f, 10f),
                    new("combat_width", "studio.field.combat_width", ModStudioFieldKind.Float, "18", 1f, 100f),
                    new("supply_use", "studio.field.supply_use", ModStudioFieldKind.Float, "0.90", 0.1f, 20f),
                    new("recruitment_cost", "studio.field.recruitment_cost", ModStudioFieldKind.Float, "1.15", 0.05f, 50f),
                    new("training_days", "studio.field.training_days", ModStudioFieldKind.Number, "55", 7f, 730f)
                }, ModStudioSection.MilitaryAndProjects),
            [ModStudioCategory.StrategicDoctrine] = new(
                ModStudioCategory.StrategicDoctrine, "common/strategic_doctrines", "studio.cat.doctrine", "studio.cat.doctrine_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "adaptive_theater_command", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Adaptive Theater Command"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Адаптивное командование ТВД", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Delegates tactical initiative to joint regional staffs."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Делегирует тактическую инициативу объединённым штабам.", Required: false),
                    new("political_cost", "studio.field.pp_cost", ModStudioFieldKind.Float, "40", 0f, 300f),
                    new("training_slots", "studio.field.training_slots", ModStudioFieldKind.Float, "1.0", 0.25f, 4.0f),
                    new("drill_experience", "studio.field.drill_xp", ModStudioFieldKind.Float, "1.15", 0.25f, 4.0f),
                    new("battle_experience", "studio.field.battle_xp", ModStudioFieldKind.Float, "1.10", 0.25f, 4.0f),
                    new("air_experience", "studio.field.air_xp", ModStudioFieldKind.Float, "1.0", 0.25f, 4.0f),
                    new("naval_experience", "studio.field.naval_xp", ModStudioFieldKind.Float, "1.0", 0.25f, 4.0f),
                    new("tactical_bias", "studio.field.tactical_bias", ModStudioFieldKind.Text, "mission_command", Required: false),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "army_attack", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.08", -0.5f, 0.5f)
                }, ModStudioSection.MilitaryAndProjects),
            [ModStudioCategory.GrandProject] = new(
                ModStudioCategory.GrandProject, "common/grand_projects", "studio.cat.grand_project", "studio.cat.grand_project_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "transregional_energy_corridor", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Transregional Energy Corridor"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Межрегиональный энергокоридор", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Constructs HVDC interconnectors and pumped-storage reservoirs linking industrial provinces."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Строит магистральные ЛЭП и ГАЭС, связывающие промышленные провинции.", Required: false),
                    new("category", "studio.field.category", ModStudioFieldKind.Choice, "energy", Choices: ValidGrandProjectCategories),
                    new("stage_1_days", "studio.field.stage1_days", ModStudioFieldKind.Number, "90", 7f, 1825f),
                    new("stage_2_days", "studio.field.stage2_days", ModStudioFieldKind.Number, "150", 7f, 1825f),
                    new("stage_3_days", "studio.field.stage3_days", ModStudioFieldKind.Number, "90", 7f, 1825f),
                    new("base_cost_billions", "studio.field.base_cost_billions", ModStudioFieldKind.Float, "1.5", 0.05f, 500f),
                    new("gdp_cost_share", "studio.field.gdp_cost_share", ModStudioFieldKind.Float, "0.0025", 0f, 0.25f),
                    new("political_cost", "studio.field.pp_cost", ModStudioFieldKind.Float, "15", 0f, 500f),
                    new("key_good", "studio.field.key_good", ModStudioFieldKind.Choice, "IndustrialMaterials", Choices: ValidGrandProjectGoods),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "output", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.06", -0.5f, 0.5f)
                }, ModStudioSection.MilitaryAndProjects),
            [ModStudioCategory.Ideology] = new(
                ModStudioCategory.Ideology, "common/ideologies", "studio.cat.ideology", "studio.cat.ideology_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "technocratic_pragmatism", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Technocratic Pragmatism"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Технократический прагматизм", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Emphasises engineering capacity, administrative metrics, and long-horizon public investment."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Делает ставку на инженерный потенциал, измеримую эффективность и долгосрочные инвестиции.", Required: false),
                    new("colour", "studio.field.colour", ModStudioFieldKind.Text, "#4B9CD3"),
                    new("order", "studio.field.order", ModStudioFieldKind.Number, "95", 1f, 1000f),
                    new("economic", "studio.field.economic", ModStudioFieldKind.Float, "0.15", -1f, 1f),
                    new("authority", "studio.field.authority", ModStudioFieldKind.Float, "0.20", -1f, 1f),
                    new("militia", "studio.field.militia", ModStudioFieldKind.Float, "0.95", 0.1f, 5f),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "research_speed", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.06", -0.5f, 0.5f)
                }, ModStudioSection.PoliticsAndBalance),
            [ModStudioCategory.PolicyLaw] = new(
                ModStudioCategory.PolicyLaw, "common/laws", "studio.cat.policy", "studio.cat.policy_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "fiscal_innovation_compact", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Innovation Compact"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Инновационный пакт", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Directs state procurement toward frontier manufacturing and applied labs."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Направляет госзаказ в передовые производства и прикладные лаборатории.", Required: false),
                    new("category", "studio.field.category", ModStudioFieldKind.Choice, "Industrial policy", Choices: ValidPolicyCategories),
                    new("scope", "studio.field.scope", ModStudioFieldKind.Choice, "nation", Choices: ValidPolicyScopes),
                    new("cost_share", "studio.field.cost_share", ModStudioFieldKind.Float, "0.002", 0f, 0.01f),
                    new("cooldown_days", "studio.field.cooldown_days", ModStudioFieldKind.Number, "180", 7f, 3650f),
                    new("duration_days", "studio.field.duration_days", ModStudioFieldKind.Number, "730", 28f, 3650f),
                    new("foreign_trust", "studio.field.foreign_trust", ModStudioFieldKind.Float, "0", -0.3f, 0.3f, Required: false),
                    new("requires_war", "studio.field.requires_war", ModStudioFieldKind.Bool, "false"),
                    new("modifier_key", "studio.field.modifier_key", ModStudioFieldKind.Choice, "output", Choices: ValidModifierKeys),
                    new("modifier_value", "studio.field.modifier_value", ModStudioFieldKind.Float, "0.05", -0.5f, 0.5f)
                }, ModStudioSection.PoliticsAndBalance),
            [ModStudioCategory.DefinesOverride] = new(
                ModStudioCategory.DefinesOverride, "common/defines", "studio.cat.defines", "studio.cat.defines_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "custom_balance_rules", HelpKey: "studio.help.id"),
                    new("title", "studio.field.title", ModStudioFieldKind.Text, "Custom Balance Rules"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Пользовательские правила баланса", Required: false),
                    new("max_monthly_growth", "studio.field.max_monthly_growth", ModStudioFieldKind.Float, "0.006", 0.0005f, 0.05f),
                    new("gdp_convergence_rate", "studio.field.gdp_convergence_rate", ModStudioFieldKind.Float, "0.10", 0f, 0.5f),
                    new("shortage_annual_growth_penalty", "studio.field.shortage_growth_penalty", ModStudioFieldKind.Float, "0.08", 0f, 0.5f),
                    new("default_tax_rate", "studio.field.default_tax_rate", ModStudioFieldKind.Float, "0.21", 0.02f, 0.75f),
                    new("ai_maximum_tax_rate", "studio.field.ai_max_tax_rate", ModStudioFieldKind.Float, "0.46", 0.10f, 0.85f),
                    new("notoriety_per_unjustified_war", "studio.field.notoriety_unjustified_war", ModStudioFieldKind.Float, "18", 0f, 100f),
                    new("ai_notoriety_caution", "studio.field.ai_notoriety_caution", ModStudioFieldKind.Float, "1.30", 0.1f, 5f),
                    new("peace_weariness_after_days", "studio.field.peace_weariness_days", ModStudioFieldKind.Number, "450", 30f, 3650f),
                    new("peace_weariness_per_year", "studio.field.peace_weariness_per_year", ModStudioFieldKind.Float, "15", 0f, 100f),
                    new("ai_war_weariness_caution", "studio.field.ai_war_weariness_caution", ModStudioFieldKind.Float, "1.60", 0.1f, 5f),
                    new("ai_aggression", "studio.field.ai_aggression", ModStudioFieldKind.Float, "1.0", 0.1f, 4f),
                    new("ai_war_chance", "studio.field.ai_war_chance", ModStudioFieldKind.Float, "0.08", 0f, 1f),
                    new("mainland_reclamation_enabled", "studio.field.mainland_reclamation_enabled", ModStudioFieldKind.Bool, "true"),
                    new("ai_mainland_return_chance", "studio.field.ai_mainland_return_chance", ModStudioFieldKind.Float, "0.12", 0f, 1f),
                    new("prestige_enabled", "studio.field.prestige_enabled", ModStudioFieldKind.Bool, "true"),
                    new("prestige_weekly_drift_rate", "studio.field.prestige_weekly_drift_rate", ModStudioFieldKind.Float, "0.015", 0f, 0.25f)
                }, ModStudioSection.PoliticsAndBalance),
            [ModStudioCategory.Localization] = new(
                ModStudioCategory.Localization, "localization/english", "studio.cat.localization", "studio.cat.localization_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "custom_strings", HelpKey: "studio.help.id"),
                    new("loc_key", "studio.field.loc_key", ModStudioFieldKind.Text, "my_mod.greeting"),
                    new("en_value", "studio.field.en_value", ModStudioFieldKind.Text, "Welcome to my custom scenario!"),
                    new("ru_value", "studio.field.ru_value", ModStudioFieldKind.Text, "Добро пожаловать в мой сценарий!", Required: false)
                }, ModStudioSection.PoliticsAndBalance),
            [ModStudioCategory.FormableNation] = new(
                ModStudioCategory.FormableNation, "common/formable_nations", "studio.cat.formable", "studio.cat.formable_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "north_sea_commonwealth", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "North Sea Commonwealth"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Содружество Северного моря", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Unite the maritime littoral states of Northern Europe under one federation."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Объедините морские государства Северной Европы в единую федерацию.", Required: false),
                    new("tag", "studio.field.tag", ModStudioFieldKind.Text, "NOR, SWE", HelpKey: "studio.help.tag_list"),
                    new("required_regions", "studio.field.required_regions", ModStudioFieldKind.Text, "no_osl, se_sto", HelpKey: "studio.help.regions_list"),
                    new("allowed_cultures", "studio.field.allowed_cultures", ModStudioFieldKind.Text, "norwegian, swedish", Required: false, HelpKey: "studio.help.cultures_list"),
                    new("prestige_bonus", "studio.field.prestige_bonus", ModStudioFieldKind.Float, "25", 0f, 500f),
                    new("stability_bonus", "studio.field.stability_bonus", ModStudioFieldKind.Float, "0.04", 0f, 1f),
                    new("unlocks_event", "studio.field.unlocks_event", ModStudioFieldKind.Text, "", Required: false)
                }, ModStudioSection.FormableAndWorld),
            [ModStudioCategory.Country] = new(
                ModStudioCategory.Country, "common/countries", "studio.cat.country", "studio.cat.country_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "custom_portugal", HelpKey: "studio.help.id"),
                    new("tag", "studio.field.tag", ModStudioFieldKind.Text, "PRT", HelpKey: "studio.help.tag_list"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Portugal"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Португалия", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Atlantic maritime republic with modernized industrial corridors."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Атлантическая морская республика с обновлённой промышленностью.", Required: false),
                    new("colour", "studio.field.colour", ModStudioFieldKind.Text, "#2E7D4F"),
                    new("government_form", "studio.field.government_form", ModStudioFieldKind.Choice, "parliamentary_republic",
                        Choices: GovernmentCatalog.All.Select(g => g.Id).ToArray()),
                    new("course", "studio.field.course", ModStudioFieldKind.Choice, "institutional_continuity",
                        Choices: NationalCourseCatalog.All.Select(c => c.Id).ToArray()),
                    new("capital_region", "studio.field.capital_region", ModStudioFieldKind.Text, "pt_lis", Required: false),
                    new("starting_treasury", "studio.field.starting_treasury", ModStudioFieldKind.Float, "25", -1000f, 100000f)
                }, ModStudioSection.FormableAndWorld),
            [ModStudioCategory.MapPack] = new(
                ModStudioCategory.MapPack, "maps", "studio.cat.map_pack", "studio.cat.map_pack_desc",
                new ModStudioField[]
                {
                    new("id", "studio.field.id", ModStudioFieldKind.Id, "archipelago_theater", HelpKey: "studio.help.id"),
                    new("name", "studio.field.title", ModStudioFieldKind.Text, "Archipelago Theater"),
                    new("title_ru", "studio.field.title_ru", ModStudioFieldKind.Text, "Театр архипелага", Required: false),
                    new("description", "studio.field.description", ModStudioFieldKind.Text, "Compact maritime theater tuned for naval logistics and island landings."),
                    new("description_ru", "studio.field.description_ru", ModStudioFieldKind.Text, "Компактный морской театр для флотской логистики и десантных операций.", Required: false),
                    new("cells_per_province", "studio.field.cells_per_province", ModStudioFieldKind.Number, "36", 12f, 10000f),
                    new("disputed_cells_per_province", "studio.field.disputed_cells_per_province", ModStudioFieldKind.Number, "30", 12f, 10000f),
                    new("siberia_multiplier", "studio.field.siberia_multiplier", ModStudioFieldKind.Float, "1.25", 0.25f, 16f),
                    new("polar_multiplier", "studio.field.polar_multiplier", ModStudioFieldKind.Float, "2.0", 0.25f, 16f),
                    new("inherits_base_hydrology", "studio.field.inherits_base_hydrology", ModStudioFieldKind.Bool, "true"),
                    new("author", "studio.field.author", ModStudioFieldKind.Text, "Deal or Force Mod Studio", Required: false)
                }, ModStudioSection.FormableAndWorld)
        };
        return map;
    }

    private static IReadOnlyDictionary<ModStudioCategory, IReadOnlyList<ModStudioPreset>> BuildPresets()
    {
        return new Dictionary<ModStudioCategory, IReadOnlyList<ModStudioPreset>>
        {
            [ModStudioCategory.Event] = new ModStudioPreset[]
            {
                new("ev_reform", "studio.preset.ev_reform", new Dictionary<string, string>
                {
                    ["opt1_income_share"] = "-0.04", ["opt1_stability"] = "0.025", ["opt1_pp"] = "-10", ["opt1_prestige"] = "6",
                    ["opt2_gdp_share"] = "-0.002", ["opt2_stability"] = "-0.01", ["opt2_prestige"] = "-4"
                }),
                new("ev_crisis", "studio.preset.ev_crisis", new Dictionary<string, string>
                {
                    ["opt1_income_share"] = "-0.08", ["opt1_stability"] = "0.04", ["opt1_pp"] = "-25", ["opt1_prestige"] = "12",
                    ["opt2_gdp_share"] = "-0.005", ["opt2_stability"] = "-0.03", ["opt2_prestige"] = "-10"
                })
            },
            [ModStudioCategory.Decision] = new ModStudioPreset[]
            {
                new("dec_stimulus", "studio.preset.dec_stimulus", new Dictionary<string, string>
                {
                    ["pp_cost"] = "20", ["cooldown_days"] = "365", ["gdp_cost_share"] = "0.004", ["min_prestige"] = "0",
                    ["effect_income_share"] = "0", ["effect_prestige"] = "6", ["effect_stability"] = "0.03", ["effect_war_support"] = "0.01"
                }),
                new("dec_austerity", "studio.preset.dec_austerity", new Dictionary<string, string>
                {
                    ["pp_cost"] = "15", ["cooldown_days"] = "180", ["gdp_cost_share"] = "0", ["min_prestige"] = "150",
                    ["effect_income_share"] = "0.05", ["effect_prestige"] = "-6", ["effect_stability"] = "-0.02", ["effect_war_support"] = "0"
                })
            },
            [ModStudioCategory.Building] = new ModStudioPreset[]
            {
                new("bld_factory", "studio.preset.bld_factory", new Dictionary<string, string>
                {
                    ["cost"] = "2.20", ["days"] = "240", ["capacity_gain"] = "0.12", ["jobs"] = "0.50", ["needs_water"] = "false"
                }),
                new("bld_port", "studio.preset.bld_port", new Dictionary<string, string>
                {
                    ["cost"] = "2.60", ["days"] = "260", ["capacity_gain"] = "0.20", ["jobs"] = "0.28", ["needs_water"] = "true"
                })
            },
            [ModStudioCategory.UnitType] = new ModStudioPreset[]
            {
                new("unit_mountain", "studio.preset.unit_mountain", new Dictionary<string, string>
                {
                    ["counter_symbol"] = "infantry", ["attack"] = "1.05", ["defense"] = "1.25", ["speed"] = "0.95", ["supply_use"] = "0.90"
                }),
                new("unit_armor", "studio.preset.unit_armor", new Dictionary<string, string>
                {
                    ["counter_symbol"] = "armor", ["attack"] = "1.65", ["defense"] = "1.10", ["speed"] = "1.22", ["supply_use"] = "1.65"
                })
            },
            [ModStudioCategory.DefinesOverride] = new ModStudioPreset[]
            {
                new("def_vanilla", "studio.preset.def_vanilla", new Dictionary<string, string>
                {
                    ["max_monthly_growth"] = "0.006", ["default_tax_rate"] = "0.21", ["ai_aggression"] = "1.0", ["ai_war_chance"] = "0.08",
                    ["peace_weariness_after_days"] = "450", ["mainland_reclamation_enabled"] = "true", ["prestige_enabled"] = "true", ["prestige_weekly_drift_rate"] = "0.015"
                }),
                new("def_fast", "studio.preset.def_fast", new Dictionary<string, string>
                {
                    ["max_monthly_growth"] = "0.012", ["default_tax_rate"] = "0.24", ["ai_aggression"] = "1.6", ["ai_war_chance"] = "0.16",
                    ["peace_weariness_after_days"] = "300", ["mainland_reclamation_enabled"] = "true", ["prestige_enabled"] = "true", ["prestige_weekly_drift_rate"] = "0.030"
                }),
                new("def_hardcore", "studio.preset.def_hardcore", new Dictionary<string, string>
                {
                    ["max_monthly_growth"] = "0.004", ["default_tax_rate"] = "0.18", ["ai_aggression"] = "1.3", ["ai_war_chance"] = "0.11",
                    ["peace_weariness_after_days"] = "720", ["mainland_reclamation_enabled"] = "true", ["prestige_enabled"] = "true", ["prestige_weekly_drift_rate"] = "0.010"
                })
            },
            [ModStudioCategory.FormableNation] = new ModStudioPreset[]
            {
                new("form_union", "studio.preset.form_union", new Dictionary<string, string>
                {
                    ["tag"] = "BEL, NLD, LUX", ["required_regions"] = "be_bru, nl_nh", ["allowed_cultures"] = "dutch, walloon",
                    ["prestige_bonus"] = "30", ["stability_bonus"] = "0.04"
                }),
                new("form_empire", "studio.preset.form_empire", new Dictionary<string, string>
                {
                    ["tag"] = "NOR, SWE, DNK", ["required_regions"] = "no_osl, se_sto, dk_cph", ["allowed_cultures"] = "norwegian, swedish, danish",
                    ["prestige_bonus"] = "45", ["stability_bonus"] = "0.05"
                })
            },
            [ModStudioCategory.Country] = new ModStudioPreset[]
            {
                new("ctry_republic", "studio.preset.ctry_republic", new Dictionary<string, string>
                {
                    ["tag"] = "PRT", ["colour"] = "#2E7D4F", ["government_form"] = "parliamentary_republic",
                    ["course"] = "commercial_openness", ["capital_region"] = "pt_lis", ["starting_treasury"] = "35"
                }),
                new("ctry_autocracy", "studio.preset.ctry_autocracy", new Dictionary<string, string>
                {
                    ["tag"] = "PRT", ["colour"] = "#8C3B2B", ["government_form"] = "presidential_republic",
                    ["course"] = "strategic_autonomy", ["capital_region"] = "pt_lis", ["starting_treasury"] = "45"
                })
            },
            [ModStudioCategory.MapPack] = new ModStudioPreset[]
            {
                new("map_dense", "studio.preset.map_dense", new Dictionary<string, string>
                {
                    ["cells_per_province"] = "22", ["disputed_cells_per_province"] = "18",
                    ["siberia_multiplier"] = "1.1", ["polar_multiplier"] = "1.6", ["inherits_base_hydrology"] = "true"
                }),
                new("map_archipelago", "studio.preset.map_archipelago", new Dictionary<string, string>
                {
                    ["cells_per_province"] = "42", ["disputed_cells_per_province"] = "36",
                    ["siberia_multiplier"] = "1.4", ["polar_multiplier"] = "2.5", ["inherits_base_hydrology"] = "true"
                })
            }
        };
    }
}
