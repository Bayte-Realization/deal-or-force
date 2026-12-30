using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// What the game does about an option it recognises.
///
/// The screen is data and this is the other half of it. Kept apart from the drawing because
/// the two change for different reasons: adding a row to the screen is a line in a JSON
/// file, and teaching the game to obey a new one is a case here.
///
/// Every option is applied the moment it changes and again at startup, from the same code,
/// so there is no way for the screen and the running game to disagree about what is on.
/// </summary>
public partial class DealOrForceGame
{
    private bool _applyingEverySetting;

    /// <summary>Put every saved preference into effect. Called once, as the game comes up.</summary>
    private void ApplyAllSettings(bool preserveMap = false)
    {
        FollowLanguageCulture();
        _applyingEverySetting = true;
        try
        {
            foreach (var definition in SettingsCatalog.All)
            {
                // The map preference is for new games. Restoring a campaign must
                // not switch rasters or write its pack into that preference.
                if ((preserveMap || _campaign != null) && definition.Id == "map_pack") SyncMapPackSettingChoices();
                else ApplySetting(definition.Id);
            }
        }
        finally
        {
            _applyingEverySetting = false;
        }

        CountryNames.Refresh();
        _settingsNeedRestart = false;
    }

    /// <summary>
    /// Keep the interface thread's number and date formats, the engine's text locale, the layout
    /// direction and the language's typefaces in step with the language (InterfaceLanguage).
    /// </summary>
    private static void FollowLanguageCulture() => InterfaceLanguage.Follow();

    public void ApplySettingChoice(string id, string value)
    {
        Simulation.SettingsCatalog.Store(id, value);
        ApplySetting(id);
    }

    private void ApplySetting(string id)
    {
        // A naming option is not one of a fixed list. `country_name_<tag>` is however many
        // countries the base game and its mods argue about the name of, so it is matched by
        // its shape rather than by a case per country - which is what makes a mod able to
        // add one without touching this file.
        if (id.StartsWith(CountryNames.VariantPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (_applyingEverySetting) return;
            CountryNames.Refresh();
            RefreshLocalisedText();
            return;
        }
        SyncSmoothTimeSetting(id);
        switch (id.ToLowerInvariant())
        {
            // ---- the game ------------------------------------------------------------
            case "autosave_interval":
                if (_campaign is not null)
                    _campaign.Defines.AutosaveIntervalDays = Whole("autosave_interval");
                break;

            case "event_interval":
                if (_campaign is not null)
                    _campaign.Defines.EventIntervalDays = Whole("event_interval");
                break;

            case "ai_aggression":
                if (_campaign is not null)
                    _campaign.Defines.AiAggression = Math.Clamp(SettingsCatalog.Number("ai_aggression"), AiTemper.DialMinimum, AiTemper.DialMaximum);
                break;

            case "ai_agreeableness":
                if (_campaign is not null)
                    _campaign.Defines.AiAgreeableness = Math.Clamp(SettingsCatalog.Number("ai_agreeableness"), AiTemper.DialMinimum, AiTemper.DialMaximum);
                break;

            case "peace_by_provinces":
                if (_campaign is not null)
                    _campaign.Defines.PeaceWholeRegions = !SettingsCatalog.Flag("peace_by_provinces");
                break;

            case "ai_diplomacy_lod":
                if (_campaign is not null)
                    _campaign.Defines.AiDiplomacyLodMode = AiStatecraft.NormalizeDiplomaticLodMode(
                        SettingsCatalog.Chosen("ai_diplomacy_lod"));
                break;

            case "save_format":
                if (_campaign is not null)
                    // Text only when text was chosen. This read "anything but compressed", so an
                    // option the catalogue could not find (a mod's settings file that drops it, a
                    // catalogue that failed to load) came back as "" and switched every save to the
                    // large editable format without anybody having asked for it.
                    _campaign.Defines.SaveTextFormat = SettingsCatalog.Chosen("save_format") == "true";
                break;
            case "civil_wars_players":
                // A toggle is stored as a JSON boolean. Chosen only reads strings, so the
                // menu could show On while every new campaign still forbade the outbreak.
                if (_campaign is not null)
                    _campaign.Defines.CivilWarStrikesPlayers = SettingsCatalog.Flag("civil_wars_players");
                break;

            case "politics_players":
                // The same politics for a player's country as for the computer's (the parties design,
                // 1.5): elections' governments, GovernanceEvents, a successor's drift, a coup from abroad.
                if (_campaign is not null)
                    _campaign.Defines.PoliticsStrikesPlayers = SettingsCatalog.Flag("politics_players");
                break;

            case "real_party_names":
                // Templates of real parties (common/parties, "real": true) name parties only when on.
                if (_campaign is not null)
                    _campaign.Defines.RealPartyNames = SettingsCatalog.Flag("real_party_names");
                break;

            case "sim_tempo_preset":
                ApplyTempoPresetSetting(SettingsCatalog.Chosen("sim_tempo_preset"), applyAll: _applyingEverySetting);
                break;

            case "hours_per_tick":
                if (_campaign is not null)
                {
                    _campaign.Defines.HoursPerTick = Math.Clamp(Whole("hours_per_tick"), 1, 240);
                    _frameClock.Reset();
                    if (!_applyingEverySetting && _startupComplete) Refresh();
                }
                break;

            case "economy_tick_days":
                if (_campaign is not null)
                    _campaign.Defines.EconomyTickDays = Math.Clamp(Whole("economy_tick_days"), 1, 365);
                break;

            case "ai_calm_cadence":
                if (_campaign is not null)
                    _campaign.Defines.AiCalmCadenceDays = Math.Clamp(Whole("ai_calm_cadence"), 1, 365);
                break;

            case "map_pack":
                SyncMapPackSettingChoices();
                ApplyMapPackSetting(SettingsCatalog.Chosen("map_pack"));
                break;

            // `pause_on_event` and `confirm_declaration` are read where they are used
            // rather than pushed anywhere, because both are questions asked at the moment
            // something happens and there is nothing to keep in step.
            case "pause_on_event":
            case "confirm_declaration":
                break;

            // ---- the interface -------------------------------------------------------
            case "language":
                var language = SettingsCatalog.Chosen("language");
                if (language.Length > 0 &&
                    !string.Equals(language, Simulation.Loc.Language, StringComparison.OrdinalIgnoreCase))
                {
                    Simulation.Loc.Language = language;
                    SyncMapPackSettingChoices();
                    RefreshLocalisedText();
                    SyncPickerMapSelection();
                    SyncPickerTempoSelection();
                    SyncPickerMechanicsRow();
                    AlignPickerDrawerCaptions();
                    RefreshPickerLanguage();
                    if (_languageButton is not null && GodotObject.IsInstanceValid(_languageButton))
                    {
                        var caption = LanguageButtonLabel();
                        _languageButton.Text = caption;
                        _languageButton.SetMeta(LocAppliedMeta, caption);
                        LanguageRows.MarkMenuButton(_languageButton);
                    }
                }
                break;

            case "tooltip_width":
                Ui.TooltipMeasure = Math.Clamp(Whole("tooltip_width"), 32, 200);
                break;

            case "dim_behind_events":
                if (_eventVeil is not null)
                    _eventVeil.Visible = SettingsCatalog.Flag("dim_behind_events");
                break;

            case "region_names":
                if (_globe is not null) _globe.CountryLabelsEnabled = SettingsCatalog.Flag("region_names");
                RefreshMapVisualToggles();
                break;

            case "map_region_icons":
                if (_globe is not null) _globe.RegionIconsEnabled = SettingsCatalog.Flag("map_region_icons");
                break;
            case "city_names":
                if (_globe is not null) _globe.CityLabelsEnabled = SettingsCatalog.Flag("city_names");
                RefreshMapVisualToggles();
                break;

            case "movement_flags":
                // Every flag is asked for afresh on the next refresh, so the top bar, the
                // panels and the picker all change together.
                if (_campaign is not null && !_applyingEverySetting) Refresh();
                break;

            case "space_backdrop":
                if (_globe is not null)
                    _globe.SpaceBackdropEnabled = SettingsCatalog.Flag("space_backdrop");
                break;

            case "map_clouds":
                ApplyLegacyWeatherMaster();
                if (_globe is not null) _globe.CloudsShown = SettingsCatalog.Flag("map_clouds");
                RefreshWeatherToggles();
                RefreshMapVisualToggles();
                break;

            case "map_mist":
                ApplyLegacyWeatherMaster();
                if (_globe is not null) _globe.MistShown = SettingsCatalog.Flag("map_mist");
                RefreshWeatherToggles();
                RefreshMapVisualToggles();
                break;

            case "map_weather":
                ApplyLegacyWeatherMaster();
                RefreshWeatherToggles();
                RefreshMapVisualToggles();
                break;

            case "map_trade_traffic":
                if (_globe is not null) _globe.TradeTrafficShown = SettingsCatalog.Flag("map_trade_traffic");
                RefreshMapVisualToggles();
                break;

            case "map_event_pulses":
                if (_globe is not null) _globe.EventPulsesShown = SettingsCatalog.Flag("map_event_pulses");
                RefreshMapVisualToggles();
                break;

            case "map_smoothing":
                if (_globe is not null && _globe.MapSmoothing != SettingsCatalog.Flag("map_smoothing"))
                    ToggleMapSmoothing();
                break;

            case "projection":
                var flat = string.Equals(SettingsCatalog.Chosen("projection"), "flat",
                    StringComparison.OrdinalIgnoreCase);
                _globe?.SetFlatMap(flat);
                if (_globe is not null) RefreshProjectionControls(_globe.FlatProjection);
                break;

            // ---- what it looks like --------------------------------------------------
            case "map_camera_inertia":
                if (_globe is not null) _globe.CameraInertiaEnabled = SettingsCatalog.Flag("map_camera_inertia");
                break;
            case "show_country_tags":
                _globe?.RefreshCountryTagDisplay();
                Refresh();
                if (_mapSelectionOpen) ShowMapSelectionContent();
                break;
            case "map_look":
                Simulation.MapLook.SyncMoodDefaultFill(Simulation.SettingsCatalog.Chosen("map_look"));
                UpdateMapVignetteLook();
                _globe?.ApplyMapVisualStyle();
                break;
            case "map_political_fill":
                Simulation.PlayerSettings.Set(Simulation.MapLook.PoliticalFillCustomKey, true);
                _globe?.ApplyMapVisualStyle();
                break;
            case GlobePresentation.PhoneGroundSetting:
                _globe?.ApplyPhoneGroundSetting();
                break;
            case GlobePresentation.NightLightsSetting:
            case GlobePresentation.NightLampsSetting:
                _globe?.ApplyNightLightsSetting();
                break;
            case GlobePresentation.SeasonsSetting:
                _globe?.ApplySeasonsSetting();
                break;
            case "map_visual_style":
            case "map_cloud_opacity":
            case GlobePresentation.ReliefStrengthSetting:
            case "map_consistent_lighting":
            case "terrain_3d_relief":
                _globe?.ApplyMapVisualStyle();
                break;

            case "mouse_scheme":
            case "rmb_everywhere":
            case "edge_pan":
            case "drag_threshold_px":
            case "drag_threshold_ms":
                // Read live by ControlSchemeRules & QuickAmount everywhere buttons without restart.
                break;

            case "window_mode":
            case "window_size":
                if (_applyingEverySetting) ApplyStartupWindowMode();
                else if (!IsMobilePlatform) ApplyWindowMode(SettingsCatalog.Chosen("window_mode"));
                break;

            case "graphics_quality":
                // Automatic is the governor's to move; a named tier is the player's and stops it.
                RebuildQualityProfile();
                break;

            case var setting when CounterSizes.IsSizeSetting(setting):
                _globe?.ApplyCounterSize();
                break;

            case "map_motion_detail":
            case "render_scale":
            case "map_antialiasing":
            case "map_upscaling_mode":
            case "map_fsr_sharpness":
            case "map_nis_sharpness":
                // The profile owns the tier's share; this is the player's own multiplier on top.
                if (_globe is not null) _globe.ApplyQuality(_globe.Quality);
                break;

            case "vsync":
                if (!IsMobilePlatform)
                    DisplayServer.WindowSetVsyncMode(SettingsCatalog.Flag("vsync")
                        ? DisplayServer.VSyncMode.Enabled
                        : DisplayServer.VSyncMode.Disabled);
                break;

            // Only when the player changes it: the start-up sweep would put "automatic" back
            // over a renderer the start-up guard stepped down to on its own.
            case "renderer":
                if (!_applyingEverySetting && !IsMobilePlatform) GraphicsRenderer.Choose(this, SettingsCatalog.Chosen("renderer"));
                break;

            case "max_fps":
                _cachedMaxFps = -1;
                Engine.MaxFps = ResolveEffectiveMaxFps(Whole("max_fps"));
                break;

            case GraphicsPresets.DeviceSetting:
            case GraphicsPresets.LookSetting:
                if (_applyingEverySetting) break;
                var written = PresetRows.TakeChosen();
                foreach (var changed in written) ApplySetting(changed);
                // The rows below the sets show what the set has just written; the button that was pressed is one
                // of the rows, so the page is drawn again after its own press is over.
                if (written.Count > 0) Callable.From(() => { if (_settingsLayer is { Visible: true }) ShowSettingsCategory(_settingsCategory); }).CallDeferred();
                break;

            case "rest_fps":
            case "background_fps":
                _cachedMaxFps = -1;
                if (!GetWindow()?.HasFocus() == true)
                    ApplyBackgroundFrameRate();
                break;

            case "interface_scale":
                // Godot scales the whole content of the window for us, which is the only
                // way to do this that does not need every panel in the game to know about
                // it. The window itself is unchanged; the interface inside it grows - up to
                // the size at which the windows still have room (InterfaceScale).
                InterfaceScale.Apply(GetWindow());
                if (IsNewShellActive) LayoutNewShell();
                break;

            case DirectorSetting:
            case DirectorHoldSetting:
                ApplyDirectorCamera();
                break;

            case DispatchPrintStyle.Setting:
                RefreshDispatchPrints();
                break;

            case "ui_shell":
            case "ui_shell_next_hints":
            case "ui_shell_minimap":
            case "ui_shell_message_preset":
                ApplyUiShellSetting();
                break;

            // ---- sound ---------------------------------------------------------------
            case "volume_master":
            case "volume_music":
            case "volume_effects":
                ApplyVolumes();
                break;
            case "cabinet_effects":
                RefreshSoundRecordings();
                break;
        }
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationApplicationFocusOut)
        {
            RememberDesktopAbsence(Time.GetTicksMsec());
            ApplyBackgroundFrameRate();
        }
        else if (what == NotificationApplicationFocusIn)
        {
            RestoreForegroundFrameRate();
        }
        else if (what == NotificationApplicationPaused)
        {
            PlayerSettings.FlushPendingWrites();
            LeaveForBackground();
        }
    }

    private void SyncSmoothTimeSetting(string id)
    {
        var isMode = string.Equals(id, SmoothTimePacer.ModeSettingId, StringComparison.OrdinalIgnoreCase);
        var isLegacy = string.Equals(id, SmoothTimePacer.LegacySettingId, StringComparison.OrdinalIgnoreCase);
        if (!isMode && !isLegacy) return;
        // One setting since the sections (0.9.4): the switch is folded into the profile at start and
        // follows it after (SmoothTimePacer.FoldLegacySetting).
        if (_applyingEverySetting) SmoothTimePacer.FoldLegacySetting();
        else if (isMode) SmoothTimePacer.FollowChosenMode();
        _simRunner.SmoothMode = ActiveSmoothTimeMode();
        _simRunner.Pacer.Reset();
        _frameClock.Reset();
        if (!_applyingEverySetting && _startupComplete) UpdateSpeedButtons();
    }

    private void ApplyBackgroundFrameRate() => PaceBackgroundFrames();

    private void RestoreForegroundFrameRate() => PaceBackgroundFrames();

    private static string FormatMapPackLabel(MapPackEntry entry)
    {
        if (entry.IsShippedWorld && entry.Id == MapCatalog.StandardId) return Loc.Get("map_pack.world_standard");
        var name = entry.IsShippedWorld ? Loc.Get("map_pack." + OpeningMap.Family(entry.Id)) : entry.LocalizedName(Loc.Language);
        if (entry.CompiledProvinceCount <= 0) return name;
        return $"{name} ({entry.CompiledProvinceCount.ToString("N0", Loc.InterfaceCulture)})";
    }

    internal static void SyncMapPackSettingChoices()
    {
        var definition = SettingsCatalog.Of("map_pack");
        if (definition is null) return;
        var maps = MapCatalog.AvailableMaps;
        var playable = new List<MapPackEntry>();
        foreach (var entry in maps)
            if (entry.IsPlayable) playable.Add(entry);
        if (playable.Count == 0) return;

        definition.Values.Clear();
        definition.Labels.Clear();
        definition.LabelsAreLiteral = true;
        foreach (var entry in playable)
        {
            definition.Values.Add(entry.Id);
            definition.Labels.Add(FormatMapPackLabel(entry));
        }
    }

    private void ApplyTempoPresetSetting(string preset, bool applyAll)
    {
        var normalized = (preset ?? "").Trim().ToLowerInvariant();
        if (applyAll && (normalized.Length == 0 || normalized == "detailed"))
            return;

        var (hours, ecoDays, calmDays) = normalized switch
        {
            "balanced" => (6, 7, 14),
            "fast_mobile" => (12, 14, 30),
            "grand_rts" => (24, 30, 60),
            _ => (1, 7, 7)
        };

        if (!applyAll)
        {
            SettingsCatalog.Store("hours_per_tick", hours.ToString(CultureInfo.InvariantCulture));
            SettingsCatalog.Store("economy_tick_days", ecoDays.ToString(CultureInfo.InvariantCulture));
            SettingsCatalog.Store("ai_calm_cadence", calmDays.ToString(CultureInfo.InvariantCulture));
            if (!_campaignInProgress) PersistTempoSelection(normalized.Length > 0 ? normalized : "detailed");
        }
        if (_campaign is not null)
        {
            _campaign.Defines.HoursPerTick = hours; _campaign.Defines.EconomyTickDays = ecoDays; _campaign.Defines.AiCalmCadenceDays = calmDays;
            _frameClock.Reset(); if (!applyAll && _startupComplete) Refresh();
        }
        if (!applyAll && !_campaignInProgress) SyncPickerTempoSelection();

        SyncPickerTempoSelection();
    }

    private void ApplyMapPackSetting(string chosen)
    {
        var targetId = string.IsNullOrWhiteSpace(chosen) ? MapCatalog.StandardId : chosen.Trim();
        if (!MapCatalog.IsAvailable(targetId))
        {
            targetId = MapCatalog.StandardId;
            if (!string.Equals(chosen, targetId, StringComparison.Ordinal))
                SettingsCatalog.Store("map_pack", targetId);
        }
        // Only a new world can adopt a different grid. The country picker has
        // a separate path that rebuilds the campaign when the format changes.
        if (_campaign == null) MapCatalog.SetActiveMap(targetId);
        else if (_startupComplete && OpeningMap.Family(MapCatalog.ActiveMapId) != targetId) _settingsNeedRestart = true;
        SyncPickerMapSelection();
    }

    // The current base game has independent visual layers. A legacy mod may still declare
    // the old master; absence must mean "on", not Flag's missing-setting false fallback.
    private void ApplyLegacyWeatherMaster()
    {
        if (_globe is not null)
            _globe.WeatherEnabled = SettingsCatalog.Of("map_weather") is null || SettingsCatalog.Flag("map_weather");
    }

    private static int Whole(string id) =>
        int.TryParse(SettingsCatalog.Chosen(id), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : (int)MathF.Round(SettingsCatalog.Number(id));

    /// <summary>
    /// The window mode, which is a DisplayServer call and nothing else - so the main menu,
    /// which has no campaign behind it, applies it through the same code rather than a
    /// second copy that drifts.
    /// </summary>
    internal static bool IsMobilePlatform =>
        Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
        OS.HasFeature("mobile") || OS.HasFeature("android") || OS.HasFeature("ios") ||
        OS.GetName() is "Android" or "iOS";

    internal static int ResolveEffectiveMaxFps(int configuredMaxFps)
    {
        var clamped = Math.Max(0, configuredMaxFps);
        if (!IsMobilePlatform) return clamped;
        // Respect AndroidBootEntry's 60 FPS thermal cap unless a lower explicit mobile cap is chosen.
        return Platform.AndroidThermal.Budget.Limit(clamped, 0, 0, true, false);
    }

    /// <summary>
    /// The windowed size, "2560x1440", kept inside the screen the window is on and centred
    /// there. A size bigger than the screen is the screen's usable area.
    /// </summary>
    internal static void ApplyWindowSize(string size)
    {
        if (IsMobilePlatform) return;
        var parts = (size ?? "").ToLowerInvariant().Split('x');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height))
            return;
        var screen = DisplayServer.WindowGetCurrentScreen();
        var usable = DisplayServer.ScreenGetUsableRect(screen);
        width = Math.Clamp(width, 640, Math.Max(640, usable.Size.X));
        height = Math.Clamp(height, 360, Math.Max(360, usable.Size.Y));
        DisplayServer.WindowSetSize(new Vector2I(width, height));
        DisplayServer.WindowSetPosition(usable.Position + (usable.Size - new Vector2I(width, height)) / 2);
    }

    private static bool _startupWindowChecked;

    internal static void ApplyStartupWindowMode()
    {
        // The menu and campaign share the same OS window. Entering a scene
        // must not move the player's window or undo explicit launch options.
        if (_startupWindowChecked) return;
        _startupWindowChecked = true;
        if (IsMobilePlatform || Engine.IsEditorHint() || Engine.IsEmbeddedInEditor() ||
            DisplayServer.GetName() == "headless" ||
            DesktopWindowPolicy.LaunchControlsWindow(System.Environment.GetCommandLineArgs()) ||
            DesktopWindowPolicy.LaunchControlsWindow(OS.GetCmdlineArgs()) ||
            DesktopWindowPolicy.LaunchControlsWindow(OS.GetCmdlineUserArgs(), userArgs: true) ||
            DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized) return;
        ApplyWindowMode(SettingsCatalog.Chosen("window_mode"));
    }

    internal static void ApplyWindowMode(string mode)
    {
        if (IsMobilePlatform || Engine.IsEmbeddedInEditor() || DisplayServer.GetName() == "headless") return;
        var target = mode.ToLowerInvariant() switch
        {
            "fullscreen" => DisplayServer.WindowMode.ExclusiveFullscreen,
            "windowed" => DisplayServer.WindowMode.Windowed,
            _ => DisplayServer.WindowMode.Fullscreen
        };
        var current = DisplayServer.WindowGetMode();
        if (current != target)
        {
            // Godot 4.8 Windows sets the multi-window fullscreen offset only
            // when entering fullscreen from a non-fullscreen window.
            if (OS.GetName() == "Windows" && target != DisplayServer.WindowMode.Windowed &&
                current is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen)
                DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetMode(target);
        }
        bool borderless = target == DisplayServer.WindowMode.Fullscreen;
        if (DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.Borderless) != borderless)
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, borderless);
        if (target == DisplayServer.WindowMode.Windowed)
            ApplyWindowSize(SettingsCatalog.Chosen("window_size"));
    }
}
