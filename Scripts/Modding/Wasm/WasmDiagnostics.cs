// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding.Wasm;

namespace DealOrForce.Modding;

internal enum WasmStopReason
{
    None, Missing, Unreadable, Incompatible, SinglePlayer, Trap, Host
}

[Flags]
internal enum WasmOrderKind
{
    None = 0, Debt = 1, Policy = 2, Course = 4, Doctrine = 8, Diplomacy = 16
}

// Data only. No campaign, instance, script bytes, ModState, exception text or host paths
// escape from a running guest. A failed guest leaves this value behind, not its memory.
internal readonly record struct WasmDiagnostics(
    string Id, string Hook, int Day, long Fuel, long FuelLimit, int Pages, int PageLimit,
    int Submitted, int Queued, WasmOrderKind QueuedKinds, WasmStopReason Stop, WasmTrapKind? Trap, string RejectedImport)
{
    internal bool Failed => Stop != WasmStopReason.None;

    internal static WasmDiagnostics Blocked(ModManifest manifest, WasmLimitsConfig limits,
        WasmStopReason reason, WasmTrapException trap = null) =>
        new(manifest.Id, "", -1, 0, limits.MaxFuelPerCall, 0, limits.MaxMemoryPages, 0, 0, WasmOrderKind.None,
            trap is null ? reason : WasmStopReason.Trap, trap?.Kind, trap?.RejectedImport ?? "");

    // Guest-supplied import names are useful to an author but may also contain
    // path-like values. Only simple symbols are displayed, never written to logs.
    internal static string ImportName(string module, string name) =>
        IsSymbol(module) && IsSymbol(name) ? module + "." + name : "";

    private static bool IsSymbol(string value)
    {
        if (value is not { Length: > 0 and <= 48 }) return false;
        foreach (var ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '_' and not '-') return false;
        return true;
    }
}
