using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Isolated process only. A manually loaded fleet has no SeaLiftOrder.
    private async Task VerifySeaLiftBadges(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        game.VerificationPause();
        game.VerificationOrderObserver(true);
        await Wait(.6);
        var globe = game.VerificationMapControl;
        var fleet = new Fleet { Id = world.Fleets.Max(f => f.Id) + 1, NationId = world.Player.Id,
            Latitude = 26.5f, Longitude = 138.8f, Name = "Sea marker verification", Hulls = 14 };
        var enabled = globe.MilitaryMarkersEnabled;
        var rng = world.Random.State;
        void Change(bool add)
        {
            world.AccessGate.EnterWrite();
            try
            {
                if (add) world.Fleets.Add(fleet);
                else world.Fleets.Remove(fleet);
                globe.VerificationRefreshSeaMarkers();
            }
            finally { world.AccessGate.ExitWrite(); }
        }
        fleet.Carried.AddRange(new[] { 11, 12, 13, 14, 15, 16 });
        globe.MilitaryMarkersEnabled = true;
        try
        {
            Change(true);
            foreach (var flat in new[] { false, true })
            {
                string view = flat ? "flat" : "globe";
                game.VerificationContinuityView(flat, 26.5f, 138.8f, 8.4f);
                await Wait(.6);
                var first = globe.VerificationSeaAnchor(fleet.Id);
                Check(first.HasValue, view + " manual cargo under a visible fleet on pause");
                await Capture("sea-" + view + "-aboard");
                game.VerificationContinuityView(flat, 26.5f, 141.8f, 8.4f);
                await Wait(.6);
                var second = globe.VerificationSeaAnchor(fleet.Id);
                Check(first is { } a && second is { } b && a.DistanceTo(b) > 5,
                    view + " caption follows the displayed plate after panning");
                await Capture("sea-" + view + "-pan");
                // The campaign shell normally re-enables the layer every frame.
                // Freeze only that writer while the actual globe continues to process.
                var processing = game.IsProcessing();
                game.SetProcess(false);
                try
                {
                    globe.MilitaryMarkersEnabled = false;
                    await Wait(.35);
                    Check(!globe.MilitaryMarkersEnabled && !globe.VerificationSeaLabelPresent,
                        view + " no floating caption when markers are off");
                    await Capture("sea-" + view + "-hidden");
                }
                finally { globe.MilitaryMarkersEnabled = true; game.SetProcess(processing); }
                await Wait(.45);
            }
            game.VerificationContinuityView(false, 26.5f, 138.8f, 8.4f);
            await Wait(.5);
            Check(globe.VerificationSeaAnchor(fleet.Id).HasValue, "showing counters restores the label");
            game.VerificationContinuityView(false, -26.5f, -41.2f, 8.4f);
            await Wait(.55);
            Check(!globe.VerificationSeaLabelPresent, "no caption beyond the globe horizon");
            game.VerificationContinuityView(false, 26.5f, 138.8f, 8.4f);
            await Wait(.6);
            world.AccessGate.EnterWrite();
            try { fleet.Carried.Clear(); globe.VerificationRefreshSeaMarkers(); }
            finally { world.AccessGate.ExitWrite(); }
            await Wait(.35);
            Check(!globe.VerificationSeaLabelPresent, "unloading the last division clears the badge on pause");
            Check(world.IsPaused && world.Random.State == rng, "camera checks consume no simulation randomness");
        }
        finally { Change(false); globe.MilitaryMarkersEnabled = enabled; }
    }

    // Simulate only the platform samples, never minimise a user's real window.
    // Use actual process frames so a second callback cannot consume the restore gate.
    private async Task VerifyDesktopResume(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        try
        {
            game.VerifyWindowSample(true, false);
            await Wait(.5);
            var flags = game.VerifyCounterQueue();
            Check(flags.Coalesced, "1,500 counter reads of a cold tag queue one lookup, leaving the visual pass free of file loading");
            Check(flags.Bounded, "each flag service pass spends at most eight lookups even on cold flags");
            await Wait(.4);
            Check(game.VerifyCounterReady(), "queued flags become available even with the paused army standing still");
            var fps = Engine.MaxFps;
            var fingerprint = CampaignFingerprint.Of(world);
            Check(!game.VerifyWindowHeld, "desktop map active before focus changes");
            game.VerifyWindowSample(false, false);
            await Wait(.3);
            Check(!game.VerifyWindowHeld, "a visible background window still shows map changes");
            game.VerifyWindowSample(false, true);
            await Wait(2.25);
            Check(game.VerifyWindowHeld && game.VerificationBenchViewport().RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled,
                "minimised desktop map holds the last surface");
            // SceneTreeTimer fires after processing. Align to the beginning of a
            // frame before injecting focus, as the OS notification would be.
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            game.VerifyWindowSample(true, false);
            var start = Time.GetTicksUsec();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(game.VerifyWindowHeld && Engine.MaxFps == fps, "first foreground frame restores FPS with the previous surface");
            var first = Time.GetTicksUsec() - start;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!game.VerifyWindowHeld && game.VerificationBenchViewport().RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled,
                "second frame presents the live map");
            GD.Print($"DESKTOP_RESUME first_process_us={first} second_process_us={Time.GetTicksUsec()-start} cap={Engine.MaxFps}");
            for (int i = 0; i < 3; i++)
            {
                game.VerifyWindowSample(false, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(game.VerifyWindowHeld, "repeat minimisation holds map");
                game.VerifyWindowSample(true, false);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(!game.VerifyWindowHeld && Engine.MaxFps == fps, "short focus change has no warm-up wait");
            }
            Check(world.IsPaused && fingerprint == CampaignFingerprint.Of(world),
                "desktop return preserves the paused world's time and fingerprint");
            game.VerificationBenchSpeed(8);
            await Wait(.4);
            var day = world.ElapsedDays;
            game.VerifyWindowSample(false, true);
            await Wait(2.5);
            Check(game.VerifyWindowHeld && world.ElapsedDays > day, "minimised running campaign still advances");
            game.VerifyWindowSample(true, false);
            await Wait(.5);
            Check(!game.VerifyWindowHeld && !world.IsPaused && world.SimulationFault.Length == 0, "returning to a running world restores the map and clock");
        }
        finally
        {
            game.VerifyWindowClear();
        }
    }

    /// <summary>`--verify-bench-only`: graphics time of three views of a paused world, then a watched world at speed 8. The same file in both builds under comparison.</summary>
    private async Task VerifyBench(DealOrForceGame game)
    {
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        game.VerificationBeginObserving();
        await Wait(1.5);
        var viewport = game.VerificationBenchViewport();
        RenderingServer.ViewportSetMeasureRenderTime(viewport.GetViewportRid(), true);
        foreach (var (view, latitude, longitude, distance) in new[] { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("near", 52.5f, 24f, 6.2f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            var sum = 0.0; var count = 0;
            var until = Time.GetTicksMsec() + 4000;
            while (Time.GetTicksMsec() < until)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                sum += RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport.GetViewportRid());
                count++;
            }
            GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH gpu {0} {1:0.00}", view, sum / Math.Max(1, count)));
            await Capture("bench-" + view);
        }
        game.VerificationFocusMap(48f, 14f, 9f);
        await Wait(2.0);
        game.VerificationBenchSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 120f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        await Wait(seconds);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH days {0} seconds {1:0.0} per_second {2:0.00}", game.VerificationWorld.ElapsedDays - day, took, (game.VerificationWorld.ElapsedDays - day) / took));
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH video_mb {0:0} private_mb {1:0}", Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0,
            System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0));
    }
}

public partial class DealOrForceGame
{
    internal (bool Coalesced, bool Bounded) VerifyCounterQueue() => _globe.VerifyCounterQueue();
    internal bool VerifyCounterReady() => _globe.VerifyCounterReady();

    internal void VerifyWindowSample(bool focused, bool minimized) => _desktopProbeState = (focused, minimized);
    internal void VerifyWindowClear() => _desktopProbeState = null;
    internal bool VerifyWindowHeld => _desktopMapHeld && _globe.DesktopMapHeld;
    internal void VerificationBenchSpeed(int speed) => SetSpeed(speed);
    internal SubViewport VerificationBenchViewport() => _globe.VerificationBenchViewport;
}

public sealed partial class GlobePresentation
{
    internal (bool Coalesced, bool Bounded) VerifyCounterQueue()
    {
        _flagsThisSync.Clear();
        _queuedFlagTags.Clear();
        _counterFlagQueue.Clear();
        var started = Time.GetTicksUsec();
        for (int i = 0; i < 1500; ++i) FlagThisSync("FRA");
        GD.Print($"DESKTOP_FLAG_READS stacks=1500 queued={_counterFlagQueue.Count} us={Time.GetTicksUsec()-started}");
        var one = _counterFlagQueue.Count == 1 && _flagsThisSync.Count == 0;
        foreach (var tag in new[] { "GBR", "RUS", "CHN", "USA", "JPN", "IND", "CAN", "MEX", "BRA", "ESP", "ITA" })
            FlagThisSync(tag);
        _servicedFlagFrame = ulong.MaxValue;
        ServiceCounterFlags();
        return (one, _counterFlagQueue.Count >= 4 && _queuedFlagTags.Count == _counterFlagQueue.Count);
    }
    internal bool VerifyCounterReady() => _flagsThisSync.TryGetValue("FRA", out var flag) && flag.Id != 0 && !_queuedFlagTags.Contains("FRA");
    internal SubViewport VerificationBenchViewport => _viewport;
}

public partial class ExportVerification
{
    // Only the isolated development probe alters these in-process catalogue entries.
    // A cold application cache says nothing about the state of the OS disk cache.
    private async Task VerifyColdCounterFlags(DealOrForceGame game)
    {
        game.VerifyWindowSample(true, false);
        var globe = game.VerificationMapControl;
        var world = game.VerificationWorld;
        world.IsPaused = true;
        try
        {
            await Wait(.5);
            var startWorld = CampaignFingerprint.Of(world);
            var warmDeadline = Time.GetTicksMsec() + 30000;
            while (DealOrForceGame.PendingFlagWarmups > 0 && Time.GetTicksMsec() < warmDeadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(DealOrForceGame.PendingFlagWarmups == 0, "roster warm-up is over before measuring uncached lookups");
            var tags = game.VerificationForgetCounterFiles();
            Check(tags.Length == 100, $"100 different file-backed countries found ({tags.Length})");
            var requested = new System.Collections.Generic.Dictionary<string, ulong>(StringComparer.Ordinal);
            var imported = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            ulong slowestFileUs = 0;
            string slowestSprite = "";
            int files = 0;
            DealOrForceGame.ObserveFlagFile = (sprite, begin) =>
            {
                if (begin) { requested[sprite] = Time.GetTicksUsec(); return; }
                if (!requested.Remove(sprite, out var began)) return;
                imported.Add(sprite);
                files++;
                var elapsedUs = Time.GetTicksUsec() - began;
                if (elapsedUs > slowestFileUs) (slowestFileUs, slowestSprite) = (elapsedUs, sprite);
            };
            // The interval includes all process threads. File latency and foreground peaks are measured separately.
            using var process = OperatingSystem.IsWindows() ? System.Diagnostics.Process.GetCurrentProcess() : null;
            var cpuStart = process?.TotalProcessorTime ?? TimeSpan.Zero;
            var start = Time.GetTicksUsec();
            var queued = globe.VerificationCounterRequests(tags);
            var queuedUs = Time.GetTicksUsec() - start;
            Check(requested.Count == 0 && files == 0, "the stack loop starts and joins no file imports");
            Check(queued == tags.Length, "100 national flags coalesce independently across 1,500 stacks");
            int frames = 0;
            ulong worst = 0;
            async Task<bool> Ready(string[] expected, ulong previous = 0)
            {
                frames = 0;
                worst = 0;
                var last = Time.GetTicksUsec();
                var deadline = Time.GetTicksMsec() + 20_000;
                do
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    var now = Time.GetTicksUsec();
                    frames++;
                    worst = Math.Max(worst, now - last);
                    last = now;
                    if (globe.VerificationFlagsReady(expected, previous)) return true;
                } while (Time.GetTicksMsec() < deadline);
                return false;
            }
            var finished = await Ready(tags);
            DealOrForceGame.ObserveFlagFile = null;
            var elapsed = Time.GetTicksUsec() - start;
            process?.Refresh();
            long cpuMs = process is null ? -1 : (long)(process.TotalProcessorTime - cpuStart).TotalMilliseconds;
            GD.Print($"COUNTER_CPU window_us={elapsed} process_ms={cpuMs}");
            Check(finished, "cold counter requests settle without the armies moving");
            var outside = tags.Select(DealOrForceGame.FlagSpriteFor).Where(sprite => !imported.Contains(sprite)).ToArray();
            GD.Print($"COUNTER_IMPORTS collected={files} unobserved={string.Join(",", outside)} slowest_sprite={slowestSprite} request_to_collect_us={slowestFileUs}");
            Check(outside.Length == 0 && slowestFileUs > 0, "cold PNGs include a separate slowest threaded import measurement");
            GD.Print($"COUNTER_COLD tags={tags.Length} enqueue_us={queuedUs} settle_us={elapsed} frames={frames} worst_frame_us={worst} {globe.VerificationFlagStats()}");
            if (!finished) return;
            Check(tags.All(t => DealOrForceGame.FlagTextureFor(t)?.GetInstanceId() == globe.VerificationFlagId(t)),
                "every counter matches its country dossier after streaming");
            var sample = DealOrForceGame.VerificationFlagThumbnails(tags);
            GD.Print($"COUNTER_MIPS small={sample.Small} large={tags.Length - sample.Small} bytes={sample.Bytes} full={sample.Full} wider={sample.Wider}");
            Check(Platform.PlatformProfile.Current?.IsMobile == true
                    ? sample.Small - sample.Wider >= 85 && sample.Full && sample.Pixels
                    : sample.Small == 0,
                "phone cache uses the imported flag mip, preserving the original in the editor and on desktop");
            if (Platform.PlatformProfile.Current?.IsMobile == true)
                Check(sample.Wider > 0 && sample.Bytes < 6 * 1024 * 1024,
                    "stock flags without a mip keep dossier detail in under 6 MiB of base RGBA for 100 flags");
            await VerifyCounterRoster(game, tags);
            // Queue the old PNG and change its meaning before this thread can
            // collect it. Neither answer may displace the other sprite on return.
            var ruler = world.NationByTag("RUS");
            var formerIdeology = ruler.Ideology;
            var formerSprite = DealOrForceGame.FlagSpriteFor(ruler.Tag);
            var one = new[] { ruler.Tag };
            ulong changedId = 0;
            try
            {
                Check(DealOrForceGame.VerificationStartColdFlag(ruler.Tag),
                    "a file request for the previous regime is still in flight");
                ruler.Ideology = formerIdeology == "communism" ? "nationalism" : "communism";
                globe.VerificationCounterRequests(one);
                var settled = await Ready(one) && await WaitForCounterArt(() => DealOrForceGame.PendingFlagWarmups == 0);
                changedId = globe.VerificationFlagId(ruler.Tag);
                Check(settled && formerSprite != DealOrForceGame.FlagSpriteFor(ruler.Tag) &&
                      changedId == DealOrForceGame.FlagTextureFor(ruler.Tag)?.GetInstanceId(),
                    "an earlier file completion cannot restore the former regime on a stationary counter");
            }
            finally { ruler.Ideology = formerIdeology; }
            globe.VerificationCounterRequests(one);
            Check(await Ready(one, changedId) && formerSprite == DealOrForceGame.FlagSpriteFor(ruler.Tag) &&
                  globe.VerificationFlagId(ruler.Tag) == DealOrForceGame.FlagTextureFor(ruler.Tag)?.GetInstanceId(),
                "restoring the regime reuses the correct dossier flag");

            var designs = Enumerable.Range(0, 12).Select(i => "STAND" + i).ToArray();
            void Put(string tag, string colour) => FlagDesignCatalog.Put(new FlagDesign
            {
                Id = "flag_" + tag.ToLowerInvariant(), Pattern = "horizontal",
                Colours = new() { colour, "#dbb337", "#101536" },
                Emblems = new() { new FlagEmblem { Shape = "star" } }
            });
            foreach (var tag in designs) Put(tag, "#214c80");
            await Wait(.15);
            globe.VerificationCounterRequests(designs);
            start = Time.GetTicksUsec();
            Check(await Ready(designs), "mod-defined heraldry finishes on a paused map");
            GD.Print($"COUNTER_DESIGNS tags={designs.Length} settle_us={Time.GetTicksUsec()-start} frames={frames} worst_frame_us={worst} {globe.VerificationFlagStats()}");
            var aliasLimit = Time.GetTicksMsec() + 5000;
            while (!DealOrForceGame.VerificationCounterAlias("FLAG_STAND0") && Time.GetTicksMsec() < aliasLimit)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(DealOrForceGame.VerificationCounterAlias("FLAG_STAND0"), "a mixed-case mod reference finishes under the requested name");
            var old = globe.VerificationFlagId(designs[0]);
            Put(designs[0], "#aa2010");
            await Wait(.1);
            globe.VerificationRequestSingle(designs[0]);
            Check(old != 0 && await Ready(new[] { designs[0] }, old),
                "replacing a design with the same ID invalidates a previous answer");
            Check(DealOrForceGame.FlagTextureFor(designs[0])?.GetInstanceId() == globe.VerificationFlagId(designs[0]),
                "a replacement flag matches its current dossier");

            // Race a custom design change against completion of the old paint job.
            var country = world.NationByTag("FRA");
            var original = country.CustomFlagDesignJson;
            try
            {
                var custom = new FlagDesign { Id = "flag_test", Pattern = "vertical",
                    Colours = new() { "#009933", "#ede1bf", "#6a1122" } };
                country.CustomFlagDesignJson = custom.ToJson();
                var before = DealOrForceGame.FlagForCounter(country.Tag, out var pending);
                Check(pending && before is null, "a cold player design defers counter painting");
                custom.Colours[0] = "#872aaa";
                country.CustomFlagDesignJson = custom.ToJson();
                var current = DealOrForceGame.FlagTextureFor(country.Tag);
                await Wait(.3);
                var plate = DealOrForceGame.FlagForCounter(country.Tag, out pending);
                Check(current is not null && !pending && ReferenceEquals(current, plate),
                    "late completion cannot overwrite a newer custom design");
            }
            finally { country.CustomFlagDesignJson = original; }
            await VerifyCounterEmblems(game, tags);
            Check(DealOrForceGame.VerificationKashmirBanners(),
                "Kashmir reuses regional art for territory, province and culture previews");
            Check(world.IsPaused && CampaignFingerprint.Of(world) == startWorld,
                "flag queue tests leave the paused world unchanged");
        }
        finally
        {
            DealOrForceGame.ObserveFlagFile = null;
            game.VerifyWindowClear();
        }
    }
}

public partial class DealOrForceGame
{
    internal static bool VerificationKashmirBanners()
    {
        var art = RequestedFlagSprite("flag_culture_kashmiri", false, out var pending);
        if (pending || art is null) return false;
        var seat = new Nation { Tag = "REL", DeclaredCulture = "ladakhi", Government = "military_dictatorship" };
        foreach (var (kind, id) in new[] { ("land", "kashmir"), ("region", "in_jk"), ("culture", "kashmiri") })
        {
            seat.FoundNameKind = kind;
            seat.FoundNameId = id;
            if (!ReferenceEquals(ProvisionalFlag(seat), art)) return false;
        }
        return true;
    }

    internal static bool VerificationCounterAlias(string sprite) =>
        !BeginCounterSprite(sprite) && FlagCache.TryGetValue(sprite, out var texture) && texture is not null;

    internal static (int Small, int Wider, long Bytes, bool Full, bool Pixels) VerificationFlagThumbnails(string[] tags)
    {
        // Take this before the editor-original check itself fills the full-size cache.
        var large = FlagCache.Values.Where(t => t is not null).Distinct().ToArray();
        long bytesSmall = FlagThumbnails.Values.Sum(t => (long)t.GetWidth() * t.GetHeight() * 4);
        long bytesLarge = large.Sum(t => (long)t.GetWidth() * t.GetHeight() * 4);
        GD.Print($"COUNTER_CACHE thumbnails={FlagThumbnails.Count} thumb_rgba={bytesSmall} other={large.Length} other_rgba={bytesLarge}");
        int small = 0, wider = 0;
        bool full = true, pixels = true;
        long bytes = 0;
        foreach (var tag in tags)
        {
            var sprite = FlagSpriteFor(tag);
            var texture = FlagTextureFor(tag);
            if (texture is null) continue;
            bytes += (long)texture.GetWidth() * texture.GetHeight() * 4;
            if (!FlagThumbnails.TryGetValue(sprite, out var cached) || cached != texture ||
                texture.GetWidth() < FlagThumbnailWidth || texture.GetWidth() >= 2 * FlagThumbnailWidth) continue;
            // Check one imported mip and one larger thumbnail made from a single-level source.
            ++small;
            var reduced = texture.GetWidth() > FlagThumbnailWidth;
            if (reduced) ++wider;
            if ((reduced ? wider : small - wider) > 1) continue;
            var original = FlagSpriteTexture(sprite);
            full &= original != texture && original?.GetWidth() > texture.GetWidth() && FlagTextureFor(tag) == texture;
            using var expected = StoredPicture.CpuOnly(original, FlagThumbnailWidth);
            using var actual = texture.GetImage();
            if (expected is null || actual is null) { pixels = false; continue; }
            expected.ClearMipmaps();
            expected.Convert(Image.Format.Rgba8);
            for (var w = expected.GetWidth() / 2; w >= FlagThumbnailWidth; w /= 2) expected.ShrinkX2();
            actual.ClearMipmaps();
            pixels &= expected.GetSize() == actual.GetSize() &&
                expected.GetData().AsSpan().SequenceEqual(actual.GetData());
        }
        return (small, wider, bytes, small > 0 && full, small > 0 && pixels);
    }

    internal static bool VerificationStartColdFlag(string tag)
    {
        var sprite = FlagSpriteFor(tag);
        FlagCache.Remove(sprite);
        FlagThumbnails.Remove(sprite);
        FlagForCounter(tag, out var pending);
        return pending && (ReadingThumbnails.ContainsKey(sprite) || FlagsLoading.ContainsKey(sprite));
    }

    internal string[] VerificationForgetCounterFiles()
    {
        var tags = new System.Collections.Generic.List<string>();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        // The HUD is independently entitled to request its own flag immediately.
        // Keep that always-visible sprite out of the cold counter sample.
        if (_campaign.Player is { } player) seen.Add(FlagSprite(player.Tag, out _));
        foreach (var nation in _campaign.Nations)
        {
            var sprite = FlagSprite(nation.Tag, out _);
            if (string.IsNullOrWhiteSpace(sprite) || !string.IsNullOrEmpty(nation.CustomFlagDesignJson) ||
                FlagCatalog.NeedsRegionalBanner(_campaign, nation, sprite) || SpriteCatalog.ActiveDesign(sprite) is not null ||
                !ResourceLoader.Exists(SpriteCatalog.TextureOf(sprite, $"res://game/gfx/flags/{sprite}.png")) ||
                !seen.Add(sprite)) continue;
            FlagCache.Remove(sprite);
            FlagThumbnails.Remove(sprite);
            tags.Add(nation.Tag);
            if (tags.Count == 100) break;
        }
        return tags.ToArray();
    }
}

public sealed partial class GlobePresentation
{
    internal int VerificationCounterRequests(string[] tags)
    {
        _slowestFlagTicks = _flagLookups = _flagDeferrals = 0;
        foreach (var tag in tags) _flagsThisSync.Remove(tag);
        for (int i = 0; i < 15; i++)
            foreach (var tag in tags) FlagThisSync(tag);
        return _counterFlagQueue.Count(t => tags.Contains(t));
    }

    internal void VerificationRequestSingle(string tag) => FlagThisSync(tag);
    internal ulong VerificationFlagId(string tag) => _flagsThisSync.TryGetValue(tag, out var value) ? value.Id : 0;
    internal bool VerificationFlagsReady(string[] tags, ulong old) =>
        tags.All(t => !_queuedFlagTags.Contains(t) && VerificationFlagId(t) != 0 && VerificationFlagId(t) != old);
    internal string VerificationFlagStats() =>
        $"requests={_flagLookups} deferred={_flagDeferrals} peak_us={_slowestFlagTicks * 1_000_000L / System.Diagnostics.Stopwatch.Frequency} waiting={_counterFlagQueue.Count}";
}

public sealed partial class GlobePresentation
{
    internal void VerificationRefreshSeaMarkers()
    {
        BuildFleetMarkers(_campaign);
        UpdateFleetMarkers();
        UpdateSeaLiftPreview();
    }

    internal bool VerificationSeaLabelPresent =>
        _seaBadgeLayout.Any(item => item.Text == Loc.Format("⚓ {0:N0} aboard", 6));

    internal Vector2? VerificationSeaAnchor(int id)
    {
        if (!_fleetNodes.TryGetValue(id, out var marker) || !TryCounterScreenRoom(marker.Plate, out var r)) return null;
        foreach (var item in _seaBadgeLayout)
            if (item.Text == Loc.Format("⚓ {0:N0} aboard", 6) && r.GetCenter().DistanceTo(item.Plate.GetCenter()) <= 2)
                return item.Plate.GetCenter();
        return null;
    }
}
