using System;
using System.Collections.Generic;
using System.Text;

namespace DealOrForce.Modding.Wasm;

/// <summary>
/// Isolated runtime instance of a decoded <see cref="WasmModule"/>.
/// Owns linear memory (strictly page-capped), globals, tables, passive segments,
/// approved host function bindings, and deterministic fuel telemetry.
/// </summary>
public sealed class WasmInstance
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly WasmInterpreter _interpreter;
    private readonly int _initialBytes;

    public WasmModule Module { get; }
    public WasmLimitsConfig Limits { get; }
    public long LastFuelUsed { get; internal set; }
    public long TotalFuelUsed { get; internal set; }

    internal WasmHostFunction[] HostFunctions { get; }
    internal byte[] Memory { get; private set; }
    internal int MemoryMaxPages { get; }
    internal WasmValue[] Globals { get; }
    internal bool[] GlobalMutable { get; }
    internal int[][] Tables { get; }
    internal int[] TableMaxSizes { get; }
    internal byte[][] DataSegments { get; }
    internal int[][] ElemSegments { get; }

    public int MemoryPageCount => Memory.Length / WasmLimitsConfig.PageSize;
    public int MemoryByteLength => Memory.Length;

    public WasmInstance(WasmModule module, WasmLimitsConfig limits = null,
        IReadOnlyDictionary<(string Module, string Name), WasmHostFunction> hostImports = null)
    {
        Module = module ?? throw new ArgumentNullException(nameof(module));
        Limits = (limits ?? WasmLimitsConfig.Default).Clamped();
        HostFunctions = BindImports(module, hostImports);
        var memory = MemoryLimits(module, Limits);
        MemoryMaxPages = memory.MaxPages;
        _initialBytes = memory.InitialBytes;
        if (module.Memories.Count == 0) Memory = Array.Empty<byte>();
        Globals = new WasmValue[module.Globals.Count];
        GlobalMutable = new bool[module.Globals.Count];
        Tables = new int[module.Tables.Count][];
        TableMaxSizes = new int[module.Tables.Count];
        ElemSegments = new int[module.Elements.Count][];
        DataSegments = new byte[module.DataSegments.Count][];
        _interpreter = new WasmInterpreter(this);
        ResetForHook();
        if (module.StartFunctionIndex.HasValue)
            InvokeFunctionIndex(module.StartFunctionIndex.Value, Array.Empty<WasmValue>());
    }

    private static WasmHostFunction[] BindImports(WasmModule module,
        IReadOnlyDictionary<(string Module, string Name), WasmHostFunction> approved)
    {
        var functions = new WasmHostFunction[module.ImportedFunctionCount];
        var slot = 0;
        foreach (var import in module.Imports)
        {
            if (import.Kind != WasmExternalKind.Function || approved is null ||
                !approved.TryGetValue((import.Module, import.Name), out var binding))
                throw new WasmTrapException(WasmTrapKind.UnapprovedImport, "Unapproved WASM import.")
                {
                    RejectedImport = WasmDiagnostics.ImportName(import.Module, import.Name)
                };
            if (!binding.Signature.Matches(module.Types[import.TypeIndex]))
                throw new WasmTrapException(WasmTrapKind.ValidationError,
                    $"Signature mismatch for host import '{import.Module}.{import.Name}'.");
            functions[slot++] = binding;
        }
        return functions;
    }

    private static int Maximum(WasmLimits bounds, int limit) =>
        (int)Math.Min(bounds.Max ?? (uint)limit, (uint)limit);

    private static (int InitialBytes, int MaxPages) MemoryLimits(WasmModule module, WasmLimitsConfig limits)
    {
        if (module.Memories.Count == 0) return default;
        var bounds = module.Memories[0];
        if (bounds.Min > (uint)limits.MaxMemoryPages)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds,
                $"Module requires {bounds.Min} memory pages, exceeding sandbox cap of {limits.MaxMemoryPages} pages.");
        return (checked((int)bounds.Min * WasmLimitsConfig.PageSize), Maximum(bounds, limits.MaxMemoryPages));
    }

    // Only ModState is persistent. Rebuild the initial image in declaration
    // order so global references resolve before active segments use them.
    internal void ResetForHook()
    {
        if (Memory?.Length != _initialBytes) Memory = new byte[_initialBytes];
        else Array.Clear(Memory);
        ResetGlobals();
        ResetTables();
        for (var i = 0; i < Module.Elements.Count; i++) ElemSegments[i] = PlaceElements(Module.Elements[i]);
        for (var i = 0; i < Module.DataSegments.Count; i++) DataSegments[i] = PlaceData(Module.DataSegments[i]);
    }

    private void ResetGlobals()
    {
        Array.Clear(Globals);
        for (var i = 0; i < Module.Globals.Count; i++)
        {
            var definition = Module.Globals[i];
            GlobalMutable[i] = definition.Mutable;
            Globals[i] = EvaluateInitExpr(definition.Init);
        }
    }

    private void ResetTables()
    {
        for (var i = 0; i < Module.Tables.Count; i++)
        {
            var bounds = Module.Tables[i].Limits;
            if (bounds.Min > (uint)Limits.MaxTableElements)
                throw new WasmTrapException(WasmTrapKind.ValidationError,
                    $"Table {i} initial size {bounds.Min} exceeds sandbox limit {Limits.MaxTableElements}.");
            TableMaxSizes[i] = Maximum(bounds, Limits.MaxTableElements);
            if (Tables[i]?.Length != bounds.Min) Tables[i] = new int[bounds.Min];
            Array.Fill(Tables[i], -1);
        }
    }

    // Only passive segments retain data for later table.init / memory.init.
    private int[] PlaceElements(WasmElementSegment segment)
    {
        if (segment.Declarative) return Array.Empty<int>();
        if (segment.Passive) return segment.FunctionIndices;
        if (segment.TableIndex < 0 || segment.TableIndex >= Tables.Length)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Element segment targets missing table {segment.TableIndex}.");
        var table = Tables[segment.TableIndex];
        var indices = segment.FunctionIndices;
        var offset = EvaluateInitExpr(segment.Offset).AsU32();
        if ((ulong)offset + (ulong)indices.Length > (ulong)table.Length)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "Active element segment out of table bounds.");
        Array.Copy(indices, 0, table, (int)offset, indices.Length);
        return Array.Empty<int>();
    }

    private byte[] PlaceData(WasmDataSegment segment)
    {
        if (segment.Passive) return segment.Data;
        if (segment.MemoryIndex != 0 || Module.Memories.Count == 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Data segment targets missing memory {segment.MemoryIndex}.");
        var offset = EvaluateInitExpr(segment.Offset).AsU32();
        if ((ulong)offset + (ulong)segment.Data.Length > (ulong)Memory.Length)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "Active data segment out of linear memory bounds.");
        Buffer.BlockCopy(segment.Data, 0, Memory, (int)offset, segment.Data.Length);
        return Array.Empty<byte>();
    }

    public bool TryGetExportedFunction(string name, out int funcIndex, out WasmFuncType signature)
    {
        funcIndex = -1;
        signature = null;
        if (!Module.ExportsByName.TryGetValue(name, out var exp) || exp.Kind != WasmExternalKind.Function)
            return false;
        funcIndex = exp.Index;
        signature = Module.GetFunctionType(funcIndex);
        return true;
    }

    public WasmValue[] Invoke(string exportName, params WasmValue[] args)
    {
        if (!TryGetExportedFunction(exportName, out var funcIndex, out var sig))
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Exported WASM function '{exportName}' not found.");
        args ??= Array.Empty<WasmValue>();
        if (args.Length != sig.Parameters.Length)
            throw new WasmTrapException(WasmTrapKind.ValidationError,
                $"Export '{exportName}' expects {sig.Parameters.Length} argument(s), got {args.Length}.");
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Type != sig.Parameters[i])
                throw new WasmTrapException(WasmTrapKind.ValidationError,
                    $"Export '{exportName}' argument {i} expects {sig.Parameters[i]}, got {args[i].Type}.");
        }
        return InvokeFunctionIndex(funcIndex, args);
    }

    internal WasmValue[] InvokeFunctionIndex(int funcIndex, WasmValue[] args)
    {
        try { return _interpreter.Execute(funcIndex, args); }
        finally
        {
            LastFuelUsed = _interpreter.FuelUsed;
            TotalFuelUsed += LastFuelUsed;
        }
    }

    internal int GrowMemory(int deltaPages)
    {
        if (deltaPages < 0) return -1;
        var currentPages = MemoryPageCount;
        if (deltaPages == 0) return currentPages;
        var newPages = (long)currentPages + deltaPages;
        if (newPages > MemoryMaxPages) return -1;
        var next = new byte[checked((int)newPages * WasmLimitsConfig.PageSize)];
        Buffer.BlockCopy(Memory, 0, next, 0, Memory.Length);
        Memory = next;
        return currentPages;
    }

    internal int GrowTable(int tableIndex, int initVal, int delta)
    {
        if (tableIndex < 0 || tableIndex >= Tables.Length || delta < 0) return -1;
        var old = Tables[tableIndex];
        if (delta == 0) return old.Length;
        var nextLen = (long)old.Length + delta;
        if (nextLen > TableMaxSizes[tableIndex]) return -1;
        var next = new int[nextLen];
        Array.Copy(old, next, old.Length);
        Array.Fill(next, initVal, old.Length, delta);
        Tables[tableIndex] = next;
        return old.Length;
    }

    // Subtract after rejecting negative lengths so the range test cannot overflow.
    private bool FitsMemory(int ptr, int len) => ptr >= 0 && len >= 0 && ptr <= Memory.Length - len;

    public byte[] ReadMemoryBytes(int ptr, int len)
    {
        if (!FitsMemory(ptr, len))
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host read out of bounds: ptr={ptr}, len={len}, mem={Memory.Length}.");
        var copy = new byte[len];
        Buffer.BlockCopy(Memory, ptr, copy, 0, len);
        return copy;
    }

    public string ReadMemoryUtf8(int ptr, int len, int maxBytes = 65536)
    {
        if (len < 0 || len > maxBytes)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host UTF-8 read length {len} outside [0, {maxBytes}].");
        if (len == 0) return "";
        if (!FitsMemory(ptr, len))
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host UTF-8 read out of bounds: ptr={ptr}, len={len}, mem={Memory.Length}.");
        return Utf8NoBom.GetString(Memory, ptr, len);
    }

    public int WriteMemoryUtf8(int ptr, int capacity, string value)
    {
        if (capacity < 0)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Negative host write capacity {capacity}.");
        if (string.IsNullOrEmpty(value) || capacity == 0)
            return 0;
        if (!FitsMemory(ptr, capacity))
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host UTF-8 write out of bounds: ptr={ptr}, cap={capacity}, mem={Memory.Length}.");
        var bytes = Utf8NoBom.GetBytes(value);
        var toWrite = Math.Min(bytes.Length, capacity);
        while (toWrite > 0 && toWrite < bytes.Length && (bytes[toWrite] & 0xC0) == 0x80) toWrite--;
        Buffer.BlockCopy(bytes, 0, Memory, ptr, toWrite);
        return toWrite;
    }

    public void WriteMemoryBytes(int ptr, ReadOnlySpan<byte> data)
    {
        if (!FitsMemory(ptr, data.Length))
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host write out of bounds: ptr={ptr}, len={data.Length}, mem={Memory.Length}.");
        data.CopyTo(Memory.AsSpan(ptr, data.Length));
    }

    private WasmValue EvaluateInitExpr(WasmInitExpr expr) => expr.Kind switch
    {
        WasmInitExprKind.I32Const => WasmValue.FromI32(unchecked((int)expr.Value)),
        WasmInitExprKind.I64Const => WasmValue.FromI64(expr.Value),
        WasmInitExprKind.F32Const => WasmValue.FromF32Bits(unchecked((int)expr.Value)),
        WasmInitExprKind.F64Const => WasmValue.FromF64Bits(expr.Value),
        WasmInitExprKind.GlobalGet => GetGlobalInit((int)expr.Value),
        WasmInitExprKind.RefNull => WasmValue.Default(expr.RefType),
        WasmInitExprKind.RefFunc => WasmValue.FromFuncRef((int)expr.Value),
        _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported init expression kind {expr.Kind}.")
    };

    private WasmValue GetGlobalInit(int idx)
    {
        if (idx < 0 || idx >= Globals.Length)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Init global.get index {idx} out of range.");
        return Globals[idx];
    }
}
