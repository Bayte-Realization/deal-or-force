using Godot;

namespace DealOrForce;

/// <summary>The packed map's own savings (<see cref="PhoneMapShader"/>, <see cref="MapIdBlocks"/>), on the globe.</summary>
public sealed partial class GlobePresentation
{
    private static bool PhoneMap => RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility" &&
        Platform.PlatformProfile.Current is { IsTouchPrimary: true, GraphicsQualityTier: not Platform.PlatformGraphicsTier.DesktopHigh };
    private ShaderMaterial _groundWithHoles;

    private void UploadMovedOwners(byte[] ownerIds)
    {
        MapIdBlocks.MarkMoved(ownerIds, _paintedOwner);
        if (_ownerIdImage is null) _ownerIdImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, ownerIds);
        else _ownerIdImage.SetData(256, 256, false, Image.Format.Rgba8, ownerIds);
        UpdateMapImage("province_owner_ids", _ownerIdImage, ref _ownerIdTexture);
    }

    /// <summary>The first destroyed province: from now on the packed map may leave gaps in the ground.</summary>
    private void OpenGroundHoles()
    {
        if (_packedLookups is null || ReferenceEquals(_groundWithHoles, _globeMaterial)) return;
        _groundWithHoles = _globeMaterial;
        _globeMaterial.Shader.Code = PackedMapCode();
    }

    /// <summary>The packed map's program as this map needs it now: with gaps or without, for the baked ground or not.</summary>
    private string PackedMapCode() => PackedMapShader.Build(MapColorSpaceShader.Build(LoadGlobeShaderSource()),
        holes: ReferenceEquals(_groundWithHoles, _globeMaterial), PhoneMap, _phoneGroundShader);
}
