using System;
using Godot;

namespace DealOrForce;

/// <summary>The phone's clouds, drawn into a small picture every few seconds (<see cref="BakedCloudShader"/>).</summary>
public sealed partial class GlobePresentation
{
    // Nine texels to the finest cloud: the picture is smoother than the screen can tell.
    private const int CloudBakeWidth = 512, CloudBakeHeight = 256;
    // A cloud's shape moves by less than one of the picture's 255 steps in this time.
    private const float CloudBakeSeconds = 3f;

    private SubViewport _cloudBake;
    private ShaderMaterial _cloudBakeMaterial;
    private float _cloudBakedAt = float.NaN;

    private string SkyShaderCode() => _packedLookups is null ? CloudShader : BakedCloudShader.Sky(CloudShader);

    private void CreateCloudBake(Node3D world)
    {
        _cloudBake = null;
        _cloudBakedAt = float.NaN;
        if (_packedLookups is null) return;
        _cloudBakeMaterial = new ShaderMaterial { Shader = new Shader { Code = BakedCloudShader.Bake(CloudShader) } };
        _cloudBakeMaterial.SetShaderParameter("quality_tier", _weatherQualityTier);
        _cloudBake = new SubViewport
        {
            Name = "CloudBake",
            Size = new Vector2I(CloudBakeWidth, CloudBakeHeight),
            Disable3D = true,
            TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
        };
        _cloudBake.AddChild(new ColorRect { Size = new Vector2(CloudBakeWidth, CloudBakeHeight), Material = _cloudBakeMaterial });
        world.AddChild(_cloudBake);
        var picture = _cloudBake.GetTexture();
        _cloudMaterial.SetShaderParameter("cloud_field", picture);
        _cloudShadeMaterial.SetShaderParameter("cloud_field", picture);
    }

    private void BakeClouds(float clock)
    {
        if (!IsInstanceValid(_cloudBake) || MathF.Abs(clock - _cloudBakedAt) < CloudBakeSeconds) return;
        _cloudBakedAt = clock;
        _cloudBakeMaterial.SetShaderParameter("wind", clock);
        _cloudBake.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }
}
