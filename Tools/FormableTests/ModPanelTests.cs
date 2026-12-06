using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Mod windows (0.9.4.3): what a package declares, what its code may bind, what the game gets back when a
/// builder or a button misbehaves, and the caps that keep a window drawable.
/// </summary>
static class ModPanelTests
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); Console.WriteLine("PASS mod windows: " + message); }

    public static void Run()
    {
        var catalog = new ModPanelCatalog();
        var errors = new System.Collections.Generic.List<string>();
        catalog.ResetDeclarations(new[]
        {
            ("demo", new[]
            {
                new ModPanelDeclaration { Id = "overview", Caption = "Demo overview" },
                new ModPanelDeclaration { Id = "overview", Caption = "Twice" },
                new ModPanelDeclaration { Id = "bad id!", Caption = "Bad" },
                new ModPanelDeclaration { Id = "empty", Caption = "  " },
                new ModPanelDeclaration { Id = "broken", Caption = "Broken window" }
            }.AsEnumerable()),
            ("other", new[] { new ModPanelDeclaration { Id = "overview", Caption = "Other overview" } }.AsEnumerable())
        }, (id, error) => errors.Add(id + ": " + error));
        Check(catalog.Panels.Count == 3, "valid declarations are listed, a duplicate, a bad id and an empty caption are not");
        Check(errors.Count == 3, "each refused declaration is reported against its package");
        Check(catalog.Live().Count == 0, "a declared window with no running code is not offered");

        catalog.BeginRuntime();
        var demo = catalog.RegisterFor("demo");
        var other = catalog.RegisterFor("other");
        var presses = 0;
        Check(!demo.Register("secret", () => new ModPanel(), null), "a window the manifest did not name is refused");
        Check(!other.Register("broken", () => new ModPanel(), null), "a package cannot bind another package's window");
        Check(demo.Register("overview", () => new ModPanel { Title = "Live" }.Figure("Days", "7").Button("Go", "go"),
            action => { presses++; return "pressed " + action; }), "a declared window binds");
        Check(!demo.Register("overview", () => new ModPanel(), null), "a window binds once");
        Check(demo.Register("broken", () => throw new InvalidOperationException("boom"), _ => throw new Exception("press boom")),
            "a second declared window binds");
        Check(catalog.Live().Select(p => p.FullId).SequenceEqual(new[] { "demo:overview", "demo:broken" }),
            "running windows are offered in declaration order, only those with code");

        Check(catalog.TryBuild("demo:overview", out var panel, out var error) && panel.Title == "Live" && panel.Blocks.Count == 2 && error == "",
            "a builder's window comes back as built");
        Check(!catalog.TryBuild("demo:broken", out var none, out var failed) && none is null && failed.Contains("boom", StringComparison.Ordinal),
            "a builder that throws gives a line for the window, not an exception");
        Check(catalog.TryPress("demo:overview", "go", out var note) && note == "pressed go" && presses == 1, "a button reaches its window's handler with its action");
        Check(!catalog.TryPress("demo:broken", "x", out var failedNote) && failedNote == "Mod action failed.", "a handler that throws is a failure line");
        Check(!catalog.TryBuild("other:overview", out _, out _), "a declared window whose package bound nothing is unavailable");

        demo.Dispose();
        Check(catalog.Live().Count == 0 && !catalog.TryBuild("demo:overview", out _, out _), "unloading a package drops its windows");
        catalog.StopRuntime();
        Check(!catalog.RegisterFor("demo").Register("overview", () => new ModPanel(), null), "nothing binds while code is stopped");

        // The window's content is capped and cleaned, so a runaway mod cannot make an undrawable window.
        var big = new ModPanel();
        for (var i = 0; i < ModPanel.MaxBlocks + 50; i++) big.Text("line " + i);
        Check(big.Blocks.Count == ModPanel.MaxBlocks, "a window keeps at most " + ModPanel.MaxBlocks + " lines");
        var longText = new ModPanel().Text(new string('x', ModPanel.MaxText + 500));
        Check(longText.Blocks[0].Text.Length == ModPanel.MaxText, "a text is cut at " + ModPanel.MaxText + " characters");
        var bars = new ModPanel().Bar("a", 3).Bar("b", -1).Bar("c", double.NaN).Bar("d", 0.25);
        Check(bars.Blocks.Select(b => b.Share).SequenceEqual(new[] { 1.0, 0.0, 0.0, 0.25 }), "a bar's fill is held to 0..1, and a missing number is empty");

        // The contract: ModContext.RegisterPanel goes through the same registration.
        var contextCatalog = new ModPanelCatalog();
        contextCatalog.ResetDeclarations(new[] { ("ctx", new[] { new ModPanelDeclaration { Id = "w", Caption = "W" } }.AsEnumerable()) });
        contextCatalog.BeginRuntime();
        var context = new ModContext("ctx", _ => { }) { Campaign = Campaign.CreateBootstrap(20261206) };
        typeof(ModContext).GetProperty("Panels", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(context, contextCatalog.RegisterFor("ctx"));
        Check(context.RegisterPanel("w", () => new ModPanel().Text("hello")) && !context.RegisterPanel("nope", () => new ModPanel()),
            "ModContext.RegisterPanel binds a declared window and refuses another");
        Check(contextCatalog.TryBuild("ctx:w", out var built, out _) && built.Blocks[0].Text == "hello", "a context's window builds");
    }
}
