using System;
using System.Buffers.Binary;
using System.Text;

namespace DealOrForce.Modding.Wasm;

/// <summary>
/// Strict bounds-checked WebAssembly binary stream reader (LEB128, IEEE-754, UTF-8).
/// Rejects truncated streams, overlong LEB128 encodings, and malformed UTF-8 names deterministically.
/// </summary>
public struct WasmBinaryReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly byte[] _data;
    private readonly int _end;
    public int Position { get; private set; }
    public int Remaining => _end - Position;
    public bool EndOfStream => Position >= _end;

    public WasmBinaryReader(byte[] data, int offset = 0, int? length = null)
    {
        _data = data ?? throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM binary buffer is null.");
        var len = length ?? (data.Length - offset);
        if ((uint)offset > (uint)data.Length || (uint)len > (uint)(data.Length - offset))
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM binary slice out of range.");
        Position = offset;
        _end = offset + len;
    }

    public byte ReadByte()
    {
        if (Position >= _end)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary.");
        return _data[Position++];
    }

    public byte PeekByte()
    {
        if (Position >= _end)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary.");
        return _data[Position];
    }

    public void Skip(int count)
    {
        if ((uint)count > (uint)Remaining)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary while skipping bytes.");
        Position += count;
    }

    public byte[] ReadBytes(int count)
    {
        if ((uint)count > (uint)Remaining)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unexpected end of WASM binary reading {count} bytes.");
        var result = new byte[count];
        Buffer.BlockCopy(_data, Position, result, 0, count);
        Position += count;
        return result;
    }

    public uint ReadFixedU32()
    {
        if (Remaining < 4)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary reading fixed u32.");
        var value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public int ReadF32Bits()
    {
        if (Remaining < 4)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary reading f32.");
        var value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public long ReadF64Bits()
    {
        if (Remaining < 8)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Unexpected end of WASM binary reading f64.");
        var value = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(Position, 8));
        Position += 8;
        return value;
    }

    public uint ReadU32Leb()
    {
        uint result = 0;
        var shift = 0;
        for (var i = 0; i < 5; i++)
        {
            var b = ReadByte();
            if (i == 4 && (b & 0xF0) != 0)
                throw new WasmTrapException(WasmTrapKind.ValidationError, "Malformed u32 LEB128 integer.");
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return result;
            shift += 7;
        }
        throw new WasmTrapException(WasmTrapKind.ValidationError, "Overlong u32 LEB128 integer.");
    }

    // The final byte carries different sign-extension bits for integer
    // constants and block types. Keep their masks and diagnostics explicit.
    public int ReadS32Leb() => unchecked((int)ReadSigned(5, 0x78, "s32 LEB128 integer"));
    public long ReadS33Leb() => ReadSigned(5, 0x70, "s33 LEB128 block type");
    public long ReadS64Leb() => ReadSigned(10, 0x7E, "s64 LEB128 integer");

    private long ReadSigned(int maxBytes, int lastMask, string kind)
    {
        long result = 0;
        var shift = 0;
        for (var i = 1; i <= maxBytes; i++)
        {
            var b = ReadByte();
            result |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) != 0) continue;
            if (i == maxBytes && (b & lastMask) != 0 && (b & lastMask) != lastMask)
                throw new WasmTrapException(WasmTrapKind.ValidationError, $"Malformed {kind}.");
            if (shift < 64 && (b & 0x40) != 0) result |= ~0L << shift;
            return result;
        }
        throw new WasmTrapException(WasmTrapKind.ValidationError, $"Overlong {kind}.");
    }

    // Each vector item consumes at least one byte. Bound both the decoded
    // collection and the input count before allocating the backing array.
    internal uint ReadCount(uint maximum, string kind)
    {
        var count = ReadU32Leb();
        if (count > maximum || count > Remaining)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"Invalid WASM {kind} count ({count}).");
        return count;
    }

    public string ReadName()
    {
        var len = ReadU32Leb();
        if (len > 1024 || len > (uint)Remaining)
            throw new WasmTrapException(WasmTrapKind.ValidationError, "WASM name exceeds section length or the 1024-byte limit.");
        var span = _data.AsSpan(Position, (int)len);
        Position += (int)len;
        try
        {
            return StrictUtf8.GetString(span);
        }
        catch (DecoderFallbackException ex)
        {
            throw new WasmTrapException(WasmTrapKind.ValidationError, "Invalid UTF-8 in WASM name.", ex);
        }
    }

    public WasmValType ReadValType()
    {
        var b = ReadByte();
        var type = (WasmValType)b;
        if (Enum.IsDefined(type)) return type;
        throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported WASM value type 0x{b:X2}.");
    }

    public WasmLimits ReadLimits()
    {
        var flags = ReadByte();
        var min = ReadU32Leb();
        return flags switch
        {
            0x00 => new WasmLimits(min, null),
            0x01 => ValidateMax(min, ReadU32Leb()),
            _ => throw new WasmTrapException(WasmTrapKind.ValidationError, $"Unsupported WASM limits flag 0x{flags:X2}.")
        };
    }

    private static WasmLimits ValidateMax(uint min, uint max)
    {
        if (max < min)
            throw new WasmTrapException(WasmTrapKind.ValidationError, $"WASM limits max ({max}) < min ({min}).");
        return new WasmLimits(min, max);
    }
}
