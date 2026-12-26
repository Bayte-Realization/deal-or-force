using System;
using System.Collections.Generic;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class GlobePresentation
{
    // One instance per letter, one draw per atlas page in each name. The font server owns the MSDF
    // page for as long as the font is alive. Complex shaping keeps
    // the regular Label3D path. A name is never split between both renderers.
    private readonly Dictionary<int, CountryWord> _countryWords = new();
    private readonly Dictionary<char, AtlasGlyph> _wordCharacters = new();
    private Shader _wordShader;
    private QuadMesh _wordQuad;
    private Font _wordFont;
    private int _wordFontSize;
    private int _wordFontRevision = -1;
    private bool? _wordBatchEnabled;

    private const string WordShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled, fog_disabled;

        uniform sampler2D letters : filter_linear, repeat_disable;
        uniform vec2 field;
        uniform vec4 ink : source_color;
        uniform vec4 stroke : source_color;
        uniform float edge;

        void vertex() {
            UV = INSTANCE_CUSTOM.xy + UV * INSTANCE_CUSTOM.zw;
        }

        void fragment() {
            vec3 rgb = texture(letters, UV).rgb;
            float sd = max(min(rgb.r, rgb.g), min(max(rgb.r, rgb.g), rgb.b)) - 0.5;
            vec2 span = field / max(fwidth(UV), vec2(0.0000001));
            float px = max(1.0, 0.5 * (span.x + span.y));
            float face = clamp(sd * px + 0.5, 0.0, 1.0) * ink.a;
            // A filtered atlas border is at -0.5. Reserve the half-pixel
            // antialias fringe even at small sizes, so quads never show through.
            // A long country name must retain spaces between strokes at close zoom.
            float outline_px = min(min(2.0, edge * px), max(0.0, 0.5 * (px - 1.0)));
            float rim = clamp(sd * px + outline_px + 0.5, 0.0, 1.0) * stroke.a * (1.0 - face);
            float coverage = face + rim;
            ALBEDO = (ink.rgb * face + stroke.rgb * rim) / max(coverage, 0.00001);
            ALPHA = coverage;
        }
        """;

    private readonly record struct AtlasGlyph(Rid Page, Rect2 UV, Vector2 Size, Vector2 Offset,
        Vector2 Field, float Edge);

    private struct LetterPlacement
    {
        public int Surface, Slot;
        public AtlasGlyph Art;
        public Vector3 Globe, Flat;
        public Basis Tangent;
        public float Latitude, Longitude, Radius;
    }

    private sealed class WordPage
    {
        internal readonly MultiMeshInstance3D Layer;
        internal readonly MultiMesh Instances;
        internal readonly ShaderMaterial Material;

        internal WordPage(AtlasGlyph glyph, int count, Shader shader, QuadMesh quad, int outline)
        {
            Material = new ShaderMaterial { Shader = shader };
            Material.SetShaderParameter("field", glyph.Field);
            Material.SetShaderParameter("edge", Math.Min(.17f, glyph.Edge * outline));
            RenderingServer.MaterialSetParam(Material.GetRid(), "letters", glyph.Page);
            Instances = new MultiMesh
            {
                Mesh = quad, TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseCustomData = true, InstanceCount = count
            };
            Layer = new MultiMeshInstance3D
            {
                Name = "CountryWord", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = Material, Multimesh = Instances
            };
        }
    }

    private sealed class CountryWord
    {
        internal readonly LetterPlacement[] Letters;
        internal readonly WordPage[] Pages;
        internal readonly float PixelSize;
        internal readonly Basis FlatBasis;
        internal float GlyphScale = 1;
        internal bool IsFlat;
        internal Color Fill, Border;

        internal CountryWord(LetterPlacement[] letters, Shader shader, QuadMesh quad,
            float pixelSize, float rotation, int outline, Color fill, Color border)
        {
            Letters = letters;
            PixelSize = pixelSize;
            FlatBasis = new Basis(Vector3.Back, rotation);
            var first = new List<AtlasGlyph>();
            var counts = new List<int>();
            foreach (ref var letter in letters.AsSpan())
            {
                var page = 0;
                while (page < first.Count && first[page].Page != letter.Art.Page) page++;
                if (page == first.Count)
                {
                    first.Add(letter.Art);
                    counts.Add(0);
                }
                letter.Surface = page;
                letter.Slot = counts[page]++;
            }
            Pages = new WordPage[first.Count];
            for (var i = 0; i < first.Count; i++)
                Pages[i] = new WordPage(first[i], counts[i], shader, quad, outline);
            foreach (ref readonly var letter in letters.AsSpan())
            {
                var uv = letter.Art.UV;
                Pages[letter.Surface].Instances.SetInstanceCustomData(letter.Slot,
                    new Color(uv.Position.X, uv.Position.Y, uv.Size.X, uv.Size.Y));
            }
            Colour(fill, border);
            SetScale(1, true);
        }

        internal void Colour(Color fill, Color border)
        {
            foreach (var page in Pages)
            {
                if (Fill != fill) page.Material.SetShaderParameter("ink", fill);
                if (Border != border) page.Material.SetShaderParameter("stroke", border);
            }
            Fill = fill;
            Border = border;
        }

        internal void SetScale(float scale, bool force = false)
        {
            if (!force && MathF.Abs(GlyphScale - scale) <= .02f) return;
            GlyphScale = scale;
            for (var i = 0; i < Letters.Length; i++) Place(i);
        }

        internal void Place(int index)
        {
            ref readonly var letter = ref Letters[index];
            var placement = IsFlat ? FlatBasis : letter.Tangent;
            var center = IsFlat ? letter.Flat : letter.Globe;
            var size = letter.Art.Size * (PixelSize * GlyphScale);
            var offset = letter.Art.Offset * (PixelSize * GlyphScale);
            var basis = new Basis(placement.X * size.X, placement.Y * size.Y, placement.Z);
            var point = center + placement.X * offset.X + placement.Y * offset.Y;
            Pages[letter.Surface].Instances.SetInstanceTransform(letter.Slot, new Transform3D(basis, point));
        }
    }

    private AtlasGlyph FindAtlasGlyph(char letter, Font font, int size)
    {
        if (_wordCharacters.TryGetValue(letter, out var glyph)) return glyph;
        var server = TextServerManager.GetPrimaryInterface();
        var key = new Vector2I(size, 0);
        foreach (Rid fontId in font.GetRids())
        {
            if (!server.FontHasChar(fontId, letter)) continue;
            if (!server.FontIsMultichannelSignedDistanceField(fontId)) break;
            var code = server.FontGetGlyphIndex(fontId, size, letter, 0);
            if (code == 0) break;
            server.FontRenderGlyph(fontId, key, code);
            var page = server.FontGetGlyphTextureRid(fontId, key, code);
            var pageSize = server.FontGetGlyphTextureSize(fontId, key, code);
            var rect = server.FontGetGlyphUVRect(fontId, key, code);
            var field = (float)server.FontGetMsdfPixelRange(fontId);
            var em = (float)server.FontGetMsdfSize(fontId);
            if (!page.IsValid || pageSize.X <= 0 || pageSize.Y <= 0 || !rect.HasArea() || em <= 0 || field <= 0) break;
            var extent = server.FontGetGlyphSize(fontId, key, code);
            var origin = server.FontGetGlyphOffset(fontId, key, code) + extent * .5f;
            var advance = server.FontGetGlyphAdvance(fontId, size, code);
            var baseline = (float)((server.FontGetDescent(fontId, size) - server.FontGetAscent(fontId, size)) * .5);
            var offset = new Vector2(origin.X - advance.X * .5f, baseline - origin.Y);
            if (!extent.IsFinite() || extent.X <= 0 || extent.Y <= 0 || !offset.IsFinite()) break;
            glyph = new(page, new Rect2(rect.Position / pageSize, rect.Size / pageSize), extent, offset,
                new Vector2(field, field) / pageSize, em / (size * field));
            break;
        }
        _wordCharacters.Add(letter, glyph);
        return glyph;
    }

    private LetterPlacement[] PlanWord(string text, Font font, int size)
    {
        _wordBatchEnabled ??= System.Environment.GetEnvironmentVariable("DOF_LABEL_BATCH") == "1" &&
            DisplayServer.GetName() != "headless";
        if (!_wordBatchEnabled.Value || font is null || text.Length < 2) return null;
        if (font != _wordFont || size != _wordFontSize || _wordFontRevision != PresentationFonts.Revision)
        {
            _wordFont = font;
            _wordFontSize = size;
            _wordFontRevision = PresentationFonts.Revision;
            _wordCharacters.Clear();
        }
        var count = 0;
        foreach (var ch in text)
        {
            if (ch == ' ') continue;
            // Do not change text behavior for compound characters, missing fonts
            // or alternate shaping. Native labels are the general path.
            if (ch > '\u052f' || char.IsControl(ch) || ch is >= '\u0300' and <= '\u036f') return null;
            var glyph = FindAtlasGlyph(ch, font, size);
            if (!glyph.Page.IsValid) return null;
            count++;
        }
        return count >= 2 ? new LetterPlacement[count] : null;
    }

    private void RemoveCountryWord(int id)
    {
        if (!_countryWords.Remove(id, out var word)) return;
        foreach (var page in word.Pages)
        {
            if (!IsInstanceValid(page.Layer)) continue;
            page.Layer.Hide();
            page.Layer.QueueFree();
        }
    }

    private void ReprojectWords(bool flat, bool invalidate)
    {
        foreach (var word in _countryWords.Values)
        {
            var changed = invalidate || flat != word.IsFlat;
            word.IsFlat = flat;
            for (var i = 0; i < word.Letters.Length; i++)
            {
                ref var letter = ref word.Letters[i];
                if (flat)
                {
                    var x = DateLineSeam.NearestCopy(letter.Longitude / 360f * FlatMapWidth, _flatX, FlatMapWidth);
                    if (!changed && x == letter.Flat.X) continue;
                    if (changed)
                    {
                        var bias = _reliefDisplacement > .0001f ? .008f : 0f;
                        var z = FlatTextZ + bias + MaxReliefLiftAround(letter.Latitude, letter.Longitude, letter.Radius, flat: true);
                        letter.Flat = new(x, letter.Latitude / 180f * FlatMapHeight, z);
                    }
                    else letter.Flat.X = x;
                }
                else
                {
                    var bias = _reliefDisplacement > .0001f ? .006f : 0f;
                    letter.Globe = LocalSurfaceLabelPoint(letter.Latitude, letter.Longitude, SurfaceTextRadius + bias, letter.Radius);
                }
                word.Place(i);
            }
        }
    }

    private static bool TryLetterPosition(in CountryLabelCacheEntry word, CountryWord batch,
        in Transform3D root, int index, out Vector3 position)
    {
        if (batch is not null)
        {
            ref readonly var letter = ref batch.Letters[index];
            position = root * (batch.IsFlat ? letter.Flat : letter.Globe);
            return true;
        }
        var node = word.Glyphs[index].Node;
        if (IsInstanceValid(node)) { position = node.GlobalPosition; return true; }
        position = default;
        return false;
    }

    private void ReserveWordBounds(Rect2 screen, List<Rect2> taken)
    {
        if (_countryWords.Count == 0) return;
        var root = _countryLabelRoot.GlobalTransform;
        foreach (var word in _countryWords.Values)
        {
            if (!word.Pages[0].Layer.IsVisibleInTree()) continue;
            Vector3 At(int i) => root * (word.IsFlat ? word.Letters[i].Flat : word.Letters[i].Globe);
            for (var i = 0; i < word.Letters.Length; i++)
            {
                var at = At(i);
                if (_camera.IsPositionBehind(at)) continue;
                var point = _camera.UnprojectPosition(at);
                if (!screen.HasPoint(point)) continue;
                var previous = i > 0 ? point.DistanceTo(_camera.UnprojectPosition(At(i - 1))) : float.MaxValue;
                var next = i + 1 < word.Letters.Length ? point.DistanceTo(_camera.UnprojectPosition(At(i + 1))) : float.MaxValue;
                var step = Math.Min(previous, next);
                var size = step is > 4f and < 160f ? step : 24f;
                taken.Add(new Rect2(point.X - size * .55f, point.Y - size * .75f, size * 1.1f, size * 1.5f));
            }
        }
    }
}
