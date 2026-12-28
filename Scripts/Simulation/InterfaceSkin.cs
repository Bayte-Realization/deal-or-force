using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Every colour and measurement the interface draws with, as named tokens in one table,
/// loaded the layered way all content is: base game first, then each enabled mod in load
/// order, later wins.
///
/// This is the first half of the `gui/` folder Paradox titles ship. It does not yet let a
/// mod move a panel or add a screen - the layout is still built in code - but it does mean
/// no colour in the game is compiled in any more. A mod that wants a parchment interface
/// instead of a dark one drops `interface/skin.json` into its own root and overrides the
/// eight text tokens; it does not fork twenty-one UI files.
///
/// Tokens are named by role, not by appearance: `text.caption`, not `text.grey`. That is
/// what makes an override coherent - a modder retinting `text.caption` moves every
/// section heading at once, because the base game had already agreed with itself about
/// what a section heading is.
///
/// Every token has a compiled-in default, so a missing or malformed file costs the offending
/// keys and nothing else - the interface still draws.
/// </summary>
public static class InterfaceSkin
{
    private static readonly Dictionary<string, string> Colours = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, float> Metrics = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised whenever the table is rebuilt, so cached brushes can be dropped.</summary>
    public static event Action Changed;

    static InterfaceSkin() => ResetCatalog();

    // A whole base reload plus all mod layers form one visible skin. In particular,
    // a control must never rebuild its theme from a half-loaded colour table.
    private static int _deferDepth;
    private static bool _pendingChange;

    public static IDisposable DeferChanges() => new ChangeBatch();

    private sealed class ChangeBatch : IDisposable
    {
        private bool _disposed;

        public ChangeBatch() => _deferDepth++;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (--_deferDepth == 0 && _pendingChange) Publish();
        }
    }

    private static void Publish()
    {
        _pendingChange = _deferDepth > 0;
        if (!_pendingChange) Changed?.Invoke();
    }

    /// <summary>
    /// The palette the game ships with. Deliberately small: five steps of text, one accent,
    /// one set of button states, five semantic colours and the map-mode ramps. Anything the
    /// interface needs that is not in here is a token that has not been named yet.
    /// </summary>
    private static readonly (string Key, string Value)[] DefaultColours =
    {
        // Text - a five-step ramp from the brightest figure to the faintest footnote,
        // plus the gold that marks a heading and the caption grey above a control.
        ("text.accent",         "#D8B774"),
        ("text.accent_dim",     "#A68950"),
        ("icon.commodity",      "#d8cfb8"),
        ("text.bright",         "#FBF8F1"),
        ("text.body",           "#F2EFE6"),
        ("text.body_soft",      "#D6CFC2"),
        ("text.muted",          "#BDB7AA"),
        ("text.hint",           "#A29C90"),
        ("text.faint",          "#958F84"),
        ("text.caption",        "#AFA99C"),

        // Semantic - reserved for meaning, never for decoration. Anything drawn in
        // state.negative is genuinely bad news for the player.
        ("state.positive",      "#52B87A"),
        ("state.negative",      "#CE555A"),
        ("support.air",         "#75bdff"),
        ("support.drone",       "#61e6cc"),
        ("support.air_defence", "#ff756b"),
        ("support.artillery",   "#ffc75c"),
        ("support.standby",     "#c4deeb"),
        ("support.displaced",   "#c25957"),
        ("support.ready",       "#ccefce"),
        ("support.depleted",    "#ffd987"),
        ("support.critical",    "#ff8f85"),

        // The production page's own palette: the card its lines sit on, the two economies
        // the war-industry slider moves between, and the states a factory cell can be in.
        // Mirrors game/gui/28_production_units.json, which ships the same values.
        ("production.card",           "#1E1D1B"),
        ("production.border",         "#46423D"),
        ("production.inset",          "#11100F"),
        ("production.empty_border",  "#4E4A44"),
        ("production.empty_icon",    "#3A3733"),
        ("production.blocked",        "#252320"),
        ("production.civilian",       "#a5c588"),
        ("production.civilian_fill",  "#293b2f"),
        ("production.military",       "#dac082"),
        ("production.military_fill",  "#443b26"),
        ("production.hover",          "#2E2C29"),
        ("production.focus",          "#f5dfa2"),
        ("state.warning",       "#E2AA52"),
        ("state.info",          "#76C7E6"),
        // Deliberately not the soft salmon (#ef8c62) this used to be. On the ten-pixel tension
        // ramp a salmon step sat one shade from state.negative and the two read as the same bar,
        // so "armed clashes" and "at war" were told apart by nothing. The shipped data was moved
        // to a violet for that reason and this default was left behind, which meant a mod that
        // ships no skin of its own - or anything reading the compiled palette - still got the
        // colour the fix existed to remove. SimBench holds the two together; it was failing.
        ("state.critical",      "#B578DF"),

        // Surfaces
        ("surface.background",  "#0B0C0E"),
        ("surface.panel_tint",  "#F2EFE6fa"),
        ("surface.overlay",     "#141519"),
        ("surface.inset",       "#101114"),
        ("surface.line",        "#40434C"),
        ("surface.line_faint",  "#2D3038"),
        // Named by screens written after this list, and missing from it. An unknown token comes
        // back magenta on purpose, but on a panel *ground* that is not a wrong pixel: the whole
        // full-screen workspace is filled with it, which is how the budget and the state-affairs
        // rooms came back with a pink edge nobody asked for. `surface.base` is the ground of those
        // workspaces, `surface.raised` a card lifted off it, and `surface.panel` the neutral fill
        // the territory preview asks for. A ground that is still misspelt is now caught by
        // AtlasSurfaceSkin.Attach rather than shown.
        ("surface.base",        "#18191D"),
        ("surface.raised",      "#262930"),
        ("surface.panel",       "#202228"),
        ("brand.paper",         "#ECEAE4"),

        // Buttons
        ("button.text",             "#F2EFE6"),
        ("button.text_hover",       "#FBF8F1"),
        ("button.text_pressed",     "#F2EFE6"),
        ("button.text_disabled",    "#6B6861"),
        ("button.fill",             "#23252C"),
        ("button.fill_hover",       "#30333C"),
        ("button.fill_pressed",     "#121317"),
        ("button.fill_disabled",    "#17181C"),
        ("button.border",           "#40434C"),
        ("button.border_hover",     "#A68950"),
        ("button.border_pressed",   "#F2EFE6"),
        ("button.border_disabled",  "#292B32"),
        ("button.primary_fill",         "#2B271F"),
        ("button.primary_fill_hover",   "#3A3427"),
        ("button.primary_fill_pressed", "#181510"),
        ("button.primary_border",       "#D8B774"),

        // Map modes. A total conversion repainting the political map does it here.
        // The light edge of everything that stands on the map: unit counters, fleet chips, the
        // building badge. It was six separate brass literals in the drawing code, which is why a
        // reskin could change every panel and the map still wore gold trim.
        ("map.counter_rim",     "#D6D3CC"),
        ("map.player",          "#4fb477"),
        ("map.at_war",          "#c94f55"),
        ("map.allied",          "#5fb3a6"),
        ("map.friendly",        "#6fb08f"),
        ("map.rival",           "#c77943"),
        ("map.neutral",         "#55534F"),
        ("map.war_self",        "#d3b34e"),
        ("map.war_attacker",    "#b85443"),
        ("map.war_defender",    "#5b82ad"),
        ("map.war_bystander",   "#75716C"),
        ("map.value_low",       "#222120"),
        ("map.value_mid",       "#6f8d6b"),
        ("map.value_high",      "#d9a24c"),
        ("map.terrain_low",     "#33312E"),
        ("map.terrain_mid",     "#5c7a62"),
        ("map.terrain_high",    "#C8C3BA"),
        ("map.city_building",   "#394345"),
        ("map.city_roof",       "#808477"),
        // The lines of the political map, one ink a rank (MapBorderStyle). Mirrors
        // game/gui/77_map_borders.json, which ships the same values and documents them.
        ("map.border_country",        "#1c2230"),
        ("map.border_region",         "#000000"),
        ("map.border_province",       "#424d55"),
        ("map.border_province_halo",  "#e5e7e3"),
        ("map.border_occupation",     "#f6f1db"),
        ("map.border_occupation_key", "#3c4850"),

        // game/gui/94_placement_queues.json
        ("map.placement_plate",    "#142332"),
        ("map.placement_ink",      "#fff6df"),
        ("map.placement_build",    "#ffc46a"),
        ("map.placement_recruit",  "#74dfdd"),
        ("map.placement_wait",     "#d5dfeb"),
        ("map.placement_track",    "#405463"),
        ("map.placement_shadow",   "#08111b"),
        // The atlas look's colour roles (MapLook). Mirrors game/gui/78_map_look.json, which
        // ships the same values and says what each one is for.
        ("map.look_paper",      "#eceae4"),
        ("map.look_shade",      "#4d5463"),
        ("map.look_lamp",       "#faf9f6"),
        ("map.look_sea_deep",   "#18323f"),
        ("map.look_sea_mid",    "#234b58"),
        ("map.look_sea_shelf",  "#3d6b70"),
        ("map.look_sea_coast",  "#6a9690"),
        ("map.look_sea_chart",  "#2a4450"),
        ("map.look_foam",       "#f2f1ee"),
        ("map.look_coast_ink",  "#2e4048"),
        ("map.look_unowned",    "#dfddd6"),
        ("map.look_label_fill", "#f5f6f8"),
        ("map.look_label_outline", "#111318"),
        ("map.look_capital_fill", "#f8f9fb"),
        ("map.look_region_fill", "#eceef2"),
        ("map.look_river_fill", "#b4d6e4"),
        ("map.look_river_outline", "#0f1c26"),
        ("resources.none",      "#1c2b35"),
        ("resources.low",       "#304951"),
        ("resources.mid",       "#548677"),
        ("resources.high",      "#d6bd65"),

        // The campaign shell - the frame the screen sits in and the striped rows inside it.
        // These were named in game/gui/20_campaign_structure.json and never added here, so
        // every one of them counted as a mod override of a default that did not exist. A
        // token the shipped data defines and the defaults do not is also a token a modder
        // copying the defaults never sees.
        //
        // shell.space is what the globe hangs against when a skin supplies no sky of its
        // own, which is why it is a shade deeper than globe.space rather than equal to it.
        ("shell.background",    "#18191D"),
        ("shell.border",        "#40434C"),
        ("shell.outliner_border", "#D8CEBC"),
        ("shell.row",           "#1B1D22"),
        ("shell.row_alternate", "#22252C"),
        ("shell.space",         "#060709"),

        // game/interface/90_shell.json
        ("shell.paper",                "#F2EFE6"),
        ("shell.paper_muted",          "#D6CFC2"),
        ("shell.paper_faint",          "#A29C90"),
        ("shell.paper_ghost",          "#6B6861"),
        ("shell.icon",                 "#F2EFE6"),
        ("shell.plate_top",            "#23252C"),
        ("shell.plate_bottom",         "#181A1F"),
        ("shell.plate_hover",          "#2E313A"),
        ("shell.body_top",             "#1E2025"),
        ("shell.body_bottom",          "#15171B"),
        ("shell.well",                 "#0D0E11"),
        ("shell.well_top",             "#0E0F12"),
        ("shell.well_bottom",          "#15171C"),
        ("shell.brass_hi",             "#D8B774"),
        ("shell.brass",                "#A68950"),
        ("shell.brass_dim",            "#6E5B36"),
        ("shell.brass_cta",            "#C9A45D"),
        ("shell.brass_shadow",         "#433824"),
        ("shell.engrave",              "#3B3E47"),
        ("shell.rule",                 "#33363E"),
        ("shell.sep_dark",             "#07080A"),
        ("shell.sep_light",            "#31343C"),
        ("shell.ruled_stroke",         "#7E7B74"),
        ("shell.ruled_ink",            "#696660"),
        ("shell.tick_ink",             "#BDB7AA"),
        ("shell.highlight",            "#FBF8F1"),
        ("shell.ink",                  "#18191D"),
        ("shell.ink_muted",            "#3B3E47"),
        ("shell.ink_faint",            "#64615B"),
        ("shell.paper_tag_top",        "#ECE8DF"),
        ("shell.paper_tag_bottom",     "#DCD6C9"),
        ("shell.paper_tag_edge",       "#787268"),
        ("shell.news_paper",           "#ECE8DF"),
        ("shell.news_tear",            "#F6F3EC"),
        ("shell.state.negative",       "#CE555A"),
        ("shell.state.negative_text",  "#F08D91"),
        ("shell.state.warning",        "#E2AA52"),
        ("shell.state.warning_text",   "#EDC077"),
        ("shell.state.positive",       "#52B87A"),
        ("shell.state.info",           "#76C7E6"),
        ("shell.state.crisis",         "#B578DF"),
        ("shell.journal_rule",         "#7A756D"),
        ("shell.pause_amber",          "#E2AA52"),

        // game/interface/92_dispatch_print.json
        ("dispatch.folio.paper",        "#F0E4C9"),
        ("dispatch.folio.ink",          "#2A221A"),
        ("dispatch.folio.accent",       "#742D20"),
        ("dispatch.folio.rule",         "#966F42"),
        ("dispatch.press.paper",        "#F2F1EA"),
        ("dispatch.press.ink",          "#172631"),
        ("dispatch.press.accent",       "#16446A"),
        ("dispatch.press.rule",         "#526C7C"),
        ("dispatch.cable.paper",        "#112B35"),
        ("dispatch.cable.ink",          "#E6F2F1"),
        ("dispatch.cable.accent",       "#8FE4CF"),
        ("dispatch.cable.rule",         "#5EAFBC"),

        // game/interface/91_controls_hotkeys.json
        ("controls.focus_border",       "#54a6f2"),
        ("controls.keycap_paper",       "#f4eedc"),
        ("controls.keycap_border",      "#7c6d4e"),
        ("controls.keycap_shadow",      "#2a2316"),
        ("controls.keycap_ink",         "#181a1f"),
        ("controls.undo_fill",          "#172536e8"),
        ("controls.undo_border",        "#54a6f2"),
        ("controls.everywhere_fill",    "#20344c"),
        ("controls.everywhere_border",  "#54a6f2"),

        // Globe
        ("globe.space",                  "#060709"),
        ("globe.ambient",                "#D4D6DA"),
        ("globe.label",                  "#f5f6f8"),
        ("globe.label_outline",          "#111318"),
        ("globe.label_minor",            "#E2E4E8"),
        ("globe.label_minor_outline",    "#111318"),
        ("globe.label_province",         "#ECEEF2"),
        ("globe.label_province_outline", "#111318"),
        ("globe.selection",              "#F2F0EC"),
        ("globe.city",                   "#F2F3F5"),
        ("globe.city_outline",           "#0D0E11"),
        ("globe.city_capital",           "#F7F6F2"),
        ("globe.atmosphere",             "#8ca6bf"),
        ("brand.intro_background",       "#10151c"),

        // Formation counters
        ("military.routed",         "#ef8c62"),
        ("military.shaken",         "#d9a24c"),
        ("military.planning",       "#D6D3CC"),
        ("military.ready",          "#F2F0EC"),
        ("military.battle",         "#ffb34d"),
        ("military.battle_outline", "#631f1b"),
        ("military.clash",          "#F7F6F2"),
        ("military.clash_outline",  "#1F1D1B"),

        // game/gui/75_army_bar.json
        ("army_bar.card",              "#171615f0"),
        ("army_bar.card_selected",     "#252320f8"),
        ("army_bar.border",            "#46423D"),
        ("army_bar.border_selected",   "#C8A862"),
        ("army_bar.title",             "#F2F0EC"),
        ("army_bar.count",             "#C8A862"),
        ("army_bar.body",              "#B2AEA6"),
        ("army_bar.status.idle",       "#7A766F"),
        ("army_bar.status.moving",     "#7fb3d5"),
        ("army_bar.status.holding",    "#4fb477"),
        ("army_bar.status.attacking",  "#e0913a"),
        ("army_bar.status.battle",     "#d9534f"),
        ("army_bar.status.sea",        "#3d8fd1"),

        // game/gui/76_planning_bar.json
        ("planning_bar.background",  "#1E1D1Cf2"),
        ("planning_bar.border",      "#3D3B38"),

        // Combat condition gauges also retain readable defaults in total conversions
        // that replace the shipped gui catalog.
        ("combat.organisation",    "#77c9e8"),
        ("combat.equipment",       "#e7c966"),
        ("combat.strength",        "#4fb477"),
        ("combat.supply",          "#a6bdc9"),
        ("combat.cohesion",        "#b6bfa5"),
        ("combat.badge_background", "#171615"),
        ("combat.bar_background",  "#11100F"),

        // Chart series. Six hues that stay apart from each other at small sizes; a mod
        // adding a seventh good picks its colour from here rather than inventing one.
        ("series.gold",         "#e6c760"),
        ("series.blue",         "#65a9df"),
        ("series.green",        "#55c58a"),
        ("series.red",          "#e06b6b"),
        ("series.violet",       "#a98be3"),
        ("series.orange",       "#e49a56"),

        // Charts
        ("chart.tick",      "#7E7A73"),
        ("chart.hover",     "#F2F0ECcc"),
        ("chart.row_hover", "#FAF9F6"),

        // Goods and buildings. Content colours, so a mod adding a good picks its own.
        ("goods.industrial_materials", "#b5b2ac"),
        ("goods.coal",                 "#5e5c58"),
        ("goods.oil",                  "#423e3c"),
        ("goods.iron_ore",             "#a65f45"),
        ("goods.rare_earths",          "#5fb3a6"),
        ("building.infrastructure",    "#a8a59e"),
        ("building.extraction",        "#a65f45"),
        ("building.power_plant",       "#d9a24c"),
        ("building.arms_industry",     "#b9414b"),

        // The Wars screen - its cards, the bar with the front line on it, and what a war has
        // cost. Mirrors game/gui/36_war_ledger.json, which ships the same values.
        ("war.card",              "#1E1D1C"),
        ("war.card_hover",        "#282725"),
        ("war.card_border",       "#3D3B38"),
        ("war.card_border_hover", "#9B958C"),
        ("war.card_mine",         "#D4D1CA"),
        ("war.track",             "#0C0C0B"),
        ("war.front_line",        "#F2F0EC"),
        ("war.inset",             "#121211"),
        ("war.inset_border",      "#2E2C29"),
        ("war.killed",            "#c2474f"),
        ("portrait.anonymous_background", "#181716"),
        ("portrait.anonymous_foreground", "#7D766B"),
        ("war.wounded",           "#cf9446"),
        ("war.captured",          "#9E9A92"),

        // What panels are made of (InterfaceMaterials). Mirrors game/interface/10_materials.json,
        // which ships the same values and the roles that use them.
        ("material.plate.top",     "#26282F"),
        ("material.plate.bottom",  "#1B1C21"),
        ("material.plate.border",  "#0C0D10"),
        ("material.plate.engrave", "#3D404A"),
        ("material.well.fill",     "#121317"),
        ("accent.primary",         "#D8B774"),
        ("icon.category.economy",   "#c9a65a"),
        ("icon.category.military",  "#9aa8b6"),
        ("icon.category.diplomacy", "#5fb3a6"),
        ("icon.category.society",   "#8cb06e"),
        ("icon.category.state",     "#a596cf"),
    };

    private static readonly (string Key, float Value)[] DefaultMetrics =
    {
        ("button.corner_radius",       3f),
        ("button.border_width",        1f),
        ("button.focus_width",         2f),
        ("panel.texture_margin",      16f),
        ("shell.ornament_alpha",      0.48f),
        ("shell.divider_alpha",       0.72f),
        ("shell.button_texture_enabled", 1.0f),
        ("shell.plate_bevel_px",      2.0f),
        ("shell.outliner_border_width", 1.6f),
        ("shell.news_min_dwell_sec",  2.8f),
        ("shell.news_cooldown_sec",   1.2f),
        ("shell.news_audio_cooldown_sec", 3.5f),
        ("shell.news_max_queue",      6f),
    };

    /// <summary>
    /// Where a panel sits, in Godot's own terms: four anchors as fractions of the screen
    /// and four offsets in pixels from them. Left, top, right, bottom, in that order.
    /// </summary>
    public readonly record struct PanelRect(
        float AnchorLeft, float AnchorTop, float AnchorRight, float AnchorBottom,
        float OffsetLeft, float OffsetTop, float OffsetRight, float OffsetBottom);

    private static readonly Dictionary<string, PanelRect> Layouts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where every panel the game builds sits.
    ///
    /// This is the second half of the gui folder. Colour was already data; geometry was
    /// sixty-four anchor and offset assignments spread across a dozen files, so a mod that
    /// wanted a wider ledger or the army list on the right had to fork the interface. A
    /// panel is a name and a rectangle now, and a mod overrides the rectangle.
    ///
    /// Only placement is data. What goes inside a panel is still code - a layout file
    /// cannot invent a new screen - but everything the base game builds can be moved,
    /// resized or pushed to the other side of the map without touching it.
    /// </summary>
    private static readonly (string Key, PanelRect Rect)[] DefaultLayouts =
    {
        // Campaign HUD docks and bars mirror the final game/gui layers.
        ("hud.top",            new PanelRect(0f, 0f, 1f, 0f,      96f, 6f, -370f, 80f)),
        // The date plate at the top right; the bar above stops before it (step 3 of the interface plan).
        ("hud.date_plate",     new PanelRect(1f, 0f, 1f, 0f,    -362f, 6f, -8f, 80f)),
        ("hud.flag_mount",     new PanelRect(0f, 0f, 0f, 0f,       8f, 6f, 88f, 82f)),
        ("hud.navigation",     new PanelRect(0f, 0f, 0f, 1f,       8f, 90f, 98f, -60f)),
        ("hud.side_panel",     new PanelRect(0f, 0f, 0f, 1f,   106f, 128f, 548f, -168f)),
        ("hud.map_controls",   new PanelRect(1f, 1f, 1f, 1f,    -720f, -74f, -8f, -30f)),
        ("hud.resource_atlas", new PanelRect(0f, 0f, 0f, 1f,      106f, 90f, 536f, -62f)),
        // The alert list under the date plate, and the report docked under a full one (step 4 of the interface plan).
        ("hud.alerts",         new PanelRect(1f, 0f, 1f, 0f,    -362f, 88f, -8f, 332f)),
        ("hud.outliner",       new PanelRect(1f, 0f, 1f, 0f,    -316f, 340f, -20f, 640f)),
        ("hud.army_panel",     new PanelRect(0f, 0f, 0f, 1f,   106f, 128f, 612f, -168f)),
        ("hud.army_panel.touch",  new PanelRect(0f, 0f, 0f, 1f,   106f, 90f, 612f, -8f)),
        ("hud.army_bar",          new PanelRect(0f, 1f, 1f, 1f,   112f, -100f, -740f, -12f)),
        ("hud.planning_bar",      new PanelRect(0f, 1f, 0f, 1f,   112f, -158f, 600f, -106f)),
        // The fleet panel scrolls within the same vertical limits as the country card.
        ("hud.fleet_panel",    new PanelRect(0f, 0f, 0f, 1f,   106f, 128f, 548f, -168f)),
        // Keep the country card above the map toolbar and bottom bars.
        ("hud.country_card",   new PanelRect(0f, 0f, 0f, 1f,   106f, 128f, 548f, -168f)),
        // Right edge clamps to the screen so the card never hangs past a 720p display.
        ("hud.region_card",    new PanelRect(0f, 1f, 1f, 1f,     552f, -262f, -8f, -8f)),
        ("hud.peace_panel",    new PanelRect(1f, 0f, 1f, 1f,    -470f, 100f, -18f, -100f)),
        ("hud.hotseat",        new PanelRect(0f, 1f, 0f, 1f,      106f, -54f, 365f, -6f)),
        ("hud.network",        new PanelRect(0f, 1f, 0f, 1f,      106f, -54f, 425f, -6f)),

        // Full-screen and modal panels
        ("menu.main",          new PanelRect(0.5f, 0.5f, 0.5f, 0.5f, -270f, -346f, 270f, 346f)),
        ("picker.heading",     new PanelRect(0f, 0f, 0f, 0f,      18f, 18f, 455f, 106f)),
        ("picker.country",     new PanelRect(1f, 0.5f, 1f, 0.5f, -420f, -338f, -18f, 338f)),
        ("picker.actions",     new PanelRect(0f, 1f, 0f, 1f,   18f, -110f, 610f, -18f)),
        ("modal.pause",        new PanelRect(0.5f, 0.5f, 0.5f, 0.5f, -210f, -272f, 210f, 272f)),
        // A phone: the bar runs on to the country panel, so its five buttons keep their words (Ui.ForDevice).
        ("picker.actions.touch", new PanelRect(0f, 1f, 0f, 1f,    18f, -126f, 900f, -18f)),
        ("modal.event",        new PanelRect(0.5f, 0.5f, 0.5f, 0.5f, -310f, -315f, 310f, 315f)),
        ("modal.peace_offer",  new PanelRect(0.5f, 0.5f, 0.5f, 0.5f, -330f, -200f, 330f, 200f)),
        ("modal.ultimatum",    new PanelRect(0.22f, 0.13f, 0.79f, 0.89f, 0f, 0f, 0f, 0f)),
        ("modal.deal",         new PanelRect(0f, 0.115f, 0.945f, 0.9f,  92f, 0f, 0f, 0f)),
        ("modal.settings",     new PanelRect(0.04f, 0.05f, 0.96f, 0.95f, 0f, 0f, 0f, 0f)),
        ("modal.mechanics",  new PanelRect(0.04f, 0.05f, 0.96f, 0.95f,   0f, 0f, 0f, 0f)),
        ("modal.save_load",    new PanelRect(0.04f, 0.05f, 0.96f, 0.95f, 0f, 0f, 0f, 0f)),
        ("modal.handover",     new PanelRect(0.5f, 0.5f, 0.5f, 0.5f, -250f, -160f, 250f, 160f)),
        ("modal.multiplayer",  new PanelRect(0.15f, 0.08f, 0.85f, 0.92f, 0f, 0f, 0f, 0f)),
        ("modal.ledger",       new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        ("modal.war_ledger",   new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),

        // The two workspaces that run beside the map rather than over it, declared in
        // game/gui/60_situation_room.json and game/gui/61_media_library.json. They were
        // named in the data and never given a compiled default, so the code's answer for
        // them was the fallback full-screen rectangle - and a mod that removed the data
        // file would have got that instead of the panel the game actually draws.
        ("workspace.situation", new PanelRect(0.07f, 0.115f, 0.94f, 0.90f, 0f, 0f, 0f, 0f)),
        ("workspace.media.touch", new PanelRect(0.025f, 0.025f, 0.975f, 0.975f, 0f, 0f, 0f, 0f)),
        ("workspace.media",     new PanelRect(0.07f, 0.13f, 0.94f, 0.91f, 0f, 0f, 0f, 0f)),

        // The campaign's full pages. The ledger, the war ledger, diplomacy, trade, the policies
        // workspace and the conflicts board all take one rectangle: most of the screen, with the
        // map still visible behind the shade and the top bar still readable above it.
        //
        // The left edge is a FIXED 92 pixels and not a share of the window, which is the one thing
        // about these panels that has ever been wrong. The navigation rail is a fixed 82 pixels
        // wide, so an edge placed at 0.055 of the window agreed with it at 1920 and slid under it
        // everywhere narrower - 70 pixels at 1280, 44 at 800. The shipped data was corrected to a
        // fixed offset (`game/gui/64_workspace_inset.json`) and these defaults were left behind, so
        // a mod shipping no layout of its own still got the panel under the rail. Mirrored here,
        // which is the invariant the bench holds: a default a modder cannot reproduce is a default
        // that does not exist.
        ("modal.diplomacy",    new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        ("modal.handbook",     new PanelRect(0.10f, 0.10f, 0.90f, 0.92f, 0f, 0f, 0f, 0f)),
        ("modal.conflicts",    new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        ("modal.policies",     new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        ("modal.trade",        new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        // The production page's own file (game/gui/28_production_units.json) ships the panel it
        // finished at: a fixed 850 pixels wide rather than a share, so its cell grid does not
        // reflow when the window does, and starting beside the rail rather than under it.
        ("modal.production",   new PanelRect(0f, 0.115f, 0f, 0.9f,  92f, 0f, 942f, 0f)),
        ("modal.support",      new PanelRect(0f, 0.115f, 0.795f, 0.73f, 92f, 0f, 0f, 0f)),
        // The long-range forces panel docks beside the map, the way the army panel does: its
        // orders are given looking at the bases and their reach, so the map stays in view.
        ("hud.support_panel",  new PanelRect(0f, 0f, 0f, 1f,   106f, 104f, 712f, -84f)),
        ("modal.research",     new PanelRect(0f, 0.10f, 0.975f, 0.94f, 92f, 0f, 0f, 0f)),
        // Mod windows (0.9.4.3): a workspace like the others; in the new shell it takes the working area.
        ("modal.mods",         new PanelRect(0f, 0.115f, 0.945f, 0.90f, 92f, 0f, 0f, 0f)),
        ("modal.doctrines",    new PanelRect(0f, 0.118f, 0.985f, 0.905f,   84f, 0f, 0f, 0f)),
        // The country rankings board ships its own near-fullscreen frame in
        // game/gui/71_country_rankings.json - the widest modal the game opens.
        ("modal.rankings",     new PanelRect(0.05f, 0.07f, 0.95f, 0.93f, 0f, 0f, 0f, 0f)),

        // The lobby and the workshop. These three were laid out in game/gui only - named in
        // 22_multiplayer.json and 24_workshop.json and never given a compiled default - so
        // the code's answer for them was the blank full-screen rectangle Layout() falls back
        // to, and a mod that removed the data file would have got that instead of a panel.
        ("multiplayer.connection", new PanelRect(0f, 0f, 0f, 1f,    12f, 12f, 368f, -12f)),
        ("multiplayer.countries",  new PanelRect(1f, 0f, 1f, 1f,  -324f, 12f, -12f, -12f)),
        ("workshop.panel",         new PanelRect(0f, 0f, 1f, 1f,    40f, 30f, -40f, -30f)),
        ("hud.desk_right",         new PanelRect(1f, 0f, 1f, 1f,  -336f, 150f, -14f, -150f)),
        ("hud.desk_left",          new PanelRect(0f, 0f, 0f, 1f,    96f, 150f, 418f, -150f)),
        ("hud.desk_tab_right",     new PanelRect(1f, 0f, 1f, 0f,  -150f, 150f, -14f, 186f)),
        ("hud.desk_tab_left",      new PanelRect(0f, 0f, 0f, 0f,    96f, 150f, 232f, 186f)),

        // Wide and compact HUD layouts from game/gui/90_shell.json.
        ("shell.top_plate",       new PanelRect(0f, 0f, 0f, 0f,   0f, 0f, 1168f, 70f)),
        ("shell.xp_strip",        new PanelRect(0f, 0f, 0f, 0f,   118f, 74f, 466f, 114f)),
        ("shell.rail",            new PanelRect(0f, 0f, 0f, 0f,   0f, 70f, 64f, 792f)),
        ("shell.date_plate",      new PanelRect(0f, 0f, 0f, 0f,   1472f, 8f, 1912f, 92f)),
        ("shell.alert_column",    new PanelRect(0f, 0f, 0f, 0f,   1536f, 94f, 1912f, 760f)),
        ("shell.map_bar",         new PanelRect(0f, 0f, 0f, 0f,   1556f, 1016f, 1912f, 1072f)),
        ("shell.strip",           new PanelRect(0f, 0f, 0f, 0f,   72f, 1004f, 1540f, 1072f)),
        ("shell.news_card",       new PanelRect(0f, 0f, 0f, 0f,   700f, 82f, 1240f, 196f)),
        ("shell.left_panel",      new PanelRect(0f, 0f, 0f, 0f,   72f, 134f, 544f, 988f)),
        ("shell.full_workspace",  new PanelRect(0f, 0f, 0f, 0f,   80f, 134f, 1904f, 992f)),

        ("shell.compact.top_plate",       new PanelRect(0f, 0f, 0f, 0f,   0f, 0f, 816f, 48f)),
        ("shell.compact.xp_strip",        new PanelRect(0f, 0f, 0f, 0f,   80f, 50f, 356f, 82f)),
        ("shell.compact.rail",            new PanelRect(0f, 0f, 0f, 0f,   0f, 48f, 50f, 552f)),
        ("shell.compact.date_plate",      new PanelRect(0f, 0f, 0f, 0f,   952f, 6f, 1274f, 64f)),
        ("shell.compact.alert_column",    new PanelRect(0f, 0f, 0f, 0f,   990f, 66f, 1274f, 546f)),
        ("shell.compact.map_bar",         new PanelRect(0f, 0f, 0f, 0f,   1030f, 674f, 1274f, 714f)),
        ("shell.compact.strip",           new PanelRect(0f, 0f, 0f, 0f,   58f, 668f, 1016f, 714f)),
        ("shell.compact.news_card",       new PanelRect(0f, 0f, 0f, 0f,   460f, 56f, 830f, 132f)),
        ("shell.compact.left_panel",      new PanelRect(0f, 0f, 0f, 0f,   58f, 94f, 390f, 628f)),
        ("shell.compact.full_workspace",  new PanelRect(0f, 0f, 0f, 0f,   58f, 94f, 1268f, 660f)),
    };

    /// <summary>A panel's rectangle, or a sane full-screen one if the name is unknown.</summary>
    public static PanelRect Layout(string key) =>
        key is not null && Layouts.TryGetValue(key, out var rect)
            ? rect
            : new PanelRect(0f, 0f, 1f, 1f, 40f, 40f, -40f, -40f);

    public static bool HasLayout(string key) => key is not null && Layouts.ContainsKey(key);

    private static readonly Dictionary<string, string> LayoutMaterials = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The metric that switches panel materials on. Off in the shipped data while the new surfaces
    /// are built panel by panel, so a key that declares a material changes nothing on screen until
    /// this is 1 (game/interface/10_materials.json, or `reload` after a skin sets it).
    /// </summary>
    public const string MaterialSwitch = "ui.materials";

    /// <summary>
    /// The material role a panel is drawn in, or null for the panel's own code-built style - which
    /// is every panel that has not opted in, and every panel while <see cref="MaterialSwitch"/> is off.
    /// </summary>
    public static string LayoutMaterial(string key) =>
        Metric(MaterialSwitch, 0f) >= .5f ? DeclaredLayoutMaterial(key) : null;

    /// <summary>The role a layout key names, whether or not materials are switched on.</summary>
    public static string DeclaredLayoutMaterial(string key) =>
        key is not null && LayoutMaterials.TryGetValue(key, out var role) ? role : null;

    /// <summary>Every panel name and its rectangle, for the console and for a drift check.</summary>
    public static IEnumerable<(string Key, PanelRect Rect)> Panels =>
        Layouts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value));

    /// <summary>Panels whose rectangle a mod has moved off the shipped one.</summary>
    public static IReadOnlyList<string> MovedPanels
    {
        get
        {
            var defaults = DefaultLayouts.ToDictionary(entry => entry.Key, entry => entry.Rect,
                StringComparer.OrdinalIgnoreCase);
            return Layouts
                .Where(pair => !defaults.TryGetValue(pair.Key, out var shipped) || !shipped.Equals(pair.Value))
                .Select(pair => pair.Key)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// Merge one layout section. Anchors and offsets are independent, so a mod that only
    /// wants a panel forty pixels wider writes the offsets and inherits the anchors.
    /// </summary>
    private static void MergeLayouts(JsonElement element, string context, List<string> errors)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (IsComment(entry.Name)) continue;
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"{context}: panel '{entry.Name}' must be an object with anchors and offsets.");
                continue;
            }

            var current = Layout(entry.Name);
            var anchors = Numbers(entry.Value, "anchors");
            var offsets = Numbers(entry.Value, "offsets");
            // A panel may also name the material it is drawn in (InterfaceMaterials). Optional, and
            // on its own it is enough: a skin that only re-dresses a panel does not have to repeat
            // where the panel sits. An empty string takes the opt-in away again.
            var material = entry.Value.TryGetProperty("material", out var named) ? named : default;
            if (material.ValueKind == JsonValueKind.String)
            {
                var role = material.GetString()?.Trim() ?? "";
                if (role.Length == 0) LayoutMaterials.Remove(entry.Name);
                else LayoutMaterials[entry.Name] = role;
            }
            else if (material.ValueKind != JsonValueKind.Undefined)
                errors?.Add($"{context}: panel '{entry.Name}' material must be a role name such as \"plate\".");
            if (anchors is null && offsets is null)
            {
                if (material.ValueKind == JsonValueKind.Undefined)
                    errors?.Add($"{context}: panel '{entry.Name}' sets neither anchors nor offsets.");
                continue;
            }

            Layouts[entry.Name] = new PanelRect(
                anchors?[0] ?? current.AnchorLeft, anchors?[1] ?? current.AnchorTop,
                anchors?[2] ?? current.AnchorRight, anchors?[3] ?? current.AnchorBottom,
                offsets?[0] ?? current.OffsetLeft, offsets?[1] ?? current.OffsetTop,
                offsets?[2] ?? current.OffsetRight, offsets?[3] ?? current.OffsetBottom);
        }
    }

    /// <summary>Four numbers, or nothing. A partial rectangle is a mistake, not a shorthand.</summary>
    private static float[] Numbers(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return null;
        var values = new float[4];
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (index >= 4 || !item.TryGetSingle(out var number)) return null;
            values[index++] = number;
        }
        return index == 4 ? values : null;
    }

    /// <summary>Reload the base-game skin. Mods layer on top afterwards via <see cref="Merge"/>.</summary>
    public static void ResetCatalog(List<string> errors = null)
    {
        using var batch = DeferChanges();
        CampaignUiCatalog.Reset();
        Controls.HotkeyCatalog.Reset();
        InterfaceMaterials.Reset();
        SkinOverlays.MarkBase();
        LayoutMaterials.Clear();
        Colours.Clear();
        Metrics.Clear();
        foreach (var (key, value) in DefaultColours) Colours[key] = value;
        foreach (var (key, value) in DefaultMetrics) Metrics[key] = value;
        Layouts.Clear();
        foreach (var (key, rect) in DefaultLayouts) Layouts[key] = rect;

        // Colour lives in interface/, placement lives in gui/, the way a Paradox title
        // splits them - but both are the same kind of file and both are read the same way,
        // so a mod may put either in either and nothing breaks.
        foreach (var folder in new[] { "interface", "gui" })
        {
            GameDataLoader.Asked.Add(folder);
            var root = FindSkinRoot(folder);
            if (root is not null) LoadDirectory(root, errors);
        }

        Publish();
    }

    /// <summary>Layer every `*.json` in one `interface/` directory over what is already loaded.</summary>
    public static void LoadDirectory(string directory, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;

        var category = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(category)) category = "interface";
        foreach (var file in GameDataLoader.TopLevelDataFiles(directory, category, errors))
        {
            try { Merge(StructuredData.ReadJson(file), $"{category}/{Path.GetFileName(file)}", errors); }
            catch (Exception exception) { errors?.Add($"{category}/{Path.GetFileName(file)}: {exception.Message}"); }
        }

        Publish();
    }

    /// <summary>
    /// Merge one skin file. Both spellings of the section are accepted, and a bare
    /// `{ "text.accent": "#fff" }` works too - a modder retinting one token should not have
    /// to remember which envelope it lives in.
    /// </summary>
    public static void Merge(string json, string context, List<string> errors)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"{context} must be an object of token/value pairs.");
            return;
        }

        var sectioned = false;
        if (root.TryGetProperty("campaign", out var campaign))
        {
            sectioned = true;
            CampaignUiCatalog.Merge(campaign, errors);
        }
        if (root.TryGetProperty("hotkeys", out var hotkeys))
        {
            sectioned = true;
            Controls.HotkeyCatalog.Merge(hotkeys, context, errors);
        }
        foreach (var section in new[] { "colors", "colours" })
            if (root.TryGetProperty(section, out var element) && element.ValueKind == JsonValueKind.Object)
            {
                sectioned = true;
                MergeColours(element, context, errors);
            }

        if (root.TryGetProperty("metrics", out var metrics) && metrics.ValueKind == JsonValueKind.Object)
        {
            sectioned = true;
            MergeMetrics(metrics, context, errors);
        }

        if (root.TryGetProperty("layout", out var layout) && layout.ValueKind == JsonValueKind.Object)
        {
            sectioned = true;
            MergeLayouts(layout, context, errors);
        }

        if (root.TryGetProperty("lighting", out var lighting))
        {
            sectioned = true;
            InterfaceMaterials.MergeLighting(lighting, context, errors);
        }

        if (root.TryGetProperty("materials", out var materials))
        {
            sectioned = true;
            InterfaceMaterials.MergeMaterials(materials, context, errors);
        }

        if (!sectioned) MergeColours(root, context, errors);
    }

    private static void MergeColours(JsonElement element, string context, List<string> errors)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (IsComment(entry.Name)) continue;
            if (entry.Value.ValueKind == JsonValueKind.Number)
            {
                Metrics[entry.Name] = (float)entry.Value.GetDouble();
                InterfaceMaterials.ForgetResolved();
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.String)
            {
                errors?.Add($"{context}: '{entry.Name}' must be a colour string such as \"#e7c966\".");
                continue;
            }

            var value = entry.Value.GetString() ?? "";
            if (!IsColour(value))
            {
                errors?.Add($"{context}: '{entry.Name}' = \"{value}\" is not #rgb, #rrggbb or #rrggbbaa.");
                continue;
            }
            Colours[entry.Name] = value;
        }
    }

    private static void MergeMetrics(JsonElement element, string context, List<string> errors)
    {
        foreach (var entry in element.EnumerateObject())
        {
            if (IsComment(entry.Name)) continue;
            if (entry.Value.ValueKind != JsonValueKind.Number)
            {
                errors?.Add($"{context}: metric '{entry.Name}' must be a number.");
                continue;
            }
            var value = (float)entry.Value.GetDouble();
            if (!float.IsFinite(value))
            {
                errors?.Add($"{context}: metric '{entry.Name}' must be finite.");
                continue;
            }
            Metrics[entry.Name] = value;
        }
        // Materials bake button.corner_radius, button.border_width and panel.texture_margin in.
        InterfaceMaterials.ForgetResolved();
    }

    /// <summary>
    /// A token's colour as a hex string. An unknown token returns a deliberately loud
    /// magenta rather than throwing: a typo in a mod should be obvious on screen, not fatal.
    /// </summary>
    public static string Colour(string token) =>
        token is not null && Colours.TryGetValue(token, out var value) ? value : "#ff00ff";

    public static bool Has(string token) => token is not null && Colours.ContainsKey(token);

    public static float Metric(string token, float fallback) =>
        token is not null && Metrics.TryGetValue(token, out var value) ? value : fallback;

    /// <summary>Every token and its current value, for the console and for documentation.</summary>
    public static IEnumerable<(string Token, string Value)> Tokens =>
        Colours.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value));

    /// <summary>Tokens whose value differs from the shipped default - what a mod actually changed.</summary>
    public static IReadOnlyList<string> Overridden
    {
        get
        {
            var defaults = DefaultColours.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            return Colours
                .Where(pair => !defaults.TryGetValue(pair.Key, out var shipped) ||
                               !string.Equals(shipped, pair.Value, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// The shipped skin uses real `//` line comments, which the parser is already told to
    /// skip. A key that opens with the same marker is honoured too, for the editors that
    /// refuse to save JSON with comments in it.
    /// </summary>
    private static bool IsComment(string name) =>
        string.IsNullOrEmpty(name) || name.StartsWith("//", StringComparison.Ordinal) || name[0] == '#';

    private static bool IsColour(string value)
    {
        if (string.IsNullOrEmpty(value) || value[0] != '#') return false;
        var digits = value.Length - 1;
        if (digits is not (3 or 4 or 6 or 8)) return false;
        for (var index = 1; index < value.Length; index++)
            if (!Uri.IsHexDigit(value[index]))
                return false;
        return true;
    }

    private static string FindSkinRoot(string folder = "interface")
    {
        foreach (var root in CandidateRoots())
        {
            var directory = Path.Combine(root, "game", folder);
            if (Directory.Exists(directory)) return directory;
        }
        return null;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        yield return Directory.GetCurrentDirectory();
        yield return AppContext.BaseDirectory;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
            yield return directory.FullName;
    }
}
