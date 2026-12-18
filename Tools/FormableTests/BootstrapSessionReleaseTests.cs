using System;
using System.IO;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;

internal static class BootstrapSessionReleaseTests
{
    [TestSuite("--bootstrap-release-only", Order = 3270, IncludeInDefaultRun = false,
        Description = "2024 bootstrap, map and save capture must release a campaign without UI.")]
    public static void Run()
    {
        try
        {
            foreach (var phase in new[] { "world", "map", "prepare" })
            {
                var old = Open(phase);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                if (old.IsAlive)
                    throw new InvalidOperationException("2024 retains the previous campaign after " + phase);
                Console.WriteLine("PASS 2024 campaign released after " + phase);
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Open(string phase)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 20260830);
        if (phase != "world")
        {
            if (!ScenarioWorldCheck.AttachMap(c, out _))
                throw new InvalidOperationException("2024 session release map");
            c.ConfigureSinglePlayer(c.NationByTag("RUS").Id);
        }
        if (phase == "prepare")
        {
            // Exercise the snapshot, never commit it or touch a user's slot.
            _ = SaveSystem.Prepare(Path.Combine(Path.GetTempPath(), "dof-release-" + Guid.NewGuid().ToString("N")),
                "probe", c, "");
        }
        return new WeakReference(c);
    }
}
