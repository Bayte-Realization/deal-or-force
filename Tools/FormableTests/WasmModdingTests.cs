using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;

static partial class WasmModdingTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL wasm modding: " + label);
        Console.WriteLine("PASS wasm modding: " + label);
    }

    private const string PackageId = "rainy_day_reserve";

    [TestSuite("--wasm-vm-only", Order = 2754, IncludeInDefaultRun = true,
        Description = "Managed WASM arithmetic, calls, tables, memory and reusable callback state.")]
    public static void TestVm()
    {
        TestArithmeticAndCanonicalNaN();
        TestSignedConstants();
        TestControlFlowAndIndirectCalls();
        TestBranchResults();
        TestMemoryAndPostMvpOpcodes();
        TestMemoryWidths();
        SegmentRoundTrip();
    }

    [TestSuite("--wasm-modding-only", Order = 2755, IncludeInDefaultRun = false,
        Description = "Offline Rust wasm32 build, explicit mod activation, campaign orders, saves and determinism.")]
    public static void Run()
    {
        TestVm();
        var temp = Path.Combine(Path.GetTempPath(), "dof-wasm-" + Guid.NewGuid().ToString("N"));
        try
        {
            var template = Path.Combine(FindRepoRoot(), "mods", "_templates", "wasm_rust_mod");
            var binary = BuildTemplate(template, temp);
            var modules = Path.Combine(temp, "mods");
            var mod = Path.Combine(modules, PackageId);
            Directory.CreateDirectory(Path.Combine(mod, "corecode"));
            File.Copy(binary, Path.Combine(mod, "corecode", PackageId + ".wasm"));
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(template, "manifest.json")))!.AsObject();
            Check(manifest["enabled"]!.GetValue<bool>() == false && manifest["id"]!.GetValue<string>() == PackageId,
                "the source-only template is disabled by default");
            manifest["enabled"] = true;
            var manifestPath = Path.Combine(mod, "manifest.json");
            var text = manifest.ToJsonString();
            File.WriteAllText(manifestPath, text);

            var loader = new ModLoader();
            var selection = new ContentSelection();
            var inactive = new Campaign(42);
            var before = CampaignFingerprint.Of(inactive);
            loader.Discover([modules], selection, includeDlc: false);
            loader.StartCode(null, inactive);
            Check(loader.AvailableMods.Count == 1 && loader.EnabledCount == 0 && !loader.HasRuntimeCode &&
                before == CampaignFingerprint.Of(inactive) && selection.Mods.Count == 0 && File.ReadAllText(manifestPath) == text,
                "the package cannot opt itself in or change the campaign, manifest or player profile");
            loader.StopCode();

            var first = Play(modules, temp, resume: false);
            var second = Play(modules, temp, resume: false);
            Check(first.SequenceEqual(second), "independent runs have identical daily fingerprints " +
                string.Join(", ", first.Select(value => value.ToString("X16"))));
            manifest["wasm_entry"] = manifest["wasm"]!.DeepClone();
            manifest.Remove("wasm");
            File.WriteAllText(manifestPath, manifest.ToJsonString());
            var resumed = Play(modules, temp, resume: true);
            Check(first.SequenceEqual(resumed), "resuming with wasm_entry matches continuous play every day");
        }
        finally
        {
            MapCatalog.SetModRoots(Array.Empty<string>());
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static ulong[] Play(string modules, string temp, bool resume)
    {
        var world = MakeWorld(20261221);
        var selection = new ContentSelection();
        selection.Mods[PackageId] = true;
        var loader = new ModLoader();
        loader.Discover([modules], selection, includeDlc: false);
        var package = loader.Packages.Single(p => p.Manifest.Id == PackageId);
        var hashes = new ulong[4];
        try
        {
            loader.StartCode(null, world);
            Check(loader.WasmMods.Count == 1 && loader.HasRuntimeCode && !loader.NeedsMainThreadSimulation &&
                package.Errors.Count == 0, "Rust guest binds through ModLoader: " + string.Join("; ", package.Errors));
            for (var day = 1; day <= hashes.Length; day++)
            {
                world.TickDay();
                world.Commands.ApplyAll(world);
                Check(world.ElapsedDays == day && world.SimulationFault.Length == 0, $"day {day} advanced normally");
                var debt = world.Player.PublicDebt;
                var cash = world.Player.Treasury;
                loader.OnDayAdvanced(world);
                loader.OnDayAdvanced(world); // repeated notification for the same day
                Check(package.Errors.Count == 0 && world.ModState.GetNumber(PackageId, "days") == day,
                    $"one guest callback for day {day}: " + string.Join("; ", package.Errors));
                if (day == 1)
                {
                    var stamp = CampaignFingerprint.Of(world);
                    Check(loader.TryReadWasmDiagnostics(out var reports) &&
                        reports[PackageId] is { Day: 1, Hook: "dof_on_day", Submitted: 1, Queued: 1, Fuel: > 0,
                            QueuedKinds: WasmOrderKind.Debt } &&
                        CampaignFingerprint.Of(world) == stamp,
                        "inspection reports the accepted daily order without changing a campaign or its queue");
                    var requested = world.ModState.GetNumber(PackageId, "last_request");
                    Check(world.Commands.Count == 1 && requested > 0 && requested <= 5 && world.Player.PublicDebt == debt &&
                        world.Player.Treasury == cash, "the host queues one repayment without charging the country early");
                    world.Commands.ApplyAll(world);
                    Check(Math.Abs(world.Player.PublicDebt - (debt - requested)) < .0001 &&
                        Math.Abs(world.Player.Treasury - (cash - requested)) < .0001,
                        $"ManageDebtCommand pays exactly the requested {requested:0.###} billion");
                }
                Check(world.ModState.GetNumber(PackageId, "requests") == 1 && world.Commands.Count == 0,
                    "no repeated payment during the 30-day interval");
                hashes[day - 1] = CampaignFingerprint.Of(world);
                if (!resume || day != 2) continue;
                var map = world.ProvinceMap;
                var keys = world.ModState.Keys(PackageId).ToDictionary(key => key, key => world.ModState.Get(PackageId, key));
                var saveDir = Path.Combine(temp, "saves");
                SaveSystem.Save(saveDir, "reserve", world, "");
                loader.StopCode();
                var result = SaveSystem.Load(saveDir, "reserve", "", map.ProvinceCount);
                Check(result.Success, "SaveSystem restored the guest campaign: " + result.Warning);
                world = result.Campaign;
                var stored = CampaignFingerprint.Of(world);
                AttachMap(world);
                world.IsPaused = false;
                world.Defines.HoursPerTick = 24;
                Check(world.ModState.Keys(PackageId).Count == keys.Count &&
                    keys.All(pair => world.ModState.Get(PackageId, pair.Key) == pair.Value),
                    $"the checkpoint preserves all {keys.Count} ModState values verbatim");
                var restored = CampaignFingerprint.Of(world);
                Check(restored == hashes[day - 1], $"checkpoint fingerprint before {hashes[day - 1]:X16}, " +
                    $"read {stored:X16}, mapped {restored:X16}");
                loader.StartCode(null, world, fromSave: true);
                loader.OnDayAdvanced(world);
                Check(loader.Log.Any(line => line.Contains("Rainy Day Reserve resumed", StringComparison.Ordinal)) &&
                    CampaignFingerprint.Of(world) == hashes[day - 1],
                    "the read-only resume hook leaves the checkpoint intact and skips the already completed day");
            }
            Check(loader.WasmMods.Single().TotalFuelUsed > 0 && package.Errors.Count == 0,
                $"completed with metered guest code ({loader.WasmMods.Single().TotalFuelUsed} fuel)");
        }
        finally { loader.StopCode(); }
        Check(!loader.HasRuntimeCode && loader.WasmMods.Count == 0, "stopping the world releases its WASM runtime");
        return hashes;
    }

    // Only the checked-in sample sources are passed to Cargo, never any files
    // from a user's mods folder. This explicit test is outside the game assembly.
    private static string BuildTemplate(string template, string temp)
    {
        var source = Path.Combine(temp, "source");
        Directory.CreateDirectory(Path.Combine(source, "src"));
        File.Copy(Path.Combine(template, "Cargo.toml"), Path.Combine(source, "Cargo.toml"));
        File.Copy(Path.Combine(template, "src", "lib.rs"), Path.Combine(source, "src", "lib.rs"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cargo = Path.Combine(home, ".cargo", "bin", OperatingSystem.IsWindows() ? "cargo.exe" : "cargo");
        var info = new ProcessStartInfo(File.Exists(cargo) ? cargo : "cargo",
            "build --offline --release --target wasm32-unknown-unknown")
        {
            WorkingDirectory = source,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.Environment["CARGO_TARGET_DIR"] = Path.Combine(temp, "target");
        info.Environment["CARGO_BUILD_JOBS"] = "1";
        using var build = Process.Start(info) ?? throw new InvalidOperationException("Cargo failed to start.");
        var stdout = build.StandardOutput.ReadToEndAsync();
        var stderr = build.StandardError.ReadToEndAsync();
        if (!build.WaitForExit(90000))
        {
            build.Kill(entireProcessTree: true);
            build.WaitForExit();
            throw new TimeoutException("The offline Rust sample build timed out.");
        }
        if (build.ExitCode != 0)
            throw new InvalidOperationException("Rust wasm32-unknown-unknown sample build failed: " +
                stderr.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult());
        var binary = Path.Combine(temp, "target", "wasm32-unknown-unknown", "release", PackageId + ".wasm");
        Check(File.Exists(binary) && new FileInfo(binary).Length > 8, "Cargo compiled the original Rust sample outside the workspace");
        return binary;
    }

    private static void TestArithmeticAndCanonicalNaN()
    {
        // f(a: i32, b: i32) -> i32 : (a + b) * 3 - (a ^ b)
        var arithMod = WasmTestBuilder.SingleFunc(
            "calc",
            new[] { WasmValType.I32, WasmValType.I32 },
            new[] { WasmValType.I32 },
            b =>
            {
                b.Op(0x20, 0); b.Op(0x20, 1); b.Op(0x6A); // a + b
                b.I32Const(3); b.Op(0x6C);                // * 3
                b.Op(0x20, 0); b.Op(0x20, 1); b.Op(0x73); // a ^ b
                b.Op(0x6B);                               // -
            });
        var inst = new WasmInstance(WasmModule.Decode(arithMod));
        var r = inst.Invoke("calc", WasmValue.FromI32(10), WasmValue.FromI32(7))[0].AsI32();
        Check(r == (10 + 7) * 3 - (10 ^ 7), $"i32 arithmetic ({r})");
        Check(inst.LastFuelUsed > 0, $"fuel metered ({inst.LastFuelUsed})");

        // Canonical NaN test: 0.0 / 0.0 and sqrt(-1.0) in f32 and f64 always emit canonical NaN bits
        var nanMod = WasmTestBuilder.SingleFunc(
            "nan_f64",
            Array.Empty<WasmValType>(),
            new[] { WasmValType.F64 },
            b =>
            {
                b.F64Const(0.0);
                b.F64Const(0.0);
                b.Op(0xA3); // f64.div
            });
        var nanInst = new WasmInstance(WasmModule.Decode(nanMod));
        var nanVal = nanInst.Invoke("nan_f64")[0];
        Check(double.IsNaN(nanVal.AsF64()) && nanVal.AsF64Bits() == WasmValue.CanonicalF64NaNBits,
            "f64 0/0 produces canonical deterministic NaN bit pattern");

        var nanF32Mod = WasmTestBuilder.SingleFunc(
            "nan_f32",
            Array.Empty<WasmValType>(),
            new[] { WasmValType.F32 },
            b =>
            {
                b.F32Const(-1.0f);
                b.Op(0x91); // f32.sqrt
            });
        var nanF32 = new WasmInstance(WasmModule.Decode(nanF32Mod)).Invoke("nan_f32")[0];
        Check(float.IsNaN(nanF32.AsF32()) && nanF32.AsF32Bits() == WasmValue.CanonicalF32NaNBits,
            "f32 sqrt(-1) produces canonical deterministic NaN bit pattern");
    }

    private static void TestControlFlowAndIndirectCalls()
    {
        // Loop summing 1..n using block, loop, if/else, br_if, br
        var sumMod = WasmTestBuilder.SingleFunc(
            "sum_to",
            new[] { WasmValType.I32 },
            new[] { WasmValType.I32 },
            new[] { WasmValType.I32, WasmValType.I32 }, // local 1 = acc, local 2 = i
            b =>
            {
                b.I32Const(1); b.Op(0x21, 2); // i = 1
                b.Block(0x40);                // block $exit
                b.Loop(0x40);                 // loop $top
                b.Op(0x20, 2); b.Op(0x20, 0); b.Op(0x4A); // i > n
                b.Op(0x0D, 1);                // br_if $exit
                b.Op(0x20, 1); b.Op(0x20, 2); b.Op(0x6A); b.Op(0x21, 1); // acc += i
                b.Op(0x20, 2); b.I32Const(1); b.Op(0x6A); b.Op(0x21, 2); // i += 1
                b.Op(0x0C, 0);                // br $top
                b.End();
                b.End();
                b.Op(0x20, 1);
            });
        var sumInst = new WasmInstance(WasmModule.Decode(sumMod));
        Check(sumInst.Invoke("sum_to", WasmValue.FromI32(100))[0].AsI32() == 5050, "loop/block/br_if computes sum(1..100)=5050");

        // br_table dispatch
        var switchMod = WasmTestBuilder.SingleFunc(
            "dispatch",
            new[] { WasmValType.I32 },
            new[] { WasmValType.I32 },
            b =>
            {
                b.Block(0x40); // depth 2 -> return 30
                b.Block(0x40); // depth 1 -> return 20
                b.Block(0x40); // depth 0 -> return 10
                b.Op(0x20, 0);
                b.Raw(0x0E, 0x02, 0x00, 0x01, 0x02); // br_table [0, 1] default 2
                b.End();
                b.I32Const(10); b.Op(0x0F);
                b.End();
                b.I32Const(20); b.Op(0x0F);
                b.End();
                b.I32Const(30);
            });
        var swInst = new WasmInstance(WasmModule.Decode(switchMod));
        Check(swInst.Invoke("dispatch", WasmValue.FromI32(0))[0].AsI32() == 10 &&
              swInst.Invoke("dispatch", WasmValue.FromI32(1))[0].AsI32() == 20 &&
              swInst.Invoke("dispatch", WasmValue.FromI32(99))[0].AsI32() == 30,
            "br_table dispatches indexed and default arms");

        // call_indirect via table + active element segment
        var tb = new WasmTestBuilder();
        var tUnary = tb.AddType(new[] { WasmValType.I32 }, new[] { WasmValType.I32 });
        var tDispatch = tb.AddType(new[] { WasmValType.I32, WasmValType.I32 }, new[] { WasmValType.I32 });
        var fDouble = tb.AddFunc(tUnary, Array.Empty<WasmValType>(), b => { b.Op(0x20, 0); b.I32Const(2); b.Op(0x6C); });
        var fPlusTen = tb.AddFunc(tUnary, Array.Empty<WasmValType>(), b => { b.Op(0x20, 0); b.I32Const(10); b.Op(0x6A); });
        var fCall = tb.AddFunc(tDispatch, Array.Empty<WasmValType>(), b =>
        {
            b.Op(0x20, 1); // arg x
            b.Op(0x20, 0); // table slot
            b.Raw(0x11, (byte)tUnary, 0x00); // call_indirect type=tUnary table=0
        });
        tb.SetTable(2, 2);
        tb.AddActiveElement(0, new[] { fDouble, fPlusTen });
        tb.AddExport("call_slot", WasmExternalKind.Function, fCall);
        var tblInst = new WasmInstance(WasmModule.Decode(tb.Build()));
        Check(tblInst.Invoke("call_slot", WasmValue.FromI32(0), WasmValue.FromI32(9))[0].AsI32() == 18 &&
              tblInst.Invoke("call_slot", WasmValue.FromI32(1), WasmValue.FromI32(9))[0].AsI32() == 19,
            "call_indirect dispatches through initialized function table");
    }

    private static void TestMemoryAndPostMvpOpcodes()
    {
        // Sign-extension ops (0xC0..0xC4)
        var signExt = WasmTestBuilder.SingleFunc(
            "sext",
            new[] { WasmValType.I32 },
            new[] { WasmValType.I64 },
            b =>
            {
                b.Op(0x20, 0);
                b.Op(0xC0); // i32.extend8_s (0xFF -> -1)
                b.Op(0xC1); // i32.extend16_s (-1 -> -1)
                b.Op(0xAD); // i64.extend_i32_u (0x0000_0000_FFFF_FFFF)
                b.Op(0xC4); // i64.extend32_s -> -1L
            });
        var seInst = new WasmInstance(WasmModule.Decode(signExt));
        Check(seInst.Invoke("sext", WasmValue.FromI32(0x0000_00FF))[0].AsI64() == -1L,
            "post-MVP sign-ext ops (i32.extend8_s/16_s, i64.extend32_s)");

        // Non-trapping saturating float-to-int truncations (0xFC 0..7)
        var sat = WasmTestBuilder.SingleFunc(
            "sat_f64_to_i32",
            new[] { WasmValType.F64 },
            new[] { WasmValType.I32 },
            b =>
            {
                b.Op(0x20, 0);
                b.Raw(0xFC, 0x02); // i32.trunc_sat_f64_s
            });
        var satInst = new WasmInstance(WasmModule.Decode(sat));
        Check(satInst.Invoke("sat_f64_to_i32", WasmValue.FromF64(double.NaN))[0].AsI32() == 0 &&
              satInst.Invoke("sat_f64_to_i32", WasmValue.FromF64(1e20))[0].AsI32() == int.MaxValue &&
              satInst.Invoke("sat_f64_to_i32", WasmValue.FromF64(-1e20))[0].AsI32() == int.MinValue &&
              satInst.Invoke("sat_f64_to_i32", WasmValue.FromF64(-42.9))[0].AsI32() == -42,
            "post-MVP nontrapping-fptoint (0xFC 2) handles NaN, +/-inf saturation, and normal values");

        // Bulk-memory ops (0xFC 8..11): memory.init, data.drop, memory.copy (overlapping), memory.fill
        var bm = new WasmTestBuilder();
        bm.SetMemory(1, 2);
        bm.AddPassiveData(Encoding.ASCII.GetBytes("ABCDEF"));
        var tVoid = bm.AddType(Array.Empty<WasmValType>(), Array.Empty<WasmValType>());
        var fBulk = bm.AddFunc(tVoid, Array.Empty<WasmValType>(), b =>
        {
            // memory.init dst=16, src=0, len=6 from passive segment 0
            b.I32Const(16); b.I32Const(0); b.I32Const(6);
            b.Raw(0xFC, 0x08, 0x00, 0x00);
            // overlapping memory.copy dst=18, src=16, len=4 -> "ABABCD" at [16..22)
            b.I32Const(18); b.I32Const(16); b.I32Const(4);
            b.Raw(0xFC, 0x0A, 0x00, 0x00);
            // memory.fill dst=32, val='Z', len=5
            b.I32Const(32); b.I32Const('Z'); b.I32Const(5);
            b.Raw(0xFC, 0x0B, 0x00);
            // data.drop 0
            b.Raw(0xFC, 0x09, 0x00);
        });
        bm.AddExport("bulk", WasmExternalKind.Function, fBulk);
        var bmInst = new WasmInstance(WasmModule.Decode(bm.Build()));
        bmInst.Invoke("bulk");
        Check(bmInst.ReadMemoryUtf8(16, 6) == "ABABCD", $"bulk-memory memory.init + overlapping memory.copy ('{bmInst.ReadMemoryUtf8(16, 6)}')");
        Check(bmInst.ReadMemoryUtf8(32, 5) == "ZZZZZ", "bulk-memory memory.fill");
        bmInst.ResetForHook();
        Check(bmInst.ReadMemoryBytes(16, 6).All(b => b == 0), "transient memory is cleared between host callbacks");
        bmInst.Invoke("bulk");
        Check(bmInst.ReadMemoryUtf8(16, 6) == "ABABCD", "a new callback receives the original passive data");
    }

    private static Campaign MakeWorld(int seed)
    {
        var world = Campaign.CreateBootstrap(seed);
        AttachMap(world);
        var player = world.NationByTag("KOR") ?? throw new InvalidOperationException("2024 scenario has no KOR.");
        world.ConfigureSinglePlayer(player.Id);
        world.SetFeature("public_debt", true);
        player.PublicDebt = 40;
        player.Treasury = player.Gdp * .02f + 100f;
        world.IsPaused = false;
        world.Defines.HoursPerTick = 24;
        return world;
    }

    private static void AttachMap(Campaign world)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message))
            throw new InvalidOperationException(message);
        world.AttachProvinceTopology(map);
    }

    private static string FindRepoRoot()
    {
        foreach (var seed in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(seed);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate DealOrForce.csproj.");
    }

    /// <summary>Minimal in-memory WebAssembly 1.0 binary encoder for deterministic unit tests.</summary>
    private sealed class WasmTestBuilder
    {
        private readonly List<(WasmValType[] P, WasmValType[] R)> _types = new();
        private readonly List<(string Mod, string Name, int TypeIdx)> _funcImports = new();
        private readonly List<(int TypeIdx, WasmValType[] Locals, byte[] Code)> _funcs = new();
        private readonly List<(string Name, WasmExternalKind Kind, int Idx)> _exports = new();
        private readonly List<(int Offset, int[] Funcs)> _activeElems = new();
        private readonly List<byte[]> _passiveData = new();
        private (uint Min, uint? Max)? _memory;
        private (uint Min, uint? Max)? _table;

        public int AddType(WasmValType[] p, WasmValType[] r) { _types.Add((p, r)); return _types.Count - 1; }
        public int AddFuncImport(string mod, string name, int typeIdx) { _funcImports.Add((mod, name, typeIdx)); return _funcImports.Count - 1; }
        public int AddFunc(int typeIdx, WasmValType[] locals, Action<CodeWriter> emit)
        {
            var cw = new CodeWriter();
            emit(cw);
            cw.End();
            _funcs.Add((typeIdx, locals, cw.ToArray()));
            return _funcImports.Count + _funcs.Count - 1;
        }
        public void AddExport(string name, WasmExternalKind kind, int idx) => _exports.Add((name, kind, idx));
        public void SetMemory(uint min, uint? max = null) => _memory = (min, max);
        public void SetTable(uint min, uint? max = null) => _table = (min, max);
        public void AddActiveElement(int offset, int[] funcs) => _activeElems.Add((offset, funcs));
        public void AddPassiveData(byte[] data) => _passiveData.Add(data);

        public static byte[] SingleFunc(string export, WasmValType[] p, WasmValType[] r, Action<CodeWriter> emit) =>
            SingleFunc(export, p, r, Array.Empty<WasmValType>(), emit);

        public static byte[] SingleFunc(string export, WasmValType[] p, WasmValType[] r, WasmValType[] locals, Action<CodeWriter> emit)
        {
            var b = new WasmTestBuilder();
            var t = b.AddType(p, r);
            var f = b.AddFunc(t, locals, emit);
            b.AddExport(export, WasmExternalKind.Function, f);
            return b.Build();
        }

        public byte[] Build()
        {
            var outBytes = new List<byte> { 0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00 };
            if (_types.Count > 0) EmitSection(outBytes, 1, s =>
            {
                WriteU32(s, (uint)_types.Count);
                foreach (var (p, r) in _types)
                {
                    s.Add(0x60);
                    WriteU32(s, (uint)p.Length); foreach (var t in p) s.Add((byte)t);
                    WriteU32(s, (uint)r.Length); foreach (var t in r) s.Add((byte)t);
                }
            });
            if (_funcImports.Count > 0) EmitSection(outBytes, 2, s =>
            {
                WriteU32(s, (uint)_funcImports.Count);
                foreach (var (m, n, t) in _funcImports)
                {
                    WriteName(s, m); WriteName(s, n); s.Add(0x00); WriteU32(s, (uint)t);
                }
            });
            if (_funcs.Count > 0) EmitSection(outBytes, 3, s =>
            {
                WriteU32(s, (uint)_funcs.Count);
                foreach (var f in _funcs) WriteU32(s, (uint)f.TypeIdx);
            });
            if (_table.HasValue) EmitSection(outBytes, 4, s =>
            {
                WriteU32(s, 1); s.Add(0x70);
                if (_table.Value.Max.HasValue) { s.Add(0x01); WriteU32(s, _table.Value.Min); WriteU32(s, _table.Value.Max.Value); }
                else { s.Add(0x00); WriteU32(s, _table.Value.Min); }
            });
            if (_memory.HasValue) EmitSection(outBytes, 5, s =>
            {
                WriteU32(s, 1);
                if (_memory.Value.Max.HasValue) { s.Add(0x01); WriteU32(s, _memory.Value.Min); WriteU32(s, _memory.Value.Max.Value); }
                else { s.Add(0x00); WriteU32(s, _memory.Value.Min); }
            });
            if (_exports.Count > 0) EmitSection(outBytes, 7, s =>
            {
                WriteU32(s, (uint)_exports.Count);
                foreach (var (n, k, i) in _exports) { WriteName(s, n); s.Add((byte)k); WriteU32(s, (uint)i); }
            });
            if (_activeElems.Count > 0) EmitSection(outBytes, 9, s =>
            {
                WriteU32(s, (uint)_activeElems.Count);
                foreach (var (off, funcs) in _activeElems)
                {
                    s.Add(0x00); s.Add(0x41); WriteS32(s, off); s.Add(0x0B);
                    WriteU32(s, (uint)funcs.Length);
                    foreach (var fi in funcs) WriteU32(s, (uint)fi);
                }
            });
            if (_passiveData.Count > 0) EmitSection(outBytes, 12, s => WriteU32(s, (uint)_passiveData.Count));
            if (_funcs.Count > 0) EmitSection(outBytes, 10, s =>
            {
                WriteU32(s, (uint)_funcs.Count);
                foreach (var f in _funcs)
                {
                    var body = new List<byte>();
                    WriteU32(body, (uint)f.Locals.Length);
                    foreach (var loc in f.Locals) { WriteU32(body, 1); body.Add((byte)loc); }
                    body.AddRange(f.Code);
                    WriteU32(s, (uint)body.Count);
                    s.AddRange(body);
                }
            });
            if (_passiveData.Count > 0) EmitSection(outBytes, 11, s =>
            {
                WriteU32(s, (uint)_passiveData.Count);
                foreach (var seg in _passiveData) { s.Add(0x01); WriteU32(s, (uint)seg.Length); s.AddRange(seg); }
            });
            return outBytes.ToArray();
        }

        private static void EmitSection(List<byte> target, byte id, Action<List<byte>> write)
        {
            var payload = new List<byte>();
            write(payload);
            target.Add(id);
            WriteU32(target, (uint)payload.Count);
            target.AddRange(payload);
        }

        private static void WriteName(List<byte> dst, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            WriteU32(dst, (uint)b.Length);
            dst.AddRange(b);
        }

        internal static void WriteU32(List<byte> dst, uint value)
        {
            do
            {
                var b = (byte)(value & 0x7F);
                value >>= 7;
                if (value != 0) b |= 0x80;
                dst.Add(b);
            } while (value != 0);
        }

        internal static void WriteS32(List<byte> dst, int value)
        {
            bool more = true;
            while (more)
            {
                var b = (byte)(value & 0x7F);
                value >>= 7;
                if ((value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0)) more = false;
                else b |= 0x80;
                dst.Add(b);
            }
        }

        public sealed class CodeWriter
        {
            private readonly List<byte> _buf = new();
            public void Op(byte op) => _buf.Add(op);
            public void Op(byte op, uint imm) { _buf.Add(op); WriteU32(_buf, imm); }
            public void Block(byte bt) { _buf.Add(0x02); _buf.Add(bt); }
            public void Loop(byte bt) { _buf.Add(0x03); _buf.Add(bt); }
            public void End() => _buf.Add(0x0B);
            public void I32Const(int v) { _buf.Add(0x41); WriteS32(_buf, v); }
            public void F32Const(float v) { _buf.Add(0x43); var b = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); _buf.AddRange(b); }
            public void F64Const(double v) { _buf.Add(0x44); var b = new byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(b, v); _buf.AddRange(b); }
            public void Raw(params byte[] bytes) => _buf.AddRange(bytes);
            public byte[] ToArray() => _buf.ToArray();
        }
    }
}
