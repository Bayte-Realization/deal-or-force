using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Godot presentation shell following the source GameHud/MainMenu information architecture.
/// Campaign rules remain engine-neutral and all mutations pass through campaign commands.
/// </summary>
public partial class DealOrForceGame : Control
{
    private int _workspaceStyleRevision;

    // Keep the last presentation on each reused control. A language, skin or
    // mobile text change must repaint it even if the displayed values are identical.
    private readonly record struct WorkspaceAppearance(int Style, int Language, Func<string, string, string> Adapter,
        int TipWidth, bool Touch, System.Globalization.CultureInfo Culture);
    private WorkspaceAppearance CurrentWorkspaceAppearance => new(_workspaceStyleRevision, Loc.Revision, Loc.TextAdapter,
        Ui.TooltipMeasure, Platform.PlatformProfile.Current?.IsTouchPrimary == true, System.Globalization.CultureInfo.CurrentCulture);
    private void InvalidateWorkspaceStyle() => _workspaceStyleRevision++;

    private Campaign _campaign;
    private GlobePresentation _globe = null!;
    private Control _menuLayer = null!;
    private Control _hudLayer = null!;
    private PanelContainer _sidePanel = null!;
    private Label _date = null!;
    private Label _identity = null!;
    private Label _identityTag = null!;
    private StatReadout _treasury = null!;
    private StatReadout _publicDebt;
    private StatReadout _balance = null!;
    private StatReadout _stability = null!;
    private StatReadout _manpower = null!;
    private StatReadout _inflation = null!;
    private StatReadout _gdp = null!;
    private StatReadout _population = null!;
    // The four currencies the war doctrines are paid in (MilitaryExperience, TacticalDoctrines,
    // StrategicDoctrines). Reserved on the bar from the first day the mechanic ships: they are
    // what a player watches while deciding which article to study next.
    private StatReadout _armyExperience;
    private StatReadout _airExperience;
    private StatReadout _navyExperience;
    private StatReadout _politicalPoints;
    private readonly Trend _treasuryTrend = new();
    private readonly Trend _gdpTrend = new();
    private readonly Trend _populationTrend = new();
    private readonly System.Collections.Generic.List<Button> _speedButtons = new();
    private readonly System.Collections.Generic.Dictionary<string, Button> _screenButtons = new();
    private Label _militarySpendingReadout = null!;
    private Label _sideTitle = null!;
    private Control _sideFlag;
    private Control _identityFlag;
    private Label _sideBody = null!;
    private VBoxContainer _sideDetail = null!;
    private HFlowContainer _sideLinks = null!;
    private HSlider _militarySpending = null!;
    private Button _pause = null!;
    private Button _mainProjectionButton = null!;
    private Button _languageButton = null!;
    private Button _smoothingButton = null!;
    private Label _navigationHint = null!;
    private Label _scenarioSummary = null!;
    private Nation _selectedNation;
    /// <summary>The frame's share of simulation and the time owed to it (SimulationFrameClock). Not saved.</summary>
    private readonly SimulationFrameClock _frameClock = new();
    private readonly Simulation.BackgroundSimRunner _simRunner = new();
    private Action _frameBeforeCall;
    private Func<bool, bool> _frameAfterCall;
    private int _speed = 1;
    private int _lastAutosaveDay = -1;
    private string _openScreen = "";

    /// <summary>
    /// Whether the campaign on the table is one somebody has actually been playing.
    ///
    /// The menu's globe is backed by a campaign too, so "is there a campaign" was never
    /// the question; the question is whether throwing it away would lose anything.
    /// </summary>
    private bool _campaignInProgress;
    private bool _pendingAutosave;
    private System.Threading.Tasks.Task _saveWarmupTask;

    private void ApplyDesktopCustomCursors()
    {
        // Touch/mobile screens have no hardware cursor; skip wasted PNG decode and upload on boot.
        if (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true) return;
        ApplyCustomCursors();
    }

    private void OnGameTreeExiting()
    {
        CloseRoomLink();
        InterfaceSkin.Changed -= InvalidateWorkspaceStyle;
        SpriteCatalog.Changed -= InvalidateWorkspaceStyle;
        Simulation.SpriteCatalog.Changed -= ForgetFlags;
        Simulation.FlagDesignCatalog.Changed -= ForgetFlags;
        UnregisterPlatformLifecycleHandlers();
        _shell?.Dispose();
        _simRunner.Dispose();
        Simulation.SeaLanes.ReleaseFor(_campaign?.ProvinceMap);
        // The next campaign rebinds every flag anyway. Drop the outgoing
        // campaign's previews before the menu's existing idle GC. Do not
        // dispose shared textures while outgoing controls still draw them.
        if (IsMobilePlatform && ReferenceEquals(FlagWorld, _campaign))
        {
            FlagWorldRef.SetTarget(null);
            ReleaseUiPreviewCaches(lowMemory: true);
            // Counter workers use their own copies. Retired CPU images need
            // not stay alive through the menu or the next country's opening.
            GlobePresentation.ClearFlagChipImages();
        }
    }

    private Action _pauseAutosaveHandler;
    private Action<bool> _memoryTrimHandler;

    /// <summary>
    /// The phone's lifecycle through one door (GodotPlatformBridge): when the app is backgrounded the
    /// suspend autosave is written first (LeaveForBackground: pause, then one atomic save to its own
    /// slot), and only then are decoded grids and the interface's preview caches let go.
    /// </summary>
    private void RegisterPlatformLifecycleHandlers()
    {
        _pauseAutosaveHandler ??= LeaveForBackground;
        _memoryTrimHandler ??= ReleaseUiPreviewCaches;
        Platform.GodotPlatformBridge.RegisterPauseAutosaveHandler(_pauseAutosaveHandler);
        Platform.GodotPlatformBridge.RegisterMemoryTrimHandler(_memoryTrimHandler);
    }

    private void UnregisterPlatformLifecycleHandlers()
    {
        Platform.GodotPlatformBridge.UnregisterPauseAutosaveHandler(_pauseAutosaveHandler);
        Platform.GodotPlatformBridge.UnregisterMemoryTrimHandler(_memoryTrimHandler);
    }

    /// <summary>
    /// The campaign and front menu share caches across scene changes. These previews
    /// can be loaded again on demand from the sprite catalogue.
    /// Controls still showing a texture keep their own reference to it.
    /// </summary>
    internal static void ReleaseUiPreviewCaches(bool lowMemory)
    {
        ForgetFlags();
        PortraitCache.Clear();
        PortraitCacheOrder.Clear();
        if (lowMemory || IsMobilePlatform) BuildingIconCache.Clear();
    }

    public override async void _Ready()
    {
        if (_menuWorkshopExit is not null)
        {
            SetProcess(false);
            SetProcessUnhandledInput(false);
            return;
        }
        try
        {
            InstallCampaignHost();
            await EnterFromFrontMenu();
        }
        catch (Exception exception)
        {
            // A setup or navigation failure must not leave the map as the
            // only surface. Failures inside the loading cover have their own UI.
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            GD.PushError($"[dof] campaign entry failed: {exception}");
            MainMenuScene.ReturnTo(GetTree());
        }
    }

    private void InstallCampaignHost()
    {
        Platform.GodotPlatformBridge.EnsureInitialized();
        ApplicationExit.Ensure(this);
        TreeExiting += OnGameTreeExiting;
        InterfaceSkin.Changed += InvalidateWorkspaceStyle;
        SpriteCatalog.Changed += InvalidateWorkspaceStyle;
        RegisterPlatformLifecycleHandlers();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        WrapGuard.Install(GetTree());
        InterfaceInteractionGuard.Install(GetTree());
        ButtonMotion.Install(GetTree());
        TouchSliderGuard.Install(GetTree());
        TooltipKeeper.Install(GetTree());
        MemoryCensus.InstallWatch(GetTree());
        if (Platform.PlatformProfile.Current?.IsMobile == true ||
            RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
        {
            GetViewport().UseHdr2D = false;
        }
        ControlSkin.Apply();
        ApplyDesktopCustomCursors();
        // A campaign's own options are read from whichever campaign is on screen now - asked
        // each time, so a loaded save or a new scenario is never answered for by the last one.
        Simulation.SettingsCatalog.CurrentCampaign = () => _campaign;
    }

    private Campaign _stepCompletionCampaign;
    private bool _bgHudRefreshDue;
    private ulong _lastBgLiveReadMsec;
    private int _deferredFencedReadFrames;
    private readonly CampaignHudThrottle _hudThrottle = new();

    private SmoothTimeMode ActiveSmoothTimeMode() =>
        SmoothTimePacer.ResolveMode(
            SettingsCatalog.Flag(SmoothTimePacer.LegacySettingId),
            SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId));

    private bool WantsBackgroundSimulation =>
        _campaign is not null &&
        !IsNetworkClient &&
        !_networkConnected &&
        // Compiled mods and workers run beside the background world (their day comes through
        // Campaign.SimulationStepHook); GDScript and Luau are engine objects and keep it on this thread.
        !_modLoader.NeedsMainThreadSimulation &&
        _campaign.ProvinceMap is not null;

    private void EnsureBackgroundSimSynced()
    {
        if (!WantsBackgroundSimulation)
        {
            if (_simRunner.Campaign is not null || _simRunner.IsActive)
                _simRunner.Stop();
            return;
        }
        var smoothMode = ActiveSmoothTimeMode();
        var policy = SmoothTimePacer.WorkerPolicy(smoothMode, _speed, _isMobileRuntime);
        Campaign.StageSliceMilliseconds = policy.StageSliceMs;
        _simRunner.SmoothMode = smoothMode;
        _simRunner.AdaptiveStepPacing = true;
        _simRunner.MobilePacing = _isMobileRuntime;
        _simRunner.MinSpeed5DayIntervalMs = 0.0;
        if (!ReferenceEquals(_simRunner.Campaign, _campaign) || !_simRunner.IsActive)
            _simRunner.Start(_campaign!);
        var desiredPaused = _simRunner.IsActive ? _simRunner.DesiredPaused : _campaign!.IsPaused;
        _simRunner.SyncClockState(desiredPaused, _speed);
    }

    private void DrainBackgroundSimUpdates()
    {
        if (!BackgroundOwnsWorld()) return;
        if (!_simRunner.DrainMainThreadUpdates(out var stepCompleted, out var _, out var pendingAutosave, out var fault))
            return;

        if (fault is not null)
        {
            _pendingAutosave = false;
            _simRunner.RunWrite(campaign =>
            {
                _frameClock.Reset();
                campaign.BlockSimulation(fault.Message, fault);
                DiagnosticLogs.Write("errors", "SIMULATION_STOPPED " + fault);
                var path = SaveSystem.WriteDiagnosticSnapshot(SaveRoot, campaign, fault.Message, fault);
                ShowCampaignFault(Simulation.Loc.Format(
                    "Simulation stopped at {0}. The last good save is unchanged. Load it before continuing.",
                    campaign.Date.Display()),
                    path, fault.Message);
            });
            return;
        }

        if (stepCompleted)
        {
            // Normal single-player SP runs without mods/MP have no CampaignStepCompleted side effects,
            // so we avoid blocking the Godot main thread with RunWrite on every midnight tick and let
            // the non-blocking _Process read window refresh the HUD smoothly without micro-freezes.
            // Mods had their day on the simulation thread already (SimulationStepHook); running
            // CampaignStepCompleted here as well would give them every day twice.
            if (_networkConnected || IsNetworkClient)
            {
                _simRunner.RunWrite(campaign =>
                {
                    CampaignStepCompleted(campaign);
                    if (campaign.SimulationFault.Length == 0)
                    {
                        _bgHudRefreshDue = false;
                        Refresh();
                    }
                });
            }
            else if (_campaign.SimulationFault.Length == 0)
            {
                _bgHudRefreshDue = true;
            }
        }
        if (pendingAutosave && _campaign.SimulationFault.Length == 0)
            _pendingAutosave = true;
    }

    private void BindStepCompletion()
    {
        // Every role can finish a staged step from a save or UI command. Mod hooks and
        // held network items must see that stable boundary exactly once, not an RPC loop.
        var campaign = _campaign;
        if (ReferenceEquals(campaign, _stepCompletionCampaign)) return;
        if (_stepCompletionCampaign is not null)
        {
            _stepCompletionCampaign.StepCompleted -= CampaignStepCompleted;
            _stepCompletionCampaign.SimulationStepHook = null;
        }
        _stepCompletionCampaign = campaign;
        if (campaign is null) return;
        campaign.StepCompleted += CampaignStepCompleted;
        campaign.SimulationStepHook = ModDayOnSimulationThread;
    }

    /// <summary>
    /// The compiled mods' day while the world runs in the background: on the simulation thread, inside
    /// its write window, once for every day that opens, the same boundary <see cref="CampaignStepCompleted"/>
    /// gives them when the main thread steps the world. A throw stops the world through the runner's fault
    /// path, as it does there.
    /// </summary>
    private void ModDayOnSimulationThread(Campaign campaign)
    {
        if (!ReferenceEquals(campaign, _campaign) || !campaign.StepOpensNewDay) return;
        _modLoader.OnDayAdvanced(campaign);
    }

    private void CampaignStepCompleted(Campaign campaign)
    {
        if (!ReferenceEquals(campaign, _campaign)) return;
        var wasApplying = _applyingNetworkCommand;
        _applyingNetworkCommand = true;
        try
        {
            // One hook for a newly opened day, including a day drained by saving.
            if (campaign.StepOpensNewDay) _modLoader.OnDayAdvanced(campaign);
        }
        catch (System.Exception exception) when (exception is not System.OutOfMemoryException && exception is not System.AccessViolationException)
        {
            _frameClock.Reset();
            campaign.BlockSimulation(exception.Message, exception);
            DiagnosticLogs.Write("errors", "SIMULATION_STOPPED " + exception);
            var path = SaveSystem.WriteDiagnosticSnapshot(SaveRoot, campaign, exception.Message, exception);
            ShowCampaignFault(Simulation.Loc.Format(
                "Simulation stopped at {0}. The last good save is unchanged. Load it before continuing.", campaign.Date.Display()),
                path, exception.Message);
            return;
        }
        finally { _applyingNetworkCommand = wasApplying; }
        if (IsNetworkClient) { ApplyDeferredNetworkCommands(); return; }
        if (_networkConnected && _networkIsHost && _networkGameStarted)
        {
            Rpc(nameof(ClientAdvanceNetworkHours), campaign.ElapsedHours, campaign.TickHours);
            BroadcastNetworkChecksum();
        }
    }

    private double _frameReportAccumulator;
    private int _frameReportFrames;
    private int _frameReportDay;
    private int _frameReportRebuilds;
    private int _frameReportRevision;

    private bool IsGlobeObscuredByFullCoverModal() =>
        _handoverLayer is { Visible: true } ||
        _pauseMenuLayer is { Visible: true } ||
        _settingsLayer is { Visible: true } ||
        _saveLoadLayer is { Visible: true } ||
        _mediaLibraryLayer is { Visible: true };

    private bool IsSystemModalBlockingCampaignInput() =>
        IsEscapeBlockedBySystemModal() || _eventLayer is { Visible: true };

    private bool IsEscapeBlockedBySystemModal() =>
        _pauseMenuLayer is { Visible: true } || _settingsLayer is { Visible: true } ||
        _saveLoadLayer is { Visible: true } || _networkLayer is { Visible: true } ||
        _handoverLayer is { Visible: true } || _pickerLayer is { Visible: true } ||
        _mediaLibraryLayer is { Visible: true } || _handbookLayer is { Visible: true } ||
        _peaceLayer is { Visible: true } || _peaceOfferLayer is { Visible: true } ||
        _defconLayer is { Visible: true };

    /// <summary>
    /// Which key was pressed, by where it is rather than by what it types.
    ///
    /// `Keycode` is the letter the current layout puts on the key, so with a Russian layout
    /// the key marked H types Р and every letter hotkey here - halt, the free camera, the
    /// plan shortcuts - silently did nothing for anybody playing in Russian. The physical
    /// code is the key's place on the board, which is what a hotkey means and what HOI4 uses.
    /// </summary>
    internal static Key Letter(InputEventKey key) =>
        key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;

    /// <summary>The same question for a key being held: its place on the board, whatever the layout.</summary>
    internal static bool Held(Key key) => Input.IsPhysicalKeyPressed(key) || Input.IsKeyPressed(key);

    /// <summary>The seed the next new world is built from. The same seed builds the same
    /// world - every war, every event, every crisis - which is the campaign's whole claim to
    /// being a simulation anybody can talk about. The picker can change it before a game
    /// starts; a save carries the seed of the world it came from.</summary>
    private int _campaignSeed = 20260830;

    /// <summary>The player typed this seed into the picker: build that world, roll nothing.</summary>
    private bool _campaignSeedChosen;

    // Consume a typed seed exactly once, whether the picker builds synchronously
    // or the first world is constructed by the background loader.
    private int TakeCampaignSeed()
    {
        if (!_campaignSeedChosen && SettingsCatalog.Flag("fresh_world_each_game"))
            _campaignSeed = CampaignSeedSelection.Roll();
        _campaignSeedChosen = false;
        if (_pickerSeed is not null) _pickerSeed.Text = _campaignSeed.ToString();
        _pickerScenarioEntry = null;
        return _campaignSeed;
    }

    private ScenarioEntry RequestedScenario(string[] roots)
    {
        if (MainMenuScene.Wanted is not (MenuIntent.NewCampaign or MenuIntent.Scenarios)) return null;
        _authorSelectedRoot = MainMenuScene.WantedAuthorRoot;
        var id = MainMenuScene.WantedScenarioId;
        if (id.Length == 0) return null;
        // Include author overrides alongside the packages chosen at the front menu.
        return ScenarioLibrary.Discover(roots, System.IO.Path.Combine(AuthorRoot, "scenarios"))
            .FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(Loc.Format("loading.scenario_missing", id));
    }

    private async System.Threading.Tasks.Task StartCampaignAsync()
    {
        var seed = TakeCampaignSeed();
        var roots = ScenarioRoots.ToArray();
        var startSwitches = _pickerMechanics.StartSwitches();
        var entry = _startupComplete ? null : RequestedScenario(roots);
        var workshop = !_startupComplete && MainMenuScene.Wanted == MenuIntent.Scenarios;
        using var catalogs = new ScenarioCatalogScope();
        OpeningMap.Select(entry, roots);
        var creation = System.Threading.Tasks.Task.Run(() => _modLoader.CreateWithUnitHistory(entry, () => entry is null
            ? Campaign.CreateBootstrap(seed, roots, startSwitches)
            : ScenarioLibrary.Create(entry, seed, startSwitches: startSwitches)));
        // A cancelled or failed cover must not release the scenario catalogues
        // while the worker is still changing them.
        if (!workshop) await System.Threading.Tasks.Task.WhenAll(creation, PrepareWhileCreatingWorld(creation));
        var built = await creation;
        BeginLoadingInstall(built, catalogs);
        await LoadingPhase("loading.bind_world", fast: true);
        if (entry is not null)
        {
            if (workshop) _workshopEntry = entry;
            _pickerScenarioEntry = entry.Id == "2024" && entry.WorldFile.Length == 0 ? null : entry;
            _campaignSeed = built.Seed;
            GD.Print($"[dof-boot] scenario={entry.Id} map={built.MapId}");
        }
        FinishStartCampaign(built, entry);
    }

    private void FinishStartCampaign(Campaign built, ScenarioEntry entry = null)
    {
        if (_simRunner.Campaign is not null || _simRunner.IsActive)
            _simRunner.Stop();
        if (_campaign is not null)
            _campaign.Changed -= Refresh;

        _campaign = built;
        ResetTrends();
        _lastAutosaveDay = -1;
        _campaignInProgress = false;

        // Day-zero proof that the emergent economy still reproduces the scenario's
        // authored 2024 figures. If this ever drifts, the calibration broke, not the map.
        GD.Print("[dof] " + Simulation.EconomySystem.LastCalibrationReport);
        if (IsInstanceValid(_scenarioSummary))
            _scenarioSummary.Text = Simulation.Loc.Format("{0} countries · {1} regions", _campaign.Nations.Count, _campaign.States.Count);
        BindCampaignMods(entry is null || (entry.WorldFile.Length == 0 && (entry.Id == "2024" || built.OwnWorld)));
        ApplyDesktopCustomCursors();

        // Every preference that reaches into the campaign, now that there is one.
        //
        // ApplyAllSettings runs once as the game comes up, and at that moment there is no
        // campaign for it to reach into - so every setting written as "if there is a
        // campaign, set this on it" was quietly doing nothing, and a fresh campaign got the
        // compiled defaults however the player had set the game up. The step length was the
        // visible half of that: choosing six hours changed nothing at all, because the
        // campaign that was about to be created had not been told.
        // Wait for WaitForMapPresentation() during initial boot so ApplyAllSettings() runs once
        // against the finished globe instead of twice back-to-back.
        if (_startupComplete) ApplyAllSettings();
        BindFlags(_campaign);
        BindCampaignCommandsAndFlags();
        _campaign.Changed += Refresh;
        _campaign.IsPaused = true;
        _selectedNation = _campaign.Player;
        _selectedState = _campaign.States.FirstOrDefault(state => state.NationMapIndex == _campaign.Player.MapIndex);
        _pickerNation = _campaign.Player;
        _globe.BindCampaign(_campaign);
        ResetStrategicAudioState();
        Refresh();
    }

    private void BindCampaignCommandsAndFlags()
    {
        ConsoleWorldCommands.BindWriteRunner(_campaign, RunConsoleWrite);
        Simulation.SpriteCatalog.Changed -= ForgetFlags;
        Simulation.SpriteCatalog.Changed += ForgetFlags;
        // A flag design saved in the editor, or a mod's designs re-read, changes which flag a
        // country flies exactly as a new picture would.
        Simulation.FlagDesignCatalog.Changed -= ForgetFlags;
        Simulation.FlagDesignCatalog.Changed += ForgetFlags;
    }

    private void BuildInterface(bool preserveMap)
    {
        // The stage that runs this takes ten and a half seconds of a fifteen-second load, and the
        // screens it builds are timed individually into the performance channel: a table beats an
        // opinion about which screen is the slow one. `state_affairs` alone is 1.2 s.
        var interfaceClock = System.Diagnostics.Stopwatch.StartNew();
        void Built(string name, System.Action build)
        {
            interfaceClock.Restart();
            build();
            Simulation.DiagnosticLogs.Write("performance",
                $"INTERFACE_PART part={name} ms={interfaceClock.Elapsed.TotalMilliseconds:F1}");
        }

        if (_modApi is null) Built("modding", InitializeModding);
        var background = new ColorRect
        {
            Color = Ui.Colour("surface.background"),
            MouseFilter = MouseFilterEnum.Ignore
        };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);

        Built("globe", () =>
        {
            _globe = new GlobePresentation();
            _globe.HasMapPlacementTool = () => _placingBuilding is not null || _placingRecruitmentTemplate is not null || _nuclearMapPickArmed;
            _globe.IsMapCovered = () => _isLoading || IsInstanceValid(_campaignFaultCanvas) ||
                EvaluateAnyShellModalOpen() && _pickerLayer is not { Visible: true };
            _modLoader.SetCrossoverPresentation = enabled => _globe.SetCrossoverPresentation(enabled);
            _globe.CountryPicked += OnCountryPicked;
            _globe.UnclaimedPicked += OnUnclaimedPicked;
            _globe.ArmyPicked += OnArmyPicked;
            _globe.FleetPicked += OnFleetPicked;
            _globe.NuclearFlashed += FlashScreen;
            _globe.SupportPicked += OnSupportPicked;
            _globe.SupportBoxPicked += OnSupportBoxPicked;
            _globe.SelectionBoxPicked += OnSelectionBoxPicked;
            _globe.BattlePicked += ShowBattleDetails;
            _globe.ArmiesBoxPicked += OnArmiesBoxPicked;
            _globe.ProvincesBoxSelected += OnRegionsBoxSelected;
            _globe.FleetsBoxPicked += OnFleetsBoxPicked;
            _globe.ProvinceCommanded += OnProvinceCommanded;
            _globe.IsDesktopArmyPointOrderArmed = () => _desktopArmyPointOrderArmed;
            _globe.DesktopArmyPointTargetPicked += OnDesktopArmyPointTarget;
            AddChild(_globe);
        });

        Built("menu", BuildMainMenu);
        // The country picker (2 980 ms) is built on first open, in OpenCountryPicker and
        // OpenLocalMultiplayer: a player who starts a campaign from a save never needs it.
        Built("hud", BuildHud);
        Built("movement", BuildMovementPanel);
        Built("audio", BuildStrategicAudio);
        Built("observer_hint", BuildObserverHint);
        // Non-boot modal and overlay screens (picker, settings, save_load, network, pause_menu,
        // free_camera, hotseat, world_curse, events, peace_offer, console) are built strictly
        // on demand via EnsureScreen(...) on first open so cold boot pays zero modal cost.

        // Last, because it reaches into everything the lines above have just built. From
        // here on the screen and the running game cannot disagree: both go through
        // ApplySetting, and this is the same call the screen makes when a row changes.
        ApplyAllSettings(preserveMap);
    }

    /// <summary>
    /// Screens that are built the first time somebody opens them, not at load.
    ///
    /// Every screen used to be constructed on the first frame of a campaign whether or not the
    /// player would ever open it, and the stage that did it took ten and a half seconds - a third
    /// of the whole load. The measurement named the two worst: the state-affairs workspace at
    /// 1 221 ms and production at 404 ms. Both are modal pages with a lot of rows and textures,
    /// both are reached by one button, and neither is needed to draw a map.
    ///
    /// The guard is a set rather than a null check because a layer that failed to build must not
    /// be built again on every open, and because the name says what it is at the call site.
    /// </summary>
    private readonly System.Collections.Generic.HashSet<string> _builtScreens =
        new(StringComparer.Ordinal);

    private void EnsureScreen(string key, System.Action build)
    {
        if (_builtScreens.Add(key)) build();
    }

    /// <summary>
    /// The heavy screens, built while the loading screen still covers the map. Built on first
    /// open, each froze the running game the first time a player reached for it - state affairs
    /// 0.7 s, production 0.4 s, the situation room 0.25 s, measured in the game. Under the
    /// loading screen the same second and a half is part of a wait nobody is playing through.
    /// </summary>
    private void PrebuildScreens()
    {
        if (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true) return;
        if (_campaign?.Player is null || _hudLayer is null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            EnsureScreen("state_affairs", BuildStateAffairsInterface);
            EnsureScreen("production", BuildProductionScreen);
            if (_situationLayer is null) BuildSituationRoom();
            WarmDiplomacyRows();
        }
        catch (Exception exception)
        {
            // Reported here; EnsureScreen does not retry a screen that failed, opened or not.
            Simulation.DiagnosticLogs.Write("errors", "PREBUILD " + exception.Message);
        }
        Simulation.DiagnosticLogs.Write("performance", $"PREBUILD_SCREENS ms={clock.Elapsed.TotalMilliseconds:F1}");
    }

    private void BuildHud()
    {
        _hudLayer = FullLayer("GameHud");
        _hudLayer.Visible = false;
        AddChild(_hudLayer);
        BuildMapVignette();
        BuildTopBar();
        BuildCampaignNavigation();
        BuildDossierSidePanel();

        BuildArmyPanel();
        // Every army as a card along the bottom of the map (ArmyBarUI).
        BuildArmyBar();
        BuildFleetPanel(_hudLayer);

        // Modal screens (peace, ledger, war_ledger, diplomacy, policy, trade, support,
        // research, doctrine, handbook, conflicts) are built on demand via EnsureScreen(...)
        // on first open so cold boot builds only the always-visible campaign HUD.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Timed(string name, System.Action build)
        {
            watch.Restart();
            build();
            Simulation.DiagnosticLogs.Write("performance",
                $"INTERFACE_BUILD screen={name} ms={watch.Elapsed.TotalMilliseconds:F1}");
        }

        Timed("map_controls", BuildMapControls);
        Timed("strategic_hud", BuildStrategicHud);
        Timed("new_shell", BuildNewShell);
        Resized += LayoutCampaignShell;
        LayoutCampaignShell();
        BuildControlsErgonomics();
    }

    private void BindTouchModeToShell()
    {
        if (_shell?.Context is not { } shellCtx) return;
        shellCtx.IsTouchMode = () => DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        shellCtx.GetTouchTapMode = () => _globe?.TouchAdapter?.ActiveMode ?? DealOrForce.Platform.TouchTapMode.Select;
        shellCtx.SetTouchTapMode = mode => _globe?.TouchAdapter?.SetTapMode(mode);
        shellCtx.PressTouchOrderMode = PressTouchOrderButton;
        shellCtx.IsAssaultPreview = () => PreviewingAssault;
        shellCtx.IsTouchStickyOrder = () => _globe?.TouchAdapter?.IsStickyOrder ?? false;
        shellCtx.PrefersStickyOrder = () => _globe?.TouchAdapter?.OneShotOrderMode == false;
        shellCtx.IsChoosingArmies = () => _rosterChoiceSource is not null;
        shellCtx.CanTouchMarch = () => _armyTapOrder is { Disabled: false } && _armyTapOrder.IsVisibleInTree();
    }

    private void BeginSession()
    {
        if (_campaign.IsHotseat) EnsureScreen("hotseat", BuildHotseatInterface);
        ResetControlsSessionState();
        _globe.HighlightNation(-1);
        _globe.ClearSelection();
        _globe.WakeGlobeRendering();
        _observerMode = _campaign.HumanSeats.Count == 0 && !_campaign.Nations.Any(n => n.IsHuman);
        ShowSessionHud();
        _campaign.IsPaused = true;
        _pause.Text = Tr("▶");
        StyleButton(_pause, true);
        UpdateHotseatHud();
        UpdateNetworkHud();
        if (_campaign.IsHotseat && !_networkConnected) ShowSeatHandover();
        _lastFastHudRefreshMsec = 0;
        // Only a camera still at a distance is moved: the country picker has already framed
        // whatever it was showing, and a session that begins from it keeps that view.
        PrepareCampaignEntryVisuals(frameOpeningView: _globe.TargetViewDistance > 10.0f);
        Refresh();
    }

    private void ShowSessionHud()
    {
        _pauseMenuLayer?.Hide();
        ClearEventWindow();
        _menuLayer.Hide();
        _pickerLayer?.Hide();
        _hudLayer.Show();
        CloseNewShellEconomyWorkspace();
        CloseNewShellWorkPanel(unpinnedOnly: false);
        _ledgerLayer?.Hide();
    }

    private void CloseSidePanel() => CloseSidePanel(dropRegionSelection: true);

    private void CloseSidePanel(bool dropRegionSelection)
    {
        // A region dossier is the only side panel that owns map ground. Closing it must take
        // the tint off that ground too; every other dossier leaves the map alone, and a panel
        // making way for the movement card keeps the region its actions are aimed at.
        var closeRegionSelection = dropRegionSelection &&
            (_regionControls is { Visible: true } || _selectedUnclaimed is not null);
        ForgetDossierReturn();
        _sidePanel.Visible = false;
        _globe.SetMapModeSubject(null);
        _openScreen = "";
        UpdateScreenButtons();
        _selectedArmy = null;
        _selectedArmies.Clear();
        _globe.SelectArmy(-1);
        if (closeRegionSelection) ClearRegionSelection();
    }

    private void OnCountryPicked(GlobePick pick)
    {
        if (_countryMapPick is { } editorPick) { editorPick(pick); return; }
        if (TryNuclearMapPick(pick) || TryConstructionMapPick(pick) || TryRecruitmentMapPick(pick)) return;
        PlayStrategicCue("map_select");
        if (_networkLayer is { Visible: true })
        {
            SelectNetworkCountry(pick.Nation, false);
            return;
        }
        RememberMapPick(pick);
        if (_pickerLayer is { Visible: true })
        {
            SetPickerNation(pick.Nation, false);
            UpdatePickerLocation(pick);
        }
        else if (_hudLayer.Visible) InspectCampaignPick(pick);
    }

    private void RememberMapPick(GlobePick pick)
    {
        _selectedUnclaimed = null;
        _selectedNation = pick.Nation;
        _selectedState = pick.State;
        _selectedProvinceId = pick.ProvinceId;
        _globe.ShownCountryId = pick.Nation?.Id ?? -1;
    }

    private void InspectCampaignPick(GlobePick pick)
    {
        if (_observerMode && pick.Nation is not null) WatchCountry(pick.Nation);
        if (TrySupportMapPick(pick)) return;
        QuickAmountManager.DismissAll();
        if (!_globe.CountrySelectionOnly && _selectedArmies.Count > 0 && !_globe.SupportCommandMode)
        {
            ShowCompactProvinceInfoPopover(pick);
            return;
        }
        ShowPickedRegion(pick);
        if (!_mapLeftClickInteractionEnabled || !_hudLayer.Visible) return;
        if (pick.Nation is { } other && other != _campaign.Player)
            ShowMapDiplomacyMenu(other, pick.PointerPosition ?? GetViewport().GetMousePosition());
    }

    private void ShowPickedRegion(GlobePick pick)
    {
        CloseCompactProvincePopover();
        RecordHistoryRegion(pick);
        _globe.SetMapModeSubject(pick.Nation);
        _selectedArmy = null;
        _selectedArmies.Clear();
        _globe.SelectArmy(-1);
        _openScreen = "";
        _sidePanel.Hide();
        SetArmyPanelVisible(false);
        UpdateScreenButtons();
        ShowMapSelection(pick);
    }

    private bool WorkerOwnsUpdates => BackgroundOwnsWorld() && !_campaign.AccessGate.IsWriterHeldByCurrentThread;

    private void TogglePause()
    {
        using var toggleTiming = FrameSeams.Hud("hud_toggle");
        if (_campaign is null || ClientClockBlocked("Only the host controls campaign time.")) return;
        bool worker = WorkerOwnsUpdates;
        bool paused = worker ? _simRunner.DesiredPaused : _campaign.IsPaused;
        ApplyCampaignClock(worker, !paused, pauseChanged: true);
    }

    /// <summary>
    /// What a key means to the clock: 1-8 for that speed, 9 for one step faster, -1 for one
    /// step slower, 0 for nothing. Read by the key's place on the board (the top row and the
    /// keypad alike), so it is the same key under a Russian layout as under an English one.
    /// </summary>
    private static int SpeedKey(InputEventKey key)
    {
        var place = key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;
        return place switch
        {
            Key.Key1 or Key.Kp1 => 1,
            Key.Key2 or Key.Kp2 => 2,
            Key.Key3 or Key.Kp3 => 3,
            Key.Key4 or Key.Kp4 => 4,
            Key.Key5 or Key.Kp5 => 5,
            Key.Key6 or Key.Kp6 => 6,
            Key.Key7 or Key.Kp7 => 7,
            Key.Key8 or Key.Kp8 => 8,
            Key.Equal or Key.Plus or Key.KpAdd => 9,
            Key.Minus or Key.KpSubtract => -1,
            _ => 0
        };
    }

    private void SetSpeed(int speed, bool resume = true)
    {
        if (_campaign is null || ClientClockBlocked("Only the host controls campaign speed.")) return;
        var maxSpeed = Math.Max(1, _campaign?.Defines?.MaxSpeed ?? 8);
        _speed = Mathf.Clamp(speed, 1, maxSpeed);
        bool worker = WorkerOwnsUpdates;
        bool paused = worker ? _simRunner.DesiredPaused : _campaign.IsPaused;
        ApplyCampaignClock(worker, paused && !resume, pauseChanged: paused && resume);
    }

    private bool ClientClockBlocked(string reason)
    {
        if (!IsNetworkClient) return false;
        _networkHudStatus.Text = Tr(reason);
        return true;
    }

    private void ApplyCampaignClock(bool worker, bool desiredPaused, bool pauseChanged)
    {
        _globe?.WakeGlobeRendering();
        if (worker) _simRunner.SetDesiredClockState(desiredPaused, _speed);
        else _campaign.IsPaused = desiredPaused;
        _frameClock.Reset();
        if (pauseChanged)
        {
            PlayStrategicCue(desiredPaused ? "game_pause" : "game_resume");
            _pause.Text = Tr(desiredPaused ? "▶" : "II");
            StyleButton(_pause, desiredPaused);
        }
        _lastFastHudRefreshMsec = 0;
        if (!worker) { Refresh(); return; }
        if (IsNewShellActive) _shell?.DatePlate.RefreshClock();
        _bgHudRefreshDue = true;
    }

    private void OnSpendingChanged(double value)
    {
        if (_campaign?.Player is null) return;
        if (WorkerOwnsUpdates)
        {
            _simRunner.RunWrite(_ => OnSpendingChanged(value));
            return;
        }
        _campaign.Commands.Enqueue(new SetMilitarySpendingCommand
        {
            IssuerId = _campaign.Player.Id,
            Value = (float)value
        });
        _campaign.Commands.ApplyAll(_campaign);
        _lastFastHudRefreshMsec = 0;
        Refresh();
        if (_openScreen == "Military") OpenScreen("Military");
    }

    /// <summary>
    /// A world line in the right rail flies the camera to the same place a map ring would.
    /// It stays silent. The world writes several of these a day, and a cue on each one
    /// is noise, not news.
    /// </summary>
    private void FocusNews(NewsFeed.Line line)
    {
        if (_campaign is null || _globe is null) return;
        if (!WorldPlaces.TryOf(_campaign, line.ActorId, line.TargetId, line.Kind, out var latitude, out var longitude)) return;
        _globe.FocusOn(latitude, longitude, 5.5f);
        _globe.WakeGlobeRendering();
        PlayStrategicCue("map_focus");
    }

    private bool FocusNationCapital(Nation nation, float? distanceOverride = null)
    {
        if (_campaign is null || _globe is null || nation is null) return false;
        if (!TryCapitalView(_campaign, nation, out var centre)) return false;
        var (lat, lon, dist) = centre;
        if (distanceOverride is float requested) dist = requested;
        _globe.FocusOn(lat, lon, dist);
        _globe.WakeGlobeRendering();
        return true;
    }

    private static bool TryCapitalView(Campaign campaign, Nation nation, out (float, float, float) view)
    {
        float lat = nation.CapitalLatitude, lon = nation.CapitalLongitude;
        bool hasSeat = false;
        var states = 3;
        if (campaign.TryEnterRead(50, true))
        {
            try
            {
                if (CapitalCore.HasSeat(campaign, nation))
                {
                    lat = CapitalCore.EffectiveLatitude(campaign, nation);
                    lon = CapitalCore.EffectiveLongitude(campaign, nation);
                    hasSeat = true;
                }
                states = 0;
                foreach (var state in campaign.States)
                {
                    if (state.NationMapIndex != nation.MapIndex) continue;
                    if (++states > 5) break;
                }
            }
            finally { campaign.ExitRead(); }
        }
        view = (lat, lon, states switch { <= 2 => 6.5f, <= 5 => 7.3f, _ => 8.4f });
        if (!float.IsFinite(lat) || !float.IsFinite(lon)) return false;
        return hasSeat || MathF.Max(MathF.Abs(lat), MathF.Abs(lon)) > .001f;
    }

    private Control FullLayer(string name)
    {
        var layer = new Control { Name = name, MouseFilter = MouseFilterEnum.Ignore };
        layer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return layer;
    }

    internal enum PanelSurface
    {
        Dossier,
        Command,
        // Horizontal HUD bars use the same artwork as command panels, but need a
        // much smaller nine-slice border. The full 48 px frame cannot fit into a
        // 44-84 px strip and collapses its centre/background.
        CommandStrip,

        /// <summary>
        /// The game has stopped to say something. An event, a settlement put to you, a
        /// question with no map behind it - the only windows that are allowed to look like
        /// an interruption, because they are one.
        /// </summary>
        Modal
    }


    private static StyleBox PanelStyle(PanelSurface surface, bool inCampaign = false) =>
        CampaignChromeRenderer.PanelStyle(surface, inCampaign, out _, out _);

    private PanelContainer TexturedPanel(Node parent, PanelSurface surface = PanelSurface.Dossier)
    {
        var panel = new PanelContainer { ClipContents = true };
        var inCampaign = _hudLayer is not null && (parent == _hudLayer || _hudLayer.IsAncestorOf(parent));
        panel.SetMeta("skin_panel_surface", (int)surface);
        panel.SetMeta("skin_campaign_surface", inCampaign);
        panel.AddThemeStyleboxOverride("panel",
            CampaignChromeRenderer.PanelStyle(surface, inCampaign, out var stock, out var plate));
        parent.AddChild(panel);
        CampaignChromeRenderer.DressPanel(panel, surface, stock, plate);
        if (!inCampaign) AttachMenuEdge(panel, surface);
        if (surface is PanelSurface.Modal or PanelSurface.Dossier)
            panel.VisibilityChanged += () => AnimateArrival(panel);
        return panel;
    }

    private static void AttachMenuEdge(PanelContainer panel, PanelSurface surface)
    {
        var edge = new Panel { Name = "ShellEdge", MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None };
        edge.AddThemeStyleboxOverride("panel", ShellEdgeStyle());
        panel.AddChild(edge);
        panel.MoveChild(edge, 1);
        if (surface is PanelSurface.Modal or PanelSurface.Dossier &&
            panel.GetNodeOrNull<MenuChromeBrassFrame>("MenuChromeBrassFrame") is null)
            panel.AddChild(new MenuChromeBrassFrame { Name = "MenuChromeBrassFrame" });
    }

    private static void AnimateArrival(Control panel) => CampaignChromeRenderer.AnimateArrival(panel);
    private VBoxContainer PanelRows(PanelContainer panel, int horizontal, int vertical, int separation) =>
        CampaignChromeRenderer.PanelRows(panel, horizontal, vertical, separation);
    private static VBoxContainer ScrollingRowsIn(VBoxContainer rows, string name) =>
        CampaignChromeRenderer.ScrollingRowsIn(rows, name);
    private VBoxContainer ScrollablePanelRows(PanelContainer panel, int horizontal, int vertical, int separation) =>
        CampaignChromeRenderer.ScrollablePanelRows(panel, horizontal, vertical, separation);
    private MarginContainer Margin(Container parent, int horizontal, int vertical) =>
        CampaignChromeRenderer.Margin(parent, horizontal, vertical);

    /// <summary>Localised text helper. Every static caption in the UI goes through Title
    /// or ActionButton, so translating the game is these two lookups rather than 300 call
    /// sites - and an untranslated string still renders as its English source.</summary>
    internal static string Tr(string text) => Simulation.Loc.Get(text);

    /// <summary>
    /// A label that will never wrap, for a crowded row.
    ///
    /// The single most repeated layout bug in this interface, three times now: `Title`
    /// wraps by default, which is right for a paragraph and catastrophic in an HBox where
    /// something else already claims the width. The label gets no width of its own, wraps to
    /// one character per line, and turns a two-line card into one the height of the panel.
    /// Anything sharing a row with an ExpandFill sibling goes through this.
    /// </summary>
    private static Label Fixed(Label label, float minimumWidth = 0f)
    {
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.ClipText = true;
        label.VerticalAlignment = VerticalAlignment.Center;
        if (minimumWidth > 0f) label.CustomMinimumSize = new Vector2(minimumWidth, 0);
        return label;
    }

    public static string TranslateOpinionDriver(string source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        var paren = source.LastIndexOf(" (x", StringComparison.Ordinal);
        if (paren > 0 && source.EndsWith(")"))
            return Tr(source.Substring(0, paren)) + source.Substring(paren);
        return Tr(source);
    }

    private static Label Title(string text, int size, Color color, bool upper = false)
    {
        // One door for type. Every title in the game comes through here, so the scale and the
        // two faces are applied once instead of in six hundred call sites: an arbitrary size
        // is snapped to the nearest step, a heading-sized step is set in the display face, and
        // an upper-case micro-label gets the letter spacing capitals need.
        //
        // Capitals are recognised, not only requested. Half of the interface's section labels
        // were written as "POSTURE" in the source and never passed `upper`, so they were set in
        // crowded capitals with no tracking - the single loudest "made in a hurry" signal a dark
        // interface can send. Asking whether the text is already in capitals costs one pass and
        // fixes every one of them at once.
        var caps = upper || LooksUppercase(text);
        var step = Ui.TypeStep(size);
        var label = new Label
        {
            Text = upper ? Tr(text).ToUpper(Loc.Culture) : Tr(text),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        label.SetMeta(LocSourceMeta, text);
        if (caps) label.SetMeta(LocUpperMeta, true);
        label.SetMeta(LocAppliedMeta, label.Text);
        label.AddThemeFontSizeOverride("font_size", Ui.Text(step));
        if (caps) label.AddThemeFontOverride("font", Ui.Tracked());
        else if (step >= Ui.DisplayThreshold)
            // A big heading is set in the serif, and a big figure is not: digits in a serif
            // read as a quotation, digits in the tabular face read as a measurement.
            label.AddThemeFontOverride("font", FigureLike(label.Text) ? Ui.NumberFont : Ui.DisplayFont);
        label.AddThemeColorOverride("font_color", color);
        var colourToken = Ui.ColourToken(color);
        if (colourToken.Length > 0)
        {
            label.SetMeta("skin_label_colour", colourToken);
            label.SetMeta("skin_label_applied", color);
        }
        return label;
    }

    /// <summary>Whether a string is already set in capitals: two letters or more, none of them small.</summary>
    private static bool LooksUppercase(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var letters = 0;
        foreach (var character in text)
        {
            if (!char.IsLetter(character)) continue;
            letters++;
            if (char.IsLower(character)) return false;
        }
        return letters >= 2;
    }

    /// <summary>
    /// Whether a string is a figure rather than a word: digits, signs, separators and a unit.
    /// Used only to choose a face, never to change what is written.
    /// </summary>
    private static bool FigureLike(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var figures = 0;
        var letters = 0;
        foreach (var character in text)
        {
            if (char.IsDigit(character)) figures++;
            else if (char.IsLetter(character)) letters++;
        }
        return figures > 0 && letters <= 2;
    }

    private int _fontThemeRevision;
    private void ApplyDeclaredFont() => _fontThemeRevision = PresentationFonts.ApplyTheme(this);

    /// <summary>
    /// The declared identity as a dossier line: the name, and the exact share of the country
    /// that stands behind it - the number the declaration is judged by.
    /// </summary>
    private string StateIdentityShareLine(Nation nation, bool religion)
    {
        var caption = Simulation.StateIdentity.Caption(_campaign, nation, religion);
        if (caption == Tr("none declared")) return caption;
        var share = religion
            ? Simulation.StateIdentity.ReligionShare(_campaign, nation, nation.DeclaredReligion)
            : Simulation.StateIdentity.CultureShare(_campaign, nation, nation.DeclaredCulture);
        return Simulation.Loc.Format("{0} · {1:0.0%} of the country", caption, share);
    }

    /// <summary>
    /// The picture the game means by a name. The path the interface was written against is
    /// passed as the fallback, so a mod that removes a declaration loses its own override
    /// rather than leaving the player with an empty frame.
    /// </summary>
    private static Texture2D Art(string sprite, string shipped) => CampaignChromeRenderer.Art(sprite, shipped);
    private static Color ArtColour(string sprite, string token) => CampaignChromeRenderer.ArtColour(sprite, token);
    private static void ReserveButtonIconSpace(Button button) => CampaignChromeRenderer.ReserveButtonIconSpace(button);
    private const string LocSourceMeta = CampaignChromeRenderer.LocSourceMeta;
    private const string LocAppliedMeta = CampaignChromeRenderer.LocAppliedMeta;
    private const string LocUpperMeta = CampaignChromeRenderer.LocUpperMeta;
    private const string LocHintMeta = CampaignChromeRenderer.LocHintMeta;
    private const string LocTipMeta = CampaignChromeRenderer.LocTipMeta;
    private const string LocTipAppliedMeta = CampaignChromeRenderer.LocTipAppliedMeta;

    private Button ActionButton(string text, System.Action callback, float width, float height, bool primary = false, string iconPath = "")
    {
        var button = CreateActionButton(text, callback, new Vector2(width, height), iconPath);
        ApplyActionStyle(button, primary);
        return button;
    }

    private Button MenuActionButton(string text, System.Action callback, float width, float height)
    {
        var button = CreateActionButton(text, callback, new Vector2(width, height));
        // A menu plate supplies its own styles, but an automatically sized
        // caption still needs the campaign font and margins for measurement.
        if (button.HasMeta("icon_caption_minimum")) ApplyActionStyle(button, false);
        else ButtonFocusPresentation.Style(button, false);
        return button;
    }

    private Button CreateActionButton(string text, Action callback, Vector2 size, string iconPath = null)
    {
        var button = new Button { Text = Tr(text), CustomMinimumSize = ActionSize(text, size) };
        button.SetMeta(LocSourceMeta, text);
        button.SetMeta(LocAppliedMeta, button.Text);
        var icon = ActionIconPath(text, iconPath);
        if (!string.IsNullOrWhiteSpace(icon) && ResourceLoader.Exists(icon))
        {
            button.Icon = GD.Load<Texture2D>(icon);
            button.ExpandIcon = true;
            button.AddThemeConstantOverride("icon_max_width", (int)Mathf.Clamp(button.CustomMinimumSize.Y * .62f, 14f, 28f));
            if (size.X <= 0f && button.Text.Length > 0) button.SetMeta("icon_caption_minimum", true);
        }
        button.Pressed += () => { PlayStrategicCue("ui_select"); callback(); };
        return button;
    }

    private static Vector2 ActionSize(string text, Vector2 size)
    {
        if (text != "×" || size.X < 30f || size.Y < 28f) return size;
        if (Platform.PlatformProfile.Current is not { IsTouchPrimary: true } touch) return size;
        var side = touch.RecommendedCloseButtonPx;
        return new Vector2(MathF.Max(size.X, side), MathF.Max(size.Y, side));
    }

    private static string ActionIconPath(string text, string requested)
    {
        if (!string.IsNullOrWhiteSpace(requested)) return requested;
        var role = CampaignUiCatalog.ActionIcon(text);
        return role.Length == 0 ? "" : SpriteCatalog.TextureOf("icon_" + role, $"res://game/gfx/interface/icons/icon_{role}.png");
    }

    private static void ApplyActionStyle(Button button, bool primary)
    {
        StyleButton(button, primary);
        button.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep(button.CustomMinimumSize.Y >= 42 ? 15 : 13)));
        if (button.HasMeta("icon_caption_minimum")) ReserveButtonIconSpace(button);
    }

    /// <summary>
    /// Give a text field a placeholder that survives a change of language. The sweep
    /// knows about a Label's text and a Button's; a placeholder is neither, which is why
    /// the country picker still said "Search countries or tags" to a Russian player.
    /// </summary>
    private static LineEdit Placeholder(LineEdit field, string source)
    {
        field.SetMeta(LocHintMeta, source);
        field.PlaceholderText = Tr(source);
        return field;
    }

    /// <summary>Give a control a tooltip that survives a change of language.</summary>
    private static T Tip<T>(T control, string source) where T : Control
    {
        control.SetMeta(LocTipMeta, source);
        control.TooltipText = Ui.Tip(source);
        control.SetMeta(LocTipAppliedMeta, control.TooltipText);
        return control;
    }

    /// <summary>Re-translate every caption still showing its own translation, in place.</summary>
    /// <summary>
    /// Put the whole game into the language that has just been chosen.
    ///
    /// The tree walk below handles every caption that was built from a key, which is most of
    /// them. What it cannot reach is anything whose text is not a key any more: the names
    /// written across the MAP, which are three-dimensional text built once and left; and the
    /// items of a dropdown, which carry no meta for the walk to find. Both are listed here
    /// by hand, because there is no way to find them automatically and a half-translated
    /// game is worse than an untranslated one.
    /// </summary>
    private void RefreshLocalisedText()
    {
        RefreshLocalisedText(this);
        if (_shownEvent != null) RefreshEventInterface();
        UpdateMapModeButtons(_activeMapMode);
        LayoutCampaignNavigation();
        _strategicHudFingerprint = int.MinValue;
        RefreshTranslatedAlerts();
        RefreshSituationDesk();
        RefreshStrategicHud();
        RefreshNewShellLocalised();
        if (_hudLayer is { Visible: true } && _militarySpending is not null && _campaign?.Player is { } player)
            RefreshTopBar(player);
        if (_mediaButton is not null) _mediaButton.AccessibilityName = Tr("Soundtrack player");

        _globe?.RefreshCountryNames();
        RefreshTranslatedWorkspaces();
        RefreshTranslatedPanels();
    }

    private void RefreshTranslatedAlerts()
    {
        if (_campaign is null || _hudLayer is not { Visible: true }) return;
        // Paused worlds have no next day to replace cached, formatted alert captions.
        if (!IsNewShellActive) RefreshWorldStrip();
        if (IsNewShellActive && _situationLayer is not { Visible: true }) return;
        if (_campaign.Player is not null) RefreshSituationRoom(force: true);
        else RefreshCampaignAlerts(Array.Empty<SituationItem>());
    }

    private void RefreshTranslatedWorkspaces()
    {
        // Dropdowns. An OptionButton item is a plain string with nothing attached, so each
        // list is re-filled by whoever owns it.
        RefreshBuildingPicker();
        if (_sovereignFinanceLayer is { Visible: true }) RefreshSovereignFinanceWorkspace();
        if (_policyLayer is { Visible: true }) { BuildPolicyTarget(); RebuildPolicyList(); _policyBuiltDay = -1; RefreshPolicyWorkspace(); }
        if (_diplomacyLayer is { Visible: true })
        {
            RebuildDiplomacyList(force: true);
            ForceDiplomacyRefresh();
        }
        if (_supportLayer is { Visible: true }) RefreshSupportScreen();
        if (_stateAffairsLayer is { Visible: true }) RefreshStateAffairs();
        if (_peaceLayer is { Visible: true })
        {
            RecaptionSubjectTerms();
            RefreshPeaceConference();
        }
    }

    private void RefreshTranslatedPanels()
    {
        if (_settingsLayer is { Visible: true }) ShowSettingsCategory(_settingsCategory);
        if (_saveLoadLayer is { Visible: true }) RefreshSaveSlots();
        if (_armyPanel is { Visible: true }) RefreshArmyPanel();
        if (MapSelectionShowing) ShowMapSelectionContent();

        if (_campaign is not null && _dossierScreen == "Economy") ShowEconomyScreen();
        if (_campaign is not null && _dossierScreen == "Decisions" && _dossierTab == "Decisions")
            RefreshAgendaLanguage();
    }

    private static void RefreshLocalisedText(Node node) => CampaignChromeRenderer.RefreshLocalisedTextTree(node);

    /// <summary>
    /// Paint one button as ordinary or accented. Split out of button construction because
    /// accent is not a fixed property of a button any more: the speed the campaign is
    /// running at and the screen that is open are both shown by lighting the control that
    /// represents them, which means re-painting a button that already exists.
    /// </summary>
    internal static void StyleButton(Button button, bool primary)
    {
        button.SetMeta(CampaignButtonSkin.PrimaryMeta, primary);
        // A window head's own cross and "?" keep the shell's square well whoever repaints them.
        if (button.HasMeta(CornerGlyphMeta)) { StyleCornerGlyph(button); return; }
        // A single theme notification for the completed style. Reading the
        // applied colour before EndBulkThemeOverride could return the old one.
        button.BeginBulkThemeOverride();
        try { CampaignButtonSkin.Apply(button, primary); }
        finally { button.EndBulkThemeOverride(); }
        CampaignButtonSkin.RecordColour(button);
    }
}
