using System;
using System.Collections.Generic;

namespace DealOrForce.Modding.Wasm;

public sealed partial class WasmModule
{
    private readonly record struct OpenBlock(int Offset, byte Op, int BodyStart, (int Params, int Results) Arity)
    {
        internal int Else { get; init; } = -1;
        internal WasmBlockInfo Close(int end) =>
            new(BodyStart, Else, end, Arity.Params, Arity.Results, Op == 0x03, Op == 0x04);
    }

    private (Dictionary<int, WasmBlockInfo> Blocks, Dictionary<int, int> ElseToEnd) AnalyzeControlFlow(byte[] code)
    {
        var blocks = new Dictionary<int, WasmBlockInfo>();
        var elseToEnd = new Dictionary<int, int>();
        var stack = new Stack<OpenBlock>();
        var reader = new WasmBinaryReader(code);
        while (!reader.EndOfStream)
        {
            var offset = reader.Position;
            var op = reader.ReadByte();
            switch (op)
            {
                case 0x02 or 0x03 or 0x04: // block, loop, if
                    BeginBlock(stack, offset, op, ref reader);
                    break;
                case 0x05: // else
                    RecordElse(stack, offset);
                    break;
                case 0x0B: // end
                    if (!stack.TryPop(out var block))
                    {
                        if (!reader.EndOfStream)
                            throw InvalidControl("Unexpected trailing bytecode after function end.");
                        return (blocks, elseToEnd);
                    }
                    blocks.Add(block.Offset, block.Close(offset));
                    if (block.Else >= 0) elseToEnd.Add(block.Else, offset);
                    break;
                default:
                    ReadImmediates(op, offset, ref reader);
                    break;
            }
        }
        throw InvalidControl("Unclosed control-flow block in WASM function.");
    }

    private static WasmTrapException InvalidControl(string message) => new(WasmTrapKind.ValidationError, message);

    private void BeginBlock(Stack<OpenBlock> stack, int offset, byte op, ref WasmBinaryReader reader)
    {
        var arity = ReadBlockArity(ref reader);
        if (++_blockCount > MaxModuleBlocks || stack.Count >= WasmLimitsConfig.DefaultMaxValueStackDepth)
            throw InvalidControl("WASM control structure limit exceeded.");
        stack.Push(new(offset, op, reader.Position, arity));
    }

    private static void RecordElse(Stack<OpenBlock> stack, int offset)
    {
        if (!stack.TryPop(out var block)) throw InvalidControl("Unexpected else outside if block.");
        if (block.Op != 0x04 || block.Else >= 0) throw InvalidControl("Malformed else block.");
        stack.Push(block with { Else = offset });
    }

    // Only the structural pass advances this cursor. The interpreter keeps
    // the original byte offsets and meters each instruction on execution.
    private static void ReadImmediates(byte op, int offset, ref WasmBinaryReader reader)
    {
        if (NoImmediate(op)) return;
        if (OneIndex(op)) { reader.ReadU32Leb(); return; }
        switch (op)
        {
            case 0x0E: // br_table
                var count = reader.ReadCount(4096, "branch target");
                for (uint t = 0; t <= count; t++) reader.ReadU32Leb(); // include default
                break;
            case 0x11 or >= 0x28 and <= 0x3E: // call_indirect, loads, stores
                TwoIndices(ref reader);
                break;
            case 0x1C: // typed select
                if (reader.ReadCount(1, "select type") != 0) reader.ReadValType();
                break;
            case 0x3F or 0x40: reader.ReadByte(); break; // memory index
            case >= 0x41 and <= 0x44: ReadLiteral(op, ref reader); break;
            case 0xD0: reader.ReadValType(); break; // ref.null
            case 0xFC: ReadExtended(ref reader); break;
            default: throw InvalidControl($"Unsupported WASM opcode 0x{op:X2} at pc {offset}.");
        }
    }

    private static bool NoImmediate(byte op) =>
        op is 0x00 or 0x01 or 0x0F or 0x1A or 0x1B or 0xD1 or >= 0x45 and <= 0xC4;

    private static bool OneIndex(byte op) =>
        op is 0x0C or 0x0D or 0x10 or 0xD2 or >= 0x20 and <= 0x26;

    private static void TwoIndices(ref WasmBinaryReader reader)
    {
        reader.ReadU32Leb();
        reader.ReadU32Leb();
    }

    private static void ReadLiteral(byte op, ref WasmBinaryReader reader)
    {
        switch (op)
        {
            case 0x41: reader.ReadS32Leb(); break;
            case 0x42: reader.ReadS64Leb(); break;
            case 0x43: reader.ReadF32Bits(); break;
            case 0x44: reader.ReadF64Bits(); break;
        }
    }

    private static void ReadExtended(ref WasmBinaryReader reader)
    {
        var sub = reader.ReadU32Leb();
        switch (sub)
        {
            case <= 7: break; // saturating conversion
            case 8: reader.ReadU32Leb(); reader.ReadByte(); break; // memory.init
            case 10: reader.ReadByte(); reader.ReadByte(); break; // memory.copy
            case 11: reader.ReadByte(); break; // memory.fill
            case 12 or 14: TwoIndices(ref reader); break; // table.init / table.copy
            case 9 or 13 or 15 or 16 or 17: reader.ReadU32Leb(); break;
            default: throw InvalidControl($"Unsupported 0xFC sub-opcode {sub}.");
        }
    }

    private (int Params, int Results) ReadBlockArity(ref WasmBinaryReader r)
    {
        var peek = r.PeekByte();
        if (peek == 0x40)
        {
            r.ReadByte();
            return (0, 0);
        }
        if (Enum.IsDefined((WasmValType)peek))
        {
            r.ReadByte();
            return (0, 1);
        }
        var typeIdx = r.ReadS33Leb();
        if (typeIdx < 0 || typeIdx >= Types.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Block type index {typeIdx} out of range.");
        var sig = Types[(int)typeIdx];
        return (sig.Parameters.Length, sig.Results.Length);
    }
}
