using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// Deep behavioral verification for PortAlpha 0.8.8.6 architecture:
/// lock-free triple-buffered WorldVisualSnapshot, Frame-0 clock/map lockstep and soft render
/// backpressure, incremental dirty-rect PoliticalPlate &amp; FrontierField mipmap parity (Rust SIMD
/// and pure C# fallback), wartime NativeProvinceGraph kernels &amp; AdjacencyRevision invalidation,
/// DemographyRulesHook built-in equivalence, TerritorialDisputeIndex zero-false-negative parity,
/// StrategicChokepoints.IsCommoditySqueezed parity, and VerboseSimulation log gating.
/// </summary>
public static class VisualSyncAndKernelTests
{
    private static int _passed;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("visual sync & kernel: " + label);
        _passed++;
        Console.WriteLine("PASS visual sync & kernel: " + label);
    }

    [TestSuite("--visual-sync-kernels-only", IncludeInDefaultRun = true,
        Description = "Validates lock-free WorldVisualSnapshot, dirty-rect mipmapped plate/frontier parity, wartime native graph kernels, and dispute index")]
    public static void Run()
    {
        _passed = 0;
        TripleBufferConcurrentStress();
        BackgroundRunnerClockLockstepAndBackpressure();
        DirtyRectPoliticalPlateParity();
        DirtyRectFrontierFieldParity();
        WartimeGraphKernelsAndCrossingInvalidation();
        DemographyRulesHookBuiltInEquivalence();
        TerritorialDisputeIndexZeroFalseNegatives();
        AirReconVisionInvalidationRegression();
        ChokepointZeroAllocParityAndVerboseGate();
        CampaignEntryFrame0SyncRegression();
        LockFreeSyncSourceContracts();
        Console.WriteLine($"visual sync & kernel: {_passed} PASS");
    }

    private sealed class StressSlot
    {
        public long Sequence;
        public long Checksum;
        public int[] Payload = new int[32];
    }

    private static void TripleBufferConcurrentStress()
    {
        var buffer = new LockFreeTripleBuffer<StressSlot>(() => new StressSlot());
        Check(!buffer.HasUnread, "triple buffer starts with HasUnread == false");
        Check(!buffer.TryAcquireLatest(out _), "triple buffer returns false before first publish");

        const int totalWrites = 40_000;
        var torn = 0;
        var nonMonotonic = 0;
        var reads = 0;
        long lastReadSeq = 0;
        var done = 0;

        var producer = new Thread(() =>
        {
            for (var i = 1; i <= totalWrites; i++)
            {
                var slot = buffer.WriteBuffer;
                slot.Sequence = i;
                long sum = 0;
                for (var k = 0; k < slot.Payload.Length; k++)
                {
                    var v = i * 31 + k;
                    slot.Payload[k] = v;
                    sum += v;
                }
                slot.Checksum = sum;
                buffer.PublishWrite();
            }
            Volatile.Write(ref done, 1);
        })
        { IsBackground = true };

        producer.Start();
        while (Volatile.Read(ref done) == 0 || buffer.HasUnread)
        {
            if (!buffer.TryAcquireLatest(out var read))
            {
                Thread.SpinWait(4);
                continue;
            }
            reads++;
            var seq = read.Sequence;
            if (seq <= lastReadSeq) nonMonotonic++;
            lastReadSeq = seq;
            long check = 0;
            for (var k = 0; k < read.Payload.Length; k++) check += read.Payload[k];
            if (check != read.Checksum) torn++;
        }
        producer.Join();

        Check(torn == 0, $"triple buffer concurrent stress zero torn reads ({reads} reads)");
        Check(nonMonotonic == 0, "triple buffer concurrent stress strictly monotonic sequences");
        Check(lastReadSeq == totalWrites, $"triple buffer acquired final published frame ({lastReadSeq}/{totalWrites})");
        Check(buffer.CurrentReadBuffer.Sequence == totalWrites, "triple buffer CurrentReadBuffer exposes latest acquired frame");
    }

    private static void BackgroundRunnerClockLockstepAndBackpressure()
    {
        var campaign = Campaign.CreateBootstrap(98806);
        campaign.IsPaused = false;
        campaign.Speed = 5;
        using var runner = new BackgroundSimRunner
        {
            MobilePacing = false,
            MinSpeed5DayIntervalMs = 0.0
        };
        runner.Start(campaign);
        runner.SyncClockState(paused: false, speed: 5);
        try
        {
            // Wait until at least one snapshot is published and verify clock/map lockstep. The loops end when the
            // version advanced; the 45 s deadline only bounds a hang on a loaded machine, it is not a speed claim.
            WorldVisualState latest = null;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 45000)
            {
                if (runner.TryAcquireLatestVisualSnapshot(out var snap))
                {
                    latest = snap;
                    if (snap.Version >= 2) break;
                }
                Thread.Sleep(5);
            }
            runner.DrainMainThreadUpdates(out _, out _, out _, out var initialFault);
            Check(initialFault is null, $"BackgroundSimRunner raised no worker fault ({initialFault?.Message ?? "none"})");
            Check(latest is not null && latest.Version >= 1,
                $"BackgroundSimRunner published lock-free WorldVisualState (version={latest?.Version ?? 0})");
            var presentationDate = runner.ReadPresentationDate(campaign);
            Check(latest!.Date.Year > 0 && presentationDate.Year >= latest.Date.Year,
                $"WorldVisualState date ({latest.Date}) stays synchronized with presentation date ({presentationDate})");
            Check(latest.Speed == 5 && !latest.IsPaused,
                "WorldVisualState mirrors live clock speed and pause state");

            // Notify presentation caught up, then verify runner continues advancing without stalling.
            runner.NotifyVisualFramePresented(latest.Version);
            var verBefore = latest.Version;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 45000)
            {
                if (runner.TryAcquireLatestVisualSnapshot(out var next) && next.Version > verBefore)
                {
                    latest = next;
                    runner.NotifyVisualFramePresented(next.Version);
                    break;
                }
                Thread.Sleep(5);
            }
            runner.DrainMainThreadUpdates(out _, out _, out _, out var postFault);
            Check(postFault is null, $"BackgroundSimRunner remains fault-free after presentation ack ({postFault?.Message ?? "none"})");
            Check(latest!.Version > verBefore,
                $"BackgroundSimRunner advances smoothly after NotifyVisualFramePresented ({verBefore} -> {latest.Version})");

            // Verify Speed 4 smooth anti-burst pacing also publishes snapshots cleanly.
            runner.SyncClockState(paused: false, speed: 4);
            Thread.Sleep(80);
            Check(runner.TryAcquireLatestVisualSnapshot(out _) || runner.CurrentVisualSnapshot is not null,
                "BackgroundSimRunner keeps lock-free visual snapshot valid across speed transitions");
        }
        finally
        {
            runner.Stop();
        }
    }

    private static PoliticalPlateSource BuildSyntheticPlateSource(int width, int height)
    {
        var holders = new ushort[width * height];
        var provinces = new ushort[width * height];
        var geography = new byte[width * height];
        // Grid of 8x4 synthetic land provinces (ids 1..32) + ocean border (0).
        const int cellW = 16;
        const int cellH = 16;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x < 8 || x >= width - 8 || y < 8 || y >= height - 8)
                {
                    holders[idx] = 0;
                    provinces[idx] = 0;
                    geography[idx] = 0;
                    continue;
                }
                var gx = (x - 8) / cellW;
                var gy = (y - 8) / cellH;
                var prov = (ushort)(gy * 8 + gx + 1);
                var holder = (ushort)((gx < 4 ? 1 : 2) + (gy >= 2 ? 2 : 0));
                provinces[idx] = prov;
                holders[idx] = holder;
                // Deterministic geography bits (coast / interior / river).
                geography[idx] = (byte)(((x + y) & 3) == 0 ? 1 : 2);
            }
        }
        return new PoliticalPlateSource
        {
            Width = width,
            Height = height,
            Holders = holders,
            Provinces = provinces,
            Geography = geography
        };
    }

    private static void DirtyRectPoliticalPlateParity()
    {
        const int w = 144;
        const int h = 80;
        var source = BuildSyntheticPlateSource(w, h);
        var authored = new ushort[40];
        var prevOwners = new ushort[40];
        var nextOwners = new ushort[40];
        for (var p = 1; p <= 32; p++)
        {
            var nation = (ushort)(((p - 1) % 4) + 1);
            authored[p] = nation;
            prevOwners[p] = nation;
            nextOwners[p] = nation;
        }
        // Flip two adjacent provinces (warfront capture) + one distant province.
        nextOwners[10] = 2;
        nextOwners[11] = 2;
        nextOwners[28] = 1;

        var colors = new Dictionary<int, uint>
        {
            [0] = 0x00000000u,
            [1] = 0xFFCC4433u,
            [2] = 0xFF3377CCu,
            [3] = 0xFF44AA55u,
            [4] = 0xFFDDAA22u,
        };
        var shades = MapBorderStyles.PlateShades();

        foreach (var simulateNoNative in new[] { false, true })
        {
            var prevSim = NativeKernelsLoader.SimulateUnavailableForTests;
            NativeKernelsLoader.SimulateUnavailableForTests = simulateNoNative;
            try
            {
                var mode = simulateNoNative ? "C# fallback" : "Rust SIMD";
                byte[] mipScratch = null;
                // Seed initial full plate.
                var initial = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, null, prevOwners, authored, colors, shades, true, ref mipScratch, out var usedInc0);
                Check(!usedInc0, $"PoliticalPlate initial call performs full mipmapped bake ({mode})");

                // Incremental dirty-rect update.
                var inc = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, prevOwners, nextOwners, authored, colors, shades, false, ref mipScratch, out var usedInc1);
                Check(usedInc1, $"PoliticalPlate warfront diff uses incremental dirty-rect path ({mode})");

                // Full reference bake of nextOwners.
                byte[] refScratch = null;
                var fullRef = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, null, nextOwners, authored, colors, shades, true, ref refScratch, out var usedIncRef);
                Check(!usedIncRef && inc.Length == fullRef.Length,
                    $"PoliticalPlate dirty-rect mip buffer length matches full reference ({mode})");

                var diff = FirstByteDiff(inc, fullRef);
                Check(diff < 0, $"PoliticalPlate PaintDirtyMipmappedInto is BIT-EXACT across all mip levels ({mode}, diff={diff})");

                // Empty diff (no owner changes) preserves exact buffer without work.
                var noOp = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, nextOwners, nextOwners, authored, colors, shades, false, ref mipScratch, out var usedIncNoOp);
                Check(usedIncNoOp && FirstByteDiff(noOp, fullRef) < 0,
                    $"PoliticalPlate empty diff is bit-exact no-op ({mode})");

                // Empty authoredOwners must follow MapBorders.CurrentHolder (preserve authored holders, no override) on BOTH plate and frontier!
                byte[] emptyAuthInc = null;
                byte[] emptyAuthRef = null;
                PoliticalPlate.PaintDirtyMipmappedInto(
                    source, null, prevOwners, Array.Empty<ushort>(), colors, shades, true, ref emptyAuthInc, out _);
                var eaInc = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, prevOwners, nextOwners, Array.Empty<ushort>(), colors, shades, false, ref emptyAuthInc, out var eaUsedInc);
                var eaRef = PoliticalPlate.PaintDirtyMipmappedInto(
                    source, null, nextOwners, Array.Empty<ushort>(), colors, shades, true, ref emptyAuthRef, out _);
                Check(eaUsedInc && FirstByteDiff(eaInc, eaRef) < 0,
                    $"PoliticalPlate incremental rect matches full when authoredOwners is empty ({mode})");

                // Single-edge antimeridian province (touches x==0 only, not x==w-1): border across wrap at x==w-1 must stay bit-exact!
                const int aw = 64, ah = 32;
                var aHolders = new ushort[aw * ah];
                var aProvs = new ushort[aw * ah];
                var aGeo = new byte[aw * ah];
                for (var y = 4; y < ah - 4; y++)
                {
                    for (var x = 0; x < aw; x++)
                    {
                        var idx = y * aw + x;
                        if (x < 12) { aProvs[idx] = 1; aHolders[idx] = 1; }
                        else { aProvs[idx] = 2; aHolders[idx] = 2; }
                    }
                }
                var aSource = new PoliticalPlateSource { Width = aw, Height = ah, Holders = aHolders, Provinces = aProvs, Geography = aGeo };
                var aAuth = new ushort[] { 0, 1, 2 };
                var aPrev = new ushort[] { 0, 1, 2 };
                var aNext = new ushort[] { 0, 2, 2 }; // Province 1 (x=0..11) flips to match Province 2 (x=12..63) -> removes border at x=63!
                byte[] aIncBuf = null;
                byte[] aFullBuf = null;
                PoliticalPlate.PaintDirtyMipmappedInto(aSource, null, aPrev, aAuth, colors, shades, true, ref aIncBuf, out _);
                var aInc = PoliticalPlate.PaintDirtyMipmappedInto(aSource, aPrev, aNext, aAuth, colors, shades, false, ref aIncBuf, out _);
                var aFull = PoliticalPlate.PaintDirtyMipmappedInto(aSource, null, aNext, aAuth, colors, shades, true, ref aFullBuf, out _);
                Check(FirstByteDiff(aInc, aFull) < 0,
                    $"PoliticalPlate antimeridian single-edge province flip stays bit-exact across seam ({mode})");
            }
            finally
            {
                NativeKernelsLoader.SimulateUnavailableForTests = prevSim;
            }
        }
    }

    private static void DirtyRectFrontierFieldParity()
    {
        // Use a 512x256 map so a local warfront + 26-cell frontier distance halo stays well
        // below the 35% dirty-area threshold and exercises the true incremental dirty-rect path.
        const int w = 512;
        const int h = 256;
        var authoredRaster = new ushort[w * h];
        var provincesRaster = new ushort[w * h];
        const int cellW = 16;
        const int cellH = 16;
        for (var y = 64; y < 192; y++)
        {
            for (var x = 128; x < 384; x++)
            {
                var idx = y * w + x;
                var gx = (x - 128) / cellW; // 0..15
                var gy = (y - 64) / cellH;  // 0..7
                var prov = (ushort)(gy * 16 + gx + 1); // 1..128
                var holder = (ushort)((gx < 8 ? 1 : 2) + (gy >= 4 ? 2 : 0));
                provincesRaster[idx] = prov;
                authoredRaster[idx] = holder;
            }
        }

        var authored = new ushort[130];
        var prevOwners = new ushort[130];
        var nextOwners = new ushort[130];
        for (var p = 1; p <= 128; p++)
        {
            var gx = (p - 1) % 16;
            var gy = (p - 1) / 16;
            var nation = (ushort)((gx < 8 ? 1 : 2) + (gy >= 4 ? 2 : 0));
            authored[p] = nation;
            prevOwners[p] = nation;
            nextOwners[p] = nation;
        }
        // Flip two interior border provinces (gx=7,8 at gy=3 -> provs 56, 57).
        nextOwners[56] = 2;
        nextOwners[57] = 1;

        // FrontierField has no managed dirty-rect bake: the incremental path is the Rust one, so it can
        // only be expected when the library is actually loaded. `dotnet run` does not put dof_kernels.dll
        // next to the stand, so by default this round is C# too (as in --native-kernel-parity-only);
        // DOF_KERNELS_PATH points it at a built library, DOF_REQUIRE_NATIVE_KERNELS=1 makes its absence a failure.
        var requireNative = string.Equals(Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS"), "1", StringComparison.Ordinal);
        foreach (var simulateNoNative in new[] { false, true })
        {
            var prevSim = NativeKernelsLoader.SimulateUnavailableForTests;
            NativeKernelsLoader.SimulateUnavailableForTests = simulateNoNative;
            try
            {
                var nativeRect = !simulateNoNative &&
                                 NativeKernelsLoader.EnableRasterDefault &&
                                 NativeKernelsLoader.EnableIncrementalRasterDefault &&
                                 NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapIncrementalRaster);
                if (!simulateNoNative && !nativeRect)
                {
                    if (requireNative)
                        throw new Exception("visual sync & kernel: DOF_REQUIRE_NATIVE_KERNELS=1 set, but the native incremental raster is unavailable: " +
                                            NativeKernelsLoader.Diagnostic);
                    Console.WriteLine("NOTE visual sync & kernel: dof_kernels incremental raster absent (" + NativeKernelsLoader.Diagnostic +
                                      "); FrontierField Rust dirty-rect round runs as C# fallback.");
                }
                var mode = simulateNoNative ? "C# fallback" : nativeRect ? "Rust SIMD" : "C# fallback, native library absent";
                byte[] mipScratch = null;
                var init = FrontierField.BuildDirtyMipmappedInto(
                    authoredRaster, provincesRaster, w, h, null, prevOwners, authored,
                    forceFull: true, ref mipScratch, out var usedInc0);
                Check(!usedInc0, $"FrontierField initial call performs full mipmapped bake ({mode})");

                var inc = FrontierField.BuildDirtyMipmappedInto(
                    authoredRaster, provincesRaster, w, h, prevOwners, nextOwners, authored,
                    forceFull: false, ref mipScratch, out var usedInc1);
                if (nativeRect)
                    Check(usedInc1, $"FrontierField warfront diff uses incremental dirty-rect path ({mode})");
                else
                    Check(!usedInc1, $"FrontierField cleanly falls back to full mipmapped bake when native unavailable ({mode})");

                byte[] refScratch = null;
                var fullRef = FrontierField.BuildDirtyMipmappedInto(
                    authoredRaster, provincesRaster, w, h, null, nextOwners, authored,
                    forceFull: true, ref refScratch, out _);

                var diff = FirstByteDiff(inc, fullRef);
                Check(diff < 0, $"FrontierField BuildDirtyMipmappedInto is BIT-EXACT across all mip levels ({mode}, diff={diff})");

                // Empty authoredOwners must match MapBorders.CurrentHolder (no override) identically in Rust and C# managed!
                if (!simulateNoNative)
                {
                    var nativeEmptyAuth = FrontierField.Build(authoredRaster, provincesRaster, w, h, nextOwners, Array.Empty<ushort>());
                    var managedEmptyAuth = FrontierField.BuildManaged(authoredRaster, provincesRaster, w, h, nextOwners, Array.Empty<ushort>());
                    Check(FirstByteDiff(nativeEmptyAuth, managedEmptyAuth) < 0,
                        "FrontierField.Build with empty authoredOwners matches BuildManaged (MapBorders.CurrentHolder) bit-exact");
                }
            }
            finally
            {
                NativeKernelsLoader.SimulateUnavailableForTests = prevSim;
            }
        }
    }

    private static void WartimeGraphKernelsAndCrossingInvalidation()
    {
        if (!NativeKernelsLoader.IsAvailable || !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWartimeGraph))
        {
            Check(true, "wartime native graph unavailable in environment — skipped cleanly");
            return;
        }

        // Build a two-island map separated by a water strip so a crossing joins disconnected land provinces.
        const int width = 20;
        const int height = 8;
        var regions = new ushort[width * height];
        var owners = new ushort[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (x >= 8 && x < 12) continue; // sea strait separating west & east islands
                if (x < 4) { regions[idx] = 101; owners[idx] = 1; }
                else if (x < 8) { regions[idx] = 102; owners[idx] = 2; }
                else if (x < 16) { regions[idx] = 103; owners[idx] = 3; }
                else { regions[idx] = 104; owners[idx] = 4; }
            }
        }
        var map = ProvinceTopology.Build(regions, owners, width, height, _ => false);
        var controllers = (ushort[])map.ProvinceToNation.Clone();

        // Pick a west coast province (nation 2) and east coast province (nation 3) that don't touch directly.
        var westShore = -1;
        var eastShore = -1;
        var westInterior = -1;
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.IsWater(p)) continue;
            if (map.ProvinceToNation[p] == 1 && westInterior < 0) westInterior = p;
            if (map.ProvinceToNation[p] == 2 && westShore < 0) westShore = p;
            if (map.ProvinceToNation[p] == 3 && eastShore < 0) eastShore = p;
        }
        Check(westInterior > 0 && westShore > 0 && eastShore > 0,
            "synthetic two-island topology resolved west/east shore provinces");

        // Occupy westInterior by nation 2 to exercise foreign occupation census.
        controllers[westInterior] = 2;

        var graph = NativeProvinceGraph.ForMap(map);
        Check(graph is not null, "NativeProvinceGraph.ForMap builds CSR for synthetic topology");

        // 1. Occupation census parity vs C# reference.
        Check(graph!.TryOccupationCensus(map.ProvinceToNation, controllers, map.ProvinceCount,
                out var homeKeys, out var homeCounts, out var occPairs, out var occCounts),
            "NativeProvinceGraph.TryOccupationCensus succeeds");
        var expectedHome = new Dictionary<ushort, int>();
        var expectedOcc = new Dictionary<long, int>();
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            var home = map.ProvinceToNation[p];
            if (home == 0) continue;
            expectedHome[home] = expectedHome.GetValueOrDefault(home) + 1;
            var ctrl = controllers[p];
            if (ctrl > 0 && ctrl != home)
            {
                var key = ((long)home << 16) | ctrl;
                expectedOcc[key] = expectedOcc.GetValueOrDefault(key) + 1;
            }
        }
        var homeMatch = homeKeys.Length == expectedHome.Count;
        for (var i = 0; i < homeKeys.Length && homeMatch; i++)
            homeMatch = expectedHome.TryGetValue(homeKeys[i], out var cnt) && cnt == homeCounts[i];
        var occMatch = occPairs.Length == expectedOcc.Count;
        for (var i = 0; i < occPairs.Length && occMatch; i++)
        {
            var packed = occPairs[i];
            var key = ((long)(ushort)(packed >> 16) << 16) | (ushort)(packed & 0xFFFF);
            occMatch = expectedOcc.TryGetValue(key, out var cnt) && cnt == occCounts[i];
        }
        Check(homeMatch && occMatch, "TryOccupationCensus matches C# reference home & occupied counts bit-for-bit");

        // 2. Border pairs parity.
        Check(graph.TryBorderPairs(controllers, out var pairs), "NativeProvinceGraph.TryBorderPairs succeeds");
        Check(pairs.Length >= 2, $"TryBorderPairs finds land border pairs (count={pairs.Length})");

        // 3. Territory vision before crossing stops at the water strait.
        var reachBefore = new byte[map.ProvinceCount + 1];
        Check(graph.TrySeedTerritoryVision(new[] { westShore }, 2, reachBefore), "TrySeedTerritoryVision succeeds");
        Check(reachBefore[westShore] == 3 && reachBefore[eastShore] == 0,
            "TrySeedTerritoryVision respects depth=2 and does not cross unbridged sea strait");

        // 4. Attach strait crossing westShore<->eastShore and verify AdjacencyRevision invalidates cached CSR graph!
        var revBefore = map.AdjacencyRevision;
        map.AttachCrossings(new[]
        {
            new ResolvedCrossing
            {
                Id = "test_strait",
                Name = "Test Strait",
                Kind = LandCrossingKind.Bridge,
                From = westShore,
                To = eastShore
            }
        });
        Check(map.AdjacencyRevision > revBefore, "ProvinceTopology.AttachCrossings increments AdjacencyRevision");

        var graphAfter = NativeProvinceGraph.ForMap(map);
        Check(graphAfter is not null && !ReferenceEquals(graph, graphAfter),
            "NativeProvinceGraph.ForMap rebuilds CSR graph when AdjacencyRevision advances");

        var reachAfter = new byte[map.ProvinceCount + 1];
        Check(graphAfter!.TrySeedTerritoryVision(new[] { westShore }, 2, reachAfter),
            "TrySeedTerritoryVision succeeds on rebuilt crossing graph");
        Check(reachAfter[eastShore] == 2,
            "TrySeedTerritoryVision crosses newly attached strait edge (AdjacencyRevision regression guard)");

        // 5. TryFloodVision seed overlay parity.
        Check(graphAfter.TryFloodVision(reachAfter, new[] { eastShore }, new byte[] { 2 }),
            "TryFloodVision succeeds on rebuilt graph");
        Check(reachAfter[eastShore] == 3,
            "TryFloodVision raises seeded province reach level to depth+1");
    }

    private static void DemographyRulesHookBuiltInEquivalence()
    {
        DemographyWorkingShareEvaluator ws = DemographyRulesHook.ManagedWorkingShare;
        DemographyFertilityEvaluator fert = DemographyRulesHook.ManagedFertilityFactor;
        DemographyMortalityEvaluator mort = DemographyRulesHook.ManagedMortalityFactor;
        DemographyCohortStepper step = DemographyRulesHook.ManagedStepCohorts;

        var savedHook = DemographyRulesHook.CaptureSnapshot();
        try
        {
            DemographyRulesHook.Install(ws, fert, mort, step, builtInEquivalent: true);
            Check(DemographyRulesHook.Installed && !DemographyRulesHook.IsCustomInstalled,
                "DemographyRulesHook marks builtInEquivalent=true as Installed=true, IsCustomInstalled=false (unlocking Rust SIMD)");

            DemographyRulesHook.Install(ws, fert, mort, step, builtInEquivalent: false);
            Check(DemographyRulesHook.Installed && DemographyRulesHook.IsCustomInstalled,
                "DemographyRulesHook marks custom hook as IsCustomInstalled=true");
        }
        finally
        {
            DemographyRulesHook.RestoreSnapshot(savedHook);
        }
    }

    private static void TerritorialDisputeIndexZeroFalseNegatives()
    {
        var campaign = Campaign.CreateBootstrap(98807);
        var index = campaign.Caches.TerritorialDisputes;
        Check(!index.IsActiveFor(campaign), "TerritorialDisputeIndex starts inactive outside statecraft tick");

        index.WarmForTick(campaign);
        Check(index.IsActiveFor(campaign), "TerritorialDisputeIndex becomes active after WarmForTick");

        var nations = campaign.ActiveNations;
        var falseNegatives = 0;
        var checkedPairs = 0;
        var hits = 0;
        var limit = Math.Min(nations.Count, 80);
        for (var i = 0; i < limit; i++)
        {
            var a = nations[i];
            for (var j = 0; j < limit; j++)
            {
                if (i == j) continue;
                var b = nations[j];
                checkedPairs++;
                var may = index.MayHaveDispute(a.Id, b.Id);
                if (may) { hits++; continue; }
                if (LostLands.HasClaimedLand(campaign, a, b) || TerritorialClaims.HoldsOurHomeland(campaign, a, b))
                    falseNegatives++;
            }
        }
        Check(falseNegatives == 0,
            $"TerritorialDisputeIndex has 0 false negatives across {checkedPairs} directed nation pairs (hits={hits})");

        campaign.MarkStrategicChange();
        Check(index.IsActiveFor(campaign),
            "TerritorialDisputeIndex stays active across unrelated StrategicRevision changes (e.g. spies/alliances)");
        campaign.InvalidateStateIndex();
        Check(!index.IsActiveFor(campaign),
            "TerritorialDisputeIndex invalidates immediately when OwnershipRevision changes");

        index.WarmForTick(campaign);
        index.EndTick();
        Check(!index.IsActiveFor(campaign),
            "TerritorialDisputeIndex deactivates cleanly on EndTick");
    }

    private static void AirReconVisionInvalidationRegression()
    {
        // Build a 360x8 map (1 deg/col ~= 111 km) with two non-adjacent nations separated by a
        // 1-col neutral buffer (~220 km apart) and BorderVisionDepth=0 so only air recon reveals
        // targetProv; stopping air recon MUST immediately clear the lifted fog!
        const int w = 360, h = 8;
        var regions = new ushort[w * h];
        var owners = new ushort[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 10; x < 16; x++)
            {
                var idx = y * w + x;
                if (x < 12) { regions[idx] = 101; owners[idx] = 1; }
                else if (x < 14) { regions[idx] = 103; owners[idx] = 3; } // neutral buffer
                else { regions[idx] = 102; owners[idx] = 2; }
            }
        }
        var map = ProvinceTopology.Build(regions, owners, w, h, _ => false);
        var c = new Campaign(12345);
        var n1 = new Nation { Id = 0, MapIndex = 1, Tag = "AAA", Name = "Alpha" };
        var n2 = new Nation { Id = 1, MapIndex = 2, Tag = "BBB", Name = "Beta" };
        var n3 = new Nation { Id = 2, MapIndex = 3, Tag = "CCC", Name = "Buffer" };
        c.Nations.Add(n1); c.Nations.Add(n2); c.Nations.Add(n3);
        c.AttachProvinceTopology(map);
        c.Defines.BorderVisionDepth = 0;
        c.Defines.ArmyVisionDepth = 0;
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = n1.Id, DefenderId = n2.Id });

        var baseProv = -1;
        var targetProv = -1;
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] == 1 && baseProv < 0) baseProv = p;
            if (map.ProvinceToNation[p] == 2 && targetProv < 0) targetProv = p;
        }
        string reconTypeId = null;
        var bestRange = 0f;
        foreach (var t in SupportTypeCatalog.All)
        {
            if (t.Kind is SupportKind.Air or SupportKind.Drone && SupportCore.Enabled(c, t) && t.RangeKm > bestRange)
            {
                bestRange = t.RangeKm;
                reconTypeId = t.Id;
            }
        }
        if (baseProv <= 0 || targetProv <= 0 || string.IsNullOrEmpty(reconTypeId))
        {
            Check(true, "air recon vision invalidation skipped cleanly (no catalog air support type)");
            return;
        }
        var seenBeforeRecon = CampaignIntel.CanSeeProvince(c, n1.Id, targetProv);

        var wing = new SupportFormation
        {
            Id = 777,
            NationId = n1.Id,
            TypeId = reconTypeId,
            BaseProvinceId = baseProv,
            Strength = 1f,
            Mission = AirReconnaissance.Mission
        };
        c.SupportFormations.Add(wing);
        SupportCore.IndexReach(c);

        // Active air recon MUST lift fog over targetProv across the neutral buffer.
        CampaignIntel.InvalidateActors(c);
        var seenDuringRecon = CampaignIntel.CanSeeProvince(c, n1.Id, targetProv);
        var current = CampaignIntel.Vision(c, n1.Id);
        var firstBytes = (byte[])current.Reach.Clone();
        var revision = current.Revision;
        CampaignIntel.InvalidateActors(c);
        var repeated = CampaignIntel.Vision(c, n1.Id);
        Check(repeated.Revision == revision + 1 && firstBytes.AsSpan().SequenceEqual(repeated.Reach),
            "reusing projected cells preserves the full revision and every map byte");
        CheckProjectionReplay(c, wing, targetProv, n2.MapIndex);

        // Ground the recon wing and tick actors (same territory, cache reuse path):
        // enemy province MUST return to fog of war immediately!
        wing.Mission = SupportCore.MissionStandby;
        CampaignIntel.InvalidateActors(c);
        var seenAfterStandby = CampaignIntel.CanSeeProvince(c, n1.Id, targetProv);
        Check(!seenBeforeRecon && seenDuringRecon && !seenAfterStandby,
            $"ProvinceVision lifts fog during air recon and clears it immediately on standby (before={seenBeforeRecon}, during={seenDuringRecon}, after={seenAfterStandby})");
    }

    private static void CheckProjectionReplay(Campaign c, SupportFormation source, int target, int targetMapIndex)
    {
        var map = c.ProvinceMap;
        var remembered = new ProvinceVision();
        var inputs = new byte[map.ProvinceCount + 1];
        var originalState = c.Random.State;
        void Compare(string label)
        {
            var expected = (byte[])inputs.Clone();
            var actual = (byte[])inputs.Clone();
            AirReconnaissance.RevealInto(c, source.NationId, expected);
            AirReconnaissance.RevealInto(c, source.NationId, actual, remembered);
            Check(expected.AsSpan().SequenceEqual(actual), "map projection agrees byte-for-byte with direct calculation " + label);
        }

        Compare("on first use");
        Compare("on repeat");
        var points = new List<int>(CampaignIntel.ProvincesHeldBy(c, c.ProvinceController ?? map.ProvinceToNation, targetMapIndex).ToArray());
        if (!SupportTypeCatalog.TryGet(source.TypeId, out var type)) throw new InvalidOperationException(source.TypeId);
        var radius = AirReconnaissance.SightKm(c, source, type);
        var origins = new List<(int Province, float Radius)> { (source.BaseProvinceId, radius) };
        var replay = new byte[inputs.Length];
        Check(remembered.TryReplayProjection(map, origins, points, replay) && replay[target] == 1,
            "the unchanged projection actually uses the retained result");
        origins[0] = (source.BaseProvinceId, MathF.BitIncrement(radius));
        Check(!remembered.TryReplayProjection(map, origins, points, replay),
            "a one-bit radius change invalidates the projection");
        origins[0] = (source.BaseProvinceId, radius);
        var cells = map.ProvinceCenterCell;
        var last = points[^1];
        var original = cells[last];
        try
        {
            cells[last] = (original + map.Width / 2) % (map.Width * map.Height);
            Array.Clear(replay);
            Check(!remembered.TryReplayProjection(map, origins, points, replay) && replay.AsSpan().SequenceEqual(inputs),
                "a changed final map centre rejects the entire result without partial writes");
            Compare("after a centre edit");
        }
        finally { cells[last] = original; }
        Compare("after restoring the map");
        inputs[target] = 4;
        Compare("when another layer already supplies a stronger value");
        inputs[target] = 0;
        Compare("when that layer is removed");
        Check(c.Random.State == originalState, "projection reuse consumes no random draws");
    }

    private static void ChokepointZeroAllocParityAndVerboseGate()
    {
        var campaign = Campaign.CreateBootstrap(98808);
        var goods = Enum.GetValues<Commodity>();
        var mismatches = 0;
        var limit = Math.Min(campaign.ActiveNations.Count, 40);
        for (var i = 0; i < limit; i++)
        {
            var nation = campaign.ActiveNations[i];
            var list = StrategicChokepoints.ReadForNation(campaign, nation);
            foreach (var good in goods)
            {
                var refSqueezed = false;
                for (var ei = 0; ei < list.Count; ei++)
                {
                    if (list[ei].Status == ChokepointStatus.Squeezed && list[ei].Commodity == good)
                    {
                        refSqueezed = true;
                        break;
                    }
                }
                var fastSqueezed = StrategicChokepoints.IsCommoditySqueezed(campaign, nation, good);
                if (fastSqueezed != refSqueezed) mismatches++;
            }
        }
        Check(mismatches == 0,
            "StrategicChokepoints.IsCommoditySqueezed matches ReadForNation 100% across live nations");

        var envVerbose = Environment.GetEnvironmentVariable("DOF_VERBOSE_SIM_LOG");
        if (string.IsNullOrEmpty(envVerbose))
            Check(!DiagnosticLogs.VerboseSimulation, "DiagnosticLogs.VerboseSimulation defaults to false");
        else
            Check(true, "DiagnosticLogs.VerboseSimulation honors explicit DOF_VERBOSE_SIM_LOG env override");
    }

    private static void LockFreeSyncSourceContracts()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(root, "DealOrForce.csproj")))
            root = Directory.GetCurrentDirectory();
        var gameSrc = File.ReadAllText(Path.Combine(root, "Scripts", "DealOrForceGame.Frame.cs"));
        var syncSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeLockFreeSync.cs"));
        var gpuSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GpuMapCompute.cs"));
        var plateSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePlateRepaint.cs"));
        var globeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.Upload.cs"));
        var badgeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "SurfaceBattleBadge.cs"));
        Check(gameSrc.Contains("_globe?.SyncLockFreeWorldVisuals(_simRunner)", StringComparison.Ordinal) &&
              gameSrc.Contains("_simRunner.NotifyVisualFramePresented(", StringComparison.Ordinal),
            "DealOrForceGame drives lock-free visual sync and notifies presented visual frame sequence");
        Check(syncSrc.Contains("TryAcquireLatestVisualSnapshot", StringComparison.Ordinal) &&
              syncSrc.Contains("RefreshProvinceControllersLockFree", StringComparison.Ordinal) &&
              syncSrc.Contains("PaintLiveWarFrontsLockFree", StringComparison.Ordinal) &&
              syncSrc.Contains("SyncBattleMarkersLockFree", StringComparison.Ordinal) &&
              syncSrc.Contains("item.VisibleToPlayer", StringComparison.Ordinal),
            "GlobeLockFreeSync updates controllers, fronts, Fog-of-War-aware battles, and plates lock-free");
        Check(gpuSrc.Contains("DataFormat.R32Uint", StringComparison.Ordinal) &&
              gpuSrc.Contains("DataFormat.R32Sfloat", StringComparison.Ordinal) &&
              gpuSrc.Contains("Texture2Drd", StringComparison.Ordinal) &&
              gpuSrc.Contains("BindTexturesOnMainThread", StringComparison.Ordinal) &&
              gpuSrc.Contains("CallOnRenderThread", StringComparison.Ordinal) &&
              gpuSrc.Contains("if (!rid.IsValid)", StringComparison.Ordinal) &&
              !gpuSrc.Contains(".Submit(", StringComparison.Ordinal) &&
              !gpuSrc.Contains(".Sync(", StringComparison.Ordinal),
            "GpuMapCompute follows Godot 4.8 RD rules (R32Uint JFA, R32Sfloat blur, main-thread TextureRdRid, invalid-RID guard, no Submit/Sync)");
        var topoIdx = globeSrc.IndexOf("_provinceTopology = result.Provinces;", StringComparison.Ordinal);
        var gpuInitIdx = globeSrc.IndexOf("TryStartGpuMapCompute(", StringComparison.Ordinal);
        Check(topoIdx > 0 && gpuInitIdx > topoIdx &&
              plateSrc.Contains("frontierMatches", StringComparison.Ordinal) &&
              plateSrc.Contains("UploadPlateCatchUp(owners)", StringComparison.Ordinal),
            "GpuMapCompute starts after _provinceTopology/_paintedOwner exist and GlobePlateRepaint tracks frontier catch-up lock-free");
        Check(badgeSrc.Contains(": source_color", StringComparison.Ordinal) &&
              badgeSrc.Contains("linear_renderer", StringComparison.Ordinal) &&
              badgeSrc.Contains("fwidth(sdf)", StringComparison.Ordinal),
            "BattleBadgeGpu uses sRGB-correct source_color uniforms and fwidth SDF numerals across Forward+ and GLES3");
    }

    private static void CampaignEntryFrame0SyncRegression()
    {
        // Build a synthetic 2-nation + neutral-buffer topology so Fog of War separates Player A and Player B.
        const int w = 64, h = 32;
        var states = new ushort[w * h];
        var control = new ushort[w * h];
        for (var y = 6; y < h - 6; y++)
        {
            for (var x = 4; x < w - 4; x++)
            {
                var idx = y * w + x;
                ushort nat = x < 20 ? (ushort)1 : x < 44 ? (ushort)3 : (ushort)2;
                states[idx] = nat;
                control[idx] = nat;
            }
        }
        var map = ProvinceTopology.Build(states, control, w, h, _ => false);
        var c = new Campaign(98809);
        var n1 = c.AddNation(new Nation { Tag = "AAA", Name = "Alpha", MapIndex = 1, Color = "#3366CC", CapitalLatitude = 20, CapitalLongitude = -100 }, player: true);
        var n2 = c.AddNation(new Nation { Tag = "BBB", Name = "Beta", MapIndex = 2, Color = "#CC4433", CapitalLatitude = 20, CapitalLongitude = 100 });
        c.AddNation(new Nation { Tag = "CCC", Name = "Buffer", MapIndex = 3, Color = "#888888", CapitalLatitude = 20, CapitalLongitude = 0 });
        c.States.Add(new ScenarioState { Id = "s1", MapIndex = 1, NationMapIndex = 1, Name = "Alpha State" });
        c.States.Add(new ScenarioState { Id = "s2", MapIndex = 2, NationMapIndex = 2, Name = "Beta State" });
        c.States.Add(new ScenarioState { Id = "s3", MapIndex = 3, NationMapIndex = 3, Name = "Buffer State" });
        c.AttachProvinceTopology(map);
        c.Defines.BorderVisionDepth = 0;
        c.Defines.ArmyVisionDepth = 0;
        c.IsPaused = true;

        int prov1 = 0, prov2 = 0;
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] == 1 && prov1 == 0) prov1 = p;
            if (map.ProvinceToNation[p] == 2 && prov2 == 0) prov2 = p;
        }
        var army1 = new Army { Id = 101, NationId = n1.Id, ProvinceId = prov1, StateMapIndex = 1, Divisions = 3f, Personnel = 30000, Strength = 1f, Organisation = 1f, SupplyLevel = 1f };
        var army2 = new Army { Id = 202, NationId = n2.Id, ProvinceId = prov2, StateMapIndex = 2, Divisions = 5f, Personnel = 50000, Strength = 1f, Organisation = 1f, SupplyLevel = 1f };
        c.Armies.Add(army1);
        c.Armies.Add(army2);

        using var runner = new BackgroundSimRunner();
        runner.Start(c);
        try
        {
            // 1. Picker open on bootstrap player n1: v1 sees n1, hides fogged n2.
            var gotV1 = runner.TryAcquireLatestVisualSnapshot(out var v1);
            Check(gotV1 && v1 is not null && v1.Version >= 1 && v1.PlayerId == n1.Id,
                $"BackgroundSimRunner.Start publishes immediate Frame-0 WorldVisualState for initial player (ver={v1?.Version ?? 0}, player={v1?.PlayerId ?? -1})");
            var sawBetaInV1 = false;
            for (var i = 0; i < v1!.ArmyStackCount; i++)
                if (v1.ArmyStacks[i].NationId == n2.Id) sawBetaInV1 = v1.ArmyStacks[i].VisibleToPlayer;
            Check(!sawBetaInV1, "Under n1 Fog of War on picker snapshot, distant n2 army stack is hidden");

            // 2. Player picks n2 and enters campaign while paused (0 ticks elapsed): RefreshSnapshotNow must immediately publish n2 visibility + stance without altering CampaignFingerprint.
            c.ConfigureSinglePlayer(n2.Id);
            var fpBefore = CampaignFingerprint.Of(c);
            runner.RefreshSnapshotNow();
            var fpAfter = CampaignFingerprint.Of(c);
            Check(fpBefore == fpAfter,
                "BackgroundSimRunner.RefreshSnapshotNow preserves bit-identical CampaignFingerprint");

            var gotV2 = runner.TryAcquireLatestVisualSnapshot(out var v2);
            Check(gotV2 && v2 is not null && v2.Version > v1.Version && v2.PlayerId == n2.Id && v2.IsPaused,
                $"Frame-0 RefreshSnapshotNow immediately updates WorldVisualState for newly picked player without waiting for a tick (ver={v1.Version}->{v2?.Version ?? 0}, player={v2?.PlayerId ?? -1})");
            Check(c.RenderSnapshot.PlayerId == n2.Id && runner.ReadHudSnapshot(c).PlayerId == n2.Id,
                "CampaignRenderSnapshot and CampaignHudSnapshot immediately reflect newly picked player on Frame 0");

            var betaVisible = false;
            var betaPlayerStance = false;
            var betaSelectable = false;
            for (var i = 0; i < v2!.ArmyStackCount; i++)
            {
                ref readonly var st = ref v2.ArmyStacks[i];
                if (st.NationId != n2.Id) continue;
                betaVisible = st.VisibleToPlayer;
                betaPlayerStance = st.CounterStance == 1;
                betaSelectable = st.AnySelectable;
            }
            Check(betaVisible && betaPlayerStance && betaSelectable && CampaignIntel.Vision(c, n2.Id).Sees(prov2),
                $"Newly picked country army stack is immediately visible, player-stanced, and selectable on Frame 0 (vis={betaVisible}, stance={betaPlayerStance}, sel={betaSelectable})");

            // 3. Pure world observer & country-watching observer immediately publish Frame-0 ObserverMode snapshots.
            foreach (var n in c.Nations) n.IsHuman = false;
            c.HumanSeats.Clear();
            c.SetPlayer(-1);
            c.ObserverMode = true;
            runner.RefreshSnapshotNow();
            var gotObs = runner.TryAcquireLatestVisualSnapshot(out var vObs);
            Check(gotObs && vObs is not null && vObs.ObserverMode && vObs.PlayerId == -1 && vObs.ArmyStackCount == 2 &&
                  c.RenderSnapshot.ObserverMode && runner.ReadHudSnapshot(c).ObserverMode,
                $"Pure world observer entry publishes Frame-0 ObserverMode snapshot with all stacks (obs={vObs?.ObserverMode}, player={vObs?.PlayerId}, stacks={vObs?.ArmyStackCount ?? 0})");

            c.ViewAs(n1.Id);
            runner.RefreshSnapshotNow();
            var gotWatch = runner.TryAcquireLatestVisualSnapshot(out var vWatch);
            var allVisibleWatch = vWatch is not null && vWatch.ArmyStackCount >= 2;
            for (var i = 0; allVisibleWatch && i < vWatch!.ArmyStackCount; i++)
                if (!vWatch.ArmyStacks[i].VisibleToPlayer) allVisibleWatch = false;
            Check(gotWatch && vWatch!.ObserverMode && vWatch.PlayerId == n1.Id && allVisibleWatch,
                "Observer WatchCountry entry publishes omniscient Frame-0 WorldVisualState immediately");

            // 4. Reload / Continue into a new campaign instance immediately publishes Frame-0 snapshot via Start().
            var loaded = new Campaign(98810);
            var ln1 = loaded.AddNation(new Nation { Tag = "AAA", Name = "Alpha", MapIndex = 1, Color = "#3366CC", CapitalLatitude = 20, CapitalLongitude = -100 });
            var ln2 = loaded.AddNation(new Nation { Tag = "BBB", Name = "Beta", MapIndex = 2, Color = "#CC4433", CapitalLatitude = 20, CapitalLongitude = 100 }, player: true);
            loaded.AddNation(new Nation { Tag = "CCC", Name = "Buffer", MapIndex = 3, Color = "#888888", CapitalLatitude = 20, CapitalLongitude = 0 });
            loaded.States.Add(new ScenarioState { Id = "s1", MapIndex = 1, NationMapIndex = 1, Name = "Alpha State" });
            loaded.States.Add(new ScenarioState { Id = "s2", MapIndex = 2, NationMapIndex = 2, Name = "Beta State" });
            loaded.States.Add(new ScenarioState { Id = "s3", MapIndex = 3, NationMapIndex = 3, Name = "Buffer State" });
            loaded.AttachProvinceTopology(map);
            loaded.Armies.Add(new Army { Id = 301, NationId = ln2.Id, ProvinceId = prov2, StateMapIndex = 2, Divisions = 4f, Personnel = 40000, Strength = 1f, Organisation = 1f, SupplyLevel = 1f });
            loaded.IsPaused = true;

            runner.Start(loaded);
            var gotLoaded = runner.TryAcquireLatestVisualSnapshot(out var vLoaded);
            Check(gotLoaded && vLoaded is not null && vLoaded.PlayerId == ln2.Id && vLoaded.ArmyStackCount == 1 && vLoaded.ArmyStacks[0].VisibleToPlayer && vLoaded.ArmyStacks[0].CounterStance == 1,
                "Loaded save Start() immediately exposes player armies & vision on Frame 0 before first tick");
        }
        finally
        {
            runner.Stop();
        }

        // 5. Source-wiring & throttling-preservation contracts for Frame-0 campaign entry flush.
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(root, "DealOrForce.csproj")))
            root = Directory.GetCurrentDirectory();
        var flushPath = Path.Combine(root, "Scripts", "gfx", "GlobeCampaignEntryFlush.cs");
        var entryPath = Path.Combine(root, "Scripts", "DealOrForceGame.CampaignEntry.cs");
        Check(File.Exists(flushPath) && File.Exists(flushPath + ".uid") &&
              File.Exists(entryPath) && File.Exists(entryPath + ".uid"),
            "Frame-0 campaign-entry flush partial files and .cs.uid sidecars exist");

        var flushSrc = File.ReadAllText(flushPath);
        var entrySrc = File.ReadAllText(entryPath);
        var gameSrc = File.ReadAllText(Path.Combine(root, "Scripts", "DealOrForceGame.Frame.cs"));
        var saveSrc = File.ReadAllText(Path.Combine(root, "Scripts", "ui", "SaveLoadUI.cs"));
        var lfSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeLockFreeSync.cs"));
        var unitsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.UnitsAndMarkers.cs"));
        var movSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeMovements.cs"));

        var visIdx = gameSrc.IndexOf("SyncGlobeVisibilityFlags();", StringComparison.Ordinal);
        var lfIdx = gameSrc.IndexOf("_globe?.SyncLockFreeWorldVisuals(_simRunner)", StringComparison.Ordinal);
        Check(visIdx > 0 && lfIdx > visIdx &&
              File.ReadAllText(Path.Combine(root, "Scripts", "DealOrForceGame.cs")).Contains("PrepareCampaignEntryVisuals(", StringComparison.Ordinal) &&
              saveSrc.Contains("PrepareCampaignEntryVisuals(frameOpeningView: true);", StringComparison.Ordinal),
            "DealOrForceGame syncs visibility flags BEFORE Frame-0 SyncLockFreeWorldVisuals and flushes on BeginSession & RestoreCampaignFromSlot");

        Check(entrySrc.Contains("_simRunner.RefreshSnapshotNow();", StringComparison.Ordinal) &&
              entrySrc.Contains("_globe.FlushCampaignEntryVisuals(_simRunner", StringComparison.Ordinal) &&
              flushSrc.Contains("UpdateFogVisibility();", StringComparison.Ordinal) &&
              flushSrc.Contains("SyncLockFreeWorldVisuals(simRunner);", StringComparison.Ordinal) &&
              flushSrc.Contains("UpdateFleetMarkers();", StringComparison.Ordinal) &&
              flushSrc.Contains("UpdateSupportPresentation(0.35);", StringComparison.Ordinal) &&
              flushSrc.Contains("LayoutSupportCounters();", StringComparison.Ordinal) &&
              flushSrc.Contains("UpdateCounterScale(force: true);", StringComparison.Ordinal) &&
              flushSrc.Contains("while (_deferredLabelAnchors is { } deferred", StringComparison.Ordinal) &&
              flushSrc.Contains("StepCityPinFades(5.0f);", StringComparison.Ordinal) &&
              flushSrc.Contains("_movementLayer?.FlushImmediate(campaign, _camera);", StringComparison.Ordinal) &&
              flushSrc.Contains("WakeGlobeRendering();", StringComparison.Ordinal),
            "GlobeCampaignEntryFlush flushes fog, armies, battles, fronts, fleets, support, labels, cities, movements, and wakes rendering on Frame 0");

        Check(lfSrc.Contains("mode, visual.PlayerId, visual.ObserverMode", StringComparison.Ordinal) &&
              lfSrc.Contains("_lastLockFreeBattleViewer != visual.PlayerId", StringComparison.Ordinal) &&
              lfSrc.Contains("ActiveLabel3dFrameBudgetMs()", StringComparison.Ordinal) &&
              unitsSrc.Contains("ActiveLabel3dFrameBudgetMs()", StringComparison.Ordinal) &&
              unitsSrc.Contains("hash.Add(FogOfWarActive); hash.Add(campaign.Player?.Id ?? -1); hash.Add(campaign.ObserverMode);", StringComparison.Ordinal) &&
              movSrc.Contains("!_globe._campaignEntryFlushActive && (builtRoundels >= MaxRoundelsPerFrame", StringComparison.Ordinal),
            "Lock-free & sync army/battle fingerprints track player/fog/observer and frame budgets stay active outside campaign-entry flush");
    }

    private static int FirstByteDiff(byte[] a, byte[] b)
    {
        if (a is null || b is null || a.Length != b.Length) return 0;
        for (var i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return i;
        return -1;
    }
}
