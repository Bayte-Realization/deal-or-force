// Reads a Windows x64 minidump without a debugger: the exception, the faulting thread's
// registers, the module list, and a stack walk that unwinds with the .pdata of the module
// images on disk. No symbols are needed; frames print as module+offset.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public sealed class DumpModule {
    public ulong Base; public uint Size; public uint TimeStamp; public string Path; public bool Unloaded;
    public string Name { get { return System.IO.Path.GetFileName(Path); } }
    public bool Contains(ulong a) { return a >= Base && a < Base + Size; }
    byte[] image; bool imageTried; List<uint[]> sections; uint pdataRva, pdataSize;
    public bool LoadImage() {
        if (imageTried) return image != null;
        imageTried = true;
        try {
            if (!File.Exists(Path)) return false;
            var b = File.ReadAllBytes(Path);
            int pe = BitConverter.ToInt32(b, 0x3C);
            if (BitConverter.ToUInt32(b, pe) != 0x4550) return false;
            if (BitConverter.ToUInt32(b, pe + 8) != TimeStamp) { Mismatch = true; }
            int nsec = BitConverter.ToUInt16(b, pe + 6);
            int optSize = BitConverter.ToUInt16(b, pe + 20);
            int opt = pe + 24;
            if (BitConverter.ToUInt16(b, opt) != 0x20B) return false;
            pdataRva = BitConverter.ToUInt32(b, opt + 112 + 3 * 8);
            pdataSize = BitConverter.ToUInt32(b, opt + 112 + 3 * 8 + 4);
            sections = new List<uint[]>();
            int sec = opt + optSize;
            for (int i = 0; i < nsec; i++, sec += 40)
                sections.Add(new[] { BitConverter.ToUInt32(b, sec + 12), BitConverter.ToUInt32(b, sec + 8),
                                     BitConverter.ToUInt32(b, sec + 20), BitConverter.ToUInt32(b, sec + 16) });
            image = b; return true;
        } catch { return false; }
    }
    public bool Mismatch;
    public int Offset(uint rva) {
        foreach (var s in sections) if (rva >= s[0] && rva < s[0] + Math.Max(s[1], s[3])) {
            uint d = rva - s[0]; return d < s[3] ? (int)(s[2] + d) : -1; }
        return rva < 0x1000 ? (int)rva : -1;
    }
    public byte[] Bytes(uint rva, int n) {
        int o = Offset(rva); if (o < 0 || o + n > image.Length) return null;
        var r = new byte[n]; Array.Copy(image, o, r, 0, n); return r;
    }
    public uint U32(uint rva) { int o = Offset(rva); return o < 0 ? 0 : BitConverter.ToUInt32(image, o); }
    public byte U8(uint rva) { int o = Offset(rva); return o < 0 ? (byte)0 : image[o]; }
    public ushort U16(uint rva) { int o = Offset(rva); return o < 0 ? (ushort)0 : BitConverter.ToUInt16(image, o); }
    // RUNTIME_FUNCTION lookup: returns {begin,end,unwind} or null.
    public uint[] Function(uint rva) {
        if (!LoadImage() || pdataRva == 0) return null;
        int lo = 0, hi = (int)(pdataSize / 12) - 1;
        while (lo <= hi) {
            int mid = (lo + hi) / 2; uint e = pdataRva + (uint)mid * 12;
            uint b = U32(e), en = U32(e + 4);
            if (rva < b) hi = mid - 1; else if (rva >= en) lo = mid + 1; else return new[] { b, en, U32(e + 8) };
        }
        return null;
    }
}

public sealed class MiniDumpStack {
    readonly byte[] d; readonly List<ulong[]> mem = new List<ulong[]>(); // start, size, fileOffset
    public readonly List<DumpModule> Modules = new List<DumpModule>();
    public readonly StringBuilder Out = new StringBuilder();
    uint U32(long o) { return BitConverter.ToUInt32(d, (int)o); }
    ulong U64(long o) { return BitConverter.ToUInt64(d, (int)o); }
    string Str(uint rva) { int n = (int)U32(rva); return Encoding.Unicode.GetString(d, (int)rva + 4, n); }
    public bool Read(ulong addr, out ulong value) {
        foreach (var m in mem) if (addr >= m[0] && addr + 8 <= m[0] + m[1]) { value = U64((long)(m[2] + (addr - m[0]))); return true; }
        value = 0; return false;
    }
    public byte[] ReadBytes(ulong addr, int n) {
        foreach (var m in mem) if (addr >= m[0] && addr + (ulong)n <= m[0] + m[1]) {
            var r = new byte[n]; Array.Copy(d, (long)(m[2] + (addr - m[0])), r, 0, n); return r; }
        return null;
    }
    public DumpModule Find(ulong a) { return Modules.FirstOrDefault(m => !m.Unloaded && m.Contains(a)) ?? Modules.FirstOrDefault(m => m.Contains(a)); }
    public string Sym(ulong a) {
        var m = Find(a); if (m == null) return "0x" + a.ToString("X") + " (no module)";
        return (m.Unloaded ? "[unloaded] " : "") + m.Name + "+0x" + (a - m.Base).ToString("X");
    }
    static readonly string[] Reg = { "rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15" };
    public uint ExceptionThread; public ulong[] ExceptionRegs; public ulong ExceptionRip;
    readonly Dictionary<uint, long> threadContext = new Dictionary<uint, long>();
    readonly Dictionary<uint, ulong[]> threadStack = new Dictionary<uint, ulong[]>();

    public MiniDumpStack(string path) {
        d = File.ReadAllBytes(path);
        if (U32(0) != 0x504D444D) throw new InvalidDataException("not a minidump");
        uint n = U32(8), dir = U32(12);
        Out.AppendLine("dump flags=0x" + U64(24).ToString("X") + " streams=" + n + " bytes=" + d.Length);
        for (uint i = 0; i < n; i++) {
            uint type = U32(dir + i * 12), size = U32(dir + i * 12 + 4), rva = U32(dir + i * 12 + 8);
            if (type == 4) {
                uint c = U32(rva);
                for (uint k = 0; k < c; k++) { long o = rva + 4 + k * 108;
                    Modules.Add(new DumpModule { Base = U64(o), Size = U32(o + 8), TimeStamp = U32(o + 16), Path = Str(U32(o + 20)) }); }
            } else if (type == 14) {
                uint hs = U32(rva), es = U32(rva + 4), c = U32(rva + 8);
                for (uint k = 0; k < c; k++) { long o = rva + hs + k * es;
                    Modules.Add(new DumpModule { Base = U64(o), Size = U32(o + 8), TimeStamp = U32(o + 16), Path = Str(U32(o + 20)), Unloaded = true }); }
            } else if (type == 5) {
                uint c = U32(rva);
                for (uint k = 0; k < c; k++) { long o = rva + 4 + k * 16; mem.Add(new[] { U64(o), (ulong)U32(o + 8), (ulong)U32(o + 12) }); }
            } else if (type == 9) {
                ulong c = U64(rva), bas = U64(rva + 8);
                for (ulong k = 0; k < c; k++) { long o = rva + 16 + (long)k * 16; ulong sz = U64(o + 8); mem.Add(new[] { U64(o), sz, bas }); bas += sz; }
            } else if (type == 3) {
                uint c = U32(rva);
                for (uint k = 0; k < c; k++) { long o = rva + 4 + k * 48;
                    threadContext[U32(o)] = U32(o + 44);
                    threadStack[U32(o)] = new[] { U64(o + 24), (ulong)U32(o + 32) }; }
            } else if (type == 6) {
                ExceptionThread = U32(rva);
                long e = rva + 8; uint code = U32(e); ulong address = U64(e + 16); uint np = U32(e + 24);
                Out.AppendLine("exception code=0x" + code.ToString("X8") + " at " + Sym(address) + " thread=" + ExceptionThread);
                var p = new List<string>(); for (uint k = 0; k < np && k < 15; k++) p.Add("0x" + U64(e + 32 + k * 8).ToString("X"));
                Out.AppendLine("exception parameters: " + string.Join(", ", p) + (code == 0xC0000005 && np >= 2 ?
                    "  (" + (U64(e + 32) == 0 ? "read" : U64(e + 32) == 1 ? "write" : U64(e + 32) == 8 ? "execute" : "?") + " of address 0x" + U64(e + 40).ToString("X") + ")" : ""));
                exceptionContext = U32(e + 32 + 15 * 8 + 4);
            }
        }
        if (exceptionContext != 0) { ExceptionRegs = Context(exceptionContext, out ExceptionRip); }
    }
    long exceptionContext;
    ulong[] Context(long o, out ulong rip) { var r = new ulong[16]; for (int i = 0; i < 16; i++) r[i] = U64(o + 0x78 + i * 8); rip = U64(o + 0xF8); return r; }
    public IEnumerable<uint> Threads { get { return threadContext.Keys; } }

    public void DumpRegs(ulong[] r, ulong rip) {
        Out.AppendLine("rip=" + Sym(rip));
        for (int i = 0; i < 16; i++) Out.AppendLine("  " + Reg[i].PadRight(3) + "=0x" + r[i].ToString("X16") + (Find(r[i]) != null ? "  " + Sym(r[i]) : ""));
    }

    // One unwind step. Returns false when the frame cannot be unwound with image data.
    bool Unwind(ref ulong rip, ulong[] r, out string note) {
        note = null;
        var m = Find(rip);
        uint[] f = m == null || m.Unloaded ? null : m.Function((uint)(rip - m.Base));
        if (f == null) { // leaf function (or no image data): return address is at [rsp]
            ulong ret; if (!Read(r[4], out ret)) return false;
            note = m == null ? "no module" : (m.LoadImage() ? "leaf" : "image not readable"); rip = ret; r[4] += 8; return true;
        }
        uint rva = (uint)(rip - m.Base);
        uint ui = f[2];
        bool first = true;
        while (true) {
            byte verFlags = m.U8(ui), prolog = m.U8(ui + 1), count = m.U8(ui + 2), frame = m.U8(ui + 3);
            int frameReg = frame & 0xF, frameOff = (frame >> 4) * 16;
            uint codes = ui + 4;
            uint inProlog = first && rva - f[0] < prolog ? rva - f[0] : 0xFFFF;
            ulong frameBase = frameReg != 0 && inProlog == 0xFFFF ? r[frameReg] - (ulong)frameOff : r[4];
            for (int i = 0; i < count;) {
                byte off = m.U8(codes + (uint)i * 2), opinfo = m.U8(codes + (uint)i * 2 + 1);
                int op = opinfo & 0xF, info = opinfo >> 4; bool apply = inProlog == 0xFFFF || off <= inProlog;
                ulong v;
                switch (op) {
                    case 0: if (apply) { Read(r[4], out v); r[info] = v; r[4] += 8; } i += 1; break;
                    case 1: if (info == 0) { if (apply) r[4] += (ulong)m.U16(codes + (uint)(i + 1) * 2) * 8; i += 2; }
                            else { if (apply) r[4] += m.U32(codes + (uint)(i + 1) * 2); i += 3; } break;
                    case 2: if (apply) r[4] += (ulong)info * 8 + 8; i += 1; break;
                    case 3: if (apply) r[4] = r[frameReg] - (ulong)frameOff; i += 1; break; // SET_FPREG
                    case 4: if (apply) { Read(frameBase + (ulong)m.U16(codes + (uint)(i + 1) * 2) * 8, out v); r[info] = v; } i += 2; break;
                    case 5: if (apply) { Read(frameBase + m.U32(codes + (uint)(i + 1) * 2), out v); r[info] = v; } i += 3; break;
                    case 6: i += 2; break; // epilog (v2)
                    case 7: i += 3; break;
                    case 8: i += 2; break; // SAVE_XMM128
                    case 9: i += 3; break;
                    case 10: { ulong sp = r[4] + (info == 0 ? 0UL : 8UL); ulong nrip, nrsp; Read(sp, out nrip); Read(sp + 24, out nrsp);
                               rip = nrip; r[4] = nrsp; note = "machine frame"; return true; }
                    default: return false;
                }
            }
            if ((verFlags >> 3 & 4) != 0) { // UNW_FLAG_CHAININFO
                uint chained = codes + (uint)((count + 1) & ~1) * 2;
                f = new[] { m.U32(chained), m.U32(chained + 4), m.U32(chained + 8) }; ui = f[2]; first = false; continue;
            }
            break;
        }
        ulong ra; if (!Read(r[4], out ra)) return false;
        rip = ra; r[4] += 8; return true;
    }

    public void Walk(uint thread, int maxFrames) {
        ulong rip; ulong[] r;
        if (thread == ExceptionThread && ExceptionRegs != null) { r = (ulong[])ExceptionRegs.Clone(); rip = ExceptionRip; }
        else r = Context(threadContext[thread], out rip);
        Out.AppendLine("--- thread " + thread + (thread == ExceptionThread ? " (faulting)" : ""));
        for (int n = 0; n < maxFrames; n++) {
            var m = Find(rip);
            string extra = "";
            if (m != null && !m.Unloaded && m.LoadImage()) { var f = m.Function((uint)(rip - m.Base)); if (f != null) extra = "  fn=" + m.Name + "+0x" + f[0].ToString("X") + " len=0x" + (f[1] - f[0]).ToString("X") + (m.Mismatch ? " (disk image differs)" : ""); }
            Out.AppendLine(n.ToString("D2") + " rsp=0x" + r[4].ToString("X") + "  " + Sym(rip) + extra);
            if (rip == 0 && n > 0) break;
            string note; ulong before = r[4];
            if (!Unwind(ref rip, r, out note)) { Out.AppendLine("   (unwind stopped)"); break; }
            if (note != null) Out.AppendLine("   [" + note + "]");
            if (r[4] <= before && note != "machine frame") { Out.AppendLine("   (stack did not advance)"); break; }
        }
    }

    // Fallback: every stack slot that points into a module's code.
    public void Scan(uint thread, int maxHits) {
        ulong rip; ulong[] r;
        if (thread == ExceptionThread && ExceptionRegs != null) { r = ExceptionRegs; rip = ExceptionRip; } else r = Context(threadContext[thread], out rip);
        Out.AppendLine("--- stack scan, thread " + thread);
        int hits = 0;
        for (ulong a = r[4]; hits < maxHits; a += 8) { ulong v; if (!Read(a, out v)) break; var m = Find(v); if (m != null) { hits++; Out.AppendLine("  [rsp+0x" + (a - r[4]).ToString("X") + "] " + Sym(v)); } }
    }
}
