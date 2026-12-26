using System;
using System.Numerics;

namespace DealOrForce.Modding.Wasm;

internal sealed partial class WasmInterpreter
{
    // Dispatch by the binary format's contiguous operation families. The
    // main loop charges exactly once per instruction before entering here.
    private void ExecuteNumericOp(byte op)
    {
        if (op <= 0x66) Compare(op);
        else if (op <= 0x8A) Integer(op);
        else if (op <= 0xA6) FloatingPoint(op);
        else ConvertValue(op);
    }

    private static WasmTrapException InvalidNumeric(byte op) =>
        new(WasmTrapKind.ValidationError, $"Unknown numeric operation 0x{op:X2}.");

    private void Compare(byte op)
    {
        var right = Pop();
        if (op == 0x45) { PushI32(right.AsI32() == 0 ? 1 : 0); return; }
        if (op == 0x50) { PushI32(right.AsI64() == 0 ? 1 : 0); return; }
        PushI32(ComparePair(op, Pop(), right) ? 1 : 0);
    }

    private static bool ComparePair(byte op, WasmValue a, WasmValue b) => op switch
    {
        <= 0x4F => CompareI32(op, a, b),
        <= 0x5A => CompareI64(op, a, b),
        <= 0x60 => Ordered(op, a.AsF32(), b.AsF32()),
        _ => Ordered(op, a.AsF64(), b.AsF64())
    };

    private static bool CompareI32(byte op, WasmValue a, WasmValue b) => op switch
    {
        0x48 => a.AsI32() < b.AsI32(),
        0x4A => a.AsI32() > b.AsI32(),
        0x4C => a.AsI32() <= b.AsI32(),
        0x4E => a.AsI32() >= b.AsI32(),
        _ => Ordered(op, a.AsU32(), b.AsU32())
    };

    private static bool CompareI64(byte op, WasmValue a, WasmValue b) => op switch
    {
        0x53 => a.AsI64() < b.AsI64(),
        0x55 => a.AsI64() > b.AsI64(),
        0x57 => a.AsI64() <= b.AsI64(),
        0x59 => a.AsI64() >= b.AsI64(),
        _ => Ordered(op, a.AsU64(), b.AsU64())
    };

    // Use operators directly, preserving unordered IEEE comparisons.
    private static bool Ordered<T>(byte op, T a, T b) where T : IComparisonOperators<T, T, bool> => op switch
    {
        0x46 or 0x51 or 0x5B or 0x61 => a == b,
        0x47 or 0x52 or 0x5C or 0x62 => a != b,
        0x49 or 0x54 or 0x5D or 0x63 => a < b,
        0x4B or 0x56 or 0x5E or 0x64 => a > b,
        0x4D or 0x58 or 0x5F or 0x65 => a <= b,
        0x4F or 0x5A or 0x60 or 0x66 => a >= b,
        _ => throw InvalidNumeric(op)
    };

    // i32 and i64 use exactly the same order within their opcode families.
    private enum IntegerOp : byte
    {
        LeadingZeros, TrailingZeros, Population, Add, Subtract, Multiply,
        DivSigned, DivUnsigned, RemSigned, RemUnsigned, And, Or, Xor,
        ShiftLeft, ShiftRight, LogicalShiftRight, RotateLeft, RotateRight
    }

    private void Integer(byte op)
    {
        var wide = op >= 0x79;
        var kind = (IntegerOp)(op - (wide ? 0x79 : 0x67));
        var right = Pop();
        if ((byte)kind <= (byte)IntegerOp.Population)
        {
            if (wide) PushI64(Count(kind, right.AsI64()));
            else PushI32(Count(kind, right.AsI32()));
            return;
        }
        var left = Pop();
        if (kind is IntegerOp.DivSigned or IntegerOp.DivUnsigned or IntegerOp.RemSigned or IntegerOp.RemUnsigned)
            Divide(op, left, right);
        else if (wide) PushI64(BinaryInteger(kind, left.AsI64(), right.AsI64()));
        else PushI32(BinaryInteger(kind, left.AsI32(), right.AsI32()));
    }

    private static T Count<T>(IntegerOp kind, T input) where T : IBinaryInteger<T> => kind switch
    {
        IntegerOp.LeadingZeros => T.LeadingZeroCount(input),
        IntegerOp.TrailingZeros => T.TrailingZeroCount(input),
        _ => T.PopCount(input)
    };

    private static T BinaryInteger<T>(IntegerOp kind, T a, T b) where T : IBinaryInteger<T> => kind switch
    {
        IntegerOp.Add => unchecked(a + b),
        IntegerOp.Subtract => unchecked(a - b),
        IntegerOp.Multiply => unchecked(a * b),
        IntegerOp.And => a & b,
        IntegerOp.Or => a | b,
        IntegerOp.Xor => a ^ b,
        _ => Shift(kind, a, int.CreateTruncating(b))
    };

    private static T Shift<T>(IntegerOp kind, T a, int count) where T : IBinaryInteger<T> => kind switch
    {
        IntegerOp.ShiftLeft => a << count,
        IntegerOp.ShiftRight => a >> count,
        IntegerOp.LogicalShiftRight => a >>> count,
        IntegerOp.RotateLeft => T.RotateLeft(a, count),
        IntegerOp.RotateRight => T.RotateRight(a, count),
        _ => throw InvalidNumeric((byte)kind)
    };

    // Signed overflow and division by zero have WASM-specific trap semantics.
    private void Divide(byte op, WasmValue a, WasmValue b)
    {
        switch (op)
        {
            case 0x6D: PushI32(WasmNumericOps.I32DivS(a.AsI32(), b.AsI32())); break;
            case 0x6E: Push(WasmValue.FromU32(WasmNumericOps.I32DivU(a.AsU32(), b.AsU32()))); break;
            case 0x6F: PushI32(WasmNumericOps.I32RemS(a.AsI32(), b.AsI32())); break;
            case 0x70: Push(WasmValue.FromU32(WasmNumericOps.I32RemU(a.AsU32(), b.AsU32()))); break;
            case 0x7F: PushI64(WasmNumericOps.I64DivS(a.AsI64(), b.AsI64())); break;
            case 0x80: Push(WasmValue.FromU64(WasmNumericOps.I64DivU(a.AsU64(), b.AsU64()))); break;
            case 0x81: PushI64(WasmNumericOps.I64RemS(a.AsI64(), b.AsI64())); break;
            case 0x82: Push(WasmValue.FromU64(WasmNumericOps.I64RemU(a.AsU64(), b.AsU64()))); break;
        }
    }

    private enum FloatOp : byte
    {
        Abs, Negate, Ceiling, Floor, Truncate, Nearest, Sqrt,
        Add, Subtract, Multiply, Divide, Min, Max, CopySign
    }

    private void FloatingPoint(byte op)
    {
        var wide = op >= 0x99;
        var kind = (FloatOp)(op - (wide ? 0x99 : 0x8B));
        var right = Pop();
        if ((byte)kind <= (byte)FloatOp.Sqrt) Push(UnaryFloat(kind, right, wide));
        else Push(BinaryFloat(kind, Pop(), right, wide));
    }

    private static WasmValue UnaryFloat(FloatOp kind, WasmValue input, bool wide) => kind switch
    {
        FloatOp.Abs => wide ? WasmNumericOps.F64Abs(input) : WasmNumericOps.F32Abs(input),
        FloatOp.Negate => wide ? WasmNumericOps.F64Neg(input) : WasmNumericOps.F32Neg(input),
        FloatOp.Nearest => wide ? WasmNumericOps.F64Nearest(input.AsF64()) : WasmNumericOps.F32Nearest(input.AsF32()),
        _ => wide ? WasmValue.FromF64Canonical(RoundOrRoot(kind, input.AsF64())) :
            WasmValue.FromF32Canonical(RoundOrRoot(kind, input.AsF32()))
    };

    private static T RoundOrRoot<T>(FloatOp kind, T value) where T : IFloatingPointIeee754<T> => kind switch
    {
        FloatOp.Ceiling => T.Ceiling(value),
        FloatOp.Floor => T.Floor(value),
        FloatOp.Truncate => T.Truncate(value),
        FloatOp.Sqrt => T.Sqrt(value),
        _ => throw InvalidNumeric((byte)kind)
    };

    private static WasmValue BinaryFloat(FloatOp kind, WasmValue a, WasmValue b, bool wide) => kind switch
    {
        FloatOp.Min => wide ? WasmNumericOps.F64Min(a.AsF64(), b.AsF64()) : WasmNumericOps.F32Min(a.AsF32(), b.AsF32()),
        FloatOp.Max => wide ? WasmNumericOps.F64Max(a.AsF64(), b.AsF64()) : WasmNumericOps.F32Max(a.AsF32(), b.AsF32()),
        FloatOp.CopySign => wide ? WasmNumericOps.F64Copysign(a, b) : WasmNumericOps.F32Copysign(a, b),
        _ => wide ? WasmValue.FromF64Canonical(Calculate(kind, a.AsF64(), b.AsF64())) :
            WasmValue.FromF32Canonical(Calculate(kind, a.AsF32(), b.AsF32()))
    };

    private static T Calculate<T>(FloatOp kind, T a, T b) where T : IFloatingPointIeee754<T> => kind switch
    {
        FloatOp.Add => a + b,
        FloatOp.Subtract => a - b,
        FloatOp.Multiply => a * b,
        FloatOp.Divide => a / b,
        _ => throw InvalidNumeric((byte)kind)
    };

    private void ConvertValue(byte op)
    {
        switch (op)
        {
            case <= 0xAB: ToInteger32(op); break;
            case <= 0xB1: ToInteger64(op); break;
            case <= 0xB6: ToFloat32(op); break;
            case <= 0xBB: ToFloat64(op); break;
            case <= 0xBF: Reinterpret(op); break;
            case <= 0xC4: SignExtend(op); break;
            default: throw InvalidNumeric(op);
        }
    }

    private void ToInteger32(byte op)
    {
        switch (op)
        {
            case 0xA7: PushI32(unchecked((int)Pop().AsI64())); break;
            case 0xA8: PushI32(WasmNumericOps.I32TruncF32S(Pop().AsF32())); break;
            case 0xA9: Push(WasmValue.FromU32(WasmNumericOps.I32TruncF32U(Pop().AsF32()))); break;
            case 0xAA: PushI32(WasmNumericOps.I32TruncF64S(Pop().AsF64())); break;
            case 0xAB: Push(WasmValue.FromU32(WasmNumericOps.I32TruncF64U(Pop().AsF64()))); break;
        }
    }

    private void ToInteger64(byte op)
    {
        switch (op)
        {
            case 0xAC: PushI64(Pop().AsI32()); break;
            case 0xAD: Push(WasmValue.FromU64(Pop().AsU32())); break;
            case 0xAE: PushI64(WasmNumericOps.I64TruncF32S(Pop().AsF32())); break;
            case 0xAF: Push(WasmValue.FromU64(WasmNumericOps.I64TruncF32U(Pop().AsF32()))); break;
            case 0xB0: PushI64(WasmNumericOps.I64TruncF64S(Pop().AsF64())); break;
            case 0xB1: Push(WasmValue.FromU64(WasmNumericOps.I64TruncF64U(Pop().AsF64()))); break;
        }
    }

    private void ToFloat32(byte op)
    {
        switch (op)
        {
            case 0xB2: Push(WasmValue.FromF32(Pop().AsI32())); break;
            case 0xB3: Push(WasmValue.FromF32(Pop().AsU32())); break;
            case 0xB4: Push(WasmValue.FromF32(Pop().AsI64())); break;
            case 0xB5: Push(WasmValue.FromF32(Pop().AsU64())); break;
            case 0xB6: Push(WasmValue.FromF32Canonical((float)Pop().AsF64())); break;
        }
    }

    private void ToFloat64(byte op)
    {
        switch (op)
        {
            case 0xB7: Push(WasmValue.FromF64(Pop().AsI32())); break;
            case 0xB8: Push(WasmValue.FromF64(Pop().AsU32())); break;
            case 0xB9: Push(WasmValue.FromF64(Pop().AsI64())); break;
            case 0xBA: Push(WasmValue.FromF64(Pop().AsU64())); break;
            case 0xBB: Push(WasmValue.FromF64Canonical(Pop().AsF32())); break;
        }
    }

    private void Reinterpret(byte op)
    {
        switch (op)
        {
            case 0xBC: PushI32(Pop().AsF32Bits()); break;
            case 0xBD: PushI64(Pop().AsF64Bits()); break;
            case 0xBE: Push(WasmValue.FromF32Bits(Pop().AsI32())); break;
            case 0xBF: Push(WasmValue.FromF64Bits(Pop().AsI64())); break;
        }
    }

    private void SignExtend(byte op)
    {
        switch (op)
        {
            case 0xC0: PushI32(WasmNumericOps.I32Extend8S(Pop().AsI32())); break;
            case 0xC1: PushI32(WasmNumericOps.I32Extend16S(Pop().AsI32())); break;
            case 0xC2: PushI64(WasmNumericOps.I64Extend8S(Pop().AsI64())); break;
            case 0xC3: PushI64(WasmNumericOps.I64Extend16S(Pop().AsI64())); break;
            case 0xC4: PushI64(WasmNumericOps.I64Extend32S(Pop().AsI64())); break;
        }
    }
}
