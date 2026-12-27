using System;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

/// <summary>Shared desktop/window exit. Stop audio while the tree and audio server
/// still run, then give the server a bounded drain before SceneTree teardown.</summary>
public partial class ApplicationExit : Node
{
    private static ApplicationExit _instance;
    private readonly ApplicationExitState _state = new();
    private SceneTree _tree;
    private Window _window;
    private bool _previousAutoAccept;
    private bool _previousBackQuit;

    public static ApplicationExit Ensure(Node context)
    {
        var tree = context.GetTree();
        if (IsInstanceValid(_instance) && ReferenceEquals(_instance._tree, tree)) return _instance;
        var exit = new ApplicationExit { Name = "ApplicationExit", ProcessMode = ProcessModeEnum.Always };
        _instance = exit;
        exit._tree = tree;
        exit._window = tree.Root;
        exit._previousAutoAccept = tree.AutoAcceptQuit;
        tree.AutoAcceptQuit = false;
        // A window Back request is routed to Escape. Even a host with different
        // project defaults must let the active interface consume it before quitting.
        exit._previousBackQuit = tree.QuitOnGoBack;
        tree.QuitOnGoBack = false;
        exit._window.CloseRequested += exit.WindowCloseRequested;
        exit._window.GoBackRequested += GoBack;
        tree.Root.CallDeferred(Node.MethodName.AddChild, exit);
        return exit;
    }

    public static void Request(Node context, int code = 0)
    {
        var exit = Ensure(context);
        if (exit._state.Request(code)) _ = exit.Finish();
    }

    internal static bool Requested => IsInstanceValid(_instance) && _instance._state.Requested;
    internal static int ExitCode => IsInstanceValid(_instance) ? _instance._state.ExitCode : 0;

    private void WindowCloseRequested() => Request(_window);

    /// <summary>A phone's Back is the Escape of a keyboard: it closes what is open, and opens the menu when nothing is.</summary>
    private static void GoBack()
    {
        foreach (var pressed in new[] { true, false })
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = pressed });
    }

    // Remains active on pause and after returning to the title screen. Completed
    // optional warmups must be received even when their flag or icon was never displayed.
    public override void _Process(double delta)
    {
        DealOrForceGame.PollFlagWarmups();
        TextureWarmup.PollRetiredLoads();
    }

    private async Task Finish()
    {
        try
        {
            // No automatic save, network mutation or second simulation step on exit.
            // A paused tree still advances this always-processing shutdown timer.
            _tree.Paused = true;
            MusicDirector.PrepareApplicationExit();
            DealOrForceGame.StopFlagWarmups();
            TextureWarmup.PrepareApplicationExit();
            StopAudio(_tree.Root);
            var deadline = Time.GetTicksMsec() + 2_000;
            while ((DealOrForceGame.PendingFlagWarmups > 0 || TextureWarmup.PendingWarmups > 0) && Time.GetTicksMsec() < deadline)
            {
                DealOrForceGame.PollFlagWarmups();
                TextureWarmup.PollRetiredLoads();
                if (DealOrForceGame.PendingFlagWarmups > 0 || TextureWarmup.PendingWarmups > 0)
                    await ToSignal(_tree.CreateTimer(.02, true, false, true), SceneTreeTimer.SignalName.Timeout);
            }
            if (DealOrForceGame.PendingFlagWarmups > 0) GD.PushWarning("[dof] optional flag warmups still pending at exit: " + DealOrForceGame.PendingFlagWarmups);
            if (TextureWarmup.PendingWarmups > 0) GD.PushWarning("[dof] optional texture warmups still pending at exit: " + TextureWarmup.PendingWarmups);
            await ToSignal(_tree.CreateTimer(.1, true, false, true), SceneTreeTimer.SignalName.Timeout);
            DrainManagedGpuResources();
            await ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
        }
        catch (Exception error) { GD.PushError("[dof] application exit cleanup failed: " + error); _state.Request(1); }
        GD.Print("[dof] application exit ready code=" + _state.ExitCode);
        if (IsInstanceValid(_tree)) _tree.Quit(_state.ExitCode);
    }

    private static void DrainManagedGpuResources()
    {
        BattleBadgeGpu.ReleaseStaticResources(); GlobePresentation.ReleaseStaticCapitalHaloResources(); FlagClothPresentation.ReleaseStaticResources();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    }

    private static void StopAudio(Node root)
    {
        foreach (var node in root.FindChildren("*", "AudioStreamPlayer", true, false))
            if (node is AudioStreamPlayer player) { player.Stop(); player.Stream = null; }
        foreach (var node in root.FindChildren("*", "AudioStreamPlayer3D", true, false))
            if (node is AudioStreamPlayer3D player) { player.Stop(); player.Stream = null; }
        foreach (var node in root.FindChildren("*", "AudioStreamPlayer2D", true, false))
            if (node is AudioStreamPlayer2D player) { player.Stop(); player.Stream = null; }
    }

    public override void _ExitTree()
    {
        // This node lives under the root, so it leaves the tree only when the tree itself
        // is finalized: after the last presented frame, with the renderer still alive.
        CaptureHookShutdown.ReleaseAfterLastFrame();
        if (IsInstanceValid(_window))
        {
            _window.CloseRequested -= WindowCloseRequested;
            _window.GoBackRequested -= GoBack;
        }
        if (IsInstanceValid(_tree))
        {
            _tree.AutoAcceptQuit = _previousAutoAccept;
            _tree.QuitOnGoBack = _previousBackQuit;
        }
        if (ReferenceEquals(_instance, this)) _instance = null;
    }
}
