using System;
using System.Numerics;

namespace DealOrForce.Modding.Wasm;

/// <summary>
/// Deterministic numeric, conversion, sign-extension, and saturating float-to-int operations
/// for the WASM 1.0 + post-MVP interpreter.
/// </summary>
internal static class WasmNumericOps
{
    public static int I32DivS(int a, int b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i32.div_s divide by zero.");
        if (a == int.MinValue && b == -1) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i32.div_s overflow.");
        return a / b;
    }

    public static uint I32DivU(uint a, uint b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i32.div_u divide by zero.");
        return a / b;
    }

    public static int I32RemS(int a, int b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i32.rem_s divide by zero.");
        if (a == int.MinValue && b == -1) return 0;
        return a % b;
    }

    public static uint I32RemU(uint a, uint b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i32.rem_u divide by zero.");
        return a % b;
    }

    public static long I64DivS(long a, long b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i64.div_s divide by zero.");
        if (a == long.MinValue && b == -1) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i64.div_s overflow.");
        return a / b;
    }

    public static ulong I64DivU(ulong a, ulong b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i64.div_u divide by zero.");
        return a / b;
    }

    public static long I64RemS(long a, long b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i64.rem_s divide by zero.");
        if (a == long.MinValue && b == -1) return 0;
        return a % b;
    }

    public static ulong I64RemU(ulong a, ulong b)
    {
        if (b == 0) throw new WasmTrapException(WasmTrapKind.IntegerDivideByZero, "i64.rem_u divide by zero.");
        return a % b;
    }

    public static int I32Clz(uint v) => BitOperations.LeadingZeroCount(v);
    public static int I32Ctz(uint v) => BitOperations.TrailingZeroCount(v);
    public static int I32Popcnt(uint v) => BitOperations.PopCount(v);
    public static uint I32Rotl(uint v, int k) => BitOperations.RotateLeft(v, k & 31);
    public static uint I32Rotr(uint v, int k) => BitOperations.RotateRight(v, k & 31);

    public static long I64Clz(ulong v) => BitOperations.LeadingZeroCount(v);
    public static long I64Ctz(ulong v) => BitOperations.TrailingZeroCount(v);
    public static long I64Popcnt(ulong v) => BitOperations.PopCount(v);
    public static ulong I64Rotl(ulong v, int k) => BitOperations.RotateLeft(v, k & 63);
    public static ulong I64Rotr(ulong v, int k) => BitOperations.RotateRight(v, k & 63);

    // Pure bit operations per WASM spec (preserve NaN payloads, never canonicalize).
    public static WasmValue F32Abs(WasmValue v) => WasmValue.FromF32Bits(v.AsF32Bits() & 0x7FFF_FFFF);
    public static WasmValue F32Neg(WasmValue v) => WasmValue.FromF32Bits(v.AsF32Bits() ^ unchecked((int)0x8000_0000));
    public static WasmValue F32Copysign(WasmValue a, WasmValue b) =>
        WasmValue.FromF32Bits((a.AsF32Bits() & 0x7FFF_FFFF) | (b.AsF32Bits() & unchecked((int)0x8000_0000)));

    public static WasmValue F64Abs(WasmValue v) => WasmValue.FromF64Bits(v.AsF64Bits() & 0x7FFF_FFFF_FFFF_FFFFL);
    public static WasmValue F64Neg(WasmValue v) => WasmValue.FromF64Bits(v.AsF64Bits() ^ unchecked((long)0x8000_0000_0000_0000UL));
    public static WasmValue F64Copysign(WasmValue a, WasmValue b) =>
        WasmValue.FromF64Bits((a.AsF64Bits() & 0x7FFF_FFFF_FFFF_FFFFL) | (b.AsF64Bits() & unchecked((long)0x8000_0000_0000_0000UL)));

    public static WasmValue F32Min(float a, float b)
    {
        if (float.IsNaN(a) || float.IsNaN(b)) return WasmValue.FromF32Bits(WasmValue.CanonicalF32NaNBits);
        if (a == 0f && b == 0f)
            return BitConverter.SingleToInt32Bits(a) < 0 || BitConverter.SingleToInt32Bits(b) < 0
                ? WasmValue.FromF32(-0f)
                : WasmValue.FromF32(0f);
        return WasmValue.FromF32(a < b ? a : b);
    }

    public static WasmValue F32Max(float a, float b)
    {
        if (float.IsNaN(a) || float.IsNaN(b)) return WasmValue.FromF32Bits(WasmValue.CanonicalF32NaNBits);
        if (a == 0f && b == 0f)
            return BitConverter.SingleToInt32Bits(a) >= 0 || BitConverter.SingleToInt32Bits(b) >= 0
                ? WasmValue.FromF32(0f)
                : WasmValue.FromF32(-0f);
        return WasmValue.FromF32(a > b ? a : b);
    }

    public static WasmValue F64Min(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) return WasmValue.FromF64Bits(WasmValue.CanonicalF64NaNBits);
        if (a == 0d && b == 0d)
            return BitConverter.DoubleToInt64Bits(a) < 0 || BitConverter.DoubleToInt64Bits(b) < 0
                ? WasmValue.FromF64(-0d)
                : WasmValue.FromF64(0d);
        return WasmValue.FromF64(a < b ? a : b);
    }

    public static WasmValue F64Max(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) return WasmValue.FromF64Bits(WasmValue.CanonicalF64NaNBits);
        if (a == 0d && b == 0d)
            return BitConverter.DoubleToInt64Bits(a) >= 0 || BitConverter.DoubleToInt64Bits(b) >= 0
                ? WasmValue.FromF64(0d)
                : WasmValue.FromF64(-0d);
        return WasmValue.FromF64(a > b ? a : b);
    }

    public static WasmValue F32Nearest(float v) =>
        float.IsNaN(v) ? WasmValue.FromF32Bits(WasmValue.CanonicalF32NaNBits) : WasmValue.FromF32(MathF.Round(v, MidpointRounding.ToEven));

    public static WasmValue F64Nearest(double v) =>
        double.IsNaN(v) ? WasmValue.FromF64Bits(WasmValue.CanonicalF64NaNBits) : WasmValue.FromF64(Math.Round(v, MidpointRounding.ToEven));

    // Trapping float-to-int conversions (0xA8..0xB1)
    public static int I32TruncF32S(float v)
    {
        if (float.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i32.trunc_f32_s NaN.");
        if (v < -2147483648.0f || v >= 2147483648.0f) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i32.trunc_f32_s overflow.");
        return (int)MathF.Truncate(v);
    }

    public static uint I32TruncF32U(float v)
    {
        if (float.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i32.trunc_f32_u NaN.");
        if (v <= -1.0f || v >= 4294967296.0f) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i32.trunc_f32_u overflow.");
        return (uint)MathF.Truncate(v);
    }

    public static int I32TruncF64S(double v)
    {
        if (double.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i32.trunc_f64_s NaN.");
        if (v <= -2147483649.0 || v >= 2147483648.0) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i32.trunc_f64_s overflow.");
        return (int)Math.Truncate(v);
    }

    public static uint I32TruncF64U(double v)
    {
        if (double.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i32.trunc_f64_u NaN.");
        if (v <= -1.0 || v >= 4294967296.0) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i32.trunc_f64_u overflow.");
        return (uint)Math.Truncate(v);
    }

    public static long I64TruncF32S(float v)
    {
        if (float.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i64.trunc_f32_s NaN.");
        if (v < -9223372036854775808.0f || v >= 9223372036854775808.0f) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i64.trunc_f32_s overflow.");
        return (long)MathF.Truncate(v);
    }

    public static ulong I64TruncF32U(float v)
    {
        if (float.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i64.trunc_f32_u NaN.");
        if (v <= -1.0f || v >= 18446744073709551616.0f) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i64.trunc_f32_u overflow.");
        return (ulong)MathF.Truncate(v);
    }

    public static long I64TruncF64S(double v)
    {
        if (double.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i64.trunc_f64_s NaN.");
        if (v < -9223372036854775808.0 || v >= 9223372036854775808.0) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i64.trunc_f64_s overflow.");
        return (long)Math.Truncate(v);
    }

    public static ulong I64TruncF64U(double v)
    {
        if (double.IsNaN(v)) throw new WasmTrapException(WasmTrapKind.InvalidConversionToInteger, "i64.trunc_f64_u NaN.");
        if (v <= -1.0 || v >= 18446744073709551616.0) throw new WasmTrapException(WasmTrapKind.IntegerOverflow, "i64.trunc_f64_u overflow.");
        return (ulong)Math.Truncate(v);
    }

    // Post-MVP non-trapping saturating float-to-int conversions (0xFC 0..7)
    public static int I32TruncSatF32S(float v)
    {
        if (float.IsNaN(v)) return 0;
        if (v <= -2147483648.0f) return int.MinValue;
        if (v >= 2147483648.0f) return int.MaxValue;
        return (int)MathF.Truncate(v);
    }

    public static uint I32TruncSatF32U(float v)
    {
        if (float.IsNaN(v) || v <= 0.0f) return 0;
        if (v >= 4294967296.0f) return uint.MaxValue;
        return (uint)MathF.Truncate(v);
    }

    public static int I32TruncSatF64S(double v)
    {
        if (double.IsNaN(v)) return 0;
        if (v <= -2147483648.0) return int.MinValue;
        if (v >= 2147483648.0) return int.MaxValue;
        return (int)Math.Truncate(v);
    }

    public static uint I32TruncSatF64U(double v)
    {
        if (double.IsNaN(v) || v <= 0.0) return 0;
        if (v >= 4294967296.0) return uint.MaxValue;
        return (uint)Math.Truncate(v);
    }

    public static long I64TruncSatF32S(float v)
    {
        if (float.IsNaN(v)) return 0;
        if (v <= -9223372036854775808.0f) return long.MinValue;
        if (v >= 9223372036854775808.0f) return long.MaxValue;
        return (long)MathF.Truncate(v);
    }

    public static ulong I64TruncSatF32U(float v)
    {
        if (float.IsNaN(v) || v <= 0.0f) return 0;
        if (v >= 18446744073709551616.0f) return ulong.MaxValue;
        return (ulong)MathF.Truncate(v);
    }

    public static long I64TruncSatF64S(double v)
    {
        if (double.IsNaN(v)) return 0;
        if (v <= -9223372036854775808.0) return long.MinValue;
        if (v >= 9223372036854775808.0) return long.MaxValue;
        return (long)Math.Truncate(v);
    }

    public static ulong I64TruncSatF64U(double v)
    {
        if (double.IsNaN(v) || v <= 0.0) return 0;
        if (v >= 18446744073709551616.0) return ulong.MaxValue;
        return (ulong)Math.Truncate(v);
    }

    // Post-MVP sign-extension operators (0xC0..0xC4)
    public static int I32Extend8S(int v) => (sbyte)v;
    public static int I32Extend16S(int v) => (short)v;
    public static long I64Extend8S(long v) => (sbyte)v;
    public static long I64Extend16S(long v) => (short)v;
    public static long I64Extend32S(long v) => (int)v;
}
