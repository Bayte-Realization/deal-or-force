using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce;
using DealOrForce.Simulation;

/// <summary>
/// Headless invariants for Wave 2 typography, priority ordering, smooth collision fade,
/// worker-thread major river label anchors, and Forward+-only tabletop atmosphere gating.
/// Run: FormableTests --map-labels-only
/// </summary>
static class MapLabelPriorityTests
{
    private static int _passed;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("map labels: " + label);
        _passed++;
        Console.WriteLine("PASS map labels: " + label);
    }

    public static void Run()
    {
        _passed = 0;
        Ordering();
        CollisionAvoidance();
        CityNameAttachment();
        CountryVisibilityAtHorizon();
        ZoomBands();
        OpacitySteps();
        CountryNameWrapping();
        MapScripts();
        JoinedNames();
        NearbyLabels();
        ProjectionEdges();
        RiverAnchorsAndLocalization();
        LiveGeographicNames();
        RendererAtmosphere();
        LabelColours();
        MapPresentationContracts();
        Console.WriteLine($"map labels: {_passed} PASS");
    }

    private static void MapScripts()
    {
        foreach (var text in new[] { "भारत", "चीन", "भारत (IND)", "हिन्दुस्तान", "A\u0301", "\U0002000B" })
            Check(JoinedMapWords.NeedsShaping(text), $"keep joined letters in {text}");
        foreach (var text in new[] { "Россия", "Türkiye", "DENMARK", "中国", "Ä" })
            Check(!JoinedMapWords.NeedsShaping(text), $"simple lettering in {text}");
        Check(JoinedMapWords.Spacing("中国", .86f) > 1f && JoinedMapWords.Spacing("DEUTSCHLAND", .86f) == .86f,
            "full-width characters have room for the outline without spreading Latin letters");
    }

    private static void JoinedNames()
    {
        const string caption = "भारत चीन (IND)";
        var name = new JoinedMapWords(caption, .86f, part => part.Length * .64f);
        var plan = Fit(name.Cells);
        var seen = new List<string>();
        for (int i = 0; i < name.Cells.Length; i++)
        {
            if (!name.DrawAt(seen.Count, i)) continue;
            var (first, last) = plan.Line(i, name.Cells.Length);
            Check(i >= first && i <= last && name.Cells[i] != ' ', "each shaped name is centred within a line");
            seen.Add(name.Words[seen.Count].Text);
        }
        Check(string.Join(" ", seen) == caption, "the native renderer receives complete words and the country tag");
        Check(new JoinedMapWords("भारत", .86f, _ => float.NaN).Words.Length == 1, "an unavailable face retains the source word");
    }

    private static void LiveGeographicNames()
    {
        var previous = Loc.Language;
        try
        {
            var city = new CityDefinition { Id = "tokyo_jpn", Name = "Tokyo" };
            var region = new ScenarioState { Id = "ru_alt", Name = "Altai Krai" };
            Loc.Language = "russian";
            Check(city.DisplayName == "Токио" && region.DisplayName == "Алтайский край",
                "map names use the active language at both scales");
            int checksum = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2048; ++i)
                checksum += city.DisplayName.Length + region.DisplayName.Length;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Check(checksum > 0 && allocated < 4096, $"warm geographic lookups reuse their keys ({allocated} bytes)");
            Loc.Language = "english";
            Check(city.DisplayName == "Tokyo" && region.DisplayName != "Алтайский край",
                "the key cache never freezes a translation");
            city.Id = "qa_no_key";
            region.Id = "qa_key";
            region.Name = "A renamed region";
            city.Name = "Rebuilt";
            Loc.Language = "russian";
            Check(city.DisplayName == "Rebuilt" && region.DisplayName == "A renamed region",
                "reusing an editor row with another same-length ID drops the previous key");
        }
        finally { Loc.Language = previous; }
    }

    private static void Ordering()
    {
        var capitals = new[] { 10, 25, 42 };
        var playerCities = new HashSet<int> { 7, 19 };
        var ordered = MapLabelPriority.OrderCityCandidates(
            capitals, playerCapital: 42, selectedCapital: 25, candidateLimit: 50,
            index => playerCities.Contains(index));

        Check(ordered[0] == 42 && ordered[1] == 25 && ordered[2] == 10,
            "player capital and selected capital lead other national capitals");
        var p7 = ordered.IndexOf(7);
        var p19 = ordered.IndexOf(19);
        var p0 = ordered.IndexOf(0);
        Check(p7 > 2 && p19 > p7 && p0 > p19,
            "player and selected nation cities take precedence over generic cities while keeping catalog order");
        Check(ordered.Distinct().Count() == ordered.Count,
            "priority ordering emits no duplicate city index");
    }

    private static void CollisionAvoidance()
    {
        var taken = new List<LabelBox>();
        var stars = new List<(float X, float Y, int Key)> { (300f, 200f, 10) };

        var firstSide = MapLabelPriority.SolveSide(300f, 200f, 10f, 80f, 14f, taken, stars, selfKey: 10, out var box1);
        Check(firstSide == 1, "uncontested priority capital claims right side first");
        taken.Add(box1);

        // Rival city west of box1 whose rightward label would collide must flip cleanly left (-1).
        var rivalSide = MapLabelPriority.SolveSide(280f, 200f, 8f, 70f, 14f, taken, stars, selfKey: 99, out var box2);
        Check(rivalSide == -1 && !box2.Intersects(box1),
            "colliding lower-priority label moves to a non-overlapping side");
        taken.Add(box2);

        // Fill left/above/below around (300, 200) and verify box rejection returns 0 cleanly.
        taken.Add(new LabelBox(180f, 140f, 240f, 120f));
        var crowded = MapLabelPriority.SolveSide(300f, 200f, 8f, 60f, 14f, taken, stars, selfKey: 105, out _);
        Check(crowded == 0, "fully crowded spot yields cleanly (returns 0)");
        Check(MapLabelPriority.CollidesWithAny(new LabelBox(290f, 195f, 70f, 18f), taken) &&
              !MapLabelPriority.CollidesWithAny(new LabelBox(500f, 400f, 70f, 18f), taken),
            "region collision detector yields when overlapping _cityTaken boxes and clears open ground");
    }

    private static void CityNameAttachment()
    {
        // Prague at phone scale. The country crosses the star, a neighbouring
        // name blocks the upper right, and only the upper left corner is free.
        var prague = new CityNameLayout(10f, 23f, 10f);
        var occupied = new[] { new LabelBox(-68f, -9f, 130f, 46f), new LabelBox(9f, -48f, 60f, 44f) };
        var choices = Enumerable.Range(0, CityNameLayout.WithCorners).Select(i => prague.Candidate(i, 2f)).ToArray();
        var free = choices.Where(box => !MapLabelPriority.CollidesWithAny(box, occupied)).ToArray();
        Check(free.Length == 1 && free[0].Y == -32f && free[0].X + free[0].Width >= 0f,
            "a crowded capital can lean left above the star without skipping a line");
        Check(choices.All(box => MathF.Abs(DistanceFromMark(box) - 12f) < .001f),
            "every capital position keeps the outlined name two pixels beyond the ring");
        Check(choices[0].X == 12f && choices[1].X + choices[1].Width == -12f,
            "unobstructed capital names prefer right, then left, at the same distance");
        Check(choices.All(box => box.Intersects(new LabelBox(-70f, -33f, 140f, 66f))),
            "a fully occupied neighbourhood leaves no detached fallback beyond the country");
        var retry = Enumerable.Range(0, choices.Length)
            .Select(i => CityNameLayout.Slot(i, 5, choices.Length)).ToArray();
        Check(retry.SequenceEqual(new[] { 5, 0, 1, 2, 3, 4, 6, 7, 8, 9, 10, 11 }),
            "small pans try the previous free corner first and test each other position once");
        Check(CityNameLayout.Slot(0, 5, CityNameLayout.CardinalCount) == 0,
            "a former capital ignores a corner outside the ordinary city positions");
    }

    private static float DistanceFromMark(LabelBox box)
    {
        float x = Math.Clamp(0f, box.X, box.X + box.Width);
        float y = Math.Clamp(0f, box.Y, box.Y + box.Height);
        return MathF.Sqrt(x * x + y * y);
    }

    private static CountryLetterPlan Fit(string text, bool wrap = true, float clear = 60) =>
        CountryLetterPlan.Fit(text, .72f, .32f, 65, clear, .0052f, .86f, 1f, 64, wrap ? 3 : 1);

    private static void CheckWrappedName(string name)
    {
        var plan = Fit(name);
        Check(plan.Break >= 0 && name[plan.Break] == ' ' && name[plan.Break + 1] != '(' &&
            plan.Height >= Fit(name, false).Height * 1.22f, name + " breaks between whole words");
        CheckLetterPositions(name, plan);
    }

    private static void CheckLetterPositions(string name, CountryLetterPlan plan)
    {
        var first = plan.Centre(0, name.Length, 0, 32, 1, 0);
        var last = plan.Centre(name.Length - 1, name.Length, 0, 32, 1, 0);
        Check(first.Y < 32 && last.Y > 32 && first.X > -54 && last.X < 54 &&
            plan.Line(plan.Break - 1, name.Length).Last == plan.Break - 1 &&
            plan.Line(plan.Break + 1, name.Length).First == plan.Break + 1,
            "end letters stay on their own baselines");
        var cells = Enumerable.Repeat((ushort)1, 128 * 64).ToArray();
        ushort[] owners = { 0, 21, 22 };
        bool Fits() => plan.FitsGround(name, 21, 128, 64, cells, owners, 0, 32, 1, 0);
        Check(Fits(), "both lines cross the date line together");
        cells[(int)MathF.Round(first.Y) * 128 + (128 + (int)MathF.Round(first.X)) % 128] = 2;
        Check(!Fits(), "a neighbouring country under one letter rejects both lines");
    }

    private static void CountryNameWrapping()
    {
        foreach (var name in new[] { "ISLAMIC REPUBLIC OF MALI", "ИСЛАМСКАЯ РЕСПУБЛИКА МАЛИ",
                     "FEDERAL MILITARY GOVERNMENT OF NIGERIA", "UNITED STATES OF AMERICA (USA)" })
            CheckWrappedName(name);
        Check(Fit("FEDERAL MILITARY GOVERNMENT OF NIGERIA").Lines == 3 &&
            Fit("ISLAMIC REPUBLIC OF MALI").Lines == 3, "long names use the third line only with enough room");
        Check(Fit("NETHERLANDS").Break < 0 && Fit("BRASIL (BRA)").Break < 0 &&
            Fit("ISLAMIC REPUBLIC OF MALI", clear: 4).Break < 0, "single words, tags and thin coasts");
    }

    private static void NearbyLabels()
    {
        RegionalInk();
        foreach (var flat in new[] { false, true }) CheckNearbyProjection(flat);
    }

    private static void RegionalInk()
    {
        float Ink(float em, int lines) => MapLabelPriority.RegionalCountryInk(.9f, em, lines, false);
        Check(Ink(3f, 1) > .01f && Ink(3f, 1) < Ink(6f, 2) && Ink(6f, 2) < Ink(6f, 1),
            "tiny country labels remain visible with a softer outline on multiple lines");
        Check(Ink(8f, 1) == .9f && Ink(9f, 3) == .9f &&
              MapLabelPriority.RegionalCountryInk(.9f, 2f, 2, true) == .9f,
            "readable, selected and player country labels keep their full target");
        Check(MapLabelPriority.RegionalCountryInk(0f, 8f, 2, false) == 0f &&
              MapLabelPriority.RegionalCountryInk(.011f, 2f, 3, false) == .011f,
            "regional ink never introduces or hides a name at the visibility threshold");
    }

    private static void CheckNearbyProjection(bool flat)
    {
        var near = flat ? .7f : 7f;
        var far = flat ? 5f : 13f;
        float Alpha(float zoom, float em) => MapLabelPriority.NearbyCountryAlpha(flat, zoom, em, false);
        Check(Alpha(near, 14f) > .85f && Alpha(near, 38f) == 0 && Alpha(near, 3f) == 0 &&
            Alpha(far, 15f) == 0 && Alpha(flat ? .25f : 5.4f, 12f) == 0, "only small, readable countries stay in close");
        CheckCityScale(flat, near, far);
    }

    private static void CheckCityScale(bool flat, float near, float far)
    {
        float Scale(float zoom) => MapLabelPriority.CityLetterScale(flat, zoom, 12.5f);
        Check(Scale(near) == 1 && Scale(far) < .85f && Scale(far) * 12.5f >= 10f &&
            MapLabelPriority.CityLetterScale(flat, far, 9f) == 1f, "city size follows zoom and respects small custom type");
        Check(Enumerable.Range(0, 100).All(i => Scale(near + (far - near) * i / 100) >=
            Scale(near + (far - near) * (i + 1) / 100)), "no jumps back up on a zoom out");
    }

    private static void ProjectionEdges()
    {
        Check(MapLabelPriority.FitsViewport(new LabelBox(10, 4, 70, 20), 100, 40) &&
            !MapLabelPriority.FitsViewport(new LabelBox(35, 4, 70, 20), 100, 40) &&
            !MapLabelPriority.FitsViewport(new LabelBox(4, -1, 70, 20), 100, 40),
            "try another side when the city name would be clipped");
        float disc = MapLabelPriority.GlobeScreenRadius(3, 5, 1f / 400);
        Check(Math.Abs(disc - 300) < .001f, "perspective limb projects at the tangent");
        Check(MapLabelPriority.FitsGlobe(new(705, 344, 110, 32), 1080, 720, disc) &&
            !MapLabelPriority.FitsGlobe(new(811, 344, 110, 32), 1080, 720, disc),
            "a city near the eastern limb can use its inward side");
        Check(!MapLabelPriority.FitsGlobe(new(267, 200, 80, 20), 1080, 720, disc) &&
            !MapLabelPriority.FitsGlobe(new(470, 638, 116, 22), 1080, 720, disc) &&
            MapLabelPriority.FitsGlobe(new(470, 638, 116, 22), 1080, 720, float.PositiveInfinity),
            "reject a corner in space in either hemisphere without constraining a flat map");
    }

    private static void CountryVisibilityAtHorizon()
    {
        foreach (bool atlas in new[] { false, true })
        foreach (bool flat in new[] { false, true })
        foreach (int area in new[] { 180, 1156, 2232, 7028, 11756, 20656 })
        {
            float At(float zoom, bool facing) => MapLabelPriority.CountryTargetAlpha(atlas, flat, zoom, area, false, facing);
            float regional = At(flat ? 2.8f : 9f, true);
            float far = flat ? 11.5f : 24f;
            Check(regional > .5f && At(far, true) >= regional && At(far, false) == 0,
                $"country stays visible to the horizon atlas={atlas} flat={flat} cells={area}");
        }
    }

    private static void ZoomBands()
    {
        // Classic stays binary; atlas adds smooth band ramp and reveals mid-zoom regions + rivers.
        Check(MapLabelPriority.CountryTargetAlpha(false, false, 12.5f, 30000, false, true) == 1f &&
              MapLabelPriority.CountryTargetAlpha(false, false, 7.0f, 30000, false, true) == 0f,
            "classic country labels preserve exact binary distance threshold");
        Check(MapLabelPriority.RegionTargetAlpha(false, false, 8.5f, 5000, true) == 0f &&
              MapLabelPriority.RegionTargetAlpha(true, false, 8.5f, 5000, true) > 0.5f &&
              MapLabelPriority.RegionTargetAlpha(true, false, 16.0f, 5000, true) == 0f &&
              MapLabelPriority.RegionTargetAlpha(true, false, 5.2f, 5000, true) == 0f,
            "region labels are atlas-only and strictly confined to the mid-zoom band");

        var riverMid = MapLabelPriority.RiverTargetAlpha(true, false, 8.5f, rank: 2, horizonVisible: true);
        var riverFar = MapLabelPriority.RiverTargetAlpha(true, false, 15.0f, rank: 2, horizonVisible: true);
        Check(riverMid > 0.6f && riverFar == 0f &&
              MapLabelPriority.RiverTargetAlpha(false, false, 8.5f, rank: 2, horizonVisible: true) == 0f,
            "major rivers show in atlas near+mid zoom and stay off in classic/far view");
    }

    private static void OpacitySteps()
    {
        var alpha = 0f;
        for (var frame = 0; frame < 20; frame++)
        {
            var next = MapLabelPriority.StepOpacity(alpha, 0.90f, 0.016f);
            Check(next >= alpha && next <= 0.90f, $"opacity step {frame} converges monotonically without overshoot");
            alpha = next;
        }
        Check(alpha > 0.899f, "fade reaches target smoothly within ~0.3s");
    }

    private static void RiverAnchorsAndLocalization()
    {
        HydrologyCatalog.ResetCatalog();
        var anchors = RiverLabelLayout.BuildAnchors(HydrologyCatalog.RiverFeatures);
        Check(anchors.Count >= 60, $"worker river layout extracted major world rivers ({anchors.Count})");
        var keys = new HashSet<string>(anchors.Select(a => a.Key), StringComparer.OrdinalIgnoreCase);
        Check(keys.Count == anchors.Count, "multi-segment Natural Earth reaches deduplicate cleanly to 1 anchor per river");
        foreach (var major in new[] { "nile", "amazonas", "danube", "rhine", "dnieper", "volga", "mississippi", "yangtze" })
            Check(keys.Contains(major), $"major river present and deduplicated: {major}");

        Check(anchors.All(a => a.AxisX >= -0.051f && float.IsFinite(a.Latitude) && float.IsFinite(a.Longitude)),
            "every river anchor keeps upright reading orientation and finite coordinates");

        var prevLang = Loc.Language;
        try
        {
            Loc.ResetCatalog();
            Loc.Language = "english";
            var danubeEn = anchors.First(a => a.Key == "danube").DisplayName;
            var yellowEn = anchors.First(a => a.Key == "yellow").DisplayName;
            Loc.Language = "russian";
            var danubeRu = anchors.First(a => a.Key == "danube").DisplayName;
            var yellowRu = anchors.First(a => a.Key == "yellow").DisplayName;
            Check(danubeEn == "Danube" && yellowEn == "Yellow River" &&
                  danubeRu == "Дунай" && yellowRu == "Хуанхэ",
                "major rivers resolve crisp localized names in both English and Russian");
        }
        finally
        {
            Loc.Language = prevLang;
        }
    }

    private static void RendererAtmosphere()
    {
        var fpAtlas = MapLabelPriority.AtmospherePolish(true, "forward_plus", 0.38f);
        var compatAtlas = MapLabelPriority.AtmospherePolish(true, "gl_compatibility", 0.38f);
        var mobileAtlas = MapLabelPriority.AtmospherePolish(true, "mobile", 0.38f);
        var fpClassic = MapLabelPriority.AtmospherePolish(false, "forward_plus", 0.38f);

        Check(fpAtlas.WarmLampRim && fpAtlas.RimWarmth > 0f && fpAtlas.VignetteWarmth > 0f,
            "Forward+ + atlas activates warm tabletop NW lamp rim and atlas vignette");
        Check(!compatAtlas.WarmLampRim && compatAtlas.RimWarmth == 0f && compatAtlas.VignetteWarmth == 0f &&
              !mobileAtlas.WarmLampRim && !fpClassic.WarmLampRim && fpClassic.VignetteStrength == 0.38f,
            "Compatibility, Mobile, and Classic retain classic rim & vignette identically");
    }

    private static void LabelColours()
    {
        InterfaceSkin.ResetCatalog();
        var fill = LinearColour.FromHex(MapLook.ColourHex("map.look_label_fill"), default);
        var cap = LinearColour.FromHex(MapLook.ColourHex("map.look_capital_fill"), default);
        var outline = LinearColour.FromHex(MapLook.ColourHex("map.look_label_outline"), default);
        Check(MapLook.Luminance(fill) > 0.65f && MapLook.Luminance(outline) < 0.02f &&
              cap.R > 0.85f && cap.B > 0.60f,
            "atlas label colours keep high paper-on-ink legibility without saturated yellow-gold");
    }

    private static void MapPresentationContracts()
    {
        var root = Path.Combine(GameDataLoader.DataFolder(), "..", "Scripts", "gfx");
        var globe = File.ReadAllText(Path.Combine(root, "GlobePresentation.cs"));
        var globeFiles = Directory.GetFiles(root, "GlobePresentation*.cs");
        Array.Sort(globeFiles, StringComparer.Ordinal);
        var globeAll = string.Concat(Array.ConvertAll(globeFiles, File.ReadAllText));
        var cities = File.ReadAllText(Path.Combine(root, "GlobeCities.cs"));
        var ordering = File.ReadAllText(Path.Combine(root, "GlobeCityOrder.cs"));
        var regions = File.ReadAllText(Path.Combine(root, "GlobeRegionLabels.cs"));
        var layout = File.ReadAllText(Path.Combine(root, "GlobeRegionLayout.cs"));
        var atmo = File.ReadAllText(Path.Combine(root, "GlobeAtmosphere.cs"));
        Check(globeAll.Contains("BuildRegionAnchorsDownsampled") && globeAll.Contains("RiverLabelLayout.BuildAnchors"),
            "region and river anchors build on worker threads inside BuildPoliticalMap");
        var cityAt = ordering.IndexOf("PlaceCity(index, ref pass, out var room)", StringComparison.Ordinal);
        Check(cities.Contains("PlaceOrderedAtlasCities(ref pass") && ordering.Contains("MapLabelPriority.OrderCityCandidates") &&
              cityAt >= 0 && ordering.IndexOf("PlaceRivers(ref pass)", StringComparison.Ordinal) > cityAt,
            "city placement follows priority order and gives rivers lowest collision priority");
        CheckRegionPriority();
        CheckAtmosphereMoods(atmo);

        bool CitiesFirst(string file)
        {
            var code = File.ReadAllText(Path.Combine(root, file));
            var city = code.IndexOf("UpdateCityLabels(", StringComparison.Ordinal);
            return city >= 0 && code.IndexOf("UpdateRegionLabels(", StringComparison.Ordinal) > city;
        }
        void CheckRegionPriority()
        {
            Check(globe.Contains("SyncCameraLockedMapOverlays(delta, snap)") &&
                  CitiesFirst("GlobeOverlaySync.cs") && CitiesFirst("GlobePresentation.Sync.cs") &&
                  CitiesFirst("GlobeCampaignEntryFlush.cs") &&
                  regions.Contains("PlaceRegionNames(pass)") && regions.Contains("in _cityTaken)") &&
                  layout.Contains("in _cityTaken)") && layout.Contains("!_placedCityNames.Contains("),
                "camera, campaign and entry place regions after city positions and names");
        }
    }

    private static void CheckAtmosphereMoods(string atmo)
    {
        var fpRealistic = MapLabelPriority.AtmospherePolishForMood("realistic", "forward_plus", 0.38f);
        var compatRealistic = MapLabelPriority.AtmospherePolishForMood("realistic", "gl_compatibility", 0.38f);
        var fpPaper = MapLabelPriority.AtmospherePolishForMood("paper", "forward_plus", 0.38f);
        Check(fpRealistic.RayleighMieHalo && !fpRealistic.MuteSpaceRim &&
              !compatRealistic.RayleighMieHalo &&
              fpPaper.MuteSpaceRim && !fpPaper.RayleighMieHalo,
            "mood atmosphere gating activates Rayleigh/Mie halo on Forward+ realistic and mutes space rim on paper");
        Check(atmo.Contains("MapLabelPriority.AtmospherePolishForMood("),
            "atmosphere rim uses mood-aware Forward+ gating");
    }
}
