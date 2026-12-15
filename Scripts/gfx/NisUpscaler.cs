// NVIDIA Image Scaling SDK v1.0.3, SDR NVScaler adaptation.
// Copyright (c) 2022 NVIDIA CORPORATION & AFFILIATES. MIT, see game/shaders/nis-license.md.
using System;
using System.IO;
using Godot;

namespace DealOrForce;

/// <summary>One SDR NVScaler pass on the globe texture, before the screen-space HUD.</summary>
internal static partial class NisUpscaler
{
    internal const string Version = "1.0.3";
    private const string FileName = "nis_scaler.gdshader";
    private const string ResourcePath = "res://game/shaders/" + FileName;
    private const string Coefficients = "nis_coefficients";
    private const string Sizes = "nis_sizes";
    private const string Mapping = "nis_mapping";
    private const string Sharpness = "nis_sharpen";

    internal static ShaderMaterial Create(Vector2I source, Vector2I output, float sharpness)
    {
        if (!Supports(source, output)) return null;
        try
        {
            var shader = LoadShader();
            if (shader is null || !HasUniforms(shader))
            {
                GD.PushWarning("NIS NVScaler unavailable: missing or invalid " + ResourcePath);
                return null;
            }

            var material = new ShaderMaterial { Shader = shader, ResourceName = "NVIDIA Image Scaling " + Version };
            material.SetShaderParameter(Coefficients, CreateKernels());
            Configure(material, source, output, sharpness);
            if (IsReady(material)) return material;
            material.Dispose();
            GD.PushWarning("NIS NVScaler unavailable: invalid filter bank or texture dimensions.");
        }
        catch (Exception error)
        {
            GD.PushWarning("NIS NVScaler unavailable: " + error.Message);
        }
        return null;
    }

    internal static bool Supports(Vector2I source, Vector2I output) =>
        source.X > 0 && source.Y > 0 && source.X <= output.X && source.Y <= output.Y &&
        2L * source.X >= output.X && 2L * source.Y >= output.Y;

    // The full-size TextureRect consumes a reduced SubViewport. Configure only when
    // resizing / changing the slider. No readback or texture upload on rendered frames.
    internal static void Configure(ShaderMaterial material, Vector2I source, Vector2I output, float sharpness)
    {
        if (material is null) return;
        if (!Supports(source, output))
        {
            material.SetShaderParameter(Sizes, Vector4.Zero);
            return;
        }
        material.SetShaderParameter(Sizes, new Vector4(source.X, source.Y, output.X, output.Y));
        // Feed the CPU-rounded scales and reciprocals, just as NVScalerUpdateConfig
        // does. An approximate GPU division can move a sample into another phase.
        material.SetShaderParameter(Mapping, new Vector4((float)source.X / output.X,
            (float)source.Y / output.Y, 1f / source.X, 1f / source.Y));
        // NVScalerUpdateConfig (NIS_Config.h), NISHDRMode::None.
        var slider = (float.IsFinite(sharpness) ? Math.Clamp(sharpness, 0f, 1f) : 0.5f) - 0.5f;
        var maxScale = slider >= 0f ? 1.25f : 1.75f;
        var minScale = slider >= 0f ? 1.25f : 1f;
        var strengthMin = MathF.Max(0f, 0.4f + slider * minScale * 1.2f);
        var strengthMax = 1.6f + slider * maxScale * 1.8f;
        var limitMin = MathF.Max(0.1f, 0.14f + slider * minScale * 0.32f);
        var limitMax = 0.5f + slider * minScale * 0.6f;
        material.SetShaderParameter(Sharpness, new Vector4(strengthMin, strengthMax - strengthMin,
            limitMin, limitMax - limitMin));
    }

    // Intended for setup and verification probes, not the frame loop. An invalid
    // shader can still have a valid Resource RID, so require its actual uniforms.
    internal static bool IsReady(ShaderMaterial material)
    {
        if (!GodotObject.IsInstanceValid(material) || !GodotObject.IsInstanceValid(material.Shader) ||
            !HasUniforms(material.Shader)) return false;
        var bank = material.GetShaderParameter(Coefficients).AsGodotObject() as Texture2D;
        var sizes = material.GetShaderParameter(Sizes).AsVector4();
        return GodotObject.IsInstanceValid(bank) && bank.GetWidth() == 3 && bank.GetHeight() == 64 &&
            bank.GetRid().IsValid && sizes.X > 0 && sizes.Y > 0 && sizes.Z >= sizes.X && sizes.W >= sizes.Y;
    }

    private static bool HasUniforms(Shader shader)
    {
        var count = 0;
        foreach (var item in shader.GetShaderUniformList())
            if (item.AsGodotDictionary()["name"].AsString() is Coefficients or Sizes or Mapping or Sharpness) count++;
        return count == 4;
    }

    private static Shader LoadShader()
    {
        var prefix = RenderingServer.GetCurrentRenderingMethod() == "forward_plus" ? "#define NIS_FMA\n" : "";
        if (Godot.FileAccess.FileExists(ResourcePath))
            return new Shader { Code = prefix + Godot.FileAccess.GetFileAsString(ResourcePath) };
        var disk = Simulation.GameDataLoader.FindDataFile("shaders", FileName);
        if (!string.IsNullOrEmpty(disk) && File.Exists(disk))
            return new Shader { Code = prefix + File.ReadAllText(disk) };
        var imported = ResourceLoader.Exists(ResourcePath) ? GD.Load<Shader>(ResourcePath) : null;
        return imported is null || prefix.Length == 0 ? imported : new Shader { Code = prefix + imported.Code };
    }
}
