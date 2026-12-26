using DealOrForce.Modding.Wasm;
using static DealOrForce.Modding.Wasm.WasmValue;

static partial class WasmModdingTests
{
    private readonly record struct MemoryCase(byte Store, byte Load, WasmValue Input, WasmValue Expected);

    private static void TestMemoryWidths()
    {
        // Store and load use different base addresses and offsets which both
        // resolve to byte 8. Floating-point stores must preserve payload bits.
        MemoryCase[] cases =
        [
            new(0x36, 0x28, FromI32(-7621), FromI32(-7621)),
            new(0x37, 0x29, FromI64(-98372938475L), FromI64(-98372938475L)),
            new(0x38, 0x2A, FromF32Bits(0x7fc00123), FromF32Bits(0x7fc00123)),
            new(0x39, 0x2B, FromF64Bits(0x7ff8000000000123L), FromF64Bits(0x7ff8000000000123L)),
            new(0x3A, 0x2C, FromI32(511), FromI32(-1)),
            new(0x3A, 0x2D, FromI32(-128), FromI32(128)),
            new(0x3B, 0x2E, FromI32(0x18000), FromI32(-32768)),
            new(0x3B, 0x2F, FromI32(-1), FromI32(65535)),
            new(0x3C, 0x30, FromI64(0x1000000ffL), FromI64(-1)),
            new(0x3C, 0x31, FromI64(-1), FromI64(255)),
            new(0x3D, 0x32, FromI64(0x100008000L), FromI64(-32768)),
            new(0x3D, 0x33, FromI64(-1), FromI64(65535)),
            new(0x3E, 0x34, FromI64(0x180000000L), FromI64(int.MinValue)),
            new(0x3E, 0x35, FromI64(-1), FromI64(uint.MaxValue))
        ];
        foreach (var item in cases)
        {
            var module = new WasmTestBuilder();
            module.SetMemory(1, 1);
            var signature = module.AddType([item.Input.Type], [item.Expected.Type]);
            var id = module.AddFunc(signature, [], b =>
            {
                b.I32Const(5);
                b.Op(0x20, 0);
                b.Raw(item.Store, 0, 3);
                b.I32Const(6);
                b.Raw(item.Load, 0, 2);
            });
            module.AddExport("echo", WasmExternalKind.Function, id);
            var value = new WasmInstance(WasmModule.Decode(module.Build())).Invoke("echo", item.Input)[0];
            Check(value.Type == item.Expected.Type && value.Bits == item.Expected.Bits,
                $"store 0x{item.Store:X2} then load 0x{item.Load:X2} returns exact bits");
        }
    }

    private static void TestSignedConstants()
    {
        var reader = new WasmBinaryReader([
            0x7F, 0x80, 0x80, 0x80, 0x80, 0x78, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F,
            0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x7F
        ]);
        Check(reader.ReadS32Leb() == -1 && reader.ReadS32Leb() == int.MinValue, "signed i32 constants");
        Check(reader.ReadS33Leb() == uint.MaxValue, "largest positive signed block index");
        Check(reader.ReadS64Leb() == long.MinValue && reader.EndOfStream, "signed i64 constant consumes all ten bytes");
    }

    private static void TestBranchResults()
    {
        var type = WasmValType.I32;
        var conditional = WasmTestBuilder.SingleFunc("pick", [type], [type], code =>
        {
            code.Op(0x20, 0);
            code.Raw(0x04, (byte)type);
            code.I32Const(77);
            code.Op(0x05);
            code.I32Const(-13);
            code.End();
        });
        var pick = new WasmInstance(WasmModule.Decode(conditional));
        Check(pick.Invoke("pick", FromI32(1))[0].AsI32() == 77 &&
            pick.Invoke("pick", FromI32(0))[0].AsI32() == -13, "if and else keep the correct result arity");
        var selector = WasmTestBuilder.SingleFunc("target", [type], [type], code =>
        {
            code.Block((byte)type);
            code.Block((byte)type);
            code.I32Const(41);
            code.Op(0x20, 0);
            code.Raw(0x0E, 1, 0, 1); // case 0 exits the inner block, default exits both
            code.End();
            code.I32Const(1);
            code.Op(0x6A);
            code.End();
        });
        var table = new WasmInstance(WasmModule.Decode(selector));
        Check(table.Invoke("target", FromI32(0))[0].AsI32() == 42 &&
            table.Invoke("target", FromI32(1))[0].AsI32() == 41, "branch table preserves values at both target depths");
    }
}
