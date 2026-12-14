using System;
using System.IO;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // Safe mode is an explicit escape hatch, not an automatic visual downgrade on
    // every integrated GPU. The normal Compatibility and Mobile paths retain the full material.
    private static bool ReducedMap => Array.IndexOf(OS.GetCmdlineUserArgs(), "--safe-map") >= 0;
    internal static bool UsePackedMapShader =>
        !ReducedMap && RenderingServer.GetCurrentRenderingMethod() is "gl_compatibility" or "mobile";
    private Texture2DArray _packedLookups, _packedIds, _packedWater;
    private Image _packedLookupRgbaScratch;
    private byte[] _packedLookupRgbaBytes;
    private byte[] _nationLutPixels;
    private Image _nationLutImage;
    private ImageTexture _nationLutTexture;
    private ImageTexture _regionLutTexture;

    private void InitializePackedTextures()
    {
        if (!UsePackedMapShader) return;
        using var lookup = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
        _packedLookups = CreateArray(lookup, PackedMapShader.Lookups.Count);
        _globeMaterial.SetShaderParameter("packed_lookups", _packedLookups);
        using var ids = Image.CreateEmpty(2, 2, false, Image.Format.Rg8);
        _packedIds = CreateArray(ids, PackedMapShader.Ids.Count);
        _globeMaterial.SetShaderParameter("packed_ids", _packedIds);
    }

    /// <summary>Builds and uploads the compact 256x256 region/nation lookup tables derived from <paramref name="topology"/>.</summary>
    private void UploadProvinceLookupLuts(Simulation.ProvinceTopology topology)
    {
        if (topology is null || _globeMaterial is null) return;
        var count = Math.Min(topology.ProvinceCount, 256 * 256 - 1);
        var regionBytes = new byte[256 * 256 * 4];
        var nationBytes = _nationLutPixels ??= new byte[256 * 256 * 4];
        Array.Clear(nationBytes);
        var states = topology.ProvinceToState;
        var nations = topology.ProvinceToNation;
        for (var p = 1; p <= count; p++)
        {
            var off = p * 4;
            var reg = p < states.Length ? states[p] : (ushort)0;
            regionBytes[off] = (byte)(reg & 0xFF);
            regionBytes[off + 1] = (byte)(reg >> 8);
            regionBytes[off + 3] = 255;

            var nat = p < nations.Length ? nations[p] : (ushort)0;
            nationBytes[off] = (byte)(nat & 0xFF);
            nationBytes[off + 1] = (byte)(nat >> 8);
            nationBytes[off + 3] = 255;
        }
        using var regionImg = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, regionBytes);
        UpdateMapImage("province_to_region_lut", regionImg, ref _regionLutTexture);
        if (_nationLutImage is null) _nationLutImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, nationBytes);
        else _nationLutImage.SetData(256, 256, false, Image.Format.Rgba8, nationBytes);
        UpdateMapImage("province_to_nation_lut", _nationLutImage, ref _nationLutTexture);
    }

    /// <summary>Incrementally patches only provinces whose ownership changed since the authored raster.</summary>
    private void SyncProvinceNationLutFromOwnerIds(byte[] ownerIds)
    {
        if (_globeMaterial is null || ownerIds is null || _paintedOwner is null || _provinceTopology is null) return;
        var count = Math.Min(_provinceTopology.ProvinceCount, Math.Min(_paintedOwner.Length - 1, 256 * 256 - 1));
        if (count <= 0) return;
        var nationBytes = _nationLutPixels ??= new byte[256 * 256 * 4];
        var changed = false;
        for (var p = 1; p <= count; p++)
        {
            var off = p * 4;
            if (off + 2 >= ownerIds.Length) break;
            var moved = ownerIds[off + 2];
            byte lo, hi;
            if (moved != 0)
            {
                lo = ownerIds[off];
                hi = ownerIds[off + 1];
            }
            else
            {
                var orig = _paintedOwner[p];
                lo = (byte)(orig & 0xFF);
                hi = (byte)(orig >> 8);
            }
            if (nationBytes[off] == lo && nationBytes[off + 1] == hi && nationBytes[off + 2] == moved && nationBytes[off + 3] == 255)
                continue;
            nationBytes[off] = lo;
            nationBytes[off + 1] = hi;
            nationBytes[off + 2] = moved;
            nationBytes[off + 3] = 255;
            changed = true;
        }
        if (!changed) return;
        if (_nationLutImage is null) _nationLutImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, nationBytes);
        else _nationLutImage.SetData(256, 256, false, Image.Format.Rgba8, nationBytes);
        UpdateMapImage("province_to_nation_lut", _nationLutImage, ref _nationLutTexture);
    }

    /// <summary>Upload a layer directly, without allocating an unused 2D GPU copy.</summary>
    private bool UploadPacked(string uniform, Image image)
    {
        if (_packedLookups is null) return false;
        var layer = PackedMapShader.Layer(PackedMapShader.Lookups, uniform);
        if (layer >= 0)
        {
            if (image.GetWidth() != 256 || image.GetHeight() != 256 || image.HasMipmaps())
                throw new InvalidDataException("Map lookup must be 256x256 without mipmaps: " + uniform);
            if (image.GetFormat() == Image.Format.Rgba8) _packedLookups.UpdateLayer(image, layer);
            else if (image.GetFormat() == Image.Format.R8)
            {
                var src = image.GetData();
                var dst = _packedLookupRgbaBytes ??= new byte[256 * 256 * 4];
                for (int s = 0, d = 0; s < src.Length && d + 3 < dst.Length; s++, d += 4)
                {
                    var v = src[s];
                    // Match Godot's Image.Convert(R8 -> Rgba8) layout (R=v, G=0, B=0, A=255).
                    dst[d] = v; dst[d + 1] = 0; dst[d + 2] = 0; dst[d + 3] = 255;
                }
                if (_packedLookupRgbaScratch is null)
                    _packedLookupRgbaScratch = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, dst);
                else
                    _packedLookupRgbaScratch.SetData(256, 256, false, Image.Format.Rgba8, dst);
                _packedLookups.UpdateLayer(_packedLookupRgbaScratch, layer);
            }
            else if (image.GetFormat() == Image.Format.Rg8)
            {
                var src = image.GetData();
                var dst = _packedLookupRgbaBytes ??= new byte[256 * 256 * 4];
                for (int s = 0, d = 0; s + 1 < src.Length && d + 3 < dst.Length; s += 2, d += 4)
                {
                    dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = 0; dst[d + 3] = 255;
                }
                if (_packedLookupRgbaScratch is null)
                    _packedLookupRgbaScratch = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, dst);
                else
                    _packedLookupRgbaScratch.SetData(256, 256, false, Image.Format.Rgba8, dst);
                _packedLookups.UpdateLayer(_packedLookupRgbaScratch, layer);
            }
            else
            {
                using var rgba = (Image)image.Duplicate();
                rgba.Convert(Image.Format.Rgba8);
                _packedLookups.UpdateLayer(rgba, layer);
            }
            return true;
        }
        layer = PackedMapShader.Layer(PackedMapShader.Ids, uniform);
        if (layer < 0) return false;
        if (image.GetFormat() != Image.Format.Rg8 || image.HasMipmaps())
            throw new InvalidDataException("Map IDs must remain lossless RG8: " + uniform);
        if (_packedIds.GetWidth() != image.GetWidth() || _packedIds.GetHeight() != image.GetHeight())
        {
            if (_packedIds.GetWidth() != 2)
                throw new InvalidDataException("Geographic ID layers must have identical dimensions.");
            using var blank = Image.CreateEmpty(image.GetWidth(), image.GetHeight(), false, Image.Format.Rg8);
            _packedIds = CreateArray(blank, PackedMapShader.Ids.Count);
            _globeMaterial.SetShaderParameter("packed_ids", _packedIds);
        }
        _packedIds.UpdateLayer(image, layer);
        return true;
    }

    /// <summary>Create the single-layer province_ids array directly from its real image with zero blank upload.</summary>
    private bool UploadPackedIds(Image provinceIds)
    {
        if (_packedLookups is null) return false;
        if (provinceIds.GetFormat() != Image.Format.Rg8 || provinceIds.HasMipmaps())
            throw new InvalidDataException("Map IDs must remain lossless RG8.");

        var layers = new Godot.Collections.Array<Image> { provinceIds };
        var created = new Texture2DArray();
        var result = created.CreateFromImages(layers);
        if (result != Error.Ok) throw new InvalidDataException("Map ID texture array: " + result);
        _packedIds = created;
        _globeMaterial.SetShaderParameter("packed_ids", created);
        return true;
    }

    private void UploadMapImage(string uniform, Image image)
    {
        if (!UploadPacked(uniform, image))
            _globeMaterial.SetShaderParameter(uniform, ImageTexture.CreateFromImage(image));
    }

    // Existing revision gates still decide WHEN a table changes. Both backends use
    // the same image and update on that revision, so peace/occupation/fog never freeze.
    private void UpdateMapImage(string uniform, Image image, ref ImageTexture texture)
    {
        if (string.Equals(uniform, "province_owner_ids", StringComparison.Ordinal) && _ownerIdPixels is not null)
            SyncProvinceNationLutFromOwnerIds(_ownerIdPixels);
        if (UploadPacked(uniform, image)) return;
        if (texture is not null && IsInstanceValid(texture) &&
            texture.GetWidth() == image.GetWidth() &&
            texture.GetHeight() == image.GetHeight() &&
            texture.GetFormat() == image.GetFormat())
        {
            texture.Update(image);
        }
        else
        {
            texture = ImageTexture.CreateFromImage(image);
            _globeMaterial.SetShaderParameter(uniform, texture);
        }
    }

    private static Texture2DArray CreateArray(Image image, int count)
    {
        var layers = new Godot.Collections.Array<Image>();
        // The server copies each layer synchronously; a single blank CPU image is
        // enough to initialize an array, rather than N equally large CPU buffers.
        for (var i = 0; i < count; i++) layers.Add(image);
        var texture = new Texture2DArray();
        var result = texture.CreateFromImages(layers);
        if (result != Error.Ok) throw new InvalidDataException("Map texture array: " + result);
        return texture;
    }
}
