using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Godot;

namespace DealOrForce;

/// <summary>
/// The memory census: everything the process can say about who holds its memory, one fact per
/// line, each line written to the log behind <see cref="Prefix"/> so that `adb logcat` can lift
/// it off a phone that gives no other way in (a release build has no `run-as`).
///
/// <see cref="MemoryReport"/> answers a person at the console in a screenful. This one answers a
/// script. Godot 4.8 does not give scripts the renderer's texture list
/// (<c>RenderingServer::texture_debug_usage</c> is C++ only, the editor's Video RAM tab), so on
/// the OpenGL renderer the census asks the driver itself: every texture, renderbuffer and buffer
/// name in the context, with its real size, levels and format. A texture gets a name from its
/// file, or from whoever holds it: a node, a material's uniform, a theme, a font, a C# cache.
/// Beside that: the renderer's counters, the collector's heap, loaded audio, images kept on the
/// CPU side, nodes by class and, on Linux and Android, the process's own address space from
/// <c>/proc/self/smaps</c>, the only place the native heap shows who it is: an allocation above
/// the allocator's small classes is a mapping of its own, and its size names its owner.
///
/// It reads and counts. It changes nothing in the game.
/// Console: <c>memory log [label]</c>. Without hands: start the game with
/// <c>--memory-watch[=seconds]</c> and it writes one census every so many seconds.
/// The one thing here that does change the game is <c>--memory-probe</c>, a test-build argument.
/// </summary>
public static class MemoryCensus
{
    public const string Prefix = "DOF_MEM|";
    private const int LinesPerFrame = 150;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Queue<string> Pending = new();
    private static bool _pumping, _watchInstalled;
    private static double _watchSeconds;
    private static int _watchCount, _probeAfter;
    private static HashSet<string> _probeClasses;
    private static string _probeNote = "";

    /// <summary>Build the census, queue it for the log, write it to a file. Returns what a console wants to show.</summary>
    public static string Log(string stage)
    {
        stage = Clean(string.IsNullOrWhiteSpace(stage) ? "manual" : stage.Trim());
        var lines = Build(stage);
        var file = WriteFile(stage, lines);
        var tree = Engine.GetMainLoop() as SceneTree;
        lock (Pending)
        {
            foreach (var line in lines) Pending.Enqueue(line);
            if (tree is null) Drain(int.MaxValue);
            else if (!_pumping) { _pumping = true; tree.ProcessFrame += Pump; }
        }
        var head = lines.Where(line => line.StartsWith("textotal|", StringComparison.Ordinal) ||
                                       line.StartsWith("gc|", StringComparison.Ordinal) ||
                                       line.StartsWith("imagetotal|", StringComparison.Ordinal) ||
                                       line.StartsWith("audiototal|", StringComparison.Ordinal));
        return $"{lines.Count} lines are going to the log behind '{Prefix}'" +
               (file.Length > 0 ? $"; the same text is in {file}" : "") + "\n" + string.Join("\n", head);
    }

    /// <summary><c>--memory-watch[=seconds]</c>: a census every so many seconds, the first after twenty.</summary>
    public static void InstallWatch(SceneTree tree)
    {
        if (_watchInstalled || tree is null) return;
        _watchInstalled = true;
        try
        {
            foreach (var argument in OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()))
            {
                if (argument == "--memory-watch") _watchSeconds = 60;
                else if (argument.StartsWith("--memory-watch=", StringComparison.Ordinal) &&
                         double.TryParse(argument["--memory-watch=".Length..], NumberStyles.Float, Inv, out var seconds))
                    _watchSeconds = Math.Clamp(seconds, 5, 3600);
                else if (argument.StartsWith("--memory-probe=", StringComparison.Ordinal))
                {
                    // --memory-probe=Label3D,Sprite3D@9: after the ninth census free every node of these classes.
                    var parts = argument["--memory-probe=".Length..].Split('@');
                    _probeClasses = new HashSet<string>(parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
                    _probeAfter = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, Inv, out var after) ? after : 8;
                }
            }
            if (_watchSeconds <= 0) return;
            GD.Print($"{Prefix}watch|every_s={_watchSeconds.ToString("0", Inv)}");
            Arm(tree, Math.Min(_watchSeconds, 20));
        }
        catch (Exception error) { GD.Print($"{Prefix}error|watch|{Clean(error.Message)}"); }
    }

    private static void Arm(SceneTree tree, double seconds) =>
        tree.CreateTimer(seconds, true, false, true).Timeout += Tick;

    private static void Tick()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        _watchCount++;
        try { Log("watch" + _watchCount.ToString(Inv)); }
        catch (Exception error) { GD.Print($"{Prefix}error|watch|{Clean(error.Message)}"); }
        if (_probeClasses is { Count: > 0 } && _watchCount == _probeAfter)
            try { Probe(tree); }
            catch (Exception error) { GD.Print($"{Prefix}error|probe|{Clean(error.Message)}"); }
        Arm(tree, _watchSeconds);
    }

    /// <summary>
    /// A measurement that breaks the picture on purpose: every node of the named classes is freed,
    /// so that the census before and the census after differ by exactly what those nodes held -
    /// in the native heap, in the driver's buffers, in graphics memory. Only from the command
    /// line (<c>--memory-probe=Label3D,Sprite3D@9</c>), only on a test build: the game's own code
    /// still points at the freed nodes.
    /// </summary>
    private static void Probe(SceneTree tree)
    {
        var doomed = new List<Node>();
        void Find(Node node)
        {
            if (_probeClasses.Contains(node.GetClass())) { doomed.Add(node); return; }
            foreach (var child in node.GetChildren(true)) Find(child);
        }
        Find(tree.Root);
        foreach (var node in doomed) node.QueueFree();
        _probeNote = $"probe|freed={doomed.Count}|classes={string.Join(",", _probeClasses)}|after=watch{_watchCount}";
        GD.Print(Prefix + _probeNote);
    }

    private static void Pump()
    {
        lock (Pending)
        {
            Drain(LinesPerFrame);
            if (Pending.Count > 0) return;
            _pumping = false;
            if (Engine.GetMainLoop() is SceneTree tree) tree.ProcessFrame -= Pump;
        }
    }

    // A phone's log daemon drops lines when thousands arrive in one burst, so they go a frame at a time.
    private static void Drain(int limit)
    {
        for (var sent = 0; sent < limit && Pending.Count > 0; sent++) GD.Print(Prefix + Pending.Dequeue());
    }

    private static string WriteFile(string stage, List<string> lines)
    {
        try
        {
            var folder = Platform.BootCrashDiagnostics.AccessibleLogDirectory;
            if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(OS.GetUserDataDir(), "logs");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"memory-{stage}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.txt");
            File.WriteAllLines(file, lines.Select(line => Prefix + line));
            return file;
        }
        catch { return ""; }
    }

    private static string Clean(string text) =>
        (text ?? "").Replace('|', '/').Replace('\n', ' ').Replace('\r', ' ');

    private static string Runtime() =>
        (Type.GetType("Mono.RuntimeStructs") is not null ? "Mono " : "CoreCLR ") + System.Environment.Version;

    public static List<string> Build(string stage)
    {
        var lines = new List<string>(4096);
        var tree = Engine.GetMainLoop() as SceneTree;
        var scene = tree?.CurrentScene?.Name.ToString() ?? "-";
        lines.Add($"begin|{stage}|{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}|scene={Clean(scene)}|os={OS.GetName()}|" +
                  $"renderer={RenderingServer.GetCurrentRenderingMethod()}|adapter={Clean(RenderingServer.GetVideoAdapterName())}|" +
                  $"runtime={Runtime()}|uptime_s={(Time.GetTicksMsec() / 1000).ToString(Inv)}");
        if (_probeNote.Length > 0) lines.Add(_probeNote);
        // The collector first: everything below makes garbage of its own.
        Section(lines, "gc", () => Collector(lines));
        Section(lines, "monitor", () => Monitors(lines, tree));
        Section(lines, "proc", () => Process(lines));
        Section(lines, "smaps", () => AddressSpace(lines));
        Section(lines, "malloc", () => NativeHeap(lines));
        var walk = new Walk();
        Section(lines, "walk", () => { if (tree is not null) walk.Visit(tree.Root); });
        Section(lines, "globals", walk.Globals);
        Section(lines, "themes", walk.Themes);
        Section(lines, "statics", walk.Statics);
        Section(lines, "fonts", () => Fonts(lines, walk));
        Section(lines, "tex", () => Textures(lines, walk));
        Section(lines, "glbuffers", () => Buffers(lines));
        Section(lines, "images", () => Images(lines, walk));
        Section(lines, "audio", () => Audio(lines, walk));
        Section(lines, "nodes", () => Nodes(lines, walk));
        lines.Add($"end|{stage}|lines={(lines.Count + 1).ToString(Inv)}");
        return lines;
    }

    private static void Section(List<string> lines, string name, Action body)
    {
        try { body(); }
        catch (Exception error) { lines.Add($"error|{name}|{error.GetType().Name}: {Clean(error.Message)}"); }
    }

    private static void Collector(List<string> lines)
    {
        var info = GC.GetGCMemoryInfo();
        lines.Add($"gc|heap={info.HeapSizeBytes}|committed={info.TotalCommittedBytes}|fragmented={info.FragmentedBytes}|" +
                  $"total_memory={GC.GetTotalMemory(false)}|allocated_total={GC.GetTotalAllocatedBytes(false)}|" +
                  $"memory_load={info.MemoryLoadBytes}|available={info.TotalAvailableMemoryBytes}|" +
                  $"high_load_threshold={info.HighMemoryLoadThresholdBytes}|" +
                  $"collections={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}|" +
                  $"index={info.Index}|generation={info.Generation}|compacted={info.Compacted}|concurrent={info.Concurrent}");
        var generations = info.GenerationInfo;
        for (var index = 0; index < generations.Length; index++)
            lines.Add($"gcgen|{index}|size_after={generations[index].SizeAfterBytes}|fragmentation_after={generations[index].FragmentationAfterBytes}");
    }

    private static void Monitors(List<string> lines, SceneTree tree)
    {
        void Add(string name, Performance.Monitor monitor) =>
            lines.Add($"monitor|{name}|{Performance.GetMonitor(monitor).ToString("0", Inv)}");
        Add("video_bytes", Performance.Monitor.RenderVideoMemUsed);
        Add("texture_bytes", Performance.Monitor.RenderTextureMemUsed);
        Add("buffer_bytes", Performance.Monitor.RenderBufferMemUsed);
        Add("objects", Performance.Monitor.ObjectCount);
        Add("nodes", Performance.Monitor.ObjectNodeCount);
        Add("resources", Performance.Monitor.ObjectResourceCount);
        Add("orphan_nodes", Performance.Monitor.ObjectOrphanNodeCount);
        // Zero in a release template: the engine counts its own allocations only when built with debug checks.
        Add("static_bytes", Performance.Monitor.MemoryStatic);
        Add("static_max_bytes", Performance.Monitor.MemoryStaticMax);
        Add("message_buffer_max_bytes", Performance.Monitor.MemoryMessageBufferMax);
        Add("draw_calls", Performance.Monitor.RenderTotalDrawCallsInFrame);
        Add("objects_in_frame", Performance.Monitor.RenderTotalObjectsInFrame);
        Add("primitives_in_frame", Performance.Monitor.RenderTotalPrimitivesInFrame);
        if (tree?.Root is { } root)
        {
            var window = DisplayServer.WindowGetSize();
            lines.Add($"screen|window={window.X}x{window.Y}|root={root.Size.X}x{root.Size.Y}|scaling_3d={root.Scaling3DScale.ToString("0.###", Inv)}|" +
                      $"msaa_3d={root.Msaa3D}|msaa_2d={root.Msaa2D}|hdr_2d={root.UseHdr2D}");
        }
    }

    private static void Process(List<string> lines)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        lines.Add($"proc|private_bytes={process.PrivateMemorySize64}|working_set_bytes={process.WorkingSet64}");
        const string status = "/proc/self/status";
        if (!File.Exists(status)) return;
        var wanted = new[] { "VmSize", "VmHWM", "VmRSS", "RssAnon", "RssFile", "RssShmem", "VmSwap", "VmData", "VmLib", "VmPTE", "Threads" };
        var found = new List<string>();
        foreach (var line in File.ReadLines(status))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || Array.IndexOf(wanted, line[..colon]) < 0) continue;
            found.Add($"{line[..colon]}={line[(colon + 1)..].Replace("kB", "").Trim()}");
        }
        lines.Add("status_kb|" + string.Join("|", found));
    }

    private sealed class Mapping
    {
        public string Name = "", Permissions = "", Category = "";
        public long Size, Rss, Pss, Swap, SwapPss;
        public long Held => Rss + Swap;
    }

    private static string Category(string name)
    {
        if (name.Length == 0) return "anon:unnamed";
        if (name.StartsWith("[anon:scudo:primary", StringComparison.Ordinal)) return "native:scudo:primary";
        if (name.StartsWith("[anon:scudo:secondary", StringComparison.Ordinal)) return "native:scudo:secondary";
        if (name.StartsWith("[anon:scudo", StringComparison.Ordinal)) return "native:scudo:other";
        if (name.StartsWith("[anon:libc_malloc", StringComparison.Ordinal) || name == "[heap]" ||
            name.StartsWith("[anon:GWP-ASan", StringComparison.Ordinal)) return "native:libc_malloc";
        if (name.StartsWith("[anon:dalvik", StringComparison.Ordinal) || name.StartsWith("/dev/ashmem/dalvik", StringComparison.Ordinal) ||
            name.StartsWith("/memfd:jit", StringComparison.Ordinal)) return "dalvik";
        if (name.StartsWith("[stack", StringComparison.Ordinal) || name.StartsWith("[anon:stack_and_tls", StringComparison.Ordinal) ||
            name.StartsWith("[anon:thread signal stack", StringComparison.Ordinal)) return "stacks";
        if (name.StartsWith("/dev/kgsl", StringComparison.Ordinal) || name.StartsWith("/dev/mali", StringComparison.Ordinal) ||
            name.StartsWith("/dev/dri", StringComparison.Ordinal) || name.StartsWith("/dev/ion", StringComparison.Ordinal) ||
            name.StartsWith("/dev/sgpu", StringComparison.Ordinal) || name.Contains("dmabuf", StringComparison.Ordinal))
            return "gpu:" + name.TrimStart('/').Replace("dev/", "").Replace(" (deleted)", "");
        var file = name.Replace(" (deleted)", "");
        if (file.EndsWith(".so", StringComparison.Ordinal)) return "code:so";
        if (file.EndsWith(".apk", StringComparison.Ordinal)) return "file:apk";
        if (file.EndsWith(".dex", StringComparison.Ordinal) || file.EndsWith(".vdex", StringComparison.Ordinal) ||
            file.EndsWith(".oat", StringComparison.Ordinal) || file.EndsWith(".odex", StringComparison.Ordinal) ||
            file.EndsWith(".art", StringComparison.Ordinal) || file.EndsWith(".jar", StringComparison.Ordinal)) return "code:dalvik";
        if (file.EndsWith(".ttf", StringComparison.Ordinal) || file.EndsWith(".otf", StringComparison.Ordinal) ||
            file.EndsWith(".ttc", StringComparison.Ordinal)) return "file:fonts";
        if (file.EndsWith(".dll", StringComparison.Ordinal)) return "code:dll";
        if (name.StartsWith("[anon:", StringComparison.Ordinal)) return "anon:" + name[6..].TrimEnd(']');
        if (name.StartsWith('/')) return "file:other";
        return "other:" + name;
    }

    /// <summary>
    /// The process's address space by owner. The system's own memory report (`dumpsys meminfo`)
    /// is this table summed into seven rows; here the rows stay apart, and the large native
    /// allocations are listed by size.
    /// </summary>
    private static void AddressSpace(List<string> lines)
    {
        const string smaps = "/proc/self/smaps";
        if (!File.Exists(smaps)) { lines.Add("smaps|unavailable"); return; }
        var maps = new List<Mapping>(8192);
        Mapping current = null;
        foreach (var line in File.ReadLines(smaps))
        {
            if (line.Length == 0) continue;
            if (!char.IsUpper(line[0]))
            {
                // address-range perms offset dev inode name
                var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                current = new Mapping { Permissions = parts.Length > 1 ? parts[1] : "", Name = parts.Length > 5 ? parts[5].Trim() : "" };
                current.Category = Category(current.Name);
                maps.Add(current);
                continue;
            }
            if (current is null) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line.AsSpan(0, colon);
            var isSize = key.SequenceEqual("Size"); var isRss = key.SequenceEqual("Rss"); var isPss = key.SequenceEqual("Pss");
            var isSwap = key.SequenceEqual("Swap"); var isSwapPss = key.SequenceEqual("SwapPss");
            if (!(isSize || isRss || isPss || isSwap || isSwapPss)) continue;
            var value = line.AsSpan(colon + 1).Trim();
            var space = value.IndexOf(' ');
            if (space > 0) value = value[..space];
            if (!long.TryParse(value, NumberStyles.Integer, Inv, out var kilobytes)) continue;
            if (isSize) current.Size = kilobytes; else if (isRss) current.Rss = kilobytes; else if (isPss) current.Pss = kilobytes;
            else if (isSwap) current.Swap = kilobytes; else current.SwapPss = kilobytes;
        }

        lines.Add($"smapstotal_kb|pss={maps.Sum(m => m.Pss)}|swap_pss={maps.Sum(m => m.SwapPss)}|rss={maps.Sum(m => m.Rss)}|" +
                  $"swap={maps.Sum(m => m.Swap)}|size={maps.Sum(m => m.Size)}|mappings={maps.Count}");
        foreach (var group in maps.GroupBy(m => m.Category)
                     .Select(g => (Name: g.Key, Pss: g.Sum(m => m.Pss), SwapPss: g.Sum(m => m.SwapPss), Rss: g.Sum(m => m.Rss),
                         Swap: g.Sum(m => m.Swap), Size: g.Sum(m => m.Size), Count: g.Count()))
                     .Where(g => g.Pss + g.SwapPss + g.Rss > 0)
                     .OrderByDescending(g => g.Pss + g.SwapPss))
            lines.Add($"smaps_kb|{Clean(group.Name)}|pss={group.Pss}|swap_pss={group.SwapPss}|rss={group.Rss}|swap={group.Swap}|size={group.Size}|mappings={group.Count}");

        foreach (var library in maps.Where(m => m.Category is "code:so" or "code:dll" or "file:apk" or "file:other" or "file:fonts")
                     .GroupBy(m => m.Name)
                     .Select(g => (Name: g.Key, Pss: g.Sum(m => m.Pss), Rss: g.Sum(m => m.Rss), Swap: g.Sum(m => m.SwapPss)))
                     .OrderByDescending(g => g.Pss + g.Swap).Take(25))
            lines.Add($"file_kb|pss={library.Pss}|swap_pss={library.Swap}|rss={library.Rss}|{Clean(library.Name)}");

        // Anonymous memory by mapping size. A native allocation too large for the allocator's size
        // classes is a mapping of its own, so many mappings of one size are one owner's objects.
        static bool Anonymous(Mapping m) => m.Category.StartsWith("native:", StringComparison.Ordinal) || m.Category.StartsWith("anon:", StringComparison.Ordinal);
        foreach (var size in maps.Where(m => Anonymous(m) && m.Held > 0)
                     .GroupBy(m => (m.Category, m.Size))
                     .Select(g => (g.Key.Category, g.Key.Size, Count: g.Count(), Rss: g.Sum(m => m.Rss), Swap: g.Sum(m => m.Swap)))
                     .OrderByDescending(g => g.Rss + g.Swap).Take(160))
            lines.Add($"mapsize_kb|{Clean(size.Category)}|size={size.Size}|count={size.Count}|rss={size.Rss}|swap={size.Swap}");
        foreach (var bucket in maps.Where(m => Anonymous(m) && m.Held > 0)
                     .GroupBy(m => (m.Category, Bucket: Bucket(m.Size)))
                     .Select(g => (g.Key.Category, g.Key.Bucket, Count: g.Count(), Rss: g.Sum(m => m.Rss), Swap: g.Sum(m => m.Swap), Size: g.Sum(m => m.Size)))
                     .OrderBy(g => g.Category, StringComparer.Ordinal).ThenBy(g => g.Bucket))
            lines.Add($"mapbucket_kb|{Clean(bucket.Category)}|upto={bucket.Bucket}|count={bucket.Count}|rss={bucket.Rss}|swap={bucket.Swap}|size={bucket.Size}");
    }

    private static long Bucket(long kilobytes)
    {
        long limit = 64;
        while (limit < kilobytes) limit *= 4;
        return limit;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr OpenFn([MarshalAs(UnmanagedType.LPStr)] string path, [MarshalAs(UnmanagedType.LPStr)] string mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CloseFn(IntPtr stream);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MallocInfoFn(int options, IntPtr stream);

    /// <summary>
    /// The native heap's small blocks by the size that was asked for. Android's allocator answers
    /// `malloc_info` with one line per size: how many live blocks of exactly that many bytes
    /// there are, for every block under 64 KB (the larger ones are the mappings listed above).
    /// A size and a count are a fingerprint: 2,400 blocks of one size beside 2,400 labels on the
    /// map say whose they are. It stops other threads' allocations for the moment of counting.
    /// </summary>
    private static void NativeHeap(List<string> lines)
    {
        if (OS.GetName() != "Android") return;
        if (!NativeLibrary.TryLoad("libc.so", out var libc)) { lines.Add("malloc|unavailable"); return; }
        T Export<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(libc, name, out var address) && address != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
        var open = Export<OpenFn>("fopen"); var close = Export<CloseFn>("fclose"); var info = Export<MallocInfoFn>("malloc_info");
        if (open is null || close is null || info is null) { lines.Add("malloc|unavailable"); return; }
        var path = Path.Combine(OS.GetUserDataDir(), "malloc_info.tmp");
        var stream = open(path, "w");
        if (stream == IntPtr.Zero) { lines.Add("malloc|unwritable"); return; }
        int result;
        try { result = info(0, stream); }
        finally { close(stream); }
        var sizes = new List<(long Size, long Count)>();
        foreach (var line in File.ReadLines(path))
        {
            // <alloc size="48" count="12345"/>
            var at = line.IndexOf("size=\"", StringComparison.Ordinal);
            var count = line.IndexOf("count=\"", StringComparison.Ordinal);
            if (at < 0 || count < 0) continue;
            at += 6; count += 7;
            var sizeEnd = line.IndexOf('"', at); var countEnd = line.IndexOf('"', count);
            if (sizeEnd < 0 || countEnd < 0) continue;
            if (long.TryParse(line.AsSpan(at, sizeEnd - at), NumberStyles.Integer, Inv, out var bytes) &&
                long.TryParse(line.AsSpan(count, countEnd - count), NumberStyles.Integer, Inv, out var blocks))
                sizes.Add((bytes, blocks));
        }
        try { File.Delete(path); } catch { }
        lines.Add($"malloctotal|result={result}|sizes={sizes.Count}|blocks={sizes.Sum(s => s.Count)}|bytes={sizes.Sum(s => s.Size * s.Count)}");
        static long Power(long size) { long limit = 16; while (limit < size) limit *= 2; return limit; }
        foreach (var group in sizes.GroupBy(s => Power(s.Size)).OrderBy(g => g.Key))
            lines.Add($"mallocbucket|upto={group.Key}|blocks={group.Sum(s => s.Count)}|bytes={group.Sum(s => s.Size * s.Count)}");
        foreach (var size in sizes.OrderByDescending(s => s.Size * s.Count).Take(220))
            lines.Add($"malloc|size={size.Size}|count={size.Count}|bytes={size.Size * size.Count}");
    }

    /// <summary>
    /// One pass over everything that can be reached: the scene, the themes, the game's own C#
    /// caches. It finds who uses which texture, which images stay on the CPU side, which streams
    /// are attached, what the nodes are.
    /// </summary>
    private sealed class Walk
    {
        public readonly Dictionary<ulong, (Texture Texture, string Label)> Owned = new();
        public readonly Dictionary<Rid, string> ByRid = new();
        public readonly Dictionary<ulong, (Image Image, string Where)> ImagesHeld = new();
        public readonly Dictionary<string, int> Classes = new(StringComparer.Ordinal);
        public readonly List<(AudioStream Stream, string Where, string State)> Streams = new();
        public readonly Dictionary<ulong, Font> FontsSeen = new();
        public readonly Dictionary<ulong, Theme> ThemesSeen = new();
        public int Nodes, Controls, FieldsRead;
        private readonly HashSet<ulong> _materials = new();
        private readonly HashSet<object> _holders = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Type, bool> _mayHold = new();
        private static readonly Assembly Game = typeof(MemoryCensus).Assembly;
        private static readonly StringName FontName = "font";
        private static readonly StringName[] RichFonts = { "normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font" };
        private static readonly StringName[] BoxNames = { "panel", "normal", "hover", "pressed", "disabled", "focus", "background", "fill" };

        public void Own(Texture texture, string where)
        {
            if (texture is null) return;
            if (texture is AtlasTexture atlas) { Own(atlas.Atlas, where); return; }
            var rid = texture.GetRid();
            if (!rid.IsValid || Owned.ContainsKey(rid.Id)) return;
            var path = texture.ResourcePath;
            var label = string.IsNullOrEmpty(path) ? "@" + where : path;
            Owned[rid.Id] = (texture, label);
            ByRid[rid] = label;
        }

        private void OwnValue(Variant value, string where)
        {
            if (value.VariantType == Variant.Type.Object) { if (value.AsGodotObject() is Texture texture) Own(texture, where); }
            else if (value.VariantType == Variant.Type.Array)
                foreach (var item in value.AsGodotArray()) OwnValue(item, where);
        }

        private void Material(Material material, string where)
        {
            if (material is null || !_materials.Add(material.GetInstanceId())) return;
            if (material is ShaderMaterial { Shader: { } shader } shaded)
            {
                foreach (var uniform in shader.GetShaderUniformList())
                {
                    var name = uniform.AsGodotDictionary()["name"].AsString();
                    OwnValue(shaded.GetShaderParameter(name), $"{where}:{name}");
                }
            }
            else if (material is BaseMaterial3D standard)
            {
                Own(standard.AlbedoTexture, where + ":albedo");
                Own(standard.NormalTexture, where + ":normal");
                Own(standard.EmissionTexture, where + ":emission");
                Own(standard.RoughnessTexture, where + ":roughness");
                Own(standard.MetallicTexture, where + ":metallic");
            }
            Material(material.NextPass, where + ":next");
        }

        private void Box(StyleBox box, string where)
        {
            if (box is StyleBoxTexture textured) Own(textured.Texture, where);
        }

        private void Remember(Font font)
        {
            if (font is null || !FontsSeen.TryAdd(font.GetInstanceId(), font)) return;
            if (font is FontVariation variation) Remember(variation.BaseFont);
            foreach (var fallback in font.Fallbacks) Remember(fallback);
        }

        public void Globals()
        {
            // On GLES exports this editor-only query logs an engine error and
            // synchronises with the render thread. Driver totals still include
            // globals, even when their names aren't available.
            if (Engine.IsEditorHint())
                foreach (var name in RenderingServer.GlobalShaderParameterGetList())
                    OwnValue(RenderingServer.GlobalShaderParameterGet(name), "global:" + name);
            Remember(ThemeDB.FallbackFont);
            if (ThemeDB.GetProjectTheme() is { } project) ThemesSeen.TryAdd(project.GetInstanceId(), project);
            if (ThemeDB.GetDefaultTheme() is { } standard) ThemesSeen.TryAdd(standard.GetInstanceId(), standard);
        }

        public void Themes()
        {
            foreach (var theme in ThemesSeen.Values)
            {
                foreach (var type in theme.GetIconTypeList())
                    foreach (var name in theme.GetIconList(type)) Own(theme.GetIcon(name, type), $"theme:{type}/{name}");
                foreach (var type in theme.GetStyleboxTypeList())
                    foreach (var name in theme.GetStyleboxList(type)) Box(theme.GetStylebox(name, type), $"theme:{type}/{name}");
                foreach (var type in theme.GetFontTypeList())
                    foreach (var name in theme.GetFontList(type)) Remember(theme.GetFont(name, type));
                Remember(theme.DefaultFont);
            }
        }

        public void Visit(Node node)
        {
            Nodes++;
            var type = node.GetClass();
            Classes[type] = Classes.GetValueOrDefault(type) + 1;
            // One of the game's own scripts is known by its class: the engine's name for an unnamed node says nothing.
            var where = node.GetType().Assembly == Game ? node.GetType().Name : node.Name.ToString();
            switch (node)
            {
                case Viewport viewport:
                    Own(viewport.GetTexture(), $"viewport:{where}:{viewport.GetVisibleRect().Size.X.ToString("0", Inv)}x{viewport.GetVisibleRect().Size.Y.ToString("0", Inv)}");
                    break;
                case AudioStreamPlayer player: if (player.Stream is { } a) Streams.Add((a, where, player.Playing ? "playing" : "attached")); break;
                case AudioStreamPlayer2D player2D: if (player2D.Stream is { } b) Streams.Add((b, where, player2D.Playing ? "playing" : "attached")); break;
                case AudioStreamPlayer3D player3D: if (player3D.Stream is { } c) Streams.Add((c, where, player3D.Playing ? "playing" : "attached")); break;
            }
            if (node is CanvasItem canvas)
            {
                Material(canvas.Material, where);
                switch (canvas)
                {
                    case TextureRect rect: Own(rect.Texture, where); break;
                    case NinePatchRect patch: Own(patch.Texture, where); break;
                    case Sprite2D sprite: Own(sprite.Texture, where); break;
                    case TextureButton textured:
                        Own(textured.TextureNormal, where); Own(textured.TexturePressed, where); Own(textured.TextureHover, where);
                        Own(textured.TextureDisabled, where); Own(textured.TextureFocused, where);
                        break;
                    case Button button: Own(button.Icon, where + ":icon"); break;
                    case TextureProgressBar bar: Own(bar.TextureUnder, where); Own(bar.TextureProgress, where); Own(bar.TextureOver, where); break;
                }
                if (canvas is Control control)
                {
                    Controls++;
                    Remember(control.GetThemeFont(FontName));
                    if (control is RichTextLabel)
                        foreach (var name in RichFonts) Remember(control.GetThemeFont(name));
                    if (control.Theme is { } theme) ThemesSeen.TryAdd(theme.GetInstanceId(), theme);
                    foreach (var name in BoxNames)
                        if (control.HasThemeStyleboxOverride(name)) Box(control.GetThemeStylebox(name), where + ":" + name);
                }
            }
            else if (node is GeometryInstance3D geometry)
            {
                Material(geometry.MaterialOverride, where);
                Material(geometry.MaterialOverlay, where + ":overlay");
                if (geometry is MeshInstance3D { Mesh: { } mesh } meshed)
                    for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++) Material(meshed.GetActiveMaterial(surface), where);
                else if (geometry is MultiMeshInstance3D { Multimesh.Mesh: { } instanced })
                    for (var surface = 0; surface < instanced.GetSurfaceCount(); surface++) Material(instanced.SurfaceGetMaterial(surface), where);
                else if (geometry is Sprite3D sprite3D) Own(sprite3D.Texture, where);
            }
            // What the game's own scripts keep in their fields: caches of textures, images kept after upload.
            if (node.GetType().Assembly == Game) Fields(node, where, 0);
            foreach (var child in node.GetChildren(true)) Visit(child);
        }

        /// <summary>
        /// Static caches of the game's presentation code. Reading a static field runs its type's
        /// initialiser if nothing has yet; these are caches that start empty, and the simulation's
        /// own types are left alone.
        /// </summary>
        public void Statics()
        {
            Type[] types;
            try { types = Game.GetTypes(); }
            catch (ReflectionTypeLoadException partial) { types = partial.Types.Where(type => type is not null).ToArray(); }
            foreach (var type in types)
            {
                if (type.IsGenericTypeDefinition || type.IsEnum || type.IsInterface) continue;
                if (type.Namespace is { } space && space.StartsWith("DealOrForce.Simulation", StringComparison.Ordinal)) continue;
                foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.IsLiteral || !Direct(field.FieldType)) continue;
                    object value;
                    try { value = field.GetValue(null); } catch { continue; }
                    FieldsRead++;
                    try { Value(value, $"{type.Name}.{field.Name}", 0); } catch { }
                }
            }
        }

        private void Fields(object holder, string where, int depth)
        {
            if (holder is null || depth > 2 || !_holders.Add(holder) || _holders.Count > 100_000) return;
            for (var type = holder.GetType(); type is not null && type.Assembly == Game; type = type.BaseType)
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!MayHold(field.FieldType)) continue;
                    object value;
                    try { value = field.GetValue(holder); } catch { continue; }
                    FieldsRead++;
                    try { Value(value, $"{where}.{field.Name}", depth); } catch { }
                }
        }

        private void Value(object value, string where, int depth)
        {
            switch (value)
            {
                case null: case string: return;
                case Texture texture: Own(texture, where); return;
                case Image image: ImagesHeld.TryAdd(image.GetInstanceId(), (image, where)); return;
                case Material material: Material(material, where); return;
                case StyleBox box: Box(box, where); return;
                case Font font: Remember(font); return;
                case Theme theme: ThemesSeen.TryAdd(theme.GetInstanceId(), theme); return;
                case AudioStream stream: Streams.Add((stream, where, "held")); return;
                case GodotObject: return; // nodes are met in the tree; other engine objects are not opened
                case IDictionary dictionary:
                {
                    var seen = 0;
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        if (++seen > 20_000) break;
                        Value(entry.Value, $"{where}[{Clean(Convert.ToString(entry.Key, Inv))}]", depth + 1);
                        if (entry.Key is GodotObject) Value(entry.Key, where + "[key]", depth + 1);
                    }
                    return;
                }
                case ICollection collection:
                {
                    var index = 0;
                    foreach (var item in collection)
                    {
                        if (index >= 20_000) break;
                        Value(item, $"{where}[{index++}]", depth + 1);
                    }
                    return;
                }
                case System.Runtime.CompilerServices.ITuple tuple:
                    for (var index = 0; index < tuple.Length; index++) Value(tuple[index], where, depth);
                    return;
            }
            var type = value.GetType();
            if (!type.IsValueType && type.Assembly == Game && MayHold(type)) Fields(value, where, depth + 1);
        }

        /// <summary>A declared type that leads to an engine resource without passing through the game's own classes.</summary>
        private bool Direct(Type type)
        {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(object) || type.IsPointer) return false;
            if (typeof(Resource).IsAssignableFrom(type)) return true;
            if (type.IsArray) return Direct(type.GetElementType());
            return type.IsGenericType && type.GetGenericArguments().Any(Direct);
        }

        /// <summary>Could a value of this declared type lead to an engine resource at all?</summary>
        private bool MayHold(Type type)
        {
            if (type is null || type.IsPrimitive || type.IsEnum || type == typeof(string) || type.IsPointer) return false;
            if (_mayHold.TryGetValue(type, out var known)) return known;
            _mayHold[type] = false; // a type that refers to itself does not hold through itself
            bool result;
            if (typeof(GodotObject).IsAssignableFrom(type)) result = typeof(Resource).IsAssignableFrom(type) || type.IsAssignableFrom(typeof(Resource));
            else if (type == typeof(object)) result = false;
            else if (type.IsArray) result = MayHold(type.GetElementType());
            else if (type.IsGenericType) result = type.GetGenericArguments().Any(MayHold);
            else if (type.Assembly == Game && !type.IsValueType)
                result = !(type.Namespace is { } space && space.StartsWith("DealOrForce.Simulation", StringComparison.Ordinal)) &&
                         type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Any(field => MayHold(field.FieldType));
            else result = false;
            _mayHold[type] = result;
            return result;
        }
    }

    private static void Fonts(List<string> lines, Walk walk)
    {
        var server = TextServerManager.GetPrimaryInterface();
        foreach (var font in walk.FontsSeen.Values)
        {
            var name = string.IsNullOrEmpty(font.ResourcePath) ? font.GetClass() + ":" + font.GetFontName() : font.ResourcePath;
            long data = -1;
            if (font is FontFile file) try { data = file.Data?.LongLength ?? 0; } catch { data = -1; }
            long sizes = 0, textures = 0;
            if (font is not FontVariation && server is not null)
                foreach (var rid in font.GetRids())
                {
                    if (!rid.IsValid) continue;
                    foreach (var size in server.FontGetSizeCacheList(rid))
                    {
                        sizes++;
                        long count = server.FontGetTextureCount(rid, size);
                        textures += count;
                        if (count <= 0) continue;
                        // The atlas a glyph sits in is the only road from a font to the renderer's texture.
                        var found = new HashSet<ulong>();
                        foreach (var glyph in server.FontGetGlyphList(rid, size))
                        {
                            var texture = server.FontGetGlyphTextureRid(rid, size, glyph);
                            if (!texture.IsValid || !found.Add(texture.Id)) continue;
                            walk.ByRid.TryAdd(texture, $"@font:{name}:{size.X}");
                            if (found.Count >= count) break;
                        }
                    }
                }
            lines.Add($"font|data_bytes={data}|sizes={sizes}|atlases={textures}|{font.GetClass()}|{Clean(name)}");
        }
    }

    private readonly record struct TextureRow(long Bytes, int Width, int Height, int Depth, string Format, int Levels, string Kind, string Name);

    private static void Textures(List<string> lines, Walk walk)
    {
        var rows = new List<TextureRow>();
        var source = "scene";
        var driver = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility" ? Gl.Open() : null;
        if (driver is not null)
        {
            // The renderer's name for a texture is the driver's name for it: that is the bridge from the list to the owners.
            var labels = new Dictionary<uint, string>();
            foreach (var pair in walk.ByRid)
            {
                ulong handle;
                try { handle = RenderingServer.TextureGetNativeHandle(pair.Key); } catch { continue; }
                if (handle != 0 && handle <= uint.MaxValue) labels.TryAdd((uint)handle, pair.Value);
            }
            foreach (var found in driver.Textures())
                rows.Add(new TextureRow(found.Bytes, found.Width, found.Height, found.Depth, found.Format, found.Levels, found.Kind,
                    labels.TryGetValue(found.Name, out var label) ? label : "?"));
            foreach (var buffer in driver.Renderbuffers())
                rows.Add(new TextureRow(buffer.Bytes, buffer.Width, buffer.Height, buffer.Depth, buffer.Format, 1, buffer.Kind, "@renderbuffer"));
            if (rows.Count > 0) source = "gl";
        }
        if (rows.Count == 0)
            foreach (var owned in walk.Owned.Values)
            {
                Image.Format format; int width, height, depth = 1; var kind = "2d";
                switch (owned.Texture)
                {
                    case Texture2D flat: width = flat.GetWidth(); height = flat.GetHeight(); format = RenderingServer.TextureGetFormat(flat.GetRid()); break;
                    case TextureLayered layered: width = layered.GetWidth(); height = layered.GetHeight(); depth = layered.GetLayers(); format = layered.GetFormat(); kind = "layered"; break;
                    case Texture3D volume: width = volume.GetWidth(); height = volume.GetHeight(); depth = volume.GetDepth(); format = volume.GetFormat(); kind = "3d"; break;
                    default: continue;
                }
                rows.Add(new TextureRow(MemoryReport.Size(width, height, depth, format, false), width, height, depth, format.ToString(), 1, kind, owned.Label));
            }
        rows.Sort((left, right) => right.Bytes.CompareTo(left.Bytes));

        var listed = rows.Sum(row => row.Bytes);
        var counted = (long)Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed);
        lines.Add($"textotal|source={source}|count={rows.Count}|bytes={listed}|named={rows.Count(row => row.Name != "?")}|" +
                  $"named_bytes={rows.Where(row => row.Name != "?").Sum(row => row.Bytes)}|monitor_texture_bytes={counted}|" +
                  $"reached_objects={walk.Owned.Count}|fields_read={walk.FieldsRead}");
        foreach (var format in rows.GroupBy(row => row.Format)
                     .Select(g => (g.Key, Count: g.Count(), Bytes: g.Sum(row => row.Bytes))).OrderByDescending(g => g.Bytes))
            lines.Add($"texfmt|{format.Key}|count={format.Count}|bytes={format.Bytes}");
        foreach (var place in rows.GroupBy(row => Place(row.Name))
                     .Select(g => (g.Key, Count: g.Count(), Bytes: g.Sum(row => row.Bytes))).OrderByDescending(g => g.Bytes))
            lines.Add($"texplace|{Clean(place.Key)}|count={place.Count}|bytes={place.Bytes}");
        foreach (var shape in rows.Where(row => row.Name == "?")
                     .GroupBy(row => (row.Width, row.Height, row.Depth, row.Format, row.Levels, row.Kind))
                     .Select(g => (g.Key, Count: g.Count(), Bytes: g.Sum(row => row.Bytes))).OrderByDescending(g => g.Bytes).Take(60))
            lines.Add($"texunknown|{shape.Key.Width}x{shape.Key.Height}x{shape.Key.Depth}|{shape.Key.Format}|levels={shape.Key.Levels}|{shape.Key.Kind}|count={shape.Count}|bytes={shape.Bytes}");
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            lines.Add($"tex|{index + 1}|{row.Bytes}|{row.Width}x{row.Height}x{row.Depth}|{row.Format}|levels={row.Levels}|{row.Kind}|{Clean(row.Name)}");
        }
    }

    /// <summary>The folder a texture came from, or the kind of owner it has when it came from no file.</summary>
    private static string Place(string name)
    {
        if (name == "?") return "?";
        if (name.StartsWith('@'))
        {
            if (name.StartsWith("@font:", StringComparison.Ordinal)) return "@font";
            if (name.StartsWith("@viewport:", StringComparison.Ordinal)) return "@viewport";
            if (name.StartsWith("@global:", StringComparison.Ordinal)) return "@global";
            if (name.StartsWith("@theme:", StringComparison.Ordinal)) return "@theme";
            var end = name.IndexOfAny(new[] { ':', '.', '[' });
            return end > 0 ? name[..end] : name;
        }
        var slash = name.LastIndexOf('/');
        return slash > 0 ? name[..slash] : name;
    }

    private static void Buffers(List<string> lines)
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility" || Gl.Open() is not { } driver) return;
        var sizes = driver.Buffers();
        if (sizes.Count == 0) return;
        lines.Add($"glbuffertotal|count={sizes.Count}|bytes={sizes.Sum()}|monitor_buffer_bytes={Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed).ToString("0", Inv)}");
        foreach (var group in sizes.GroupBy(size => size).Select(g => (Size: g.Key, Count: g.Count()))
                     .OrderByDescending(g => g.Size * g.Count).Take(40))
            lines.Add($"glbuffer|bytes_each={group.Size}|count={group.Count}|bytes={group.Size * group.Count}");
    }

    private static void Images(List<string> lines, Walk walk)
    {
        long total = 0;
        var rows = new List<(long Bytes, string Line)>();
        foreach (var held in walk.ImagesHeld.Values)
        {
            long bytes;
            try { bytes = held.Image.GetDataSize(); } catch { continue; }
            total += bytes;
            rows.Add((bytes, $"image|{bytes}|{held.Image.GetWidth()}x{held.Image.GetHeight()}|{held.Image.GetFormat()}|mips={(held.Image.HasMipmaps() ? 1 : 0)}|{Clean(held.Where)}"));
        }
        // Only the images a C# field still points at. One the engine keeps for itself is not visible from here.
        lines.Add($"imagetotal|count={rows.Count}|bytes={total}");
        foreach (var row in rows.OrderByDescending(row => row.Bytes).Take(400)) lines.Add(row.Line);
    }

    private static void Audio(List<string> lines, Walk walk)
    {
        var seen = new HashSet<ulong>();
        long total = 0;
        var count = 0;
        void Add(AudioStream stream, string where, long bytes, string state)
        {
            if (stream is null || !seen.Add(stream.GetInstanceId())) return;
            if (bytes < 0) bytes = Measure(stream);
            double length;
            try { length = stream.GetLength(); } catch { length = -1; }
            if (bytes > 0) total += bytes;
            count++;
            lines.Add($"audio|{bytes}|seconds={length.ToString("0.0", Inv)}|{stream.GetClass()}|{state}|{Clean(where)}");
        }
        var loaded = AudioAssets.Alive();
        foreach (var held in walk.Streams.OrderBy(held => held.State == "held"))
        {
            var id = held.Stream.GetInstanceId();
            var known = loaded.FirstOrDefault(entry => entry.Stream.GetInstanceId() == id);
            var file = known.Stream is null ? held.Stream.ResourcePath : known.Path;
            Add(held.Stream, $"{file} @{held.Where}", known.Stream is null ? -1 : known.Bytes, held.State);
        }
        foreach (var entry in loaded) Add(entry.Stream, entry.Path, entry.Bytes, "alive");
        lines.Add($"audiototal|count={count}|bytes={total}|loaded_since_start={AudioAssets.LoadedSinceStart}");
    }

    /// <summary>The bytes a stream keeps, for one that did not come through <see cref="AudioAssets"/>. Copies them once to count.</summary>
    private static long Measure(AudioStream stream)
    {
        try
        {
            switch (stream)
            {
                case AudioStreamWav wav: return wav.Data?.LongLength ?? 0;
                case AudioStreamMP3 mp3: return mp3.Data?.LongLength ?? 0;
                case AudioStreamOggVorbis { PacketSequence: { } packets }:
                    long sum = 0;
                    foreach (var page in packets.PacketData)
                        foreach (var packet in page) sum += packet.AsByteArray().LongLength;
                    return sum;
            }
        }
        catch { }
        return -1;
    }

    private static void Nodes(List<string> lines, Walk walk)
    {
        lines.Add($"nodetotal|in_tree={walk.Nodes}|controls={walk.Controls}|classes={walk.Classes.Count}");
        foreach (var type in walk.Classes.OrderByDescending(pair => pair.Value).Take(40))
            lines.Add($"nodeclass|{type.Key}|{type.Value}");
    }

    /// <summary>
    /// The OpenGL driver asked directly, on the thread that owns the context (on Android the
    /// engine's main thread is that thread). It binds each name to read its size and puts the
    /// previous bindings back; it creates, changes and deletes nothing.
    /// </summary>
    private sealed class Gl
    {
        public readonly record struct Found(uint Name, long Bytes, int Width, int Height, int Depth, string Format, int Levels, string Kind);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint ErrorFn();
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate byte IsFn(uint name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void BindFn(uint target, uint name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void IntegerFn(uint parameter, ref int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void LevelFn(uint target, int level, uint parameter, ref int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ParameterFn(uint target, uint parameter, ref int value);

        private ErrorFn _error; private IsFn _isTexture, _isRenderbuffer, _isBuffer; private BindFn _bindTexture, _bindRenderbuffer, _bindBuffer;
        private IntegerFn _integer; private LevelFn _level; private ParameterFn _textureParameter, _renderbufferParameter, _bufferParameter;
        private static Gl _opened; private static bool _tried;

        public static Gl Open()
        {
            if (_tried) return _opened is not null && _opened.Current() ? _opened : null;
            _tried = true;
            var libraries = OS.GetName() switch
            {
                "Android" => new[] { "libGLESv3.so", "libGLESv2.so" },
                "Windows" => new[] { "opengl32.dll" },
                _ => new[] { "libGLESv2.so.2", "libGL.so.1" }
            };
            foreach (var library in libraries)
            {
                if (!NativeLibrary.TryLoad(library, out var handle)) continue;
                T Export<T>(string name) where T : Delegate =>
                    NativeLibrary.TryGetExport(handle, name, out var address) && address != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
                var candidate = new Gl
                {
                    _error = Export<ErrorFn>("glGetError"), _isTexture = Export<IsFn>("glIsTexture"), _bindTexture = Export<BindFn>("glBindTexture"),
                    _integer = Export<IntegerFn>("glGetIntegerv"), _level = Export<LevelFn>("glGetTexLevelParameteriv"),
                    _textureParameter = Export<ParameterFn>("glGetTexParameteriv"),
                    _isRenderbuffer = Export<IsFn>("glIsRenderbuffer"), _bindRenderbuffer = Export<BindFn>("glBindRenderbuffer"),
                    _renderbufferParameter = Export<ParameterFn>("glGetRenderbufferParameteriv"),
                    _isBuffer = Export<IsFn>("glIsBuffer"), _bindBuffer = Export<BindFn>("glBindBuffer"),
                    _bufferParameter = Export<ParameterFn>("glGetBufferParameteriv")
                };
                if (candidate._error is null || candidate._isTexture is null || candidate._bindTexture is null ||
                    candidate._integer is null || candidate._level is null) continue;
                _opened = candidate;
                break;
            }
            return _opened is not null && _opened.Current() ? _opened : null;
        }

        private void Flush() { for (var guard = 0; guard < 64 && _error() != 0; guard++) { } }

        /// <summary>Is there a context on this thread at all? Without one every question fails.</summary>
        private bool Current()
        {
            Flush();
            var largest = 0;
            _integer(0x0D33, ref largest); // GL_MAX_TEXTURE_SIZE
            return _error() == 0 && largest > 0;
        }

        // target, the query for what is bound to it, the target the size is asked of, faces
        private static readonly (uint Target, uint Binding, uint Ask, int Faces, string Kind)[] Targets =
        {
            (0x0DE1, 0x8069, 0x0DE1, 1, "2d"),
            (0x8C1A, 0x8C1D, 0x8C1A, 1, "array"),
            (0x8513, 0x8514, 0x8515, 6, "cube"),
            (0x806F, 0x806A, 0x806F, 1, "3d"),
            (0x9100, 0x9104, 0x9100, 1, "multisample")
        };

        public List<Found> Textures()
        {
            var rows = new List<Found>();
            var saved = new int[Targets.Length];
            for (var index = 0; index < Targets.Length; index++) { _integer(Targets[index].Binding, ref saved[index]); if (_error() != 0) saved[index] = -1; }
            Flush();
            uint last = 0;
            for (uint name = 1; name < 2_000_000 && name <= last + 8192; name++)
            {
                if (_isTexture(name) == 0) continue;
                last = name;
                var at = -1;
                for (var index = 0; index < Targets.Length && at < 0; index++)
                {
                    _bindTexture(Targets[index].Target, name);
                    if (_error() == 0) at = index; else Flush();
                }
                if (at < 0) { rows.Add(new Found(name, 0, 0, 0, 0, "unreadable", 0, "?")); continue; }
                var target = Targets[at];
                int width0 = 0, height0 = 0, depth0 = 0, format = 0, samples = 0, levels = 0, top = 1000;
                if (target.Kind != "multisample" && _textureParameter is not null) { _textureParameter(target.Target, 0x813D, ref top); if (_error() != 0) { top = 1000; Flush(); } }
                double bytes = 0;
                for (var level = 0; level <= Math.Min(top, 15); level++)
                {
                    int width = 0, height = 0, depth = 0;
                    _level(target.Ask, level, 0x1000, ref width);
                    if (_error() != 0) { Flush(); break; }
                    if (width <= 0) break;
                    _level(target.Ask, level, 0x1001, ref height);
                    _level(target.Ask, level, 0x8071, ref depth);
                    if (level == 0)
                    {
                        _level(target.Ask, 0, 0x1003, ref format);
                        if (target.Kind == "multisample") _level(target.Ask, 0, 0x9106, ref samples);
                        width0 = width; height0 = height; depth0 = depth;
                    }
                    Flush();
                    bytes += (double)width * Math.Max(1, height) * Math.Max(1, depth) * Bits(format) / 8.0 * target.Faces * Math.Max(1, samples);
                    levels++;
                    if (target.Kind == "multisample") break;
                }
                rows.Add(new Found(name, (long)bytes, width0, height0, Math.Max(1, depth0) * target.Faces, FormatName(format), levels, target.Kind));
            }
            for (var index = 0; index < Targets.Length; index++)
                if (saved[index] >= 0) _bindTexture(Targets[index].Target, (uint)saved[index]);
            Flush();
            return rows;
        }

        public List<Found> Renderbuffers()
        {
            var rows = new List<Found>();
            if (_isRenderbuffer is null || _bindRenderbuffer is null || _renderbufferParameter is null) return rows;
            var saved = 0;
            _integer(0x8CA7, ref saved);
            Flush();
            uint last = 0;
            for (uint name = 1; name < 1_000_000 && name <= last + 4096; name++)
            {
                if (_isRenderbuffer(name) == 0) continue;
                last = name;
                _bindRenderbuffer(0x8D41, name);
                int width = 0, height = 0, format = 0, samples = 0;
                _renderbufferParameter(0x8D41, 0x8D42, ref width);
                _renderbufferParameter(0x8D41, 0x8D43, ref height);
                _renderbufferParameter(0x8D41, 0x8D44, ref format);
                _renderbufferParameter(0x8D41, 0x8CAB, ref samples);
                Flush();
                rows.Add(new Found(name, (long)((double)width * height * Bits(format) / 8.0 * Math.Max(1, samples)), width, height, Math.Max(1, samples),
                    FormatName(format), 1, "renderbuffer"));
            }
            _bindRenderbuffer(0x8D41, (uint)Math.Max(0, saved));
            Flush();
            return rows;
        }

        public List<long> Buffers()
        {
            var sizes = new List<long>();
            if (_isBuffer is null || _bindBuffer is null || _bufferParameter is null) return sizes;
            var saved = 0;
            _integer(0x8894, ref saved); // what the array buffer point holds; it is not part of any vertex array's state
            Flush();
            uint last = 0;
            for (uint name = 1; name < 4_000_000 && name <= last + 8192; name++)
            {
                if (_isBuffer(name) == 0) continue;
                last = name;
                _bindBuffer(0x8892, name);
                var size = 0;
                _bufferParameter(0x8892, 0x8764, ref size);
                if (_error() != 0) { Flush(); continue; }
                sizes.Add(size);
            }
            _bindBuffer(0x8892, (uint)Math.Max(0, saved));
            Flush();
            return sizes;
        }

        private static double Bits(int format) => format switch
        {
            0x8229 or 0x8231 or 0x8232 or 0x1909 or 0x1906 or 0x8D48 => 8,
            0x822B or 0x8237 or 0x8238 or 0x822A or 0x8233 or 0x8234 or 0x822D or 0x190A or 0x8D62 or 0x8056 or 0x8057 or 0x81A5 => 16,
            0x8051 or 0x8C41 or 0x1907 or 0x8D7D or 0x8D8F => 24,
            0x8058 or 0x8C43 or 0x1908 or 0x8D7C or 0x8D8E or 0x8059 or 0x906F or 0x8C3A or 0x8C3D or 0x822C or 0x8239 or 0x823A or
                0x822F or 0x822E or 0x8235 or 0x8236 or 0x81A6 or 0x8CAC or 0x88F0 or 0x8F97 => 32,
            0x881B or 0x8054 or 0x8D77 or 0x8D89 => 48,
            0x881A or 0x805B or 0x8D76 or 0x8D88 or 0x8230 or 0x823B or 0x823C or 0x8CAD => 64,
            0x8815 or 0x8D71 or 0x8D83 => 96,
            0x8814 or 0x8D70 or 0x8D82 => 128,
            0x9274 or 0x9275 or 0x9276 or 0x9277 or 0x9270 or 0x9271 or 0x8D64 or 0x83F0 or 0x83F1 or 0x8C4C or 0x8C4D or 0x8DBB or 0x8DBC => 4,
            0x9278 or 0x9279 or 0x9272 or 0x9273 or 0x83F2 or 0x83F3 or 0x8C4E or 0x8C4F or 0x8DBD or 0x8DBE or
                0x8E8C or 0x8E8D or 0x8E8E or 0x8E8F => 8,
            >= 0x93B0 and <= 0x93BD => Astc(format - 0x93B0),
            >= 0x93D0 and <= 0x93DD => Astc(format - 0x93D0),
            _ => 32
        };

        private static readonly (int Wide, int High)[] AstcBlocks =
            { (4, 4), (5, 4), (5, 5), (6, 5), (6, 6), (8, 5), (8, 6), (8, 8), (10, 5), (10, 6), (10, 8), (10, 10), (12, 10), (12, 12) };

        private static double Astc(int index) => 128.0 / (AstcBlocks[index].Wide * AstcBlocks[index].High);

        private static string FormatName(int format) => format switch
        {
            0x8229 => "R8", 0x822B => "RG8", 0x8051 => "RGB8", 0x8058 => "RGBA8", 0x8C41 => "SRGB8", 0x8C43 => "SRGB8_A8",
            0x1909 => "LUMINANCE", 0x190A => "LUMINANCE_ALPHA", 0x1906 => "ALPHA", 0x1907 => "RGB", 0x1908 => "RGBA",
            0x8D62 => "RGB565", 0x8056 => "RGBA4", 0x8057 => "RGB5_A1", 0x8059 => "RGB10_A2",
            0x822A => "R16", 0x822C => "RG16", 0x8054 => "RGB16", 0x805B => "RGBA16",
            0x822D => "R16F", 0x822F => "RG16F", 0x881B => "RGB16F", 0x881A => "RGBA16F",
            0x822E => "R32F", 0x8230 => "RG32F", 0x8815 => "RGB32F", 0x8814 => "RGBA32F",
            0x8C3A => "R11F_G11F_B10F", 0x8C3D => "RGB9_E5",
            0x8231 => "R8I", 0x8232 => "R8UI", 0x8233 => "R16I", 0x8234 => "R16UI", 0x8235 => "R32I", 0x8236 => "R32UI",
            0x8237 => "RG8I", 0x8238 => "RG8UI", 0x8239 => "RG16I", 0x823A => "RG16UI", 0x823B => "RG32I", 0x823C => "RG32UI",
            0x8D8E => "RGBA8I", 0x8D7C => "RGBA8UI", 0x8D88 => "RGBA16I", 0x8D76 => "RGBA16UI", 0x8D82 => "RGBA32I", 0x8D70 => "RGBA32UI",
            0x81A5 => "DEPTH16", 0x81A6 => "DEPTH24", 0x8CAC => "DEPTH32F", 0x88F0 => "DEPTH24_STENCIL8", 0x8CAD => "DEPTH32F_STENCIL8", 0x8D48 => "STENCIL8",
            0x8D64 => "ETC1_RGB8", 0x9274 => "ETC2_RGB8", 0x9275 => "ETC2_SRGB8", 0x9276 => "ETC2_RGB8_A1", 0x9277 => "ETC2_SRGB8_A1",
            0x9278 => "ETC2_RGBA8", 0x9279 => "ETC2_SRGB8_A8", 0x9270 => "EAC_R11", 0x9271 => "EAC_R11_SIGNED", 0x9272 => "EAC_RG11", 0x9273 => "EAC_RG11_SIGNED",
            0x83F0 => "DXT1_RGB", 0x83F1 => "DXT1_RGBA", 0x83F2 => "DXT3", 0x83F3 => "DXT5", 0x8C4C => "DXT1_SRGB", 0x8C4D => "DXT1_SRGB_A",
            0x8C4E => "DXT3_SRGB", 0x8C4F => "DXT5_SRGB", 0x8DBB => "RGTC_R", 0x8DBD => "RGTC_RG",
            0x8E8C => "BPTC_RGBA", 0x8E8D => "BPTC_SRGB_A", 0x8E8E => "BPTC_RGB_FLOAT", 0x8E8F => "BPTC_RGB_UFLOAT",
            >= 0x93B0 and <= 0x93BD => $"ASTC_{AstcBlocks[format - 0x93B0].Wide}x{AstcBlocks[format - 0x93B0].High}",
            >= 0x93D0 and <= 0x93DD => $"ASTC_{AstcBlocks[format - 0x93D0].Wide}x{AstcBlocks[format - 0x93D0].High}_SRGB",
            _ => "0x" + format.ToString("X4", Inv)
        };
    }
}
