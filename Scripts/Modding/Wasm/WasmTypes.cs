using System;
using System.Collections.Generic;

namespace DealOrForce.Modding.Wasm;

/// <summary>WebAssembly 1.0 + reference-types value types.</summary>
public enum WasmValType : byte
{
    I32 = 0x7F,
    I64 = 0x7E,
    F32 = 0x7D,
    F64 = 0x7C,
    FuncRef = 0x70,
    ExternRef = 0x6F
}

/// <summary>Deterministic trap categories raised by the sandboxed WASM runtime.</summary>
public enum WasmTrapKind
{
    ValidationError,
    UnapprovedImport,
    FuelExhausted,
    CallStackOverflow,
    ValueStackOverflow,
    MemoryOutOfBounds,
    Unreachable,
    IntegerDivideByZero,
    IntegerOverflow,
    InvalidConversionToInteger,
    UndefinedElement,
    UninitializedElement,
    IndirectCallTypeMismatch,
    HostError
}

/// <summary>Deterministic runtime or validation trap inside a sandboxed WASM module.</summary>
public sealed class WasmTrapException : Exception
{
    public WasmTrapKind Kind { get; }
    internal string RejectedImport { get; init; } = "";

    public WasmTrapException(WasmTrapKind kind, string message) : base(message)
    {
        Kind = kind;
    }

    public WasmTrapException(WasmTrapKind kind, string message, Exception inner) : base(message, inner)
    {
        Kind = kind;
    }
}

/// <summary>
/// Tagged 64-bit value slot for the WASM stack machine.
/// Floating-point operations canonicalize NaN bit patterns so execution is bit-identical
/// across x86-64 Windows/Linux and ARM64 Android CoreCLR.
/// </summary>
public readonly struct WasmValue : IEquatable<WasmValue>
{
    public const int CanonicalF32NaNBits = 0x7FC0_0000;
    public const long CanonicalF64NaNBits = 0x7FF8_0000_0000_0000L;

    public WasmValType Type { get; }
    public long Bits { get; }

    public WasmValue(WasmValType type, long bits)
    {
        Type = type;
        Bits = bits;
    }

    public static WasmValue FromI32(int value) => new(WasmValType.I32, (uint)value);
    public static WasmValue FromU32(uint value) => new(WasmValType.I32, value);
    public static WasmValue FromI64(long value) => new(WasmValType.I64, value);
    public static WasmValue FromU64(ulong value) => new(WasmValType.I64, unchecked((long)value));
    public static WasmValue FromF32Bits(int bits) => new(WasmValType.F32, (uint)bits);
    public static WasmValue FromF64Bits(long bits) => new(WasmValType.F64, bits);
    public static WasmValue FromFuncRef(int funcIndex) => new(WasmValType.FuncRef, funcIndex);
    public static WasmValue FromExternRef(int handle) => new(WasmValType.ExternRef, handle);

    public static WasmValue FromF32(float value) =>
        new(WasmValType.F32, (uint)BitConverter.SingleToInt32Bits(value));

    public static WasmValue FromF32Canonical(float value) =>
        float.IsNaN(value)
            ? new WasmValue(WasmValType.F32, (uint)CanonicalF32NaNBits)
            : new WasmValue(WasmValType.F32, (uint)BitConverter.SingleToInt32Bits(value));

    public static WasmValue FromF64(double value) =>
        new(WasmValType.F64, BitConverter.DoubleToInt64Bits(value));

    public static WasmValue FromF64Canonical(double value) =>
        double.IsNaN(value)
            ? new WasmValue(WasmValType.F64, CanonicalF64NaNBits)
            : new WasmValue(WasmValType.F64, BitConverter.DoubleToInt64Bits(value));

    public static WasmValue Default(WasmValType type) => type switch
    {
        WasmValType.FuncRef => new WasmValue(WasmValType.FuncRef, -1),
        WasmValType.ExternRef => new WasmValue(WasmValType.ExternRef, -1),
        _ => new WasmValue(type, 0)
    };

    public int AsI32() => unchecked((int)Bits);
    public uint AsU32() => unchecked((uint)Bits);
    public long AsI64() => Bits;
    public ulong AsU64() => unchecked((ulong)Bits);
    public int AsF32Bits() => unchecked((int)Bits);
    public long AsF64Bits() => Bits;
    public float AsF32() => BitConverter.Int32BitsToSingle(unchecked((int)Bits));
    public double AsF64() => BitConverter.Int64BitsToDouble(Bits);
    public int AsFuncRef() => unchecked((int)Bits);

    public bool Equals(WasmValue other) => Type == other.Type && Bits == other.Bits;
    public override bool Equals(object obj) => obj is WasmValue other && Equals(other);
    public override int GetHashCode() => HashCode.Combine((byte)Type, Bits);
    public override string ToString() => Type switch
    {
        WasmValType.I32 => $"i32({AsI32()})",
        WasmValType.I64 => $"i64({AsI64()})",
        WasmValType.F32 => $"f32({AsF32()})",
        WasmValType.F64 => $"f64({AsF64()})",
        WasmValType.FuncRef => $"funcref({AsFuncRef()})",
        WasmValType.ExternRef => $"externref({AsFuncRef()})",
        _ => $"{Type}({Bits})"
    };
}

/// <summary>Resource bounds enforced deterministically by the sandboxed interpreter.</summary>
public sealed class WasmLimitsConfig
{
    public const int PageSize = 65536;
    public const long DefaultFuelPerCall = 2_000_000;
    public const int DefaultMaxCallDepth = 256;
    public const int DefaultMaxMemoryPages = 64; // 4 MiB
    public const int DefaultMaxValueStackDepth = 4096;
    public const int DefaultMaxTableElements = 4096;
    public const int DefaultMaxModuleBytes = 4 * 1024 * 1024;

    public long MaxFuelPerCall { get; init; } = DefaultFuelPerCall;
    public int MaxCallDepth { get; init; } = DefaultMaxCallDepth;
    public int MaxMemoryPages { get; init; } = DefaultMaxMemoryPages;
    public int MaxValueStackDepth { get; init; } = DefaultMaxValueStackDepth;
    public int MaxTableElements { get; init; } = DefaultMaxTableElements;
    public int MaxModuleBytes { get; init; } = DefaultMaxModuleBytes;

    public static WasmLimitsConfig Default { get; } = new();

    public WasmLimitsConfig Clamped() => new()
    {
        // A manifest may request a smaller budget, never raise the host ceiling.
        MaxFuelPerCall = Math.Clamp(MaxFuelPerCall, 1, DefaultFuelPerCall),
        MaxCallDepth = Math.Clamp(MaxCallDepth, 4, DefaultMaxCallDepth),
        MaxMemoryPages = Math.Clamp(MaxMemoryPages, 1, DefaultMaxMemoryPages),
        MaxValueStackDepth = Math.Clamp(MaxValueStackDepth, 64, DefaultMaxValueStackDepth),
        MaxTableElements = Math.Clamp(MaxTableElements, 16, DefaultMaxTableElements),
        MaxModuleBytes = Math.Clamp(MaxModuleBytes, 1024, DefaultMaxModuleBytes)
    };
}

public sealed class WasmFuncType
{
    public WasmValType[] Parameters { get; }
    public WasmValType[] Results { get; }

    public WasmFuncType(WasmValType[] parameters, WasmValType[] results)
    {
        Parameters = parameters;
        Results = results;
    }

    public bool Matches(WasmFuncType other)
    {
        if (other is null || Parameters.Length != other.Parameters.Length || Results.Length != other.Results.Length)
            return false;
        for (var i = 0; i < Parameters.Length; i++)
            if (Parameters[i] != other.Parameters[i]) return false;
        for (var i = 0; i < Results.Length; i++)
            if (Results[i] != other.Results[i]) return false;
        return true;
    }
}

public readonly record struct WasmLimits(uint Min, uint? Max);

public enum WasmExternalKind : byte
{
    Function = 0x00,
    Table = 0x01,
    Memory = 0x02,
    Global = 0x03
}

public sealed class WasmImport
{
    public string Module { get; init; } = "";
    public string Name { get; init; } = "";
    public WasmExternalKind Kind { get; init; }
    public int TypeIndex { get; init; } = -1;
    public WasmTableDef TableDef { get; init; }
    public WasmLimits? MemoryLimits { get; init; }
    public WasmValType GlobalType { get; init; }
    public bool GlobalMutable { get; init; }
}

public sealed class WasmExport
{
    public string Name { get; init; } = "";
    public WasmExternalKind Kind { get; init; }
    public int Index { get; init; }
}

public sealed class WasmTableDef
{
    public WasmValType ElementType { get; init; } = WasmValType.FuncRef;
    public WasmLimits Limits { get; init; }
}

public enum WasmInitExprKind : byte
{
    I32Const,
    I64Const,
    F32Const,
    F64Const,
    GlobalGet,
    RefNull,
    RefFunc
}

public readonly record struct WasmInitExpr(WasmInitExprKind Kind, long Value, WasmValType RefType = WasmValType.FuncRef);

public sealed class WasmGlobalDef
{
    public WasmValType ValueType { get; init; }
    public bool Mutable { get; init; }
    public WasmInitExpr Init { get; init; }
}

public sealed class WasmElementSegment
{
    public bool Passive { get; init; }
    public bool Declarative { get; init; }
    public int TableIndex { get; init; }
    public WasmInitExpr Offset { get; init; }
    public int[] FunctionIndices { get; init; } = Array.Empty<int>();
}

public sealed class WasmDataSegment
{
    public bool Passive { get; init; }
    public int MemoryIndex { get; init; }
    public WasmInitExpr Offset { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
}

public readonly record struct WasmBlockInfo(
    int StartPc,
    int ElsePc,
    int EndPc,
    int ParamCount,
    int ResultCount,
    bool IsLoop,
    bool IsIf);

public sealed class WasmFunctionBody
{
    public WasmValType[] Locals { get; init; } = Array.Empty<WasmValType>();
    public byte[] Code { get; init; } = Array.Empty<byte>();
    public Dictionary<int, WasmBlockInfo> Blocks { get; init; } = new();
    public Dictionary<int, int> ElseToEnd { get; init; } = new();
}

/// <summary>Host function bound to an import under module "dof" (or test modules).</summary>
public sealed class WasmHostFunction
{
    public string Module { get; }
    public string Name { get; }
    public WasmFuncType Signature { get; }
    public Func<WasmInstance, WasmValue[], WasmValue[]> Handler { get; }

    public WasmHostFunction(string module, string name, WasmValType[] parameters, WasmValType[] results,
        Func<WasmInstance, WasmValue[], WasmValue[]> handler)
    {
        Module = module;
        Name = name;
        Signature = new WasmFuncType(parameters, results);
        Handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }
}
