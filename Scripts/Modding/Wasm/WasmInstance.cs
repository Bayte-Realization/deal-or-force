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
        hostImports ??= new Dictionary<(string, string), WasmHostFunction>();

        // 1. Strictly bind ONLY explicitly approved host imports. Reject WASI/FS/network/unknown imports.
        HostFunctions = new WasmHostFunction[module.ImportedFunctionCount];
        var funcSlot = 0;
        for (var i = 0; i < module.Imports.Count; i++)
        {
            var imp = module.Imports[i];
            if (imp.Kind != WasmExternalKind.Function)
                throw new WasmTrapException(WasmTrapKind.UnapprovedImport,
                    $"Unapproved non-function WASM import '{imp.Module}.{imp.Name}' ({imp.Kind}) rejected by sandbox.");

            if (!hostImports.TryGetValue((imp.Module, imp.Name), out var hostFunc))
                throw new WasmTrapException(WasmTrapKind.UnapprovedImport,
                    $"Unapproved WASM import '{imp.Module}.{imp.Name}' rejected by sandbox.");

            var expected = module.Types[imp.TypeIndex];
            if (!hostFunc.Signature.Matches(expected))
                throw new WasmTrapException(WasmTrapKind.ValidationError,
                    $"Signature mismatch for host import '{imp.Module}.{imp.Name}'.");

            HostFunctions[funcSlot++] = hostFunc;
        }

        // 2. Linear memory with strict page cap.
        if (module.Memories.Count > 0)
        {
            var memLimits = module.Memories[0];
            if (memLimits.Min > (uint)Limits.MaxMemoryPages)
                throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds,
                    $"Module requires {memLimits.Min} memory pages, exceeding sandbox cap of {Limits.MaxMemoryPages} pages.");
            MemoryMaxPages = memLimits.Max.HasValue
                ? (int)Math.Min(memLimits.Max.Value, (uint)Limits.MaxMemoryPages)
                : Limits.MaxMemoryPages;
            _initialBytes = checked((int)memLimits.Min * WasmLimitsConfig.PageSize);
        }
        else
        {
            MemoryMaxPages = 0;
            Memory = Array.Empty<byte>();
        }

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

    // The game saves ModState, not process memory. Each hook starts from the same
    // module image so mutable globals, dropped segments or scratch memory cannot
    // silently become a second source of campaign state after a reload.
    internal void ResetForHook()
    {
        var module = Module;
        if (Memory?.Length != _initialBytes) Memory = new byte[_initialBytes];
        else Array.Clear(Memory);
        Array.Clear(Globals);
        for (var i = 0; i < module.Globals.Count; i++)
        {
            var g = module.Globals[i];
            GlobalMutable[i] = g.Mutable;
            Globals[i] = EvaluateInitExpr(g.Init);
        }

        for (var i = 0; i < module.Tables.Count; i++)
        {
            var tl = module.Tables[i].Limits;
            if (tl.Min > (uint)Limits.MaxTableElements)
                throw new WasmTrapException(WasmTrapKind.ValidationError,
                    $"Table {i} initial size {tl.Min} exceeds sandbox limit {Limits.MaxTableElements}.");
            TableMaxSizes[i] = tl.Max.HasValue
                ? (int)Math.Min(tl.Max.Value, (uint)Limits.MaxTableElements)
                : Limits.MaxTableElements;
            if (Tables[i]?.Length != tl.Min) Tables[i] = new int[tl.Min];
            Array.Fill(Tables[i], -1);
        }

        for (var i = 0; i < module.Elements.Count; i++)
        {
            var seg = module.Elements[i];
            if (seg.Declarative)
            {
                ElemSegments[i] = Array.Empty<int>();
                continue;
            }
            if (seg.Passive)
            {
                ElemSegments[i] = seg.FunctionIndices;
                continue;
            }
            if (seg.TableIndex < 0 || seg.TableIndex >= Tables.Length)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Element segment targets missing table {seg.TableIndex}.");
            var offset = EvaluateInitExpr(seg.Offset).AsU32();
            var table = Tables[seg.TableIndex];
            if ((ulong)offset + (ulong)seg.FunctionIndices.Length > (ulong)table.Length)
                throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "Active element segment out of table bounds.");
            Array.Copy(seg.FunctionIndices, 0, table, (int)offset, seg.FunctionIndices.Length);
            ElemSegments[i] = Array.Empty<int>();
        }

        for (var i = 0; i < module.DataSegments.Count; i++)
        {
            var seg = module.DataSegments[i];
            if (seg.Passive)
            {
                DataSegments[i] = seg.Data;
                continue;
            }
            if (seg.MemoryIndex != 0 || module.Memories.Count == 0)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Data segment targets missing memory {seg.MemoryIndex}.");
            var offset = EvaluateInitExpr(seg.Offset).AsU32();
            if ((ulong)offset + (ulong)seg.Data.Length > (ulong)Memory.Length)
                throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, "Active data segment out of linear memory bounds.");
            Buffer.BlockCopy(seg.Data, 0, Memory, (int)offset, seg.Data.Length);
            DataSegments[i] = Array.Empty<byte>();
        }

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
        for (var i = old.Length; i < next.Length; i++) next[i] = initVal;
        Tables[tableIndex] = next;
        return old.Length;
    }

    public byte[] ReadMemoryBytes(int ptr, int len)
    {
        if (ptr < 0 || len < 0 || (ulong)(uint)ptr + (ulong)(uint)len > (ulong)Memory.Length)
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
        if (ptr < 0 || (ulong)(uint)ptr + (ulong)(uint)len > (ulong)Memory.Length)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host UTF-8 read out of bounds: ptr={ptr}, len={len}, mem={Memory.Length}.");
        return Utf8NoBom.GetString(Memory, ptr, len);
    }

    public int WriteMemoryUtf8(int ptr, int capacity, string value)
    {
        if (capacity < 0)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Negative host write capacity {capacity}.");
        if (string.IsNullOrEmpty(value) || capacity == 0)
            return 0;
        if (ptr < 0 || (ulong)(uint)ptr + (ulong)(uint)capacity > (ulong)Memory.Length)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds, $"Host UTF-8 write out of bounds: ptr={ptr}, cap={capacity}, mem={Memory.Length}.");
        var bytes = Utf8NoBom.GetBytes(value);
        var toWrite = Math.Min(bytes.Length, capacity);
        while (toWrite > 0 && toWrite < bytes.Length && (bytes[toWrite] & 0xC0) == 0x80) toWrite--;
        Buffer.BlockCopy(bytes, 0, Memory, ptr, toWrite);
        return toWrite;
    }

    public void WriteMemoryBytes(int ptr, ReadOnlySpan<byte> data)
    {
        if (ptr < 0 || (ulong)(uint)ptr + (ulong)(uint)data.Length > (ulong)Memory.Length)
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
