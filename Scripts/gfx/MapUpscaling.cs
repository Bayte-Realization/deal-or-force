using System;
using Godot;

namespace DealOrForce;

/// <summary>Only expose a native temporal mode if the running engine AND its SDK support it.</summary>
internal static class MapUpscaling
{
    internal static bool ForwardPlus => RenderingServer.GetCurrentRenderingMethod() == "forward_plus";

    internal static bool Supported(string id, Viewport viewport = null) => id switch
    {
        "fsr" or "fsr2" => ForwardPlus,
        "nis" => !Simulation.SettingsCatalog.TouchDevice &&
            RenderingServer.GetCurrentRenderingMethod() != "mobile",
        "driver" => OS.GetName() == "Windows" && !Simulation.SettingsCatalog.TouchDevice,
        "dlss" or "fsr3" or "xess" => TryNative(id, viewport, out _),
        _ => true
    };

    // No numeric casts from another engine's enum table. Two forks may use the same
    // slot for different modes, and some expose the symbol with the SDK switched off.
    internal static bool TryNative(string id, Viewport viewport, out Viewport.Scaling3DModeEnum mode)
    {
        mode = Viewport.Scaling3DModeEnum.Bilinear;
        if (!ForwardPlus || OS.GetName() != "Windows") return false;
        var (constant, singleton, check) = id switch
        {
            "dlss" => ("SCALING_3D_MODE_DLSS", "StreamlineManager", "is_dlss_supported"),
            "fsr3" => ("SCALING_3D_MODE_FSR3", "FidelityFXManager", "is_fsr3_supported"),
            "xess" => ("SCALING_3D_MODE_XESS", "", "get_xess_status"),
            _ => ("", "", "")
        };
        if (constant.Length == 0 || !ClassDB.ClassHasIntegerConstant("Viewport", constant)) return false;
        if (id == "xess")
        {
            if (viewport is null || !viewport.HasMethod(check) || viewport.Call(check).AsInt32() is < 1 or > 4)
                return false;
        }
        else
        {
            if (!Engine.HasSingleton(singleton)) return false;
            var provider = Engine.GetSingleton(singleton);
            if (provider is null || !provider.HasMethod(check) || !provider.Call(check).AsBool()) return false;
        }
        mode = (Viewport.Scaling3DModeEnum)ClassDB.ClassGetIntegerConstant("Viewport", constant);
        return true;
    }
}

public sealed partial class GlobePresentation
{
    private Vector2I _mapOutputSize;
    private ShaderMaterial _nisMaterial;
    private string _mapScaling = "auto";
    private float _nisStrength = .5f;
    private float _appliedMapScale = -1;
    private bool _nisFailed;
    private int _xessChecksLeft;
    private Viewport.Scaling3DModeEnum _nativeScaling;
    internal string MapScalingPath { get; private set; } = "native";

    // Read settings and probe any optional SDKs on change only, never on a frame tick.
    private void ReadMapScaling()
    {
        var requested = Simulation.SettingsCatalog.Chosen("map_upscaling_mode") ?? "auto";
        _mapScaling = requested switch
        {
            "dlss" or "fsr3" or "xess" => MapUpscaling.TryNative(requested, _viewport, out _nativeScaling) ? requested : "auto",
            "nis" or "driver" or "fsr" or "fsr2" => MapUpscaling.Supported(requested) ? requested : "auto",
            "bilinear" => requested,
            _ => "auto"
        };
        _nisStrength = Simulation.SettingsCatalog.Of("map_nis_sharpness") is null
            ? .5f : Math.Clamp(Simulation.SettingsCatalog.Number("map_nis_sharpness"), 0f, 1f);
        _appliedMapScale = -1;
        if (_mapScaling != "nis") _nisFailed = false;
    }

    private void ApplyMapScaling(float scale)
    {
        var size = _mapOutputSize;
        var mode = Viewport.Scaling3DModeEnum.Bilinear;
        var internalScale = scale;
        var path = scale >= .999f ? "native" : "bilinear";
        ShaderMaterial filter = null;
        if (_mapScaling == "nis" && !_nisFailed && scale <= 1f && size.X >= 2 && size.Y >= 2)
        {
            var input = new Vector2I((int)MathF.Ceiling(size.X * scale), (int)MathF.Ceiling(size.Y * scale));
            if (_nisMaterial is null)
                _nisMaterial = NisUpscaler.Create(input, size, _nisStrength);
            else
                NisUpscaler.Configure(_nisMaterial, input, size, _nisStrength);
            _nisFailed = _nisMaterial is null;
            if (!_nisFailed)
            {
                filter = _nisMaterial;
                internalScale = 1f; // the canvas pass already owns the reduction
                size = input;
                path = "nis";
            }
        }
        else if (scale < .999f && MapUpscaling.ForwardPlus)
        {
            (mode, path) = _mapScaling switch
            {
                "fsr2" => (Viewport.Scaling3DModeEnum.Fsr2, "fsr2"),
                "auto" or "fsr" => (Viewport.Scaling3DModeEnum.Fsr, "fsr"),
                "dlss" or "fsr3" or "xess" => (_nativeScaling, _mapScaling),
                _ => (Viewport.Scaling3DModeEnum.Bilinear, "bilinear")
            };
        }

        if (_picture.Material != filter)
        {
            _picture.TextureFilter = filter is null ? CanvasItem.TextureFilterEnum.ParentNode : CanvasItem.TextureFilterEnum.Linear;
            _picture.Material = filter;
        }
        if (_viewport.Size != size) _viewport.Size = size;
        if (_viewport.Scaling3DMode != mode) _viewport.Scaling3DMode = mode;
        if (MathF.Abs(_viewport.Scaling3DScale - internalScale) > .0005f)
            _viewport.Scaling3DScale = internalScale;
        MapScalingPath = path;
        _appliedMapScale = scale;
        if (path == "xess")
        {
            // Context creation and the first driver dispatch run after this frame.
            // A loaded runtime alone cannot prove that the viewport used it.
            MapScalingPath = "xess-pending";
            if (_xessChecksLeft == 0) RenderingServer.FramePostDraw += CheckXeSS;
            _xessChecksLeft = 12;
        }
    }

    private void CheckXeSS()
    {
        RenderingServer.FramePostDraw -= CheckXeSS;
        if (!IsInsideTree() || !IsInstanceValid(_viewport) || MapScalingPath != "xess-pending")
        {
            _xessChecksLeft = 0;
            return;
        }
        var status = _viewport.Call("get_xess_status").AsInt32();
        if (status is 3 or 4)
        {
            _xessChecksLeft = 0;
            MapScalingPath = "xess";
            return;
        }
        if (status is 1 or 2 && --_xessChecksLeft > 0)
        {
            RenderingServer.FramePostDraw += CheckXeSS;
            return;
        }
        _xessChecksLeft = 0;
        _mapScaling = "fsr2";
        GD.PushWarning("XeSS did not confirm a frame. Restoring FSR 2.2.");
        ApplyMapScaling(_appliedMapScale);
        WakeGlobeRendering();
    }
}
