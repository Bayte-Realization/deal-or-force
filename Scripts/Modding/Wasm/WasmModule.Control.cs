using System;
using System.Collections.Generic;

namespace DealOrForce.Modding.Wasm;

public sealed partial class WasmModule
{
    private (Dictionary<int, WasmBlockInfo> Blocks, Dictionary<int, int> ElseToEnd) AnalyzeControlFlow(byte[] code)
    {
        var blocks = new Dictionary<int, WasmBlockInfo>();
        var elseToEnd = new Dictionary<int, int>();
        var stack = new Stack<(int OpPc, int AfterHeaderPc, int ElsePc, int Params, int Results, bool IsLoop, bool IsIf)>();

        var r = new WasmBinaryReader(code);
        var ended = false;
        while (!r.EndOfStream)
        {
            var opPc = r.Position;
            var op = r.ReadByte();
            switch (op)
            {
                case 0x00: // unreachable
                case 0x01: // nop
                case 0x0F: // return
                case 0x1A: // drop
                case 0x1B: // select
                case 0xD1: // ref.is_null
                    break;

                case 0x02: // block
                case 0x03: // loop
                case 0x04: // if
                {
                    var (pCount, rCount) = ReadBlockArity(ref r);
                    if (++_blockCount > MaxModuleBlocks || stack.Count >= WasmLimitsConfig.DefaultMaxValueStackDepth)
                        throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM control structure limit exceeded.");
                    stack.Push((opPc, r.Position, -1, pCount, rCount, op == 0x03, op == 0x04));
                    break;
                }

                case 0x05: // else
                {
                    if (stack.Count == 0)
                        throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected else outside if block.");
                    var top = stack.Pop();
                    if (!top.IsIf || top.ElsePc >= 0)
                        throw new WasmTrapException(WasmTrapKind.ValidationError, "Malformed else block.");
                    top.ElsePc = opPc;
                    stack.Push(top);
                    break;
                }

                case 0x0B: // end
                {
                    if (stack.Count == 0)
                    {
                        if (!r.EndOfStream)
                            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected trailing bytecode after function end.");
                        ended = true;
                        break;
                    }
                    var top = stack.Pop();
                    blocks[top.OpPc] = new WasmBlockInfo(top.AfterHeaderPc, top.ElsePc, opPc, top.Params, top.Results, top.IsLoop, top.IsIf);
                    if (top.ElsePc >= 0)
                        elseToEnd[top.ElsePc] = opPc;
                    break;
                }

                case 0x0C: // br
                case 0x0D: // br_if
                case 0x10: // call
                case 0x20: // local.get
                case 0x21: // local.set
                case 0x22: // local.tee
                case 0x23: // global.get
                case 0x24: // global.set
                case 0x25: // table.get
                case 0x26: // table.set
                case 0xD2: // ref.func
                    _ = r.ReadU32Leb();
                    break;

                case 0x0E: // br_table
                {
                    var tableLen = r.ReadCount(4096, "branch target");
                    for (uint t = 0; t < tableLen; t++) _ = r.ReadU32Leb();
                    _ = r.ReadU32Leb(); // default target
                    break;
                }

                case 0x11: // call_indirect
                    _ = r.ReadU32Leb(); // typeidx
                    _ = r.ReadU32Leb(); // tableidx
                    break;

                case 0x1C: // select t*
                {
                    var tc = r.ReadCount(1, "select type");
                    for (uint t = 0; t < tc; t++) _ = r.ReadValType();
                    break;
                }

                case >= 0x28 and <= 0x3E: // memory load/store
                    _ = r.ReadU32Leb(); // align
                    _ = r.ReadU32Leb(); // offset
                    break;

                case 0x3F: // memory.size
                case 0x40: // memory.grow
                    _ = r.ReadByte(); // memidx (0x00)
                    break;

                case 0x41: // i32.const
                    _ = r.ReadS32Leb();
                    break;
                case 0x42: // i64.const
                    _ = r.ReadS64Leb();
                    break;
                case 0x43: // f32.const
                    _ = r.ReadF32Bits();
                    break;
                case 0x44: // f64.const
                    _ = r.ReadF64Bits();
                    break;

                case >= 0x45 and <= 0xC4: // comparisons, numeric, conversions, sign-ext
                    break;

                case 0xD0: // ref.null
                    _ = r.ReadValType();
                    break;

                case 0xFC: // post-MVP prefix (nontrapping-fptoint, bulk-memory, table ops)
                {
                    var sub = r.ReadU32Leb();
                    switch (sub)
                    {
                        case <= 7: // trunc_sat_*
                            break;
                        case 8: // memory.init
                            _ = r.ReadU32Leb(); // dataidx
                            _ = r.ReadByte();   // memidx
                            break;
                        case 9: // data.drop
                            _ = r.ReadU32Leb();
                            break;
                        case 10: // memory.copy
                            _ = r.ReadByte(); // dst memidx
                            _ = r.ReadByte(); // src memidx
                            break;
                        case 11: // memory.fill
                            _ = r.ReadByte(); // memidx
                            break;
                        case 12: // table.init
                            _ = r.ReadU32Leb(); // elemidx
                            _ = r.ReadU32Leb(); // tableidx
                            break;
                        case 13: // elem.drop
                            _ = r.ReadU32Leb();
                            break;
                        case 14: // table.copy
                            _ = r.ReadU32Leb(); // dst
                            _ = r.ReadU32Leb(); // src
                            break;
                        case 15: // table.grow
                        case 16: // table.size
                        case 17: // table.fill
                            _ = r.ReadU32Leb(); // tableidx
                            break;
                        default:
                            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported 0xFC sub-opcode {sub}.");
                    }
                    break;
                }

                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported WASM opcode 0x{op:X2} at pc {opPc}.");
            }
        }

        if (!ended || stack.Count != 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unclosed control-flow block in WASM function.");

        return (blocks, elseToEnd);
    }

    private (int Params, int Results) ReadBlockArity(ref WasmBinaryReader r)
    {
        var peek = r.PeekByte();
        if (peek == 0x40)
        {
            r.ReadByte();
            return (0, 0);
        }
        if (peek is 0x7F or 0x7E or 0x7D or 0x7C or 0x70 or 0x6F)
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
