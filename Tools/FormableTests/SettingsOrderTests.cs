using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// The settings screen in sections (7 December 2026): the owner asked for the aggressiveness and the
/// agreeableness of the other governments to go "four times in both directions" and for "more order:
/// sections, a table of contents". The two dials hold 25% and 400% and refuse what is outside; every
/// reader of them gives an answer that is still an answer at both ends (a willingness, a score out of
/// a hundred, a chance) and moves the right way; every option has one section; the table of contents
/// lists every section; the search finds across them; the duplicates are folded; and a campaign saved
/// with the old values opens with them.
/// </summary>
static class SettingsOrderTests
{
    static int _passed;

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL settings order: " + label);
        _passed++;
        Console.WriteLine("PASS settings order: " + label);
    }

    static readonly string[] Dials = { "ai_aggression", "ai_agreeableness" };
    static readonly float[] Ladder = { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f, 4f };

    [TestSuite("--settings-order-only", Order = 2921, IncludeInDefaultRun = true,
        Description = "Settings in sections: the two AI dials hold 25%..400% and refuse the rest, their readers stay valid and monotone at both ends, every option has one section, the table of contents lists every section, search, folded duplicates, old campaign values load")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        var previousCampaign = SettingsCatalog.CurrentCampaign;
        var previousTouch = SettingsCatalog.TouchDevice;
        // Own temporary preferences only: never read or overwrite the player's real settings.
        var folder = Path.Combine(Path.GetTempPath(), "dof_settings_order_" + Guid.NewGuid().ToString("N"));
        try
        {
            SettingsCatalog.CurrentCampaign = null;
            SettingsCatalog.TouchDevice = false;
            PlayerSettings.UseDirectory(folder);
            var errors = new List<string>();
            SettingsCatalog.ResetCatalog(errors);
            SettingsSections.ResetCatalog(errors);
            Loc.ResetCatalog();
            Check(errors.Count == 0, "the settings and their sections load without a field the game does not read: " + string.Join("; ", errors));

            TheDialsGoFourTimesEachWay();
            TheDialsStepSensibly();
            AgreeablenessReadersStayAnswers();
            AggressionChancesStayChances();
            EverySettingHasOneSection();
            TheContentsListEverySection();
            ThePlatformsSeeTheirOwn();
            TheSearchFindsAcrossSections();
            TheDuplicatesAreFolded();
            OldCampaignValuesHold();
            TheRealReadersAtBothEnds(folder);
            DeferredProgressWrites(folder);
        }
        finally
        {
            SettingsCatalog.CurrentCampaign = previousCampaign;
            SettingsCatalog.TouchDevice = previousTouch;
            PlayerSettings.UseDirectory(null);
            SettingsCatalog.ResetCatalog();
            SettingsSections.ResetCatalog();
            Loc.Language = language;
            try { Directory.Delete(folder, true); } catch { }
        }
        Console.WriteLine("settings order: " + _passed + " checks");
    }

    private static Campaign WithDials(float aggression, float agreeableness)
    {
        var c = new Campaign(20261207);
        c.Defines.AiAggression = aggression;
        c.Defines.AiAgreeableness = agreeableness;
        return c;
    }

    // ---- the two dials ------------------------------------------------------------------------

    private static void DeferredProgressWrites(string folder)
    {
        const string key = "first_steps_done";
        var first = Path.Combine(folder, "first");
        var second = Path.Combine(folder, "second");
        PlayerSettings.UseDirectory(first);
        PlayerSettings.Set("volume", 42);
        PlayerSettings.SetDeferred(key, "budget");
        Check(PlayerSettings.Text(key, "") == "budget", "progress is visible immediately");
        PlayerSettings.SetDeferred(key, "budget,diplomacy");
        PlayerSettings.Set("volume", 35);
        PlayerSettings.UseDirectory(first);
        Check(PlayerSettings.Int("volume", -1) == 35 && PlayerSettings.Text(key, "") == "budget,diplomacy",
            "a synchronous preference supersedes queued snapshots without erasing progress");
        PlayerSettings.SetDeferred(key, "budget,diplomacy,time");
        PlayerSettings.UseDirectory(second);
        Check(PlayerSettings.Text(key, "") == "", "changing profiles isolates pending progress");
        PlayerSettings.SetDeferred(key, "handbook");
        PlayerSettings.Clear(key);
        PlayerSettings.UseDirectory(second);
        Check(PlayerSettings.Text(key, "") == "", "old snapshots cannot reverse a reset");
        PlayerSettings.UseDirectory(first);
        Check(PlayerSettings.Text(key, "") == "budget,diplomacy,time", "a profile change drains its writes");
        PlayerSettings.SetDeferred(key, "army,budget,diplomacy,time");
        PlayerSettings.FlushPendingWrites();
        Check(File.ReadAllText(Path.Combine(first, "settings.json")).Contains("army,budget,diplomacy,time")
            && Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories).Length == 0,
            "suspending the game leaves a complete file and no outstanding drafts");
    }

    private static void TheDialsGoFourTimesEachWay()
    {
        foreach (var id in Dials)
        {
            var dial = SettingsCatalog.Of(id);
            Check(dial is { Kind: SettingKind.Slider, Campaign: true, Category: "ai", Unit: "percent" } &&
                  dial.Minimum == 0.25f && dial.Maximum == 4f && dial.DefaultNumber == 1f,
                $"{id} is a campaign slider in percent from 25% to 400%, at 100% by default");
            Check(SettingsCatalog.Accepts(id, 0.25f) && SettingsCatalog.Accepts(id, 4f) && SettingsCatalog.Accepts(id, 1f),
                $"{id} accepts 0.25, 1 and 4");
            Check(!SettingsCatalog.Accepts(id, 0.2f) && !SettingsCatalog.Accepts(id, 4.05f) && !SettingsCatalog.Accepts(id, 0f) &&
                  !SettingsCatalog.Accepts(id, float.NaN) && !SettingsCatalog.Accepts(id, float.PositiveInfinity),
                $"{id} refuses 0.2, 4.05, 0, NaN and infinity");
            SettingsCatalog.Store(id, 4f);
            Check(SettingsCatalog.Number(id) == 4f, $"{id} stores and reads back 4.0");
            SettingsCatalog.Store(id, 0.25f);
            Check(SettingsCatalog.Number(id) == 0.25f, $"{id} stores and reads back 0.25");
            SettingsCatalog.Store(id, 9f);
            Check(SettingsCatalog.Number(id) == 4f, $"{id}: a value past 400% is kept at 400%");
            SettingsCatalog.Store(id, 0.05f);
            Check(SettingsCatalog.Number(id) == 0.25f, $"{id}: a value under 25% is kept at 25%");
            SettingsCatalog.Store(id, 2.5f);
            SettingsCatalog.Store(id, float.NaN);
            Check(SettingsCatalog.Number(id) == 2.5f, $"{id}: NaN is not stored over a real value");
            PlayerSettings.Set(id, 12f);
            Check(SettingsCatalog.Number(id) == 4f, $"{id}: a hand-edited 1200% in the preferences reads as 400%");
            SettingsCatalog.Reset(id);
            Check(SettingsCatalog.Number(id) == 1f, $"{id} resets to 100%");
        }
        Check(AiTemper.DialMinimum <= 0.25f && AiTemper.DialMaximum >= 4f,
            "the dials' own clamp (AiTemper) lets 25% and 400% through untouched");
        Check(AiTemper.Aggression(WithDials(4f, 1f)) == 4f && AiTemper.Aggression(WithDials(0.25f, 1f)) == 0.25f &&
              AiTemper.Agreeableness(WithDials(1f, 4f)) == 4f && AiTemper.Agreeableness(WithDials(1f, 0.25f)) == 0.25f,
            "a campaign at 400% or 25% reads 400% or 25%: no clamp caps either end");
    }

    private static void TheDialsStepSensibly()
    {
        foreach (var id in Dials)
        {
            var stops = SettingsCatalog.Of(id).Stops();
            Check(stops.Count == 34 && stops[0] == 0.25f && stops[^1] == 4f,
                $"{id} has 34 positions from 25% to 400% ({stops.Count})");
            Check(stops.Contains(1f) && stops.Contains(2f) && stops.Contains(0.5f) && stops.Contains(3f),
                $"{id} stands exactly at 50%, 100%, 200% and 300%");
            var steps = stops.Zip(stops.Skip(1), (a, b) => (From: a, Step: MathF.Round(b - a, 3))).ToList();
            Check(steps.Where(s => s.From < 1f).All(s => s.Step == 0.05f) &&
                  steps.Where(s => s.From >= 1f && s.From < 2f).All(s => s.Step == 0.1f) &&
                  steps.Where(s => s.From >= 2f).All(s => s.Step == 0.25f),
                $"{id} moves by 5% under 100%, by 10% to 200% and by 25% above");
            Check(stops.All(stop => SettingsCatalog.Accepts(id, stop)), $"every position of {id} is a value it accepts");
            Check(SettingDefinition.NearestStop(stops, 1f) == stops.ToList().IndexOf(1f) &&
                  stops[SettingDefinition.NearestStop(stops, 1.37f)] == 1.4f &&
                  stops[SettingDefinition.NearestStop(stops, 9f)] == 4f,
                $"{id}: a stored value opens the slider at the nearest position");
        }
        Check(SettingsCatalog.Of("volume_master").Stops().Count == 0 && SettingsCatalog.Of("interface_scale").Stops().Count == 0,
            "an evenly stepped slider keeps its own step (no positions list)");
    }

    // ---- the readers --------------------------------------------------------------------------

    private static void AgreeablenessReadersStayAnswers()
    {
        var at = Ladder.ToDictionary(d => d, d => WithDials(1f, d));
        var willingness = Enumerable.Range(-12, 25).Select(i => i * 0.25f).ToArray();   // -3 .. 3
        var neutral = at[1f];
        Check(willingness.All(w => AiTemper.Willing(neutral, w) == w) &&
              Enumerable.Range(0, 101).All(s => AiTemper.Accepting(neutral, s) == s),
            "at 100% neither a willingness nor a peace score moves at all");
        foreach (var dial in Ladder)
        {
            var c = at[dial];
            var answers = willingness.Select(w => AiTemper.Willing(c, w)).ToArray();
            Check(answers.Zip(answers.Skip(1), (a, b) => b >= a).All(x => x),
                $"at {dial:P0} a better case never gets a worse answer (willingness monotone from -3 to 3)");
            Check(willingness.Where(w => w >= -1f && w <= 1f).All(w => AiTemper.Willing(c, w) is >= -1f and <= 1f),
                $"at {dial:P0} a willingness on the -1..1 scale stays on it");
            Check(dial >= 1f
                    ? willingness.All(w => AiTemper.Willing(c, w) >= w)
                    : willingness.All(w => AiTemper.Willing(c, w) <= w),
                $"at {dial:P0} the dial only ever moves an answer its own way, a sum past yes or no included");
            var scores = Enumerable.Range(-20, 141).Select(s => AiTemper.Accepting(c, s)).ToArray();
            Check(scores.All(s => s is >= 0f and <= 100f) && scores.Zip(scores.Skip(1), (a, b) => b >= a).All(x => x),
                $"at {dial:P0} a peace score stays within 0..100 (a chance of 0..1) and rises with the case");
        }
        foreach (var w in willingness)
        {
            var row = Ladder.Select(d => AiTemper.Willing(at[d], w)).ToArray();
            Check(row.Zip(row.Skip(1), (a, b) => b >= a).All(x => x), $"a willingness of {w:0.00} rises with the dial from 25% to 400%");
        }
        foreach (var s in new[] { 0f, 10f, 50f, 90f, 100f })
        {
            var row = Ladder.Select(d => AiTemper.Accepting(at[d], s)).ToArray();
            Check(row.Zip(row.Skip(1), (a, b) => b >= a).All(x => x), $"a peace score of {s:0} rises with the dial from 25% to 400%");
        }
        float Even(float dial) => AiTemper.Willing(at[dial], 0f);
        Check(Even(4f) > Even(3f) && Even(3f) > Even(2f) && Even(2f) > Even(1f) && Even(1f) > Even(0.5f) && Even(0.5f) > Even(0.25f),
            "300% and 400% are different settings now (the old pull reached its cap at 300%), and so are 50% and 25%");
        Check(MathF.Abs(Even(4f) - 0.7f) < 1e-5f && MathF.Abs(Even(0.25f) + 0.7f) < 1e-5f && MathF.Abs(Even(2f) + Even(0.5f)) < 1e-5f,
            "four times each way is symmetric: 400% goes seven tenths of the way to yes, 25% as far to no");
        Check(MathF.Abs(Even(1.5f) - 0.175f) < 1e-5f && MathF.Abs(Even(2f) - 0.35f) < 1e-5f,
            "between 100% and 200% the answer moves exactly as before the range was widened");
        var worldStart = WithDials(1f, 4f);
        var a = new Nation { Id = 0, Tag = "AAA" };
        var b = new Nation { Id = 1, Tag = "BBB" };
        Check(AiTemper.EraWilling(worldStart, a, b, 0.7f) == 0.7f,
            "the era's bend does not apply the dial a second time (at 400% a neutral answer was 0.84, not 0.7)");
    }

    private static void AggressionChancesStayChances()
    {
        foreach (var chance in new[] { 0f, 0.04f, 0.3f, 0.6f, 1f })
        {
            var row = Ladder.Select(d => AiTemper.Chance(WithDials(d, 1f), chance)).ToArray();
            Check(row.All(p => p is >= 0f and <= 1f) && row.Zip(row.Skip(1), (x, y) => y >= x).All(x => x),
                $"a weekly chance of {chance:P0} stays a chance from 25% to 400% and rises with the dial");
            Check(AiTemper.Chance(WithDials(1f, 1f), chance) == chance, $"at 100% a chance of {chance:P0} is that chance exactly");
        }
        Check(AiTemper.Chance(WithDials(4f, 1f), 0.04f) == 0.16f && AiTemper.Chance(WithDials(0.25f, 1f), 0.04f) == 0.01f,
            "the volunteers' and the third front's 4% are 16% at 400% and 1% at 25%");
    }

    // ---- the sections -------------------------------------------------------------------------

    private static readonly string[] Declared =
        { "game", "ai", "speed", "interface", "names", "map", "map_style", "video", "audio", "controls", "saves", "mods" };

    private static void EverySettingHasOneSection()
    {
        foreach (var definition in SettingsCatalog.All)
            Check(SettingsSections.Of(definition.Category) is not null,
                $"'{definition.Id}' is in a declared section ('{definition.Category}')");
        var hidden = SettingsCatalog.All.Where(d => SettingsSections.IsHidden(d.Category)).Select(d => d.Id).ToArray();
        Check(hidden.SequenceEqual(new[] { "smooth_ticks" }), "the only option not listed is the folded old switch: " + string.Join(", ", hidden));

        // One declaration per option across the base game's files: a second copy of an option was the
        // same option twice, the later file silently winning (clouds and mist, until 0.9.4).
        var declared = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(GameDataLoader.DataFolder("common", "settings"), "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
            foreach (var entry in document.RootElement.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object)
                {
                    if (!declared.TryGetValue(entry.Name, out var files)) declared[entry.Name] = files = new List<string>();
                    files.Add(Path.GetFileName(file));
                }
        }
        var twice = declared.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key + " in " + string.Join(" and ", pair.Value)).ToArray();
        Check(twice.Length == 0, "no option is declared in two files: " + string.Join("; ", twice));
        Check(declared.Count == SettingsCatalog.All.Count, $"every declared option is in the catalogue ({declared.Count})");
        Check(SettingsCatalog.Of("ai_aggression").Category == "ai" && SettingsCatalog.Of("ai_agreeableness").Category == "ai" &&
              SettingsCatalog.In("ai").Take(2).Select(d => d.Id).SequenceEqual(Dials),
            "the two dials open the section of the other governments");
        Check(SettingsCatalog.Of("map_clouds").Category == "map" && SettingsCatalog.Of("map_look").Category == "map_style" &&
              SettingsCatalog.Of("interface_scale").Category == "interface" && SettingsCatalog.Of("mouse_scheme").Category == "controls" &&
              SettingsCatalog.Of("autosave_interval").Category == "saves" && SettingsCatalog.Of("flag_fabric").Category == "names",
            "the map's layers, its look, the interface size, the mouse, the saves and the flags each sit with their kind");
        Check(SettingsCatalog.In("interface").First().Id == "language",
            "the language list heads the interface section, where the menus' language button opens it");
        // The apply order the start-up sweep relies on (SettingsApply runs every option in this order).
        int Order(string id) => SettingsCatalog.Of(id).Order;
        Check(Order("sim_tempo_preset") < Order("hours_per_tick") && Order("sim_tempo_preset") < Order("economy_tick_days") &&
              Order("sim_tempo_preset") < Order("ai_calm_cadence") && Order("map_look") < Order("map_political_fill") &&
              Order("graphics_quality") < Order("render_scale") && Order("ui_shell") < Order("interface_scale"),
            "a preset is applied before what it writes, a look before its colour fill, quality before scale, the layout before the size");
    }

    private static void TheContentsListEverySection()
    {
        var contents = SettingsSections.Contents();
        Check(contents.SequenceEqual(Declared), "the table of contents lists every section in order: " + string.Join(", ", contents));
        Check(contents.Where(c => c != SettingsSections.ModsId).All(c => SettingsCatalog.In(c).Any()),
            "every section in the table has something on its page");
        Check(SettingsCatalog.All.Where(SettingsCatalog.Shown).Where(d => !SettingsSections.IsHidden(d.Category))
                .All(d => contents.Contains(d.Category)),
            "every option this computer shows is reachable from the table of contents");
        Check(!contents.Contains(SettingsSections.HiddenId), "the hidden section is not in the table");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            foreach (var id in contents)
            {
                var section = SettingsSections.Of(id);
                Check(section.Name.Length > 0 && section.Description.Length > 0 && Loc.Has(section.Name) && Loc.Has(section.Description) &&
                      (language == "english" || Loc.Get(section.Name) != section.Name && Loc.Get(section.Description) != section.Description),
                    $"'{id}' has a name and a sentence in {language}: {Loc.Get(section.Name)}");
            }
            foreach (var id in Dials)
                Check(Loc.Has(SettingsCatalog.Of(id).Description) &&
                      (language == "english" || Loc.Get(SettingsCatalog.Of(id).Description).Contains("ты", StringComparison.Ordinal)),
                    $"{id}'s one line is translated in {language} (the player addressed as «ты» in Russian)");
        }
        Loc.Language = "english";

        // A mod's own page: an undeclared category is shown under its id after the declared ones.
        try
        {
            SettingsCatalog.Merge("{\"reach_option\":{\"category\":\"my_mod_page\",\"kind\":\"toggle\",\"order\":1,\"name\":\"Reach\"}}");
            var withMod = SettingsSections.Contents().ToList();
            Check(withMod.Contains("my_mod_page") && withMod.IndexOf("my_mod_page") > withMod.IndexOf("saves"),
                "a mod's undeclared section is listed after the game's own");
            SettingsSections.Merge("{\"my_mod_page\":{\"order\":150,\"name\":\"Reach page\",\"description\":\"A mod's page.\"}}");
            var declaredMod = SettingsSections.Contents().ToList();
            Check(declaredMod.IndexOf("my_mod_page") == declaredMod.IndexOf("game") + 1 &&
                  declaredMod.IndexOf("ai") == declaredMod.IndexOf("my_mod_page") + 1 &&
                  SettingsSections.Of("my_mod_page").Name == "Reach page",
                "a mod that declares its section places and names it (order 150: after Campaign, before the other governments)");
        }
        finally
        {
            SettingsCatalog.ResetCatalog();
            SettingsSections.ResetCatalog();
        }
    }

    private static void ThePlatformsSeeTheirOwn()
    {
        try
        {
            SettingsCatalog.TouchDevice = false;
            var pc = SettingsCatalog.In("video").Select(d => d.Id).Concat(SettingsCatalog.In("controls").Select(d => d.Id)).ToHashSet();
            Check(pc.Contains("window_mode") && pc.Contains("renderer") && pc.Contains("mouse_scheme") && !pc.Contains("rest_fps") &&
                  !pc.Contains("map_phone_ground"), "a computer lists the window, the renderer and the mouse, and no phone-only option");
            SettingsCatalog.TouchDevice = true;
            var phone = SettingsCatalog.In("video").Select(d => d.Id).Concat(SettingsCatalog.In("controls").Select(d => d.Id)).ToHashSet();
            Check(!phone.Contains("window_mode") && !phone.Contains("window_size") && !phone.Contains("renderer") && !phone.Contains("vsync") &&
                  !phone.Contains("mouse_scheme") && !phone.Contains("drag_threshold_px") && phone.Contains("rest_fps") &&
                  phone.Contains("map_camera_inertia"), "a phone lists its own frame rate and ground, and no window, renderer or mouse");
            Check(SettingsCatalog.In("interface").Any(d => d.Id == "phone_text_size") &&
                  SettingsSections.Contents().SequenceEqual(Declared), "a phone has the same table of contents, every section with something in it");
        }
        finally { SettingsCatalog.TouchDevice = false; }
    }

    private static void TheSearchFindsAcrossSections()
    {
        Loc.Language = "english";
        Check(SettingsSections.Search("").Count == 0 && SettingsSections.Search("   ").Count == 0, "an empty search finds nothing (the open section stays)");
        var aggressive = SettingsSections.Search("aggressiveness", Loc.Get);
        Check(aggressive.Count == 1 && aggressive[0].Section == "ai" && aggressive[0].Found.Any(d => d.Id == "ai_aggression"),
            "'aggressiveness' finds the dial in the section of the other governments");
        var clouds = SettingsSections.Search("cloud", Loc.Get);
        Check(clouds.Select(g => g.Section).SequenceEqual(new[] { "map", "map_style" }) &&
              clouds[0].Found.Any(d => d.Id == "map_clouds") && clouds[1].Found.Any(d => d.Id == "map_cloud_opacity"),
            "'cloud' finds the clouds on the map and their veil in the map's style, in the table's order");
        var drag = SettingsSections.Search("mouse drag", Loc.Get).SelectMany(g => g.Found).Select(d => d.Id).ToList();
        Check(SettingsSections.Search("AUTOSAVE", Loc.Get).SelectMany(g => g.Found).Any(d => d.Id == "autosave_interval") &&
              drag.Contains("drag_threshold_px") && drag.Contains("drag_threshold_ms") && !drag.Contains("edge_pan") &&
              SettingsSections.Search("mouse qwertyzzz", Loc.Get).Count == 0,
            "case does not matter, and every word must be found");
        Check(SettingsSections.Search("qwertyzzz", Loc.Get).Count == 0, "a search that matches nothing finds nothing");
        Loc.Language = "russian";
        var russian = SettingsSections.Search("сговорчивость", Loc.Get);
        Check(russian.Count == 1 && russian[0].Found.Single().Id == "ai_agreeableness", "a Russian screen finds a dial by its Russian name");
        Check(SettingsSections.Search("ai_aggression", Loc.Get).SelectMany(g => g.Found).Any(d => d.Id == "ai_aggression"),
            "a modder finds an option by its id in any language");
        Loc.Language = "english";
    }

    private static void TheDuplicatesAreFolded()
    {
        SettingsCatalog.Store(SmoothTimePacer.LegacySettingId, false);
        SettingsCatalog.Store(SmoothTimePacer.ModeSettingId, "adaptive");
        SmoothTimePacer.FoldLegacySetting();
        Check(SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId) == "off" &&
              SmoothTimePacer.ResolveMode(SettingsCatalog.Flag(SmoothTimePacer.LegacySettingId), SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId)) == SmoothTimeMode.Off,
            "a player who had switched smooth time off finds the profile at Off, and the game is not smoothing");
        SettingsCatalog.Store(SmoothTimePacer.ModeSettingId, "cinema_60fps");
        SmoothTimePacer.FollowChosenMode();
        Check(SettingsCatalog.Flag(SmoothTimePacer.LegacySettingId) &&
              SmoothTimePacer.ResolveMode(true, SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId)) == SmoothTimeMode.Cinema60Fps,
            "choosing a profile again turns the old switch back on behind it");
        SmoothTimePacer.FoldLegacySetting();
        Check(SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId) == "cinema_60fps", "with the old switch on, the fold leaves the profile alone");
        SettingsCatalog.Reset(SmoothTimePacer.LegacySettingId);
        SettingsCatalog.Reset(SmoothTimePacer.ModeSettingId);
        Check(SettingsCatalog.Of("map_clouds").Name == "Cloud layer" && SettingsCatalog.Of("map_mist").Category == "map",
            "clouds and mist are the one declaration that was already winning");
    }

    private static void OldCampaignValuesHold()
    {
        var campaign = new Campaign(20261207);
        SettingsCatalog.CurrentCampaign = () => campaign;
        try
        {
            foreach (var (text, expected) in new[] { ("2", 2f), ("0.25", 0.25f), ("1.35", 1.35f), ("1", 1f), ("9", 4f), ("0.1", 0.25f), ("NaN", 1f) })
            {
                campaign.Settings["ai_aggression"] = text;
                campaign.Settings["ai_agreeableness"] = text;
                Check(SettingsCatalog.Number("ai_aggression") == expected && SettingsCatalog.Number("ai_agreeableness") == expected,
                    $"a campaign that kept '{text}' reads {expected:P0}");
            }
            campaign.Settings.Remove("ai_aggression");
            SettingsCatalog.CurrentCampaign = null;
            SettingsCatalog.Store("ai_aggression", 3f);
            SettingsCatalog.CurrentCampaign = () => campaign;
            Check(SettingsCatalog.Number("ai_aggression") == 3f && campaign.Settings["ai_aggression"] == "3",
                "a campaign from before it kept the dial takes the menu's value then and keeps it");
            SettingsCatalog.Store("ai_aggression", 0.5f);
            SettingsCatalog.CurrentCampaign = null;
            Check(SettingsCatalog.Number("ai_aggression") == 3f, "a dial moved inside a campaign stays that campaign's");
        }
        finally
        {
            SettingsCatalog.CurrentCampaign = null;
            SettingsCatalog.Reset("ai_aggression");
            SettingsCatalog.Reset("ai_agreeableness");
        }
    }

    // ---- the readers in a real world ----------------------------------------------------------

    private static void TheRealReadersAtBothEnds(string folder)
    {
        var c = Campaign.CreateBootstrap(20261016);
        MapRasterCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var mapError), "the world map loads: " + mapError);
        c.AttachProvinceTopology(map);
        var all = c.Nations.Where(n => n.Population > 0 && !n.Landless && !n.IsHuman).ToArray();

        // War: a pair with something to gain, judged at every step of the dial.
        Nation watcher = null, target = null;
        foreach (var candidate in all)
        {
            if (c.Wars.Any(w => !w.Ended && w.Involves(candidate.Id))) continue;
            foreach (var mapIndex in CampaignDiplomacy.Neighbours(c, candidate.MapIndex))
            {
                var other = all.FirstOrDefault(n => n.MapIndex == mapIndex);
                if (other is null || CampaignDiplomacy.AtWar(c, candidate.Id, other.Id) ||
                    CampaignDiplomacy.Peek(c, candidate.Id, other.Id) is { Stance: DiplomaticStance.Allied }) continue;
                if (AiStatecraft.JudgeWarParts(c, candidate, other).Value > 0f) { watcher = candidate; target = other; break; }
            }
            if (watcher is not null) break;
        }
        Check(watcher is not null, "the world has a government with something to gain from a neighbour");
        var appetite = new List<float>();
        var worth = new List<float>();
        try
        {
            foreach (var dial in Ladder)
            {
                c.Defines.AiAggression = dial;
                appetite.Add(AiStatecraft.JudgeWarFor(c, watcher, target));
                var (value, _, parts, _) = AiStatecraft.JudgeWarParts(c, watcher, target);
                worth.Add(value);
                Check(float.IsFinite(appetite[^1]) && (dial == 1f) != parts.Any(p => p.Part == "aggressiveness setting"),
                    $"at {dial:P0} {watcher.Tag}'s case against {target.Tag} is a finite sum, with the setting as an item of it when it is not 100%");
            }
        }
        finally { c.Defines.AiAggression = 1f; }
        Check(appetite.Zip(appetite.Skip(1), (a, b) => b >= a).All(x => x) && appetite[^1] > appetite[0],
            $"war desire rises with aggressiveness from 25% to 400% ({string.Join(" < ", appetite.Select(a => a.ToString("0.00")))})");
        var one = worth[Array.IndexOf(Ladder, 1f)];
        Check(MathF.Abs(worth[^1] - 4f * one) < 0.01f * MathF.Max(1f, one) && MathF.Abs(worth[0] - 0.25f * one) < 0.01f * MathF.Max(1f, one),
            "what the war is worth is four times as much at 400% and a quarter at 25%: the end values are real");

        // Treaties: the asked government's willingness, from stubborn to pliable.
        var willing = new List<float>();
        try
        {
            foreach (var dial in Ladder)
            {
                c.Defines.AiAgreeableness = dial;
                willing.Add(AgreementSystem.Willingness(c, target, watcher, AgreementKind.NonAggressionPact, preview: true));
            }
        }
        finally { c.Defines.AiAgreeableness = 1f; }
        Check(willing.All(float.IsFinite) && willing.Zip(willing.Skip(1), (a, b) => b >= a).All(x => x) && willing[^1] > willing[0],
            $"{target.Tag}'s willingness to sign rises with agreeableness ({string.Join(" < ", willing.Select(w => w.ToString("0.00")))})");

        // A campaign saved with the old range's values opens with them.
        c.Settings["ai_aggression"] = "2";
        c.Settings["ai_agreeableness"] = "0.5";
        var saves = Path.Combine(folder, "saves");
        Directory.CreateDirectory(saves);
        SaveSystem.Save(saves, "old_values", c, "");
        var loaded = SaveSystem.Load(saves, "old_values", "");
        Check(loaded.Success, "a campaign with the old values saves and opens: " + loaded.Warning);
        SettingsCatalog.CurrentCampaign = () => loaded.Campaign;
        try
        {
            Check(SettingsCatalog.Number("ai_aggression") == 2f && SettingsCatalog.Number("ai_agreeableness") == 0.5f,
                "the opened campaign reads 200% and 50%, as it was saved");
        }
        finally { SettingsCatalog.CurrentCampaign = null; }
    }
}
