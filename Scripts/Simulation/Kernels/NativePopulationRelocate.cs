// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnablePopulationRelocate { get; set; } =
        ReadEnvFlag("DOF_NATIVE_POPULATION_RELOCATE", true);
}

internal static class NativePopulationRelocate
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Columns
    {
        public int* Map;
        public ushort* Culture;
        public ushort* Religion;
        public ushort* Profession;
        public byte* Class;
        public long* Size;
        public float* Employment;
        public float* Wealth;
        public float* Living;
        public float* Radicalism;
    }

    /// <summary>
    /// Restore all ten columns to logical state order in one synchronous call.
    /// The kernel validates every source before writing a single resident row.
    /// </summary>
    internal static unsafe bool TryMove(PopulationSoA data, int newRows,
        ReadOnlySpan<int> offsets, ReadOnlySpan<int> counts)
    {
        int oldRows = data.Count;
        if (oldRows is < 256 or > 8_388_608 || newRows is <= 0 or > 8_388_608 || offsets.Length > 8_388_608 ||
            !NativeKernelsLoader.EnablePopulationRelocate ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_population_relocate_runs_v1", out var address)) return false;
        const KernelId kernel = KernelId.PopulationRelocate;
        int n = Math.Max(oldRows, newRows);
        if (offsets.Length == 0 || counts.Length != offsets.Length ||
            n > data.RawStateMapIndex.Length || n > data.RawCultureId.Length ||
            n > data.RawReligionId.Length || n > data.RawProfessionId.Length ||
            n > data.RawClassAndSector.Length || n > data.RawSize.Length ||
            n > data.RawEmployment.Length || n > data.RawWealth.Length ||
            n > data.RawStandardOfLiving.Length || n > data.RawRadicalism.Length)
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, elements: oldRows);
            return false;
        }

        long pack = KernelTelemetry.Begin();
        // Three int32 values per run, followed by at most half a column.
        int words = (offsets.Length * 3 + 1) / 2 + newRows / 2;
        var buffer = ArrayPool<long>.Shared.Rent(words);
        try
        {
            var move = (delegate* unmanaged[Cdecl]<Columns*, int, int, int, int*, int*, long*, int, int>)address;
            fixed (int* first = offsets, count = counts, map = data.RawStateMapIndex)
            fixed (ushort* culture = data.RawCultureId, religion = data.RawReligionId, profession = data.RawProfessionId)
            fixed (byte* kind = data.RawClassAndSector)
            fixed (long* size = data.RawSize, scratch = buffer)
            fixed (float* employed = data.RawEmployment, wealth = data.RawWealth,
                living = data.RawStandardOfLiving, radicalism = data.RawRadicalism)
            {
                var columns = new Columns
                {
                    Map = map, Culture = culture, Religion = religion, Profession = profession,
                    Class = kind, Size = size, Employment = employed, Wealth = wealth,
                    Living = living, Radicalism = radicalism
                };
                KernelTelemetry.EndPack(kernel, pack);
                long started = KernelTelemetry.Begin();
                int result = move(&columns, oldRows, newRows, offsets.Length, first, count, scratch, words);
                if (result != 1)
                {
                    KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, started, oldRows);
                    return false;
                }
                KernelTelemetry.RecordSuccess(kernel, started, oldRows);
                return true;
            }
        }
        finally { ArrayPool<long>.Shared.Return(buffer); }
    }
}
