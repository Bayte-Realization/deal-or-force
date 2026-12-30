// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // One expiry per line. The rate itself remains in the normal budget, including manual edits.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int> TreasuryHolds;
}

/// <summary>Temporary instructions to the delegated treasury. A hold never changes a rate.</summary>
public static class TreasuryInstructions
{
    public const int Days = 90;
    private static readonly HashSet<string> Managed = new(StringComparer.OrdinalIgnoreCase)
        { "armed_forces", "welfare", "education", "health_care", "infrastructure", "research" };

    public static bool Supports(BudgetLine line) =>
        line is { PlayerSet: true, Side: BudgetSide.Expense } && Managed.Contains(line.Id);

    private static bool Enabled(Campaign world, string command) =>
        !world.Defines.FeatureCommands.TryGetValue(command, out var feature) ||
        string.IsNullOrWhiteSpace(feature) || world.FeatureEnabled(feature);

    public static bool CanOrder(Campaign world, Nation actor)
    {
        if (world is null || !world.IsHumanControlled(actor)) return false;
        if (!ReferenceEquals(world.NationById(actor.Id), actor) || !Delegation.MayChange(world)) return false;
        return Enabled(world, nameof(SetPolicyRateCommand)) && Enabled(world, nameof(SetTreasuryHoldCommand));
    }

    // Exclusive upper bound: day D through D + 89. Checking a panel never prunes the saved orders.
    public static int Until(Campaign world, Nation owner, string id)
    {
        if (owner?.TreasuryHolds is not { } holds || string.IsNullOrWhiteSpace(id)) return 0;
        if (world is null || !holds.TryGetValue(id, out var until)) return 0;
        if (!Managed.Contains(id)) return 0;
        return IsLive(world, until) ? until : 0;
    }

    private static bool IsLive(Campaign world, int until) =>
        (long)until - world.ElapsedDays is > 0 and <= Days;

    public static int Remaining(Campaign world, Nation owner, string id) =>
        Until(world, owner, id) is > 0 and var until ? until - world.ElapsedDays : 0;

    // May also be prepared before delegation. Do not bind a computer government after a seat change.
    internal static bool Protected(Campaign world, Nation owner, string id) =>
        Until(world, owner, id) > 0 && world.IsHumanControlled(owner);

    internal static void Prune(Campaign world, Nation owner)
    {
        if (owner?.TreasuryHolds is not { } holds) return;
        foreach (var id in holds.Keys.ToArray())
            if (Until(world, owner, id) == 0) holds.Remove(id);
        if (holds.Count == 0) owner.TreasuryHolds = null;
    }

    internal static bool Change(Campaign world, Nation owner, BudgetLine line, int expectedUntil)
    {
        if (!Supports(line) || !CanOrder(world, owner)) return false;
        if (Until(world, owner, line.Id) != expectedUntil) return false;
        if (expectedUntil > 0)
        {
            owner.TreasuryHolds.Remove(line.Id);
            Prune(world, owner);
            return true;
        }

        return Start(world, owner, line);
    }

    private static bool Start(Campaign world, Nation owner, BudgetLine line)
    {
        if (world.ElapsedDays > int.MaxValue - Days) return false;
        Prune(world, owner);
        owner.TreasuryHolds ??= new(StringComparer.Ordinal);
        owner.TreasuryHolds[line.Id] = world.ElapsedDays + Days;
        return true;
    }
}

public sealed class SetTreasuryHoldCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public string LineId { get; init; } = "";
    // Zero starts a new term. A positive value releases that exact live term, never a later one.
    public int ExpectedUntilDay { get; init; }
    public int RequestedDay { get; init; } = -1;

    private bool Timely(Campaign campaign) => RequestedDay >= 0 &&
        (long)campaign.ElapsedDays - RequestedDay is >= 0 and < TreasuryInstructions.Days;

    public void Apply(Campaign campaign)
    {
        if (campaign is null || !MechanicFeatures.Allows(campaign, this)) return;
        if (!Timely(campaign)) return;
        var owner = campaign.NationById(IssuerId);
        if (!TreasuryInstructions.Change(campaign, owner, BudgetCore.Find(LineId), ExpectedUntilDay)) return;
        campaign.MarkStrategicChange();
    }
}

public static partial class CampaignFingerprint
{
    private static void MixTreasuryInstructions(Campaign world, Nation owner, ref ulong hash)
    {
        if (owner.TreasuryHolds is not { Count: > 0 } holds) return;
        foreach (var id in holds.Keys.OrderBy(id => id, StringComparer.Ordinal))
        {
            var until = TreasuryInstructions.Until(world, owner, id);
            if (until <= 0) continue;
            MixText(ref hash, "treasury_hold_v1");
            MixText(ref hash, id);
            Mix(ref hash, until);
        }
    }
}
