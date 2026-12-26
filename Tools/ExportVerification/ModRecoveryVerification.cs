// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal ScrollContainer VerificationShowModRecovery(ModLoader runtime, string profile, string root, Action saved)
    {
        ShowSettings();
        OpenSettingsSection(SettingsSections.ModsId);
        foreach (var child in _settingsRows.GetChildren())
        {
            _settingsRows.RemoveChild(child);
            child.QueueFree();
        }
        ModManagerRows.BuildForProfile(_settingsRows, runtime, profile, root, saved);
        for (Node node = _settingsRows; node is not null; node = node.GetParent())
            if (node is ScrollContainer scroll) return scroll;
        throw new InvalidOperationException("No scroll container around the mod manager.");
    }

    internal void VerificationCloseModRecovery() => HideSettings();
}

public partial class ExportVerification
{
    // --verify-mod-recovery-only, after a real campaign has opened. All test
    // packages and their profile are confined to the verification directory.
    private async Task RunModRecoveryVerificationAsync(DealOrForceGame game)
    {
        Check(HasIsolatedDocuments && DisplayServer.GetName() != "headless", "mod recovery has an isolated rendered campaign");
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless") return;
        var root = Path.Combine(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS")!,
            "mod-recovery-" + Guid.NewGuid().ToString("N"));
        var languageBefore = Loc.Language;
        var window = GetTree().Root;
        var oldSize = window.Size;
        var oldMode = window.Mode;
        var world = game.VerificationWorld;
        var paused = world.IsPaused;
        world.IsPaused = true;
        CloseTourScreens(game);
        try
        {
            await ConfigureVerificationWindow();
            if (Platform.GodotPlatformBridge.EmulatedPhone)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.25);
            }
            var stamp = CampaignFingerprint.Of(world);
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                await VerifyRecoveryPage(game, root, language);
            }
            Check(CampaignFingerprint.Of(world) == stamp, "opening and refreshing both manager translations preserves the active world");
        }
        finally
        {
            game.VerificationCloseModRecovery();
            Loc.Language = languageBefore;
            world.IsPaused = paused;
            window.Size = oldSize;
            window.Mode = oldMode;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private async Task VerifyRecoveryPage(DealOrForceGame game, string root, string language)
    {
        const string failed = "harbour_budget";
        const string healthy = "cargo_manifest";
        var profile = Path.Combine(root, language + ".json");
        var mods = Path.Combine(root, language);
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        var label = "mod-recovery-" + language + (phone ? "-phone" : "-desktop");
        var tired = language == "russian" ? "Портовые сборы" : "Harbour dues";
        RecoveryFixture(mods, failed, tired, 48);
        RecoveryFixture(mods, healthy, language == "russian" ? "Грузовая ведомость" : "Cargo manifest", 1);
        var choices = new ContentSelection();
        choices.Mods[failed] = choices.Mods[healthy] = true;
        choices.Dlc["unrelated"] = false;
        choices.ModOrder.AddRange([healthy, failed]);
        choices.Save(profile);
        var original = File.ReadAllText(profile);
        var sandbox = new Campaign(42);
        sandbox.ModState.Set(failed, "prior", "retained");
        var stamp = CampaignFingerprint.Of(sandbox);
        // Discovery is confined to this private root. No active map roots are replaced.
        var runtime = ModLoader.Preview(choices, [mods]);
        try
        {
            runtime.StartCode(null, sandbox);
            var changes = 0;
            var scroll = game.VerificationShowModRecovery(runtime, profile, mods, () => changes++);
            await Wait(.35);
            scroll.ScrollVertical = 0;
            await Wait(.15);
            T Find<T>(string name) where T : Control => scroll.FindChild(name, true, false) as T ??
                throw new InvalidOperationException("Missing mod control " + name);
            var turnOff = Find<Button>("ModRecoveryDisable");
            var reason = Find<Label>("ModRecoveryReason");
            Check(reason.Text == Loc.Get("MOD_RECOVERY_FUEL") && !reason.Text.Contains("MOD_RECOVERY_") &&
                  Find<Label>("ModRecoveryTitle").Text.Contains(tired), label + " stopped mod and cause appear first");
            Check(scroll.GetGlobalRect().Grow(1).Encloses(turnOff.GetGlobalRect()) && turnOff.Size.Y >= 47 &&
                  reason.GetLineCount() <= reason.GetVisibleLineCount(), label + " recovery is a visible touch target without hover");
            CheckFits(turnOff, label + " turn off");
            await Capture(label + "-cause");

            if (phone)
            {
                PressEventControl(game, turnOff, -96);
                await Wait(.4);
                Check(scroll.ScrollVertical > 0 && changes == 0 && File.ReadAllText(profile) == original,
                    label + " drag began on the recovery button without pressing it");
                scroll.ScrollVertical = 0;
                await Wait(.3);
            }

            PressEventControl(game, Find<Button>("ModRecoveryDetails"));
            await Wait(.35);
            var details = Find<Label>("ModRecoveryMetrics");
            var card = details.GetParent().GetParent() as PanelContainer;
            var visible = scroll.GetGlobalRect();
            var smallest = Math.Min(reason.GetThemeFontSize("font_size"), details.GetThemeFontSize("font_size")) *
                Ui.PixelScale(details);
            Check(card is not null && visible.Encloses(card.GetGlobalRect()) &&
                  visible.Encloses(turnOff.GetGlobalRect()) && visible.Encloses(reason.GetGlobalRect()) &&
                  smallest >= (phone ? 15.9f : 13.9f),
                label + $" expanded card keeps the reason and action together ({smallest:F1}px)");
            Check(details.Visible && details.Text.Contains("dof v1") && details.Text.Contains(failed) &&
                  details.Text.Contains("dof_on_campaign_init") && details.Text.Contains("1 / 2") &&
                  !details.Text.Contains("MOD_RECOVERY_") && !details.Text.Contains(root) &&
                  scroll.GetGlobalRect().Grow(2).Encloses(details.GetGlobalRect()),
                label + " expanded ABI, fuel, effective page limit and hook fit");
            await Capture(label + "-details");

            scroll.ScrollVertical = 0;
            await Wait(.2);
            PressEventControl(game, Find<Button>("ModRecoveryRefresh"));
            await Wait(.25);
            Check(Find<Label>("ModRecoveryMetrics").Visible && CampaignFingerprint.Of(sandbox) == stamp &&
                  File.ReadAllText(profile) == original && changes == 0, label + " refresh is read-only and keeps expanded details");
            turnOff = Find<Button>("ModRecoveryDisable");
            scroll.EnsureControlVisible(turnOff);
            await Wait(.2);
            PressEventControl(game, turnOff);
            await Wait(.35);
            var after = ContentSelection.Load(profile);
            Check(changes == 1 && !after.Mods[failed] && after.Mods[healthy] && !after.Dlc["unrelated"] &&
                  after.ModOrder.SequenceEqual(choices.ModOrder) && File.ReadAllText(profile + ".bak") == original,
                label + " one tap changes only the failed package and keeps the previous profile");
            Check(runtime.TryReadWasmDiagnostics(out var diagnostics) && diagnostics.Count == 1 &&
                  !diagnostics[healthy].Failed && sandbox.ModState.Get(failed, "prior") == "retained" &&
                  CampaignFingerprint.Of(sandbox) == stamp && scroll.FindChild("ModRecoveryDisable", true, false) is null &&
                  Find<Label>("ModManagerNotice").Text == Loc.Format("MOD_RECOVERY_OFF", tired),
                label + " only the failed runtime is cleared, with save data intact");
            await Capture(label + "-off");
        }
        finally
        {
            runtime.StopCode();
            game.VerificationCloseModRecovery();
        }
    }

    private static void RecoveryFixture(string root, string id, string name, int steps)
    {
        var folder = Path.Combine(root, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
        {
            id, name, wasm = "module.wasm", wasm_fuel_limit = 16, wasm_memory_pages = 3
        }));
        // ABI v1, one page, a finite sequence of NOPs in the init hook. No
        // imports, filesystem functions, user code, network or host callbacks.
        byte[] code = [
            0, 0x61, 0x73, 0x6d, 1, 0, 0, 0,
            1, 8, 2, 0x60, 0, 1, 0x7f, 0x60, 0, 0,
            3, 3, 2, 0, 1, 5, 4, 1, 1, 1, 2,
            7, 42, 2, 15, .. "dof_api_version"u8, 0, 0, 20, .. "dof_on_campaign_init"u8, 0, 1,
            10, (byte)(steps + 9), 2, 4, 0, 0x41, 1, 0x0b, (byte)(steps + 2), 0,
            .. Enumerable.Repeat((byte)1, steps), 0x0b
        ];
        File.WriteAllBytes(Path.Combine(folder, "module.wasm"), code);
    }
}
