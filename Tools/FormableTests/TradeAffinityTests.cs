// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class TradeAffinityTests
{
    [TestSuite("--trade-affinity-only", IncludeInDefaultRun = false,
        Description = "Native trade affinity dimensions, shared inputs, byte overlap and alignment")]
    public static void Run()
    {
        var arena = NativeTradeArena.ForCampaign(new Campaign(20260928))
            ?? throw new InvalidOperationException("The affinity test requires the native trade kernel.");
        ValidCalls(arena);
        InvalidCalls(arena);
    }

    private static void Check(bool pass, string label)
    {
        if (!pass) throw new InvalidOperationException("Trade affinity: " + label);
    }

    private static void ValidCalls(NativeTradeArena arena)
    {
        int[] ids = { 0, 1 };
        ushort[] maps = { 17, 19 };
        float[] reach = { .8f, .6f };
        float[] dist = { 0f, 1300f, 1300f, 0f };
        float[] op = { 0f, 12f, -4f, 0f };
        byte[] zero = new byte[6];
        bool RunMatrix(ReadOnlySpan<float> distances, int distanceStride, ReadOnlySpan<float> opinion,
            int pairStride, Span<float> output, int outStride) =>
            arena.TryComputeAffinity(ids, maps, reach, ids, maps, reach, distances, distanceStride, 2,
                opinion, zero, zero, pairStride, 2600f, 1.35f, .85f, output, outStride);

        var expected = new float[4];
        Check(RunMatrix(dist, 2, op, 2, expected, 2) && expected[1] > 0, "shared buyer and seller inputs");
        float[] paddedDist = { 0, 1300, -1, 1300, 0, -1 };
        float[] paddedOp = { 0, 12, -1, -4, 0, -1 };
        float[] padded = { -1, -1, -1, -1, -1, -1, -1, -1 };
        Check(RunMatrix(paddedDist, 3, paddedOp, 3, padded, 4), "padded matrix");
        for (int i = 0; i < padded.Length; i++)
            Check(SameBits(padded[i], i % 4 < 2 ? expected[i / 4 * 2 + i % 4] : -1f), "padding or value changed");

        // The declared opinion slice ends exactly where the output begins.
        float[] pool = { 0, 12, -4, 0, 0, 0, 0, 0 };
        Check(RunMatrix(dist, 2, pool, 2, pool.AsSpan(4), 2), "unused tail of a pooled input");
        for (int i = 0; i < 4; i++) Check(SameBits(pool[4 + i], expected[i]), "adjacent buffers");

        float[] defaultKm = { 12000, 12000, 12000, 12000 };
        var omitted = new float[4];
        Check(RunMatrix(default, 0, op, 2, omitted, 2) && RunMatrix(defaultKm, 2, op, 2, expected, 2),
            "optional distance table");
        for (int i = 0; i < 4; i++) Check(SameBits(omitted[i], expected[i]), "missing distance fallback");
        Check(arena.TryComputeAffinity(ids, maps, reach, default, default, default, default, 0, 0,
            default, default, default, 0, 2600f, 1.35f, .85f, padded, 0), "empty seller set");
        Console.WriteLine("PASS trade affinity: shared inputs, padding, adjacent buffers, optional distances and empty sellers");
    }

    private static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static void InvalidCalls(NativeTradeArena arena)
    {
        int[] ids = { 0, 1 };
        ushort[] maps = { 17, 19 };
        float[] reach = { .8f, .6f };
        float[] dist = { 0, 1200, 1200, 0 };
        float[] op = new float[6];
        byte[] flags = new byte[6];
        string[] cases = {
            "buyer-map", "buyer-reach", "seller-map", "seller-reach", "dist-short", "dist-narrow",
            "dist-negative", "dist-count-negative", "dist-overflow", "opinion", "stance", "flags",
            "pair-negative", "pair-narrow", "pair-overflow", "output-short", "output-narrow",
            "output-negative", "output-overflow", "alias-int", "alias-ushort", "alias-float",
            "alias-byte", "alias-padding", "alias-distance", "unaligned-input", "unaligned-output"
        };
        foreach (var test in cases)
        {
            var storage = new float[20];
            Array.Fill(storage, -91f);
            var bytes = MemoryMarshal.AsBytes(storage.AsSpan());
            // The output normally covers bytes [16,32). Exercise both partial overlap directions.
            Span<float> result = storage.AsSpan(4, 4);
            if (test == "output-short") result = result[..3];
            if (test == "unaligned-output") result = MemoryMarshal.Cast<byte, float>(bytes.Slice(17, 16));
            int pairStride = test switch { "pair-narrow" => 1, "pair-negative" => -1,
                "pair-overflow" => int.MaxValue, "alias-padding" => 3, _ => 2 };
            int outStride = test switch { "output-narrow" => 1, "output-negative" => -1,
                "output-overflow" => int.MaxValue, _ => 2 };
            int distStride = test switch { "dist-narrow" => 1, "dist-negative" => -1,
                "dist-overflow" => int.MaxValue, _ => 2 };
            Check(!arena.TryComputeAffinity(
                test == "alias-int" ? MemoryMarshal.Cast<byte, int>(bytes.Slice(12, 8)) : ids,
                test == "buyer-map" ? maps.AsSpan(0, 1) : maps,
                test == "buyer-reach" ? reach.AsSpan(0, 1) : reach,
                ids,
                test == "alias-ushort" ? MemoryMarshal.Cast<byte, ushort>(bytes.Slice(30, 4)) :
                    test == "seller-map" ? maps.AsSpan(0, 1) : maps,
                test == "seller-reach" ? reach.AsSpan(0, 1) : reach,
                test == "dist-short" ? dist.AsSpan(0, 3) : test == "alias-distance" ? result : dist,
                distStride, test == "dist-count-negative" ? -1 : 2,
                test == "alias-float" ? storage.AsSpan(7, 4) :
                    test == "unaligned-input" ? MemoryMarshal.Cast<byte, float>(bytes.Slice(37, 16)) :
                    test == "opinion" ? op.AsSpan(0, 3) : op,
                test == "alias-byte" ? bytes.Slice(13, 4) : test == "stance" ? flags.AsSpan(0, 3) : flags,
                test == "alias-padding" ? bytes.Slice(11, 6) : test == "flags" ? flags.AsSpan(0, 3) : flags,
                pairStride, 2600f, 1.35f, .85f, result, outStride), test);
            Check(Array.TrueForAll(storage, v => v == -91f), test + " wrote to a rejected output");
        }
        Console.WriteLine($"PASS trade affinity: {cases.Length} invalid calls rejected without changing outputs");
    }
}
