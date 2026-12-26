using System;
using System.Collections.Generic;

namespace DealOrForce.Modding.Wasm;

/// <summary>
/// Parsed and structurally validated WebAssembly 1.0 (+ sign-ext, nontrapping-fptoint, bulk-memory) module.
/// Pre-computes control-flow block tables once at load time so runtime branching is O(1) and safe.
/// </summary>
public sealed partial class WasmModule
{
    private const uint WasmMagic = 0x6D736100; // "\0asm"
    private const uint WasmVersion = 1;
    private const int MaxLocalsPerFunction = 4096;
    private const int MaxModuleLocals = 65536;
    private const int MaxModuleBlocks = 65536;
    private int _blockCount;

    public List<WasmFuncType> Types { get; } = new();
    public List<WasmImport> Imports { get; } = new();
    public List<int> FunctionTypeIndices { get; } = new();
    public List<WasmTableDef> Tables { get; } = new();
    public List<WasmLimits> Memories { get; } = new();
    public List<WasmGlobalDef> Globals { get; } = new();
    public List<WasmExport> Exports { get; } = new();
    public Dictionary<string, WasmExport> ExportsByName { get; } = new(StringComparer.Ordinal);
    public int? StartFunctionIndex { get; private set; }
    public List<WasmElementSegment> Elements { get; } = new();
    public List<WasmFunctionBody> Bodies { get; } = new();
    public List<WasmDataSegment> DataSegments { get; } = new();
    public int? DataCount { get; private set; }

    public int ImportedFunctionCount { get; private set; }
    public int ImportedTableCount { get; private set; }
    public int ImportedMemoryCount { get; private set; }
    public int ImportedGlobalCount { get; private set; }
    public int TotalFunctionCount => ImportedFunctionCount + FunctionTypeIndices.Count;

    public WasmFuncType GetFunctionType(int funcIndex)
    {
        if (funcIndex < 0 || funcIndex >= TotalFunctionCount)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Function index {funcIndex} out of range.");
        if (funcIndex < ImportedFunctionCount)
        {
            var seen = 0;
            for (var i = 0; i < Imports.Count; i++)
            {
                if (Imports[i].Kind != WasmExternalKind.Function) continue;
                if (seen == funcIndex) return Types[Imports[i].TypeIndex];
                seen++;
            }
        }
        return Types[FunctionTypeIndices[funcIndex - ImportedFunctionCount]];
    }

    public static WasmModule Decode(byte[] bytes, WasmLimitsConfig limits = null)
    {
        var reader = ReadHeader(bytes, (limits ?? WasmLimitsConfig.Default).Clamped());
        var module = new WasmModule();
        module.ReadSections(ref reader, bytes);
        module.ValidateSectionCounts();
        return module;
    }

    private static WasmBinaryReader ReadHeader(byte[] bytes, WasmLimitsConfig limits)
    {
        if (bytes is null || bytes.Length < 8)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM module is empty or truncated.");
        if (bytes.Length > limits.MaxModuleBytes)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"WASM module size ({bytes.Length} bytes) exceeds limit ({limits.MaxModuleBytes} bytes).");

        var reader = new WasmBinaryReader(bytes);
        if (reader.ReadFixedU32() != WasmMagic)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Invalid WASM magic header.");
        if (reader.ReadFixedU32() != WasmVersion)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unsupported WASM binary version (expected 1).");

        return reader;
    }

    private void ReadSections(ref WasmBinaryReader reader, byte[] bytes)
    {
        var lastOrder = 0;
        while (!reader.EndOfStream)
        {
            var sectionId = reader.ReadByte();
            var sectionLen = (int)reader.ReadU32Leb();
            if (sectionLen < 0 || sectionLen > reader.Remaining)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Section {sectionId} length exceeds binary size.");

            var sectionStart = reader.Position;
            var sec = new WasmBinaryReader(bytes, sectionStart, sectionLen);
            reader.Skip(sectionLen);

            if (sectionId == 0)
                continue; // Custom section (name, producers, etc.)

            var order = SectionOrder(sectionId);
            if (order <= lastOrder)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"WASM section {sectionId} out of order or duplicated.");
            lastOrder = order;

            ReadSection(sectionId, ref sec, bytes);
            if (!sec.EndOfStream)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Trailing bytes in WASM section {sectionId}.");
        }
    }

    // DataCount (id 12) precedes Code and Data (ids 10 and 11).
    private static int SectionOrder(byte id) => id switch
    {
        >= 1 and <= 9 => id,
        12 => 10,
        10 or 11 => id + 1,
        _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM section id {id}.")
    };

    private void ReadSection(byte id, ref WasmBinaryReader section, byte[] bytes)
    {
        switch (id)
        {
            case 1: ReadTypeSection(ref section); break;
            case 2: ReadImportSection(ref section); break;
            case 3: ReadFunctionSection(ref section); break;
            case 4: ReadTableSection(ref section); break;
            case 5: ReadMemorySection(ref section); break;
            case 6: ReadGlobalSection(ref section); break;
            case 7: ReadExportSection(ref section); break;
            case 8: ReadStartSection(ref section); break;
            case 9: ReadElementSection(ref section); break;
            case 12: ReadDataCountSection(ref section); break;
            case 10: ReadCodeSection(ref section, bytes); break;
            case 11: ReadDataSection(ref section); break;
            default: throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM section id {id}.");
        }
    }

    private void ValidateSectionCounts()
    {
        if (Bodies.Count != FunctionTypeIndices.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"WASM function count ({FunctionTypeIndices.Count}) does not match code body count ({Bodies.Count}).");
        if (DataCount.HasValue && DataCount.Value != DataSegments.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"WASM DataCount ({DataCount.Value}) does not match Data section count ({DataSegments.Count}).");
        if (Memories.Count + ImportedMemoryCount > 1)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM 1.0 supports at most one linear memory.");
    }

    private void ReadTypeSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "type");
        for (uint i = 0; i < count; i++)
        {
            var form = r.ReadByte();
            if (form != 0x60)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Expected function type form 0x60, got 0x{form:X2}.");
            var parameters = ReadTypes(ref r, 128, "parameter");
            var results = ReadTypes(ref r, 32, "result");
            Types.Add(new WasmFuncType(parameters, results));
        }
    }

    private static WasmValType[] ReadTypes(ref WasmBinaryReader r, uint maximum, string name)
    {
        var count = r.ReadCount(maximum, name);
        var types = new WasmValType[count];
        for (var index = 0; index < count; index++) types[index] = r.ReadValType();
        return types;
    }

    private void ReadImportSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(128, "import");
        for (uint i = 0; i < count; i++)
        {
            var mod = r.ReadName();
            var name = r.ReadName();
            var kindByte = r.ReadByte();
            switch (kindByte)
            {
                case 0x00:
                    var typeIdx = (int)r.ReadU32Leb();
                    ValidateTypeIndex(typeIdx);
                    Imports.Add(new WasmImport { Module = mod, Name = name, Kind = WasmExternalKind.Function, TypeIndex = typeIdx });
                    ImportedFunctionCount++;
                    break;
                case 0x01:
                    var elemType = r.ReadValType();
                    var tLimits = r.ReadLimits();
                    Imports.Add(new WasmImport { Module = mod, Name = name, Kind = WasmExternalKind.Table, TableDef = new WasmTableDef { ElementType = elemType, Limits = tLimits } });
                    ImportedTableCount++;
                    break;
                case 0x02:
                    var mLimits = r.ReadLimits();
                    Imports.Add(new WasmImport { Module = mod, Name = name, Kind = WasmExternalKind.Memory, MemoryLimits = mLimits });
                    ImportedMemoryCount++;
                    break;
                case 0x03:
                    var gType = r.ReadValType();
                    var mut = ReadMutability(ref r);
                    Imports.Add(new WasmImport { Module = mod, Name = name, Kind = WasmExternalKind.Global, GlobalType = gType, GlobalMutable = mut });
                    ImportedGlobalCount++;
                    break;
                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM import kind 0x{kindByte:X2}.");
            }
        }
    }

    private void ReadFunctionSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(8192, "function");
        for (uint i = 0; i < count; i++)
        {
            var typeIdx = (int)r.ReadU32Leb();
            ValidateTypeIndex(typeIdx);
            FunctionTypeIndices.Add(typeIdx);
        }
    }

    private void ReadTableSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4, "table");
        for (uint i = 0; i < count; i++)
        {
            var elemType = r.ReadValType();
            var limits = r.ReadLimits();
            Tables.Add(new WasmTableDef { ElementType = elemType, Limits = limits });
        }
    }

    private void ReadMemorySection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(1, "memory");
        for (uint i = 0; i < count; i++)
            Memories.Add(r.ReadLimits());
    }

    private void ReadGlobalSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "global");
        for (uint i = 0; i < count; i++)
        {
            var valType = r.ReadValType();
            var mutable = ReadMutability(ref r);
            var init = ReadInitExpr(ref r);
            Globals.Add(new WasmGlobalDef { ValueType = valType, Mutable = mutable, Init = init });
        }
    }

    private void ReadExportSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(1024, "export");
        for (uint i = 0; i < count; i++)
        {
            var name = r.ReadName();
            var kindByte = r.ReadByte();
            if (kindByte > 3)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM export kind 0x{kindByte:X2}.");
            var idx = (int)r.ReadU32Leb();
            var exp = new WasmExport { Name = name, Kind = (WasmExternalKind)kindByte, Index = idx };
            if (!ExportsByName.TryAdd(name, exp))
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Duplicate WASM export '{name}'.");
            Exports.Add(exp);
        }
    }

    private void ReadStartSection(ref WasmBinaryReader r)
    {
        var idx = (int)r.ReadU32Leb();
        if (idx < 0 || idx >= TotalFunctionCount)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Start function index {idx} out of range.");
        var sig = GetFunctionType(idx);
        if (sig.Parameters.Length != 0 || sig.Results.Length != 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM start function must take 0 parameters and return 0 results.");
        StartFunctionIndex = idx;
    }

    private void ReadElementSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "element segment");
        for (var index = 0; index < count; index++)
            Elements.Add(ReadElement(ref r));
    }

    private static WasmElementSegment ReadElement(ref WasmBinaryReader r)
    {
        var flags = r.ReadU32Leb();
        if (flags > 7)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported element segment flags {flags}.");
        // The low two bits encode placement for both function indices (0..3)
        // and reference initializers (4..7). Only mode 2 names a table.
        var mode = flags & 3;
        var expressions = (flags & 4) != 0;
        var table = mode == 2 ? (int)r.ReadU32Leb() : 0;
        var offset = mode is 0 or 2 ? ReadInitExpr(ref r) : default;
        if (mode != 0) ReadElementType(ref r, expressions);
        return new WasmElementSegment
        {
            TableIndex = table,
            Offset = offset,
            Passive = mode == 1,
            Declarative = mode == 3,
            FunctionIndices = expressions ? ReadInitExprFuncVec(ref r) : ReadFuncIndexVec(ref r)
        };
    }

    private static void ReadElementType(ref WasmBinaryReader r, bool expressions)
    {
        if (expressions) { _ = r.ReadValType(); return; }
        var kind = r.ReadByte();
        if (kind != 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported element kind 0x{kind:X2}.");
    }

    private void ReadDataCountSection(ref WasmBinaryReader r)
    {
        DataCount = (int)r.ReadU32Leb();
    }

    private void ReadCodeSection(ref WasmBinaryReader r, byte[] rawBytes)
    {
        var count = r.ReadCount(8192, "function body");
        var moduleLocals = 0;
        for (uint i = 0; i < count; i++)
        {
            var bodySize = (int)r.ReadU32Leb();
            if (bodySize <= 0 || bodySize > r.Remaining)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Invalid code body size {bodySize}.");
            var bodyStart = r.Position;
            var br = new WasmBinaryReader(rawBytes, bodyStart, bodySize);
            r.Skip(bodySize);

            var locals = ReadLocals(ref br, ref moduleLocals);
            var codeBytes = br.ReadBytes(br.Remaining);
            if (codeBytes.Length == 0 || codeBytes[^1] != 0x0B)
                throw new WasmTrapException(WasmTrapKind.ValidationError, "Function body does not end with 0x0B (end).");

            var (blocks, elseToEnd) = AnalyzeControlFlow(codeBytes);
            Bodies.Add(new WasmFunctionBody
            {
                Locals = locals,
                Code = codeBytes,
                Blocks = blocks,
                ElseToEnd = elseToEnd
            });
        }
    }

    private static WasmValType[] ReadLocals(ref WasmBinaryReader body, ref int moduleLocals)
    {
        var groups = body.ReadCount(MaxLocalsPerFunction, "local group");
        if (groups == 0) return Array.Empty<WasmValType>();
        var locals = new List<WasmValType>();
        for (var group = 0; group < groups; group++)
        {
            var repeat = body.ReadU32Leb();
            var type = body.ReadValType();
            if (repeat > MaxLocalsPerFunction - locals.Count || repeat > MaxModuleLocals - moduleLocals)
                throw new WasmTrapException(WasmTrapKind.ValidationError, "Function exceeds maximum local variable count.");
            moduleLocals += (int)repeat;
            for (var i = 0; i < repeat; i++) locals.Add(type);
        }
        return locals.ToArray();
    }

    private void ReadDataSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "data segment");
        for (var index = 0; index < count; index++)
        {
            var flags = r.ReadU32Leb();
            if (flags > 2)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported data segment flags {flags}.");
            var memory = flags == 2 ? (int)r.ReadU32Leb() : 0;
            var offset = flags == 1 ? default : ReadInitExpr(ref r);
            var length = (int)r.ReadU32Leb();
            DataSegments.Add(new WasmDataSegment
            {
                MemoryIndex = memory, Passive = flags == 1, Offset = offset, Data = r.ReadBytes(length)
            });
        }
    }

    private static WasmInitExpr ReadInitExpr(ref WasmBinaryReader r)
    {
        var op = r.ReadByte();
        WasmInitExpr expr = op switch
        {
            0x41 => new WasmInitExpr(WasmInitExprKind.I32Const, (uint)r.ReadS32Leb()),
            0x42 => new WasmInitExpr(WasmInitExprKind.I64Const, r.ReadS64Leb()),
            0x43 => new WasmInitExpr(WasmInitExprKind.F32Const, (uint)r.ReadF32Bits()),
            0x44 => new WasmInitExpr(WasmInitExprKind.F64Const, r.ReadF64Bits()),
            0x23 => new WasmInitExpr(WasmInitExprKind.GlobalGet, r.ReadU32Leb()),
            0xD0 => new WasmInitExpr(WasmInitExprKind.RefNull, -1, r.ReadValType()),
            0xD2 => new WasmInitExpr(WasmInitExprKind.RefFunc, r.ReadU32Leb()),
            _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported init expression opcode 0x{op:X2}.")
        };
        var end = r.ReadByte();
        if (end != 0x0B)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Init expression must end with 0x0B, got 0x{end:X2}.");
        return expr;
    }

    private static int[] ReadFuncIndexVec(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "element");
        var list = new int[count];
        for (uint i = 0; i < count; i++) list[i] = (int)r.ReadU32Leb();
        return list;
    }

    private static int[] ReadInitExprFuncVec(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "element initializer");
        var list = new int[count];
        for (uint i = 0; i < count; i++)
        {
            var expr = ReadInitExpr(ref r);
            list[i] = expr.Kind == WasmInitExprKind.RefFunc ? (int)expr.Value : -1;
        }
        return list;
    }

    private static bool ReadMutability(ref WasmBinaryReader r)
    {
        var m = r.ReadByte();
        return m switch
        {
            0x00 => false,
            0x01 => true,
            _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Invalid global mutability flag 0x{m:X2}.")
        };
    }

    private void ValidateTypeIndex(int typeIdx)
    {
        if (typeIdx < 0 || typeIdx >= Types.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Type index {typeIdx} out of range.");
    }
}
