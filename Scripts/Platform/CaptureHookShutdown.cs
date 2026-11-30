using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;

namespace DealOrForce;

/// <summary>Makes a screen-capture hook let go of the game before Windows unloads OpenGL.
///
/// OBS Studio's game capture (and Streamlabs Desktop, which ships the same library) injects
/// graphics-hook64.dll and frees its capture inside its hook on wglDeleteContext. Godot never
/// deletes its WGL context, so opengl32.dll deletes it while the process is already shutting
/// down; the hook then calls glGetError through a dispatch table that is gone, and a game
/// that had finished cleanly ends with an access violation (exit code -1073741819) instead
/// of 0. Evidence and the engine-only case: docs/OPENGL_EXIT_CRASH_OBS_HOOK_2026_11_30_RU.md.
///
/// The hook frees its capture on the deletion of any context, so a throwaway context deleted
/// after the last frame, while the driver still works, releases it the ordinary way. Nothing
/// is presented afterwards, so the hook does not start capturing again.</summary>
internal static class CaptureHookShutdown
{
    private const string HookModule = "graphics-hook64.dll";

    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern IntPtr wglGetCurrentDC();
    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern IntPtr wglGetCurrentContext();
    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern IntPtr wglCreateContext(IntPtr deviceContext);
    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern int wglDeleteContext(IntPtr renderingContext);

    /// <summary>Call once the scene tree is being torn down: no frame is presented after it.</summary>
    internal static void ReleaseAfterLastFrame()
    {
        try
        {
            // ANGLE and the RenderingDevice drivers have no WGL context to be deleted late.
            if (!OperatingSystem.IsWindows() || RenderingServer.GetCurrentRenderingDriverName() != "opengl3") return;
            if (!HookIsLoaded()) return;
            // Only the thread that owns the game's context can hand the hook a usable one.
            var deviceContext = wglGetCurrentDC();
            if (deviceContext == IntPtr.Zero || wglGetCurrentContext() == IntPtr.Zero) return;
            var throwaway = wglCreateContext(deviceContext);
            if (throwaway == IntPtr.Zero) return;
            // The hook makes the throwaway context current, frees its capture and restores ours.
            wglDeleteContext(throwaway);
            GD.Print("[dof] capture hook released before shutdown: " + HookModule);
        }
        catch (Exception error) { GD.Print("[dof] capture hook release skipped: " + error.Message); }
    }

    private static bool HookIsLoaded()
    {
        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
            using (module)
                if (string.Equals(module.ModuleName, HookModule, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
