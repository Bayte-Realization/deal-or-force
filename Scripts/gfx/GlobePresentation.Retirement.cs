// SPDX-License-Identifier: GPL-3.0-only
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Called only after a successful scene change to the standalone menu.
    internal void ReleaseDepartedMap()
    {
        if (IsInstanceValid(this) && !IsInsideTree()) _globe?.ReleaseDepartedMap();
    }
}

public sealed partial class GlobePresentation
{
    // Only the two textures created by UploadMapWater/UploadRiverCentres.
    // The original placeholders and any borrowed water tiles stay untouched.
    private ImageTexture _phoneHydrology, _phoneRiverCentres;

    private void BindWaterImage(string uniform, Image pixels, ref ImageTexture owner)
    {
        var created = ImageTexture.CreateFromImage(pixels);
        using Variant binding = created;
        _globeMaterial.SetShaderParameter(uniform, binding);
        if (_packedLookups is not null && PhoneMap) owner = created;
    }

    internal void ReleaseDepartedMap()
    {
        if (!IsInstanceValid(this) || IsInsideTree()) return;
        if (!_mapApplied || _gpuMapBound) return;
        if (_packedLookups is null || !PhoneMap) return;

        // A crossover bake duplicates the globe material and its texture parameters.
        // The weather shell borrows just the plate and the two lookup arrays.
        DetachMapImages(_globeMaterial);
        DetachMapImages(_crossoverBakeMaterial);
        if (IsInstanceValid(_mistMaterial)) DetachPoliticalImages(_mistMaterial);
        _wMistPackedIds = _wMistPackedLookups = null;
        _wMistPoliticalMapObj = null;

        // Never dispose a value read back from a shader, the compute renderer or
        // a resource loader. Only these per-globe upload destinations are owned.
        ReleaseUpload(ref _plateTexture);
        ReleaseUpload(ref _packedIds);
        ReleaseUpload(ref _packedLookups);
        ReleaseUpload(ref _terrainSurfaceTexture);
        ReleaseUpload(ref _phoneHydrology);
        ReleaseUpload(ref _phoneRiverCentres);
    }

    private static void DetachMapImages(ShaderMaterial material)
    {
        if (!IsInstanceValid(material)) return;
        DetachPoliticalImages(material);
        material.SetShaderParameter("hydrology_map", default(Variant));
        material.SetShaderParameter("river_centre_map", default(Variant));
        material.SetShaderParameter("terrain_surface", default(Variant));
    }

    private static void DetachPoliticalImages(ShaderMaterial material)
    {
        material.SetShaderParameter("political_map", default(Variant));
        material.SetShaderParameter("packed_ids", default(Variant));
        material.SetShaderParameter("packed_lookups", default(Variant));
    }

    private static void ReleaseUpload<T>(ref T owner) where T : Texture
    {
        var texture = owner;
        owner = null;
        if (IsInstanceValid(texture)) texture.Dispose();
    }
}
