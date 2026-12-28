using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
#if NET9_0_OR_GREATER
using System.Numerics.Tensors;
#endif
using System.Runtime.InteropServices;
using System.Text.Json;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;

/// <summary>
/// Which rung of the ladder a household stands on, and nothing else.
///
/// This used to be four names on three different axes: `Workers` and `MiddleClass` said how
/// much you earned, `Farmers` said where you worked, `Owners` said whether you owned
/// anything. Mixing them meant the one question a class is FOR - who in this region is poor
/// - could not be asked, because half the poor were filed under farming. A peasant at 0.16
/// wealth and a labourer at 0.30 stand on the same rung; what differs is the work, and the
/// work is now <see cref="Sector"/>.
///
/// Three rungs and not four because that is what the trades already were. Sorted by wealth
/// they fall into groups with real gaps between them - 0.16 to 0.42, then 0.55 to 0.70, then
/// 0.88 to 0.92 - and those gaps are where the lines belong.
/// </summary>
public enum SocialClass { Lower, Middle, Upper }

/// <summary>
/// What a trade lives off: the other axis, and the one that decides who feeds the country.
///
/// Kept apart from the class on purpose. A landowner and a peasant both live off the land
/// and could not be further apart in standing; a machinist and a clerk stand at much the
/// same height and have nothing else in common. Asking one enum both questions is what made
/// the farming weights treat landowners as townsfolk.
///
/// `Ownership` is the honest answer for people who live off owning rather than working - it
/// is neither a field, a factory floor nor a counter. It is also not called `Capital`, which
/// is already the word this game uses for the city a government sits in.
/// </summary>
public enum Sector { Agriculture, Industry, Services, Ownership }
public enum BuildingKind
{
    Agriculture,
    CivilianIndustry,
    Infrastructure,
    University,
    Hospital,
    Barracks,
    ExtractionIndustry,
    PowerPlant,
    ArmsIndustry,

    // The second tier. Four of these refine something into something else, which is what
    // gives the new goods their chains; two of them - the port and the rail network - are
    // not industry at all but reach, and decide how much of the world a country can
    // actually trade with. A landlocked country with no port is a country whose foreign
    // policy has to be about its neighbours, and that is a far more interesting country
    // to play than one for whom the world market was a constant.
    Refinery,
    ChemicalPlant,
    Smelter,
    ElectronicsPlant,
    Shipyard,
    Port,
    RailNetwork,
    ResearchLab
}

/// <summary>
/// A people, a faith, a trade, and how many of them there are in one region.
///
/// The four social classes the market prices are still here as `Class`; what is new is
/// that a group also knows who it is. A region is no longer four numbers but a table of
/// them, and the two things anyone actually wants to know about a place - who lives there
/// and what they do for a living - are facts about the simulation rather than captions on
/// a screen.
/// </summary>
/// <remarks>Saved as a row of values: see <see cref="PopulationGroupConverter"/>.</remarks>
[System.Text.Json.Serialization.JsonConverter(typeof(PopulationGroupConverter))]
public sealed class PopulationGroup
{
    /// <summary>How well off they are. See <see cref="SocialClass"/>.</summary>
    public SocialClass Class;

    /// <summary>What they live off. See <see cref="Sector"/>.</summary>
    public Sector Sector;

    /// <summary>The people, by the id in common/cultures.</summary>
    public string Culture = "";

    /// <summary>What they believe, by the id in common/religions.</summary>
    public string Religion = "";

    /// <summary>What they do, by the id in common/professions.</summary>
    public string Profession = "";

    public long Size;
    public float Employment = 0.9f;
    public float Wealth = 0.5f;
    public float StandardOfLiving = 0.5f;
    public float Radicalism;
}

public sealed class ConstructionProject
{
    public int Id;
    public int NationId;
    public int StateMapIndex;
    public BuildingKind Building;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float CivilianLevelSize;
    // Rounding left by crediting the actual treasury debits to Paid.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float WorkshopPaymentRemainder;
    [System.Text.Json.Serialization.JsonIgnore]
    public float Size => Building == BuildingKind.CivilianIndustry && CivilianLevelSize is > 0f and < 1f ? CivilianLevelSize : 1f;
    public float Cost;
    public float Paid;
    public int DurationDays;
    /// <summary>
    /// Days of work done, not days elapsed: a site works ConstructionCost.Pace days each calendar
    /// day, so a country with spare construction capacity finishes before DurationDays have passed
    /// and one short of builders after. A whole number in every save written before
    /// 1 November 2026, which reads back as the same number of days.
    /// </summary>
    public float ProgressDays;
    /// <summary>What the site did on the last construction day, and why not (ConstructionQueue codes; "" before its first).</summary>
    public string Waiting = "";
    /// <summary>The site a waiting one is queued behind, or -1.</summary>
    public int WaitingBehind = -1;
    /// <summary>The day the treasury first failed to pay it, while it still cannot be paid; -1 otherwise.</summary>
    public int StalledSinceDay = -1;
    public float Progress => M.Clamp01(Math.Min(
        DurationDays <= 0 ? 1f : ProgressDays / DurationDays,
        Cost <= 0f ? 1f : Paid / Cost));
}

public sealed partial class Defines
{
    /// <summary>
    /// Off as shipped. On, each country closes its economic week (budget, growth, its regions'
    /// households) on a weekday of its own - its place in the list modulo the week - against the
    /// most recent market, instead of every country on the market's day. Every country still
    /// closes exactly one week a week. It takes most of the country half out of the week's heavy
    /// step, at the price of a different world: a country's budget then reads a market from up
    /// to six days earlier, and the daily passes in between read a world where some countries
    /// have closed their week and some have not. Measured for the owner in
    /// docs/PERFORMANCE_PASS_3_2026_11_18_RU.md; not part of the same-world contract.
    /// </summary>
    public bool EconomyWeekStaggered { get; set; }

    /// <summary>The weekly share of the gap between a country's living standard and what its
    /// economy carries that closes (EconomySystem.EconomicLiving): about a year and a third to halve it.</summary>
    public float LivingReversionPerWeek { get; set; } = 0.01f;
}

public sealed partial class Nation
{
    /// <summary>The living standard history wrote, less what the economy alone would give.</summary>
    public float LivingOffset;
}
