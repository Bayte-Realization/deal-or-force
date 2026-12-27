// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

internal static class NativeRegionInk
{
    internal const int Limit = 48;
    internal const int MaxTaken = 16384;
    private const KernelId Kernel = KernelId.RegionInk;
    private const string Export = "dof_region_ink_v1";
    private static long _runs;
    internal static long Runs => Interlocked.Read(ref _runs);
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_REGION_INK")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        };

    [StructLayout(LayoutKind.Sequential)]
    internal struct Frame
    {
        public Vector3 Eye, Right, Up, Back, Origin, Front;
        public Vector4 RowX, RowY, RowW;
        public float Width, Height, Near, Step;

        // Use the same camera sample and row order as the native placement pass.
        // Visibility is tested against the camera node, offsets affect the view only.
        internal readonly bool Project(Vector3 world, out Vector2 screen)
        {
            screen = default;
            if (Vector3.Dot(Front, world - Origin) < Near) return false;
            var delta = world - Eye;
            var local = new Vector4(Vector3.Dot(Right, delta), Vector3.Dot(Up, delta), Vector3.Dot(Back, delta), 1f);
            var w = Vector4.Dot(RowW, local);
            if (MathF.Abs(w) < 1e-5f || !float.IsFinite(w)) return false;
            screen = new Vector2((Vector4.Dot(RowX, local) / w * .5f + .5f) * Width,
                (.5f - Vector4.Dot(RowY, local) / w * .5f) * Height);
            return float.IsFinite(screen.X) && float.IsFinite(screen.Y);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Candidate
    {
        public Vector3 BottomLeft, TopLeft, BottomRight, TopRight;
        public float Previous, Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Placement
    {
        public Vector4 Box;
        public float Opacity, Target;
    }

    internal static bool Available => NativeKernelsLoader.TryOptionalExport(
        NativeKernelsLoader.CapAbiV1Base, Export, out _);

    internal static unsafe bool TryPlace(in Frame camera, ReadOnlySpan<Candidate> labels,
        ReadOnlySpan<Vector4> taken, Span<Placement> output)
    {
        if (!Enabled) return false;
        int n = labels.Length;
        if (n is 0 or > Limit || taken.Length > MaxTaken || output.Length < n ||
            sizeof(Frame) != 136 || sizeof(Candidate) != 56 || sizeof(Placement) != 24)
            return Miss(KernelFallbackReason.InvalidArgs, n);
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, Export, out var address))
            return Miss(KernelFallbackReason.NoCapability, n);
        var started = KernelTelemetry.Begin();
        fixed (Frame* frame = &camera)
        fixed (Candidate* rows = labels)
        fixed (Vector4* obstacles = taken)
        fixed (Placement* result = output)
        {
            var place = (delegate* unmanaged[Cdecl]<Frame*, Candidate*, int, Vector4*, int, Placement*, int>)address;
            if (place(frame, rows, n, obstacles, taken.Length, result) != n)
                return Miss(KernelFallbackReason.NativeError, n, started);
        }
        KernelTelemetry.RecordSuccess(Kernel, started, n);
        Interlocked.Increment(ref _runs);
        return true;
    }

    private static bool Miss(KernelFallbackReason why, int count, long started = 0)
    {
        KernelTelemetry.RecordFallback(Kernel, why, started, count);
        return false;
    }
}
