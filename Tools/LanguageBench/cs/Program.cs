using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LanguageBench;

/// <summary>The same kernels in C#, four ways: as the game has it today, flat and safe, flat and unsafe, vectors.</summary>
public static unsafe class Program
{
    /// <summary>Every line with the seconds since the program started, so one run gives many windows.</summary>
    private sealed class StampWriter(string path) : StreamWriter(path)
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        public override void WriteLine(string value) =>
            base.WriteLine(FormattableString.Invariant($"[{Stopwatch.GetElapsedTime(_start).TotalSeconds:F2}] {value}"));
    }

    private struct Entry { public float D; public int P; }

    private static TextWriter _out;
    private static void Say(string line) { if (_out is not null) _out.WriteLine(line); else Console.WriteLine(line); }

    private static int[] _off, _edges;
    private static float[] _km;
    private static int[][] _neighbours;
    private static float[][] _rows;

    public static int Main(string[] args)
    {
        // run <program.dll> <output file> [arguments]: any console program, its output in a file, because
        // a console on Android goes to the system log.
        if (args.Length > 2 && args[0] == "run")
        {
            using var log = new StampWriter(args[2]) { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            log.WriteLine($"runtime {RuntimeInformation.FrameworkDescription} mono={Type.GetType("Mono.RuntimeStructs") is not null || Type.GetType("Mono.Runtime") is not null} cores={Environment.ProcessorCount} serverGC={System.Runtime.GCSettings.IsServerGC}");
            var started = Stopwatch.GetTimestamp();
            try
            {
                var entry = System.Reflection.Assembly.LoadFrom(args[1]).EntryPoint;
                var result = entry.Invoke(null, entry.GetParameters().Length == 0 ? null : new object[] { args[3..] });
                log.WriteLine($"exit {result} after {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s");
                if (File.Exists("/proc/self/status"))
                    foreach (var line in File.ReadAllLines("/proc/self/status"))
                        if (line.StartsWith("VmHWM") || line.StartsWith("VmRSS")) log.WriteLine(line);
            }
            catch (Exception e) { log.WriteLine(e.ToString()); }
            return 0;
        }
        var path = args.Length > 0 ? args[0] : "graph.bin";
        if (OperatingSystem.IsWindows())
        {
            Process.GetCurrentProcess().ProcessorAffinity = (nint)(1 << 4);
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
        }
        if (args.Length > 1) _out = new StreamWriter(args[1]) { AutoFlush = true };
        Say($"runtime {RuntimeInformation.FrameworkDescription} {RuntimeInformation.RuntimeIdentifier} vector={Vector<float>.Count} mono={Type.GetType("Mono.RuntimeStructs") is not null || Type.GetType("Mono.Runtime") is not null}");
        using var file = new BinaryReader(new MemoryStream(File.ReadAllBytes(path)));
        file.ReadInt32();
        int n = file.ReadInt32(), m = file.ReadInt32();
        _off = Ints(file, n + 1);
        _edges = Ints(file, m);
        _km = new float[m];
        for (var i = 0; i < m; i++) _km[i] = file.ReadSingle();
        _neighbours = new int[n][];
        _rows = new float[n][];
        for (var p = 0; p < n; p++)
        {
            _neighbours[p] = _edges[_off[p].._off[p + 1]];
            _rows[p] = _km[_off[p].._off[p + 1]];
        }
        var sets = file.ReadInt32();
        var sources = new int[sets][];
        for (var s = 0; s < sets; s++) sources[s] = Ints(file, file.ReadInt32());
        var bounds = new[] { 1600f, 1600f, 600f };

        var dist = new float[n];
        var within = new int[n];
        var list = new List<int>(n);
        var heap = new Entry[m + 1024];
        var queue = new PriorityQueue<int, (float, int)>();
        for (var s = 0; s < sets; s++)
        {
            var src = sources[s];
            var bound = bounds[s];
            Time($"game   df{s}", dist, within, () => GameLike(src, bound, dist, list, queue), () => { list.CopyTo(within); return list.Count; });
            Time($"safe   df{s}", dist, within, () => FlatSafe(src, bound, dist, within, heap), null);
            Time($"unsafe df{s}", dist, within, () => FlatUnsafe(src, bound, dist, within, heap), null);
        }
        const int q = 200000;
        float[] a = new float[q], b = new float[q], c = new float[q], o = new float[q];
        var x = 12345u;
        for (var i = 0; i < q; i++)
        {
            x = x * 1664525u + 1013904223u; a[i] = (x >> 8) / 16777216f;
            x = x * 1664525u + 1013904223u; b[i] = (x >> 8) / 16777216f * 3f;
            x = x * 1664525u + 1013904223u; c[i] = (x >> 8) / 16777216f - 0.5f;
        }
        TimeNumeric("scalar num", o, () => NumScalar(a, b, c, o, 0.75f));
        TimeNumeric("vector num", o, () => NumVector(a, b, c, o, 0.75f));
        return 0;
    }

    private static int[] Ints(BinaryReader r, int n)
    {
        var v = new int[n];
        for (var i = 0; i < n; i++) v[i] = r.ReadInt32();
        return v;
    }

    private const int Runs = 400;

    private static void Time(string name, float[] dist, int[] within, Func<int> run, Func<int> collect)
    {
        var t = new double[Runs];
        var reached = 0;
        for (var r = -300; r < Runs; r++)
        {
            Array.Fill(dist, float.PositiveInfinity);
            var start = Stopwatch.GetTimestamp();
            reached = run();
            var us = (Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency;
            if (r >= 0) t[r] = us;
        }
        if (collect is not null) reached = collect();
        Array.Sort(t);
        var h = Fnv(MemoryMarshal.AsBytes(dist.AsSpan()), 14695981039346656037UL);
        h = Fnv(MemoryMarshal.AsBytes(within.AsSpan(0, reached)), h);
        Say(FormattableString.Invariant($"{name} reached={reached} min={t[0]:F1} med={t[Runs / 2]:F1} p90={t[Runs * 9 / 10]:F1} us hash={h:x16}"));
    }

    private static void TimeNumeric(string name, float[] o, Action run)
    {
        var t = new double[Runs];
        for (var r = -300; r < Runs; r++)
        {
            var start = Stopwatch.GetTimestamp();
            run();
            var us = (Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency;
            if (r >= 0) t[r] = us;
        }
        Array.Sort(t);
        Say(FormattableString.Invariant($"{name} min={t[0]:F1} med={t[Runs / 2]:F1} p90={t[Runs * 9 / 10]:F1} us hash={Fnv(MemoryMarshal.AsBytes(o.AsSpan()), 14695981039346656037UL):x16}"));
    }

    private static ulong Fnv(ReadOnlySpan<byte> data, ulong h)
    {
        foreach (var v in data) { h ^= v; h *= 1099511628211UL; }
        return h;
    }

    // LongRangeMovement.DistanceFieldStages, the part that runs when no native kernel does.
    private static int GameLike(int[] sources, float bound, float[] distance, List<int> within, PriorityQueue<int, (float, int)> queue)
    {
        within.Clear();
        queue.Clear();
        foreach (var source in sources)
        {
            if ((uint)source >= (uint)distance.Length) continue;
            distance[source] = 0f;
            queue.Enqueue(source, (0f, source));
        }
        while (queue.TryDequeue(out var province, out var key))
        {
            if (key.Item1 > distance[province]) continue;
            within.Add(province);
            var neighbors = _neighbours[province];
            var rowKm = _rows[province];
            for (var ni = 0; ni < neighbors.Length; ni++)
            {
                var next = neighbors[ni];
                var km = key.Item1 + rowKm[ni];
                if (km > bound || distance[next] <= km) continue;
                distance[next] = km;
                queue.Enqueue(next, (km, next));
            }
        }
        return within.Count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Before(Entry a, Entry b) => a.D < b.D || a.D == b.D && a.P < b.P;

    private static int FlatSafe(int[] src, float bound, float[] dist, int[] within, Entry[] heap)
    {
        int[] off = _off, edges = _edges;
        var km = _km;
        int count = 0, reached = 0;
        foreach (var s in src)
        {
            dist[s] = 0f;
            Push(heap, ref count, new Entry { D = 0f, P = s });
        }
        while (count > 0)
        {
            var top = Pop(heap, ref count);
            if (top.D > dist[top.P]) continue;
            within[reached++] = top.P;
            var end = off[top.P + 1];
            for (var k = off[top.P]; k < end; k++)
            {
                var next = edges[k];
                var far = top.D + km[k];
                if (far > bound || dist[next] <= far) continue;
                dist[next] = far;
                Push(heap, ref count, new Entry { D = far, P = next });
            }
        }
        return reached;
    }

    private static void Push(Entry[] h, ref int count, Entry e)
    {
        var i = count++;
        while (i > 0)
        {
            var up = (i - 1) >> 1;
            if (!Before(e, h[up])) break;
            h[i] = h[up];
            i = up;
        }
        h[i] = e;
    }

    private static Entry Pop(Entry[] h, ref int count)
    {
        var top = h[0];
        var n = --count;
        if (n > 0)
        {
            var e = h[n];
            var i = 0;
            while (true)
            {
                var c = i * 2 + 1;
                if (c >= n) break;
                if (c + 1 < n && Before(h[c + 1], h[c])) c++;
                if (!Before(h[c], e)) break;
                h[i] = h[c];
                i = c;
            }
            h[i] = e;
        }
        return top;
    }

    private static int FlatUnsafe(int[] source, float bound, float[] distance, int[] order, Entry[] storage)
    {
        int count = 0, reached = 0;
        fixed (int* off = _off, edges = _edges, src = source, within = order)
        fixed (float* km = _km, dist = distance)
        fixed (Entry* heap = storage)
        {
            for (var i = 0; i < source.Length; i++)
            {
                dist[src[i]] = 0f;
                PushU(heap, ref count, new Entry { D = 0f, P = src[i] });
            }
            while (count > 0)
            {
                var top = PopU(heap, ref count);
                if (top.D > dist[top.P]) continue;
                within[reached++] = top.P;
                var end = off[top.P + 1];
                for (var k = off[top.P]; k < end; k++)
                {
                    var next = edges[k];
                    var far = top.D + km[k];
                    if (far > bound || dist[next] <= far) continue;
                    dist[next] = far;
                    PushU(heap, ref count, new Entry { D = far, P = next });
                }
            }
        }
        return reached;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PushU(Entry* h, ref int count, Entry e)
    {
        var i = count++;
        while (i > 0)
        {
            var up = (i - 1) >> 1;
            if (!Before(e, h[up])) break;
            h[i] = h[up];
            i = up;
        }
        h[i] = e;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Entry PopU(Entry* h, ref int count)
    {
        var top = h[0];
        var n = --count;
        if (n > 0)
        {
            var e = h[n];
            var i = 0;
            while (true)
            {
                var c = i * 2 + 1;
                if (c >= n) break;
                if (c + 1 < n && Before(h[c + 1], h[c])) c++;
                if (!Before(h[c], e)) break;
                h[i] = h[c];
                i = c;
            }
            h[i] = e;
        }
        return top;
    }

    private static void NumScalar(float[] a, float[] b, float[] c, float[] o, float edge)
    {
        for (var i = 0; i < o.Length; i++)
        {
            var x = a[i] * b[i];
            x += c[i];
            o[i] = x > edge ? x * 0.5f : x + 1f;
        }
    }

    private static void NumVector(float[] a, float[] b, float[] c, float[] o, float edge)
    {
        var i = 0;
        var limit = new Vector<float>(edge);
        var half = new Vector<float>(0.5f);
        for (; i <= o.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var x = new Vector<float>(a, i) * new Vector<float>(b, i);
            x += new Vector<float>(c, i);
            Vector.ConditionalSelect(Vector.GreaterThan(x, limit), x * half, x + Vector<float>.One).CopyTo(o, i);
        }
        for (; i < o.Length; i++)
        {
            var x = a[i] * b[i];
            x += c[i];
            o[i] = x > edge ? x * 0.5f : x + 1f;
        }
    }
}
