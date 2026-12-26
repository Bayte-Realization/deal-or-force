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
internal readonly record struct WasmDiagnostics
{
    internal string Id { get; init; }
    internal string Hook { get; init; }
    internal int Day { get; init; }
    internal long Fuel { get; init; }
    internal long FuelLimit { get; init; }
    internal int Pages { get; init; }
    internal int PageLimit { get; init; }
    internal int Submitted { get; init; }
    internal int Queued { get; init; }
    internal WasmOrderKind QueuedKinds { get; init; }
    internal WasmStopReason Stop { get; init; }
    internal WasmTrapKind? Trap { get; init; }
    internal string RejectedImport { get; init; }
    internal bool Failed => Stop != WasmStopReason.None;

    internal static WasmDiagnostics Blocked(ModManifest manifest, WasmLimitsConfig limits,
        WasmStopReason reason, WasmTrapException trap = null) =>
        new()
        {
            Id = manifest.Id, Hook = "", Day = -1,
            FuelLimit = limits.MaxFuelPerCall, PageLimit = limits.MaxMemoryPages,
            Stop = trap is null ? reason : WasmStopReason.Trap,
            Trap = trap?.Kind, RejectedImport = trap?.RejectedImport ?? ""
        };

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
