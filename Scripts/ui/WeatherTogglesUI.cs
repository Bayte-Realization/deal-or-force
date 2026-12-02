using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Clouds and the fog-of-war mist, each one press away.
///
/// Both are atmosphere, and atmosphere is in the way when what a player wants is to read the
/// world's borders - on the country-select globe above all, which is a map being studied. So
/// each has a button where the map is: on the map bar in a campaign, and beside the picker's
/// own buttons before one. A press flips the option in the settings, which is where it is
/// remembered, so every button for it - and the settings screen - says the same thing.
/// </summary>
public partial class DealOrForceGame
{

    private void RefreshWeatherToggles() => RefreshMapVisualToggles();
}
