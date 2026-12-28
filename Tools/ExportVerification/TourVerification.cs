using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// `--verify-tour-only`: what a player sees, photographed, and then the time run at the top speed with the log
    /// naming what held the long frames. The pictures are the winter map from four heights, a movement's card and the
    /// list of them, the display settings with their ready sets, the scenario window; the run is
    /// DOF_TOUR_SECONDS seconds (90) of a watched world at speed 8.
    /// </summary>
    private async Task VerifyTour(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("The tour stores settings: it requires an isolated documents profile.");
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        // DOF_TOUR_LANGUAGE=russian: the photographs in that language.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is { Length: > 0 } language)
        {
            SettingsCatalog.Store("language", language);
            game.Call("ApplySetting", "language");
        }
        await Wait(.3);
        // DOF_TOUR_SCENARIO=1986: that scenario from the scenario window to its opening day (ScenarioTourVerification.cs).
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SCENARIO") is { Length: > 0 } scenario)
        {
            await TourScenario(game, scenario.Trim());
            return;
        }
        // DOF_TOUR_SCREENS=1 (or a comma list of OpenScreen names): every workspace of a played country
        // (DOF_TOUR_PLAY, KOR by default) photographed in turn on the new shell - the menus side by side,
        // which is how one style for all of them is checked (5 December 2026).
        // DOF_TOUR_MODWINDOW=<built mod folder>: a compiled mod's window, opened, measured and pressed.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_MODWINDOW") is { Length: > 0 } modWindow)
        {
            await TourModWindow(game, modWindow);
            return;
        }
        // DOF_TOUR_PROCLAIM=<formable id>: the corner's flag after a proclamation (SpaceFitVerification.cs).
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_PROCLAIM") is { Length: > 0 } proclaimed)
        {
            await TourProclaimedFlag(game, proclaimed);
            return;
        }
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SCREENS") is { Length: > 0 } screens)
        {
            await TourScreens(game, screens);
            return;
        }
        // DOF_TOUR_PLAY=KOR (or 1 for the country the probe starts with): that country played on the
        // opening day, its alert list photographed in both shells and every row's words logged.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_PLAY") is { Length: > 0 } played)
        {
            await TourPlayedAlerts(game, played);
            return;
        }
        // DOF_TOUR_EDITOR=mechanics: the World mechanics window, before any campaign begins (WorldMechanicsTour).
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_EDITOR") == "mechanics") { await TourWorldMechanics(game); return; }
        game.VerificationBeginObserving();
        await Wait(1.0);
        // DOF_TOUR_EDITOR=relations: the map editor with three starting relations, and its relations window.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_EDITOR") == "events") { await TourEventEditor(game); return; }
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_EDITOR") is { Length: > 0 })
        {
            game.Call("OpenScenarioMapEditor");
            await Wait(2.0);
            var editor = game.FindChildren("*", "", true, false).OfType<ScenarioMapEditor>().FirstOrDefault();
            Check(editor is not null, "the map editor opens");
            if (editor is null) return;
            await Capture("editor-map");
            // DOF_TOUR_EDITOR=maps: the same draft on the other two map formats, as the editor's switch carries it.
            if (System.Environment.GetEnvironmentVariable("DOF_TOUR_EDITOR") == "maps")
            {
                foreach (var mapId in new[] { MapCatalog.CompactId, MapCatalog.TacticalId, MapCatalog.StandardId })
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    editor.Call("RequestMapSwitch", mapId);
                    ScenarioMapEditor switched = null;
                    while (clock.Elapsed.TotalSeconds < 60)
                    {
                        await Wait(.25);
                        switched = game.FindChildren("*", "", true, false).OfType<ScenarioMapEditor>()
                            .FirstOrDefault(e => e.Draft?.MapId == mapId && GodotObject.IsInstanceValid(e));
                        if (switched is not null) break;
                    }
                    Check(switched is not null, $"the editor's switch carries the draft to {mapId} ({clock.ElapsedMilliseconds} ms)");
                    if (switched is null) return;
                    editor = switched;
                    await Wait(1.5);
                    var note = (editor.FindChild("MapFormatNote", true, false) as Label)?.Text ?? "";
                    GD.Print($"TOUR_EDITOR_MAP {mapId} ms={clock.ElapsedMilliseconds} provinces={editor.Draft.ProvinceCount} note={note}");
                    Check(editor.Draft.ProvinceCount == editor.Surface.ProvinceCount && note.Length > 0,
                        $"on {mapId} the draft and the map drawn agree ({editor.Draft.ProvinceCount:N0} provinces) and the note says what happened");
                    await Capture("editor-map-" + mapId);
                }
                return;
            }
            editor.Draft.AddStartingRelation("war", "RUS", "UKR", "Russo-Ukrainian War");
            editor.Draft.AddStartingRelation("alliance", "USA", "GBR", "");
            editor.Draft.AddStartingRelation("subject", "RUS", "BLR", "satellite");
            editor.Call("EditStartingRelations");
            await Wait(1.5);
            await Capture("editor-relations");
            return;
        }
        // DOF_TOUR_MODS=1: the world at the top speed with the enabled mods, where it ran and what they wrote.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_MODS") == "1") { await TourWithMods(game); return; }
        // DOF_TOUR_SETTINGS=mods,video: those settings pages photographed, and nothing else.
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SETTINGS") is { Length: > 0 } pages)
        {
            game.Call("ShowSettings");
            foreach (var page in pages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                game.Call("ShowSettingsCategory", page);
                await Wait(1.0);
                await Capture("settings-" + page);
            }
            game.VerificationCloseSettings();
            return;
        }
        foreach (var (name, latitude, longitude, distance) in new[]
                 { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("region", 54f, 32f, 7.2f), ("near", 52.5f, 24f, 6.2f), ("sea", 42f, 18f, 8f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(3.0);
            await Capture("tour-winter-" + name);
        }

        var movement = game.VerificationWorld.ActiveNations.FirstOrDefault(n => n.Movement is { Landless: true, Dissolved: false });
        if (movement is not null)
        {
            game.VerificationShowMovement(movement.Id);
            await Wait(.8);
            await Capture("tour-movement");
            game.VerificationShowMovement(-1);
            await Wait(.8);
            Check(game.FindChild("ObservedMovementsDirectory", true, false) is Control { Visible: true }, "the list of all movements is a page of its own");
            await Capture("tour-movements");
            game.VerificationCloseMovement();
        }

        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_GPU") == "1") await MeasureGpu(game);
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SHOTS") == "1") { await StoreShots(game); return; }
        game.VerificationFocusMap(48f, 14f, 9f);
        game.VerificationSetSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 90f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        var frames = Engine.GetProcessFrames();
        await Wait(seconds);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        GD.Print($"TOUR days={game.VerificationWorld.ElapsedDays - day} seconds={took:0.0} days_per_second={(game.VerificationWorld.ElapsedDays - day) / took:0.00} fps={(Engine.GetProcessFrames() - frames) / took:0.0}");
        Check(game.VerificationWorld.ElapsedDays > day, "time runs at the top speed");
        game.VerificationPause();
        await Wait(1.5);
        await Capture("tour-after");

        game.Call("ShowSettings");
        await Wait(.3);
        game.Call("ShowSettingsCategory", "video");
        await Wait(.8);
        await Capture("tour-settings");
        game.VerificationCloseSettings();
        await Wait(.3);
        game.VerificationWorkshopOpen("library");
        await Wait(1.5);
        await Capture("tour-scenarios");
    }
}

public partial class ExportVerification
{
    /// <summary>
    /// The world at speed 8 for DOF_TOUR_SECONDS with whatever mods the isolated profile enabled. Until
    /// 2 December a compiled mod kept the world off the background thread; this run says where it went,
    /// how many days a second it made, and what the mods wrote.
    /// </summary>
    private async Task TourWithMods(DealOrForceGame game)
    {
        game.VerificationSetSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 60f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        var frames = Engine.GetProcessFrames();
        await Wait(seconds / 2);
        var background = game.VerificationBackgroundSimulation;
        await Wait(seconds / 2);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        var days = game.VerificationWorld.ElapsedDays - day;
        GD.Print($"TOUR_MODS days={days} seconds={took:0.0} days_per_second={days / took:0.00} fps={(Engine.GetProcessFrames() - frames) / took:0.0} background={background} code={game.VerificationModCode}");
        game.VerificationPause();
        await Wait(1.0);
        var log = game.VerificationModLog;
        foreach (var line in log) GD.Print("TOUR_MODS_LOG " + line);
        Check(days > 0, "time runs with the mods on");
        Check(!game.VerificationModCode || background, "a compiled mod leaves the world on the background thread");
        Check(!log.Any(line => line.Contains("Exception", StringComparison.Ordinal)), "no mod threw");
    }

    /// <summary>The store's pictures (DOF_TOUR_SHOTS=1): the map alone from several places and heights, then with the interface.</summary>
    private async Task StoreShots(DealOrForceGame game)
    {
        async Task Views(string season)
        {
            game.Call("ToggleInterfaceHidden");
            foreach (var (name, latitude, longitude, distance) in new[]
                     {
                         ("globe-europe", 34f, 22f, 12.6f), ("globe-atlantic", 38f, -8f, 12.2f), ("globe-asia", 28f, 78f, 12.4f), ("globe-americas", 12f, -82f, 12.6f),
                         ("close-globe", 36f, 24f, 10.6f), ("europe", 47f, 17f, 9f), ("mediterranean", 39f, 17f, 8f), ("himalaya", 31f, 82f, 7.4f),
                         ("caucasus", 42f, 43f, 6.6f), ("front", 48.5f, 36.5f, 6.0f), ("japan", 36f, 135f, 7.6f), ("andes", -18f, -66f, 8f)
                     })
            {
                game.VerificationFocusMap(latitude, longitude, distance);
                await Wait(3.2);
                await Capture($"shot-{season}-{name}");
            }
            SettingsCatalog.Store("map_night_lights", "always");
            game.Call("ApplySetting", "map_night_lights");
            foreach (var (name, latitude, longitude, distance) in new[] { ("night-europe", 48f, 14f, 9f), ("night-globe", 36f, 20f, 12.4f), ("night-asia", 30f, 112f, 8.4f) })
            {
                game.VerificationFocusMap(latitude, longitude, distance);
                await Wait(9.0);
                await Capture($"shot-{season}-{name}");
            }
            SettingsCatalog.Store("map_night_lights", "off");
            game.Call("ApplySetting", "map_night_lights");
            await Wait(2.0);
            game.Call("ToggleInterfaceHidden");
        }
        // A file of "name latitude longitude distance" lines: those views alone, of the same world in July (DOF_TOUR_DAYS=0: of its opening day).
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_VIEWS") is { Length: > 0 } views)
        {
            var days = System.Environment.GetEnvironmentVariable("DOF_TOUR_DAYS") is { Length: > 0 } asked ? asked : "190";
            if (days != "0") GD.Print(game.Call("ConsoleAdvance", days).AsString());
            // The opening day is in January: its borders are photographed without the snow.
            else if (game.FindChildren("*", "", true, false).OfType<GlobePresentation>().FirstOrDefault() is { } globe) globe.ShowSeasonThisSession(null, 7);
            await Wait(6.0);
            game.Call("ToggleInterfaceHidden");
            foreach (var line in System.IO.File.ReadAllLines(views))
                if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 4 } view)
                {
                    game.VerificationFocusMap(float.Parse(view[1], CultureInfo.InvariantCulture), float.Parse(view[2], CultureInfo.InvariantCulture), float.Parse(view[3], CultureInfo.InvariantCulture));
                    await Wait(4.5);
                    await Capture("view-" + view[0]);
                }
            return;
        }
        await Views("winter");
        GD.Print(game.Call("ConsoleAdvance", "190").AsString());
        await Wait(4.0);
        await Views("summer");
        foreach (var (name, latitude, longitude, distance) in new[] { ("europe", 50f, 22f, 9f), ("front", 48.6f, 36f, 6.2f), ("levant", 33f, 38f, 7f), ("world", 30f, 30f, 12.5f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(6.0);
            await Capture("shot-hud-" + name);
        }
    }

    /// <summary>
    /// What the graphics card spends on the globe, and what each thing in it costs: every child of the map's world is
    /// hidden in turn, then the settings that change the picture (DOF_TOUR_GPU=1). Printed as GPU lines.
    /// </summary>
    private async Task MeasureGpu(DealOrForceGame game)
    {
        async Task<double> Read(double seconds = 1.6)
        {
            await Wait(.5);
            var sum = 0.0;
            var count = 0;
            var until = Time.GetTicksMsec() + (ulong)(seconds * 1000);
            while (Time.GetTicksMsec() < until)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                sum += game.VerificationGlobeGpuMs;
                count++;
            }
            return sum / Math.Max(1, count);
        }
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_STOPS") is { Length: > 0 } stopsFile)
        {
            game.VerificationFocusMap(50f, 22f, 9f);
            await Wait(2.5);
            GD.Print($"STOP whole {await Read():0.00} blocks {game.VerificationMapNumber("id_block_ready")}");
            var code = game.VerificationMapCode;
            var stopped = 0;
            await Capture("stop-0");
            var fragment = code.IndexOf("void fragment()", StringComparison.Ordinal);
            foreach (var stop in System.IO.File.ReadAllLines(stopsFile).Where(line => line.Trim().Length > 0))
            {
                var pair = stop.Split("=>", 2);
                var at = code.IndexOf(pair[0], pair.Length > 1 ? 0 : fragment, StringComparison.Ordinal);
                if (at < 0) { GD.Print("STOP not found: " + stop); continue; }
                var changed = code;
                foreach (var part in stop.Split("&&&&"))
                    if (part.Split("=>", 2) is { Length: 2 } swap) changed = changed.Replace(swap[0], swap[1]);
                game.VerificationMapCode = pair.Length > 1 ? changed : code.Insert(at, "if (UV.x >= -1.0) { discard; } ");
                await Wait(2.0);
                GD.Print($"STOP {await Read():0.00} before: {stop[..Math.Min(70, stop.Length)]}");
                await Capture($"stop-{++stopped}");
            }
            game.VerificationMapCode = code;
            await Wait(2.0);
            GD.Print($"STOP whole again {await Read():0.00}");
            return;
        }
        foreach (var (view, latitude, longitude, distance) in new[] { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("near", 52.5f, 24f, 6.2f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(2.5);
            var whole = await Read();
            GD.Print($"GPU {view} whole {whole:0.00}");
            foreach (var node in game.VerificationMapChildren())
            {
                if (!node.Visible || view != "world") continue;
                node.Visible = false;
                var without = await Read(1.0);
                node.Visible = true;
                if (Math.Abs(whole - without) >= 0.15) GD.Print($"GPU {view} {node.Name} {whole - without:0.00}");
            }
            foreach (var (name, value) in new[] { ("quality_tier", 1f), ("quality_tier", 2f), ("paper_mix", 1f) })
            {
                var was = game.VerificationMapNumber(name);
                game.VerificationSetMapNumber(name, value);
                GD.Print($"GPU {view} with {name}={value} {await Read():0.00}");
                game.VerificationSetMapNumber(name, was);
            }
            if (view == "europe")
                foreach (var (name, value) in game.VerificationMapNumbers())
                {
                    game.VerificationSetMapNumber(name, 0f);
                    var without = await Read(.7);
                    game.VerificationSetMapNumber(name, value);
                    if (Math.Abs(whole - without) >= 0.7) GD.Print($"GPU {view} uniform {name} {value} -> 0: {without:0.00} ({without - whole:+0.00;-0.00})");
                }
            foreach (var choice in new[] { "0.85", "0.75", "0.5", "1.0" })
            {
                SettingsCatalog.Store("render_scale", choice);
                game.Call("ApplySetting", "render_scale");
                GD.Print($"GPU {view} render_scale {choice} {await Read():0.00}");
            }
            var viewport = game.VerificationTourViewport;
            var msaa = viewport.Msaa3D;
            foreach (var mode in new[] { Viewport.Msaa.Disabled, Viewport.Msaa.Msaa2X, Viewport.Msaa.Msaa4X })
            {
                viewport.Msaa3D = mode;
                GD.Print($"GPU {view} msaa {mode} {await Read():0.00}");
            }
            viewport.Msaa3D = msaa;
            whole = await Read();
            GD.Print($"GPU {view} whole again {whole:0.00} size {viewport.Size} scale {viewport.Scaling3DScale} msaa {msaa} mode {viewport.Scaling3DMode}");
            var scale = viewport.Scaling3DScale;
            viewport.Scaling3DScale = 0.75f;
            GD.Print($"GPU {view} scale 0.75 {await Read():0.00}");
            viewport.Scaling3DScale = scale;
        }
    }
}

public partial class DealOrForceGame
{
    internal double VerificationGlobeGpuMs => _globe.MeasuredRenderGpuMs;
    internal HSlider VerificationSpendingSlider => _militarySpending;
    internal string VerificationMapCode { get => _globe.VerificationMapCode; set => _globe.VerificationMapCode = value; }
    internal SubViewport VerificationTourViewport => _globe.VerificationTourViewport;
    internal System.Collections.Generic.List<Node3D> VerificationMapChildren() => _globe.VerificationWorldChildren();
    internal float VerificationMapNumber(string name) => _globe.VerificationMapNumber(name);
    internal System.Collections.Generic.List<(string Name, float Value)> VerificationMapNumbers() => _globe.VerificationMapNumbers();
    internal void VerificationShowMovement(int nationId)
    {
        if (nationId < 0) ShowMovementDirectory();
        else OpenObservedMovement(nationId);
    }

    internal void VerificationSetSpeed(int speed) => SetSpeed(speed);
    internal void VerificationPause() { if (!_campaign.IsPaused) TogglePause(); }
    internal bool VerificationLateBlocked => IsSystemModalBlockingCampaignInput();

    internal void VerificationLateSpeed(int speed) => SetSpeed(speed);

    internal void VerificationLatePlayer()
    {
        var world = _campaign;
        bool Playable(Nation nation) => nation is { Population: > 0, Landless: false } && world.HasOwnedLand(nation);
        if (world.Player is not { IsHuman: true } || !Playable(world.Player))
        {
            var germany = world.NationByTag("DEU");
            var player = Playable(germany) ? germany : world.Nations.FirstOrDefault(Playable);
            if (player is null) throw new InvalidOperationException("No playable country in the test save.");
            world.ConfigureSinglePlayer(player.Id);
        }
        if (_observerMode || world.ObserverMode) SetObserverMode(false);
        VerificationSelectPlayerCountry();
    }

    internal void VerificationCloseLateDossier()
    {
        _recruitmentLayer?.Hide();
        if (_sidePanel is { Visible: true }) CloseSidePanel();
    }

    // Hold the writer across two actual tab signals. The last request must win
    // without leaking the previous dossier, even if the world is paused afterwards.
    internal async Task<bool> VerificationBusyDiplomacy()
    {
        if (!SingleDiplomacyPane) return true;
        OpenDiplomacyScreen();
        try
        {
            var gate = _campaign.AccessGate;
            using var busy = new System.Threading.ManualResetEventSlim();
            using var release = new System.Threading.ManualResetEventSlim();
            var writer = Task.Run(() =>
            {
                gate.EnterWrite();
                try { busy.Set(); release.Wait(3000); }
                finally { gate.ExitWrite(); }
            });
            try
            {
                if (!busy.Wait(2000)) return false;
                _diplomacyMobilePaneButtons[DiplomacyMobilePane.Dossier].EmitSignal(BaseButton.SignalName.Pressed);
                _diplomacyFilterButtons[DiplomacyFilter.Influence].EmitSignal(BaseButton.SignalName.Pressed);
                if (_pendingWorkspaceNavigation is null || _diplomacyPageColumn.Visible ||
                    _diplomacyMobilePane != DiplomacyMobilePane.List) return false;
            }
            finally { release.Set(); writer.GetAwaiter().GetResult(); }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            return _pendingWorkspaceNavigation is null && _diplomacyPageColumn.IsVisibleInTree() &&
                _diplomacyMobilePane == DiplomacyMobilePane.Dossier && _diplomacyDossierPage == "Influence" &&
                _diplomacyFilter == DiplomacyFilter.Influence;
        }
        finally { CloseDiplomacyScreen(); }
    }

    internal bool VerificationTradeShortage()
    {
        var player = InspectedTradeNation();
        if (player is null || _tradeShortages is null) return false;
        var expected = _tradeGoods.Where(g => player.Market.TryGetValue(g, out var quote) &&
            quote.Demand > .001f && quote.Satisfaction < ShortageThreshold)
            .OrderBy(g => player.Market[g].Satisfaction).ToArray();
        if (expected.Length == 0) return !_tradeShortages.Visible;
        if (!_tradeShortages.IsVisibleInTree()) return false;
        var commands = _campaign.Commands.Count;
        for (var i = 0; i <= expected.Length; i++)
        {
            _tradeShortages.EmitSignal(BaseButton.SignalName.Pressed);
            var good = expected[i % expected.Length];
            if (SelectedTradeGood() != good ||
                _tradeSelection?.GetParent() != _tradeGoodButtons[Array.IndexOf(_tradeGoods, good)]) return false;
        }
        GD.Print($"TRADE_SHORTAGES count={expected.Length} first={expected[0]}");
        return _campaign.Commands.Count == commands;
    }

    internal bool VerificationLateVisible(string screen)
    {
        Control target = screen switch
        {
            "Economy" => FindChild("ShellEconomyWorkspacePanel", true, false) as Control,
            "Construction" => FindChild("ShellConstructionWorkspacePanel", true, false) as Control,
            "Diplomacy" => _diplomacyLayer,
            "Production" => _productionLayer,
            "Research" => _researchLayer,
            "Military" or "Decisions" when _openScreen == screen => _sidePanel,
            "Recruitment" => _recruitmentLayer,
            "Trade" => _tradeScreenLayer,
            "State Affairs" => _stateAffairsLayer,
            "Ledger" => _ledgerLayer,
            "Laws" => _policyLayer,
            "Doctrines" => _doctrineLayer,
            "Situation" => _situationLayer,
            _ => null
        };
        return !VerificationLateBlocked && target is not null && target.IsVisibleInTree() &&
               target.Size.X > 0 && target.Size.Y > 0 && target.GetGlobalRect().Intersects(GetViewport().GetVisibleRect());
    }

    internal bool VerificationRailTarget(string screen) =>
        screen == "Search" ? _navigatorLayer?.Visible == true : CampaignScreen(screen).Open;
    internal bool VerificationTouchShell => _shell.CurrentProfile().TouchMode;
    internal bool VerificationTradeWindow(int index, bool select)
    {
        var goods = CommodityCatalog.Snapshot.AllGoods;
        if (index < 0 || index >= goods.Length || _tradeGoodButtons.Count != goods.Length) return false;
        var button = _tradeGoodButtons[index];
        var row = _tradeScreenRows.FirstOrDefault(r => r.Select == button);
        var name = Loc.Get(CommodityCatalog.Get(goods[index]).Name);
        if (row is null || row.Good != goods[index] || !row.Figures.IsVisibleInTree() ||
            row.Figures.GetParent() != button || row.Name.Text != name) return false;
        if (!select) return true;
        button.EmitSignal(BaseButton.SignalName.Pressed);
        return _tradeGoodPicker.GetItemText(_tradeGoodPicker.Selected) == name;
    }
    internal void VerificationCloseSettings() { if (_settingsLayer is { Visible: true }) _settingsLayer.Visible = false; }
}

public sealed partial class GlobePresentation
{
    internal SubViewport VerificationTourViewport => _viewport;
    internal string VerificationMapCode { get => _globeMaterial.Shader.Code; set => _globeMaterial.Shader.Code = value; }

    internal float VerificationMapNumber(string name) => _globeMaterial.GetShaderParameter(name).AsSingle();

    /// <summary>Every number the map's material is given that is not nought.</summary>
    internal System.Collections.Generic.List<(string Name, float Value)> VerificationMapNumbers()
    {
        var found = new System.Collections.Generic.List<(string, float)>();
        foreach (var entry in RenderingServer.GetShaderParameterList(_globeMaterial.Shader.GetRid()))
        {
            var name = entry["name"].AsString();
            if (entry["type"].AsInt32() != (int)Variant.Type.Float) continue;
            var given = _globeMaterial.GetShaderParameter(name);
            if (given.VariantType == Variant.Type.Float && given.AsSingle() != 0f) found.Add((name, given.AsSingle()));
        }
        return found;
    }

    /// <summary>Everything drawn in the map's world that can be hidden by itself.</summary>
    internal System.Collections.Generic.List<Node3D> VerificationWorldChildren()
    {
        var found = new System.Collections.Generic.List<Node3D>();
        void Walk(Node node, int depth)
        {
            foreach (var child in node.GetChildren())
            {
                if (child is Node3D { Visible: true } shown && child is not Camera3D) found.Add(shown);
                if (depth > 0) Walk(child, depth - 1);
            }
        }
        Walk(_viewport, 1);
        return found;
    }
}

public partial class ExportVerification
{
    /// <summary>
    /// A country played on the opening day, paused, its alert list photographed first in the new shell
    /// exactly as the tour left it, then in the classic shell, then in the new one again. Each row's
    /// words go to the log as TOUR_ALERT. On 2 December the classic list stood over the new shell in a
    /// Russian tour, in English: built in the first frames, then never hidden by the switch nor
    /// refreshed again. So on the new shell it must not be on the screen at all, and in Russian a row
    /// with an English word in it fails. Nothing here refreshes the alerts by hand: a refresh hides a
    /// stale list and would hide the fault with it.
    /// </summary>
    /// <summary>The workspaces DOF_TOUR_SCREENS=1 photographs, by the names OpenScreen takes.</summary>
    private static readonly string[] TourScreenNames =
    {
        "Economy", "State Affairs", "Diplomacy", "Production", "Research", "Trade", "Military", "Support",
        "Ledger", "Wars", "Conflicts", "Decisions", "Laws", "Doctrines", "Situation"
    };

    /// <summary>Every way a workspace closes, called before the next one opens so each picture is one screen.</summary>
    private static readonly string[] TourScreenClosers =
    {
        "CloseAllNewShellWorkspaces", "CloseProductionScreen", "CloseDiplomacyScreen", "CloseResearchScreen",
        "CloseDoctrineScreen", "CloseConflictsScreen", "CloseStateAffairs", "CloseSupportScreen", "CloseLedger",
        "CloseTradeScreen", "CloseSituationRoom", "ClosePolicyScreen", "CloseWarsScreen", "CloseDecisionsScreen"
    };

    // Independent list of shipped controls. Generating it from the view would let a
    // deletion remove both the feature and the test for the feature.
    private void VerifyCampaignHud(DealOrForceGame game)
    {
        var viewport = game.GetViewport().GetVisibleRect();
        void MustReach(string name, bool shown = true, bool figure = false, Control touchStrip = null)
        {
            var control = game.FindChild(name, true, false) as Control;
            if (control is null) { Check(false, "HUD missing " + name); return; }
            if (!shown) { Check(!control.IsVisibleInTree(), "HUD conditional " + name); return; }
            var centre = control.GetGlobalTransformWithCanvas() * (control.Size / 2);
            var reachable = control.IsVisibleInTree() && control.Size.X > 0 && control.Size.Y > 0 &&
                viewport.HasPoint(centre) && (touchStrip is null
                    ? control.MouseFilter != Control.MouseFilterEnum.Ignore
                    : control.MouseFilter == Control.MouseFilterEnum.Ignore && touchStrip.IsAncestorOf(control));
            for (var parent = control.GetParent() as Control; parent is not null; parent = parent.GetParent() as Control)
                if (parent.ClipContents && !new Rect2(Vector2.Zero, parent.Size).HasPoint(
                    parent.GetGlobalTransformWithCanvas().AffineInverse() * centre)) reachable = false;
            var bound = control is BaseButton button
                ? !button.Disabled && button.GetSignalConnectionList(BaseButton.SignalName.Pressed).Count > 0
                : control.GetSignalConnectionList(Control.SignalName.GuiInput).Count > 0;
            var value = !figure || (control.FindChild("ShellStatFigure", true, false) is Label label &&
                label.IsVisibleInTree() && !string.IsNullOrWhiteSpace(label.Text));
            Check(reachable && bound && value, $"HUD {name} visible={reachable} connected={bound} value={value}");
        }

        foreach (var id in new[] { "Treasury", "GDP", "Population", "Debt", "Inflation", "Stability", "Manpower", "Capital" })
            MustReach("ShellStat_" + id, figure: true);
        // The separate peace/war tour also exercises both transitions of this cell.
        Check(game.FindChild("ShellStat_War", true, false) is Control, "HUD conditional war indicator exists");
        foreach (var id in new[] { "StateAffairs", "Decisions", "Economy", "Trade", "Production", "Research",
                     "Military", "Support", "Diplomacy", "Wars", "Ledger", "Search" })
            MustReach("ShellRail_" + id, id != "Support" || MechanicFeatures.ScreenEnabled(game.VerificationWorld, "Support"));
        foreach (var id in new[] { "FlagButton", "RankPlate", "DatePauseButton", "MenuButton", "WorldDefconButton",
                     "Map_Political", "Map_Diplomatic", "Map_Economy", "Map_Resources", "Map_Wars", "Map_More",
                     "ShowcasePanBtn", "NightLightsBtn" })
            MustReach("Shell" + id);
        // On touch, the continuous parent strip receives taps and drags between
        // markings. Requiring each child to intercept the drag would break it.
        Control strip = null;
        if (game.VerificationTouchShell)
        {
            MustReach("ShellSpeedWell");
            strip = game.FindChild("ShellSpeedWell", true, false) as Control;
        }
        for (var speed = 1; speed <= 8; speed++) MustReach("ShellSpeedPip_" + speed, touchStrip: strip);
    }

    private async Task VerifyMenuLatency(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("Menu checks require an isolated documents profile.");
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is { Length: > 0 } language)
        {
            SettingsCatalog.Store("language", language);
            game.Call("ApplySetting", "language");
        }
        if (OS.GetCmdlineUserArgs().Contains("--verify-menu-latency-only") &&
            System.Environment.GetEnvironmentVariable("DOF_TOUR_LATE_SAVE_PATH") is { Length: > 0 } fixture)
        {
            await VerifyLateMenuLatency(game, fixture, System.Environment.GetEnvironmentVariable("DOF_TOUR_LATE_LIVE") == "1");
            return;
        }
        var world = game.VerificationWorld;
        var nation = world.NationByTag("DEU") ?? world.Player;
        world.ConfigureSinglePlayer(nation.Id);
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationSelectPlayerCountry();
        game.VerificationPause();
        await Wait(1.0);
        VerifyCampaignHud(game);
        var day = world.ElapsedDays;
        var screens = new[] { "Economy", "Construction", "Diplomacy", "Production", "Research", "Military",
            "Recruitment", "Trade", "State Affairs", "Ledger", "Laws", "Decisions", "Doctrines", "Situation" };
        for (var pass = 0; pass < 3; pass++)
        foreach (var screen in screens)
        {
            CloseTourScreens(game);
            await Wait(.15);
            var spending = nation.MilitarySpending;
            var changes = 0;
            void CountSpendingChange(double _) => changes++;
            if (screen == "Military")
            {
                // Simulate a stale control from another country without sending a command.
                game.VerificationSpendingSlider.SetValueNoSignal(spending > .5f ? 0 : 1);
                game.VerificationSpendingSlider.ValueChanged += CountSpendingChange;
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            var t = Time.GetTicksUsec();
            if (screen == "Recruitment") game.VerificationOpenRecruitmentCatalogue(-1);
            else game.Call("OpenScreen", screen);
            var sync = Time.GetTicksUsec() - t;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var drawn = Time.GetTicksUsec() - t;
            if (screen == "Military")
            {
                var slider = game.VerificationSpendingSlider;
                slider.ValueChanged -= CountSpendingChange;
                Check(changes == 0 && nation.MilitarySpending == spending &&
                      Math.Abs(slider.Value - spending) <= slider.Step * .5 + .00001,
                    "opening the military panel binds the budget without issuing an order");
            }
            await Wait(.28);
            GD.Print(FormattableString.Invariant($"MENU_TIME pass={pass} name={screen.Replace(' ', '_')} sync_us={sync} draw_us={drawn} bytes={allocated} nodes={GetTree().GetNodeCount()}"));
            if (pass == 0 && screen is "Economy" or "Diplomacy" or "Production" or "Construction" or "Recruitment")
                await Capture("time-" + screen);
            if (pass == 0 && screen == "Economy")
            {
                bool HasAmount(string name) => game.FindChild(name, true, false) is Label label &&
                    label.IsVisibleInTree() && label.Text.Any(char.IsDigit);
                Check(HasAmount("ShellEconomyWeeklyRevenue") && HasAmount("ShellEconomyWeeklyExpenses"),
                    "weekly amounts are visible alongside the chart");
                var output = game.FindChild("ShellEconomyProductionTab", true, false) as Button;
                var budget = game.FindChild("ShellEconomyBudgetTab", true, false) as Button;
                output?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.28);
                Check(HasAmount("ShellEconomyAnnualOutput"), "GDP tab shows annual output");
                await Capture("time-GDP");
                budget?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.24);
                Check(HasAmount("ShellEconomyWeeklyRevenue"), "return to budget restores the current statement");
                await CheckBudgetDrag(game, nation);
            }
            if (pass == 0 && screen == "Construction")
            {
                var grid = game.FindChild("ShellConstructionCatalogScroll", true, false);
                var industry = game.FindChild("ShellBuildCat_Industry", true, false) as Button;
                var all = game.FindChild("ShellBuildCat_All", true, false) as Button;
                Check(grid is not null && industry is not null && all is not null, "construction categories are available");
                if (grid is not null && industry is not null && all is not null)
                {
                    industry.EmitSignal(BaseButton.SignalName.Pressed);
                    await Wait(.05);
                    all.EmitSignal(BaseButton.SignalName.Pressed);
                    var expected = BuildingCatalog.All.Select(k => "ShellBuildCard_" + BuildingCatalog.IdOf(k)).ToArray();
                    for (int i = 0; i < expected.Length + 12 && grid.FindChildren("ShellBuildCard_*", "PanelContainer", true, false).Count < expected.Length; i++)
                        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    var actual = grid.FindChildren("ShellBuildCard_*", "PanelContainer", true, false);
                    Check(actual.Select(card => card.Name.ToString()).SequenceEqual(expected),
                        "changing filters mid-build restores every construction card once in catalogue order");
                }
            }
            if (pass == 0 && screen == "Diplomacy") await CheckCountryScrolling(game);
            if (pass == 0 && screen == "Trade")
            {
                var scroll = game.FindChild("TradeMatrixScroll", true, false) as ScrollContainer;
                Check(scroll?.IsVisibleInTree() == true, "the trade matrix has a visible scroll area");
                if (scroll is not null)
                {
                    var count = CommodityCatalog.Snapshot.AllGoods.Length;
                    foreach (var index in new[] { 0, count / 2, count - 1, 0 })
                    {
                        scroll.ScrollVertical = index * 30;
                        await Wait(.2);
                        Check(game.VerificationTradeWindow(index, select: true), $"trade row {index} shows and selects its own good");
                    }
                    Check(game.VerificationTradeReadout(out var reading), reading);
                    await Capture("time-Trade");
                    Check(game.VerificationTradeShortage(), "trade jumps to each shortage in order, wraps and selects the same instructions");
                    await Wait(.15);
                    await Capture("trade-shortage");
                }
            }
            if (pass == 0 && screen == "State Affairs")
            {
                await Capture("time-Affairs");
                foreach (var section in new[] { "Cabinet", "Politics" })
                {
                    var button = game.FindChild("StateAffairs" + section, true, false) as Button;
                    Check(button?.IsVisibleInTree() == true, "accessible section " + section);
                    var opened = Time.GetTicksUsec();
                    button?.EmitSignal(BaseButton.SignalName.Pressed);
                    GD.Print($"DETAIL_TIME name={section} sync_us={Time.GetTicksUsec() - opened}");
                    await Wait(.3);
                    await Capture("time-" + section);
                }
            }
            if (screen == "Recruitment")
                (game.FindChild("RecruitmentWorkbench", true, false)?.GetParent() as Control)?.Hide();
        }
        CloseTourScreens(game);
        // Check real button bindings after the timing passes so the checks cannot
        // pre-open or preheat the screens being measured.
        foreach (var target in new[] { "State Affairs", "Decisions", "Economy", "Trade", "Production",
                     "Research", "Military", "Support", "Diplomacy", "Wars", "Ledger", "Search" })
        {
            if (target == "Support" && !MechanicFeatures.ScreenEnabled(world, target)) continue;
            var button = game.FindChild("ShellRail_" + target.Replace(" ", ""), true, false) as Button;
            if (button is null) { Check(false, "HUD missing route " + target); continue; }
            button.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.12);
            Check(game.VerificationRailTarget(target), "HUD opens " + target);
            button.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.1);
            Check(!game.VerificationRailTarget(target), "HUD closes " + target);
            CloseTourScreens(game);
        }
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            Check(await game.VerificationBusyDiplomacy(), "busy diplomacy keeps the last mobile request and displays Influence");
        Check(world.IsPaused && world.ElapsedDays == day, "browsing screens did not advance the paused world");
    }

    // Two fresh processes load independent copies of the same fixture. No slider edits,
    // forced pauses between menus or screenshots during the measured passes.
    private async Task VerifyLateMenuLatency(DealOrForceGame game, string fixture, bool live)
    {
        var source = Path.GetFullPath(fixture);
        var profile = Path.GetFullPath(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS")!);
        static bool Under(string file, string root) => file.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (!HasIsolatedDocuments || !OS.GetCmdlineUserArgs().Contains("--verify-menu-latency-only") ||
            !(Under(source, Path.GetTempPath()) || Under(source, profile)) ||
            !source.EndsWith(SaveSystem.Extension, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
            throw new InvalidOperationException("Late menu probe requires an isolated temporary .dofsave fixture.");

        var folder = Directory.CreateDirectory(Path.Combine(profile, "late-menu-" + Guid.NewGuid().ToString("N")));
        var copy = Path.Combine(folder.FullName, "fixture" + SaveSystem.Extension);
        File.Copy(source, copy);
        await game.VerificationRestoreCopiedSave(copy);
        var world = game.VerificationWorld;
        if (!world.IsPaused || world.ProvinceMap is null) throw new InvalidOperationException("Late menu world is not ready.");
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationLatePlayer();
        await Wait(1.0);
        var mode = live ? "live" : "paused";
        var initial = world.ElapsedHours;
        var samples = 0;
        var failuresBefore = _failures;
        var screens = new[] { "Economy", "Construction", "Diplomacy", "Production", "Research", "Military",
            "Recruitment", "Trade", "State Affairs", "Ledger", "Laws", "Decisions", "Doctrines", "Situation" };

        // The worker can preempt between stages. Never carry the read lease across a frame.
        void WithWorld(Action action)
        {
            if (!world.AccessGate.TryEnterPriorityRead(500)) throw new TimeoutException("Late menu campaign read timed out.");
            try { action(); }
            finally { world.ExitRead(); }
        }

        try
        {
            if (live)
            {
                if (int.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_LATE_SPEED"), out var speed))
                {
                    if (speed < 1 || speed > world.Defines.MaxSpeed)
                        throw new ArgumentOutOfRangeException(nameof(speed));
                    game.VerificationLateSpeed(speed);
                    GD.Print($"LATE_MENU_SPEED requested={speed}");
                }
                else game.VerificationStartMaximumSpeed();
                var deadline = Time.GetTicksMsec() + 15000;
                while (world.ElapsedHours == initial && world.SimulationFault.Length == 0 &&
                       !game.VerificationLateBlocked && Time.GetTicksMsec() < deadline)
                    await Wait(.1);
            }
            var ready = !game.VerificationLateBlocked && world.SimulationFault.Length == 0 &&
                (live ? !world.IsPaused && world.ElapsedHours > initial : world.IsPaused && world.ElapsedHours == initial);
            GD.Print($"LATE_MENU_READY mode={mode} scenario={world.ScenarioId} seed={world.Seed} tag={world.Player.Tag} " +
                     $"start_h={initial} now_h={world.ElapsedHours} background={game.VerificationBackgroundSimulation} ready={ready}");
            Check(ready, "late menu clock reached the requested state");
            if (!ready) return;
            for (var pass = 0; pass < 3; pass++)
            {
                var from = world.ElapsedHours;
                foreach (var screen in screens)
                {
                    if (game.VerificationLateBlocked || world.IsPaused == live || world.SimulationFault.Length != 0)
                    {
                        Check(false, $"late menu interrupted before {screen}, pass {pass}, hour {world.ElapsedHours}");
                        return;
                    }
                    WithWorld(() =>
                    {
                        game.VerificationCloseLateDossier();
                        CloseTourScreens(game);
                    });
                    await Wait(.15);
                    var hour = world.ElapsedHours;
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    var start = Time.GetTicksUsec();
                    ulong entered = 0;
                    WithWorld(() =>
                    {
                        entered = Time.GetTicksUsec();
                        if (screen == "Recruitment") game.VerificationOpenRecruitmentCatalogue(-1);
                        else game.Call("OpenScreen", screen);
                    });
                    var sync = Time.GetTicksUsec() - start;
                    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    var draw = Time.GetTicksUsec() - start;
                    var visible = game.VerificationLateVisible(screen);
                    GD.Print($"LATE_MENU_TIME mode={mode} pass={pass} name={screen.Replace(' ', '_')} gate_us={entered - start} " +
                             $"sync_us={sync} draw_us={draw} bytes={allocated} start_h={hour} end_h={world.ElapsedHours} " +
                             $"visible={visible} paused={world.IsPaused} background={game.VerificationBackgroundSimulation}");
                    samples++;
                    Check(visible && world.IsPaused != live, $"late menu {screen} visible with requested clock");
                    await Wait(.28);
                }
                var until = world.ElapsedHours;
                var valid = world.SimulationFault.Length == 0 && world.IsPaused != live &&
                            (live ? until > from : until == initial);
                GD.Print($"LATE_MENU_PASS mode={mode} pass={pass} start_h={from} end_h={until} valid={valid} " +
                         $"paused={world.IsPaused} blocked={game.VerificationLateBlocked}");
                Check(valid, "late menu pass preserves the requested clock");
            }
        }
        finally
        {
            GD.Print($"LATE_MENU_RESULT mode={mode} samples={samples} start_h={initial} end_h={world.ElapsedHours} " +
                     $"fault={world.SimulationFault.Length != 0} failures={_failures - failuresBefore}");
            if (live) game.VerificationPause();
        }
    }

    private async Task CheckBudgetDrag(DealOrForceGame game, Nation player)
    {
        const string prefix = "ShellEconomyBudgetRate_";
        var slider = game.FindChild(prefix + "*", true, false) as HSlider;
        var line = slider is null ? null : BudgetCore.Find(slider.Name.ToString()[prefix.Length..]);
        Check(line is not null && slider.Editable, "budget has an editable rate");
        if (line is null || !slider.Editable) return;
        var start = BudgetCore.RateOf(player, line);
        slider.EmitSignal(Slider.SignalName.DragStarted);
        var sign = line.Maximum - start > .02f ? 1 : -1;
        for (var i = 1; i <= 3; i++) slider.Value = start + i * sign * .005;
        await Wait(.2);
        Check(BudgetCore.RateOf(player, line) == start, "drag only previews the rate");
        var preview = slider.Value;
        slider.EmitSignal(Slider.SignalName.DragEnded, true);
        await Wait(.2);
        Check(Math.Abs(BudgetCore.RateOf(player, line) - preview) < .0001 && Math.Abs(preview - start) > .001,
            "release applies the last rate");
        slider.Value = start;
        await Wait(.2);
        Check(Math.Abs(BudgetCore.RateOf(player, line) - start) < .0001, "restore rate after drag");
    }

    private async Task CheckCountryScrolling(DealOrForceGame game)
    {
        var scroll = game.FindChild("DiplomacyCountryScroll", true, false) as ScrollContainer;
        var list = game.FindChild("DiplomacyListRows", true, false) as VBoxContainer;
        var search = game.FindChild("DiplomacySearch", true, false) as LineEdit;
        Check(scroll is not null && list is not null && search is not null, "country browser exists");
        if (scroll is null || list is null || search is null) return;
        Button[] Rows() => list.GetChildren().OfType<Button>().Where(b => b.IsVisibleInTree()).ToArray();
        var initial = Rows();
        Check(initial.Length is > 2 and < 60 && scroll.GetVScrollBar().MaxValue > scroll.Size.Y * 4,
            "country list only builds viewport rows and keeps its full scroll range");
        if (initial.Length == 0) return;
        var first = initial[0].TooltipText;
        // A single short swipe crosses the first set of newborn rows. Large jumps
        // alone can skip stale heights just below the fold on a phone.
        foreach (var pages in new[] { 0.0, .8, 1.6, 2.4, 1.6, .8, 0.0 })
        {
            scroll.ScrollVertical = (int)(pages * scroll.Size.Y);
            await Wait(.2);
            var rows = Rows();
            var visible = rows.Count(b => b.GetGlobalRect().Intersects(scroll.GetGlobalRect()));
            Check(visible >= 2 && rows.All(b => b.Size.Y < scroll.Size.Y * .8f),
                $"short scroll {pages:0.0} pages has {visible} visible rows, tallest {rows.Select(b => b.Size.Y).DefaultIfEmpty().Max()}");
        }
        foreach (var portion in new[] { .5, 1.0, .35, 0.0 })
        {
            scroll.ScrollVertical = (int)(scroll.GetVScrollBar().MaxValue * portion);
            await Wait(.3);
            var rows = Rows();
            var error = game.VerificationDiplomacyRowProblems();
            Check(rows.Length > 0 && rows.Any(b => b.GetGlobalRect().Intersects(scroll.GetGlobalRect())) &&
                (rows[0].TooltipText == first) == (portion == 0) && error.Length == 0,
                $"countries remain readable at {portion:P0} {error}");
            if (portion == 1) await Capture("time-Diplomacy-End");
        }
        foreach (var query in new[] { "JPN", "__no_such_country__", "" })
        {
            search.Text = query;
            search.EmitSignal(LineEdit.SignalName.TextChanged, query);
            await Wait(.22);
            var rows = Rows();
            Check(query == "JPN" ? rows.Length == 1 && rows[0].TooltipText.Contains("JPN")
                : query == "" ? rows.Length > 2 && rows[0].TooltipText == first : rows.Length == 0,
                $"country search and clearing on a recycled list [{query}]");
        }
    }

    private async Task TourScreens(DealOrForceGame game, string list)
    {
        var world = game.VerificationWorld;
        var tag = System.Environment.GetEnvironmentVariable("DOF_TOUR_PLAY") is { Length: > 0 } played && played != "1" ? played : "KOR";
        var nation = world.NationByTag(tag.Trim().ToUpperInvariant()) ?? world.Player;
        Check(nation is not null, $"the screens tour can play {tag}");
        if (nation is null) return;
        world.ConfigureSinglePlayer(nation.Id);
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.VerificationPause();
        await Wait(2.0);
        var names = list == "1" ? TourScreenNames : list.Split(new[] { ',', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // DOF_TOUR_SCALES: the whole round once per interface size, each picture named by its size.
        var scales = TourFitScales();
        foreach (var scale in scales.Length == 0 ? new[] { 0f } : scales)
        {
            if (scale > 0f) await SetTourInterfaceScale(game, scale);
            var suffix = scale > 0f ? FormattableString.Invariant($"-x{scale:0.00}") : "";
            foreach (var name in names)
            {
                CloseTourScreens(game);
                await Wait(0.6);
                game.Call("OpenScreen", name);
                await Wait(1.6);
                GD.Print($"TOUR_SCREEN {name} country={nation.Tag} language={Loc.Language}");
                if (TourFit) MeasureFit(game, name);
                if (name == "Trade") Check(game.VerificationTradeReadout(out var reading), reading);
                if (name == "Diplomacy")
                {
                    var rowProblems = game.VerificationDiplomacyRowProblems();
                    GD.Print($"TOUR_DIPLOMACY_ROWS {(rowProblems.Length == 0 ? "ok" : rowProblems)}");
                    Check(rowProblems.Length == 0, "the first open of diplomacy lists two countries or more, each flag inside its own row" +
                        (rowProblems.Length == 0 ? "" : ": " + rowProblems));
                }
                await Capture("screen-" + name.Replace(' ', '-').ToLowerInvariant() + suffix);
            }
            CloseTourScreens(game);
            if (TourFit) await TourFitDialogs(game, suffix);
        }
    }

    private static void CloseTourScreens(DealOrForceGame game)
    {
        foreach (var closer in TourScreenClosers)
            if (game.HasMethod(closer)) game.Call(closer);
        game.VerificationCloseScreens();
    }

    private async Task TourPlayedAlerts(DealOrForceGame game, string tag)
    {
        var world = game.VerificationWorld;
        var nation = tag == "1" ? world.Player : world.NationByTag(tag.Trim().ToUpperInvariant());
        Check(nation is not null, $"the tour can play {tag}");
        if (nation is null) return;
        world.ConfigureSinglePlayer(nation.Id);
        game.VerificationPause();
        GD.Print($"TOUR_ALERTS language={Loc.Language} country={nation.Tag}");
        await Wait(1.0);
        CheckMapNamesInLanguage(game, "before");

        // The names across the map after a change of language, paused. On 2 December a Russian tour
        // photographed English country names: a placement started before the change landed after it,
        // with the names of a snapshot taken in English, and nothing asked again while time stood.
        // The same landing, made on purpose: names read in another language put on the map now.
        var globe = game.VerificationMapControl;
        var language = Loc.Language;
        var other = language == "english" ? "russian" : "english";
        Loc.Language = other;
        var stale = world.Nations.Select(n => (n.MapIndex, n.Tag, n.MapName)).ToArray();
        Loc.Language = language;
        var landed = globe.VerificationLandCountryNames(stale);
        GD.Print($"TOUR_MAPNAMES stale names in {other} landed on {landed} countries");
        await Wait(1.5);
        CheckMapNamesInLanguage(game, "after a late landing");

        foreach (var (shell, switched, label) in new[] { ("new", false, "new"), ("classic", true, "classic"), ("new", true, "new-again") })
        {
            if (switched)
            {
                SettingsCatalog.Store("ui_shell", shell);
                game.Call("ApplySetting", "ui_shell");
            }
            await Wait(1.5);
            CheckMapNamesInLanguage(game, label);
            var classicList = game.FindChild("CampaignAlerts", true, false) as Control;
            if (shell == "new")
                Check(classicList is null || !classicList.IsVisibleInTree(), $"the classic alert list is not left over the new shell ({label})");
            var lines = new[] { classicList, game.FindChild("ShellAlertColumn", true, false) as Control }
                .Where(column => column is not null && column.IsVisibleInTree())
                .SelectMany(column => column.FindChildren("*", "", true, false))
                .Where(n => n is Label or Button && ((CanvasItem)n).IsVisibleInTree())
                .Select(n => n is Label text ? text.Text : ((Button)n).Text)
                .Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
            foreach (var line in lines) GD.Print($"TOUR_ALERT {label} {line}");
            Check(lines.Count > 0, $"the alert list has rows to read ({label})");
            if (Loc.Language == "russian")
            {
                var english = lines.Where(LooksEnglish).ToArray();
                Check(english.Length == 0, $"the alert list reads in Russian ({label})" + (english.Length == 0 ? "" : ": " + string.Join(" | ", english)));
                // The rest of the screen is logged, not judged: a sweep for the same leak elsewhere.
                foreach (var node in game.FindChildren("*", "", true, false).OfType<Control>().Where(c => c.IsVisibleInTree()))
                {
                    var text = node switch { Label l => l.Text, Button b => b.Text, RichTextLabel r => r.GetParsedText(), _ => "" };
                    if (LooksEnglish(text)) GD.Print($"TOUR_ENGLISH {label} {node.Name}: {text.ReplaceLineEndings(" / ")}");
                }
            }
            await Capture($"tour-alerts-{label}");
        }

        static bool LooksEnglish(string text) => !string.IsNullOrWhiteSpace(text) && Regex.IsMatch(text, "[A-Za-z][a-z]{2,}");
    }

    /// <summary>Every name written across the map is the name its country reads by in the current language.</summary>
    private void CheckMapNamesInLanguage(DealOrForceGame game, string label)
    {
        var world = game.VerificationWorld;
        var shown = game.VerificationMapControl.VerificationCountryLabelNames;
        var byMap = world.Nations.GroupBy(n => n.MapIndex).ToDictionary(g => g.Key, g => g.First());
        var wrong = shown.Where(p => byMap.TryGetValue(p.Key, out var n) && n.MapName != p.Value)
            .Select(p => $"{byMap[p.Key].Tag} '{p.Value}' not '{byMap[p.Key].MapName}'").ToArray();
        GD.Print($"TOUR_MAPNAMES {label} language={Loc.Language} names={shown.Count} wrong={wrong.Length}" +
                 (wrong.Length == 0 ? "" : ": " + string.Join(" | ", wrong.Take(6))));
        Check(shown.Count > 0, $"the map has country names to read ({label})");
        Check(wrong.Length == 0, $"the map's country names are in {Loc.Language} ({label})");
    }
}

public sealed partial class GlobePresentation
{
    internal System.Collections.Generic.IReadOnlyDictionary<int, string> VerificationCountryLabelNames => _lastLabelNames;

    /// <summary>
    /// Puts these names on the map where the names stand now, as a placement that finished late does
    /// (BuildCountryLabels with the names it carried). Returns how many countries got a name.
    /// </summary>
    internal int VerificationLandCountryNames((int MapIndex, string Tag, string Name)[] names)
    {
        if (_lastLabelAnchors is null) return 0;
        BuildCountryLabels(_lastLabelAnchors, names.Select(n => new NationLabelSnapshot(n.MapIndex, n.Tag, n.Name)).ToArray());
        return _lastLabelNames.Count;
    }
}
