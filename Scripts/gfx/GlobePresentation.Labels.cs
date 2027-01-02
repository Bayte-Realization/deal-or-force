using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using CountryLabel = (int MapIndex, Godot.Node3D Node, Godot.Vector3 Normal, int Cells);
using CountryGlyph = (Godot.Label3D Node, float Latitude, float Longitude, Godot.Basis SurfaceBasis, float FlatRotation, float FootprintRadius);
using DealOrForce.Simulation;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly List<CountryLabel> _countryLabels = new();
    private readonly List<CountryGlyph> _countryGlyphs = new();
    /// <summary>The size the country letters are drawn at on the flat map, against their full size; negative until applied.</summary>
    private float _countryGlyphScale = -1f;
    private readonly Dictionary<int, Node3D> _countryLabelGroups = new();
    private Node3D _countryLabelRoot = null!;
    private Dictionary<int, TerritoryLabelAnchor> _lastLabelAnchors;
    private const int MinimumCountryLabelCells = 80;
    private readonly Dictionary<int, string> _lastLabelNames = new();

    /// <summary>
    /// The <see cref="Simulation.CountryNames.SpellingStamp"/> the names on the map were read in, or -1
    /// when not known. While it differs from the current stamp, <see cref="KeepCountryNamesInSpelling"/>
    /// asks for the names again on every frame until it gets them.
    /// </summary>
    private long _labelNamesStamp = -1;
    // Clock-only snapshots share this array. A changed political name produces
    // a new array even when the map, game date and language are unchanged.
    private NationSnapshot[] _checkedLabelNations;
    private int _countryFontRevision = -1;
    private int _mapFontRevision = PresentationFonts.Revision;

    /// <summary>
    /// Who owned what when the names were last placed, and the campaign revision that scan
    /// was made at.
    ///
    /// Separate from `_paintedOwner`, which is deliberately frozen at what the raster was
    /// painted with and is how a moved border is coloured in. This one moves forward every
    /// time the names are re-laid, because its only job is to answer "has anything changed
    /// since the last time we asked".
    /// </summary>
    private readonly record struct NationLabelSnapshot(int MapIndex, string Tag, string MapName, string AtlasLabel = null);
    private readonly CountryAtlasNames.Choices _countryNameChoices = new();

    private static NationLabelSnapshot ReadLabel(Nation nation)
    {
        var title = nation.MapName;
        return new(nation.MapIndex, nation.Tag, title, CountryAtlasNames.Candidate(nation, title));
    }

    private ushort[] _labelOwner;

    private int _labelRevision = -1;
    private Task<(Dictionary<int, TerritoryLabelAnchor> Anchors, NationLabelSnapshot[] Nations)> _labelTask;
    private ushort[] _labelControlBuffer;
    private ulong _nextCountryLabelPlaceMsec;
    private readonly Dictionary<int, Label3D[]> _countryGroupGlyphs = new();
    private readonly List<int> _staleCountryGroupsScratch = new();
    private readonly Dictionary<int, NationLabelSnapshot> _labelNationSnapshot = new();
    private readonly HashSet<int> _activeCountryGroupsScratch = new();
    private readonly Dictionary<int, bool> _countryAppliedVisible = new();
    private readonly Dictionary<int, float> _countryAppliedScale = new();
    private readonly Dictionary<int, float> _countryAppliedAlpha = new();
    private bool _countryVisCachedFlat;
    private bool _countryVisCachedAtlas;
    private StrategicMapMode _countryVisCachedMapMode = (StrategicMapMode)(-1);
    private int _countryVisCachedHighlight = -999;
    private int _countryVisCachedPlayer = -999;
    private float _countryVisCachedMeasure = -1f;
    private float _countryVisCachedUnit;
    private Vector3 _countryVisCachedCamPos;
    private bool _countryVisAllSettled;
    private bool _countryVisNeedsInitialSync;

    public void RefreshCountryNames()
    {
        if (_lastLabelAnchors is null) return;
        var stamp = Simulation.CountryNames.SpellingStamp;
        var snap = _campaign?.RenderSnapshot;
        if (snap is { Version: > 0, Nations.Length: > 0 } && snap.NamesStamp == stamp)
        {
            RefreshPublishedNames(snap.Nations, stamp);
            return;
        }
        // A busy world refuses the read; KeepCountryNamesInSpelling asks again next frame while
        // the stamp is behind. On 2 December this was the one attempt after a change of language,
        // and a world in the middle of a step left the map in the old language until a day passed.
        if (_campaign is not null && !TryBeginActionRead(out var campaign, 0)) return;
        try
        {
            if (LiveNamesChanged()) BuildCountryLabels(_lastLabelAnchors);
            else _labelNamesStamp = stamp;
        }
        finally
        {
            _campaign?.ExitRead();
            _checkedLabelNations = snap?.Nations;
        }
    }

    /// <summary>
    /// Every frame: the names on the map are in the language being read, or are asked for again.
    ///
    /// A change of language used to ask once. That one ask could be refused by a world in mid-step,
    /// or a placement already under way could land afterwards with the names of a snapshot taken
    /// before the change; either way a paused campaign kept the old names. Costs one comparison of
    /// two numbers and an array reference while nothing changed.
    /// </summary>
    private void KeepCountryNamesInSpelling()
    {
        var revision = PresentationFonts.Revision;
        if (_mapFontRevision != revision)
        {
            _mapFontRevision = revision;
            _cityTextWidths.Clear();
            _cityDirty = true;
            _regionVisSettled = false;
            RefreshMapMarkerFonts();
            QueueRedraw();
        }
        if (_lastLabelAnchors is null || _labelTask is not null || _deferredLabelAnchors is not null) return;
        if (!IsInstanceValid(_countryLabelRoot)) return;
        if (SpellingCurrent(revision)) return;
        // While the worker is publishing, let a stale snapshot catch up
        // before asking for a fenced read. Pausing or changing language
        // explicitly still has a live path, even if the date never advances.
        var snapshot = _campaign?.RenderSnapshot;
        if (snapshot is { IsPaused: false, Speed: >= 7 } &&
            snapshot.NamesStamp != Simulation.CountryNames.SpellingStamp)
        {
            var now = Time.GetTicksMsec();
            if (_staleNamesSince == 0) _staleNamesSince = now;
            if (now - _staleNamesSince < 120) return;
        }
        _staleNamesSince = 0;
        RefreshCountryNames();
    }

    private ulong _staleNamesSince;
    private bool SpellingCurrent(int revision) =>
        _labelNamesStamp == Simulation.CountryNames.SpellingStamp && _countryFontRevision == revision &&
        ReferenceEquals(_checkedLabelNations, _campaign?.RenderSnapshot?.Nations);

    public void RefreshCountryTagDisplay()
    {
        if (_lastLabelAnchors is null) return;
        if (_campaign is not null && !TryBeginActionRead(out _, 150)) return;
        try { BuildCountryLabels(_lastLabelAnchors); }
        finally { _campaign?.ExitRead(); }
    }

    /// <summary>
    /// Put the names back where the borders are now.
    ///
    /// Two passes, because they cost different amounts. Noticing that ownership moved is a
    /// walk over thirty-eight thousand province owners and happens only when the campaign
    /// says its map changed. Working out where a name goes is a flood fill over sixteen
    /// million cells, and that goes on a task - a peace treaty should not drop a frame, and
    /// a name arriving a moment after the colour does is not something anybody can see.
    /// </summary>
    private const double Label3dFrameBudgetMs = 1.5;
    private Dictionary<int, TerritoryLabelAnchor> _deferredLabelAnchors;
    private NationLabelSnapshot[] _deferredLabelNations;
    private long _deferredLabelNamesStamp = -1;
    private long _labelTaskNamesStamp = -1;

    private bool LiveNamesChanged()
    {
        if (_countryFontRevision != PresentationFonts.Revision) return true;
        foreach (var (id, old) in _labelNationSnapshot)
            if (_nationByMapIndex.TryGetValue(id, out var nation) && ReadLabel(nation) != old)
                return true;
        return false;
    }

    private void RefreshPublishedNames(NationSnapshot[] rows, long stamp)
    {
        bool fontsChanged = _countryFontRevision != PresentationFonts.Revision;
        if (!fontsChanged && PublishedNamesCurrent(rows, stamp)) return;
        // Only published rows need to be current. The placement can still carry an older language.
        if (fontsChanged || PublishedNamesChanged(rows))
            BuildCountryLabels(_lastLabelAnchors, CopyLabelNames(rows), stamp);
        _labelNamesStamp = stamp;
        _checkedLabelNations = rows;
    }

    private bool PublishedNamesCurrent(NationSnapshot[] rows, long stamp) =>
        _labelNamesStamp == stamp && ReferenceEquals(_checkedLabelNations, rows);

    private bool PublishedNamesChanged(NationSnapshot[] rows)
    {
        foreach (ref readonly var row in rows.AsSpan())
        {
            if (!_lastLabelAnchors.TryGetValue(row.MapIndex, out var anchor) || anchor.Cells < MinimumCountryLabelCells)
                continue;
            if (!_labelNationSnapshot.TryGetValue(row.MapIndex, out var old) || old != ReadLabel(in row))
                return true;
        }
        return false;
    }

    private static NationLabelSnapshot ReadLabel(in NationSnapshot row) =>
        new(row.MapIndex, row.Tag, row.MapName, row.AtlasLabel);

    // A budgeted rebuild can resume across frames. Reserve captions once for
    // this placement, independently of zoom and of the order of its anchors.
    private void ReserveCountryNames(Dictionary<int, TerritoryLabelAnchor> anchors, NationLabelSnapshot[] nations, long stamp)
    {
        bool resume = ReferenceEquals(anchors, _deferredLabelAnchors) && ReferenceEquals(nations, _deferredLabelNations);
        if (resume && stamp == _labelNamesStamp) return;

        _labelNationSnapshot.Clear();
        _countryNameChoices.Clear();
        if (nations is null) ReserveLiveNames(anchors);
        else ReservePublishedNames(anchors, nations);
        _labelNamesStamp = stamp;
    }

    private void ReservePublishedNames(Dictionary<int, TerritoryLabelAnchor> anchors, NationLabelSnapshot[] nations)
    {
        foreach (var row in nations)
            if (anchors.TryGetValue(row.MapIndex, out var at) && at.Cells >= MinimumCountryLabelCells)
                ReserveName(row);
    }

    private void ReserveLiveNames(Dictionary<int, TerritoryLabelAnchor> anchors)
    {
        foreach (var (id, at) in anchors)
            if (at.Cells >= MinimumCountryLabelCells && _nationByMapIndex.TryGetValue(id, out var nation))
                ReserveName(ReadLabel(nation));
    }

    private void ReserveName(NationLabelSnapshot row)
    {
        _labelNationSnapshot[row.MapIndex] = row;
        _countryNameChoices.Reserve(row.MapName, row.AtlasLabel);
    }

    private static NationLabelSnapshot[] CopyLabelNames(NationSnapshot[] rows)
    {
        var names = new NationLabelSnapshot[rows.Length];
        for (var i = 0; i < rows.Length; i++) names[i] = ReadLabel(in rows[i]);
        return names;
    }
    // Only the owners of real provinces in this exact snapshot can have anchors.
    // Keep roster order, including repeated map indices in custom campaigns.
    private readonly HashSet<int> _labelLandOwners = new();
    private readonly List<NationLabelSnapshot> _liveLabelRows = new();

    private NationLabelSnapshot[] CopyLiveLabelNames(Campaign campaign, ushort[] owners)
    {
        _labelLandOwners.Clear();
        for (int province = 1; province < owners.Length; province++)
            _labelLandOwners.Add(owners[province]);

        _liveLabelRows.Clear();
        foreach (var nation in campaign.Nations)
            if (_labelLandOwners.Contains(nation.MapIndex))
                _liveLabelRows.Add(ReadLabel(nation));
        var snapshot = _liveLabelRows.ToArray();
        _liveLabelRows.Clear();
        return snapshot;
    }

    private void RefreshCountryLabelPlacement()
    {
        if (ResumeCaptionBuild()) return;
        var campaign = _campaign;
        if (campaign is null || !campaign.TryEnterRead(0, true)) return;
        try
        {
            if (FinishLabelPlacement() || _provinceTopology is null || _labelOwner is null) return;
            var owners = _provinceTopology.ProvinceToNation;
            if (!PlacementDue(owners, campaign.MapRevision)) return;
            var placement = SnapshotPlacement(campaign, owners);
            StartLabelPlacement(placement, campaign is { IsPaused: false, Speed: >= 7 });
        }
        finally { campaign.ExitRead(); }
    }

    private bool ResumeCaptionBuild()
    {
        if (_deferredLabelAnchors is null || _labelTask is not null) return false;
        BuildCountryLabels(_deferredLabelAnchors, _deferredLabelNations, _deferredLabelNamesStamp);
        return true;
    }

    private bool FinishLabelPlacement()
    {
        if (_labelTask is null) return false;
        if (!_labelTask.IsCompleted) return true;
        if (_labelTask.IsCompletedSuccessfully)
            BuildCountryLabels(_labelTask.Result.Anchors, _labelTask.Result.Nations, _labelTaskNamesStamp);
        else if (_labelTask.IsFaulted)
            GD.PushWarning("[dof] country names could not be re-placed: " +
                           _labelTask.Exception?.GetBaseException().Message);
        _labelTask = null;
        return true;
    }

    private bool PlacementDue(ushort[] owners, int revision)
    {
        if (Time.GetTicksMsec() < _nextCountryLabelPlaceMsec) return false;
        _labelRevision = revision;
        // Index zero is the sea sentinel. Compare contiguous ownership in bulk.
        return owners.Length != _labelOwner.Length ||
               (owners.Length > 1 && !owners.AsSpan(1).SequenceEqual(_labelOwner.AsSpan(1)));
    }

    private readonly record struct LabelPlacement(ushort[] Owners, NationLabelSnapshot[] Nations, long Stamp);

    private LabelPlacement SnapshotPlacement(Campaign campaign, ushort[] owners)
    {
        // Only share immutable arrays from the current revision. Copy live data under the read fence.
        var published = campaign.RenderSnapshot;
        var current = published.Version > 0 && published.OwnerRevision == campaign.OwnershipRevision;
        var snapshot = current && published.ProvinceOwner.Length == owners.Length
            ? published.ProvinceOwner : (ushort[])owners.Clone();
        var stamp = Simulation.CountryNames.SpellingStamp;
        var names = current && published.Nations.Length == campaign.Nations.Count && published.NamesStamp == stamp
            ? CopyLabelNames(published.Nations) : CopyLiveLabelNames(campaign, snapshot);
        return new(snapshot, names, stamp);
    }

    private void StartLabelPlacement(LabelPlacement job, bool fastForward)
    {
        _labelOwner = job.Owners;
        _labelTaskNamesStamp = job.Stamp;
        _nextCountryLabelPlaceMsec = Time.GetTicksMsec() + (Platform.PlatformProfile.Current?.IsTouchPrimary == true
            ? 850UL : (fastForward ? 650UL : 400UL));
        var cells = _provinceTopology.CellToProvince;
        var width = _provinceTopology.Width;
        var height = _provinceTopology.Height;
        _labelTask = Task.Run(() => (BuildCountryLabelAnchorsWorker(job.Owners, cells, width, height), job.Nations));
    }

    private Dictionary<int, TerritoryLabelAnchor> BuildCountryLabelAnchorsWorker(
        ushort[] ownersSnapshot, ushort[] cells, int width, int height)
    {
        const int scale = 2;
        var downWidth = width / scale;
        var downHeight = height / scale;
        var downLength = downWidth * downHeight;
        if (_labelControlBuffer is null || _labelControlBuffer.Length != downLength)
            _labelControlBuffer = new ushort[downLength];

        var buffer = _labelControlBuffer;
        var ownerLen = ownersSnapshot.Length;
        for (var dy = 0; dy < downHeight; dy++)
        {
            var sRow = (dy * scale) * width;
            var dRow = dy * downWidth;
            for (var dx = 0; dx < downWidth; dx++)
            {
                var province = cells[sRow + (dx * scale)];
                buffer[dRow + dx] = province > 0 && province < ownerLen ? ownersSnapshot[province] : (ushort)0;
            }
        }
        return BuildTerritoryLabelAnchors(buffer, downWidth, downHeight, scale);
    }

    private readonly record struct CountryType(Font Face, int Size, float Scale, float Tracking, int Revision, bool Atlas);

    private readonly record struct CaptionSource(string Name, string Tag, CountryType Type)
    {
        internal bool IsBlank => Tag is null && string.IsNullOrWhiteSpace(Name);
        internal string DisplayText() => (Tag is null ? Name : Name + " (" + Tag + ")").ToUpperInvariant();
    }

    private readonly record struct CountryLabelCacheEntry
    {
        internal TerritoryLabelAnchor Anchor { get; init; }
        internal string Text { get; init; }
        internal CaptionSource Source { get; init; }
        internal bool DependsOnGround { get; init; }
        internal int FontSize => Source.Type.Size;
        internal int Outline { get; init; }
        internal CountryLetterPlan Plan { get; init; }
        internal float PixelSize { get; init; }
        internal float Advance { get; init; }
        internal Font Font => Source.Type.Face;
        internal int FontRevision => Source.Type.Revision;
        internal JoinedMapWords Joined { get; init; }
        internal float ReliefDisplacement { get; init; }
        internal bool HasReliefGrid { get; init; }
        internal Vector3 CenterNormal { get; init; }
        internal CountryGlyph[] Glyphs { get; init; }
        internal string Cells => Joined?.Cells ?? Text;
        internal float Rotation => -Mathf.Atan2(Anchor.AxisY, Anchor.AxisX);
        internal float Footprint => MathF.Max(Plan.Height * .72f, Advance * .65f);
        internal float BaseRadius => SurfaceTextRadius + (ReliefDisplacement > .0001f ? .006f : 0f);

        // The same anchor can survive a border change. Even a single line must be
        // fitted again if an earlier multi-line proposal failed a ground check.
        internal bool CanReuse(CaptionSource source, TerritoryLabelAnchor at) =>
            !DependsOnGround && Anchor == at && Source == source;

        internal bool Matches(in CountryLabelCacheEntry other) =>
            SameType(other) && SameGround(other) &&
            Outline == other.Outline && Plan.Break == other.Plan.Break && Plan.LastBreak == other.Plan.LastBreak &&
            MathF.Abs(PixelSize - other.PixelSize) <= 1e-6f;

        private bool SameType(in CountryLabelCacheEntry other) =>
            ReferenceEquals(Font, other.Font) && FontRevision == other.FontRevision && FontSize == other.FontSize &&
            ReferenceEquals(Joined, other.Joined) && string.Equals(Text, other.Text, StringComparison.Ordinal);

        private bool SameGround(in CountryLabelCacheEntry other) =>
            MathF.Abs(ReliefDisplacement - other.ReliefDisplacement) <= 1e-5f &&
            HasReliefGrid == other.HasReliefGrid && SameAnchor(other.Anchor);

        private bool SameAnchor(TerritoryLabelAnchor anchor) =>
            MathF.Abs(Anchor.CenterX - anchor.CenterX) <= .5f &&
            MathF.Abs(Anchor.CenterY - anchor.CenterY) <= .5f &&
            MathF.Abs(Anchor.HalfSpanPixels - anchor.HalfSpanPixels) <= .5f &&
            MathF.Abs(Anchor.ThicknessPixels - anchor.ThicknessPixels) <= .5f &&
            MathF.Abs(Anchor.AxisX - anchor.AxisX) <= .005f &&
            MathF.Abs(Anchor.AxisY - anchor.AxisY) <= .005f &&
            Math.Abs(Anchor.Cells - anchor.Cells) <= Math.Max(4, Anchor.Cells / 100);
    }

    private readonly Dictionary<int, CountryLabelCacheEntry> _countryLabelCache = new();
    private readonly List<Label3D> _glyphBuildScratch = new();

    private JoinedMapWords JoinedName(int id, string text, CountryType type)
    {
        if (!JoinedMapWords.NeedsShaping(text)) return null;
        if (_countryLabelCache.TryGetValue(id, out var saved) && saved.Text == text && SameFace(saved, type))
            return saved.Joined;

        return new JoinedMapWords(text, type.Tracking,
            word => type.Face.GetStringSize(word, fontSize: type.Size).X / type.Size);
    }

    private bool SameFace(in CountryLabelCacheEntry saved, CountryType type) =>
        ReferenceEquals(saved.Font, type.Face) && saved.FontRevision == _countryFontRevision &&
        saved.FontSize == type.Size && saved.Joined?.Tracking == type.Tracking;

    private const float CountryLongitudeCell = 360f / SourceEarthData.Width;
    private const float CountryLatitudeCell = 180f / SourceEarthData.Height;

    private static Vector2 CountryCoordinates(float x, float y) => new(
        90f - (y + .5f) * CountryLatitudeCell,
        -180f + (WrapCell(x, SourceEarthData.Width) + .5f) * CountryLongitudeCell);

    private CountryLabelCacheEntry FitCountryName(int mapIndex, TerritoryLabelAnchor anchor, CaptionSource source)
    {
        var type = source.Type;
        var text = source.DisplayText();
        var joined = JoinedName(mapIndex, text, type);
        var cells = joined?.Cells ?? text;
        var latitudeRadians = Mathf.DegToRad(CountryCoordinates(anchor.CenterX, anchor.CenterY).X);
        // A cell is narrower near the poles. Compute both chord and line separation in surface units.
        var spanLongitudeDegrees = anchor.AxisX * anchor.HalfSpanPixels * CountryLongitudeCell;
        var spanLatitudeDegrees = -anchor.AxisY * anchor.HalfSpanPixels * CountryLatitudeCell;
        var halfSpanRadians = Mathf.DegToRad(Mathf.Sqrt(
            Mathf.Pow(spanLongitudeDegrees * Mathf.Cos(latitudeRadians), 2f) +
            spanLatitudeDegrees * spanLatitudeDegrees));
        var span = Mathf.Max(0.02f, GlobeRadius * halfSpanRadians * 2f);

        // Use the physical distance perpendicular to this chord for the second
        // line. Near the poles a map cell is shorter east-west than north-south.
        var meridian = GlobeRadius * Mathf.DegToRad(CountryLatitudeCell);
        var lengthPerCell = span / MathF.Max(1f, 2f * anchor.HalfSpanPixels);
        var normalPerCell = meridian * GlobeRadius * Mathf.DegToRad(CountryLongitudeCell)
            * Mathf.Cos(latitudeRadians) / lengthPerCell;
        var tracking = JoinedMapWords.Spacing(text, type.Tracking);
        CountryLetterPlan Fit(int lines) => CountryLetterPlan.Fit(cells, span, meridian * anchor.ThicknessPixels,
            anchor.HalfSpanPixels, anchor.ThicknessPixels, normalPerCell, tracking, type.Scale, type.Size, lines);
        var plan = Fit(type.Atlas ? 3 : 1);
        var dependsOnGround = plan.Lines > 1;
        while (plan.Lines > 1 && !plan.FitsGround(cells, mapIndex, SourceEarthData.Width, SourceEarthData.Height,
            _provinceTopology?.CellToProvince, _labelOwner, anchor.CenterX, anchor.CenterY, anchor.AxisX, anchor.AxisY))
            plan = Fit(plan.Lines - 1);

        // Taper the outline as the projected letter grows to keep a gap between adjacent capitals.
        var largeType = Mathf.SmoothStep(.012f, .036f, plan.Height / GlobeRadius);
        return new CountryLabelCacheEntry
        {
            Anchor = anchor, Text = text, Plan = plan, Joined = joined,
            Source = source, DependsOnGround = dependsOnGround,
            Outline = Math.Max(2, (int)Mathf.Round(type.Size * Mathf.Lerp(.128f, .085f, largeType))),
            Advance = plan.Step * lengthPerCell,
            PixelSize = Mathf.Clamp(plan.Height / type.Size, .00016f, .00260f),
            ReliefDisplacement = _reliefDisplacement, HasReliefGrid = _reliefHeightGrid is not null
        };
    }

    // Only the cells with ink become labels. The others still locate a word on the surveyed ground.
    private readonly record struct CountryPath(Vector2[] Degrees, Vector3[] Points, Vector3 Heading)
    {
        internal Basis Tangent(int index, CountryLetterPlan plan)
        {
            var (first, last) = plan.Line(index, Points.Length);
            var along = Points[Math.Min(last, index + 1)] - Points[Math.Max(first, index - 1)];
            var heading = along.LengthSquared() > .0000001f ? along.Normalized() : Heading;
            var normal = Points[index].Normalized();
            var baseline = heading - normal * heading.Dot(normal);
            baseline = baseline.LengthSquared() > .0000001f ? baseline.Normalized() : Heading;
            return new Basis(baseline, normal.Cross(baseline).Normalized(), normal).Orthonormalized();
        }
    }

    private CountryPath SurveyCountryName(in CountryLabelCacheEntry layout)
    {
        var anchor = layout.Anchor;
        int count = layout.Cells.Length;
        var angles = new Vector2[count];
        var radii = new float[count];
        var points = new Vector3[count];
        var radius = layout.BaseRadius;
        var footprint = layout.Footprint;
        for (int i = 0; i < count; i++)
        {
            var (x, y) = layout.Plan.Centre(i, count, anchor.CenterX, anchor.CenterY, anchor.AxisX, anchor.AxisY);
            var at = CountryCoordinates(x, y);
            at.X = Mathf.Clamp(at.X, -88f, 88f);
            angles[i] = at;
            radii[i] = radius + MaxReliefLiftAround(at.X, at.Y, footprint, flat: false);
        }
        if (layout.ReliefDisplacement > .0001f && count > 1) SmoothCountryRadii(layout.Plan, radii);
        for (int i = 0; i < count; i++)
            points[i] = SurfacePoint(angles[i].X, angles[i].Y, radii[i]);
        var mid = angles[count / 2];
        var heading = CountryLabelSurfaceBasis(mid.X, mid.Y, anchor.AxisX, anchor.AxisY).X;
        return new CountryPath(angles, points, heading);
    }

    private static void SmoothCountryRadii(CountryLetterPlan plan, float[] radii)
    {
        // Keep the previous raw radius, never the filtered result from the next letter's neighbour.
        float previous = radii[0];
        for (var i = 0; i < radii.Length; i++)
        {
            var (first, last) = plan.Line(i, radii.Length);
            var current = radii[i];
            var left = first > i - 1 ? current : previous;
            var right = last < i + 1 ? current : radii[i + 1];
            radii[i] = MathF.Max(current, .25f * left + .5f * current + .25f * right);
            previous = current;
        }
    }

    private void BuildCountryLabels(Dictionary<int, TerritoryLabelAnchor> anchors, NationLabelSnapshot[] nations = null,
        long namesStamp = -1)
    {
        if (!IsInstanceValid(_countryLabelRoot)) return;
        var changed = _lastLabelAnchors is null;
        _lastLabelAnchors = anchors;
        _checkedLabelNations = null;
        _lastLabelNames.Clear();
        _countryLabels.Clear();
        _countryGlyphs.Clear();
        _activeCountryGroupsScratch.Clear();
        var stamp = nations is null ? Simulation.CountryNames.SpellingStamp : namesStamp;
        ReserveCountryNames(anchors, nations, stamp);

        _countryFontRevision = PresentationFonts.Revision;
        var type = new CountryType(PresentationFonts.For("map.countries"),
            Math.Clamp((int)Simulation.InterfaceSkin.Metric("map.country_font_size", 64), 24, 128),
            PresentationFonts.Scale("map.countries"),
            Math.Clamp(Simulation.InterfaceSkin.Metric("map.country_tracking", .86f), .4f, 1.5f),
            _countryFontRevision, _mapLookAtlas);
        var showTags = Simulation.SettingsCatalog.Flag("show_country_tags");
        var clock = System.Diagnostics.Stopwatch.GetTimestamp();
        bool rebuilt = false, postpone = false;

        foreach (var (id, anchor) in anchors)
        {
            if (anchor.Cells < MinimumCountryLabelCells || !_labelNationSnapshot.TryGetValue(id, out var item)) continue;
            var source = CaptionFor(item, type, showTags);
            if (source.IsBlank) continue;
            var group = CountryGroup(id);
            var layout = ResolveCaption(id, anchor, source);
            if (TryRetainCaption(id, group, in layout)) continue;
            if (rebuilt && System.Diagnostics.Stopwatch.GetElapsedTime(clock).TotalMilliseconds >= Label3dFrameBudgetMs)
            {
                postpone = true;
                RetainPreviousCaption(id, group, anchor.Cells);
                continue;
            }
            rebuilt = true;
            PaintCountryName(id, group ?? CreateCountryGroup(id, item.Tag), layout);
        }
        if (postpone)
        {
            _deferredLabelAnchors = anchors;
            // Keep the names read under the original lock, even if the build spans many frames.
            _deferredLabelNations = nations ?? _labelNationSnapshot.Values.ToArray();
            _deferredLabelNamesStamp = stamp;
            RequestMapRedraw();
        }
        else changed |= RetireOldCaptions();
        if (changed || rebuilt) ProjectNewCaptions();
    }

    private Node3D CountryGroup(int id)
    {
        if (_countryLabelGroups.TryGetValue(id, out var group) && IsInstanceValid(group)) return group;
        RemoveCountryWord(id);
        _countryGroupGlyphs.Remove(id);
        _countryLabelCache.Remove(id);
        return null;
    }

    private Node3D CreateCountryGroup(int id, string tag)
    {
        var group = new Node3D { Name = $"CountryLabel_{tag}", Visible = false };
        _countryLabelRoot.AddChild(group);
        _countryLabelGroups[id] = group;
        return group;
    }

    private bool CanReuseLayout(in CountryLabelCacheEntry cached, CaptionSource source, TerritoryLabelAnchor anchor) =>
        cached.CanReuse(source, anchor) && cached.ReliefDisplacement == _reliefDisplacement &&
        cached.HasReliefGrid == (_reliefHeightGrid is not null);

    private CaptionSource CaptionFor(NationLabelSnapshot item, CountryType type, bool showTags)
    {
        var name = _countryNameChoices.Choose(item.MapName, item.AtlasLabel);
        _lastLabelNames[item.MapIndex] = name;
        return new CaptionSource(name, showTags ? item.Tag ?? "" : null, type);
    }

    private CountryLabelCacheEntry ResolveCaption(int id, TerritoryLabelAnchor anchor, CaptionSource source)
    {
        if (_countryLabelCache.TryGetValue(id, out var cached) && CanReuseLayout(cached, source, anchor))
            return cached;
        return FitCountryName(id, anchor, source);
    }

    private bool TryRetainCaption(int id, Node3D group, in CountryLabelCacheEntry layout)
    {
        if (group is null || !_countryLabelCache.TryGetValue(id, out var cached)) return false;
        int count = _countryGroupGlyphs.TryGetValue(id, out var nodes) ? nodes.Length : 0;
        if (count != cached.Glyphs.Length || !cached.Matches(layout)) return false;
        RetainCaption(id, group, cached, layout.Anchor.Cells);
        return true;
    }

    private void RetainPreviousCaption(int id, Node3D group, int cells)
    {
        if (group is not null && _countryLabelCache.TryGetValue(id, out var previous))
            RetainCaption(id, group, previous, cells);
    }

    private void RetainCaption(int id, Node3D group, in CountryLabelCacheEntry name, int cells)
    {
        _activeCountryGroupsScratch.Add(id);
        _countryGlyphs.AddRange(name.Glyphs);
        _countryLabels.Add((id, group, name.CenterNormal, cells));
    }

    private void PaintCountryName(int id, Node3D group, CountryLabelCacheEntry layout)
    {
        InvalidateCountryInk(id);
        RemoveCountryWord(id);
        _glyphBuildScratch.Clear();
        var old = _countryGroupGlyphs.GetValueOrDefault(id) ?? Array.Empty<Label3D>();
        var path = SurveyCountryName(layout);
        var batch = layout.Joined is null ? PlanWord(layout.Text, layout.Font, layout.FontSize) : null;
        var glyphs = Array.Empty<CountryGlyph>();
        if (batch is null) glyphs = DrawNativeName(group, layout, path, old);
        else DrawBatchedName(group, id, layout, FillWord(batch, layout, path));
        RetireOldGlyphs(group, id, old);

        var centre = CountryCoordinates(layout.Anchor.CenterX, layout.Anchor.CenterY);
        var normal = LocalSurfaceLabelPoint(centre.X, centre.Y, layout.BaseRadius, layout.Footprint).Normalized();
        var entry = layout with { CenterNormal = normal, Glyphs = glyphs };
        _countryLabelCache[id] = entry;
        RetainCaption(id, group, entry, entry.Anchor.Cells);
    }

    private LetterPlacement[] FillWord(LetterPlacement[] batch, in CountryLabelCacheEntry layout, in CountryPath path)
    {
        for (int i = 0, next = 0; i < layout.Text.Length; i++)
        {
            char ch = layout.Text[i];
            if (ch == ' ') continue;
            batch[next++] = new LetterPlacement
            {
                Art = _wordCharacters[ch], Globe = path.Points[i], Tangent = path.Tangent(i, layout.Plan),
                Latitude = path.Degrees[i].X, Longitude = path.Degrees[i].Y, Radius = layout.Footprint
            };
        }
        return batch;
    }

    private void DrawBatchedName(Node3D group, int id, in CountryLabelCacheEntry layout, LetterPlacement[] batch)
    {
        _wordShader ??= new Shader { Code = WordShader };
        _wordQuad ??= new QuadMesh { Size = Vector2.One };
        var word = new CountryWord(batch, _wordShader, _wordQuad, layout.PixelSize, layout.Rotation,
            layout.Outline, CountryFillColour(.88f), CountryOutlineColour(CountryStrokeAlpha(.88f)));
        _countryWords.Add(id, word);
        foreach (var page in word.Pages) group.AddChild(page.Layer);
    }

    private CountryGlyph[] DrawNativeName(Node3D group, in CountryLabelCacheEntry layout, in CountryPath path, Label3D[] old)
    {
        var cells = layout.Cells;
        var joined = layout.Joined;
        int count = joined?.Words.Length ?? cells.Count(c => c != ' ');
        var row = new CountryGlyph[count];
        for (int i = 0, next = 0; i < cells.Length; i++)
        {
            if (cells[i] == ' ') continue;
            if (joined != null && !joined.DrawAt(next, i)) continue;
            var text = joined is null ? cells[i].ToString() : joined.Words[next].Text;
            var glyph = TakeCountryGlyph(old, next);
            ApplyGlyphType(glyph, text, layout);
            var basis = path.Tangent(i, layout.Plan);
            if (glyph.Position != path.Points[i]) glyph.Position = path.Points[i];
            if (!glyph.Basis.IsEqualApprox(basis)) glyph.Basis = basis;
            if (glyph.GetParent() is null) group.AddChild(glyph);
            row[next++] = (glyph, path.Degrees[i].X, path.Degrees[i].Y, basis, layout.Rotation, layout.Footprint);
        }
        return row;
    }

    // Reuse label meshes. Replacing the whole layer at once can exhaust D3D12 descriptors.
    private Label3D TakeCountryGlyph(Label3D[] old, int index)
    {
        var glyph = index < old.Length && IsInstanceValid(old[index]) ? old[index] : new Label3D
        {
            Name = $"Glyph{index}", FixedSize = false, Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            NoDepthTest = false, TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Modulate = CountryFillColour(.88f), OutlineModulate = CountryOutlineColour(CountryStrokeAlpha(.88f))
        };
        _glyphBuildScratch.Add(glyph);
        return glyph;
    }

    private static void ApplyGlyphType(Label3D glyph, string text, in CountryLabelCacheEntry layout)
    {
        if (glyph.Text != text) glyph.Text = text;
        if (glyph.FontSize != layout.FontSize) glyph.FontSize = layout.FontSize;
        if (!ReferenceEquals(glyph.Font, layout.Font)) glyph.Font = layout.Font;
        if (MathF.Abs(glyph.PixelSize - layout.PixelSize) > 1e-6f) glyph.PixelSize = layout.PixelSize;
        if (glyph.OutlineSize != layout.Outline) glyph.OutlineSize = layout.Outline;
    }

    private void RetireOldGlyphs(Node3D group, int id, Label3D[] old)
    {
        for (int i = _glyphBuildScratch.Count; i < old.Length; i++)
        {
            if (!IsInstanceValid(old[i])) continue;
            group.RemoveChild(old[i]);
            old[i].QueueFree();
        }
        if (_glyphBuildScratch.Count == old.Length) _glyphBuildScratch.CopyTo(old);
        else old = _glyphBuildScratch.ToArray();
        _countryGroupGlyphs[id] = old;
    }

    private void InvalidateCountryInk(int id)
    {
        _countryAppliedVisible.Remove(id);
        _countryAppliedScale.Remove(id);
        _countryAppliedAlpha.Remove(id);
    }

    private bool RetireOldCaptions()
    {
        _deferredLabelAnchors = null;
        _deferredLabelNations = null;
        _staleCountryGroupsScratch.Clear();
        foreach (var id in _countryLabelGroups.Keys)
            if (!_activeCountryGroupsScratch.Contains(id)) _staleCountryGroupsScratch.Add(id);
        foreach (var id in _staleCountryGroupsScratch)
        {
            var group = _countryLabelGroups[id];
            if (IsInstanceValid(group)) { _countryLabelRoot.RemoveChild(group); group.QueueFree(); }
            _countryLabelGroups.Remove(id);
            _countryWords.Remove(id);
            _countryGroupGlyphs.Remove(id);
            _countryLabelCache.Remove(id);
            InvalidateCountryInk(id);
        }
        return _staleCountryGroupsScratch.Count > 0;
    }

    private void ProjectNewCaptions()
    {
        _countryVisNeedsInitialSync = true;
        _countryVisAllSettled = false;
        _countryGlyphScale = -1f;
        // Refreshes may run after this frame's normal visibility/projection pass.
        // Never briefly render every country, or globe-space glyphs on the flat map.
        _lastFlatGlyphsRef = null;
        if (_flatMap) UpdateFlatWorldPositions();
        UpdateCountryLabelVisibility();
        // A country can arrive after this frame's city pass. Coalesce relayout
        // with the next throttled pass, including when the camera is stationary.
        _cityDirty = true;
    }

    private static float CountryStrokeAlpha(float fill) => MathF.Min(0.87f, fill * 1.12f);

    // Project only visible words once per city layout. The text size is already
    // cached. Measuring it from the next glyph would cross word boundaries, ignore
    // zoom-dependent glyph scaling and require a second projection per letter.
    private void ReserveCountryInk(Vector2I viewport, float flatPixel, float fixedPixel)
    {
        if (!IsInstanceValid(_countryLabelRoot) || !_countryLabelRoot.IsVisibleInTree()) return;
        var view = new Rect2(Vector2.Zero, new Vector2(viewport.X, viewport.Y));
        var eye = _camera.GlobalPosition;
        var root = _countryWords.Count == 0 ? default : _countryLabelRoot.GlobalTransform;
        foreach (var label in _countryLabels)
        {
            if (!_countryAppliedVisible.GetValueOrDefault(label.MapIndex) ||
                !_countryLabelCache.TryGetValue(label.MapIndex, out var word)) continue;
            _countryWords.TryGetValue(label.MapIndex, out var batch);
            var count = batch?.Letters.Length ?? word.Glyphs.Length;
            if (count == 0) continue;
            if (!TryLetterPosition(word, batch, root, count / 2, out var middle)) continue;
            var unit = _flatMap ? flatPixel : fixedPixel * middle.DistanceTo(eye);
            var scale = _countryAppliedScale.GetValueOrDefault(label.MapIndex, 1f);
            var em = word.PixelSize * scale * word.FontSize / MathF.Max(0.000001f, unit);
            var half = MathF.Max(2f, em * 0.58f);
            var anchor = _camera.UnprojectPosition(middle);
            if (_flatMap && !view.Grow(half + em * word.Text.Length * 1.6f).HasPoint(anchor)) continue;
            for (var i = 0; i < count; i++)
            {
                if (!TryLetterPosition(word, batch, root, i, out var pos)) continue;
                var p = i == count / 2 ? anchor : _camera.UnprojectPosition(pos);
                var margin = JoinedWordMargin(word, i, em, half);
                var box = new Rect2(p - margin, margin * 2f);
                if (view.Intersects(box)) _countryLetterBoxes.Add(box);
            }
        }
    }

    private Vector2 JoinedWordMargin(in CountryLabelCacheEntry label, int index, float em, float half)
    {
        var margin = new Vector2(half, half);
        if (label.Joined is null) return margin;
        var width = label.Joined.Words[index].WidthInEm * em;
        if (width <= em) return margin;
        // Project the whole word, including its tilt, for the city label collision pass.
        var axis = label.Glyphs[index].Node.GlobalBasis.X;
        var camera = _camera.GlobalBasis;
        var along = new Vector2(axis.Dot(camera.X), axis.Dot(camera.Y)).Abs().Normalized();
        return margin + along * ((width - em) * .5f);
    }

    private bool AnyCountryAlphaVisible()
    {
        foreach (var alpha in _countryAlphas.Values)
            if (alpha > 0.01f) return true;
        return false;
    }

    /// <summary>A map column, wrapped round the date line.</summary>
    private static float WrapCell(float x, int width)
    {
        var wrapped = x % width;
        return wrapped < 0 ? wrapped + width : wrapped;
    }

    /// <summary>
    /// Whether country names are drawn across the map at all. Some players want the
    /// typography and some want to see the borders under it; it is not a decision the game
    /// should make for them.
    /// </summary>
    public bool CountryLabelsEnabled { get; set; } = true;

    private readonly record struct CountryView(float Zoom, float Unit, Vector3 Eye, int Player);
    private readonly record struct AtlasInk(Color Fill, Color Outline, float Threshold);
    private readonly record struct CaptionProjection
    {
        internal Vector3 Normal { get; init; }
        internal Basis Root { get; init; }
        internal float Distance { get; init; }
        internal float Horizon { get; init; }
        internal float Scale { get; init; }
        internal float Dt { get; init; }
        internal AtlasInk Ink { get; init; }
        internal CountryView View { get; init; }
    }

    private void UpdateCountryLabelVisibility(double delta = 0, int? snapPlayerMapIndex = null)
    {
        if (!ShouldRunCountryVisibilityThisFrame()) return;
        var zoom = _flatMap ? _flatZoom : _distance;
        var show = CountryLayerVisible(zoom);
        if (_countryLabelRoot.Visible != show) _countryLabelRoot.Visible = show;
        if (_countryVisNeedsInitialSync || !show) _countryVisAllSettled = false;
        if (!show) return;

        int player = snapPlayerMapIndex ?? _campaign?.Player?.MapIndex ?? -1;
        var eye = _flatMap ? _countryVisCachedCamPos : _camera.GlobalPosition;
        var view = new CountryView(zoom, CountryViewUnit(), eye, player);
        if (CountryViewUnchanged(view)) return;
        var projection = ProjectCountries(view, delta);
        _countryGlyphScale = projection.Scale;
        var settled = true;
        foreach (var label in _countryLabels)
            if (IsInstanceValid(label.Node)) settled &= ApplyCaptionVisibility(label, projection);
        RememberCountryView(view);
        _countryVisAllSettled = settled;
        _countryVisNeedsInitialSync = false;
    }

    private bool CountryLayerVisible(float zoom)
    {
        if (!CountryLabelsEnabled || !Simulation.WorldLayers.On("country_labels")) return false;
        if (_mapMode is StrategicMapMode.Terrain or StrategicMapMode.Relief) return false;
        if (!_mapLookAtlas) return zoom >= (_flatMap ? .85f : 7.9f);
        return AtlasHasLabels(zoom);
    }

    private bool AtlasHasLabels(float zoom) =>
        MapLabelPriority.CountryTargetAlpha(true, _flatMap, zoom, 100000, true, true) > .005f ||
        MapLabelPriority.NearbyCountryAlpha(_flatMap, zoom, 14f, true) > .005f || AnyCountryAlphaVisible();

    private float CountryViewUnit()
    {
        if (!_mapLookAtlas) return 0f;
        return (_flatMap ? _camera.Size : 2f * Mathf.Tan(Mathf.DegToRad(_camera.Fov * .5f))) / ViewportSize().Y;
    }

    private bool CountryViewUnchanged(CountryView view)
    {
        if (!_countryVisAllSettled || _countryVisCachedPlayer != view.Player) return false;
        if (_countryVisCachedHighlight != _highlightedNation || _countryVisCachedMapMode != _mapMode) return false;
        return SameCountryCamera(view);
    }

    private bool SameCountryCamera(CountryView view) =>
        _countryVisCachedFlat == _flatMap && _countryVisCachedAtlas == _mapLookAtlas &&
        MathF.Abs(_countryVisCachedUnit - view.Unit) <= 1e-5f &&
        MathF.Abs(_countryVisCachedMeasure - view.Zoom) <= (_flatMap ? .004f : .02f) &&
        (_flatMap || view.Eye.DistanceSquaredTo(_countryVisCachedCamPos) <= 1e-6f);

    private void RememberCountryView(CountryView view)
    {
        _countryVisCachedFlat = _flatMap;
        _countryVisCachedAtlas = _mapLookAtlas;
        _countryVisCachedMapMode = _mapMode;
        _countryVisCachedHighlight = _highlightedNation;
        _countryVisCachedPlayer = view.Player;
        _countryVisCachedMeasure = view.Zoom;
        _countryVisCachedUnit = view.Unit;
        _countryVisCachedCamPos = view.Eye;
    }

    private CaptionProjection ProjectCountries(CountryView view, double delta)
    {
        float distance = _flatMap ? 0f : view.Eye.Length();
        return new CaptionProjection
        {
            View = view, Ink = ReadAtlasInk(), Dt = (float)Math.Max(.016, delta),
            // Preserve a small margin for each end of a word at the curved limb.
            Distance = distance,
            Normal = _flatMap ? Vector3.Zero : view.Eye.Normalized(),
            Root = _flatMap ? Basis.Identity : _countryLabelRoot.GlobalTransform.Basis,
            Horizon = _flatMap ? 0f : MapOverlaySyncRules.GlobeHorizonCosine(GlobeRadius, distance, .065f),
            Scale = _flatMap ? Math.Clamp(view.Zoom / 1.7f, .5f, 1f) : Math.Clamp(view.Zoom / 16.5f, 1f, 1.3f)
        };
    }

    private AtlasInk ReadAtlasInk()
    {
        if (!_mapLookAtlas) return default;
        bool mobile = Platform.PlatformProfile.Current?.IsMobile == true || CurrentShaderQualityTier() >= .5f;
        return new AtlasInk(CountryFillColour(1f), CountryOutlineColour(1f), mobile ? .08f : .005f);
    }

    private bool ApplyCaptionVisibility(CountryLabel label, in CaptionProjection frame)
    {
        var id = label.MapIndex;
        // Anchor normals are globe-local. Always apply the rotation inherited from the label root.
        var normal = _flatMap ? Vector3.Zero : frame.Root * label.Normal;
        var horizon = _flatMap || !MapOverlaySyncRules.IsBeyondGlobeHorizon(ToNum(normal), ToNum(frame.Normal), frame.Horizon);
        var priority = id == _highlightedNation || (frame.View.Player > 0 && id == frame.View.Player);
        var target = horizon ? CountryCaptionAlpha(label, priority, frame, normal) : 0f;
        var alpha = _mapLookAtlas ? CountryFade(id, horizon, target, frame.Dt) : target;
        PaintVisibleCaption(label, frame, alpha, target);
        return MathF.Abs(alpha - target) <= .002f;
    }

    private float CountryCaptionAlpha(CountryLabel label, bool priority, in CaptionProjection frame, Vector3 normal)
    {
        var target = MapLabelPriority.CountryTargetAlpha(_mapLookAtlas, _flatMap, frame.View.Zoom, label.Cells, priority, true);
        if (frame.View.Unit <= 0f || !_countryLabelCache.TryGetValue(label.MapIndex, out var word)) return target;
        var depth = _flatMap ? 1f : MathF.Max(.1f, frame.Distance - normal.Dot(frame.Normal) * SurfaceTextRadius);
        var em = word.PixelSize * word.FontSize * frame.Scale / (frame.View.Unit * depth);
        var regional = MapLabelPriority.RegionalCountryInk(target, em, word.Plan.Lines, priority);
        return MathF.Max(regional, MapLabelPriority.NearbyCountryAlpha(_flatMap, frame.View.Zoom, em, priority));
    }

    private float CountryFade(int id, bool horizon, float target, float dt)
    {
        _countryAlphas.TryGetValue(id, out var previous);
        var alpha = horizon ? MapLabelPriority.StepOpacity(previous, target, dt) : 0f;
        _countryAlphas[id] = alpha;
        return alpha;
    }

    private void PaintVisibleCaption(CountryLabel label, in CaptionProjection frame, float alpha, float target)
    {
        var id = label.MapIndex;
        var changed = SetCountryVisibility(id, label.Node, alpha > .01f);
        if (alpha <= .01f) return;
        SyncVisibleCountryScale(id, frame.Scale, Vector3.One * frame.Scale);
        if (_mapLookAtlas && CountryInkChanged(id, alpha, target, changed, frame.Ink.Threshold))
            ApplyCountryInk(id, alpha, frame.Ink.Fill, frame.Ink.Outline);
    }

    private bool SetCountryVisibility(int id, Node3D group, bool visible)
    {
        _countryAppliedVisible.TryGetValue(id, out bool previous);
        if (!_countryVisNeedsInitialSync && previous == visible) return false;
        if (group.Visible != visible) group.Visible = visible;
        _countryAppliedVisible[id] = visible;
        if (previous != visible) _cityDirty = true;
        return true;
    }

    private bool CountryInkChanged(int id, float alpha, float target, bool changed, float threshold)
    {
        if (changed || !_countryAppliedAlpha.TryGetValue(id, out float applied)) return true;
        float delta = MathF.Abs(alpha - applied);
        return delta >= threshold || (delta > .002f && MathF.Abs(alpha - target) <= .005f);
    }

    private void ApplyCountryInk(int id, float alpha, Color fill, Color outline)
    {
        if (!_countryGroupGlyphs.TryGetValue(id, out var glyphs)) return;
        fill.A = alpha;
        outline.A = CountryStrokeAlpha(alpha);
        if (_countryWords.TryGetValue(id, out var word)) word.Colour(fill, outline);
        foreach (var glyph in glyphs)
        {
            if (!IsInstanceValid(glyph)) continue;
            glyph.Modulate = fill;
            glyph.OutlineModulate = outline;
        }
        _countryAppliedAlpha[id] = alpha;
    }

    private void SyncVisibleCountryScale(int mapIndex, float glyphScale, Vector3 scaleVec)
    {
        if (_countryAppliedScale.TryGetValue(mapIndex, out var appliedScale) &&
            MathF.Abs(glyphScale - appliedScale) <= 0.02f)
            return;
        if (!_countryGroupGlyphs.TryGetValue(mapIndex, out var glyphs)) return;
        if (_countryWords.TryGetValue(mapIndex, out var word)) word.SetScale(glyphScale);
        for (var g = 0; g < glyphs.Length; g++)
        {
            var glyph = glyphs[g];
            if (IsInstanceValid(glyph)) glyph.Scale = scaleVec;
        }
        _countryAppliedScale[mapIndex] = glyphScale;
    }

    private static Basis CountryLabelSurfaceBasis(
        float latitude, float longitude, float mapAxisX, float mapAxisY)
    {
        var latitudeRadians = Mathf.DegToRad(latitude);
        var longitudeRadians = Mathf.DegToRad(longitude + 180f);
        var normal = SurfacePoint(latitude, longitude, 1f).Normalized();
        var east = new Vector3(Mathf.Cos(longitudeRadians), 0f, -Mathf.Sin(longitudeRadians)).Normalized();
        var north = new Vector3(
            -Mathf.Sin(latitudeRadians) * Mathf.Sin(longitudeRadians),
            Mathf.Cos(latitudeRadians),
            -Mathf.Sin(latitudeRadians) * Mathf.Cos(longitudeRadians)).Normalized();
        var baseline = (east * mapAxisX - north * mapAxisY).Normalized();
        var up = normal.Cross(baseline).Normalized();
        return new Basis(baseline, up, normal).Orthonormalized();
    }

    private static Vector3 SurfacePoint(float latitude, float longitude, float radius)
    {
        var lat = Mathf.DegToRad(latitude);
        // The source map's seam is at -180 degrees; SphereMesh uses 0 at its own seam.
        var lon = Mathf.DegToRad(longitude + 180f);
        var horizontal = Mathf.Cos(lat);
        return new Vector3(horizontal * Mathf.Sin(lon), Mathf.Sin(lat), horizontal * Mathf.Cos(lon)) * radius;
    }

}
