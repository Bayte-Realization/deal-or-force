using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using DealOrForce.Modding;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

// env                                   what this runtime can do, as far as the game needs it
// create <folder> <slot> <seed> <days>  a campaign on world_compact, saved packed and as text
// load <folder> <slot> <days>           that save read back, then played on
// mod <dll>                             a compiled mod loaded the way ModLoader.LoadCsharp does it
static class Program
{
    static int Main(string[] args)
    {
        // On Android the console is logcat; the shell that started us reads the answer from this file.
        var answer = Environment.GetEnvironmentVariable("DOF_PROBE_OUT");
        if (!string.IsNullOrEmpty(answer)) Console.SetOut(new StreamWriter(answer) { AutoFlush = true });
        try
        {
            switch (args.Length > 0 ? args[0] : "")
            {
                case "env": Env(); return 0;
                case "create": Create(args[1], args[2], int.Parse(args[3]), int.Parse(args[4])); return 0;
                case "load": return Load(args[1], args[2], int.Parse(args[3]));
                case "mod": return Mod(args[1]);
            }
            Console.WriteLine("env | create | load | mod");
            return 2;
        }
        catch (Exception e)
        {
            Console.WriteLine("FAILED " + e);
            return 1;
        }
    }

    static void Try(string name, Func<string> work)
    {
        string result;
        try { result = work(); }
        catch (Exception e) { result = "THROWS " + e.GetType().Name + ": " + e.Message.Split('\n')[0]; }
        Console.WriteLine($"{name}: {result}");
    }

    static void Env()
    {
        Try("runtime", () => RuntimeInformation.FrameworkDescription + (Type.GetType("Mono.RuntimeStructs") is null ? " coreclr" : " mono"));
        Try("base directory", () => AppContext.BaseDirectory);
        Try("assembly location", () => typeof(Program).Assembly.Location);
        Try("dynamic code", () => $"supported {RuntimeFeature.IsDynamicCodeSupported}, compiled {RuntimeFeature.IsDynamicCodeCompiled}");
        Try("DynamicMethod", () =>
        {
            var m = new DynamicMethod("add", typeof(int), new[] { typeof(int), typeof(int) }, typeof(Program).Module, true);
            var il = m.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ret);
            return ((Func<int, int, int>)m.CreateDelegate(typeof(Func<int, int, int>)))(2, 3).ToString();
        });
        Try("AssemblyDependencyResolver", () =>
        {
            var r = new AssemblyDependencyResolver(typeof(Program).Assembly.Location);
            return "created, FSharp.Core -> " + (r.ResolveAssemblyToPath(new AssemblyName("FSharp.Core")) ?? "null");
        });
        Try("collectible context", () => new AssemblyLoadContext("probe", isCollectible: true).IsCollectible.ToString());
        Try("GC", () =>
        {
            var i = GC.GetGCMemoryInfo();
            return $"server {GCSettings.IsServerGC}, latency {GCSettings.LatencyMode}, available {i.TotalAvailableMemoryBytes >> 20} MB, " +
                   $"high load at {i.HighMemoryLoadThresholdBytes >> 20} MB, heap {GC.GetTotalMemory(false) >> 20} MB";
        });
        Try("low latency", () => { GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency; return GCSettings.LatencyMode.ToString(); });
        Try("NoGC region", () => { var ok = GC.TryStartNoGCRegion(8 << 20); if (ok) GC.EndNoGCRegion(); return ok.ToString(); });
        Try("vector", () => $"{System.Numerics.Vector<byte>.Count} bytes, accelerated {System.Numerics.Vector.IsHardwareAccelerated}");
        Try("default stack depth", () => Depth().ToString());
        Try("formatting", () => string.Join(" ", (1f / 3f).ToString("R"), (1.0 / 3).ToString("R"), float.MinValue.ToString("R"), 1e-40f.ToString("R"),
            1234567.891f.ToString(), double.Epsilon.ToString("R"), (-0.0f).ToString("R")));
        Try("math bits", () =>
        {
            ulong h = 14695981039346656037;
            for (var i = 1; i < 20000; i++)
            {
                var x = i * 0.137f;
                foreach (var v in new[] { MathF.Sin(x), MathF.Cos(x), MathF.Exp(x * .01f), MathF.Log(x), MathF.Pow(x, .37f), MathF.Tanh(x * .1f), MathF.Sqrt(x),
                             (float)Math.Pow(x, 1.7), (float)Math.Exp(-x), (float)Math.Atan2(x, 3), MathF.Cbrt(x), MathF.Round(x) })
                    h = (h ^ (uint)BitConverter.SingleToInt32Bits(v)) * 1099511628211;
            }
            return h.ToString("X16");
        });
    }

    // How deep a small recursion may go on an ordinary thread before the stack guard says stop.
    static int Depth()
    {
        var depth = 0;
        var t = new System.Threading.Thread(() => depth = Dive(0));
        t.Start();
        t.Join();
        return depth;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Dive(int n)
    {
        Span<byte> pad = stackalloc byte[128];
        pad[n & 127] = 1;
        return n > 100_000 || !RuntimeHelpers.TryEnsureSufficientExecutionStack() ? n : Dive(n + 1) + (pad[0] & 0);
    }

    static Campaign World(int seed)
    {
        if (!MapCatalog.SetActiveMap("world_compact")) throw new Exception("world_compact is not installed");
        var campaign = Campaign.CreateBootstrap(seed);
        campaign.AttachProvinceTopology(Topology());
        return campaign;
    }

    // The province graph, as SimBench attaches it: without it there are no fronts and nothing can be saved.
    static ProvinceTopology Topology()
    {
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var topology, out var message))
            throw new Exception("province map unavailable: " + message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            topology.AttachHydrology(hydrology);
        return topology;
    }

    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))[..16];

    static void Play(Campaign c, int days)
    {
        c.IsPaused = false;
        for (var until = c.ElapsedDays + days; c.ElapsedDays < until;) { var at = c.ElapsedHours; c.TickDay(); if (c.ElapsedHours == at) throw new Exception("the clock does not move: " + c.SimulationFault); }
    }

    static void Create(string folder, string slot, int seed, int days)
    {
        var c = World(seed);
        Directory.CreateDirectory(folder);
        Console.WriteLine($"day 0 {CampaignFingerprint.Of(c):X16}");
        Play(c, days);
        Console.WriteLine($"day {days} {CampaignFingerprint.Of(c):X16}");
        c.Defines.SaveTextFormat = false;
        SaveSystem.Save(folder, slot, c, "probe");
        c.Defines.SaveTextFormat = true;
        SaveSystem.Save(folder, slot + "_text", c, "probe");
        c.Defines.SaveTextFormat = false;
        foreach (var s in new[] { slot, slot + "_text" })
        {
            var path = Path.Combine(folder, s + SaveSystem.Extension);
            Console.WriteLine($"file {s} {new FileInfo(path).Length} {Hash(path)}");
        }
        Console.WriteLine($"after saving {CampaignFingerprint.Of(c):X16}");
    }

    static int Load(string folder, string slot, int days)
    {
        var fresh = World(1);
        var result = SaveSystem.Load(folder, slot, "probe");
        if (result.Campaign is null) { Console.WriteLine("NOT LOADED " + result.Warning); return 1; }
        var c = result.Campaign;
        c.AttachProvinceTopology(fresh.ProvinceMap);
        Console.WriteLine($"loaded day {c.ElapsedDays} {CampaignFingerprint.Of(c):X16}{(string.IsNullOrEmpty(result.Warning) ? "" : " warning " + result.Warning)}");
        Play(c, days);
        Console.WriteLine($"played to day {c.ElapsedDays} {CampaignFingerprint.Of(c):X16}");
        return 0;
    }

    static int Mod(string dll)
    {
        var weak = RunMod(dll);
        for (var i = 0; weak.IsAlive && i < 20; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Console.WriteLine(weak.IsAlive ? "unload: STILL ALIVE" : "unload: collected");
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference RunMod(string dll)
    {
        var load = new ManagedModLoadContext(Path.GetFullPath(dll));
        Console.WriteLine("context created");
        var assembly = load.LoadFromAssemblyPath(Path.GetFullPath(dll));
        Console.WriteLine("assembly " + assembly.FullName + " refers to " + string.Join(", ", assembly.GetReferencedAssemblies().Select(a => a.Name)));
        var entry = assembly.GetTypes().Single(t => !t.IsAbstract && !t.IsInterface && typeof(IGlobalityMod).IsAssignableFrom(t));
        var plugin = (IGlobalityMod)Activator.CreateInstance(entry);
        var log = new List<string>();
        var constructor = typeof(ModContext).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var context = (ModContext)constructor.Invoke(new object[] { "probe_mod", (Action<string>)log.Add });
        var campaign = World(101);
        typeof(ModContext).GetProperty(nameof(ModContext.Campaign)).SetValue(context, campaign);
        plugin.OnLoad(context);
        plugin.OnCampaignCreated(context);
        campaign.IsPaused = false;
        for (var i = 0; i < 40; i++)
        {
            campaign.TickDay();
            plugin.OnDayAdvanced(context);
        }
        Console.WriteLine("hooks ran; log: " + string.Join(" | ", log.Take(6)));
        // What ModLoader.StopCode does before it lets a mod go.
        context.ReleaseSimulationPasses();
        context.FrontendActions?.Dispose();
        (plugin as IDisposable)?.Dispose();
        load.Unload();
        return new WeakReference(load);
    }
}
