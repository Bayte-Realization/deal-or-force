using System;
using System.IO;
using Godot;

namespace DealOrForce;

public readonly record struct GlobePick(
    Simulation.Nation Nation,
    Simulation.ScenarioState State,
    int ProvinceId,
    float Latitude,
    float Longitude
)
{
    internal Vector2? PointerPosition { get; init; }
}

public sealed partial class GlobePresentation
{
    private void ResetRevisionTrackingIfCampaignChanged(Simulation.Campaign campaign)
    {
        if (ReferenceEquals(_syncedCampaign, campaign)) return;
        _syncedCampaign = campaign;
        _counterFlagQueue.Clear();
        _queuedFlagTags.Clear();
        _changedFlagTags.Clear();
        _flagsThisSync.Clear();
        _flagsOfHash = int.MinValue;
        _pruneChangedCounterCards = true;
        _counterOfNation.Clear();
        _countersBySnapshot.Clear();
        _countersAsked.Clear();
        _controlRevision = -1;
        _frontRevision = -1;
        _frontWarRevision = -1;
        _lastCombatSyncHours = -1;
        _lastLockFreeVisualVersion = -1;
        _lastLockFreeBattleHours = -1;
        _lastLockFreeBattleCount = -1;
        _lastLockFreeBattleFog = false;
        _lastLockFreeNationPaletteHash = 0;
        _lastLockFreeArmyVersion = -1;
        _lastLockFreeArmyHours = -1;
        _lastLockFreeArmyMapRev = -1;
        _lastLockFreeArmyFog = false;
        _lastLockFreeArmyShownNation = -999;
        _lastLockFreeArmyFlat = false;
        _lastLockFreeArmySelectionHash = 0;
        _lockFreeArmyStructureFingerprint = int.MinValue;
        _hydratedLockFreeArmyVersion = -1;
        _lockFreeLabelBudgetPending = false;
        _frontGeometryRevision = -1;
        _frontGeometryDirty = false;
        _armyStructureFingerprint = int.MinValue;
        _deferredLabelAnchors = null;
        _deferredLabelNations = null;
    }

    private void AccumulateFencedSyncTimers(double delta)
    {
        var frame = Engine.GetProcessFrames();
        if (_fencedTimersAccumFrame == frame) return;
        _fencedTimersAccumFrame = frame;
        _pendingWorldDelta += delta;
        _sinceLastFencedSync += delta;
        _visualClock += delta;
        for (var p = 0; p < 4; p++) _visualPhaseAccum[p] += delta;
        _militaryVisualAccumulator += delta;
        _routeVisualAccumulator += delta;
        _controllerUploadTimer += delta;
    }

    private bool TryBeginActionRead(out Simulation.Campaign campaign, int timeoutMs = 150)
    {
        campaign = _campaign;
        return campaign is not null && campaign.TryEnterRead(timeoutMs, true);
    }

    /// <summary>
    /// A read for an interactive action (a tap, a long press): the background worker preempts at
    /// the next stage boundary and stays off the gate while this waits.
    /// </summary>
    private bool TryBeginPriorityActionRead(out Simulation.Campaign campaign, int timeoutMs = 45)
    {
        campaign = _campaign;
        return campaign is not null && campaign.AccessGate.TryEnterPriorityRead(timeoutMs);
    }

    private static string LoadGlobeShaderSource()
    {
        // The export ships the canonical source with the game data (also on
        // Android). Do not let an older copy in the engine pack shadow it.
        var disk = Simulation.GameDataLoader.FindDataFile("shaders", "globe_map.gdshader");
        if (!string.IsNullOrEmpty(disk)) return File.ReadAllText(disk).Replace("\r\n", "\n");
        if (Godot.FileAccess.FileExists(MapShaderSource.ResourcePath))
            return Godot.FileAccess.GetFileAsString(MapShaderSource.ResourcePath).Replace("\r\n", "\n");
        return GD.Load<Shader>(MapShaderSource.ResourcePath)?.Code?.Replace("\r\n", "\n")
            ?? throw new FileNotFoundException($"Missing globe shader: {MapShaderSource.ResourcePath}");
    }

    private void SyncMobileFastShaderUniform()
    {
        if (_globeMaterial is null) return;
        var profile = Platform.PlatformProfile.Current;
        var wantFast = profile is { IsMobile: true } || Platform.GodotPlatformBridge.EmulatedPhone ||
                       profile is { IsTouchPrimary: true } || CurrentShaderQualityTier() >= 0.5f;
        var value = wantFast ? 1f : 0f;
        if (Mathf.IsEqualApprox(value, _cachedMobileFastShader)) return;
        _cachedMobileFastShader = value;
        _globeMaterial.SetShaderParameter("mobile_fast_shader", value);
    }

    private void CreateGlobe(Node3D world)
    {
        var mesh = new SphereMesh
        {
            Radius = GlobeRadius,
            Height = GlobeRadius * 2f,
            RadialSegments = 256,
            Rings = 128
        };

        var shader = new Shader { Code = LoadGlobeShaderSource() };
        if (ReducedMap) shader.Code = CompatibilityMapShader.Source;
        else
        {
            shader.Code = MapColorSpaceShader.Build(shader.Code);
            if (UsePackedMapShader)
            {
                // Built for the ground this phone is about to load, so the map compiles once.
                _phoneGroundShader = PhoneMap && PhoneGroundRequest().Wanted;
                shader.Code = PackedMapShader.Build(shader.Code, holes: false, PhoneMap, _phoneGroundShader);
            }
            // OpenGL has no texture unit to spare for the marks, and its full map does without.
            else if (RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility") shader.Code = MapIdBlocks.ReadLayer(shader.Code);
        }
        _globeMaterial = new ShaderMaterial { Shader = shader };
        _groundLightTexture = null;
        _terrainPresented = false;
        if (_phoneGroundShader)
        {
            // Until the pictures arrive the sea is lit as flat ground is: 160 of 255.
            using var flatLight = Image.CreateEmpty(2, 2, false, Image.Format.L8);
            flatLight.Fill(new Color(160f / 255f, 160f / 255f, 160f / 255f));
            _globeMaterial.SetShaderParameter("relief_light", ImageTexture.CreateFromImage(flatLight));
        }
        _cachedOwnersMovedMaterial = null;
        _cachedOwnersMoved = null;
        _cachedMobileFastShader = -1f;
        InitializePackedTextures();
        ApplyMapVisualStyle();
        ApplyShaderQualityTier(force: true);
        SyncMobileFastShaderUniform();
        GD.Print("[dof] map material=" + (ReducedMap ? "safe-atlas (reduced visuals)" :
            _packedLookups is not null ? "full-packed-atlas (12 texture units)" : "full-atlas") + " renderer=" + RenderingServer.GetCurrentRenderingMethod());
        // Until the asynchronous political map has finished, the shader sees transparent
        // political pixels and presents the deliberately flat strategic ocean.
        using var transparent = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        var placeholder = ImageTexture.CreateFromImage(transparent);
        _globeMaterial.SetShaderParameter("political_map", placeholder);
        using var emptyIdImage = Image.CreateEmpty(2, 2, false, Image.Format.Rg8);
        var emptyIds = ImageTexture.CreateFromImage(emptyIdImage);
        if (_packedIds is null)
            _globeMaterial.SetShaderParameter("province_ids", emptyIds);
        using var dryWater = Image.CreateEmpty(2, 2, false, Image.Format.R8);
        dryWater.Fill(Colors.White);
        _globeMaterial.SetShaderParameter("hydrology_map", ImageTexture.CreateFromImage(dryWater));
        if (!ReducedMap) _globeMaterial.SetShaderParameter("river_centre_map", placeholder);
        if (UsePackedMapShader && PhoneMap || (!UsePackedMapShader && !ReducedMap && RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility"))
        {
            using var zeroBlocks = Image.CreateEmpty(2, 2, false, Image.Format.R8);
            _globeMaterial.SetShaderParameter("id_block_map", ImageTexture.CreateFromImage(zeroBlocks));
            _globeMaterial.SetShaderParameter("id_block_ready", 0f);
        }
        if (_packedLookups is null)
        {
            _globeMaterial.SetShaderParameter("province_to_region_lut", placeholder);
            _globeMaterial.SetShaderParameter("province_to_nation_lut", placeholder);
            using var blankOwnerIds = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            _ownerIdTexture = ImageTexture.CreateFromImage(blankOwnerIds);
            _globeMaterial.SetShaderParameter("province_owner_ids", _ownerIdTexture);
            using var blankCtrl = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            _controllerTexture = ImageTexture.CreateFromImage(blankCtrl);
            _globeMaterial.SetShaderParameter("province_control_colors", _controllerTexture);
            using var blankFront = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            _frontTexture = ImageTexture.CreateFromImage(blankFront);
            _globeMaterial.SetShaderParameter("front_membership", _frontTexture);
            using var blankMapMode = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            _mapModeTexture = ImageTexture.CreateFromImage(blankMapMode);
            _globeMaterial.SetShaderParameter("map_mode_colors", _mapModeTexture);
            using var blankResource = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            _resourceTexture = ImageTexture.CreateFromImage(blankResource);
            _globeMaterial.SetShaderParameter("resource_colors", _resourceTexture);
            using var blankVision = Image.CreateEmpty(256, 256, false, Image.Format.R8);
            _visionTexture = ImageTexture.CreateFromImage(blankVision);
            _globeMaterial.SetShaderParameter("fog_visibility", _visionTexture);
            using var blankSelection = Image.CreateEmpty(256, 256, false, Image.Format.R8);
            _selectedRegionTexture = ImageTexture.CreateFromImage(blankSelection);
            _globeMaterial.SetShaderParameter("selected_region_members", _selectedRegionTexture);
            if (!ReducedMap)
            {
                _borderPlanImage = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
                _borderPlanTexture = ImageTexture.CreateFromImage(_borderPlanImage);
                _globeMaterial.SetShaderParameter("border_plan_targets", _borderPlanTexture);
                _borderControllerImage = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
                _borderControllerTexture = ImageTexture.CreateFromImage(_borderControllerImage);
                _globeMaterial.SetShaderParameter("border_controller_ids", _borderControllerTexture);
            }
        }

        mesh.Material = _globeMaterial;
        _globeNode = new MeshInstance3D { Name = "PoliticalGlobe", Mesh = mesh, Layers = AtlasSurfaceLayers };
        world.AddChild(_globeNode);
    }

    private void RefreshProvinceControllers()
    {
        if (_campaign is { } campaign)
        {
            if (!campaign.TryEnterRead(0, true))
            {
                _controlRevision = -1;
                return;
            }
            try { RefreshProvinceControllersCore(); }
            finally { campaign.ExitRead(); }
            return;
        }
        RefreshProvinceControllersCore();
    }

    private void RefreshProvinceControllersCore()
    {
        if (_campaign?.ProvinceMap is null || _campaign.ProvinceController is null || _globeMaterial is null) return;
        RequestMapRedraw();
        EnsureNationIndex();
        var topology = _campaign.ProvinceMap;
        var pixels = _controlPixels ??= new byte[256 * 256 * 4];
        var ownerPixels = _ownerPixels ??= new byte[256 * 256 * 4];
        var ownerIds = _ownerIdPixels ??= new byte[256 * 256 * 4];
        _leasedRegionHolder.Clear();
        foreach (var arrangement in _campaign.LandArrangements)
            if (arrangement.Kind == Simulation.LandArrangementSystem.Lease &&
                _campaign.NationById(arrangement.HolderId) is { } tenant)
                foreach (var region in arrangement.Regions) _leasedRegionHolder[region] = tenant.MapIndex;
        var ownersMoved = Simulation.RasterOverlayKernel.PackProvinceOverlays(
            topology.ProvinceCount,
            topology.ProvinceToNation,
            _paintedOwner,
            _campaign.ProvinceController,
            _colorByMapIndex,
            OccupiedStripeAlpha,
            UnownedPaletteIndex,
            0x6E7B8BFFu,
            pixels,
            ownerPixels,
            ownerIds);
        if (_leasedRegionHolder.Count > 0)
            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                var write = province * 4;
                if (pixels[write + 3] != OccupiedStripeAlpha) continue;
                if (_leasedRegionHolder.TryGetValue(topology.ProvinceToState[province], out var tenantIndex) &&
                    tenantIndex == _campaign.ProvinceController[province])
                    pixels[write + 3] = LeasedAlpha;
            }
        if (_peacePreview.Count > 0)
        {
            var packed = _colorByMapIndex.TryGetValue(_peacePreviewOwner, out var claimColor)
                ? claimColor : 0xE7C966FFu;
            foreach (var province in _peacePreview)
            {
                if (province <= 0 || province > topology.ProvinceCount) continue;
                var write = province * 4;
                if (_peacePreviewOwners.Count > 0)
                    packed = _peacePreviewOwners.TryGetValue(province, out var receiver) &&
                             _colorByMapIndex.TryGetValue(receiver, out var receiverColor) ? receiverColor : 0xE7C966FFu;
                pixels[write] = (byte)((packed >> 24) & 0xFF);
                pixels[write + 1] = (byte)((packed >> 16) & 0xFF);
                pixels[write + 2] = (byte)((packed >> 8) & 0xFF);
                pixels[write + 3] = 255;
            }
        }

        if (_controlImage is null) _controlImage = Image.CreateFromData(256, 256, false, Image.Format.Rgba8, pixels);
        else _controlImage.SetData(256, 256, false, Image.Format.Rgba8, pixels);
        UpdateMapImage("province_control_colors", _controlImage, ref _controllerTexture);
        UploadPlateCatchUp();
        UploadMovedOwners(ownerIds);
        var movedVal = ownersMoved ? 1.0f : 0.0f;
        if (!ReferenceEquals(_cachedOwnersMovedMaterial, _globeMaterial) || _cachedOwnersMoved != ownersMoved)
        {
            _cachedOwnersMovedMaterial = _globeMaterial;
            _cachedOwnersMoved = ownersMoved;
            _globeMaterial.SetShaderParameter("owners_moved", movedVal);
        }
        RequestPlateRepaint(topology);
        _controlRevision = _campaign.MapRevision;
        _frontPreviewDeferred = true;
    }

    private static uint ParseHex(string value, uint fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var text = value.TrimStart('#');
        if (text.Length != 6 || !uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb))
            return fallback;
        return (rgb << 8) | 0xFFu;
    }
}
