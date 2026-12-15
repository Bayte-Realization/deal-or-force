using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal enum DiplomacyFilter
{
    All,
    Allies,
    Rivals,
    AtWar,
    Neighbours,
    Influence
}

/// <summary>One row of the Diplomacy country list, kept pooled so filtering and updates never stutter.</summary>
internal sealed class DiplomacyRow
{
    public Button Select;
    public Control Flag;
    public Label Name;
    public Label Identity;
    public Label InfluenceBadge;
    public Label Opinion;
    public Label Stance;
    public Nation Nation;

    // Cached layout shaping inputs so repeated repaint/comfort/resize passes skip redundant TextServer shaping.
    public string LastFitName;
    public string LastFitIdentity;
    public string LastFitStance;
    public bool LastFitStanceVisible;
    public int LastFitWidthBucket = -1;
    public int LastFitFontKey = -1;
}
