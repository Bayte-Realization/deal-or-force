// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>Immutable per-country summary inside <see cref="CampaignRenderSnapshot"/>.</summary>
public readonly record struct NationSnapshot(
    int Id,
    int MapIndex,
    string Tag,
    string DisplayName,
    string MapName,
    string Color,
    bool IsAlive,
    bool IsPlayer,
    bool AtWar,
    bool HasMovement,
    long Population,
    float Gdp,
    float Treasury,
    float Stability)
{
    // The title and map name normally match. Retain the independent constructor,
    // deconstruction and with-expressions, without widening every row for a caption
    // that exists only on a fraction of the country's slots.
    private readonly string _display = DisplayName;
    private readonly CountryCaption _caption = Pack(DisplayName, MapName, null);

    private static CountryCaption Pack(string display, string map, string atlas) =>
        atlas is null && display == map ? null : new CountryCaption(map, atlas);

    public string DisplayName
    {
        get => _display;
        init
        {
            _caption = Pack(value, this.MapName, this.AtlasLabel);
            _display = value;
        }
    }

    public string MapName
    {
        get => _caption is null ? _display : _caption.Title;
        init => _caption = Pack(_display, value, this.AtlasLabel);
    }

    public string AtlasLabel
    {
        get => _caption?.Short;
        init => _caption = Pack(_display, this.MapName, value);
    }

    internal NationSnapshot(Nation n, string name, CountryCaption caption, int playerId, bool atWar)
        : this(n.Id, n.MapIndex, n.Tag, name, name, n.Color, n.RetiredDay < 0, n.Id == playerId,
            atWar, n.Movement is not null, n.Population, n.Gdp, n.Treasury, n.Stability)
    {
        _caption = caption;
    }
}
