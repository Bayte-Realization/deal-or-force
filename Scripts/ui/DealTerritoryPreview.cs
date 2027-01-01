using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>A read-only crop of the actual political raster, not a hypothetical map command.</summary>
public partial class DealTerritoryPreview : TextureRect
{
    private const int RasterWidth = 400, RasterHeight = 180;
    private ImageTexture _imageTexture;
    private string _lastKey = "";
    private Campaign _lastCampaign;

    public DealTerritoryPreview()
    {
        Name = "DealTerritoryPreview";
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.KeepAspectCentered;
        CustomMinimumSize = new Vector2(200, 130);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    private readonly record struct Highlight(HashSet<int> Give, HashSet<int> Ask, bool Exact,
        (bool Give, bool Ask) Release)
    {
        internal string Key => Exact + ":" + string.Join(',', Give.Order()) + ":" +
            string.Join(',', Ask.Order()) + ":" + Release.Give + ":" + Release.Ask;

        internal Color Tint((int Province, int Region) cell, Color background, (Color Give, Color Ask) ink, int stripe)
        {
            var id = Exact ? cell.Province : cell.Region;
            var offered = Give.Contains(id);
            if (!offered && !Ask.Contains(id)) return background;
            var colour = offered ? ink.Give : ink.Ask;
            var hatched = offered ? Release.Give : Release.Ask;
            return hatched && stripe < 3 ? colour.Darkened(.45f) : colour;
        }

        internal int[] Centres(ProvinceTopology map)
        {
            var selected = Give.Concat(Ask).ToHashSet();
            // The composer and ultimata select whole live regions. An inbox receipt
            // already has the precise province IDs, even when their region grew.
            IEnumerable<int> ids = Exact ? selected :
                Enumerable.Range(1, map.ProvinceCount).Where(p => selected.Contains(map.ProvinceToState[p]));
            return ids.Where(p => p > 0 && p <= map.ProvinceCount).Select(p => map.ProvinceCenterCell[p]).ToArray();
        }
    }

    public void Refresh(Campaign campaign, IEnumerable<int> give, IEnumerable<int> ask,
        bool giveRelease, bool askRelease) =>
        RenderOffer(campaign, new(give.ToHashSet(), ask.ToHashSet(), false, (giveRelease, askRelease)));

    internal void RefreshProvinces(Campaign campaign, int[] give, int[] ask, (bool Give, bool Ask) release) =>
        RenderOffer(campaign, new(give.ToHashSet(), ask.ToHashSet(), true, release));

    private void RenderOffer(Campaign campaign, Highlight land)
    {
        var map = campaign?.ProvinceMap;
        Visible = map is not null && land.Give.Count + land.Ask.Count > 0;
        if (!Visible) { _lastKey = ""; return; }
        var key = campaign.MapRevision + ":" + land.Key;
        if (ReferenceEquals(_lastCampaign, campaign) && key == _lastKey) return;

        var centres = land.Centres(map);
        if (centres.Length == 0) { _lastKey = ""; Visible = false; return; }
        PaintOffer(campaign, land, centres);
        _lastCampaign = campaign;
        _lastKey = key;
    }

    private static (int Origin, double Left, double Right, double Top, double Bottom) Crop(
        ProvinceTopology map, int[] centres)
    {
        // Cut the cylindrical world at the largest empty longitude interval. A Pacific
        // package must be shown together, not stretched across both edges of a world map.
        var xs = centres.Select(cell => cell % map.Width).Distinct().Order().ToArray();
        var origin = xs[0]; var largestGap = -1;
        for (var i = 0; i < xs.Length; i++)
        {
            var next = xs[(i + 1) % xs.Length];
            var gap = i == xs.Length - 1 ? next + map.Width - xs[i] : next - xs[i];
            if (gap > largestGap) { largestGap = gap; origin = next; }
        }
        int Unwrap(int x) => (x - origin + map.Width) % map.Width;
        var padding = Math.Max(6, map.Width / 180);
        double left = -padding, right = centres.Max(cell => Unwrap(cell % map.Width)) + padding;
        double top = Math.Max(0, centres.Min(cell => cell / map.Width) - padding);
        double bottom = Math.Min(map.Height - 1, centres.Max(cell => cell / map.Width) + padding);
        var width = Math.Max(1, right - left); var height = Math.Max(1, bottom - top);
        var ratio = RasterWidth / (double)RasterHeight;
        if (width / height < ratio) { var add = (height * ratio - width) / 2; left -= add; right += add; }
        else { var add = (width / ratio - height) / 2; top -= add; bottom += add; }

        return (origin, left, right, top, bottom);
    }

    private void PaintOffer(Campaign campaign, Highlight land, int[] centres)
    {
        var map = campaign.ProvinceMap;
        var (origin, left, right, top, bottom) = Crop(map, centres);
        var colours = campaign.Nations.ToDictionary(n => n.MapIndex, n => new Color(n.Color).Darkened(.35f));
        var water = Ui.Colour("surface.overlay");
        var neutral = Ui.Colour("surface.panel");
        var ink = (Give: Ui.Colour("text.accent"), Ask: Ui.Colour("state.positive"));
        var pixels = new int[RasterWidth * RasterHeight];
        using var image = Image.CreateEmpty(RasterWidth, RasterHeight, false, Image.Format.Rgba8);
        for (var y = 0; y < RasterHeight; y++)
        for (var x = 0; x < RasterWidth; x++)
        {
            var rx = ((int)(origin + left + (right - left) * (x + .5) / RasterWidth) % map.Width + map.Width) % map.Width;
            var ry = (int)(top + (bottom - top) * (y + .5) / RasterHeight);
            var province = (uint)ry >= (uint)map.Height ? 0 : map.CellToProvince[ry * map.Width + rx];
            var region = province == 0 ? 0 : map.ProvinceToState[province];
            pixels[y * RasterWidth + x] = region;
            var colour = province == 0 || map.WaterByProvince[province] ? water :
                colours.GetValueOrDefault(map.ProvinceToNation[province], neutral);
            colour = land.Tint((province, region), colour, ink, (x + y) % 10);
            // Region outlines make the package legible without inventing province shapes.
            image.SetPixel(x, y, IsOutline(pixels, (x, y)) ? colour.Lightened(.3f) : colour);
        }
        ShowPreview(image);
    }

    private void ShowPreview(Image image)
    {
        if (_imageTexture is null) { _imageTexture = ImageTexture.CreateFromImage(image); Texture = _imageTexture; }
        else _imageTexture.Update(image);
    }

    private static bool IsOutline(ReadOnlySpan<int> pixels, (int X, int Y) pixel)
    {
        var index = pixel.Y * RasterWidth + pixel.X;
        var region = pixels[index];
        return region != 0 && (pixel.X > 0 && pixels[index - 1] != region ||
                              pixel.Y > 0 && pixels[index - RasterWidth] != region);
    }

    public override void _ExitTree()
    {
        Texture = null;
        _imageTexture?.Dispose();
        _imageTexture = null;
        _lastCampaign = null;
        _lastKey = "";
    }
}
