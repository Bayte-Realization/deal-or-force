// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;

static partial class WasmModdingTests
{
    [TestSuite("--mod-recovery-only", IncludeInDefaultRun = false,
        Description = "Read-only mod manager, startup diagnostics, disabled guest, profile recovery and privacy.")]
    public static void Recovery()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dof-recovery-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(temp, "mods");
        var profile = Path.Combine(temp, "selection.json");
        var loader = new ModLoader();
        try
        {
            void Package(string id, byte[] program)
            {
                var root = Path.Combine(mods, id);
                Directory.CreateDirectory(root);
                var manifest = new { id, wasm = "code.wasm", wasm_fuel_limit = 16, wasm_memory_pages = 3, enabled = true };
                File.WriteAllText(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(manifest));
                if (program is not null) File.WriteAllBytes(Path.Combine(root, "code.wasm"), program);
            }
            Package("healthy", MeteredGuest(1));
            Package("tired", MeteredGuest(48));
            Package("legacy", MeteredGuest(2, "legacy_stat"));
            Package("missing", null);
            Package("off", MeteredGuest(1));
            var invalid = Directory.CreateDirectory(Path.Combine(mods, "coastal_ports"));
            File.WriteAllText(Path.Combine(invalid.FullName, "manifest.json"), "{\n  \"id\": \"ports\",\n  \"enabled\": ?\n}");
            const string raw = """
                {"SchemaVersion":1,"Mods":{"healthy":true,"tired":true,"legacy":true,"missing":true},
                 "Dlc":{"soundtrack":false},"ModOrder":["off","healthy","tired"],
                 "future_profile":{"groups":[1,2],"label":"клуб"}}
                """;
            File.WriteAllText(profile, raw);
            var choice = ContentSelection.Load(profile);
            var world = new Campaign(42);
            world.ModState.Set("tired", "prior", "retained");
            var before = CampaignFingerprint.Of(world);
            var previousMap = MapCatalog.ActiveEntry;
            var preview = ModLoader.Preview(choice, [mods]);
            Check(preview.RejectedManifests.Single() is
                  { Folder: "coastal_ports", Problem: ManifestProblem.InvalidJson, Line: 3 },
                "broken manifest reports its relative folder and exact source line without an absolute path");
            Check(ReferenceEquals(MapCatalog.ActiveEntry, previousMap) && preview.AvailableMods.Count == 5 &&
                  preview.Packages.Count == 4 && !preview.HasRuntimeCode && preview.Log.Count == 0 &&
                  File.ReadAllText(profile) == raw, "preview executes no code, preserves map roots and the opt-in profile");

            loader.Discover([mods], choice);
            loader.StartCode(null, world);
            Check(loader.TryReadWasmDiagnostics(out var diagnostics) && diagnostics.Count == 4 &&
                  !diagnostics.ContainsKey("off") && loader.WasmMods.Count == 1, "off guests are absent, discarded guests have snapshots");
            var good = diagnostics["healthy"];
            var halted = diagnostics["tired"];
            Check(!good.Failed && good.Pages == 1 && good.PageLimit == 2 && good.Fuel > 0 &&
                  good.Hook == "dof_on_campaign_init" && good.Day == 0, "last hook, day and effective page limits reported");
            Check(halted.Failed && halted.Trap == WasmTrapKind.FuelExhausted && halted.Fuel >= 16 &&
                  halted.FuelLimit == 16 && halted.Queued == 0, "a finite expensive hook stops at its budget");
            Check(diagnostics["legacy"].RejectedImport == "dof.legacy_stat" &&
                  diagnostics["legacy"].Trap == WasmTrapKind.UnapprovedImport &&
                  diagnostics["missing"].Stop == WasmStopReason.Missing, "missing file differs from an unavailable host API");
            Check(WasmDiagnostics.ImportName("dof", "a/b") == "" &&
                  WasmDiagnostics.ImportName("a@b", "item") == "" &&
                  loader.Log.All(s => !s.Contains(temp, StringComparison.OrdinalIgnoreCase) && !s.Contains("legacy_stat")),
                  "technical records contain neither host locations nor untrusted import text");
            Check(loader.TryReadWasmDiagnostics(out var again) && again["tired"] == halted &&
                  again["healthy"] == good && CampaignFingerprint.Of(world) == before &&
                  File.ReadAllText(profile) == raw, "inspecting twice never changes the profile, memory or campaign");
            var edited = ContentSelection.Load(profile);
            edited.Mods["later"] = false;
            edited.Save(profile);
            var turnOff = new ContentSelection.ModChange("tired", false, Expected: true, Enabled: false);
            Check(ContentSelection.TryChangeMod(profile, turnOff),
                "disable only the failed guest while preserving a launcher edit");
            loader.KeepFailedWasmOff("tired");
            var result = ContentSelection.Load(profile);
            Check(!result.Mods["tired"] && !result.Mods["later"] && result.Mods["healthy"] &&
                  !result.Dlc["soundtrack"] && result.ModOrder.SequenceEqual(choice.ModOrder) &&
                  JsonNode.DeepEquals(JsonNode.Parse(raw)["future_profile"], JsonNode.Parse(File.ReadAllText(profile))["future_profile"]),
                  "DLC, order, other switches and unknown profile data survive recovery");
            var saved = File.ReadAllText(profile);
            Check(!ContentSelection.TryChangeMod(profile, turnOff) &&
                  File.ReadAllText(profile) == saved, "stale switch refuses to rewrite the profile");
            loader.StartCode(null, world);
            Check(loader.TryReadWasmDiagnostics(out var rebound) && !rebound.ContainsKey("tired") &&
                  rebound["healthy"].Failed == false && world.ModState.Get("tired","prior") == "retained" &&
                  CampaignFingerprint.Of(world) == before, "a world swap cannot restart the failed guest or erase its save table");
            loader.StopCode();
            Check(loader.TryReadWasmDiagnostics(out var afterStop) && afterStop.Count == 0, "finished worlds release all reports");
            loader.Discover([mods], ContentSelection.Load(profile));
            loader.StartCode(null, world);
            Check(loader.TryReadWasmDiagnostics(out var reloaded) && !reloaded.ContainsKey("tired") &&
                  loader.WasmMods.Single().ModId == "healthy", "next discovery respects the isolated off switch");
            foreach (var invalidProfile in new[] { "{", "{\"Mods\":{\"tired\":true,\"tired\":false}}", "{\"SchemaVersion\":99}" })
            {
                File.WriteAllText(profile, invalidProfile);
                var refused = false;
                try { ContentSelection.TryChangeMod(profile, turnOff with { ManifestDefault = true }); }
                catch (Exception e) when (e is JsonException or InvalidDataException) { refused = true; }
                Check(refused && File.ReadAllText(profile) == invalidProfile, "invalid or ambiguous profile left intact");
            }
        }
        finally
        {
            loader.StopCode();
            MapCatalog.SetModRoots(Array.Empty<string>());
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static byte[] MeteredGuest(int steps, string oldFunction = null)
    {
        var b = new WasmTestBuilder();
        var version = b.AddType([], [WasmValType.I32]);
        var init = b.AddType([], []);
        if (oldFunction is not null) b.AddFuncImport("dof", oldFunction, init);
        b.SetMemory(1, 2);
        b.AddExport("dof_api_version", WasmExternalKind.Function, b.AddFunc(version, [], c => c.I32Const(1)));
        b.AddExport("dof_on_campaign_init", WasmExternalKind.Function, b.AddFunc(init, [], c =>
        {
            for (int i = 0; i < steps; i++) c.Op(0x01);
        }));
        return b.Build();
    }
}
