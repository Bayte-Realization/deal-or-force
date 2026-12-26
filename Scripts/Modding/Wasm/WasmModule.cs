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
        limits = (limits ?? WasmLimitsConfig.Default).Clamped();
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

        var module = new WasmModule();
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

            switch (sectionId)
            {
                case 1: module.ReadTypeSection(ref sec); break;
                case 2: module.ReadImportSection(ref sec); break;
                case 3: module.ReadFunctionSection(ref sec); break;
                case 4: module.ReadTableSection(ref sec); break;
                case 5: module.ReadMemorySection(ref sec); break;
                case 6: module.ReadGlobalSection(ref sec); break;
                case 7: module.ReadExportSection(ref sec); break;
                case 8: module.ReadStartSection(ref sec); break;
                case 9: module.ReadElementSection(ref sec); break;
                case 12: module.ReadDataCountSection(ref sec); break;
                case 10: module.ReadCodeSection(ref sec, bytes); break;
                case 11: module.ReadDataSection(ref sec); break;
                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM section id {sectionId}.");
            }

            if (!sec.EndOfStream)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Trailing bytes in WASM section {sectionId}.");
        }

        if (module.Bodies.Count != module.FunctionTypeIndices.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"WASM function count ({module.FunctionTypeIndices.Count}) does not match code body count ({module.Bodies.Count}).");
        if (module.DataCount.HasValue && module.DataCount.Value != module.DataSegments.Count)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"WASM DataCount ({module.DataCount.Value}) does not match Data section count ({module.DataSegments.Count}).");
        if (module.Memories.Count + module.ImportedMemoryCount > 1)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM 1.0 supports at most one linear memory.");

        return module;
    }

    private static int SectionOrder(byte id) => id switch
    {
        1 => 1,
        2 => 2,
        3 => 3,
        4 => 4,
        5 => 5,
        6 => 6,
        7 => 7,
        8 => 8,
        9 => 9,
        12 => 10, // DataCount precedes Code
        10 => 11,
        11 => 12,
        _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unknown WASM section id {id}.")
    };

    private void ReadTypeSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "type");
        for (uint i = 0; i < count; i++)
        {
            var form = r.ReadByte();
            if (form != 0x60)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Expected function type form 0x60, got 0x{form:X2}.");
            var paramCount = r.ReadCount(128, "parameter");
            var parameters = new WasmValType[paramCount];
            for (uint p = 0; p < paramCount; p++) parameters[p] = r.ReadValType();
            var resultCount = r.ReadCount(32, "result");
            var results = new WasmValType[resultCount];
            for (uint q = 0; q < resultCount; q++) results[q] = r.ReadValType();
            Types.Add(new WasmFuncType(parameters, results));
        }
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
        for (uint i = 0; i < count; i++)
        {
            var flags = r.ReadU32Leb();
            switch (flags)
            {
                case 0:
                {
                    var offset = ReadInitExpr(ref r);
                    var funcs = ReadFuncIndexVec(ref r);
                    Elements.Add(new WasmElementSegment { TableIndex = 0, Offset = offset, FunctionIndices = funcs });
                    break;
                }
                case 1:
                case 3:
                {
                    var elemKind = r.ReadByte();
                    if (elemKind != 0x00) throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported element kind 0x{elemKind:X2}.");
                    var funcs = ReadFuncIndexVec(ref r);
                    Elements.Add(new WasmElementSegment { Passive = flags == 1, Declarative = flags == 3, FunctionIndices = funcs });
                    break;
                }
                case 2:
                {
                    var tableIdx = (int)r.ReadU32Leb();
                    var offset = ReadInitExpr(ref r);
                    var elemKind = r.ReadByte();
                    if (elemKind != 0x00) throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported element kind 0x{elemKind:X2}.");
                    var funcs = ReadFuncIndexVec(ref r);
                    Elements.Add(new WasmElementSegment { TableIndex = tableIdx, Offset = offset, FunctionIndices = funcs });
                    break;
                }
                case 4:
                {
                    var offset = ReadInitExpr(ref r);
                    var funcs = ReadInitExprFuncVec(ref r);
                    Elements.Add(new WasmElementSegment { TableIndex = 0, Offset = offset, FunctionIndices = funcs });
                    break;
                }
                case 5:
                case 7:
                {
                    _ = r.ReadValType();
                    var funcs = ReadInitExprFuncVec(ref r);
                    Elements.Add(new WasmElementSegment { Passive = flags == 5, Declarative = flags == 7, FunctionIndices = funcs });
                    break;
                }
                case 6:
                {
                    var tableIdx = (int)r.ReadU32Leb();
                    var offset = ReadInitExpr(ref r);
                    _ = r.ReadValType();
                    var funcs = ReadInitExprFuncVec(ref r);
                    Elements.Add(new WasmElementSegment { TableIndex = tableIdx, Offset = offset, FunctionIndices = funcs });
                    break;
                }
                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported element segment flags {flags}.");
            }
        }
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

            var localDeclCount = br.ReadCount(MaxLocalsPerFunction, "local group");
            var locals = new List<WasmValType>();
            for (uint g = 0; g < localDeclCount; g++)
            {
                var rep = br.ReadU32Leb();
                var vt = br.ReadValType();
                if (rep > MaxLocalsPerFunction || locals.Count + (int)rep > MaxLocalsPerFunction ||
                    (moduleLocals += (int)rep) > MaxModuleLocals)
                    throw new WasmTrapException(WasmTrapKind.ValidationError, "Function exceeds maximum local variable count.");
                for (uint k = 0; k < rep; k++) locals.Add(vt);
            }

            var codeBytes = br.ReadBytes(br.Remaining);
            if (codeBytes.Length == 0 || codeBytes[^1] != 0x0B)
                throw new WasmTrapException(WasmTrapKind.ValidationError, "Function body does not end with 0x0B (end).");

            var (blocks, elseToEnd) = AnalyzeControlFlow(codeBytes);
            Bodies.Add(new WasmFunctionBody
            {
                Locals = locals.ToArray(),
                Code = codeBytes,
                Blocks = blocks,
                ElseToEnd = elseToEnd
            });
        }
    }

    private void ReadDataSection(ref WasmBinaryReader r)
    {
        var count = r.ReadCount(4096, "data segment");
        for (uint i = 0; i < count; i++)
        {
            var flags = r.ReadU32Leb();
            switch (flags)
            {
                case 0:
                {
                    var offset = ReadInitExpr(ref r);
                    var len = (int)r.ReadU32Leb();
                    DataSegments.Add(new WasmDataSegment { MemoryIndex = 0, Offset = offset, Data = r.ReadBytes(len) });
                    break;
                }
                case 1:
                {
                    var len = (int)r.ReadU32Leb();
                    DataSegments.Add(new WasmDataSegment { Passive = true, Data = r.ReadBytes(len) });
                    break;
                }
                case 2:
                {
                    var memIdx = (int)r.ReadU32Leb();
                    var offset = ReadInitExpr(ref r);
                    var len = (int)r.ReadU32Leb();
                    DataSegments.Add(new WasmDataSegment { MemoryIndex = memIdx, Offset = offset, Data = r.ReadBytes(len) });
                    break;
                }
                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported data segment flags {flags}.");
            }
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
