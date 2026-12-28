using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The interface's pictures, loaded before anybody asks for them.
///
/// Opening the trade screen the first time froze the game for one and a half seconds, and the
/// measurement put almost all of it on one line: GD.Load of thirty-nine commodity icons, 44 ms
/// each for a picture of 128 pixels - the cost of opening a file, not of drawing it. Every
/// screen that shows icons paid the same the first time (state affairs, science, diplomacy).
/// Desktop warms the interface catalogue. On a constrained phone only prepare the
/// first trade rows. Loading full-size panels and immediately dropping them costs both
/// uploads and garbage collections during the first days of a campaign.
/// </summary>
public partial class TextureWarmup : Node
{
    private static readonly string[] Folders = { "res://game/gfx/interface/" };
    private static readonly List<TextureWarmup> ActiveWarmups = new();
    // Clearing a warmup node does not cancel Godot's queued LoadThreadedRequest tasks.
    // Retired paths must still be collected via LoadThreadedGet or Godot leaks them in ObjectDB at exit.
    private static readonly List<string> RetiredLoads = new();
    private const int DesktopInFlight = 6;
    private const int MobileInFlight = 2;
    private const int MobileKeptLimit = 48;
    internal const int CompactTradeRows = 36;

    private readonly Queue<string> _waiting = new();
    private readonly List<string> _loading = new();
    /// <summary>
    /// Keep a bounded set on touch devices so the next open can actually reuse it.
    /// </summary>
    private readonly Queue<Resource> _kept = new();
    private ulong _started;
    private int _loadedCount;
    private double _delayRemaining;
    private bool _isMobile;
    private bool _compactBudget;

    public static void Start(Node owner) => StartDeferred(owner, delaySeconds: 0.0);

    /// <summary>
    /// Queues background interface texture warmup with an optional startup settle delay so
    /// boot/first-campaign frames stay free of threaded I/O contention. Safe to call repeatedly.
    /// </summary>
    public static void StartDeferred(Node owner, double delaySeconds = 0.75)
    {
        if (owner is null || owner.GetNodeOrNull("TextureWarmup") is not null) return;
        var profile = Platform.PlatformProfile.Current;
        var isMobile = profile?.IsTouchPrimary == true || OS.HasFeature("mobile") || OS.GetName() is "Android" or "iOS";
        var warmup = new TextureWarmup
        {
            Name = "TextureWarmup",
            _isMobile = isMobile,
            _compactBudget = profile?.ShouldUseCompactTextureBudget == true,
            _delayRemaining = Math.Max(0.0, isMobile ? Math.Max(delaySeconds, 1.0) : delaySeconds)
        };
        if (warmup._compactBudget)
            warmup.PrepareFirstGoods();
        else
            warmup.PrepareCatalogue();
        if (warmup._waiting.Count == 0) { warmup.QueueFree(); return; }
        owner.AddChild(warmup);
    }

    private void PrepareFirstGoods()
    {
        var goods = CommodityCatalog.Snapshot.AllGoods;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Math.Min(CompactTradeRows, goods.Length); i++)
        {
            string sprite = "icon_" + CommodityCatalog.IconNameOf(goods[i]);
            string shipped = "res://game/gfx/interface/icons/" + sprite + ".png";
            // External mod art is still resolved on demand by the real trade rows.
            if (SpriteCatalog.TextureOf(sprite, shipped) == shipped && seen.Add(shipped))
                _waiting.Enqueue(shipped);
        }
    }

    private void PrepareCatalogue()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in SpriteCatalog.Names)
        {
            var path = SpriteCatalog.TextureOf(name);
            if (string.IsNullOrEmpty(path) || !path.StartsWith("res://", StringComparison.Ordinal)) continue;
            foreach (var folder in Folders)
                if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && seen.Add(path)) { _waiting.Enqueue(path); break; }
        }
    }

    public static void Stop(Node owner)
    {
        if (owner?.GetNodeOrNull<TextureWarmup>("TextureWarmup") is { } existing)
        {
            existing.RetireInFlight();
            existing._waiting.Clear();
            existing._kept.Clear();
            existing.QueueFree();
        }
    }

    internal static int PendingWarmups
    {
        get
        {
            var count = RetiredLoads.Count;
            for (var i = 0; i < ActiveWarmups.Count; i++)
                count += ActiveWarmups[i]._loading.Count;
            return count;
        }
    }

    internal static void PrepareApplicationExit()
    {
        for (var i = ActiveWarmups.Count - 1; i >= 0; i--)
        {
            var warmup = ActiveWarmups[i];
            warmup._waiting.Clear();
            warmup.RetireInFlight();
            warmup._kept.Clear();
            if (IsInstanceValid(warmup)) warmup.SetProcess(false);
        }
    }

    internal static void PollRetiredLoads()
    {
        if (RetiredLoads.Count == 0) return;
        for (var i = RetiredLoads.Count - 1; i >= 0; i--)
        {
            var path = RetiredLoads[i];
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
            if (status != ResourceLoader.ThreadLoadStatus.InvalidResource) ResourceLoader.LoadThreadedGet(path);
            RetiredLoads.RemoveAt(i);
        }
    }

    private void RetireInFlight()
    {
        if (_loading.Count == 0) return;
        RetiredLoads.AddRange(_loading);
        _loading.Clear();
    }

    public override void _EnterTree()
    {
        if (!ActiveWarmups.Contains(this)) ActiveWarmups.Add(this);
    }

    public override void _ExitTree()
    {
        RetireInFlight();
        ActiveWarmups.Remove(this);
    }

    public override void _Ready() => _started = Time.GetTicksMsec();

    public override void _Process(double delta)
    {
        if (_delayRemaining > 0.0)
        {
            _delayRemaining -= double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;
            if (_delayRemaining > 0.0) return;
            _started = Time.GetTicksMsec();
        }

        using var step = new FrameSeams.Step("texture_warmup");
        for (var index = _loading.Count - 1; index >= 0; index--)
        {
            var path = _loading[index];
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
            if (status == ResourceLoader.ThreadLoadStatus.Loaded && ResourceLoader.LoadThreadedGet(path) is { } resource)
            {
                _loadedCount++;
                _kept.Enqueue(resource);
                if (_isMobile && _kept.Count > MobileKeptLimit) _kept.Dequeue();
            }
            _loading.RemoveAt(index);
        }
        var maxInFlight = _compactBudget ? 1 : _isMobile ? MobileInFlight : DesktopInFlight;
        while (_loading.Count < maxInFlight && _waiting.Count > 0)
        {
            var path = _waiting.Dequeue();
            // Already loaded by a screen, or not a picture the engine knows: nothing to do.
            if (ResourceLoader.HasCached(path) || !ResourceLoader.Exists(path)) continue;
            if (ResourceLoader.LoadThreadedRequest(path, "Texture2D") == Error.Ok) _loading.Add(path);
        }
        if (_loading.Count > 0 || _waiting.Count > 0) return;
        DiagnosticLogs.Write("performance", $"TEXTURE_WARMUP pictures={_loadedCount} kept={_kept.Count} mobile={_isMobile} compact={_compactBudget} ms={Time.GetTicksMsec() - _started}");
        SetProcess(false);
    }
}
