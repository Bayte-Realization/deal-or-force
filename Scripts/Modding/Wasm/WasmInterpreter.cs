using System;
using System.Buffers.Binary;

namespace DealOrForce.Modding.Wasm;

/// <summary>
/// Deterministic stack-machine interpreter for WASM 1.0 MVP + sign-extension,
/// non-trapping float-to-int, and bulk-memory post-MVP instructions.
/// Enforces explicit instruction fuel metering, call-depth cap, value-stack cap,
/// strict 64-bit unsigned linear memory bounds checks, and canonical NaN semantics.
/// </summary>
internal sealed partial class WasmInterpreter
{
    private struct LabelFrame
    {
        public int TargetPc;
        public int StackHeight;
        public int BranchArity;
        public bool IsLoop;
    }

    private struct CallFrame
    {
        public WasmFunctionBody Body;
        public byte[] Code;
        public int Pc;
        public int LocalBase;
        public int LocalCount;
        public int ValueBase;
        public int LabelBase;
        public int ResultCount;
    }

    private readonly WasmInstance _instance;
    private readonly WasmModule _module;
    private readonly WasmValue[] _stack;
    private readonly WasmValue[] _locals;
    private readonly LabelFrame[] _labels;
    private readonly CallFrame[] _calls;
    private readonly long _maxFuel;

    private int _sp;
    private int _lp;
    private int _cp;
    private long _fuelRemaining;

    public long FuelUsed => _maxFuel - _fuelRemaining;

    public WasmInterpreter(WasmInstance instance)
    {
        _instance = instance;
        _module = instance.Module;
        _maxFuel = instance.Limits.MaxFuelPerCall;
        _fuelRemaining = _maxFuel;
        _stack = new WasmValue[instance.Limits.MaxValueStackDepth];
        _locals = new WasmValue[instance.Limits.MaxValueStackDepth * 4];
        _labels = new LabelFrame[instance.Limits.MaxValueStackDepth];
        _calls = new CallFrame[instance.Limits.MaxCallDepth];
    }

    public WasmValue[] Execute(int funcIndex, WasmValue[] args)
    {
        _sp = _lp = _cp = 0;
        _fuelRemaining = _maxFuel;
        for (var i = 0; i < args.Length; i++) Push(args[i]);
        EnterFunction(funcIndex);
        RunLoop();
        var sig = _module.GetFunctionType(funcIndex);
        if (sig.Results.Length == 0) return Array.Empty<WasmValue>();
        var results = new WasmValue[sig.Results.Length];
        for (var i = results.Length - 1; i >= 0; i--) results[i] = Pop();
        return results;
    }

    private void EnterFunction(int funcIndex)
    {
        if (funcIndex < 0 || funcIndex >= _module.TotalFunctionCount)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Call to invalid function index {funcIndex}.");

        if (funcIndex < _module.ImportedFunctionCount)
        {
            var host = _instance.HostFunctions[funcIndex];
            var pCount = host.Signature.Parameters.Length;
            ConsumeFuel(32 + pCount);
            var hostArgs = pCount == 0 ? Array.Empty<WasmValue>() : new WasmValue[pCount];
            for (var i = pCount - 1; i >= 0; i--)
            {
                hostArgs[i] = Pop();
                if (hostArgs[i].Type != host.Signature.Parameters[i])
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Invalid argument to {host.Name}.");
            }
            WasmValue[] hostResults;
            try
            {
                hostResults = host.Handler(_instance, hostArgs);
            }
            catch (WasmTrapException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new WasmTrapException(WasmTrapKind.HostError, $"Host import '{host.Module}.{host.Name}' failed: {ex.Message}", ex);
            }
            var rCount = host.Signature.Results.Length;
            if (rCount > 0)
            {
                if (hostResults is null || hostResults.Length != rCount)
                    throw new WasmTrapException(WasmTrapKind.HostError, $"Host import '{host.Module}.{host.Name}' returned wrong result count.");
                for (var i = 0; i < rCount; i++) Push(hostResults[i]);
            }
            return;
        }

        if (_cp >= _calls.Length)
            throw new WasmTrapException(WasmTrapKind.CallStackOverflow, $"WASM call depth limit ({_calls.Length}) exceeded.");

        var localFuncIndex = funcIndex - _module.ImportedFunctionCount;
        var sig = _module.Types[_module.FunctionTypeIndices[localFuncIndex]];
        var body = _module.Bodies[localFuncIndex];
        var pLen = sig.Parameters.Length;
        var totalLocals = pLen + body.Locals.Length;
        // All active frames share one bounded local stack. Returning from a
        // function releases its slice, including on branches to a caller.
        var start = _cp == 0 ? 0 : _calls[_cp - 1].LocalBase + _calls[_cp - 1].LocalCount;
        if (start + totalLocals > _locals.Length)
            throw new WasmTrapException(WasmTrapKind.ValueStackOverflow, "WASM local stack limit exceeded.");
        ConsumeFuel(1 + totalLocals);
        var locals = _locals.AsSpan(start, totalLocals);
        for (var i = pLen - 1; i >= 0; i--) locals[i] = Pop();
        for (var i = 0; i < body.Locals.Length; i++) locals[pLen + i] = WasmValue.Default(body.Locals[i]);

        var valueBase = _sp;
        var labelBase = _lp;
        PushLabel(new LabelFrame
        {
            TargetPc = body.Code.Length,
            StackHeight = valueBase,
            BranchArity = sig.Results.Length,
            IsLoop = false
        });

        _calls[_cp++] = new CallFrame
        {
            Body = body,
            Code = body.Code,
            Pc = 0,
            LocalBase = start,
            LocalCount = totalLocals,
            ValueBase = valueBase,
            LabelBase = labelBase,
            ResultCount = sig.Results.Length
        };
    }

    private void RunLoop()
    {
        while (_cp > 0)
        {
            ref var frame = ref _calls[_cp - 1];
            var code = frame.Code;
            var body = frame.Body;
            var locals = _locals.AsSpan(frame.LocalBase, frame.LocalCount);

            if (frame.Pc >= code.Length)
            {
                FinishCurrentFrame();
                continue;
            }

            ConsumeFuel(1);
            var opPc = frame.Pc;
            var op = code[frame.Pc++];

            switch (op)
            {
                case 0x00: throw new WasmTrapException(WasmTrapKind.Unreachable, "Executed WASM unreachable instruction.");
                case 0x01: break; // nop

                case 0x02: // block
                case 0x03: // loop
                {
                    var info = body.Blocks[opPc];
                    frame.Pc = info.StartPc;
                    PushLabel(new LabelFrame
                    {
                        TargetPc = info.IsLoop ? info.StartPc : info.EndPc + 1,
                        StackHeight = _sp - info.ParamCount,
                        BranchArity = info.IsLoop ? info.ParamCount : info.ResultCount,
                        IsLoop = info.IsLoop
                    });
                    break;
                }

                case 0x04: // if
                {
                    var info = body.Blocks[opPc];
                    var cond = Pop().AsI32();
                    if (cond != 0)
                    {
                        frame.Pc = info.StartPc;
                        PushLabel(new LabelFrame
                        {
                            TargetPc = info.EndPc + 1,
                            StackHeight = _sp - info.ParamCount,
                            BranchArity = info.ResultCount,
                            IsLoop = false
                        });
                    }
                    else if (info.ElsePc >= 0)
                    {
                        frame.Pc = info.ElsePc + 1;
                        PushLabel(new LabelFrame
                        {
                            TargetPc = info.EndPc + 1,
                            StackHeight = _sp - info.ParamCount,
                            BranchArity = info.ResultCount,
                            IsLoop = false
                        });
                    }
                    else
                    {
                        frame.Pc = info.EndPc + 1;
                    }
                    break;
                }

                case 0x05: // else (reached at end of then-branch)
                    _lp--;
                    frame.Pc = body.ElseToEnd[opPc] + 1;
                    break;

                case 0x0B: // end
                    _lp--;
                    if (_lp == frame.LabelBase)
                        FinishCurrentFrame();
                    break;

                case 0x0C: // br
                {
                    var depth = (int)ReadU32(code, ref frame.Pc);
                    Branch(ref frame, depth);
                    break;
                }

                case 0x0D: // br_if
                {
                    var depth = (int)ReadU32(code, ref frame.Pc);
                    if (Pop().AsI32() != 0) Branch(ref frame, depth);
                    break;
                }

                case 0x0E: // br_table
                {
                    var count = ReadU32(code, ref frame.Pc);
                    ConsumeFuel(count);
                    var selector = Pop().AsU32();
                    uint chosen = 0;
                    var matched = false;
                    for (uint i = 0; i < count; i++)
                    {
                        var target = ReadU32(code, ref frame.Pc);
                        if (i == selector) { chosen = target; matched = true; }
                    }
                    var fallback = ReadU32(code, ref frame.Pc);
                    Branch(ref frame, (int)(matched ? chosen : fallback));
                    break;
                }

                case 0x0F: // return
                    UnwindResults(frame.ValueBase, frame.ResultCount);
                    _lp = frame.LabelBase;
                    _cp--;
                    break;

                case 0x10: // call
                {
                    var targetIdx = (int)ReadU32(code, ref frame.Pc);
                    EnterFunction(targetIdx);
                    break;
                }

                case 0x11: // call_indirect
                {
                    var typeIdx = (int)ReadU32(code, ref frame.Pc);
                    var tableIdx = (int)ReadU32(code, ref frame.Pc);
                    var elemIdx = Pop().AsU32();
                    if (tableIdx < 0 || tableIdx >= _instance.Tables.Length)
                        throw new WasmTrapException(WasmTrapKind.UndefinedElement, $"Table {tableIdx} does not exist.");
                    var table = _instance.Tables[tableIdx];
                    if (elemIdx >= (uint)table.Length)
                        throw new WasmTrapException(WasmTrapKind.UndefinedElement, $"Indirect call index {elemIdx} out of table bounds ({table.Length}).");
                    var targetFunc = table[elemIdx];
                    if (targetFunc < 0)
                        throw new WasmTrapException(WasmTrapKind.UninitializedElement, $"Indirect call slot {elemIdx} is uninitialized.");
                    if (!_module.GetFunctionType(targetFunc).Matches(_module.Types[typeIdx]))
                        throw new WasmTrapException(WasmTrapKind.IndirectCallTypeMismatch, $"Indirect call signature mismatch at slot {elemIdx}.");
                    EnterFunction(targetFunc);
                    break;
                }

                // Parametric
                case 0x1A: Pop(); break; // drop
                case 0x1B: // select
                {
                    var c = Pop().AsI32();
                    var v2 = Pop();
                    var v1 = Pop();
                    Push(c != 0 ? v1 : v2);
                    break;
                }
                case 0x1C: // select t*
                {
                    var tc = ReadU32(code, ref frame.Pc);
                    frame.Pc += (int)tc;
                    var c = Pop().AsI32();
                    var v2 = Pop();
                    var v1 = Pop();
                    Push(c != 0 ? v1 : v2);
                    break;
                }

                // Variables
                case 0x20: Push(locals[(int)ReadU32(code, ref frame.Pc)]); break;
                case 0x21: locals[(int)ReadU32(code, ref frame.Pc)] = Pop(); break;
                case 0x22: locals[(int)ReadU32(code, ref frame.Pc)] = Peek(); break;
                case 0x23: Push(_instance.Globals[ReadU32(code, ref frame.Pc)]); break;
                case 0x24:
                {
                    var gIdx = (int)ReadU32(code, ref frame.Pc);
                    if (!_instance.GlobalMutable[gIdx])
                        throw new WasmTrapException(WasmTrapKind.ValidationError, $"Cannot mutate immutable global {gIdx}.");
                    _instance.Globals[gIdx] = Pop();
                    break;
                }
                case 0x25: // table.get
                {
                    var tIdx = (int)ReadU32(code, ref frame.Pc);
                    var eIdx = Pop().AsU32();
                    var tbl = _instance.Tables[tIdx];
                    if (eIdx >= (uint)tbl.Length) throw new WasmTrapException(WasmTrapKind.UndefinedElement, "table.get out of bounds.");
                    Push(WasmValue.FromFuncRef(tbl[eIdx]));
                    break;
                }
                case 0x26: // table.set
                {
                    var tIdx = (int)ReadU32(code, ref frame.Pc);
                    var val = Pop().AsFuncRef();
                    var eIdx = Pop().AsU32();
                    var tbl = _instance.Tables[tIdx];
                    if (eIdx >= (uint)tbl.Length) throw new WasmTrapException(WasmTrapKind.UndefinedElement, "table.set out of bounds.");
                    tbl[eIdx] = val;
                    break;
                }

                // Memory loads/stores
                case >= 0x28 and <= 0x3E:
                    ExecuteMemoryOp(op, code, ref frame.Pc);
                    break;

                case 0x3F: // memory.size
                    frame.Pc++;
                    Push(WasmValue.FromI32(_instance.MemoryPageCount));
                    break;

                case 0x40: // memory.grow
                {
                    frame.Pc++;
                    var pages = Pop().AsI32();
                    if (pages > 0 && pages <= _instance.MemoryMaxPages - _instance.MemoryPageCount)
                        ConsumeFuel(1024L * (_instance.MemoryPageCount + pages));
                    PushI32(_instance.GrowMemory(pages));
                    break;
                }

                // Constants
                case 0x41: Push(WasmValue.FromI32(ReadS32(code, ref frame.Pc))); break;
                case 0x42: Push(WasmValue.FromI64(ReadS64(code, ref frame.Pc))); break;
                case 0x43:
                    Push(WasmValue.FromF32Bits(BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(frame.Pc, 4))));
                    frame.Pc += 4;
                    break;
                case 0x44:
                    Push(WasmValue.FromF64Bits(BinaryPrimitives.ReadInt64LittleEndian(code.AsSpan(frame.Pc, 8))));
                    frame.Pc += 8;
                    break;

                // Comparisons, numeric, conversions, sign-ext
                case >= 0x45 and <= 0xC4:
                    ExecuteNumericOp(op);
                    break;

                // Reference ops
                case 0xD0:
                    Push(WasmValue.Default((WasmValType)code[frame.Pc++]));
                    break;
                case 0xD1:
                    Push(WasmValue.FromI32(Pop().AsFuncRef() < 0 ? 1 : 0));
                    break;
                case 0xD2:
                    Push(WasmValue.FromFuncRef((int)ReadU32(code, ref frame.Pc)));
                    break;

                // 0xFC post-MVP prefix (nontrapping-fptoint, bulk-memory, table ops)
                case 0xFC:
                    ExecutePrefixFC(code, ref frame.Pc);
                    break;

                default:
                    throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unimplemented WASM opcode 0x{op:X2}.");
            }
        }
    }

    private void Branch(ref CallFrame frame, int depth)
    {
        var targetIdx = _lp - 1 - depth;
        if (depth < 0 || targetIdx < frame.LabelBase || targetIdx >= _lp)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Branch depth {depth} escapes current function.");
        var lbl = _labels[targetIdx];
        UnwindResults(lbl.StackHeight, lbl.BranchArity);
        if (lbl.IsLoop)
        {
            _lp = targetIdx + 1;
            frame.Pc = lbl.TargetPc;
        }
        else if (targetIdx == frame.LabelBase)
        {
            _lp = frame.LabelBase;
            _cp--;
        }
        else
        {
            _lp = targetIdx;
            frame.Pc = lbl.TargetPc;
        }
    }

    private void FinishCurrentFrame()
    {
        ref var frame = ref _calls[_cp - 1];
        UnwindResults(frame.ValueBase, frame.ResultCount);
        _lp = frame.LabelBase;
        _cp--;
    }

    private void UnwindResults(int targetHeight, int arity)
    {
        if (targetHeight < 0 || _sp - arity < targetHeight)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Missing WASM block results.");
        if (arity == 0)
        {
            _sp = targetHeight;
            return;
        }
        var src = _sp - arity;
        if (src != targetHeight)
        {
            for (var i = 0; i < arity; i++)
                _stack[targetHeight + i] = _stack[src + i];
        }
        _sp = targetHeight + arity;
    }

    private void ConsumeFuel(long amount)
    {
        _fuelRemaining -= amount;
        if (_fuelRemaining < 0)
            throw new WasmTrapException(WasmTrapKind.FuelExhausted, $"WASM fuel budget ({_maxFuel}) exhausted.");
    }

    private static int MemAddr(uint baseAddr, uint offset, uint width, int memoryLength)
    {
        var effective = (ulong)baseAddr + (ulong)offset;
        if (effective + width > (ulong)memoryLength)
            throw new WasmTrapException(WasmTrapKind.MemoryOutOfBounds,
                $"WASM memory access out of bounds: addr={baseAddr}+offset={offset}, width={width}, size={memoryLength}.");
        return (int)effective;
    }

    private void Push(WasmValue value)
    {
        if (_sp >= _stack.Length)
            throw new WasmTrapException(WasmTrapKind.ValueStackOverflow, $"WASM value stack limit ({_stack.Length}) exceeded.");
        _stack[_sp++] = value;
    }

    private void PushI32(int value) => Push(WasmValue.FromI32(value));
    private void PushI64(long value) => Push(WasmValue.FromI64(value));

    private WasmValue Pop()
    {
        if (_sp <= 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM value stack underflow.");
        return _stack[--_sp];
    }

    private WasmValue Peek()
    {
        if (_sp <= 0)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM value stack underflow.");
        return _stack[_sp - 1];
    }

    private void PushLabel(LabelFrame label)
    {
        if (_lp >= _labels.Length)
            throw new WasmTrapException(WasmTrapKind.CallStackOverflow, $"WASM label stack limit ({_labels.Length}) exceeded.");
        _labels[_lp++] = label;
    }

    private static uint ReadU32(byte[] code, ref int pc)
    {
        uint result = 0;
        var shift = 0;
        while (true)
        {
            var b = code[pc++];
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
    }

    private static int ReadS32(byte[] code, ref int pc)
    {
        int result = 0;
        var shift = 0;
        while (true)
        {
            var b = code[pc++];
            result |= (b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
            {
                if (shift < 32 && (b & 0x40) != 0) result |= ~0 << shift;
                return result;
            }
        }
    }

    private static long ReadS64(byte[] code, ref int pc)
    {
        long result = 0;
        var shift = 0;
        while (true)
        {
            var b = code[pc++];
            result |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
            {
                if (shift < 64 && (b & 0x40) != 0) result |= ~0L << shift;
                return result;
            }
        }
    }
}
