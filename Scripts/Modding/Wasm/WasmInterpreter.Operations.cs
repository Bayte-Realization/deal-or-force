using System;
using System.Buffers.Binary;

namespace DealOrForce.Modding.Wasm;

internal sealed partial class WasmInterpreter
{
    private void ExecuteMemoryOp(byte op, byte[] code, ref int pc)
    {
        _ = ReadU32(code, ref pc); // align
        var offset = ReadU32(code, ref pc);
        var mem = _instance.Memory;

        switch (op)
        {
            case 0x28: { var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); Push(WasmValue.FromI32(BinaryPrimitives.ReadInt32LittleEndian(mem.AsSpan(a, 4)))); break; }
            case 0x29: { var a = MemAddr(Pop().AsU32(), offset, 8, mem.Length); Push(WasmValue.FromI64(BinaryPrimitives.ReadInt64LittleEndian(mem.AsSpan(a, 8)))); break; }
            case 0x2A: { var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); Push(WasmValue.FromF32Bits(BinaryPrimitives.ReadInt32LittleEndian(mem.AsSpan(a, 4)))); break; }
            case 0x2B: { var a = MemAddr(Pop().AsU32(), offset, 8, mem.Length); Push(WasmValue.FromF64Bits(BinaryPrimitives.ReadInt64LittleEndian(mem.AsSpan(a, 8)))); break; }
            case 0x2C: { var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); Push(WasmValue.FromI32((sbyte)mem[a])); break; }
            case 0x2D: { var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); Push(WasmValue.FromI32(mem[a])); break; }
            case 0x2E: { var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); Push(WasmValue.FromI32(BinaryPrimitives.ReadInt16LittleEndian(mem.AsSpan(a, 2)))); break; }
            case 0x2F: { var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); Push(WasmValue.FromI32(BinaryPrimitives.ReadUInt16LittleEndian(mem.AsSpan(a, 2)))); break; }
            case 0x30: { var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); Push(WasmValue.FromI64((sbyte)mem[a])); break; }
            case 0x31: { var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); Push(WasmValue.FromI64(mem[a])); break; }
            case 0x32: { var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); Push(WasmValue.FromI64(BinaryPrimitives.ReadInt16LittleEndian(mem.AsSpan(a, 2)))); break; }
            case 0x33: { var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); Push(WasmValue.FromI64(BinaryPrimitives.ReadUInt16LittleEndian(mem.AsSpan(a, 2)))); break; }
            case 0x34: { var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); Push(WasmValue.FromI64(BinaryPrimitives.ReadInt32LittleEndian(mem.AsSpan(a, 4)))); break; }
            case 0x35: { var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); Push(WasmValue.FromI64(BinaryPrimitives.ReadUInt32LittleEndian(mem.AsSpan(a, 4)))); break; }

            case 0x36: { var v = Pop().AsI32(); var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(a, 4), v); break; }
            case 0x37: { var v = Pop().AsI64(); var a = MemAddr(Pop().AsU32(), offset, 8, mem.Length); BinaryPrimitives.WriteInt64LittleEndian(mem.AsSpan(a, 8), v); break; }
            case 0x38: { var v = Pop().AsF32Bits(); var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(a, 4), v); break; }
            case 0x39: { var v = Pop().AsF64Bits(); var a = MemAddr(Pop().AsU32(), offset, 8, mem.Length); BinaryPrimitives.WriteInt64LittleEndian(mem.AsSpan(a, 8), v); break; }
            case 0x3A: { var v = (byte)Pop().AsI32(); var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); mem[a] = v; break; }
            case 0x3B: { var v = (ushort)Pop().AsI32(); var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); BinaryPrimitives.WriteUInt16LittleEndian(mem.AsSpan(a, 2), v); break; }
            case 0x3C: { var v = (byte)Pop().AsI64(); var a = MemAddr(Pop().AsU32(), offset, 1, mem.Length); mem[a] = v; break; }
            case 0x3D: { var v = (ushort)Pop().AsI64(); var a = MemAddr(Pop().AsU32(), offset, 2, mem.Length); BinaryPrimitives.WriteUInt16LittleEndian(mem.AsSpan(a, 2), v); break; }
            case 0x3E: { var v = (uint)Pop().AsI64(); var a = MemAddr(Pop().AsU32(), offset, 4, mem.Length); BinaryPrimitives.WriteUInt32LittleEndian(mem.AsSpan(a, 4), v); break; }
        }
    }

    private void ExecuteNumericOp(byte op)
    {
        switch (op)
        {
            // i32 comparisons (0x45..0x4F)
            case 0x45: PushI32(Pop().AsI32() == 0 ? 1 : 0); break;
            case 0x46: { var b = Pop().AsI32(); PushI32(Pop().AsI32() == b ? 1 : 0); break; }
            case 0x47: { var b = Pop().AsI32(); PushI32(Pop().AsI32() != b ? 1 : 0); break; }
            case 0x48: { var b = Pop().AsI32(); PushI32(Pop().AsI32() < b ? 1 : 0); break; }
            case 0x49: { var b = Pop().AsU32(); PushI32(Pop().AsU32() < b ? 1 : 0); break; }
            case 0x4A: { var b = Pop().AsI32(); PushI32(Pop().AsI32() > b ? 1 : 0); break; }
            case 0x4B: { var b = Pop().AsU32(); PushI32(Pop().AsU32() > b ? 1 : 0); break; }
            case 0x4C: { var b = Pop().AsI32(); PushI32(Pop().AsI32() <= b ? 1 : 0); break; }
            case 0x4D: { var b = Pop().AsU32(); PushI32(Pop().AsU32() <= b ? 1 : 0); break; }
            case 0x4E: { var b = Pop().AsI32(); PushI32(Pop().AsI32() >= b ? 1 : 0); break; }
            case 0x4F: { var b = Pop().AsU32(); PushI32(Pop().AsU32() >= b ? 1 : 0); break; }

            // i64 comparisons (0x50..0x5A)
            case 0x50: PushI32(Pop().AsI64() == 0 ? 1 : 0); break;
            case 0x51: { var b = Pop().AsI64(); PushI32(Pop().AsI64() == b ? 1 : 0); break; }
            case 0x52: { var b = Pop().AsI64(); PushI32(Pop().AsI64() != b ? 1 : 0); break; }
            case 0x53: { var b = Pop().AsI64(); PushI32(Pop().AsI64() < b ? 1 : 0); break; }
            case 0x54: { var b = Pop().AsU64(); PushI32(Pop().AsU64() < b ? 1 : 0); break; }
            case 0x55: { var b = Pop().AsI64(); PushI32(Pop().AsI64() > b ? 1 : 0); break; }
            case 0x56: { var b = Pop().AsU64(); PushI32(Pop().AsU64() > b ? 1 : 0); break; }
            case 0x57: { var b = Pop().AsI64(); PushI32(Pop().AsI64() <= b ? 1 : 0); break; }
            case 0x58: { var b = Pop().AsU64(); PushI32(Pop().AsU64() <= b ? 1 : 0); break; }
            case 0x59: { var b = Pop().AsI64(); PushI32(Pop().AsI64() >= b ? 1 : 0); break; }
            case 0x5A: { var b = Pop().AsU64(); PushI32(Pop().AsU64() >= b ? 1 : 0); break; }

            // f32 comparisons (0x5B..0x60)
            case 0x5B: { var b = Pop().AsF32(); PushI32(Pop().AsF32() == b ? 1 : 0); break; }
            case 0x5C: { var b = Pop().AsF32(); PushI32(Pop().AsF32() != b ? 1 : 0); break; }
            case 0x5D: { var b = Pop().AsF32(); PushI32(Pop().AsF32() < b ? 1 : 0); break; }
            case 0x5E: { var b = Pop().AsF32(); PushI32(Pop().AsF32() > b ? 1 : 0); break; }
            case 0x5F: { var b = Pop().AsF32(); PushI32(Pop().AsF32() <= b ? 1 : 0); break; }
            case 0x60: { var b = Pop().AsF32(); PushI32(Pop().AsF32() >= b ? 1 : 0); break; }

            // f64 comparisons (0x61..0x66)
            case 0x61: { var b = Pop().AsF64(); PushI32(Pop().AsF64() == b ? 1 : 0); break; }
            case 0x62: { var b = Pop().AsF64(); PushI32(Pop().AsF64() != b ? 1 : 0); break; }
            case 0x63: { var b = Pop().AsF64(); PushI32(Pop().AsF64() < b ? 1 : 0); break; }
            case 0x64: { var b = Pop().AsF64(); PushI32(Pop().AsF64() > b ? 1 : 0); break; }
            case 0x65: { var b = Pop().AsF64(); PushI32(Pop().AsF64() <= b ? 1 : 0); break; }
            case 0x66: { var b = Pop().AsF64(); PushI32(Pop().AsF64() >= b ? 1 : 0); break; }

            // i32 arithmetic (0x67..0x78)
            case 0x67: PushI32(WasmNumericOps.I32Clz(Pop().AsU32())); break;
            case 0x68: PushI32(WasmNumericOps.I32Ctz(Pop().AsU32())); break;
            case 0x69: PushI32(WasmNumericOps.I32Popcnt(Pop().AsU32())); break;
            case 0x6A: { var b = Pop().AsI32(); PushI32(unchecked(Pop().AsI32() + b)); break; }
            case 0x6B: { var b = Pop().AsI32(); PushI32(unchecked(Pop().AsI32() - b)); break; }
            case 0x6C: { var b = Pop().AsI32(); PushI32(unchecked(Pop().AsI32() * b)); break; }
            case 0x6D: { var b = Pop().AsI32(); PushI32(WasmNumericOps.I32DivS(Pop().AsI32(), b)); break; }
            case 0x6E: { var b = Pop().AsU32(); Push(WasmValue.FromU32(WasmNumericOps.I32DivU(Pop().AsU32(), b))); break; }
            case 0x6F: { var b = Pop().AsI32(); PushI32(WasmNumericOps.I32RemS(Pop().AsI32(), b)); break; }
            case 0x70: { var b = Pop().AsU32(); Push(WasmValue.FromU32(WasmNumericOps.I32RemU(Pop().AsU32(), b))); break; }
            case 0x71: { var b = Pop().AsI32(); PushI32(Pop().AsI32() & b); break; }
            case 0x72: { var b = Pop().AsI32(); PushI32(Pop().AsI32() | b); break; }
            case 0x73: { var b = Pop().AsI32(); PushI32(Pop().AsI32() ^ b); break; }
            case 0x74: { var b = Pop().AsI32(); PushI32(Pop().AsI32() << (b & 31)); break; }
            case 0x75: { var b = Pop().AsI32(); PushI32(Pop().AsI32() >> (b & 31)); break; }
            case 0x76: { var b = Pop().AsI32(); Push(WasmValue.FromU32(Pop().AsU32() >> (b & 31))); break; }
            case 0x77: { var b = Pop().AsI32(); Push(WasmValue.FromU32(WasmNumericOps.I32Rotl(Pop().AsU32(), b))); break; }
            case 0x78: { var b = Pop().AsI32(); Push(WasmValue.FromU32(WasmNumericOps.I32Rotr(Pop().AsU32(), b))); break; }

            // i64 arithmetic (0x79..0x8A)
            case 0x79: PushI64(WasmNumericOps.I64Clz(Pop().AsU64())); break;
            case 0x7A: PushI64(WasmNumericOps.I64Ctz(Pop().AsU64())); break;
            case 0x7B: PushI64(WasmNumericOps.I64Popcnt(Pop().AsU64())); break;
            case 0x7C: { var b = Pop().AsI64(); PushI64(unchecked(Pop().AsI64() + b)); break; }
            case 0x7D: { var b = Pop().AsI64(); PushI64(unchecked(Pop().AsI64() - b)); break; }
            case 0x7E: { var b = Pop().AsI64(); PushI64(unchecked(Pop().AsI64() * b)); break; }
            case 0x7F: { var b = Pop().AsI64(); PushI64(WasmNumericOps.I64DivS(Pop().AsI64(), b)); break; }
            case 0x80: { var b = Pop().AsU64(); Push(WasmValue.FromU64(WasmNumericOps.I64DivU(Pop().AsU64(), b))); break; }
            case 0x81: { var b = Pop().AsI64(); PushI64(WasmNumericOps.I64RemS(Pop().AsI64(), b)); break; }
            case 0x82: { var b = Pop().AsU64(); Push(WasmValue.FromU64(WasmNumericOps.I64RemU(Pop().AsU64(), b))); break; }
            case 0x83: { var b = Pop().AsI64(); PushI64(Pop().AsI64() & b); break; }
            case 0x84: { var b = Pop().AsI64(); PushI64(Pop().AsI64() | b); break; }
            case 0x85: { var b = Pop().AsI64(); PushI64(Pop().AsI64() ^ b); break; }
            case 0x86: { var b = (int)Pop().AsI64(); PushI64(Pop().AsI64() << (b & 63)); break; }
            case 0x87: { var b = (int)Pop().AsI64(); PushI64(Pop().AsI64() >> (b & 63)); break; }
            case 0x88: { var b = (int)Pop().AsI64(); Push(WasmValue.FromU64(Pop().AsU64() >> (b & 63))); break; }
            case 0x89: { var b = (int)Pop().AsI64(); Push(WasmValue.FromU64(WasmNumericOps.I64Rotl(Pop().AsU64(), b))); break; }
            case 0x8A: { var b = (int)Pop().AsI64(); Push(WasmValue.FromU64(WasmNumericOps.I64Rotr(Pop().AsU64(), b))); break; }

            // f32 arithmetic (0x8B..0x98) — canonical NaN on arithmetic outputs
            case 0x8B: Push(WasmNumericOps.F32Abs(Pop())); break;
            case 0x8C: Push(WasmNumericOps.F32Neg(Pop())); break;
            case 0x8D: Push(WasmValue.FromF32Canonical(MathF.Ceiling(Pop().AsF32()))); break;
            case 0x8E: Push(WasmValue.FromF32Canonical(MathF.Floor(Pop().AsF32()))); break;
            case 0x8F: Push(WasmValue.FromF32Canonical(MathF.Truncate(Pop().AsF32()))); break;
            case 0x90: Push(WasmNumericOps.F32Nearest(Pop().AsF32())); break;
            case 0x91: Push(WasmValue.FromF32Canonical(MathF.Sqrt(Pop().AsF32()))); break;
            case 0x92: { var b = Pop().AsF32(); Push(WasmValue.FromF32Canonical(Pop().AsF32() + b)); break; }
            case 0x93: { var b = Pop().AsF32(); Push(WasmValue.FromF32Canonical(Pop().AsF32() - b)); break; }
            case 0x94: { var b = Pop().AsF32(); Push(WasmValue.FromF32Canonical(Pop().AsF32() * b)); break; }
            case 0x95: { var b = Pop().AsF32(); Push(WasmValue.FromF32Canonical(Pop().AsF32() / b)); break; }
            case 0x96: { var b = Pop().AsF32(); Push(WasmNumericOps.F32Min(Pop().AsF32(), b)); break; }
            case 0x97: { var b = Pop().AsF32(); Push(WasmNumericOps.F32Max(Pop().AsF32(), b)); break; }
            case 0x98: { var b = Pop(); Push(WasmNumericOps.F32Copysign(Pop(), b)); break; }

            // f64 arithmetic (0x99..0xA6) — canonical NaN on arithmetic outputs
            case 0x99: Push(WasmNumericOps.F64Abs(Pop())); break;
            case 0x9A: Push(WasmNumericOps.F64Neg(Pop())); break;
            case 0x9B: Push(WasmValue.FromF64Canonical(Math.Ceiling(Pop().AsF64()))); break;
            case 0x9C: Push(WasmValue.FromF64Canonical(Math.Floor(Pop().AsF64()))); break;
            case 0x9D: Push(WasmValue.FromF64Canonical(Math.Truncate(Pop().AsF64()))); break;
            case 0x9E: Push(WasmNumericOps.F64Nearest(Pop().AsF64())); break;
            case 0x9F: Push(WasmValue.FromF64Canonical(Math.Sqrt(Pop().AsF64()))); break;
            case 0xA0: { var b = Pop().AsF64(); Push(WasmValue.FromF64Canonical(Pop().AsF64() + b)); break; }
            case 0xA1: { var b = Pop().AsF64(); Push(WasmValue.FromF64Canonical(Pop().AsF64() - b)); break; }
            case 0xA2: { var b = Pop().AsF64(); Push(WasmValue.FromF64Canonical(Pop().AsF64() * b)); break; }
            case 0xA3: { var b = Pop().AsF64(); Push(WasmValue.FromF64Canonical(Pop().AsF64() / b)); break; }
            case 0xA4: { var b = Pop().AsF64(); Push(WasmNumericOps.F64Min(Pop().AsF64(), b)); break; }
            case 0xA5: { var b = Pop().AsF64(); Push(WasmNumericOps.F64Max(Pop().AsF64(), b)); break; }
            case 0xA6: { var b = Pop(); Push(WasmNumericOps.F64Copysign(Pop(), b)); break; }

            // Conversions (0xA7..0xBF)
            case 0xA7: PushI32(unchecked((int)Pop().AsI64())); break;
            case 0xA8: PushI32(WasmNumericOps.I32TruncF32S(Pop().AsF32())); break;
            case 0xA9: Push(WasmValue.FromU32(WasmNumericOps.I32TruncF32U(Pop().AsF32()))); break;
            case 0xAA: PushI32(WasmNumericOps.I32TruncF64S(Pop().AsF64())); break;
            case 0xAB: Push(WasmValue.FromU32(WasmNumericOps.I32TruncF64U(Pop().AsF64()))); break;
            case 0xAC: PushI64(Pop().AsI32()); break;
            case 0xAD: Push(WasmValue.FromU64(Pop().AsU32())); break;
            case 0xAE: PushI64(WasmNumericOps.I64TruncF32S(Pop().AsF32())); break;
            case 0xAF: Push(WasmValue.FromU64(WasmNumericOps.I64TruncF32U(Pop().AsF32()))); break;
            case 0xB0: PushI64(WasmNumericOps.I64TruncF64S(Pop().AsF64())); break;
            case 0xB1: Push(WasmValue.FromU64(WasmNumericOps.I64TruncF64U(Pop().AsF64()))); break;
            case 0xB2: Push(WasmValue.FromF32(Pop().AsI32())); break;
            case 0xB3: Push(WasmValue.FromF32(Pop().AsU32())); break;
            case 0xB4: Push(WasmValue.FromF32(Pop().AsI64())); break;
            case 0xB5: Push(WasmValue.FromF32(Pop().AsU64())); break;
            case 0xB6: Push(WasmValue.FromF32Canonical((float)Pop().AsF64())); break;
            case 0xB7: Push(WasmValue.FromF64(Pop().AsI32())); break;
            case 0xB8: Push(WasmValue.FromF64(Pop().AsU32())); break;
            case 0xB9: Push(WasmValue.FromF64(Pop().AsI64())); break;
            case 0xBA: Push(WasmValue.FromF64(Pop().AsU64())); break;
            case 0xBB: Push(WasmValue.FromF64Canonical(Pop().AsF32())); break;
            case 0xBC: PushI32(Pop().AsF32Bits()); break;
            case 0xBD: PushI64(Pop().AsF64Bits()); break;
            case 0xBE: Push(WasmValue.FromF32Bits(Pop().AsI32())); break;
            case 0xBF: Push(WasmValue.FromF64Bits(Pop().AsI64())); break;

            // Post-MVP sign-extension operators (0xC0..0xC4)
            case 0xC0: PushI32(WasmNumericOps.I32Extend8S(Pop().AsI32())); break;
            case 0xC1: PushI32(WasmNumericOps.I32Extend16S(Pop().AsI32())); break;
            case 0xC2: PushI64(WasmNumericOps.I64Extend8S(Pop().AsI64())); break;
            case 0xC3: PushI64(WasmNumericOps.I64Extend16S(Pop().AsI64())); break;
            case 0xC4: PushI64(WasmNumericOps.I64Extend32S(Pop().AsI64())); break;
        }
    }

    private void ExecutePrefixFC(byte[] code, ref int pc)
    {
        var sub = ReadU32(code, ref pc);
        switch (sub)
        {
            // Non-trapping saturating float-to-int truncations (0xFC 0..7)
            case 0: PushI32(WasmNumericOps.I32TruncSatF32S(Pop().AsF32())); break;
            case 1: Push(WasmValue.FromU32(WasmNumericOps.I32TruncSatF32U(Pop().AsF32()))); break;
            case 2: PushI32(WasmNumericOps.I32TruncSatF64S(Pop().AsF64())); break;
            case 3: Push(WasmValue.FromU32(WasmNumericOps.I32TruncSatF64U(Pop().AsF64()))); break;
            case 4: PushI64(WasmNumericOps.I64TruncSatF32S(Pop().AsF32())); break;
            case 5: Push(WasmValue.FromU64(WasmNumericOps.I64TruncSatF32U(Pop().AsF32()))); break;
            case 6: PushI64(WasmNumericOps.I64TruncSatF64S(Pop().AsF64())); break;
            case 7: Push(WasmValue.FromU64(WasmNumericOps.I64TruncSatF64U(Pop().AsF64()))); break;

            // Bulk-memory ops (0xFC 8..11)
            case 8: // memory.init
            {
                var dataIdx = (int)ReadU32(code, ref pc);
                pc++; // memidx
                var len = Pop().AsU32();
                var src = Pop().AsU32();
                var dst = Pop().AsU32();
                if (dataIdx < 0 || dataIdx >= _instance.DataSegments.Length)
                    throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"memory.init invalid data segment {dataIdx}.");
                var seg = _instance.DataSegments[dataIdx];
                var mem = _instance.Memory;
                if ((ulong)src + len > (ulong)seg.Length || (ulong)dst + len > (ulong)mem.Length)
                    throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "memory.init out of bounds.");
                ConsumeFuel(len / 64);
                if (len > 0) Buffer.BlockCopy(seg, (int)src, mem, (int)dst, (int)len);
                break;
            }

            case 9: // data.drop
            {
                var dataIdx = (int)ReadU32(code, ref pc);
                if (dataIdx >= 0 && dataIdx < _instance.DataSegments.Length)
                    _instance.DataSegments[dataIdx] = Array.Empty<byte>();
                break;
            }

            case 10: // memory.copy
            {
                pc += 2; // dst memidx, src memidx
                var len = Pop().AsU32();
                var src = Pop().AsU32();
                var dst = Pop().AsU32();
                var mem = _instance.Memory;
                if ((ulong)src + len > (ulong)mem.Length || (ulong)dst + len > (ulong)mem.Length)
                    throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "memory.copy out of bounds.");
                ConsumeFuel(len / 64);
                if (len > 0) mem.AsSpan((int)src, (int)len).CopyTo(mem.AsSpan((int)dst, (int)len));
                break;
            }

            case 11: // memory.fill
            {
                pc++; // memidx
                var len = Pop().AsU32();
                var val = (byte)Pop().AsI32();
                var dst = Pop().AsU32();
                var mem = _instance.Memory;
                if ((ulong)dst + len > (ulong)mem.Length)
                    throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "memory.fill out of bounds.");
                ConsumeFuel(len / 64);
                if (len > 0) mem.AsSpan((int)dst, (int)len).Fill(val);
                break;
            }

            // Bulk table ops (0xFC 12..17)
            case 12: // table.init
            {
                var elemIdx = (int)ReadU32(code, ref pc);
                var tableIdx = (int)ReadU32(code, ref pc);
                var len = Pop().AsU32();
                var src = Pop().AsU32();
                var dst = Pop().AsU32();
                var seg = _instance.ElemSegments[elemIdx];
                var tbl = _instance.Tables[tableIdx];
                if ((ulong)src + len > (ulong)seg.Length || (ulong)dst + len > (ulong)tbl.Length)
                    throw new WasmTrapException(WasmTrapKind.UndefinedElement, "table.init out of bounds.");
                ConsumeFuel(len / 16);
                if (len > 0) Array.Copy(seg, (int)src, tbl, (int)dst, (int)len);
                break;
            }

            case 13: // elem.drop
            {
                var elemIdx = (int)ReadU32(code, ref pc);
                if (elemIdx >= 0 && elemIdx < _instance.ElemSegments.Length)
                    _instance.ElemSegments[elemIdx] = Array.Empty<int>();
                break;
            }

            case 14: // table.copy
            {
                var dstTable = (int)ReadU32(code, ref pc);
                var srcTable = (int)ReadU32(code, ref pc);
                var len = Pop().AsU32();
                var src = Pop().AsU32();
                var dst = Pop().AsU32();
                var sArr = _instance.Tables[srcTable];
                var dArr = _instance.Tables[dstTable];
                if ((ulong)src + len > (ulong)sArr.Length || (ulong)dst + len > (ulong)dArr.Length)
                    throw new WasmTrapException(WasmTrapKind.UndefinedElement, "table.copy out of bounds.");
                ConsumeFuel(len / 16);
                if (len > 0) Array.Copy(sArr, (int)src, dArr, (int)dst, (int)len);
                break;
            }

            case 15: // table.grow
            {
                var tIdx = (int)ReadU32(code, ref pc);
                var delta = Pop().AsI32();
                var initVal = Pop().AsFuncRef();
                if (delta > 0 && delta <= _instance.Limits.MaxTableElements)
                    ConsumeFuel((_instance.Tables[tIdx].Length + delta) / 16);
                PushI32(_instance.GrowTable(tIdx, initVal, delta));
                break;
            }

            case 16: // table.size
            {
                var tIdx = (int)ReadU32(code, ref pc);
                PushI32(_instance.Tables[tIdx].Length);
                break;
            }

            case 17: // table.fill
            {
                var tIdx = (int)ReadU32(code, ref pc);
                var len = Pop().AsU32();
                var val = Pop().AsFuncRef();
                var dst = Pop().AsU32();
                var tbl = _instance.Tables[tIdx];
                if ((ulong)dst + len > (ulong)tbl.Length)
                    throw new WasmTrapException(WasmTrapKind.UndefinedElement, "table.fill out of bounds.");
                ConsumeFuel(len / 16);
                for (uint i = 0; i < len; i++) tbl[dst + i] = val;
                break;
            }

            default:
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported 0xFC sub-opcode {sub}.");
        }
    }
}
