using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A chapter of an event chain waiting for its day: which country, which event, from which day.</summary>
public sealed class ScheduledCampaignEvent
{
    public int NationId;
    public string EventId = "";
    public int Day;
}

public sealed partial class Campaign
{
    /// <summary>
    /// Chapters of event chains still to come (<see cref="EventChains"/>). Saved with the world, and part of its
    /// fingerprint only when there is one, so a world without chains hashes as before.
    /// </summary>
    public List<ScheduledCampaignEvent> ScheduledEvents { get; } = new();
}

/// <summary>
/// Events that follow one another. An answer names the next event (<c>"next"</c> on an option) and how many days
/// later it comes (<c>"next_days"</c>); the next event's own conditions are asked when it comes due, so a chain can
/// branch on what happened in between. Until 2 December an event could not lead anywhere: a story of several
/// steps needed a script mod.
///
/// A country nobody plays answers a chapter the way it answers any event (the event's <c>ai_option</c>) on the
/// day it comes; a chapter with no days for such a country waits one, so two events naming each other cannot
/// loop within a day.
/// </summary>
public static class EventChains
{
    public static void FollowUp(Campaign campaign, Nation nation, string eventId, int days)
    {
        var definition = Find(eventId);
        if (definition is null)
        {
            DiagnosticLogs.Write("errors", $"EVENT_CHAIN_MISSING {eventId} for {nation.Tag}");
            return;
        }
        var played = campaign.HumanSeats.Contains(nation.Id) && !campaign.NobodyPlays;
        if (days <= 0 && played && Raise(campaign, nation, definition) is not null) return;
        campaign.ScheduledEvents.Add(new ScheduledCampaignEvent
        {
            NationId = nation.Id, EventId = definition.Id, Day = campaign.ElapsedDays + Math.Max(days, 1)
        });
    }

    /// <summary>Raise the chapters that have come due. One still waiting behind an open event stays for the next day.</summary>
    public static void RaiseDue(Campaign campaign)
    {
        var due = campaign.ScheduledEvents.Where(item => item.Day <= campaign.ElapsedDays)
            .OrderBy(item => item.Day).ThenBy(item => item.NationId).ThenBy(item => item.EventId, StringComparer.Ordinal).ToList();
        foreach (var item in due)
        {
            var nation = campaign.NationById(item.NationId);
            var definition = Find(item.EventId);
            if (nation is null || definition is null) { campaign.ScheduledEvents.Remove(item); continue; }
            if (campaign.PendingEvents.Exists(pending => pending.NationId == nation.Id)) continue;
            campaign.ScheduledEvents.Remove(item);
            var raised = Raise(campaign, nation, definition);
            if (raised is null) continue;
            // Nobody sits at this country's desk: it answers now, as its own events are answered.
            if (!campaign.HumanSeats.Contains(nation.Id) && !campaign.NobodyPlays)
                EventSystem.Resolve(campaign, raised, definition.AutomaticChoice(campaign, nation));
        }
    }

    private static PendingCampaignEvent Raise(Campaign campaign, Nation nation, CampaignEventDefinition definition) =>
        (definition.Era.Length == 0 || string.Equals(definition.Era, campaign.HistoricalEra?.Id, StringComparison.OrdinalIgnoreCase)) &&
        definition.Eligible(campaign, nation)
            ? EventSystem.RaiseDefinition(campaign, nation.Id, definition)
            : null;

    private static CampaignEventDefinition Find(string id) =>
        EventCatalog.All.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
}
