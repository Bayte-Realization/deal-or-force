using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Modding;

/// <summary>(Kept beside ModFrontendActionCatalog in Scripts/Simulation so every headless tool that compiles the mod contract sees it.)
/// A window a package declares in its manifest (<c>panels</c>): an id and the caption the player sees in the list.</summary>
public sealed class ModPanelDeclaration
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("caption")] public string Caption { get; set; } = "";
}

/// <summary>What one line of a mod's window is.</summary>
public enum ModPanelBlockKind { Section, Text, Figure, Bar, Button }

/// <summary>
/// One line of a mod's window. <see cref="Share"/> is a bar's fill, 0 to 1; <see cref="ActionId"/> is what a
/// button sends back to the mod's handler. Built through <see cref="ModPanel"/>, which caps and cleans it.
/// </summary>
public sealed record ModPanelBlock(ModPanelBlockKind Kind, string Text, string Value = "", double Share = 0,
    string ActionId = "", bool Enabled = true);

/// <summary>
/// A window's content as data: sections, text, figures, bars and buttons. The mod says WHAT its window shows;
/// the game draws it with the shared window head, rules, type and buttons, so a mod's window looks like the
/// game's own, fits a phone and follows the interface size (0.9.4.3). A mod draws no Godot control itself:
/// a compiled mod's control would sit in the game's scene, outlive its unloaded assembly, and be the one
/// window in the game that does not fit the screen.
/// Caps: <see cref="MaxBlocks"/> lines, <see cref="MaxText"/> characters a text; what is past them is dropped.
/// </summary>
public sealed class ModPanel
{
    public const int MaxBlocks = 200;
    public const int MaxText = 2000;
    private readonly List<ModPanelBlock> _blocks = new();

    /// <summary>The window's title; the declared caption when empty.</summary>
    public string Title { get; set; } = "";
    /// <summary>One sentence saying what the window is for, under (or beside) the title.</summary>
    public string Subtitle { get; set; } = "";
    public IReadOnlyList<ModPanelBlock> Blocks => _blocks;

    /// <summary>A section heading: a caption over a rule.</summary>
    public ModPanel Section(string caption) => Add(new(ModPanelBlockKind.Section, Clean(caption)));
    /// <summary>A paragraph; it wraps.</summary>
    public ModPanel Text(string text) => Add(new(ModPanelBlockKind.Text, Clean(text)));
    /// <summary>A label with a figure on the right.</summary>
    public ModPanel Figure(string label, string value) => Add(new(ModPanelBlockKind.Figure, Clean(label), Clean(value)));
    /// <summary>A label, a bar filled to <paramref name="share"/> (0 to 1) and an optional figure.</summary>
    public ModPanel Bar(string label, double share, string value = "") =>
        Add(new(ModPanelBlockKind.Bar, Clean(label), Clean(value), double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0));
    /// <summary>A button. Pressing it calls the handler registered with the window, with <paramref name="actionId"/>.</summary>
    public ModPanel Button(string caption, string actionId, bool enabled = true) =>
        Add(new(ModPanelBlockKind.Button, Clean(caption), "", 0, Clean(actionId), enabled));

    private ModPanel Add(ModPanelBlock block)
    {
        if (_blocks.Count < MaxBlocks) _blocks.Add(block);
        return this;
    }

    private static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= MaxText ? text : text[..MaxText];
    }
}

/// <summary>A declared window, as the list of mod windows shows it.</summary>
public sealed record ModPanelDescriptor(string FullId, string ModId, string Id, string Caption);

/// <summary>
/// The windows packages declared in <c>panels</c> and the builders their code binds to them - the same
/// model as <c>frontend_actions</c>: discovery records the declaration, <see cref="Registration.Register"/>
/// binds code to an id the manifest already named, and an undeclared id is refused, so a mod cannot show
/// a window the player did not see in its package.
///
/// The game calls the builder on the interface thread, while it holds a read of the world, when the window
/// opens, once a day while it stays open, and after each press. A builder reads; it does not write the world.
/// A button handler runs on the interface thread too and should queue commands (<see cref="ModContext.Queue"/>
/// and the Enact helpers) rather than write the world itself. A throw in either becomes a line in the window,
/// not a crash.
/// Caps: <see cref="PanelsPerPackage"/> declarations a package, <see cref="TotalPanels"/> in a session.
/// </summary>
public sealed class ModPanelCatalog
{
    public const int PanelsPerPackage = 16;
    public const int TotalPanels = 256;
    private readonly List<ModPanelDescriptor> _panels = new();
    private readonly Dictionary<string, (Registration Owner, Func<ModPanel> Build, Func<string, string> Press)> _handlers =
        new(StringComparer.OrdinalIgnoreCase);
    private long _generation;
    private bool _running;

    public IReadOnlyList<ModPanelDescriptor> Panels => _panels.AsReadOnly();

    /// <summary>The declared windows whose code is running now (a declaration without a builder is not listed).</summary>
    public IReadOnlyList<ModPanelDescriptor> Live()
    {
        var live = new List<ModPanelDescriptor>();
        if (!_running) return live;
        foreach (var panel in _panels)
            if (_handlers.ContainsKey(panel.FullId)) live.Add(panel);
        return live;
    }

    public void ResetDeclarations(IEnumerable<(string ModId, IEnumerable<ModPanelDeclaration> Panels)> packages,
        Action<string, string> error = null)
    {
        StopRuntime();
        _panels.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (packages is null) return;
        foreach (var package in packages)
        {
            if (_panels.Count >= TotalPanels) { error?.Invoke(package.ModId, "panels: window limit reached."); break; }
            if (!ValidId(package.ModId, 128)) { error?.Invoke(package.ModId, "panels: invalid package identifier."); continue; }
            if (package.Panels is null) continue;
            var inspected = 0;
            foreach (var panel in package.Panels)
            {
                if (inspected++ >= PanelsPerPackage || _panels.Count >= TotalPanels)
                { error?.Invoke(package.ModId, "panels: window limit reached."); break; }
                var caption = panel?.Caption?.Trim();
                if (panel is null || !ValidId(panel.Id, 64) || string.IsNullOrEmpty(caption) || caption.Length > 160 || ContainsControl(caption))
                { error?.Invoke(package.ModId, "panels: invalid local identifier or caption."); continue; }
                var fullId = package.ModId + ":" + panel.Id;
                if (!seen.Add(fullId)) { error?.Invoke(package.ModId, "panels: duplicate local identifier."); continue; }
                _panels.Add(new(fullId, package.ModId, panel.Id, caption));
            }
        }
    }

    private static bool ValidId(string id, int maximum)
    {
        if (string.IsNullOrEmpty(id) || id.Length > maximum) return false;
        foreach (var c in id)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-')) return false;
        return true;
    }

    private static bool ContainsControl(string caption)
    {
        foreach (var c in caption) if (char.IsControl(c)) return true;
        return false;
    }

    public void BeginRuntime() { StopRuntime(); _running = true; }
    public void StopRuntime() { _running = false; _generation++; _handlers.Clear(); }
    public Registration RegisterFor(string modId) => new(this, modId, _generation);

    /// <summary>
    /// Build the window <paramref name="fullId"/>. False with a player-visible reason when the package is not
    /// running, never bound that id, or its builder threw.
    /// </summary>
    public bool TryBuild(string fullId, out ModPanel panel, out string error)
    {
        panel = null;
        if (!_running || string.IsNullOrEmpty(fullId) || !_handlers.TryGetValue(fullId, out var loaded))
        { error = "This mod window is unavailable."; return false; }
        try
        {
            panel = loaded.Build() ?? new ModPanel();
            error = "";
            return true;
        }
        catch (Exception exception)
        {
            error = "The mod's window failed: " + exception.GetType().Name + ": " + exception.Message;
            return false;
        }
    }

    /// <summary>Send a button's action to the window's handler. The note is player-visible text, or a short failure line.</summary>
    public bool TryPress(string fullId, string actionId, out string note)
    {
        if (!_running || string.IsNullOrEmpty(fullId) || !_handlers.TryGetValue(fullId, out var loaded) || loaded.Press is null)
        { note = "This button does nothing now."; return false; }
        try { note = loaded.Press(actionId ?? "") ?? ""; return true; }
        catch (Exception) { note = "Mod action failed."; return false; }
    }

    public sealed class Registration : IDisposable
    {
        private readonly ModPanelCatalog _catalog;
        private readonly string _modId;
        private readonly long _generation;
        private bool _disposed;

        internal Registration(ModPanelCatalog catalog, string modId, long generation)
        { _catalog = catalog; _modId = modId; _generation = generation; }

        /// <summary>Bind a declared window to its builder and (optionally) its button handler. False unless the manifest named the id.</summary>
        public bool Register(string localId, Func<ModPanel> build, Func<string, string> press)
        {
            if (_disposed || !_catalog._running || _generation != _catalog._generation || build is null) return false;
            foreach (var descriptor in _catalog._panels)
                if (string.Equals(descriptor.ModId, _modId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(descriptor.Id, localId, StringComparison.OrdinalIgnoreCase))
                    return _catalog._handlers.TryAdd(descriptor.FullId, (this, build, press));
            return false;
        }

        public void Dispose()
        {
            _disposed = true;
            var owned = new List<string>();
            foreach (var entry in _catalog._handlers)
                if (ReferenceEquals(entry.Value.Owner, this)) owned.Add(entry.Key);
            foreach (var id in owned) _catalog._handlers.Remove(id);
        }
    }
}
