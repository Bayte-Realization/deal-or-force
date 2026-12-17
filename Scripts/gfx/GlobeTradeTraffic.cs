using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Presentation;

namespace DealOrForce;

/// <summary>
/// The world's trade, moving: ships on the sea lanes between the busiest partners, lorries on
/// the roads between neighbours.
///
/// The three dozen largest trading pairs of the world each run a few small ships or lorries -
/// more for the larger trade - along the way the trade actually goes: by sea from one country's
/// main port to the other's, along the lanes a fleet would sail, or by road where two countries
/// share a border, from capital to capital over their own provinces. Every lane is checked
/// before it is drawn - a sea lane that touches land, or a road that runs over water, is not
/// drawn at all - and rounded into a curve only where the curve stays where the lane is.
///
/// The lanes are a faint dashed line that runs slowly in the direction of the trade, drawn only
/// where the player asked about trade: in the Economy map mode, or for the country picked on
/// the map. Drawn everywhere, eighteen lanes of parallel dashes over every sea read as rain,
/// not as trade (23 November 2026). The ships stay in every mode: they are the trade. The
/// vehicles are the models in game/gfx/models/trade (made in Blender; a mod adds a ship or a
/// lorry by adding a file there), lit like the ground, a few pixels long at any distance. They
/// stop when the clock does. The routes are drawn up again once a month, a few a frame.
/// "map_trade_traffic" switches the whole layer off.
/// </summary>
public sealed partial class GlobePresentation
{
    private const int TradeRouteLimit = 36;
    private const int TradeMoversPerRoute = 24;
    private const float ShipDegreesPerSecond = 0.8f;
    private const float LorryDegreesPerSecond = 0.4f;
    /// <summary>How long a model is drawn on the globe at the reference distance, in globe units: a few pixels.</summary>
    private const float ShipDisplayLength = 0.03f;
    private const float LorryDisplayLength = 0.013f;
    private const float LaneHalfWidth = 0.0022f;
    /// <summary>
    /// The lines of the busiest lanes of the world in the Economy mode: eight, not eighteen. A
    /// dozen dashed lanes sharing the Sea of Japan read as rain (23 November 2026, round 2).
    /// </summary>
    private const int TradeLinesDrawn = 8;
    /// <summary>How long a frame may spend planning trade lanes before the rest wait for the next one.</summary>
    private const double TradePlanBudgetMs = 2.0;

    private sealed class TradeLane
    {
        public int A, B;
        public bool Sea;
        public int OriginPort, DestinationPort;
        public int Movers;
        /// <summary>This pair's trade against the world's largest pair, 0..1: the line's weight.</summary>
        public float Share;
        public readonly List<Vector2> Points = new(); // (latitude, longitude), half a degree or less apart
        public readonly List<float> Along = new();     // cumulative length in degrees
        public float Length;
    }

    private sealed class TradeModel
    {
        public string Name = "";
        public bool Ship;
        public string Period;
        public bool Active;
        public float DisplayScale;
        public int Weight = 1;
        public float LengthMetres = 1f;
        public MultiMeshInstance3D Layer;
        /// <summary>A glTF model brings its own materials; an inline one is painted by its vertex colours.</summary>
        public bool OwnMaterials;
    }

    private bool _tradeTrafficShown = true;
    private Node3D _tradeRoot;
    private readonly List<TradeModel> _tradeModels = new();
    private readonly List<TradeLane> _tradeLanes = new();
    private readonly List<TradeLane> _tradeLanesNext = new();
    private readonly Queue<(int A, int B, float Value)> _tradeLanePending = new();
    private readonly Dictionary<int, (int Province, float Latitude, float Longitude)> _tradePorts = new();
    private readonly Dictionary<int, int> _tradeCapitalProvinces = new();
    private readonly List<float> _tradeWaypoints = new();
    private int _tradeLanesMonth = int.MinValue;
    private float _tradeLanesTop = 1f;
    private double _tradeClock;
    private MeshInstance3D _tradeLaneLines;
    private ArrayMesh _tradeLaneMesh;
    private readonly List<Vector3> _tradeDrawPoints = new();
    private readonly List<Vector3> _tradeLaneVerts = new();
    private readonly List<Vector2> _tradeLaneUvs = new();
    private readonly List<Color> _tradeLaneColors = new();
    private readonly List<int> _tradeLaneIndices = new();
    private readonly Godot.Collections.Array _tradeLaneArrays = new();
    private ShaderMaterial _tradeLaneMaterial;
    private int _tradeLaneFingerprint = int.MinValue;
    /// <summary>The country picked on the map: its own lanes are drawn in every map mode. -1 when none.</summary>
    private int _tradeFocusNationId = -1;

    /// <summary>
    /// Whether any lane line is drawn: the layer is on and the player is looking at trade - the
    /// Economy map mode, or a picked country. The default political map shows the ships only.
    /// </summary>
    private bool TradeLaneLinesWanted =>
        Simulation.WorldLayers.On("trade_lanes") &&
        (_mapMode == StrategicMapMode.Economy || _tradeFocusNationId >= 0);

    /// <summary>The country whose own lanes are drawn outside the Economy mode; -1 for none.</summary>
    internal void SetTradeFocusNation(int nationId)
    {
        if (_tradeFocusNationId == nationId) return;
        _tradeFocusNationId = nationId;
        _tradeLaneFingerprint = int.MinValue;
    }

    private const string TradeLaneShader = @"
shader_type spatial;
render_mode unshaded, blend_mix, cull_disabled, depth_draw_never, shadows_disabled;
uniform float quality_tier = 0.0;
void fragment() {
    // One solid, thin, faint line: no dashes marching along it (parallel dashes over a sea read
    // as rain), no shimmer, no bright head. The weight of the trade is the line's width and alpha.
    float across = 1.0 - abs(UV.y * 2.0 - 1.0);
    float aa = max(fwidth(across), 0.001);
    float core = smoothstep(0.0, aa * 1.5, across);
    ALBEDO = COLOR.rgb;
    ALPHA = COLOR.a * core;
}";

    private HarborPeriod? _trafficPeriod;
    private readonly Dictionary<int, float> _harborLoads = new();
    private int _shipModelWeightTotal;
    private int _lorryModelWeightTotal;
    private float _tradeQualityTier;

    private void ApplyTradeQualityTier(float tier)
    {
        _tradeQualityTier = tier;
        _tradeLaneMaterial?.SetShaderParameter("quality_tier", tier);
    }

    private void RefreshTradeModelWeightTotals(HarborPeriod period)
    {
        _shipModelWeightTotal = 0;
        _lorryModelWeightTotal = 0;
        for (var i = 0; i < _tradeModels.Count; i++)
        {
            var model = _tradeModels[i];
            model.Active = HarborArchitecture.Matches(model.Period, period);
            if (!model.Active)
            {
                model.Layer.Multimesh.VisibleInstanceCount = 0;
                continue;
            }
            if (_tradeModels[i].Ship) _shipModelWeightTotal += _tradeModels[i].Weight;
            else _lorryModelWeightTotal += _tradeModels[i].Weight;
        }
    }

    /// <summary>The trade moving on the map, or not.</summary>
    public bool TradeTrafficShown
    {
        get => _tradeTrafficShown;
        set
        {
            _tradeTrafficShown = value;
            if (_tradeRoot is not null && IsInstanceValid(_tradeRoot)) _tradeRoot.Visible = value;
        }
    }

    private void CreateTradeTraffic(Node3D world)
    {
        _tradeRoot = new Node3D { Name = "TradeTraffic", Visible = _tradeTrafficShown };
        world.AddChild(_tradeRoot);
        var material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.82f };
        foreach (var model in LoadTradeModels())
        {
            if (!model.OwnMaterials) model.Layer.MaterialOverride = material;
            _tradeRoot.AddChild(model.Layer);
            _tradeModels.Add(model);
        }
        _trafficPeriod = null;
        _tradeLaneMesh = new ArrayMesh();
        _tradeLaneArrays.Resize((int)Mesh.ArrayType.Max);
        _tradeLaneMaterial = new ShaderMaterial { Shader = new Shader { Code = TradeLaneShader } };
        _tradeQualityTier = CurrentShaderQualityTier();
        _tradeLaneMaterial.SetShaderParameter("quality_tier", _tradeQualityTier);
        _tradeLaneLines = new MeshInstance3D
        {
            Name = "TradeLanes", Mesh = _tradeLaneMesh, MaterialOverride = _tradeLaneMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _tradeRoot.AddChild(_tradeLaneLines);
    }

    /// <summary>
    /// Every model in game/gfx/models/trade, in metres: a JSON file carrying its own positions,
    /// normals and colours (what the Blender script in models/source writes), or a JSON file whose
    /// "mesh" names a .glb or .gltf beside it - any glTF a modeller exports, with its materials.
    /// See game/gfx/models/README.md.
    /// </summary>
    private static IEnumerable<TradeModel> LoadTradeModels()
    {
        foreach (var file in Simulation.GameDataLoader.DataFiles("gfx", "models", "trade"))
        {
            JsonDocument document;
            try { document = JsonDocument.Parse(Simulation.StructuredData.ReadJson(file), Simulation.GameDataLoader.ForgivingJson); }
            catch (Exception error) { GD.PushWarning($"[dof] trade model {file} ignored: {error.Message}"); continue; }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                Mesh mesh;
                var own = false;
                if (root.TryGetProperty("mesh", out var linked) && linked.ValueKind == JsonValueKind.String)
                {
                    mesh = LoadGltfMesh(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file) ?? "", linked.GetString() ?? ""));
                    own = true;
                }
                else mesh = InlineMesh(root);
                if (mesh is null) continue;
                var role = root.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : "ship";
                var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : "trade";
                var length = root.TryGetProperty("length_m", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetSingle() : 1f;
                var weight = root.TryGetProperty("weight", out var w) && w.ValueKind == JsonValueKind.Number ? Math.Clamp(w.GetInt32(), 1, 100) : 1;
                var period = root.TryGetProperty("period", out var era) && era.ValueKind == JsonValueKind.String ? era.GetString() : "";
                // Keep the relative size of the modern fleet. Smaller historic models use
                // the same visual scale as the other symbols on a strategic map.
                var visualLength = period switch { "sail" => 210f, "steam" => 240f, "wagon" => 14f, _ => 0f };
                yield return new TradeModel
                {
                    Period = period,
                    DisplayScale = visualLength > 0f && length > 0f ? Math.Clamp(visualLength / length, 0.1f, 10f) : 1f,
                    Name = name, Ship = !string.Equals(role, "lorry", StringComparison.OrdinalIgnoreCase), Weight = weight,
                    LengthMetres = MathF.Max(1f, length), OwnMaterials = own,
                    Layer = new MultiMeshInstance3D
                    {
                        Name = "Trade_" + name,
                        CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f)),
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        Multimesh = new MultiMesh
                        {
                            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh,
                            InstanceCount = TradeRouteLimit * TradeMoversPerRoute, VisibleInstanceCount = 0
                        }
                    }
                };
            }
        }
    }

    /// <summary>A mesh written out inline: positions, normals and colours per vertex, and triangles.</summary>
    private sealed record TradeGeometry(Vector3[] Points, Vector3[] Normals, Color[] Colors, int[] Indices);

    private static TradeGeometry ParseTradeGeometry(JsonElement root)
    {
        float[] Floats(string key) => root.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Select(v => v.GetSingle()).ToArray() : Array.Empty<float>();
        var positions = Floats("positions");
        var normals = Floats("normals");
        var colours = Floats("colors");
        var indices = root.TryGetProperty("indices", out var ie) && ie.ValueKind == JsonValueKind.Array
            ? ie.EnumerateArray().Select(v => v.GetInt32()).ToArray() : Array.Empty<int>();
        var count = positions.Length / 3;
        if (count == 0 || positions.Length % 3 != 0 || normals.Length != positions.Length ||
            colours.Length != positions.Length || indices.Length < 3 || indices.Length % 3 != 0 ||
            indices.Any(i => i < 0 || i >= count) || positions.Any(v => !float.IsFinite(v)) ||
            normals.Any(v => !float.IsFinite(v)) || colours.Any(v => !float.IsFinite(v))) return null;
        var vertices = new Vector3[count];
        var normalArray = new Vector3[count];
        var colourArray = new Color[count];
        for (var i = 0; i < count; i++)
        {
            vertices[i] = new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);
            normalArray[i] = new Vector3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]);
            colourArray[i] = new Color(colours[i * 3], colours[i * 3 + 1], colours[i * 3 + 2]);
        }
        // Godot winds front faces clockwise; the exported triangles are anticlockwise.
        for (var i = 0; i + 2 < indices.Length; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        return new TradeGeometry(vertices, normalArray, colourArray, indices);
    }

    private static Mesh InlineMesh(JsonElement root) => UploadTradeMesh(ParseTradeGeometry(root));

    private static Mesh UploadTradeMesh(TradeGeometry data)
    {
        if (data is null) return null;
        var (vertices, normalArray, colourArray, indices) = data;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normalArray;
        arrays[(int)Mesh.ArrayType.Color] = colourArray;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>The first mesh of a glTF file, with its materials; null when the file will not load.</summary>
    private static Mesh LoadGltfMesh(string path)
    {
        if (!System.IO.File.Exists(path)) { GD.PushWarning($"[dof] trade model mesh {path} not found"); return null; }
        var document = new GltfDocument();
        var state = new GltfState();
        if (document.AppendFromFile(path, state) != Error.Ok) { GD.PushWarning($"[dof] trade model mesh {path} will not load"); return null; }
        var scene = document.GenerateScene(state);
        try { return FirstMesh(scene); }
        finally { scene?.Free(); }
    }

    private static Mesh FirstMesh(Node node)
    {
        if (node is null) return null;
        if (node is MeshInstance3D instance && instance.Mesh is not null) return instance.Mesh;
        foreach (var child in node.GetChildren())
            if (FirstMesh(child) is { } mesh) return mesh;
        return null;
    }

    private int[] _tradeModelCounts = Array.Empty<int>();
    private double _lastTradeDrawnClock = -1.0;
    private float _lastTradeDrawnZoom = -1f;
    private bool _lastTradeDrawnFlat;
    private double _tradeMobileAccum;

    private bool _tradeStill;

    /// <summary>How many ships or lorries a lane shows from a view this far out (<see cref="ViewDistance"/>).</summary>
    internal static int TradeMoversAt(float viewDistance, float qualityTier)
    {
        if (qualityTier > 1.5f || viewDistance > 11.5f) return 0;
        var near = qualityTier > 0.5f ? 10 : TradeMoversPerRoute;
        return viewDistance <= 6.5f ? near : viewDistance <= 9f ? Math.Max(4, near / 2) : Math.Max(3, near / 5);
    }

    /// <summary>
    /// How much larger than in the near view they are drawn, so that a ship stays about as long on the screen: the
    /// globe's surface recedes faster than the distance to its middle, by which they are scaled.
    /// </summary>
    internal static float TradeMoverSizeAt(float viewDistance, bool flat) =>
        flat ? 1.6f : Mathf.Clamp((1f - GlobeRadius / Mathf.Max(GlobeRadius + 0.5f, viewDistance)) / 0.2308f, 1f, 2.4f);

    /// <summary>The lanes themselves, read off the world: called with it held.</summary>
    private void PlanTradeTraffic(bool frozen)
    {
        if (_campaign is null) return;
        _tradeStill = frozen || _campaign.IsPaused;
        if (_tradeRoot is null || !IsInstanceValid(_tradeRoot) || _campaign.ProvinceMap is null || _tradeQualityTier >= 1.5f ||
            !QualityTradeTraffic || !_tradeTrafficShown || !_mapApplied || _tradeModels.Count == 0 || !Simulation.WorldLayers.On("trade_traffic"))
            return;
        PlanTradeLanes();
    }

    private const int CloseVesselLimit = 5;
    private MultiMeshInstance3D _closeSails;
    private string _detailedSailName;
    private Task<(string Name, TradeGeometry Data)> _sailGeometry;
    private bool _sailRequested;
    private bool _lastCloseSails;
    private Transform3D _lastSailView;
    private Vector2 _lastSailViewport;
    private float _lastSailZoom;

    private static (string Name, TradeGeometry Data) ReadCloseSail()
    {
        foreach (var file in Simulation.GameDataLoader.DataFiles("gfx", "models", "trade_detail").Reverse())
        {
            try
            {
                using var doc = JsonDocument.Parse(Simulation.StructuredData.ReadJson(file), Simulation.GameDataLoader.ForgivingJson);
                var obj = doc.RootElement;
                if (obj.GetProperty("period").GetString() != "sail") continue;
                if (obj.TryGetProperty("enabled", out var enabled) && !enabled.GetBoolean()) return default;
                var data = ParseTradeGeometry(obj);
                if (data is not null && data.Indices.Length <= 27000)
                    return (obj.GetProperty("name").GetString(), data);
            }
            catch (Exception e) when (e is System.IO.IOException or JsonException or InvalidOperationException or
                UnauthorizedAccessException or KeyNotFoundException or FormatException or OverflowException)
            {
                GD.PushWarning($"[dof] skipping detailed ship {file}: {e.Message}");
            }
        }
        return default;
    }

    // Only desktop, only on approaching an early merchant lane. Parse off-thread.
    // The small model keeps moving until the high-detail one can replace it.
    private void PrepareCloseSail()
    {
        if (!_sailRequested)
        {
            _sailRequested = true;
            _sailGeometry = Task.Run(ReadCloseSail);
        }
        if (_sailGeometry is not { IsCompleted: true } ready) return;
        _sailGeometry = null;
        if (ready.Exception is { } error)
        {
            GD.PushWarning($"[dof] close sail model: {error.GetBaseException().Message}");
            return;
        }
        if (ready.IsCanceled || ready.Result.Data is null) return;
        _detailedSailName = ready.Result.Name;
        _closeSails = new MultiMeshInstance3D
        {
            Name = "MerchantSailsClose",
            MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = .82f },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f)),
            Multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = UploadTradeMesh(ready.Result.Data),
                InstanceCount = CloseVesselLimit, VisibleInstanceCount = 0
            }
        };
        _tradeRoot.AddChild(_closeSails);
        _lastTradeDrawnZoom = float.NaN;
    }

    private void UpdateTradeTraffic(double delta)
    {
        if (_tradeRoot is null || !IsInstanceValid(_tradeRoot) || _campaign?.ProvinceMap is null) return;
        // On MobileLow (quality_tier >= 2), skip all trade movers & trade lane draw calls for max FPS.
        if (_tradeQualityTier >= 1.5f)
        {
            if (IsInstanceValid(_tradeLaneLines)) _tradeLaneLines.Visible = false;
            foreach (var model in _tradeModels) model.Layer.Multimesh.VisibleInstanceCount = 0;
            if (_closeSails is not null) _closeSails.Multimesh.VisibleInstanceCount = 0;
            _lastTradeDrawnZoom = float.NaN;
            return;
        }
        if (IsInstanceValid(_tradeLaneLines))
            _tradeLaneLines.Visible = TradeLaneLinesWanted;
        if (!QualityTradeTraffic || !_tradeTrafficShown || !_mapApplied || _tradeModels.Count == 0 ||
            !Simulation.WorldLayers.On("trade_traffic"))
        {
            foreach (var model in _tradeModels) model.Layer.Multimesh.VisibleInstanceCount = 0;
            if (_closeSails is not null) _closeSails.Multimesh.VisibleInstanceCount = 0;
            _lastTradeDrawnZoom = float.NaN;
            return;
        }
        // On MobileMedium (quality_tier == 1), halve per-frame trade animation update cadence.
        if (_tradeQualityTier >= 0.5f && delta > 0.0)
        {
            _tradeMobileAccum += delta;
            if (_tradeMobileAccum < 0.033) return;
            delta = _tradeMobileAccum;
            _tradeMobileAccum = 0.0;
        }
        // The ships sail by the clock on the wall, every frame the map is drawn; which lanes there are is the world's
        // business and is planned under its lock (PlanTradeTraffic). Both were done there, so at the top speed, when
        // the world is read a few times a second, every ship on the map moved a few times a second.
        if (!_tradeStill) _tradeClock += delta;

        // Further out there are fewer of them and each is drawn larger: at its near size a ship in the regional view was
        // a pale scratch, and hidden from there the map had no trade on it at any distance it is played at (the owner
        // asked where the lorries had gone, 1 December 2026). Over a whole continent and further there are none.
        var zoom = _flatMap ? Mathf.Clamp(_flatZoom / 1.6f, 0.45f, 2f) : Mathf.Clamp(_distance / 9f, 0.45f, 2f);
        var moverCapPerRoute = TradeMoversAt(ViewDistance, _tradeQualityTier);
        var laneZoom = zoom;
        zoom *= TradeMoverSizeAt(ViewDistance, _flatMap);

        var period = HarborArchitecture.Period(_campaign.HistoricalEra?.Id, _campaign.Date.Year);
        if (_trafficPeriod != period)
        {
            RefreshTradeModelWeightTotals(period);
            _trafficPeriod = period;
            _lastTradeDrawnZoom = float.NaN;
        }
        bool detailed = period == HarborPeriod.Sail && _tradeQualityTier < .5f &&
            (_flatMap ? _flatZoom < .49f : _distance < 5.80f) && Platform.PlatformProfile.Current?.IsMobile != true;
        if (detailed != _lastCloseSails) _lastTradeDrawnZoom = float.NaN;
        _lastCloseSails = detailed;
        if (detailed && IsInstanceValid(_camera))
        {
            PrepareCloseSail();
            // The coarse lane scale saturates near the surface. The actual frustum
            // still changes on a paused pan, zoom or resize.
            var view = _tradeRoot.GlobalTransform.AffineInverse() * _camera.GlobalTransform;
            var size = _camera.GetViewport().GetVisibleRect().Size;
            var projection = _flatMap ? _flatZoom : _camera.Fov;
            if (!_lastSailView.IsEqualApprox(view) || _lastSailViewport != size || _lastSailZoom != projection)
                _lastTradeDrawnZoom = float.NaN;
            _lastSailView = view;
            _lastSailViewport = size;
            _lastSailZoom = projection;
        }
        var localCamNormal = !_flatMap && IsInstanceValid(_camera)
            ? (_tradeRoot.GlobalTransform.Basis.Inverse() * _camera.GlobalPosition.Normalized()).Normalized()
            : Vector3.Back;
        var camStable = _flatMap || localCamNormal.Dot(_lastTradeCamNormal) > 0.995f;
        if (Math.Abs(_tradeClock - _lastTradeDrawnClock) < 0.0001 &&
            MathF.Abs(zoom - _lastTradeDrawnZoom) < 0.002f &&
            _flatMap == _lastTradeDrawnFlat &&
            camStable &&
            moverCapPerRoute > 0)
        {
            DrawTradeLanes(laneZoom);
            return;
        }
        _lastTradeDrawnClock = _tradeClock;
        _lastTradeDrawnZoom = zoom;
        _lastTradeDrawnFlat = _flatMap;
        _lastTradeCamNormal = localCamNormal;

        if (_tradeModelCounts.Length < _tradeModels.Count)
            _tradeModelCounts = new int[_tradeModels.Count];
        else
            Array.Clear(_tradeModelCounts, 0, _tradeModels.Count);
        var counts = _tradeModelCounts;
        int closeCount = 0;
        if (moverCapPerRoute > 0)
        {
            var flatHalfSpan = _flatMap && IsInstanceValid(_camera) && Size.Y > 1f
                ? _flatZoom * (Size.X / Size.Y) + 1.5f
                : FlatMapWidth * 0.6f;
            for (var li = 0; li < _tradeLanes.Count; li++)
            {
                var lane = _tradeLanes[li];
                if (lane.Length <= 0.01f) continue;
                if (!_flatMap)
                {
                    if (!TradeLaneNearFrontHemisphere(lane, localCamNormal)) continue;
                }
                else if (!TradeLaneNearFlatView(lane, _flatX, flatHalfSpan))
                {
                    continue;
                }
                var speed = lane.Sea ? ShipDegreesPerSecond : LorryDegreesPerSecond;
                var moverCount = Math.Min(lane.Movers, moverCapPerRoute);
                for (var mover = 0; mover < moverCount; mover++)
                {
                    var pick = PickModel(lane, mover);
                    if (pick < 0) continue;
                    var model = _tradeModels[pick];
                    var layer = model.Layer.Multimesh;
                    if (counts[pick] >= layer.InstanceCount) continue;
                    // Half go one way, half the other, spread along the lane.
                    var travelled = (float)((_tradeClock * speed + lane.Length * (mover + 0.5f) / moverCount) % lane.Length);
                    var outward = mover % 2 == 0;
                    var at = outward ? travelled : lane.Length - travelled;
                    var (position, heading) = OnLane(lane, at, outward);
                    if (!GlobeLineSanity.IsValidEmittedVertex(ToNum(position), _flatMap, _flatX)) continue;
                    var up = _flatMap ? Vector3.Back : position.Normalized();
                    if (!GlobeLineSanity.TrySafeNormalize(ToNum(heading - up * heading.Dot(up)), out var forwardNum) &&
                        !GlobeLineSanity.TrySafeCrossAxis(ToNum(up), out forwardNum))
                        continue;
                    var forward = ToGd(forwardNum);
                    if (!GlobeLineSanity.TrySafeNormalize(ToNum(forward.Cross(up)), out var sideNum)) continue;
                    var side = ToGd(sideNum);
                    // One scale for every ship and one for every lorry: a tanker stays shorter than a box ship.
                    var scale = TradeMeshScale(model, zoom * model.DisplayScale);
                    var transform = new Transform3D(new Basis(forward, up, side).Scaled(Vector3.One * scale), position);
                    if (detailed && _closeSails is not null && IsInstanceValid(_camera) && model.Ship && model.Name == _detailedSailName &&
                        closeCount < CloseVesselLimit && _camera.IsPositionInFrustum(_tradeRoot.ToGlobal(position)))
                        _closeSails.Multimesh.SetInstanceTransform(closeCount++, transform);
                    else
                        layer.SetInstanceTransform(counts[pick]++, transform);
                }
            }
        }
        if (_closeSails is not null) _closeSails.Multimesh.VisibleInstanceCount = closeCount;
        for (var i = 0; i < _tradeModels.Count; i++) _tradeModels[i].Layer.Multimesh.VisibleInstanceCount = counts[i];
        DrawTradeLanes(laneZoom);
    }

    /// <summary>Which model this mover is: a ship for a sea lane, a lorry for a road, by weight, fixed per mover.</summary>
    private int PickModel(TradeLane lane, int mover)
    {
        var total = lane.Sea ? _shipModelWeightTotal : _lorryModelWeightTotal;
        if (total == 0) return -1;
        var roll = (int)((uint)HashCode.Combine(lane.A, lane.B, mover) % (uint)total);
        for (var i = 0; i < _tradeModels.Count; i++)
        {
            if (!_tradeModels[i].Active || _tradeModels[i].Ship != lane.Sea) continue;
            roll -= _tradeModels[i].Weight;
            if (roll < 0) return i;
        }
        return -1;
    }

    private static float TradeMeshScale(TradeModel model, float zoom) =>
        GlobeLineSanity.SafeClamp((model.Ship ? ShipDisplayLength / 300f : LorryDisplayLength / 16f) * zoom, 1e-5f, 0.05f, ShipDisplayLength / 300f);

    private Vector3 _lastTradeCamNormal;

    private static bool TradeLaneNearFlatView(TradeLane lane, float flatX, float halfSpan)
    {
        var n = lane.Points.Count;
        if (n == 0) return false;
        for (var k = 0; k <= 4; k++)
        {
            var pt = lane.Points[(n - 1) * k / 4];
            var baseX = pt.Y / 360f * FlatMapWidth;
            var nearX = DateLineSeam.NearestCopy(baseX, flatX, FlatMapWidth);
            if (MathF.Abs(nearX - flatX) <= halfSpan) return true;
            if (n == 1) break;
        }
        return false;
    }

    private static bool TradeLaneNearFrontHemisphere(TradeLane lane, Vector3 camNormal)
    {
        var n = lane.Points.Count;
        if (n == 0) return false;
        if (n == 1)
        {
            var p = lane.Points[0];
            return SurfacePoint(p.X, p.Y, 1f).Dot(camNormal) >= -0.15f;
        }
        // Check 5 evenly spaced points along the arc so long trans-oceanic routes
        // whose middle crosses the front hemisphere are never skipped.
        for (var k = 0; k <= 4; k++)
        {
            var pt = lane.Points[(n - 1) * k / 4];
            if (SurfacePoint(pt.X, pt.Y, 1f).Dot(camNormal) >= -0.15f)
                return true;
        }
        return false;
    }

    /// <summary>Where on its lane a mover is, and which way it is facing, in the scene.</summary>
    private (Vector3 Position, Vector3 Heading) OnLane(TradeLane lane, float at, bool outward)
    {
        if (lane.Points.Count < 2 || lane.Along.Count < 2 || !float.IsFinite(at))
            return (Vector3.Zero, Vector3.Right);
        var index = lane.Along.BinarySearch(at);
        if (index < 0) index = ~index;
        index = Math.Clamp(index, 1, lane.Points.Count - 1);
        var from = lane.Points[index - 1];
        var to = lane.Points[index];
        if (!GlobeLineSanity.IsValidGeo(from.X, from.Y) || !GlobeLineSanity.IsValidGeo(to.X, to.Y))
            return (Vector3.Zero, Vector3.Right);
        var span = MathF.Max(0.0001f, GlobeLineSanity.FiniteOr(lane.Along[index] - lane.Along[index - 1], 1f));
        var t = Math.Clamp((at - GlobeLineSanity.FiniteOr(lane.Along[index - 1], 0f)) / span, 0f, 1f);
        var latitude = from.X + (to.X - from.X) * t;
        var longitude = from.Y + WrapDegrees(to.Y - from.Y) * t;
        var radius = GlobeRadius * 1.0016f;
        var here = _flatMap ? LocalFlatPoint(latitude, longitude, FlatMarkerZ) : LocalSurfacePoint(latitude, longitude, radius);
        var ahead = _flatMap ? LocalFlatPoint(to.X, from.Y + WrapDegrees(to.Y - from.Y), FlatMarkerZ) : LocalSurfacePoint(to.X, to.Y, radius);
        var behind = _flatMap ? LocalFlatPoint(from.X, from.Y, FlatMarkerZ) : LocalSurfacePoint(from.X, from.Y, radius);
        return (here, outward ? ahead - behind : behind - ahead);
    }

    /// <summary>
    /// The lanes, each one thin solid line as heavy as its trade: in the Economy mode the busiest
    /// of the world, otherwise only the picked country's own.
    /// </summary>
    private void DrawTradeLanes(float zoom)
    {
        zoom = GlobeLineSanity.SafeClamp(zoom, 0.05f, 8f, 1f);
        var economy = _mapMode == StrategicMapMode.Economy;
        var focus = economy ? -1 : _tradeFocusNationId;
        var fingerprint = HashCode.Combine(_tradeLanes.Count, _tradeLanesMonth, _flatMap, _flatMap ? (int)MathF.Floor(_flatX) : 0, (int)(zoom * 6f), economy, focus);
        if (fingerprint == _tradeLaneFingerprint) return;
        _tradeLaneFingerprint = fingerprint;
        _tradeLaneMesh.ClearSurfaces();
        if (!economy && focus < 0) return;
        // The lines of the busiest lanes only, batched into one indexed Triangles surface
        // so all trade arcs render in a single draw call instead of dozens of TriangleStrip passes.
        _tradeLaneVerts.Clear();
        _tradeLaneUvs.Clear();
        _tradeLaneColors.Clear();
        _tradeLaneIndices.Clear();
        var drawn = 0;
        var maxSegLen = _flatMap ? GlobeLineSanity.MaxFlatSegmentLength : GlobeLineSanity.MaxGlobeSegmentLength;
        for (var li = 0; li < _tradeLanes.Count && drawn < TradeLinesDrawn; li++)
        {
            var lane = _tradeLanes[li];
            if (!economy && lane.A != focus && lane.B != focus) continue;
            drawn++;
            var weight = GlobeLineSanity.SafeClamp(lane.Share, 0f, 1f, 0f);
            var halfWidth = LaneHalfWidth * zoom * (0.50f + 0.40f * weight);
            if (!float.IsFinite(halfWidth) || halfWidth <= 1e-6f) continue;
            var alpha = 0.16f + 0.24f * weight;
            var colour = lane.Sea ? Ui.Colour("text.accent", alpha) : Ui.Colour("production.focus", alpha);
            _tradeDrawPoints.Clear();
            var validPoints = true;
            for (var i = 0; i < lane.Points.Count; i++)
            {
                var point = lane.Points[i];
                if (!GlobeLineSanity.IsValidGeo(point.X, point.Y)) { validPoints = false; break; }
                var worldPt = _flatMap
                    ? LocalFlatPoint(point.X, point.Y, FlatLineZ)
                    : LocalSurfacePoint(point.X, point.Y, GlobeRadius * 1.0013f);
                if (!GlobeLineSanity.IsValidEmittedVertex(ToNum(worldPt), _flatMap, _flatX)) { validPoints = false; break; }
                _tradeDrawPoints.Add(worldPt);
            }
            if (!validPoints || _tradeDrawPoints.Count < 2) continue;
            // A lane across the date line breaks at the sheet edge. One point on a
            // side cannot open a ribbon, so it is skipped.
            CollectValidLineRuns(_tradeDrawPoints, maxSegLen, _dateLineRuns);
            foreach (var run in _dateLineRuns)
            {
                var prevPair = -1;
                var endIndex = run.Start + run.Count - 1;
                for (var i = run.Start; i <= endIndex; i++)
                {
                    var here = _tradeDrawPoints[i];
                    var before = _tradeDrawPoints[Math.Max(run.Start, i - 1)];
                    var ahead = _tradeDrawPoints[Math.Min(endIndex, i + 1)];
                    if (!GlobeLineSanity.TrySafeRibbonFrame(ToNum(here), ToNum(before), ToNum(ahead),
                            _flatMap, flatPositiveZNormal: true, out _, out _, out var sideAxis))
                    {
                        prevPair = -1;
                        continue;
                    }
                    var side = ToGd(sideAxis) * halfWidth;
                    var left = here + side;
                    var right = here - side;
                    if (!GlobeLineSanity.IsValidEmittedEdge(ToNum(left), ToNum(right), _flatMap, _flatX))
                    {
                        prevPair = -1;
                        continue;
                    }
                    if (prevPair >= 0 &&
                        (!GlobeLineSanity.IsValidEmittedEdge(ToNum(_tradeLaneVerts[prevPair]), ToNum(left), _flatMap, _flatX) ||
                         !GlobeLineSanity.IsValidEmittedEdge(ToNum(_tradeLaneVerts[prevPair + 1]), ToNum(right), _flatMap, _flatX)))
                    {
                        prevPair = -1;
                    }
                    // The ends fade in and out, so a lane begins at a port rather than at a full stop.
                    var fade = GlobeLineSanity.SafeClamp(MathF.Min(lane.Along[i], lane.Length - lane.Along[i]) / 1.5f, 0f, 1f, 1f);
                    var shade = colour with { A = colour.A * fade };
                    var curr = _tradeLaneVerts.Count;
                    _tradeLaneVerts.Add(left);
                    _tradeLaneUvs.Add(new Vector2(lane.Along[i], 0f));
                    _tradeLaneColors.Add(shade);
                    _tradeLaneVerts.Add(right);
                    _tradeLaneUvs.Add(new Vector2(lane.Along[i], 1f));
                    _tradeLaneColors.Add(shade);
                    if (prevPair >= 0)
                    {
                        _tradeLaneIndices.Add(prevPair);
                        _tradeLaneIndices.Add(prevPair + 1);
                        _tradeLaneIndices.Add(curr);
                        _tradeLaneIndices.Add(prevPair + 1);
                        _tradeLaneIndices.Add(curr + 1);
                        _tradeLaneIndices.Add(curr);
                    }
                    prevPair = curr;
                }
            }
        }
        if (_tradeLaneIndices.Count > 0)
        {
            _tradeLaneArrays[(int)Mesh.ArrayType.Vertex] = _tradeLaneVerts.ToArray();
            _tradeLaneArrays[(int)Mesh.ArrayType.TexUV] = _tradeLaneUvs.ToArray();
            _tradeLaneArrays[(int)Mesh.ArrayType.Color] = _tradeLaneColors.ToArray();
            _tradeLaneArrays[(int)Mesh.ArrayType.Index] = _tradeLaneIndices.ToArray();
            _tradeLaneMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _tradeLaneArrays);
            _tradeLaneArrays[(int)Mesh.ArrayType.Vertex] = default;
            _tradeLaneArrays[(int)Mesh.ArrayType.TexUV] = default;
            _tradeLaneArrays[(int)Mesh.ArrayType.Color] = default;
            _tradeLaneArrays[(int)Mesh.ArrayType.Index] = default;
        }
    }

    private static float WrapDegrees(float delta) => GlobeLineSanity.WrapDeltaDegrees(delta);

    /// <summary>
    /// Once a month: the largest trading pairs of the world, then their lanes worked out a few a
    /// frame, inside <see cref="TradePlanBudgetMs"/>, into a second list that replaces the first
    /// when it is complete.
    /// </summary>
    private void PlanTradeLanes()
    {
        var month = _campaign.ElapsedDays / 30;
        if (month != _tradeLanesMonth && _tradeLanePending.Count == 0)
        {
            _tradeLanesMonth = month;
            _tradePorts.Clear();
            _tradeCapitalProvinces.Clear();
            _tradeLanesNext.Clear();
            var pairs = new Dictionary<(int, int), float>();
            foreach (var nation in _campaign.Nations)
            {
                if (nation.Movement is not null || nation.Population <= 0) continue;
                foreach (var (partnerId, value) in nation.TradePartners)
                {
                    if (value <= 0f || partnerId == nation.Id) continue;
                    var key = nation.Id < partnerId ? (nation.Id, partnerId) : (partnerId, nation.Id);
                    pairs[key] = pairs.GetValueOrDefault(key) + value;
                }
            }
            var top = pairs.Where(p => _campaign.NationById(p.Key.Item1) is { Movement: null } &&
                                       _campaign.NationById(p.Key.Item2) is { Movement: null } &&
                                       !Simulation.CampaignDiplomacy.AtWar(_campaign, p.Key.Item1, p.Key.Item2))
                .OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(TradeRouteLimit).ToList();
            _tradeLanesTop = top.Count > 0 ? top[0].Value : 1f;
            foreach (var (key, value) in top) _tradeLanePending.Enqueue((key.Item1, key.Item2, value));
            if (_tradeLanePending.Count == 0) PublishTradeLanes();
            // The pass over every country's partners is this frame's work; the lanes start on the next one.
            return;
        }
        // Planned against the clock, not a count: one sea lane waits on the lock the navies plan under and a road is
        // an A* over the provinces, so two of them a frame stalled the phone's frame up to 82 ms (1 December 2026).
        // At least one lane a frame, more on a computer while they stay inside the budget, one on a phone. The same
        // lanes are planned in the same order, only spread over more frames.
        var oneLaneOnly = Platform.PlatformProfile.Current?.IsMobile == true || _tradeQualityTier >= 0.5f;
        var started = Stopwatch.GetTimestamp();
        while (_tradeLanePending.Count > 0)
        {
            var (a, b, value) = _tradeLanePending.Dequeue();
            var lane = Lane(a, b, value);
            if (lane is not null) _tradeLanesNext.Add(lane);
            if (_tradeLanePending.Count == 0) PublishTradeLanes();
            if (oneLaneOnly || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= TradePlanBudgetMs) break;
        }
    }

    // Publish only the completed set. A month without routes also clears stale cargo on the quays.
    private void PublishTradeLanes()
    {
        _tradeLanes.Clear();
        _tradeLanes.AddRange(_tradeLanesNext);
        _tradeLanesNext.Clear();
        _tradeLaneFingerprint = int.MinValue;
        _lastTradeDrawnZoom = float.NaN;
        _harborLoads.Clear();
        foreach (var lane in _tradeLanes)
        {
            if (!lane.Sea || lane.Share <= 0f) continue;
            var cargo = MathF.Sqrt(lane.Share);
            _harborLoads[lane.OriginPort] = Math.Min(1f, _harborLoads.GetValueOrDefault(lane.OriginPort) + cargo);
            _harborLoads[lane.DestinationPort] = Math.Min(1f, _harborLoads.GetValueOrDefault(lane.DestinationPort) + cargo);
        }
        _cityMiniatures.SetHarborLoads(_harborLoads);
    }

    private TradeLane Lane(int aId, int bId, float value)
    {
        var a = _campaign.NationById(aId);
        var b = _campaign.NationById(bId);
        if (a is null || b is null) return null;
        var lane = new TradeLane { A = aId, B = bId };
        var share = M01(value / MathF.Max(0.0001f, _tradeLanesTop));
        var map = _campaign.ProvinceMap;
        // Neighbours trade by road, capital to capital over their own ground.
        if (Simulation.CampaignDiplomacy.SharesLandBorder(_campaign, a.MapIndex, b.MapIndex) && RoadLane(lane, a, b))
            return Crew(lane, share);
        // Everyone else by sea, port to port, along the lanes a fleet would sail.
        if (!PortOf(a, out var portA) || !PortOf(b, out var portB)) return null;
        if (Simulation.SeaLanes.HarbourBasin(map, portA.Province) != Simulation.SeaLanes.HarbourBasin(map, portB.Province)) return null;
        if (!Simulation.SeaLanes.Plan(_campaign, a.Id, portA.Latitude, portA.Longitude, portB.Latitude, portB.Longitude, _tradeWaypoints, out _))
            return null;
        var corners = new List<Vector2> { new(portA.Latitude, portA.Longitude) };
        for (var i = 0; i + 1 < _tradeWaypoints.Count; i += 2) corners.Add(new Vector2(_tradeWaypoints[i], _tradeWaypoints[i + 1]));
        lane.Sea = true;
        lane.OriginPort = portA.Province;
        lane.DestinationPort = portB.Province;
        return Shape(lane, corners, water: true) ? Crew(lane, share) : null;
    }

    private static float M01(float value) => Math.Clamp(value, 0f, 1f);

    /// <summary>
    /// How many are on a lane at once: one every few degrees of it - closer together on the
    /// busiest trade - so a stretch of sea between two great traders is never empty for long.
    /// </summary>
    private static TradeLane Crew(TradeLane lane, float share)
    {
        lane.Share = share;
        var spacing = lane.Sea ? 9f - 5f * share : 5f - 2.5f * share;
        lane.Movers = Math.Clamp((int)MathF.Ceiling(lane.Length / spacing), 1, TradeMoversPerRoute);
        return lane;
    }

    /// <summary>
    /// A road between two neighbours: the shortest way over their provinces from one capital to
    /// the other, from province centre to province centre - never across the sea between them.
    /// </summary>
    private bool RoadLane(TradeLane lane, Simulation.Nation a, Simulation.Nation b)
    {
        var map = _campaign.ProvinceMap;
        var controllers = _campaign.ProvinceController ?? map.ProvinceToNation;
        var from = CapitalProvince(a);
        var to = CapitalProvince(b);
        if (from <= 0 || to <= 0) return false;
        bool Allowed(int p) => p > 0 && p <= map.ProvinceCount && p < controllers.Length && !map.WaterByProvince[p] &&
                               (controllers[p] == a.MapIndex || controllers[p] == b.MapIndex);
        var path = LandPath(map, from, to, Allowed, 60000);
        if (path is null || path.Count < 2) return false;
        var corners = path.Select(p => { var c = map.CenterOf(p); return new Vector2(c.Latitude, c.Longitude); }).ToList();
        lane.Sea = false;
        return Shape(lane, corners, water: false);
    }

    /// <summary>A* over the province graph, by distance between province centres.</summary>
    private static List<int> LandPath(Simulation.ProvinceTopology map, int from, int to, Func<int, bool> allowed, int budget)
    {
        if (!allowed(from) || !allowed(to)) return null;
        var target = map.CenterOf(to);
        var goal = new Vector2(target.Latitude, target.Longitude);
        float Distance(int p, Vector2 q)
        {
            var c = map.CenterOf(p);
            var cos = MathF.Cos((c.Latitude + q.X) * 0.5f * MathF.PI / 180f);
            var dx = WrapDegrees(c.Longitude - q.Y) * cos;
            var dy = c.Latitude - q.X;
            return MathF.Sqrt(dx * dx + dy * dy);
        }
        var cost = new Dictionary<int, float> { [from] = 0f };
        var cameFrom = new Dictionary<int, int>();
        var open = new PriorityQueue<int, float>();
        open.Enqueue(from, Distance(from, goal));
        var expanded = 0;
        while (open.TryDequeue(out var p, out _))
        {
            if (p == to)
            {
                var path = new List<int> { to };
                while (cameFrom.TryGetValue(path[^1], out var back)) path.Add(back);
                path.Reverse();
                return path;
            }
            if (++expanded > budget) return null;
            var here = cost[p];
            var at = map.CenterOf(p);
            var centre = new Vector2(at.Latitude, at.Longitude);
            foreach (var next in map.Neighbors[p])
            {
                if (!allowed(next)) continue;
                var step = here + Distance(next, centre);
                if (cost.TryGetValue(next, out var known) && known <= step) continue;
                cost[next] = step;
                cameFrom[next] = p;
                open.Enqueue(next, step + Distance(next, goal));
            }
        }
        return null;
    }

    /// <summary>The province of the country's capital: the one of its capital region nearest the capital city.</summary>
    private int CapitalProvince(Simulation.Nation nation)
    {
        if (_tradeCapitalProvinces.TryGetValue(nation.Id, out var known)) return known;
        var map = _campaign.ProvinceMap;
        var controllers = _campaign.ProvinceController ?? map.ProvinceToNation;
        var best = -1;
        var bestDistance = float.MaxValue;
        for (var pass = 0; pass < 2 && best < 0; pass++)
            for (var p = 1; p <= map.ProvinceCount && p < controllers.Length; p++)
            {
                if (controllers[p] != nation.MapIndex || map.WaterByProvince[p]) continue;
                if (pass == 0 && map.ProvinceToState[p] != nation.CapitalStateMapIndex) continue;
                var c = map.CenterOf(p);
                var d = Simulation.NavalOperations.Distance(c.Latitude, c.Longitude, nation.CapitalLatitude, nation.CapitalLongitude);
                if (d >= bestDistance) continue;
                bestDistance = d;
                best = p;
            }
        _tradeCapitalProvinces[nation.Id] = best;
        return best;
    }

    /// <summary>The country's main port: its coastal province nearest the capital.</summary>
    private bool PortOf(Simulation.Nation nation, out (int Province, float Latitude, float Longitude) port)
    {
        if (_tradePorts.TryGetValue(nation.Id, out port)) return port.Province > 0;
        var map = _campaign.ProvinceMap;
        var controllers = _campaign.ProvinceController ?? map.ProvinceToNation;
        var best = -1;
        var bestDistance = float.MaxValue;
        foreach (var province in Simulation.SeaLanes.CoastalProvinces(map))
        {
            if (province <= 0 || province >= controllers.Length || controllers[province] != nation.MapIndex) continue;
            var centre = map.CenterOf(province);
            var distance = Simulation.NavalOperations.Distance(centre.Latitude, centre.Longitude, nation.CapitalLatitude, nation.CapitalLongitude);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = province;
        }
        port = (-1, 0f, 0f);
        if (best > 0 && Simulation.SeaLanes.TryHarbourPoint(map, best, out var latitude, out var longitude))
            port = (best, latitude, longitude);
        _tradePorts[nation.Id] = port;
        return port.Province > 0;
    }

    /// <summary>
    /// Round the lane's corners into a curve where the curve stays on its own element - water for
    /// a sea lane, land for a road - and keep the corner where it would not; then refuse the lane
    /// outright if, even so, it crosses the wrong element.
    /// </summary>
    private bool Shape(TradeLane lane, List<Vector2> corners, bool water)
    {
        if (corners.Count < 2) return false;
        var map = _campaign.ProvinceMap;
        bool Right(Vector2 point) => Simulation.SeaLanes.IsWaterAt(map, point.X, point.Y) == water;
        var shape = corners;
        for (var round = 0; round < 3; round++) shape = Chaikin(shape, Right);
        Densify(lane, shape);
        if (lane.Length <= 0.3f) return false;
        // The first and last stretch is a port or a capital: the ground there is whatever it is.
        // A canal or a strait narrower than the map (Suez, the Bosporus) is a short stretch the
        // raster calls land, and a road may cross a river or a lake; a long stretch is a ship
        // crossing a peninsula, or a lorry crossing a gulf, and the lane is not drawn.
        var wrong = 0;
        var samples = 0;
        var run = 0;
        var longest = 0;
        for (var i = 0; i < lane.Points.Count; i++)
        {
            if (lane.Along[i] < 0.6f || lane.Length - lane.Along[i] < 0.6f) continue;
            samples++;
            if (Right(lane.Points[i])) { run = 0; continue; }
            wrong++;
            longest = Math.Max(longest, ++run);
        }
        return samples == 0 || (longest <= 4 && wrong <= Math.Max(2, samples / 16));
    }

    /// <summary>One round of corner cutting, keeping any corner whose cut would leave the lane's element.</summary>
    private static List<Vector2> Chaikin(List<Vector2> points, Func<Vector2, bool> right)
    {
        if (points.Count < 3) return points;
        var result = new List<Vector2> { points[0] };
        for (var i = 1; i < points.Count - 1; i++)
        {
            var before = points[i - 1];
            var corner = points[i];
            var after = points[i + 1];
            var inFrom = Lerp(before, corner, 0.75f);
            var outTo = Lerp(corner, after, 0.25f);
            if (right(inFrom) && right(outTo) && right(Lerp(inFrom, outTo, 0.5f)))
            {
                result.Add(inFrom);
                result.Add(outTo);
            }
            else result.Add(corner);
        }
        result.Add(points[^1]);
        return result;
    }

    private static Vector2 Lerp(Vector2 a, Vector2 b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + WrapDegrees(b.Y - a.Y) * t);

    /// <summary>The corners of a lane, cut half a degree at a time so it lies on the globe, with the length run along it.</summary>
    private static void Densify(TradeLane lane, IReadOnlyList<Vector2> corners)
    {
        lane.Points.Clear();
        lane.Along.Clear();
        lane.Length = 0f;
        if (corners.Count < 2) return;
        lane.Points.Add(corners[0]);
        lane.Along.Add(0f);
        var total = 0f;
        for (var c = 1; c < corners.Count; c++)
        {
            var from = corners[c - 1];
            var to = corners[c];
            var dLon = WrapDegrees(to.Y - from.Y);
            var steps = Math.Max(1, (int)MathF.Ceiling(MathF.Max(MathF.Abs(to.X - from.X), MathF.Abs(dLon)) * 2f));
            var previous = from;
            for (var step = 1; step <= steps; step++)
            {
                var t = step / (float)steps;
                var point = new Vector2(from.X + (to.X - from.X) * t, from.Y + dLon * t);
                var cos = MathF.Cos((previous.X + point.X) * 0.5f * MathF.PI / 180f);
                var dy = point.X - previous.X;
                var dx = (point.Y - previous.Y) * cos;
                total += MathF.Sqrt(dx * dx + dy * dy);
                lane.Points.Add(point);
                lane.Along.Add(total);
                previous = point;
            }
        }
        lane.Length = total;
    }
}
