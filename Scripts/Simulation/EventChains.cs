using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A chapter of an event chain waiting for its day: which country, which event, from which day.</summary>
public sealed class ScheduledCampaignEvent
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortCourtCase Court;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MusterCase Muster;
    internal int JournalOwner => Court?.OwnerId ?? NationId;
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
    public static void FollowUp(Campaign campaign, Nation nation, string eventId, int days) =>
        ContinueAfter(campaign, nation, eventId, days, null);

    internal static void ContinueAfter(Campaign campaign, Nation nation, string eventId, int days,
        PendingCampaignEvent previous, ChronicleEntry answer = null)
    {
        var definition = EventCatalog.Find(eventId);
        if (definition is null)
        {
            DiagnosticLogs.Write("errors", $"EVENT_CHAIN_MISSING {eventId} for {nation.Tag}");
            return;
        }
        var hearing = previous?.Court?.Refer(definition);
        if ((definition.PortCourt is null) != (hearing is null)) return;
        if (hearing is null && definition.Era.Length > 0 && (nation.EventMemory.ContainsKey(definition.Id) ||
            campaign.ScheduledEvents.Exists(s => s.Court is null && s.NationId == nation.Id && s.EventId == definition.Id))) return;
        var played = campaign.HumanSeats.Contains(nation.Id) && !campaign.NobodyPlays;
        // An automatic decision must not recursively follow a long chain of zero-day chapters.
        if (definition.Era.Length > 0 && Delegation.Holds(nation, Delegation.Cabinet)) played = false;
        if (days <= 0 && played && Raise(campaign, nation, definition) is { } next)
        {
            // The old command addresses a nation and an event id. An immediate
            // chapter can open on that same day after its parent left the desk.
            if (previous is not null && previous.CreatedDay == next.CreatedDay && campaign.PendingEvents.Contains(next))
            {
                var id = EventSystem.AdvanceEventId(previous.Id);
                while (campaign.PendingEvents.Exists(e => e != next && e.Id == id))
                    id = EventSystem.AdvanceEventId(id);
                next.Id = id;
            }
            return;
        }
        var scheduled = new ScheduledCampaignEvent
        {
            Muster = previous?.Muster is { Returned: < 0 } muster ? muster : null,
            Court = hearing, NationId = hearing?.HolderId ?? nation.Id,
            EventId = definition.Id, Day = campaign.ElapsedDays + Math.Max(days, 1)
        };
        campaign.ScheduledEvents.Add(scheduled);
        if (answer is not null) campaign.DeferredDecisions.Schedule(campaign, nation, answer, scheduled);
    }

    /// <summary>Raise the chapters that have come due. One still waiting behind an open event stays for the next day.</summary>
    public static void RaiseDue(Campaign campaign)
    {
        var due = campaign.ScheduledEvents.Where(item => item.Day <= campaign.ElapsedDays || item.Muster != null)
            .OrderBy(item => item.Day).ThenBy(item => item.NationId).ThenBy(item => item.EventId, StringComparer.Ordinal).ToList();
        foreach (var item in due)
        {
            var nation = campaign.NationById(item.NationId);
            var definition = EventCatalog.Find(item.EventId);
            if (item.Muster != null && !LevyHarvest.Review(campaign, item, nation, definition)) continue;
            if (item.Court is not null && PortCourt.CloseIfInvalid(campaign, item, definition)) continue;
            if (nation is null || definition is null)
            {
                campaign.ScheduledEvents.Remove(item);
                campaign.DeferredDecisions.Due(campaign, item, nation, definition, null);
                continue;
            }
            if (campaign.PendingEvents.Exists(pending => pending.NationId == nation.Id))
            {
                campaign.DeferredDecisions.Due(campaign, item, nation, definition, null, busy: true);
                continue;
            }
            campaign.ScheduledEvents.Remove(item);
            var raised = Raise(campaign, nation, definition, item);
            // Era cards attach the note before a cabinet can answer inline.
            if (raised is null || definition.Era.Length == 0)
                campaign.DeferredDecisions.Due(campaign, item, nation, definition, raised);
            if (raised is null) continue;
            // Nobody sits at this country's desk: it answers now, as its own events are answered.
            if (definition.Era.Length == 0 && !campaign.HumanSeats.Contains(nation.Id) && !campaign.NobodyPlays)
                EventSystem.Resolve(campaign, raised, definition.AutomaticChoice(campaign, nation));
        }
    }

    private static PendingCampaignEvent Raise(Campaign campaign, Nation nation, CampaignEventDefinition definition,
        ScheduledCampaignEvent booking = null) =>
        (definition.Era.Length == 0 || string.Equals(definition.Era, campaign.HistoricalEra?.Id, StringComparison.OrdinalIgnoreCase)) &&
        (booking?.Muster is { Choice: < 0 } || definition.Eligible(campaign, nation))
            ? definition.Era.Length == 0
                ? EventSystem.RaiseDefinition(campaign, nation.Id, definition)
                : EventSystem.RaiseEraChoice(campaign, nation, definition, booking)
            : null;


}
