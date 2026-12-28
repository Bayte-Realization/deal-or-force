using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>How often a country looks at the ground it has lost, in days - each on a day of its own.</summary>
    public int LostLandCheckDays { get; set; } = 30;
    /// <summary>The least time, in days, between two "it is still ours" questions put to one player.</summary>
    public int LostLandAskCooldownDays { get; set; } = 720;
    /// <summary>How much stronger than its holder a country must be before its lost ground is put to it as a question.</summary>
    public float LostLandStrengthRatio { get; set; } = 1.3f;
    /// <summary>What the AI's judgement of a war makes of its own lost homeland on the other side, per its weight (see LostLands.Weight).</summary>
    public float AiRevancheAppetite { get; set; } = 1.15f;
    public float AiRevancheRelativeWeight { get; set; } = 1.2f;
    public float AiRevancheOpportunityWeight { get; set; } = 0.85f;
}

public sealed partial class Nation
{
    /// <summary>The day this country was last asked whether to take back its lost ground (LostLands).</summary>
    public int LostLandAskedDay = -100000;
}

/// <summary>
/// The ground a country has lost, and the question it keeps asking about it.
///
/// A region that seceded, rose under a movement or was signed away used to be decided about
/// once - on the day it went - and then forgotten: a country that had let a province go in a
/// bad year could not, ten years and two armies later, so much as raise the matter. Its
/// homeland (the regions it held when the world first saw it) still remembered the ground;
/// nothing asked what to do about it.
///
/// Now a country that is human is asked, on its own day once a month, when it has lost
/// homeland ground to somebody it could take it back from - stronger by
/// <see cref="Defines.LostLandStrengthRatio"/>, not bound to them by a truce or a treaty -
/// and no more often than <see cref="Defines.LostLandAskCooldownDays"/>: take it back (a war
/// over that region, as a reconquest), not yet, or let it go for good. A country nobody plays
/// weighs the same ground in its judgement of a war (<see cref="Weight"/>), beside its people
/// across the border.
/// </summary>
public static partial class LostLands
{
    /// <summary>Homeland regions somebody else holds now, with who: ground lost and not renounced.</summary>
    public static List<(ScenarioState Region, Nation Holder)> Of(Campaign campaign, Nation nation)
    {
        var lost = new List<(ScenarioState, Nation)>();
        FillOf(campaign, nation, lost);
        return lost;
    }

    internal static void FillOf(Campaign campaign, Nation nation, List<(ScenarioState Region, Nation Holder)> destination)
    {
        destination.Clear();
        if (campaign is null || nation is null) return;
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var region = states[i];
            if (TerritorialClaims.TitleOf(campaign, nation, region) != TerritorialTitle.Homeland || region.NationMapIndex == nation.MapIndex) continue;
            var holder = NavalOperations.NationAt(campaign, region.NationMapIndex);
            if (holder is null || holder.Id == nation.Id || holder.Population <= 0) continue;
            // Ground our own dependency holds is ours to dispose of already; ground our overlord
            // holds is not ours to fight for.
            if (holder.AnswersTo(nation.Id) || nation.AnswersTo(holder.Id)) continue;
            destination.Add((region, holder));
        }
    }

    internal static void FillOfHolder(Campaign campaign, Nation nation, Nation holder, HashSet<int> regionIndices)
    {
        regionIndices.Clear();
        if (campaign is null || nation is null || holder is null || holder.Id == nation.Id || holder.Population <= 0) return;
        if (holder.AnswersTo(nation.Id) || nation.AnswersTo(holder.Id)) return;
        var states = campaign.StatesOf(holder);
        for (var i = 0; i < states.Length; i++)
        {
            var region = states[i];
            if (region.NationMapIndex == nation.MapIndex) continue;
            if (TerritorialClaims.TitleOf(campaign, nation, region) == TerritorialTitle.Homeland)
                regionIndices.Add(region.MapIndex);
        }
    }

    /// <summary>
    /// How much of our lost homeland the other country holds, as a weight for the AI's war
    /// judgement: millions of people in it over twelve, at most two and a half - the same scale
    /// as people of ours living across the border.
    /// </summary>
    internal static bool HasClaimedLand(Campaign campaign, Nation nation, Nation other) =>
        HasClaimedLand(campaign, nation, other, includeEmptyHomeland: false);

    // Diplomacy recognises an unpopulated homeland too. Ordinary claims still
    // require both people and positive weight. Check both in one holder scan.
    internal static bool HasClaimedLand(Campaign campaign, Nation nation, Nation other, bool includeEmptyHomeland) =>
        HasClaimedLand(campaign, nation, other, includeEmptyHomeland, alliance: false);

    private static bool HasClaimedLand(Campaign campaign, Nation nation, Nation other, bool includeEmptyHomeland, bool alliance)
    {
        if (campaign is null || nation is null || other is null) return false;
        if (other.AnswersTo(nation.Id) || nation.AnswersTo(other.Id)) return false;
        var states = campaign.StatesOf(other);
        if (states.Length == 0) return false;
        double fragments = 0;
        var claimWeight = Math.Clamp(campaign.Defines.TerritorialClaimWeight, 0f, 1f);
        campaign.Homelands.TryGetValue(nation.Id, out var home);
        for (var i = 0; i < states.Length; i++)
        {
            var region = states[i];
            if (!includeEmptyHomeland && region.Population <= 0) continue;
            var title = TerritorialClaims.TitleWithHomelands(nation, region, home);
            if (title == TerritorialTitle.Claim && region.Population > 0 && claimWeight > 0f) return true;
            if (title != TerritorialTitle.Homeland) continue;
            if (!alliance || !IsOpeningFragment(campaign, nation, other, region, home)) return true;
            fragments += region.Population;
        }
        return fragments > 0 && MaterialLoss(campaign, nation, other, fragments);
    }

    public static float Weight(Campaign campaign, Nation nation, Nation other) =>
        Weight(campaign, nation, other, out _, out _);

    // Opinion needs both the weighted population and the title itself. An uninhabited
    // homeland still matters, while an uninhabited ordinary claim has no effect.
    internal static float Weight(Campaign campaign, Nation nation, Nation other,
        out bool populatedClaim, out bool homeland)
    {
        populatedClaim = homeland = false;
        if (campaign is null || nation is null || other is null) return 0f;
        if (other.AnswersTo(nation.Id) || nation.AnswersTo(other.Id)) return 0f;
        double people = 0;
        var states = campaign.StatesOf(other);
        var claimWeight = Math.Clamp(campaign.Defines.TerritorialClaimWeight, 0, 1);
        campaign.Homelands.TryGetValue(nation.Id, out var home);
        for (var i = 0; i < states.Length; i++)
        {
            var region = states[i];
            var title = TerritorialClaims.TitleWithHomelands(nation, region, home);
            if (title == TerritorialTitle.Homeland)
            {
                homeland = true;
                populatedClaim |= region.Population > 0;
                people += region.Population;
            }
            else if (title == TerritorialTitle.Claim)
            {
                populatedClaim |= region.Population > 0 && claimWeight > 0f;
                people += region.Population * claimWeight;
            }
        }
        return WeightOfPopulation(campaign, nation, other, people);
    }

    private static float WeightOfPopulation(Campaign campaign, Nation nation, Nation other, double people)
    {
        if (people <= 0) return 0f;
        // Losing a third of a small country is not negligible next to losing the same
        // headcount from a giant one. Claims count fractionally as above; renunciation
        // removes the title. This is motive, not permission to break a treaty or a
        // substitute for the war judgement's independent readiness/deterrence gates.
        var relative = people / (Math.Max(1, nation.Population) + people);
        var memory = people / 12_000_000 + relative * Math.Max(0, campaign.Defines.AiRevancheRelativeWeight);
        var distractions = 0;
        var live = Warfare.LiveWars(campaign);
        for (var i = 0; i < live.Count; i++)
        {
            var w = live[i];
            if (!w.Ended && w.Involves(other.Id) && !w.Involves(nation.Id)) distractions++;
        }
        var distress = M.Clamp01((.55f - other.Stability) / .55f);
        var opening = Math.Min(1f, distractions * .25f + distress * .75f);
        return M.Clamp((float)(memory * (1 + opening * Math.Max(0, campaign.Defines.AiRevancheOpportunityWeight))), 0f, 2.5f);
    }

    /// <summary>Once a day: each human country on its own day of the cycle.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same daily pass, yielded between countries.</summary>
    public static System.Collections.Generic.IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(LostLands))) yield break;
        if (campaign is null || campaign.ObserverMode || campaign.ElapsedDays <= 0) yield break;
        var cycle = Math.Max(1, campaign.Defines.LostLandCheckDays);
        var scanned = 0;
        foreach (var nation in campaign.Nations)
        {
            if (++scanned % 16 == 0 || Campaign.StageOverdue()) yield return 0;
            if (!nation.IsHuman || nation.Population <= 0 || nation.Movement is not null) continue;
            if (!MovementRules.OnItsDay(campaign, nation.Id, cycle)) continue;
            if (campaign.ElapsedDays - nation.LostLandAskedDay < campaign.Defines.LostLandAskCooldownDays) continue;
            Ask(campaign, nation);
        }
    }

    /// <summary>The largest piece of lost ground this country could take back now, put to it, or nothing.</summary>
    internal static PendingCampaignEvent Ask(Campaign campaign, Nation nation)
    {
        var mine = AiStatecraft.StrengthOf(campaign, nation);
        ScenarioState region = null;
        Nation holder = null;
        var candidates = new List<(ScenarioState Region, Nation Holder)>();
        FillOf(campaign, nation, candidates);
        candidates.Sort(static (left, right) =>
        {
            var popCmp = right.Region.Population.CompareTo(left.Region.Population);
            return popCmp != 0 ? popCmp : left.Region.MapIndex.CompareTo(right.Region.MapIndex);
        });
        for (var i = 0; i < candidates.Count; i++)
        {
            var (candidate, by) = candidates[i];
            if (CampaignDiplomacy.AtWar(campaign, nation.Id, by.Id)) continue;
            if (mine < AiStatecraft.StrengthOf(campaign, by) * campaign.Defines.LostLandStrengthRatio) continue;
            if (!CampaignDiplomacy.CanDeclareWar(campaign, nation.Id, by.Id, out _)) continue;
            region = candidate;
            holder = by;
            break;
        }
        if (region is null) return null;

        var id = -(campaign.ElapsedDays * 1000 + nation.Id) - 1;
        for (var i = 0; i < campaign.PendingEvents.Count; i++)
            if (campaign.PendingEvents[i].Id == id) return null;
        nation.LostLandAskedDay = campaign.ElapsedDays;
        var item = new PendingCampaignEvent
        {
            Id = id,
            NationId = nation.Id,
            Title = Loc.Format("{0} is still ours", region.DisplayName),
            Description = Loc.Format(
                "{0} was ours, and {1} holds it - {2} people, on ground every map of ours still draws inside the border. " +
                "We are stronger than they are now. The cabinet wants to know what this country means to do about it.",
                region.DisplayName, holder.Name, region.Population.ToString("N0")),
            CreatedDay = campaign.ElapsedDays,
            ExpiresDay = campaign.ElapsedDays + 60,
            Options = new[]
            {
                new CampaignEventOption
                {
                    Title = Loc.Get("Take it back"),
                    Consequence = Loc.Format("War with {0}, declared over {1} as a reconquest.", holder.Name, region.DisplayName),
                    Effect = ScriptedEffects.From(("war_support", 0.04f)),
                    DeclareWarOn = holder.Id,
                    WarGoalStateMapIndex = region.MapIndex
                },
                new CampaignEventOption
                {
                    Title = Loc.Get("Not yet"),
                    Consequence = Loc.Get("The claim stands. The question will come back."),
                },
                new CampaignEventOption
                {
                    Title = Loc.Get("Let it go"),
                    Consequence = Loc.Format("{0} stops being ours to claim - for good. The country is calmer for it.", region.DisplayName),
                    Effect = ScriptedEffects.From(("stability", 0.02f)),
                    RenouncesClaimOn = region.MapIndex
                }
            }
        };
        campaign.PendingEvents.Add(item);
        campaign.MarkStrategicChange();
        DiagnosticLogs.Write("simulation", $"LOST_LAND_ASKED nation={nation.Tag} region={region.Id} holder={holder.Tag} day={campaign.ElapsedDays}");
        return item;
    }

    /// <summary>Strike a region off a country's homeland: it is not theirs to claim any more.</summary>
    public static void Renounce(Campaign campaign, Nation nation, int regionMapIndex)
    {
        if (campaign?.States.Find(s => s.MapIndex == regionMapIndex) is { } region)
            TerritorialClaims.Renounce(campaign, nation, region);
    }
}
