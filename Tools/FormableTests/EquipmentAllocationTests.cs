using System;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Request = DealOrForce.Simulation.Kernels.NativeEquipment.Request;

internal static class EquipmentAllocationTests
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new Exception("equipment allocation: " + message);
    }

    private static Request Claim(int index, float trucks)
    {
        var r = new Request { Index = index, ArmyId = 3 + 7 * index, Divisions = 1f, Equipment = .5f, Left = .25 };
        r.Kit[0] = 1f;
        r.Kit[1] = trucks;
        return r;
    }

    public static void Run(int samples = 512)
    {
        var oldChoice = NativeKernelsLoader.EnableEquipment;
        var oldDisable = NativeKernelsLoader.SimulateUnavailableForTests;
        var campaign = new Campaign(1629);
        var rng = campaign.Random.State;
        var random = new Random(867444);
        var cases = 0;
        var exercised = 0;
        var small = 0;

        void Compare(Request[] input, double[] stock)
        {
            cases++;
            while (campaign.Armies.Count < input.Length) campaign.Armies.Add(new Army());
            foreach (var row in input) campaign.Armies[row.Index].Equipment = row.Equipment;
            var reference = (Request[])input.Clone();
            var cost = (double[])stock.Clone();
            EquipmentLogistics.Allocate(reference, cost);
            EquipmentLogistics.ApplyManaged(campaign, reference, cost);

            if (cases == 1)
            {
                // 7/48 consumed in round one leaves a grant just below 3/16.
                // A regrouped expression charges an extra float ULP to the depot.
                Require(reference[2].Given == Math.BitDecrement(.1875), "second-round remainder");
                Require(campaign.Armies[2].Equipment == MathF.BitDecrement(.6875f), "round the actual delivery down");
                Require(cost[0] == .4374999403953552 && cost[1] == .25, "charge only the physically received kit");
            }
            if (!NativeEquipment.Available) return;
            if (input.Length < NativeEquipment.MinimumBatch)
            {
                var oldRows = (Request[])input.Clone();
                var oldStock = (double[])stock.Clone();
                Require(!NativeEquipment.TryDispatch(input, stock), "small batches must stay managed");
                Require(MemoryMarshal.AsBytes(input.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(oldRows.AsSpan())) &&
                        MemoryMarshal.AsBytes(stock.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(oldStock.AsSpan())),
                    "a skipped batch must remain unchanged");
                small++;
                // Exercise the math directly for these inputs as well, including the three-army ULP case.
                Require(NativeEquipment.TryAllocate(input, stock), "native small-queue arithmetic");
            }
            else Require(NativeEquipment.TryDispatch(input, stock), "large queues must use the kernel");
            exercised++;
            for (var i = 0; i < input.Length; i++)
            {
                ref var row = ref input[i];
                ref var expect = ref reference[i];
                if (row.ArmyId != expect.ArmyId || row.Index != expect.Index ||
                    BitConverter.DoubleToInt64Bits(row.Given) != BitConverter.DoubleToInt64Bits(expect.Given) ||
                    BitConverter.DoubleToInt64Bits(row.Left) != BitConverter.DoubleToInt64Bits(expect.Left) ||
                    BitConverter.SingleToInt32Bits(row.Equipment) != BitConverter.SingleToInt32Bits(campaign.Armies[row.Index].Equipment))
                    throw new Exception($"equipment claim mismatch at case {cases}, index {i}");
            }
            for (var g = 0; g < 4; g++)
                if (BitConverter.DoubleToInt64Bits(stock[g]) != BitConverter.DoubleToInt64Bits(cost[g]))
                    throw new Exception($"equipment cost mismatch at case {cases}, good {g}");
        }

        static void Refused(Request[] rows, double[] stock)
        {
            var prior = (Request[])rows.Clone();
            var before = (double[])stock.Clone();
            Require(!NativeEquipment.TryAllocate(rows, stock), "invalid inputs must reach fallback");
            Require(MemoryMarshal.AsBytes(rows.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(prior.AsSpan())) &&
                    MemoryMarshal.AsBytes(stock.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan())),
                "fallback must see the unmodified claims and ledger");
        }

        try
        {
            NativeKernelsLoader.EnableEquipment = true;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeEquipment.Available, "missing bit or library selects managed allocation");
            Refused(new[] { Claim(0, 1) }, new[] { 1d, 1d, 0d, 0d });
            NativeKernelsLoader.SimulateUnavailableForTests = oldDisable;

            Compare(new[] { Claim(0, 1), Claim(1, 1), Claim(2, 0) }, new[] { .4375, .25, 0d, 0d });
            foreach (var q in new[] { 0d, 1e-8, Math.BitIncrement(1e-8), .125, double.Epsilon, 1e12 })
                Compare(new[] { Claim(0, 1), Claim(1, 0) }, new[] { 2d, q, 0d, 0d });
            for (var test = 0; test < samples; test++)
            {
                var rows = new Request[random.Next(1, 65)];
                var ledger = new double[4];
                for (var g = 0; g < 4; g++)
                    ledger[g] = random.Next(6) switch { 0 => 0, 1 => 1e-8, 2 => 1e12, _ => (float)(random.NextDouble() * 20) };
                for (var i = 0; i < rows.Length; i++)
                {
                    // Vary sparse IDs, metal-only bills, fractional divisions,
                    // equipment already one ULP below full, and tiny ceilings.
                    var row = Claim(i, 0);
                    row.Divisions = (float)(.001 + 5 * random.NextDouble());
                    row.Equipment = random.Next(4) switch { 0 => MathF.BitDecrement(1f), 1 => 0f, _ => (float)(random.NextDouble() * .999) };
                    row.Left = Math.Min(1f - row.Equipment, test % 3 == 0 ? float.Epsilon : (float)random.NextDouble());
                    for (var g = 0; g < 4; g++) row.Kit[g] = random.Next(3) == 0 ? 0 : (float)random.NextDouble() * 5;
                    row.Kit[i % 4] += .001f;
                    rows[i] = row;
                }
                Compare(rows, ledger);
            }
            if (NativeEquipment.Available)
            {
                var bad = Claim(1, 0);
                bad.Kit[3] = float.NaN;
                Refused(new[] { Claim(0, 1), bad }, new[] { 1d, 2d, 3d, 4d });
                Refused(new[] { Claim(0, 0), Claim(0, 1) }, new[] { 1d, 2d, 3d, 4d });
                Refused(new[] { Claim(0, 0) }, new[] { 1d, double.PositiveInfinity, 0d, 0d });
                Require(exercised == cases && small > 0 && small < exercised, "both dispatch modes covered");
            }
            Require(campaign.Random.State == rng, "allocation must leave RNG untouched");
            Console.WriteLine($"PASS equipment allocation: managed {cases}, dispatched {exercised - small}, small skipped and directly checked {small}, ULP/debits/fallback/RNG");
        }
        finally
        {
            NativeKernelsLoader.EnableEquipment = oldChoice;
            NativeKernelsLoader.SimulateUnavailableForTests = oldDisable;
        }
    }
}
