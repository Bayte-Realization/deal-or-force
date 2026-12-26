using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DealOrForce.Modding.Wasm;

static partial class WasmModdingTests
{
    // One ordinary module exercises all eight element encodings and all three
    // data encodings. Each small payload has a one-byte length in this fixture.
    private static byte[] SegmentFixture()
    {
        var bytes = new List<byte> { 0, 0x61, 0x73, 0x6d, 1, 0, 0, 0 };
        void Section(byte id, params byte[] payload)
        {
            bytes.Add(id);
            bytes.Add(checked((byte)payload.Length));
            bytes.AddRange(payload);
        }
        Section(1, 1, 0x60, 0, 1, 0x7f); // () -> i32
        Section(3, 1, 0);
        Section(4, 1, 0x70, 1, 8, 12);
        Section(5, 1, 1, 1, 2);
        Section(6, 2, 0x7f, 1, 0x41, 7, 0x0b, 0x7e, 0, 0x42, 12, 0x0b);
        Section(7, 1, 4, (byte)'c', (byte)'a', (byte)'l', (byte)'c', 0, 0);
        Section(9, 8,
            0, 0x41, 0, 0x0b, 1, 0,                         // active table 0, function index
            1, 0, 1, 0,                                     // passive
            2, 0, 0x41, 2, 0x0b, 0, 1, 0,                   // explicit table
            3, 0, 1, 0,                                     // declarative
            4, 0x41, 4, 0x0b, 1, 0xd2, 0, 0x0b,             // active, ref.func
            5, 0x70, 2, 0xd2, 0, 0x0b, 0xd0, 0x70, 0x0b,   // passive, ref.func and ref.null
            6, 0, 0x41, 6, 0x0b, 0x70, 1, 0xd2, 0, 0x0b,   // explicit, ref.func
            7, 0x70, 1, 0xd2, 0, 0x0b);                     // declarative, ref.func
        Section(12, 3);
        Section(10, 1, 8, 2, 2, 0x7f, 1, 0x7d, 0x23, 0, 0x0b); // 2 local groups, global.get 0
        Section(11, 3,
            0, 0x41, 32, 0x0b, 3, 65, 66, 67,               // active memory 0
            1, 3, 68, 69, 70,                               // passive
            2, 0, 0x41, 40, 0x0b, 3, 71, 72, 73);           // explicit memory
        return bytes.ToArray();
    }

    private static void SegmentRoundTrip()
    {
        var module = WasmModule.Decode(SegmentFixture());
        Check(module.Bodies.Single().Locals.SequenceEqual(new[] { WasmValType.I32, WasmValType.I32, WasmValType.F32 }),
            "local groups keep their declared types and order");
        var vm = new WasmInstance(module);
        CheckInitialImage(vm);
        Check(vm.GrowMemory(1) == 1 && vm.GrowTable(0, 0, 2) == 8,
            "linear memory and the table can grow within their declared limits");
        Check(vm.WriteMemoryUtf8(32, 5, "школа") == 4 && vm.ReadMemoryUtf8(32, 4) == "шк",
            "a UTF-8 field keeps complete characters");
        vm.Globals[0] = WasmValue.FromI32(23);
        vm.DataSegments[1] = Array.Empty<byte>();
        vm.ElemSegments[5] = Array.Empty<int>();
        vm.Tables[0][1] = 0;
        Check(vm.Invoke("calc").Single().AsI32() == 23, "the current hook sees the modified global");
        vm.ResetForHook();
        CheckInitialImage(vm);
        Check(vm.MemoryPageCount == 1 && vm.Tables[0].Length == 8, "hook reset restores original rather than grown sizes");
    }

    private static void CheckInitialImage(WasmInstance vm)
    {
        Check(vm.GlobalMutable[0] && !vm.GlobalMutable[1] && vm.Globals[1].AsI64() == 12 &&
            vm.Invoke("calc").Single().AsI32() == 7, "the exported function observes the initial global values");
        Check(vm.Tables[0].SequenceEqual(new[] { 0, -1, 0, -1, 0, -1, 0, -1 }),
            "active index and reference segments populate the intended table positions");
        Check(vm.ElemSegments[1].SequenceEqual(new[] { 0 }) && vm.ElemSegments[5].SequenceEqual(new[] { 0, -1 }) &&
            vm.ElemSegments.Count(segment => segment.Length == 0) == 6,
            "passive function references survive and declarative indices are absent");
        Check(vm.ReadMemoryUtf8(32, 3) == "ABC" && vm.ReadMemoryUtf8(40, 3) == "GHI" &&
            Encoding.ASCII.GetString(vm.DataSegments[1]) == "DEF", "implicit, explicit and passive data materialise once");
    }
}
