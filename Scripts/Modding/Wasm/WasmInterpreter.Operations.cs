using System;
using System.Buffers.Binary;

namespace DealOrForce.Modding.Wasm;

internal sealed partial class WasmInterpreter
{
    private void ExecuteMemoryOp(byte op, byte[] code, ref int pc)
    {
        _ = ReadU32(code, ref pc); // alignment hint
        var offset = ReadU32(code, ref pc);
        if (op >= 0x36) Store(op, offset, Pop());
        else if (op <= 0x2B) Load(op, offset);
        else LoadExtended(op, offset);
    }

    private Span<byte> Access(uint offset, int width)
    {
        var memory = _instance.Memory;
        var index = MemAddr(Pop().AsU32(), offset, (uint)width, memory.Length);
        return memory.AsSpan(index, width);
    }

    private void Load(byte op, uint offset)
    {
        Push(op switch
        {
            0x28 => WasmValue.FromI32(BinaryPrimitives.ReadInt32LittleEndian(Access(offset, 4))),
            0x29 => WasmValue.FromI64(BinaryPrimitives.ReadInt64LittleEndian(Access(offset, 8))),
            0x2A => WasmValue.FromF32Bits(BinaryPrimitives.ReadInt32LittleEndian(Access(offset, 4))),
            0x2B => WasmValue.FromF64Bits(BinaryPrimitives.ReadInt64LittleEndian(Access(offset, 8))),
            _ => throw InvalidMemoryOp(op)
        });
    }

    private void LoadExtended(byte op, uint offset)
    {
        // The narrow reads differ only in extension and destination width.
        long value = op switch
        {
            0x2C or 0x30 => (sbyte)Access(offset, 1)[0],
            0x2D or 0x31 => Access(offset, 1)[0],
            0x2E or 0x32 => BinaryPrimitives.ReadInt16LittleEndian(Access(offset, 2)),
            0x2F or 0x33 => BinaryPrimitives.ReadUInt16LittleEndian(Access(offset, 2)),
            0x34 => BinaryPrimitives.ReadInt32LittleEndian(Access(offset, 4)),
            0x35 => BinaryPrimitives.ReadUInt32LittleEndian(Access(offset, 4)),
            _ => throw InvalidMemoryOp(op)
        };
        if (op <= 0x2F) PushI32((int)value);
        else PushI64(value);
    }

    private void Store(byte op, uint offset, WasmValue value)
    {
        // Stores copy low bits verbatim, including floating-point NaN payloads.
        // The value was on top of the stack, then the address consumed by Access.
        switch (op)
        {
            case 0x36 or 0x38:
                BinaryPrimitives.WriteInt32LittleEndian(Access(offset, 4), value.AsI32());
                break;
            case 0x37 or 0x39:
                BinaryPrimitives.WriteInt64LittleEndian(Access(offset, 8), value.AsI64());
                break;
            case 0x3A or 0x3C:
                Access(offset, 1)[0] = unchecked((byte)value.Bits);
                break;
            case 0x3B or 0x3D:
                BinaryPrimitives.WriteUInt16LittleEndian(Access(offset, 2), unchecked((ushort)value.Bits));
                break;
            case 0x3E:
                BinaryPrimitives.WriteUInt32LittleEndian(Access(offset, 4), value.AsU32());
                break;
            default: throw InvalidMemoryOp(op);
        }
    }

    private static WasmTrapException InvalidMemoryOp(byte op) =>
        new(WasmTrapKind.ValidationError, $"Unknown memory operation 0x{op:X2}.");

    private void ExecutePrefixFC(byte[] code, ref int pc)
    {
        var sub = ReadU32(code, ref pc);
        if (sub <= 7) SaturatingConversion(sub);
        else if (sub <= 11) BulkMemory(sub, code, ref pc);
        else BulkTable(sub, code, ref pc);
    }

    private void SaturatingConversion(uint sub)
    {
        switch (sub)
        {
            case 0: PushI32(WasmNumericOps.I32TruncSatF32S(Pop().AsF32())); break;
            case 1: Push(WasmValue.FromU32(WasmNumericOps.I32TruncSatF32U(Pop().AsF32()))); break;
            case 2: PushI32(WasmNumericOps.I32TruncSatF64S(Pop().AsF64())); break;
            case 3: Push(WasmValue.FromU32(WasmNumericOps.I32TruncSatF64U(Pop().AsF64()))); break;
            case 4: PushI64(WasmNumericOps.I64TruncSatF32S(Pop().AsF32())); break;
            case 5: Push(WasmValue.FromU64(WasmNumericOps.I64TruncSatF32U(Pop().AsF32()))); break;
            case 6: PushI64(WasmNumericOps.I64TruncSatF64S(Pop().AsF64())); break;
            case 7: Push(WasmValue.FromU64(WasmNumericOps.I64TruncSatF64U(Pop().AsF64()))); break;
        }
    }

    private void BulkMemory(uint sub, byte[] code, ref int pc)
    {
        switch (sub)
        {
            case 8: MemoryInit(code, ref pc); break;
            case 9:
                var index = ReadU32(code, ref pc);
                if (index < _instance.DataSegments.Length) _instance.DataSegments[index] = Array.Empty<byte>();
                break;
            case 10:
                pc += 2; // dst and src memory indices
                CopyRange(_instance.Memory, _instance.Memory, BlockOperation.Memory("memory.copy"));
                break;
            case 11:
                pc++; // memory index
                FillRange(_instance.Memory, Pop().AsU32(), (byte)Pop().AsI32(), BlockOperation.Memory("memory.fill"));
                break;
        }
    }

    private void MemoryInit(byte[] code, ref int pc)
    {
        var index = ReadU32(code, ref pc);
        pc++; // memory index
        if (index >= _instance.DataSegments.Length)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"memory.init invalid data segment {index}.");
        CopyRange(_instance.DataSegments[index], _instance.Memory, BlockOperation.Memory("memory.init"));
    }

    // Pages use bytes, tables use function indices. Both obey the same
    // range rules, but their trap categories and per-element fuel differ.
    private readonly record struct BlockOperation(string Name, WasmTrapKind Failure, uint ElementsPerFuel)
    {
        internal static BlockOperation Memory(string name) => new(name, WasmTrapKind.MemoryOutOfBounds, 64);
        internal static BlockOperation Table(string name) => new(name, WasmTrapKind.UndefinedElement, 16);

        internal void Check(uint start, uint length, int bound)
        {
            if ((ulong)start + length > (ulong)bound)
                throw new WasmTrapException(Failure, $"{Name} out of bounds.");
        }
    }

    private void CopyRange<T>(T[] source, T[] target, BlockOperation operation)
    {
        var length = Pop().AsU32();
        var from = Pop().AsU32();
        var to = Pop().AsU32();
        operation.Check(from, length, source.Length);
        operation.Check(to, length, target.Length);
        ConsumeFuel(length / operation.ElementsPerFuel);
        source.AsSpan((int)from, (int)length).CopyTo(target.AsSpan((int)to, (int)length));
    }

    private void FillRange<T>(T[] target, uint length, T value, BlockOperation operation)
    {
        var to = Pop().AsU32();
        operation.Check(to, length, target.Length);
        ConsumeFuel(length / operation.ElementsPerFuel);
        target.AsSpan((int)to, (int)length).Fill(value);
    }

    private void BulkTable(uint sub, byte[] code, ref int pc)
    {
        var tables = _instance.Tables;
        switch (sub)
        {
            case 12:
                var segment = _instance.ElemSegments[ReadU32(code, ref pc)];
                CopyRange(segment, tables[ReadU32(code, ref pc)], BlockOperation.Table("table.init"));
                break;
            case 13:
                var index = ReadU32(code, ref pc);
                if (index < _instance.ElemSegments.Length) _instance.ElemSegments[index] = Array.Empty<int>();
                break;
            case 14:
                var target = tables[ReadU32(code, ref pc)];
                CopyRange(tables[ReadU32(code, ref pc)], target, BlockOperation.Table("table.copy"));
                break;
            case 15: TableGrow((int)ReadU32(code, ref pc)); break;
            case 16: PushI32(tables[ReadU32(code, ref pc)].Length); break;
            case 17:
                var table = tables[ReadU32(code, ref pc)];
                FillRange(table, Pop().AsU32(), Pop().AsFuncRef(), BlockOperation.Table("table.fill"));
                break;
            default: throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported 0xFC sub-opcode {sub}.");
        }
    }

    private void TableGrow(int index)
    {
        var delta = Pop().AsI32();
        var initial = Pop().AsFuncRef();
        if (delta > 0 && delta <= _instance.Limits.MaxTableElements)
            ConsumeFuel((_instance.Tables[index].Length + delta) / 16);
        PushI32(_instance.GrowTable(index, initial, delta));
    }
}
