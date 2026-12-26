using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly List<(int MapIndex, Node3D Node, Vector3 Normal, int Cells)> _countryLabels = new();
    private readonly List<(Label3D Node, float Latitude, float Longitude, Basis SurfaceBasis, float FlatRotation, float FootprintRadius)> _countryGlyphs = new();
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
    private readonly record struct NationLabelSnapshot(int MapIndex, string Tag, string MapName);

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
    private Vector3 _countryVisCachedCamPos;
    private bool _countryVisAllSettled;
    private bool _countryVisNeedsInitialSync;

    public void RefreshCountryNames()
    {
        if (_lastLabelAnchors is null) return;
        var stamp = Simulation.CountryNames.SpellingStamp;
        var snap = _campaign?.RenderSnapshot;
        if (snap is { Version: > 0 } && snap.Nations.Length > 0 && snap.NamesStamp == stamp)
        {
            var changed = _countryFontRevision != PresentationFonts.Revision;
            if (!changed && _labelNamesStamp == stamp && ReferenceEquals(_checkedLabelNations, snap.Nations)) return;
            for (var i = 0; !changed && i < snap.Nations.Length; i++)
            {
                var n = snap.Nations[i];
                if (_lastLabelAnchors.TryGetValue(n.MapIndex, out var anchor) && anchor.Cells >= MinimumCountryLabelCells &&
                    (!_lastLabelNames.TryGetValue(n.MapIndex, out var oldName) || n.MapName != oldName))
                {
                    changed = true;
                    break;
                }
            }
            // Only the published rows need to be current. The previous labels
            // may still belong to an older language or placement job.
            if (changed) BuildCountryLabels(_lastLabelAnchors, CopyLabelNames(snap.Nations), stamp);
            _labelNamesStamp = stamp;
            _checkedLabelNations = snap.Nations;
            return;
        }
        // A busy world refuses the read; KeepCountryNamesInSpelling asks again next frame while
        // the stamp is behind. On 2 December this was the one attempt after a change of language,
        // and a world in the middle of a step left the map in the old language until a day passed.
        if (_campaign is not null && !TryBeginActionRead(out var campaign, 0)) return;
        try
        {
            if (_countryFontRevision != PresentationFonts.Revision)
            {
                BuildCountryLabels(_lastLabelAnchors);
                return;
            }
            foreach (var (id, name) in _lastLabelNames)
                if (_nationByMapIndex.TryGetValue(id, out var nation) && nation.MapName != name)
                { BuildCountryLabels(_lastLabelAnchors); return; }
            _labelNamesStamp = stamp;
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
        if ((_labelNamesStamp == Simulation.CountryNames.SpellingStamp && _countryFontRevision == revision &&
             ReferenceEquals(_checkedLabelNations, _campaign?.RenderSnapshot?.Nations)) ||
            !IsInstanceValid(_countryLabelRoot)) return;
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

    private static NationLabelSnapshot[] CopyLabelNames(NationSnapshot[] rows)
    {
        var names = new NationLabelSnapshot[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var n = rows[i];
            names[i] = new NationLabelSnapshot(n.MapIndex, n.Tag, n.MapName);
        }
        return names;
    }
    private void RefreshCountryLabelPlacement()
    {
        if (_deferredLabelAnchors is { } deferredAnchors && _labelTask is null)
        {
            BuildCountryLabels(deferredAnchors, _deferredLabelNations, _deferredLabelNamesStamp);
            return;
        }
        var campaign = _campaign;
        if (campaign is null || !campaign.TryEnterRead(0, true)) return;
        try
        {
            if (_labelTask is not null)
            {
                if (!_labelTask.IsCompleted) return;
                if (_labelTask.IsCompletedSuccessfully)
                    BuildCountryLabels(_labelTask.Result.Anchors, _labelTask.Result.Nations, _labelTaskNamesStamp);
                else if (_labelTask.IsFaulted)
                    GD.PushWarning("[dof] country names could not be re-placed: " +
                                   _labelTask.Exception?.GetBaseException().Message);
                _labelTask = null;
                return;
            }

            if (_provinceTopology is null || _labelOwner is null) return;
            var nowMsec = Time.GetTicksMsec();
            if (nowMsec < _nextCountryLabelPlaceMsec) return;
            _labelRevision = campaign.MapRevision;

            var owners = _provinceTopology.ProvinceToNation;
            var moved = false;
            for (var province = 1; province < owners.Length && province < _labelOwner.Length; province++)
                if (owners[province] != _labelOwner[province]) { moved = true; break; }
            if (!moved) return;

            // Reuse the immutable RenderSnapshot owner buffer when its revision matches MapRevision
            // (otherwise clone under the step-boundary fence), plus a lightweight nation label array
            // so the worker and post-build pass never dereference live Campaign/Nation state.
            var renderSnap = campaign.RenderSnapshot;
            var currentOwners = renderSnap.Version > 0 && renderSnap.OwnerRevision == campaign.OwnershipRevision;
            var snapshot = currentOwners &&
                           renderSnap.ProvinceOwner.Length == owners.Length
                ? renderSnap.ProvinceOwner
                : (ushort[])owners.Clone();
            NationLabelSnapshot[] nationSnap;
            long namesStamp;
            if (currentOwners && renderSnap.Nations.Length == campaign.Nations.Count &&
                renderSnap.NamesStamp == Simulation.CountryNames.SpellingStamp)
            {
                namesStamp = renderSnap.NamesStamp;
                nationSnap = CopyLabelNames(renderSnap.Nations);
            }
            else
            {
                namesStamp = Simulation.CountryNames.SpellingStamp;
                nationSnap = new NationLabelSnapshot[campaign.Nations.Count];
                for (var i = 0; i < campaign.Nations.Count; i++)
                {
                    var n = campaign.Nations[i];
                    nationSnap[i] = new NationLabelSnapshot(n.MapIndex, n.Tag, n.MapName);
                }
            }
            _labelOwner = snapshot;
            var fastForward = campaign is { IsPaused: false, Speed: >= 7 };
            _nextCountryLabelPlaceMsec = nowMsec + (Platform.PlatformProfile.Current?.IsTouchPrimary == true
                ? 850UL
                : (fastForward ? 650UL : 400UL));
            var cells = _provinceTopology.CellToProvince;
            var width = _provinceTopology.Width;
            var height = _provinceTopology.Height;
            _labelTaskNamesStamp = namesStamp;
            _labelTask = Task.Run(() => (BuildCountryLabelAnchorsWorker(snapshot, cells, width, height), nationSnap));
        }
        finally
        {
            campaign.ExitRead();
        }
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

    private readonly record struct CountryLabelCacheEntry(
        TerritoryLabelAnchor Anchor,
        string Text,
        int FontSize,
        int Outline,
        float PixelSize,
        Font Font,
        float ReliefDisplacement,
        bool HasReliefGrid,
        Vector3 CenterNormal,
        (Label3D Node, float Latitude, float Longitude, Basis SurfaceBasis, float FlatRotation, float FootprintRadius)[] Glyphs);

    private readonly Dictionary<int, CountryLabelCacheEntry> _countryLabelCache = new();
    private readonly List<Label3D> _glyphBuildScratch = new();

    private static bool CountryLabelCacheMatches(
        in CountryLabelCacheEntry cached,
        in TerritoryLabelAnchor anchor,
        string text,
        int fontSize,
        int outline,
        float pixelSize,
        Font font,
        float reliefDisplacement,
        bool hasReliefGrid,
        int existingGlyphCount) =>
        existingGlyphCount == cached.Glyphs.Length &&
        string.Equals(cached.Text, text, StringComparison.Ordinal) &&
        ReferenceEquals(cached.Font, font) &&
        cached.FontSize == fontSize &&
        cached.Outline == outline &&
        MathF.Abs(cached.PixelSize - pixelSize) <= 1e-6f &&
        MathF.Abs(cached.ReliefDisplacement - reliefDisplacement) <= 1e-5f &&
        cached.HasReliefGrid == hasReliefGrid &&
        MathF.Abs(cached.Anchor.CenterX - anchor.CenterX) <= 0.5f &&
        MathF.Abs(cached.Anchor.CenterY - anchor.CenterY) <= 0.5f &&
        MathF.Abs(cached.Anchor.HalfSpanPixels - anchor.HalfSpanPixels) <= 0.5f &&
        MathF.Abs(cached.Anchor.ThicknessPixels - anchor.ThicknessPixels) <= 0.5f &&
        MathF.Abs(cached.Anchor.AxisX - anchor.AxisX) <= 0.005f &&
        MathF.Abs(cached.Anchor.AxisY - anchor.AxisY) <= 0.005f &&
        Math.Abs(cached.Anchor.Cells - anchor.Cells) <= Math.Max(4, cached.Anchor.Cells / 100);

    /// <param name="namesStamp">With <paramref name="nations"/>, the spelling stamp their names were read in.</param>
    private void BuildCountryLabels(Dictionary<int, TerritoryLabelAnchor> anchors, NationLabelSnapshot[] nations = null,
        long namesStamp = -1)
    {
        if (!IsInstanceValid(_countryLabelRoot)) return;
        var initialBuild = _lastLabelAnchors is null;
        _lastLabelAnchors = anchors;
        // A background placement may have just applied an older set of names.
        _checkedLabelNations = null;
        _lastLabelNames.Clear();
        _countryLabels.Clear();
        _countryGlyphs.Clear();
        var anyCountryChanged = initialBuild;
        var reliefDisplacement = _reliefDisplacement;
        var hasReliefGrid = _reliefHeightGrid is not null;
        var activeGroups = _activeCountryGroupsScratch;
        activeGroups.Clear();
        if (nations is not null)
        {
            _labelNationSnapshot.Clear();
            foreach (var entry in nations) _labelNationSnapshot[entry.MapIndex] = entry;
            // A snapshot's names are in the language it was taken in. If that is not the language
            // now, KeepCountryNamesInSpelling reads the live names on the next frames.
            _labelNamesStamp = namesStamp;
        }
        else
        {
            _labelNamesStamp = Simulation.CountryNames.SpellingStamp;
        }

        _countryFontRevision = PresentationFonts.Revision;
        var countryFont = PresentationFonts.For("map.countries");
        var countryScale = PresentationFonts.Scale("map.countries");
        var fontSize = Math.Clamp((int)Simulation.InterfaceSkin.Metric("map.country_font_size", 64), 24, 128);
        var tracking = Math.Clamp(Simulation.InterfaceSkin.Metric("map.country_tracking", 0.86f), 0.4f, 1.5f);
        var budgetClock = System.Diagnostics.Stopwatch.GetTimestamp();
        var rebuiltCountries = 0;
        var budgetExceeded = false;

        foreach (var (mapIndex, anchor) in anchors)
        {
            if (anchor.Cells < MinimumCountryLabelCells) continue;
            string mapName;
            string tag;
            if (nations is not null)
            {
                if (!_labelNationSnapshot.TryGetValue(mapIndex, out var entry)) continue;
                mapName = entry.MapName;
                tag = entry.Tag;
            }
            else if (_nationByMapIndex.TryGetValue(mapIndex, out var nation))
            {
                mapName = nation.MapName;
                tag = nation.Tag;
            }
            else continue;

            var text = (Simulation.SettingsCatalog.Flag("show_country_tags")
                ? mapName + " (" + tag + ")" : mapName).ToUpperInvariant();
            _lastLabelNames[mapIndex] = mapName;
            if (text.Length == 0) continue;
            var groupValid = _countryLabelGroups.TryGetValue(mapIndex, out var group) && IsInstanceValid(group);
            if (!groupValid)
            {
                RemoveCountryWord(mapIndex);
                _countryGroupGlyphs.Remove(mapIndex);
                _countryLabelCache.Remove(mapIndex);
            }
            if (!_countryGroupGlyphs.TryGetValue(mapIndex, out var existingGlyphs))
                existingGlyphs = Array.Empty<Label3D>();

            // One letter at a time, along the chord.
            //
            // The name used to be a single label with its horizontal scale stretched to fill
            // the country, which is not what an atlas does and does not look like one: it
            // makes the glyphs themselves wide, so RUSSIA came out as a smeared word rather
            // than a spaced one. Paradox tracks the letters apart and leaves their shapes
            // alone, and a letter placed on its own also gets its own tangent to the globe -
            // so the name curves with the planet instead of lying flat across it, and a
            // slanted baseline turns each letter rather than shearing the word.
            var longitudeDegreesPerCell = 360f / SourceEarthData.Width;
            var latitudeDegreesPerCell = 180f / SourceEarthData.Height;

            var centreLatitude = 90f - (anchor.CenterY + 0.5f) * latitudeDegreesPerCell;
            var centreLongitude = -180f + (WrapCell(anchor.CenterX, SourceEarthData.Width) + 0.5f) * longitudeDegreesPerCell;
            var latitudeRadians = Mathf.DegToRad(centreLatitude);

            // The chord in map cells, turned into a length on the globe. Longitude degrees
            // shrink with the cosine of latitude, which is why Norway's name is not the
            // width its pixel count suggests.
            var spanLongitudeDegrees = anchor.AxisX * anchor.HalfSpanPixels * longitudeDegreesPerCell;
            var spanLatitudeDegrees = -anchor.AxisY * anchor.HalfSpanPixels * latitudeDegreesPerCell;
            var halfSpanRadians = Mathf.DegToRad(Mathf.Sqrt(
                Mathf.Pow(spanLongitudeDegrees * Mathf.Cos(latitudeRadians), 2f) +
                spanLatitudeDegrees * spanLatitudeDegrees));
            var span = Mathf.Max(0.02f, GlobeRadius * halfSpanRadians * 2f);

            // How tall the letters may be: what the country has room for across the
            // baseline, and never so tall that they would spill over the edge of it.
            var thicknessDegrees = anchor.ThicknessPixels * latitudeDegreesPerCell;
            var roomForHeight = GlobeRadius * Mathf.DegToRad(thicknessDegrees) * 0.42f;

            var glyphCount = text.Length;

            // Size the letters first, then space them - not the other way round.
            //
            // Deriving the height from the spacing, and the spacing from "fill the whole
            // chord", is what scattered the first attempt: a thin country got tiny letters
            // flung from one end of itself to the other, because the width was fixed and the
            // height had to give. Height comes from the room across the baseline, spacing
            // follows from height, and if the word is then longer than the country the whole
            // thing shrinks together - which is what an atlas does with Liechtenstein.
            // Two ceilings, and the lower one wins: as tall as the country is thick across the
            // baseline, and as tall as filling the chord's length would allow. Using only the
            // first made continental names small - India had six times the width it was
            // using - and using only the second would write across countries too thin to
            // carry the letters.
            var fromSpan = span / Mathf.Max(1, glyphCount) / tracking;
            var height = Mathf.Clamp(Mathf.Min(roomForHeight, fromSpan) * countryScale, 0.010f, 0.340f);
            var advance = height * tracking;

            // Room for the glyph boxes at the ends, not only for their centres. n letters
            // at this advance occupy n advances of chord once the outer halves are counted,
            // so that is the constraint - and it is why names stopped ending in the sea.
            var widest = span / Mathf.Max(1, glyphCount);
            if (advance > widest)
            {
                advance = widest;
                height = advance / tracking;
            }
            var pixelSize = Mathf.Clamp(height / fontSize, 0.00016f, 0.00260f);

            var flatRotation = -Mathf.Atan2(anchor.AxisY, anchor.AxisX);
            // Width in font texels. A 15% stroke joins adjacent capitals when
            // the atlas is reduced to a phone display. Keep some light between them.
            // Thin lettering over bright terrain loses its outline to filtering.
            // Estimate the angular size once at layout rather than rebuilding
            // glyph meshes whenever the camera moves.
            var largeType = Mathf.SmoothStep(0.012f, 0.036f, height / GlobeRadius);
            var outline = Math.Max(2, (int)Mathf.Round(fontSize * Mathf.Lerp(0.128f, 0.085f, largeType)));

            // Differential skip: countries whose anchor/text/font/relief stayed identical avoid
            // touching any Label3D node (preventing Godot 3D text-mesh rebuild stalls).
            if (groupValid && _countryLabelCache.TryGetValue(mapIndex, out var cached) &&
                CountryLabelCacheMatches(in cached, in anchor, text, fontSize, outline, pixelSize,
                    countryFont, reliefDisplacement, hasReliefGrid, existingGlyphs.Length))
            {
                activeGroups.Add(mapIndex);
                for (var g = 0; g < cached.Glyphs.Length; g++)
                    _countryGlyphs.Add(cached.Glyphs[g]);
                _countryLabels.Add((mapIndex, group, cached.CenterNormal, anchor.Cells));
                continue;
            }

            // Defer remaining heavy Label3D text-mesh rebuilds cleanly across frames (<= 1.5 ms/frame).
            if (budgetExceeded ||
                (rebuiltCountries > 0 &&
                 System.Diagnostics.Stopwatch.GetElapsedTime(budgetClock).TotalMilliseconds >= Label3dFrameBudgetMs))
            {
                budgetExceeded = true;
                if (groupValid && _countryLabelCache.TryGetValue(mapIndex, out var prevCache))
                {
                    activeGroups.Add(mapIndex);
                    for (var g = 0; g < prevCache.Glyphs.Length; g++)
                        _countryGlyphs.Add(prevCache.Glyphs[g]);
                    _countryLabels.Add((mapIndex, group, prevCache.CenterNormal, anchor.Cells));
                }
                continue;
            }

            rebuiltCountries++;
            // Retain the glyph instances when names or borders change. Replacing every
            // Label3D at once overlaps old/new GPU resources with resized render targets,
            // which can exhaust D3D12's descriptor heap during a language/window switch.
            if (!groupValid)
            {
                group = new Node3D { Name = $"CountryLabel_{tag}", Visible = false };
                _countryLabelRoot.AddChild(group);
                _countryLabelGroups[mapIndex] = group;
                existingGlyphs = Array.Empty<Label3D>();
            }
            activeGroups.Add(mapIndex);

            anyCountryChanged = true;
            _countryAppliedVisible.Remove(mapIndex);
            _countryAppliedScale.Remove(mapIndex);
            _countryAppliedAlpha.Remove(mapIndex);
            _glyphBuildScratch.Clear();
            var usedGlyphs = 0;

            // Back into map cells: what share of the chord the word actually needs, centred
            // on the chord's own middle.
            var occupied = glyphCount <= 1 ? 0f : Mathf.Min(1f, advance * (glyphCount - 1) / Mathf.Max(0.0001f, span));
            var reachPixels = anchor.HalfSpanPixels * occupied;
            var startX = anchor.CenterX - anchor.AxisX * reachPixels;
            var startY = anchor.CenterY - anchor.AxisY * reachPixels;
            var stepX = glyphCount <= 1 ? 0f : anchor.AxisX * reachPixels * 2f / (glyphCount - 1);
            var stepY = glyphCount <= 1 ? 0f : anchor.AxisY * reachPixels * 2f / (glyphCount - 1);

            // Where every letter lands, worked out before any of them is built, because a
            // letter's heading comes from its neighbours rather than from itself.
            var footprintRadius = MathF.Max(height * 0.72f, advance * 0.65f);
            var glyphBaseRadius = SurfaceTextRadius + (_reliefDisplacement > 0.0001f ? 0.006f : 0f);
            var latitudes = new float[glyphCount];
            var longitudes = new float[glyphCount];
            var radii = new float[glyphCount];
            var points = new Vector3[glyphCount];
            for (var index = 0; index < glyphCount; index++)
            {
                var cellX = glyphCount <= 1 ? anchor.CenterX : startX + stepX * index;
                var cellY = glyphCount <= 1 ? anchor.CenterY : startY + stepY * index;
                latitudes[index] = Mathf.Clamp(90f - (cellY + 0.5f) * latitudeDegreesPerCell, -88f, 88f);
                longitudes[index] = -180f + (WrapCell(cellX, SourceEarthData.Width) + 0.5f) * longitudeDegreesPerCell;
                radii[index] = glyphBaseRadius + MaxReliefLiftAround(latitudes[index], longitudes[index], footprintRadius, flat: false);
            }
            if (_reliefDisplacement > 0.0001f && glyphCount > 1)
            {
                var smoothed = new float[glyphCount];
                for (var index = 0; index < glyphCount; index++)
                {
                    var prev = radii[Math.Max(0, index - 1)];
                    var cur = radii[index];
                    var next = radii[Math.Min(glyphCount - 1, index + 1)];
                    smoothed[index] = MathF.Max(cur, 0.25f * prev + 0.5f * cur + 0.25f * next);
                }
                radii = smoothed;
            }
            for (var index = 0; index < glyphCount; index++)
                points[index] = SurfacePoint(latitudes[index], longitudes[index], radii[index]);

            // The heading of the word, taken once at its middle. Every letter then turns to
            // the direction of the line it is standing on rather than to its own local east.
            //
            // That distinction is the whole of the fix. A tangent basis built from the local
            // east and north at each letter's own position looks right at the equator and
            // falls apart towards the poles, because meridians converge: at sixty degrees
            // north the same map-space direction points somewhere measurably different two
            // letters along. Sweden and Finland came out as fans of tilted letters. Carrying
            // one heading along the path and projecting it into each letter's tangent plane
            // keeps the word straight, and lets it curve with the planet the way an atlas
            // name does instead of shearing.
            var wordHeading = CountryLabelSurfaceBasis(
                latitudes[glyphCount / 2], longitudes[glyphCount / 2], anchor.AxisX, anchor.AxisY).X;

            var cachedGlyphs = new List<(Label3D Node, float Latitude, float Longitude, Basis SurfaceBasis, float FlatRotation, float FootprintRadius)>(glyphCount);
            var fillCol = CountryFillColour(0.88f);
            var outlineCol = CountryOutlineColour(CountryStrokeAlpha(0.88f));
            var wordPlan = PlanWord(text, countryFont, fontSize);
            var letterCount = 0;
            RemoveCountryWord(mapIndex);
            for (var index = 0; index < glyphCount; index++)
            {
                var character = text[index];
                if (character == ' ') continue;

                var latitude = latitudes[index];
                var longitude = longitudes[index];
                var position = points[index];

                // Prefer the direction the word is actually travelling here - the chord
                // between the neighbouring letters - and fall back to the shared heading at
                // the ends and for one-letter names.
                var heading = wordHeading;
                if (glyphCount > 1)
                {
                    var before = points[Math.Max(0, index - 1)];
                    var after = points[Math.Min(glyphCount - 1, index + 1)];
                    var along = after - before;
                    if (along.LengthSquared() > 0.0000001f) heading = along.Normalized();
                }

                var normal = position.Normalized();
                var baseline = (heading - normal * heading.Dot(normal));
                baseline = baseline.LengthSquared() > 0.0000001f ? baseline.Normalized() : wordHeading;
                var up = normal.Cross(baseline).Normalized();
                var surfaceBasis = new Basis(baseline, up, normal).Orthonormalized();

                if (wordPlan is not null)
                {
                    wordPlan[letterCount++] = new LetterPlacement
                    {
                        Art = _wordCharacters[character], Globe = position, Tangent = surfaceBasis,
                        Latitude = latitude, Longitude = longitude, Radius = footprintRadius
                    };
                    continue;
                }

                var isNew = usedGlyphs >= existingGlyphs.Length || !IsInstanceValid(existingGlyphs[usedGlyphs]);
                var glyph = isNew ? new Label3D { Name = $"Glyph{usedGlyphs}" } : existingGlyphs[usedGlyphs];
                usedGlyphs++;
                _glyphBuildScratch.Add(glyph);
                var chStr = character.ToString();
                if (!string.Equals(glyph.Text, chStr, StringComparison.Ordinal)) glyph.Text = chStr;
                if (glyph.FontSize != fontSize) glyph.FontSize = fontSize;
                if (!ReferenceEquals(glyph.Font, countryFont)) glyph.Font = countryFont;
                if (MathF.Abs(glyph.PixelSize - pixelSize) > 1e-6f) glyph.PixelSize = pixelSize;
                if (glyph.OutlineSize != outline) glyph.OutlineSize = outline;
                if (isNew)
                {
                    glyph.FixedSize = false;
                    glyph.Billboard = BaseMaterial3D.BillboardModeEnum.Disabled;
                    glyph.HorizontalAlignment = HorizontalAlignment.Center;
                    glyph.VerticalAlignment = VerticalAlignment.Center;
                    glyph.NoDepthTest = false;
                    glyph.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
                    glyph.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                    glyph.Modulate = fillCol;
                    glyph.OutlineModulate = outlineCol;
                }
                if (glyph.Position != position) glyph.Position = position;
                if (!glyph.Basis.IsEqualApprox(surfaceBasis)) glyph.Basis = surfaceBasis;
                if (glyph.GetParent() is null) group.AddChild(glyph);
                var tuple = (glyph, latitude, longitude, surfaceBasis, flatRotation, footprintRadius);
                _countryGlyphs.Add(tuple);
                cachedGlyphs.Add(tuple);
            }
            if (wordPlan is not null)
            {
                _wordShader ??= new Shader { Code = WordShader };
                _wordQuad ??= new QuadMesh { Size = Vector2.One };
                var word = new CountryWord(wordPlan, _wordShader, _wordQuad, pixelSize, flatRotation,
                    outline, fillCol, outlineCol);
                _countryWords.Add(mapIndex, word);
                foreach (var page in word.Pages) group.AddChild(page.Layer);
            }
            for (var index = usedGlyphs; index < existingGlyphs.Length; index++)
            {
                if (IsInstanceValid(existingGlyphs[index]))
                {
                    group.RemoveChild(existingGlyphs[index]);
                    existingGlyphs[index].QueueFree();
                }
            }
            if (existingGlyphs.Length == usedGlyphs)
            {
                for (var g = 0; g < usedGlyphs; g++) existingGlyphs[g] = _glyphBuildScratch[g];
                _countryGroupGlyphs[mapIndex] = existingGlyphs;
            }
            else
            {
                _countryGroupGlyphs[mapIndex] = _glyphBuildScratch.ToArray();
            }

            var center = LocalSurfaceLabelPoint(centreLatitude, centreLongitude, glyphBaseRadius, footprintRadius);
            var centerNormal = center.Normalized();
            _countryLabels.Add((mapIndex, group, centerNormal, anchor.Cells));
            _countryLabelCache[mapIndex] = new CountryLabelCacheEntry(
                anchor, text, fontSize, outline, pixelSize, countryFont,
                reliefDisplacement, hasReliefGrid, centerNormal, cachedGlyphs.ToArray());
        }
        if (budgetExceeded)
        {
            _deferredLabelAnchors = anchors;
            _deferredLabelNations = nations;
            _deferredLabelNamesStamp = namesStamp;
            RequestMapRedraw();
        }
        else
        {
            _deferredLabelAnchors = null;
            _deferredLabelNations = null;
            _staleCountryGroupsScratch.Clear();
            foreach (var id in _countryLabelGroups.Keys)
                if (!activeGroups.Contains(id)) _staleCountryGroupsScratch.Add(id);
            foreach (var id in _staleCountryGroupsScratch)
            {
                anyCountryChanged = true;
                var group = _countryLabelGroups[id];
                if (IsInstanceValid(group)) { _countryLabelRoot.RemoveChild(group); group.QueueFree(); }
                _countryLabelGroups.Remove(id);
                _countryWords.Remove(id);
                _countryGroupGlyphs.Remove(id);
                _countryLabelCache.Remove(id);
                _countryAppliedVisible.Remove(id);
                _countryAppliedScale.Remove(id);
                _countryAppliedAlpha.Remove(id);
            }
        }
        if (anyCountryChanged)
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
                var box = new Rect2(p.X - half, p.Y - half, half * 2f, half * 2f);
                if (view.Intersects(box)) _countryLetterBoxes.Add(box);
            }
        }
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

    private void UpdateCountryLabelVisibility(double delta = 0, int? snapPlayerMapIndex = null)
    {
        if (!ShouldRunCountryVisibilityThisFrame()) return;
        if (!CountryLabelsEnabled || !Simulation.WorldLayers.On("country_labels"))
        {
            if (_countryLabelRoot.Visible) _countryLabelRoot.Visible = false;
            _countryVisAllSettled = false;
            return;
        }
        if (_mapMode is StrategicMapMode.Terrain or StrategicMapMode.Relief)
        {
            if (_countryLabelRoot.Visible) _countryLabelRoot.Visible = false;
            _countryVisAllSettled = false;
            return;
        }

        if (_countryVisNeedsInitialSync)
            _countryVisAllSettled = false;

        var measure = _flatMap ? _flatZoom : _distance;
        if (!_mapLookAtlas)
        {
            var rootWant = _flatMap ? _flatZoom >= 0.85f : _distance >= 7.9f;
            if (_countryLabelRoot.Visible != rootWant) _countryLabelRoot.Visible = rootWant;
            if (!rootWant)
            {
                _countryVisAllSettled = false;
                return;
            }
        }
        else
        {
            var bandAny = MapLabelPriority.CountryTargetAlpha(true, _flatMap, measure, 100000, true, true);
            if (bandAny <= 0.005f && !AnyCountryAlphaVisible())
            {
                if (_countryLabelRoot.Visible) _countryLabelRoot.Visible = false;
                _countryVisAllSettled = false;
                return;
            }
            if (!_countryLabelRoot.Visible) _countryLabelRoot.Visible = true;
        }

        var playerMapIndex = snapPlayerMapIndex ?? (_campaign?.Player?.MapIndex ?? -1);
        var stateChanged = _countryVisCachedFlat != _flatMap ||
                           _countryVisCachedAtlas != _mapLookAtlas ||
                           _countryVisCachedMapMode != _mapMode ||
                           _countryVisCachedHighlight != _highlightedNation ||
                           _countryVisCachedPlayer != playerMapIndex;
        var measureTol = _flatMap ? 0.004f : 0.02f;
        var measureChanged = MathF.Abs(measure - _countryVisCachedMeasure) > measureTol;
        var camPos = _flatMap ? _countryVisCachedCamPos : _camera.GlobalPosition;
        var camChanged = !_flatMap && camPos.DistanceSquaredTo(_countryVisCachedCamPos) > 1e-6f;
        if (_countryVisAllSettled && !stateChanged && !measureChanged && (_flatMap || !camChanged))
            return;

        // Closer in than 1.7 the letters keep their places - spread across the country - and
        // grow no larger: at full size POLAND and UKRAINE ran into each other and out of their
        // borders. Smaller letters spaced wide are how an atlas names a country seen close.
        // Past the strategic view the globe's letters grow a little as it draws away, so the
        // names left on a whole hemisphere are still big enough to read.
        var glyphScale = _flatMap ? Math.Clamp(_flatZoom / 1.7f, 0.5f, 1f) : Math.Clamp(_distance / 16.5f, 1f, 1.3f);
        _countryGlyphScale = glyphScale;
        var minimumCells = _flatMap
            ? _flatZoom > 8.8f ? 26000 : _flatZoom > 6.2f ? 6500 : _flatZoom > 4.0f ? 1500 : _flatZoom > 2.6f ? 150 : 40
            : _distance > 11.5f ? 26000 : _distance > 9.5f ? 6500 : _distance > 7.4f ? 1500 : 150;
        var viewNormal = _flatMap ? Vector3.Zero : camPos.Normalized();
        var horizonThreshold = MathF.Max(CityHorizon(), _distance > 11.5f ? 0.72f : _distance > 9.5f ? 0.62f : _distance > 7.4f ? 0.50f : 0.38f);
        var rootBasis = _flatMap ? Basis.Identity : _countryLabelRoot.GlobalTransform.Basis;
        var stepDt = (float)Math.Max(0.016, delta);
        var atlasFill = _mapLookAtlas ? CountryFillColour(1f) : default;
        var atlasOutline = _mapLookAtlas ? CountryOutlineColour(1f) : default;
        var isMobileThreshold = Platform.PlatformProfile.Current?.IsMobile == true || CurrentShaderQualityTier() >= 0.5f;
        var modulateThreshold = isMobileThreshold ? 0.08f : 0.005f;
        var scaleVec = Vector3.One * glyphScale;
        var allSettled = true;

        foreach (var label in _countryLabels)
            if (IsInstanceValid(label.Node))
            {
                // Stored normals are globe-local. Use the label root's inherited
                // rotation before comparing with the camera; otherwise rotating the
                // globe leaves labels from the old hemisphere visible at its rim.
                var horizonOk = _flatMap || !MapOverlaySyncRules.IsBeyondGlobeHorizon(
                    ToNum(rootBasis * label.Normal), ToNum(viewNormal), horizonThreshold);
                if (!_mapLookAtlas)
                {
                    var visible = label.Cells >= minimumCells && horizonOk;
                    var wasClassicVisible = _countryAppliedVisible.TryGetValue(label.MapIndex, out var cv) && cv;
                    if (_countryVisNeedsInitialSync || wasClassicVisible != visible)
                    {
                        if (label.Node.Visible != visible) label.Node.Visible = visible;
                        _countryAppliedVisible[label.MapIndex] = visible;
                        if (wasClassicVisible != visible) _cityDirty = true;
                    }
                    if (visible) SyncVisibleCountryScale(label.MapIndex, glyphScale, scaleVec);
                    continue;
                }
                var priority = label.MapIndex == _highlightedNation || (playerMapIndex > 0 && label.MapIndex == playerMapIndex);
                var target = MapLabelPriority.CountryTargetAlpha(true, _flatMap, measure, label.Cells, priority, horizonOk);
                var prev = _countryAlphas.TryGetValue(label.MapIndex, out var current) ? current : 0f;
                var next = horizonOk ? MapLabelPriority.StepOpacity(prev, target, stepDt) : 0f;
                _countryAlphas[label.MapIndex] = next;
                if (horizonOk && MathF.Abs(next - target) > 0.002f) allSettled = false;
                var wasVisible = _countryAppliedVisible.TryGetValue(label.MapIndex, out var av) && av;
                var visibleAtlas = next > 0.01f;
                if (_countryVisNeedsInitialSync || wasVisible != visibleAtlas)
                {
                    if (label.Node.Visible != visibleAtlas) label.Node.Visible = visibleAtlas;
                    _countryAppliedVisible[label.MapIndex] = visibleAtlas;
                    if (wasVisible != visibleAtlas) _cityDirty = true;
                }
                if (!visibleAtlas) continue;

                var needScale = !_countryAppliedScale.TryGetValue(label.MapIndex, out var appliedScale) ||
                                MathF.Abs(glyphScale - appliedScale) > 0.02f;
                var appliedAlpha = _countryAppliedAlpha.TryGetValue(label.MapIndex, out var aa) ? aa : -1f;
                var atEndpoint = MathF.Abs(next - target) <= 0.005f && MathF.Abs(next - appliedAlpha) > 0.002f;
                var needModulate = !wasVisible || appliedAlpha < 0f || atEndpoint ||
                                   MathF.Abs(next - appliedAlpha) >= modulateThreshold;
                if ((needScale || needModulate) && _countryGroupGlyphs.TryGetValue(label.MapIndex, out var glyphs))
                {
                    var fillCol = needModulate ? atlasFill with { A = next } : default;
                    var outlineCol = needModulate ? atlasOutline with { A = CountryStrokeAlpha(next) } : default;
                    if (_countryWords.TryGetValue(label.MapIndex, out var word))
                    {
                        if (needScale) word.SetScale(glyphScale);
                        if (needModulate) word.Colour(fillCol, outlineCol);
                    }
                    for (var g = 0; g < glyphs.Length; g++)
                    {
                        var glyph = glyphs[g];
                        if (!IsInstanceValid(glyph)) continue;
                        if (needScale) glyph.Scale = scaleVec;
                        if (needModulate)
                        {
                            glyph.Modulate = fillCol;
                            glyph.OutlineModulate = outlineCol;
                        }
                    }
                    if (needScale) _countryAppliedScale[label.MapIndex] = glyphScale;
                    if (needModulate) _countryAppliedAlpha[label.MapIndex] = next;
                }
            }

        _countryVisCachedFlat = _flatMap;
        _countryVisCachedAtlas = _mapLookAtlas;
        _countryVisCachedMapMode = _mapMode;
        _countryVisCachedHighlight = _highlightedNation;
        _countryVisCachedPlayer = playerMapIndex;
        _countryVisCachedMeasure = measure;
        _countryVisCachedCamPos = camPos;
        _countryVisAllSettled = allSettled;
        _countryVisNeedsInitialSync = false;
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
