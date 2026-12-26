// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;

namespace DealOrForce.Modding;

public sealed partial class ModLoader
{
    private readonly Dictionary<string, WasmDiagnostics> _stoppedWasm = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disabledWasm = new(StringComparer.OrdinalIgnoreCase);

    // A settings refresh must neither wait on another mod's day hook nor invoke
    // any guest. Try again on the next explicit refresh if a hook is running.
    internal bool TryReadWasmDiagnostics(out IReadOnlyDictionary<string, WasmDiagnostics> reports)
    {
        reports = null;
        if (!Monitor.TryEnter(_codeLock)) return false;
        try
        {
            var copy = new Dictionary<string, WasmDiagnostics>(_stoppedWasm, StringComparer.OrdinalIgnoreCase);
            foreach (var guest in _wasmMods) copy[guest.ModId] = guest.Diagnostics;
            reports = copy;
            return true;
        }
        finally { Monitor.Exit(_codeLock); }
    }

    // Only acknowledge an already stopped guest, after its explicit off switch
    // was durably saved. A world swap can rebind code before a fresh discovery.
    internal void KeepFailedWasmOff(string id)
    {
        lock (_codeLock)
        {
            if (_stoppedWasm.Remove(id)) _disabledWasm.Add(id);
        }
    }

    private void LoadWasm(ModPackage package, Campaign campaign, bool fromSave)
    {
        var manifest = package.Manifest;
        var id = manifest.Id;
        if (_disabledWasm.Contains(id)) return;
        var limits = new WasmLimitsConfig
        {
            MaxFuelPerCall = manifest.WasmFuelLimit,
            MaxMemoryPages = manifest.WasmMemoryPages
        }.Clamped();
        if (!WasmModBackend.Supports(campaign))
        {
            Record(WasmStopReason.SinglePlayer);
            return;
        }

        try
        {
            var relative = ModCodePaths.WasmPath(manifest.Wasm, manifest.WasmEntry);
            var path = SafePath(package, relative);
            if (path is null || !File.Exists(path)) { Record(WasmStopReason.Missing); return; }
            ContentWorkbench.RejectLinks(path);
            using var stream = File.OpenRead(path);
            if (stream.Length < 8 || stream.Length > limits.MaxModuleBytes) { Record(WasmStopReason.Incompatible); return; }
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            // Do not log physical locations, failed guest input or system exceptions.
            void Log(string message)
            {
                if (message.IndexOfAny(['/', '\\', '@', '\r', '\n']) < 0) Write($"[WASM] {message}");
            }
            void Error(string message) { package.Errors.Add(message); Log(message); }
            var host = new WasmModBackend(id, bytes, limits, manifest.WasmIntervalDays, Log, Error);
            host.Start(campaign, fromSave);
            if (host.Disabled) _stoppedWasm[id] = host.Diagnostics;
            else _wasmMods.Add(host);
        }
        catch (WasmTrapException trap) { Record(WasmStopReason.Trap, trap); }
        catch (Exception ex) { Record(ex is IOException or UnauthorizedAccessException
            ? WasmStopReason.Unreadable : WasmStopReason.Incompatible); }

        void Record(WasmStopReason reason, WasmTrapException trap = null)
        {
            _stoppedWasm[id] = WasmDiagnostics.Blocked(manifest, limits, reason, trap);
            var message = "WASM disabled at load: " + (trap?.Kind.ToString() ?? reason.ToString());
            package.Errors.Add(message);
            Write(message);
        }
    }
}
