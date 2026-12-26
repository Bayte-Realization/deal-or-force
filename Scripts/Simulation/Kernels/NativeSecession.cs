// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableSecession { get; set; } = ReadEnvFlag("DOF_NATIVE_SECESSION", true);

    internal static bool TrySecession(string symbol, out nint address)
    {
        address = 0;
        return EnableSecession && TryOptionalExport(CapRegionAlienation, symbol, out address);
    }
}

internal static partial class NativeSecession
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        internal uint Tag, Iso;
        internal int Map;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Proposal
    {
        internal uint First, Second, Avoid, Prefix;
        internal int FirstMap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identity
    {
        internal uint Tag;
        internal int Map;
    }

    [ThreadStatic] private static Registration[] _roster;

    // OrdinalIgnoreCase for arbitrary mod tags belongs to .NET. A name of
    // any length other than three cannot equal a generated candidate.
    private static uint TagCode(char a, char b, char c) =>
        (a | b | c) > 127 || a == 0 || b == 0 || c == 0 ? uint.MaxValue :
            ((uint)a << 16) | ((uint)b << 8) | c;

    private static uint TagCode(string text) => text is { Length: 3 } ? TagCode(text[0], text[1], text[2]) : 0;

    internal static unsafe bool TryIdentity(Campaign campaign, string letters, string avoid,
        out string tag, out int mapIndex)
    {
        tag = "";
        mapIndex = 0;
        int n = campaign.Nations.Count;
        if (n is < 128 or > 1048576 || letters.Length == 0 ||
            !NativeKernelsLoader.TrySecession("dof_secession_identity_v1", out var address)) return false;
        const KernelId id = KernelId.Secession;
        var pack = KernelTelemetry.Begin();
        var request = new Proposal
        {
            First = letters.Length < 3 ? 0 : TagCode(letters[0], letters[1], letters[2]),
            Second = letters.Length < 4 ? 0 : TagCode(letters[0], letters[2], letters[3]),
            Prefix = letters[0], Avoid = TagCode(avoid), FirstMap = SecessionEvents.FirstDynamicMapIndex
        };
        if (_roster is null || _roster.Length < n) _roster = new Registration[n + n / 8];
        for (int i = 0; i < n; i++)
        {
            var nation = campaign.Nations[i];
            _roster[i] = new Registration
            {
                Tag = TagCode(nation.Tag), Iso = TagCode(nation.Iso), Map = nation.MapIndex
            };
        }
        KernelTelemetry.EndPack(id, pack);
        var run = KernelTelemetry.Begin();
        var call = (delegate* unmanaged[Cdecl]<Proposal*, Registration*, int, Identity*, int>)address;
        int status;
        Identity result;
        fixed (Registration* roster = _roster) status = call(&request, roster, n, &result);
        if (status != 1)
        {
            KernelTelemetry.RecordFallback(id, status == -2
                ? KernelFallbackReason.InvalidArgs : KernelFallbackReason.NativeError, run, n);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, run, n);
        mapIndex = result.Map;
        if (result.Tag != 0)
            tag = string.Create(3, result.Tag, static (span, code) =>
            {
                span[0] = (char)(code >> 16);
                span[1] = (char)((code >> 8) & 255);
                span[2] = (char)(code & 255);
            });
        return true;
    }
}
