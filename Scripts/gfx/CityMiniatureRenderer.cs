using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DealOrForce.Presentation;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Standalone renderer for the Blender 5.3 stylized-realistic 3D PBR city, capital and port
/// miniatures. Builds 8x4 (32) spatial chunks on a worker thread, uploads MultiMesh buffers
/// once per map revision, scales footprints and heights on the GPU via shader uniform, and
/// culls at O(32) chunk granularity on the main thread (zero main-thread city loops).
/// </summary>
public sealed partial class CityMiniatureRenderer
{
    private const float GlobeRadius = 5f;
    private const float FlatMapWidth = 20f;
    private const float FlatMapHeight = 10f;
    private const float FlatLineZ = 0.0042f;
    private const int KindCount = 3;
    private const int Harbor = (int)CityMiniatureKind.PortHarbor;
    private readonly Dictionary<HarborPeriod, ArrayMesh> _harborMeshes = new();
    private ShaderMaterial _harborMaterial;
    private readonly Dictionary<HarborPeriod, ArrayMesh> _closeHarbors = new();
    private const int ClosePortLimit = 8;
    private MultiMeshInstance3D _closePorts;
    private readonly List<(int Chunk, int Slot, float Load)> _nearby = new(ClosePortLimit);
    private Transform3D _lastView;
    private float _lastFlatZoom;
    private Vector2 _lastPortViewport;
    private float _lastPortFov;
    private bool _refreshClose = true;
    internal string ShoreReport => _activeBatch?.ShoreReport;
    internal int ClosePortCount => _nearby.Count;
    internal bool IsClosePort(int chunk, int slot) => _nearby.Exists(port => port.Chunk == chunk && port.Slot == slot);
    private IReadOnlyDictionary<int, float> _loads;
    private bool _cargoDirty;
    internal CityMiniatureLayout.Placement[] PreparedPlacements => _activeBatch?.AllPlacements ?? Array.Empty<CityMiniatureLayout.Placement>();
    internal HarborPeriod? PeriodOverride { get; set; }
    internal HarborPeriod? DisplayedPeriod { get; private set; }

    internal void SetHarborLoads(IReadOnlyDictionary<int, float> loads)
    {
        _loads = loads;
        _cargoDirty = true;
    }

    public readonly record struct FrameInput(
        Node3D Parent,
        Camera3D Camera,
        Campaign Campaign,
        IReadOnlyList<CityDefinition> Cities,
        CityCatalog.MapAnchor[] Anchors,
        bool[] IsCapital,
        bool MapApplied,
        bool FlatMap,
        float Distance,
        float FlatZoom,
        float FlatX,
        bool QualityAllowed,
        bool LabelsEnabled,
        bool? VerificationOverride,
        string LookMode,
        Vector3 SunDirection,
        Func<float, float, bool, float> SampleReliefLift = null,
        int ReliefKey = 0);

    private sealed class PreparedBatch
    {
        public ProvinceTopology Map;
        public string ShoreReport;
        public int Revision;
        public int ReliefKey;
        public CityMiniatureLayout.ObjMeshData[] MeshData;
        public Dictionary<CityDistricts.Key, CityMiniatureLayout.ObjMeshData> Districts;
        public CityMiniatureLayout.Placement[] AllPlacements;
        public ChunkSlice[] Chunks;
        public List<(int Province, int Chunk, int Slot, float MinimumScale)> Ports;
        public Dictionary<HarborPeriod, CityMiniatureLayout.ObjMeshData> CloseHarbors;
        public Dictionary<HarborPeriod, CityMiniatureLayout.ObjMeshData> Harbors;
    }

    private sealed class ChunkSlice
    {
        public Vector3 GlobeCenterNormal;
        public float CenterLon;
        public float CenterLat;
        public CityMiniatureLayout.Placement[] Placements;
        public Transform3D[][] GlobeTransforms;
        public Transform3D[][] FlatTransforms;
        public Color[][] Colors;
    }

    private Node3D _root;
    private Node3D[] _chunkNodes;
    private MultiMeshInstance3D[,] _batches;
    private ArrayMesh[] _meshes;
    private ShaderMaterial _material;
    // What the material was last sent, and the names it was sent under, made once: these three were set, each through a
    // new StringName, on every frame the miniatures were shown.
    private static readonly StringName ZoomScaleParam = "zoom_scale";
    private static readonly StringName FlatMapParam = "flat_map";
    private static readonly StringName SunDirectionParam = "sun_direction";
    private ShaderMaterial _sentMaterial;
    private float _sentZoomScale = float.NaN;
    private bool _sentFlat;
    private Vector3 _sentSunDir = new(float.NaN, float.NaN, float.NaN);

    private Task<PreparedBatch> _buildTask;
    private (ProvinceTopology Map, int Revision, int ReliefKey) _buildingFor;
    private (ProvinceTopology Map, int Revision, int ReliefKey) _uploadedFor;
    private PreparedBatch _activeBatch;
    private bool _uploadedFlat;
    private bool _visibilityDirty = true;

    public int VisibleInstanceCount { get; private set; }
    public bool IsHandlingCurrentLook { get; private set; }

    public void InvalidateVisibility() => _visibilityDirty = true;

    public void Update(in FrameInput input)
    {
        var enabledByMood = input.VerificationOverride.HasValue
            ? input.VerificationOverride.Value
            : input.LookMode == MapLook.RealisticValue && SettingsCatalog.Flag("map_city_models");

        IsHandlingCurrentLook = input.VerificationOverride.HasValue ||
                                input.LookMode == MapLook.RealisticValue ||
                                input.LookMode == MapLook.PaperValue;

        var visibility = CityMiniatureLayout.Visibility(input.FlatMap, input.Distance, input.FlatZoom);
        var wanted = enabledByMood &&
                     input.LookMode != MapLook.PaperValue &&
                     input.MapApplied &&
                     input.QualityAllowed &&
                     input.LabelsEnabled &&
                     visibility > 0.015f &&
                     input.Campaign?.ProvinceMap is not null &&
                     input.Cities is { Count: > 0 } &&
                     input.Anchors.Length == input.Cities.Count;

        if (!wanted)
        {
            HideAll();
            return;
        }

        EnsureSceneNodes(input.Parent);
        PollOrStartWorker(in input);

        if (_activeBatch is null)
        {
            HideAll();
            return;
        }

        if (_uploadedFlat != input.FlatMap || _visibilityDirty)
        {
            ApplyProjectionTransforms(_activeBatch, input.FlatMap);
            _uploadedFlat = input.FlatMap;
            _visibilityDirty = false;
        }

        UpdateHarbors(PeriodOverride ?? HarborArchitecture.Period(input.Campaign.HistoricalEra?.Id, input.Campaign.Date.Year));
        UpdateShaderUniforms(visibility, input.FlatMap, input.SunDirection);
        CullChunks(in input);
        UpdateClosePorts(in input);
        UpdateCloseDistricts(in input);
    }

    public bool VisibleFootprintsOnLand(ProvinceTopology map, HashSet<int> destroyed)
    {
        if (_activeBatch is null || map is null || VisibleInstanceCount == 0 || _chunkNodes is null)
            return true;
        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
        {
            if (!_chunkNodes[c].Visible) continue;
            var slice = _activeBatch.Chunks[c];
            for (var i = 0; i < slice.Placements.Length; i++)
            {
                var p = slice.Placements[i];
                if (!CityMiniatureLayout.FootprintOnLand(map, destroyed, p.Latitude, p.Longitude, p.FootprintDeg, p.LongitudeScale))
                    return false;
            }
        }
        return true;
    }

    internal void HideAll()
    {
        VisibleInstanceCount = 0;
        _refreshClose = true;
        if (_root is not null && GodotObject.IsInstanceValid(_root))
            _root.Visible = false;
    }

    private void EnsureSceneNodes(Node3D parent)
    {
        if (_root is not null && GodotObject.IsInstanceValid(_root)) return;
        _material = new ShaderMaterial { Shader = new Shader { Code = MiniatureShaderCode } };
        _harborMaterial = new ShaderMaterial { Shader = new Shader { Code = HarborShaderCode } };
        _root = new Node3D { Name = "CityMiniatures3D", Visible = false };
        parent.AddChild(_root);

        _closePorts = new MultiMeshInstance3D
        {
            Name = "HarborDetail",
            CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = GeometryInstance3D.GIModeEnum.Disabled,
            MaterialOverride = _harborMaterial,
            Multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, UseCustomData = true,
                InstanceCount = ClosePortLimit, VisibleInstanceCount = 0
            }
        };
        _root.AddChild(_closePorts);
        PrepareDistricts();
        _chunkNodes = new Node3D[CityMiniatureLayout.ChunkCount];
        _batches = new MultiMeshInstance3D[CityMiniatureLayout.ChunkCount, KindCount];
        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
        {
            var chunkNode = new Node3D { Name = $"CityChunk_{c:D2}", Visible = false };
            _root.AddChild(chunkNode);
            _chunkNodes[c] = chunkNode;
            for (var k = 0; k < KindCount; k++)
            {
                var mmi = new MultiMeshInstance3D
                {
                    Name = CityMiniatureLayout.ModelNames[k],
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                    MaterialOverride = _material,
                    Multimesh = new MultiMesh
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        UseColors = true,
                        UseCustomData = true,
                        InstanceCount = 0
                    }
                };
                chunkNode.AddChild(mmi);
                _batches[c, k] = mmi;
            }
        }
    }

    private void PollOrStartWorker(in FrameInput input)
    {
        var map = input.Campaign.ProvinceMap;
        // Key city/port/capital miniature batches on structural changes (destruction, capital moves,
        // yearly urban growth) rather than MapRevision, which mutates dozens of times per second
        // during wars without moving cities.
        var period = HarborArchitecture.Period(input.Campaign.HistoricalEra?.Id, input.Campaign.Date.Year);
        bool smooth = SettingsCatalog.Flag("map_smoothing");
        var rev = HashCode.Combine(period, smooth,
            input.Campaign.DestroyedProvinces.Count,
            input.Campaign.CapitalRevision,
            input.Campaign.ElapsedDays / 365);
        var reliefKey = input.ReliefKey;
        if (_buildTask is { IsCompleted: true })
        {
            if (_buildTask.Status == TaskStatus.RanToCompletion && _buildTask.Result is { } ready)
            {
                if (ReferenceEquals(ready.Map, map) && ready.Revision == rev && ready.ReliefKey == reliefKey)
                    UploadBatch(ready, input.FlatMap);
            }
            else if (_buildTask.Exception is { } error)
                GD.PushWarning($"[dof] miniature build: {error.GetBaseException().Message}");
            _buildTask = null;
        }

        var matchesUploaded = ReferenceEquals(_uploadedFor.Map, map) && _uploadedFor.Revision == rev && _uploadedFor.ReliefKey == reliefKey;
        var matchesBuilding = _buildTask is not null && ReferenceEquals(_buildingFor.Map, map) && _buildingFor.Revision == rev && _buildingFor.ReliefKey == reliefKey;
        if (matchesUploaded || matchesBuilding || _buildTask is not null) return;

        var citiesSnap = input.Cities;
        var anchorsSnap = (CityCatalog.MapAnchor[])input.Anchors.Clone();
        // A scenario switch can schedule this worker before the label layer
        // has rebuilt its stars. Snapshot the government's actual seat on the
        // same revision as the population, not the previous scenario's mask.
        var capsSnap = new bool[citiesSnap.Count];
        foreach (var nation in input.Campaign.Nations)
        {
            if (CapitalCore.SeatCity(input.Campaign, nation) is not { } seat) continue;
            int index = CityCatalog.IndexOf(seat.Id);
            if ((uint)index < (uint)capsSnap.Length) capsSnap[index] = true;
        }
        var destroyedSnap = input.Campaign.DestroyedProvinces.Count > 0
            ? new HashSet<int>(input.Campaign.DestroyedProvinces)
            : null;
        var urbanSnap = new Dictionary<int, long>(input.Campaign.States.Count);
        for (var i = 0; i < input.Campaign.States.Count; i++)
        {
            var st = input.Campaign.States[i];
            if (st is not null) urbanSnap[st.MapIndex] = CityLife.Urban(st);
        }
        var needMeshes = _meshes is null;
        string[] objTexts = needMeshes ? ReadObjSources() : null;
        var sampleLift = input.SampleReliefLift;
        var detailed = Platform.PlatformProfile.Current?.IsMobile != true;

        _buildingFor = (map, rev, reliefKey);
        _buildTask = Task.Run(() => BuildWorkerBatch(
            map, rev, reliefKey, citiesSnap, anchorsSnap, capsSnap, urbanSnap, destroyedSnap, objTexts, sampleLift, period, detailed, smooth));
    }

    private static string[] ReadObjSources()
    {
        var texts = new string[KindCount];
        var folder = CityMiniatureLayout.ModelsDirectory();
        for (var k = 0; k < KindCount; k++)
        {
            var name = CityMiniatureLayout.ModelNames[k];
            var resPath = $"res://game/gfx/models/cities/{name}.obj";
            if (Godot.FileAccess.FileExists(resPath))
                texts[k] = Godot.FileAccess.GetFileAsString(resPath);
            else
            {
                var diskPath = Path.Combine(folder, name + ".obj");
                texts[k] = File.Exists(diskPath) ? File.ReadAllText(diskPath) : "";
            }
        }
        return texts;
    }

    private static PreparedBatch BuildWorkerBatch(
        ProvinceTopology map,
        int rev,
        int reliefKey,
        IReadOnlyList<CityDefinition> cities,
        CityCatalog.MapAnchor[] anchors,
        bool[] caps,
        Dictionary<int, long> urbanByState,
        HashSet<int> destroyed,
        string[] objTexts,
        Func<float, float, bool, float> sampleReliefLift, HarborPeriod period, bool detailed, bool smooth)
    {
        CityMiniatureLayout.ObjMeshData[] meshData = null;
        if (objTexts is not null)
        {
            meshData = new CityMiniatureLayout.ObjMeshData[KindCount];
            for (var k = 0; k < KindCount; k++)
                meshData[k] = CityMiniatureLayout.ParseObj(CityMiniatureLayout.ModelNames[k], objTexts[k]);
        }

        var placements = CityMiniatureLayout.BuildPlacements(cities, anchors, caps, urbanByState, map, destroyed,
            HarborArchitecture.MinimumPortPopulation(period), CityDistricts.TownThreshold(period));
        var ports = new List<(int Province, int Chunk, int Slot, float MinimumScale)>();
        var portProvinces = new HashSet<int>();
        var perChunk = new List<CityMiniatureLayout.Placement>[CityMiniatureLayout.ChunkCount];
        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++) perChunk[c] = new List<CityMiniatureLayout.Placement>();
        for (var i = 0; i < placements.Length; i++) perChunk[placements[i].ChunkIndex].Add(placements[i]);

        int dryBefore = 0, dryAfter = 0, inlandBefore = 0, inlandAfter = 0, padsBefore = 0, padsAfter = 0;
        var chunks = new ChunkSlice[CityMiniatureLayout.ChunkCount];
        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
        {
            var (cLat, cLon) = CityMiniatureLayout.ChunkCenterDegrees(c);
            var list = perChunk[c];
            var byKindGlobe = new List<Transform3D>[KindCount];
            var byKindFlat = new List<Transform3D>[KindCount];
            var byKindCol = new List<Color>[KindCount];
            for (var k = 0; k < KindCount; k++)
            {
                byKindGlobe[k] = new List<Transform3D>();
                byKindFlat[k] = new List<Transform3D>();
                byKindCol[k] = new List<Color>();
            }

            for (var i = 0; i < list.Count; i++)
            {
                var p = list[i];
                var k = (int)p.Kind;
                // Placements come in population order. One provincial stop supplies one quay.
                if (k == Harbor)
                {
                    var pid = anchors[p.CityIndex].ProvinceId;
                    var fit = HarborShore.Fit(map, p, destroyed, out var before, smooth);
                    dryBefore += 4 - before.WetEnds;
                    dryAfter += 4 - fit.WetEnds;
                    if (before.WetEnds != 4) inlandBefore++;
                    if (fit.WetEnds != 4) inlandAfter++;
                    padsBefore += 5 - before.DryPads;
                    padsAfter += 5 - fit.DryPads;
                    // Placement and all gameplay coordinates stay on the original anchor.
                    // Only the visual transform follows the measured quay.
                    p = p with { Latitude = fit.Latitude, Longitude = fit.Longitude, BearingRad = fit.Bearing };
                    float minimum = detailed ? HarborShore.MinimumDetailScale(map, p, fit, smooth) : 1f;
                    ports.Add((portProvinces.Add(pid) ? pid : 0, c, byKindGlobe[k].Count, minimum));
                }
                var cb = MathF.Cos(p.BearingRad);
                var sb = MathF.Sin(p.BearingRad);

                var (c0, c1, c2, normal) = CityMiniatureLayout.GlobeBasisColumns(
                    p.Latitude, p.Longitude, p.BearingRad, p.FootprintDeg, GlobeRadius);
                var gRot = new Basis(
                    new Vector3(c0.X, c0.Y, c0.Z),
                    new Vector3(c1.X, c1.Y, c1.Z),
                    new Vector3(c2.X, c2.Y, c2.Z));
                var globeLift = sampleReliefLift?.Invoke(p.Latitude, p.Longitude, false) ?? 0f;
                var gOrigin = new Vector3(normal.X, normal.Y, normal.Z) * (GlobeRadius * 1.00018f + globeLift);
                byKindGlobe[k].Add(new Transform3D(gRot, gOrigin));

                var flatW = p.FootprintDeg * 1.35f * (FlatMapWidth / 360f / p.LongitudeScale);
                var flatD = p.FootprintDeg * 1.35f * (FlatMapHeight / 180f);
                var fRot = new Basis(
                    new Vector3(cb * flatW, sb * flatD, 0f),
                    new Vector3(-sb * flatW, cb * flatD, 0f),
                    new Vector3(0f, 0f, flatD * 1.15f));
                var flatLift = sampleReliefLift?.Invoke(p.Latitude, p.Longitude, true) ?? 0f;
                var fOrigin = new Vector3(p.Longitude / 360f * FlatMapWidth, p.Latitude / 180f * FlatMapHeight, FlatLineZ + flatLift);
                byKindFlat[k].Add(new Transform3D(fRot, fOrigin));

                byKindCol[k].Add(new Color(p.Shade, p.Shade, p.Shade, 1f));
            }

            var gArr = new Transform3D[KindCount][];
            var fArr = new Transform3D[KindCount][];
            var cArr = new Color[KindCount][];
            for (var k = 0; k < KindCount; k++)
            {
                gArr[k] = byKindGlobe[k].ToArray();
                fArr[k] = byKindFlat[k].ToArray();
                cArr[k] = byKindCol[k].ToArray();
            }

            chunks[c] = new ChunkSlice
            {
                CenterLat = cLat,
                CenterLon = cLon,
                GlobeCenterNormal = SpherePoint(cLat, cLon, 1f).Normalized(),
                Placements = list.ToArray(),
                GlobeTransforms = gArr,
                FlatTransforms = fArr,
                Colors = cArr
            };
        }

        return new PreparedBatch
        {
            Map = map,
            Revision = rev,
            ReliefKey = reliefKey,
            MeshData = meshData,
            Districts = objTexts is null ? null : CityDistricts.Load(true, message => GD.PushWarning(message)),
            AllPlacements = placements,
            Ports = ports,
            ShoreReport = $"sites={ports.Count} dry_ends={dryBefore}->{dryAfter} affected={inlandBefore}->{inlandAfter} wet_land_samples={padsBefore}->{padsAfter} smoothing={smooth}",
            CloseHarbors = objTexts is null || !detailed ? null : HarborArchitecture.Load(message => GD.PushWarning(message), detail: true),
            Harbors = objTexts is null ? null : HarborArchitecture.Load(message => GD.PushWarning(message)),
            Chunks = chunks
        };
    }

    private void UploadBatch(PreparedBatch batch, bool flatMap)
    {
        if (batch.MeshData is not null && _meshes is null)
        {
            foreach (var (key, data) in batch.Districts)
                _districts[key] = BuildGodotMesh(data);
            if (batch.CloseHarbors is not null)
                foreach (var (period, model) in batch.CloseHarbors)
                    _closeHarbors[period] = BuildGodotMesh(model, harbor: true);
            foreach (var (period, model) in batch.Harbors)
                _harborMeshes[period] = BuildGodotMesh(model, harbor: true);
            _meshes = new ArrayMesh[KindCount];
            for (var k = 0; k < KindCount; k++)
                _meshes[k] = BuildGodotMesh(batch.MeshData[k]);
            for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
                for (var k = 0; k < KindCount; k++)
                    _batches[c, k].Multimesh.Mesh = _meshes[k];
        }

        _activeBatch = batch;
        _uploadedFor = (batch.Map, batch.Revision, batch.ReliefKey);
        ApplyProjectionTransforms(batch, flatMap);
        _uploadedFlat = flatMap;
        _visibilityDirty = false;
    }

    private void UpdateHarbors(HarborPeriod period)
    {
        if (DisplayedPeriod != period)
        {
            SelectDistrictPeriod(period);
            var styled = _harborMeshes.TryGetValue(period, out var port);
            for (int c = 0; c < CityMiniatureLayout.ChunkCount; c++)
            {
                var layer = _batches[c, Harbor];
                layer.Multimesh.Mesh = styled ? port : _meshes[Harbor];
                layer.MaterialOverride = styled ? _harborMaterial : _material;
            }
            _closePorts.Multimesh.VisibleInstanceCount = 0;
            _closePorts.Multimesh.Mesh = styled ? _closeHarbors.GetValueOrDefault(period) : null;
            DisplayedPeriod = period;
            _cargoDirty = true;
        }
        if (!_cargoDirty) return;
        _cargoDirty = false;
        _closePorts.Multimesh.VisibleInstanceCount = 0;
        _nearby.Clear();
        _refreshClose = true;
        foreach (var (province, chunk, slot, _) in _activeBatch.Ports)
        {
            float load = _loads is not null && _loads.TryGetValue(province, out var share) ? share : 0f;
            _batches[chunk, Harbor].Multimesh.SetInstanceCustomData(slot, new Color(load, 0, 0, 0));
        }
    }

    // A single, bounded detail layer. The ordinary chunk stays in place. Only the chosen
    // instances are suppressed there, so distant ports never submit the high-detail mesh.
    private void UpdateClosePorts(in FrameInput input)
    {
        if (_closePorts.Multimesh.Mesh is null || !GodotObject.IsInstanceValid(input.Camera))
        {
            _closePorts.Multimesh.VisibleInstanceCount = 0;
            _cargoDirty = _nearby.Count > 0;
            return;
        }
        bool close = input.FlatMap ? input.FlatZoom < .49f : input.Distance < 5.80f;
        if (!close && _nearby.Count == 0) return;
        var view = _root.GlobalTransform.AffineInverse() * input.Camera.GlobalTransform;
        var viewport = input.Camera.GetViewport().GetVisibleRect().Size;
        if (!_refreshClose && view.IsEqualApprox(_lastView) && viewport == _lastPortViewport &&
            input.Camera.Fov == _lastPortFov && (!input.FlatMap || input.FlatZoom == _lastFlatZoom)) return;
        _lastPortFov = input.Camera.Fov;
        _lastPortViewport = viewport;
        _refreshClose = false;
        _lastView = view;
        _lastFlatZoom = input.FlatZoom;
        foreach (var port in _nearby)
            _batches[port.Chunk, Harbor].Multimesh.SetInstanceCustomData(port.Slot, new Color(port.Load, 0, 0, 0));
        _nearby.Clear();
        var layer = _closePorts.Multimesh;
        if (close)
        {
            var localView = view.AffineInverse();
            float limit = input.FlatMap ? input.FlatZoom : MathF.Tan(input.Camera.Fov * MathF.PI / 360f);
            float aspect = viewport.Y > 0 ? viewport.X / viewport.Y : 1f;
            foreach (var (pid, chunk, slot, minimum) in _activeBatch.Ports)
            {
                var slice = _activeBatch.Chunks[chunk];
                var transform = (input.FlatMap ? slice.FlatTransforms : slice.GlobeTransforms)[Harbor][slot];
                if (input.FlatMap) transform.Origin += _chunkNodes[chunk].Position;
                var point = localView * transform.Origin;
                if (point.Z >= 0f || (!input.FlatMap && point.Z < -1.05f)) continue;
                float hh = input.FlatMap ? limit : -point.Z * limit;
                if (Math.Abs(point.X) > hh * aspect + .015f || Math.Abs(point.Y) > hh + .015f) continue;
                float load = _loads is not null && _loads.TryGetValue(pid, out var share) ? share : 0f;
                _batches[chunk, Harbor].Multimesh.SetInstanceCustomData(slot, new Color(load, 1, 0, 0));
                var i = _nearby.Count;
                float viewHeight = input.FlatMap ? input.FlatZoom : 2f * hh;
                layer.SetInstanceTransform(i, DetailPortTransform(transform, viewHeight, minimum));
                layer.SetInstanceColor(i, slice.Colors[Harbor][slot]);
                layer.SetInstanceCustomData(i, new Color(load, 0, 0, 0));
                _nearby.Add((chunk, slot, load));
                if (_nearby.Count == ClosePortLimit) break;
            }
        }
        layer.VisibleInstanceCount = _nearby.Count;
    }

    // Ease the apparent quay width once a model unit spans 2.8% of the screen
    // height. Scale every axis together and leave the fitted centre in place.
    private static Transform3D DetailPortTransform(Transform3D transform, float viewHeight, float minimum)
    {
        if (minimum >= 1f || viewHeight <= 0f) return transform;
        const float start = .028f, shoulder = .0145f;
        float fraction = transform.Basis.X.Length() * HarborShore.ModelScale / viewHeight;
        if (fraction <= start) return transform;
        float excess = fraction - start;
        float target = start + shoulder * excess / (shoulder + excess);
        float scale = MathF.Max(minimum, target / fraction);
        transform.Basis = transform.Basis.Scaled(Vector3.One * scale);
        return transform;
    }

    private void ApplyProjectionTransforms(PreparedBatch batch, bool flatMap)
    {
        ResetCloseDistricts();
        _refreshBlocks = true;
        _cargoDirty = true;
        // A world-sized override on every batch bypassed the renderer's frustum
        // culling. Build one local bound per layer on projection/upload only.
        // Include all periods and the origin so even a shrinking mesh stays inside.
        Span<Aabb> hulls = stackalloc Aabb[KindCount];
        for (int k = 0; k < KindCount; k++)
            hulls[k] = _meshes[k].GetAabb().Expand(Vector3.Zero);
        foreach (var (key, mesh) in _districts)
            if (!key.Detail) hulls[(int)key.Kind] = hulls[(int)key.Kind].Merge(mesh.GetAabb());
        foreach (var mesh in _harborMeshes.Values)
            hulls[Harbor] = hulls[Harbor].Merge(mesh.GetAabb());
        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
        {
            var slice = batch.Chunks[c];
            _chunkNodes[c].Position = Vector3.Zero;
            for (var k = 0; k < KindCount; k++)
            {
                var transforms = flatMap ? slice.FlatTransforms[k] : slice.GlobeTransforms[k];
                var colors = slice.Colors[k];
                var mm = _batches[c, k].Multimesh;
                mm.InstanceCount = transforms.Length;
                mm.VisibleInstanceCount = transforms.Length;
                if (transforms.Length == 0) continue;
                var bounds = transforms[0] * hulls[k];
                for (var i = 0; i < transforms.Length; i++)
                {
                    if (i > 0) bounds = bounds.Merge(transforms[i] * hulls[k]);
                    mm.SetInstanceTransform(i, transforms[i]);
                    mm.SetInstanceColor(i, colors[i]);
                    mm.SetInstanceCustomData(i, default);
                }
                _batches[c, k].CustomAabb = bounds.Grow(.002f);
            }
        }
    }

    // Unshaded quays have no reflected daylight. Lift asphalt and steel toward
    // weathered stone and soften signal paint on both levels of detail. Alpha
    // encodes the cargo threshold and must pass through unchanged.
    private static Color HarborPaint(Color paint)
    {
        float grey = .30f * paint.R + .59f * paint.G + .11f * paint.B;
        float light = .29f + .18f * grey;
        return new Color(light + .50f * paint.R, light + .50f * paint.G, light + .48f * paint.B, paint.A);
    }

    private static ArrayMesh BuildGodotMesh(CityMiniatureLayout.ObjMeshData data, bool harbor = false)
    {
        var mesh = new ArrayMesh();
        if (data.TriangleCount <= 0) return mesh;
        var vertCount = data.Positions.Length / 3;
        var verts = new Vector3[vertCount];
        var norms = new Vector3[vertCount];
        var cols = new Color[vertCount];
        for (var i = 0; i < vertCount; i++)
        {
            var p3 = i * 3;
            var c4 = i * 4;
            verts[i] = new Vector3(data.Positions[p3], data.Positions[p3 + 1], data.Positions[p3 + 2]);
            norms[i] = new Vector3(data.Normals[p3], data.Normals[p3 + 1], data.Normals[p3 + 2]);
            var color = new Color(data.ColorsRgba[c4], data.ColorsRgba[c4 + 1], data.ColorsRgba[c4 + 2], data.ColorsRgba[c4 + 3]);
            cols[i] = harbor ? HarborPaint(color) : color;
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = norms;
        arrays[(int)Mesh.ArrayType.Color] = cols;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void UpdateShaderUniforms(float visibility, bool flatMap, Vector3 sunDir)
    {
        if (_material is null) return;
        var fresh = !ReferenceEquals(_sentMaterial, _material);
        _sentMaterial = _material;
        if (fresh || visibility != _sentZoomScale)
        {
            _sentZoomScale = visibility;
            _material.SetShaderParameter(ZoomScaleParam, visibility);
            _harborMaterial.SetShaderParameter(ZoomScaleParam, visibility);
            _districtMaterial.SetShaderParameter(ZoomScaleParam, visibility);
        }
        if (fresh || flatMap != _sentFlat)
        {
            _sentFlat = flatMap;
            _material.SetShaderParameter(FlatMapParam, flatMap ? 1f : 0f);
        }
        if (fresh || sunDir != _sentSunDir)
        {
            _sentSunDir = sunDir;
            _material.SetShaderParameter(SunDirectionParam, sunDir);
        }
    }

    private void CullChunks(in FrameInput input)
    {
        _root.Visible = true;
        var total = 0;
        var camDir = input.Camera is not null && GodotObject.IsInstanceValid(input.Camera)
            ? input.Camera.GlobalPosition.Normalized()
            : Vector3.Back;

        for (var c = 0; c < CityMiniatureLayout.ChunkCount; c++)
        {
            var slice = _activeBatch.Chunks[c];
            if (slice.Placements.Length == 0)
            {
                _chunkNodes[c].Visible = false;
                continue;
            }

            bool visible;
            if (input.FlatMap)
            {
                var baseX = slice.CenterLon / 360f * FlatMapWidth;
                var shift = 0f;
                if (baseX - input.FlatX > FlatMapWidth * 0.5f) shift = -FlatMapWidth;
                else if (baseX - input.FlatX < -FlatMapWidth * 0.5f) shift = FlatMapWidth;
                _chunkNodes[c].Position = new Vector3(shift, 0f, 0f);
                var dx = MathF.Abs(baseX + shift - input.FlatX);
                visible = dx <= input.FlatZoom * 2.6f + 3.2f;
            }
            else
            {
                _chunkNodes[c].Position = Vector3.Zero;
                // Chunk spans 45 deg lon x 45 deg lat (~0.55 rad radius); dot > -0.32 keeps whole horizon chunk.
                visible = slice.GlobeCenterNormal.Dot(camDir) > -0.32f;
            }

            _chunkNodes[c].Visible = visible;
            if (visible) total += slice.Placements.Length;
        }
        VisibleInstanceCount = total;
    }

    private static Vector3 SpherePoint(float latitude, float longitude, float radius)
    {
        var lat = Mathf.DegToRad(latitude);
        var lon = Mathf.DegToRad(longitude + 180f);
        var h = Mathf.Cos(lat);
        return new Vector3(h * Mathf.Sin(lon), Mathf.Sin(lat), h * Mathf.Cos(lon)) * radius;
    }

    // A color per face, static lighting at map scale. Collapse each empty cargo block
    // to a point. The trade planner only writes instance data on publication, never every frame.
    private const string HarborShaderCode = @"shader_type spatial;
render_mode unshaded, cull_back, depth_draw_opaque;
uniform float zoom_scale = 1.0;
varying vec3 paint;
void vertex() {
    float occupied = step(COLOR.a, INSTANCE_CUSTOM.x + 0.001) * (1.0 - INSTANCE_CUSTOM.y);
    float fade = clamp(zoom_scale, 0.0, 1.0);
    VERTEX *= vec3(sqrt(fade), sqrt(fade), fade) * occupied * 0.57;
    float light = max(dot(NORMAL, normalize(vec3(-0.45, -0.5, 0.78))), 0.0);
    paint = COLOR.rgb * (0.32 + light * 0.63) * mix(0.70, 1.0, smoothstep(0.0, 0.24, VERTEX.z));
}
void fragment() {
    ALBEDO = paint;
}";

    private const string MiniatureShaderCode = @"shader_type spatial;
render_mode cull_back, depth_draw_opaque;
uniform float zoom_scale = 1.0;
uniform float flat_map = 0.0;
uniform vec3 sun_direction = vec3(0.35, 0.55, 0.75);
varying float window_mask;
void vertex() {
    float xy_fade = sqrt(clamp(zoom_scale, 0.0, 1.0));
    VERTEX.xy *= xy_fade;
    VERTEX.z *= clamp(zoom_scale, 0.0, 1.0);
    window_mask = COLOR.a;
}
void fragment() {
    // The map's ink, not white card (23 November 2026, round 2): seen from above at the tactical
    // zoom, light stone (0.87) and terracotta made Seoul and Pyongyang white squares with pink
    // corners, the brightest things on the map. Every material is now a shade of the same warm
    // ink, light stone the palest of it; windows are darker still and no longer glow at night.
    float is_window = clamp(window_mask, 0.0, 1.0);
    float shade = clamp(dot(COLOR.rgb, vec3(0.3333)), 0.0, 1.0);
    vec3 stone = mix(vec3(0.045, 0.042, 0.038), vec3(0.15, 0.14, 0.125), shade);
    ALBEDO = mix(stone, vec3(0.035, 0.035, 0.04), is_window * 0.72);
    ROUGHNESS = 0.90;
    METALLIC = 0.0;
    SPECULAR = 0.10;
}";
}
