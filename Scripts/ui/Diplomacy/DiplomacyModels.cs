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
    public bool Alternate;

    internal float MinimumHeight = 44f;
    internal DiplomacyRowFit LastFit;
}

internal readonly record struct DiplomacyRowFit(float Name, float Identity, float Stance, float Opinion, float MinimumHeight);
