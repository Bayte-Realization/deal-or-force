// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

public static partial class CampaignFingerprint
{
    private static void MixBureau(BureauSeat seat, Nation nation, ref ulong hash)
    {
        MixText(ref hash, "research_bureau");
        Mix(ref hash, nation.Id); Mix(ref hash, seat.Customer); Mix(ref hash, seat.Partner);
        MixText(ref hash, seat.Topic); MixText(ref hash, seat.EventId);
        Mix(ref hash, seat.Signed); Mix(ref hash, seat.Until); Mix(ref hash, seat.AllianceSince);
        MixFloat(ref hash, seat.Baseline); MixFloat(ref hash, seat.Work);
        Mix(ref hash, seat.Separation); Mix(ref hash, seat.Step);
        MixFloat(ref hash, nation.ResearchProgress.TryGetValue(seat.Topic, out float value) ? value : 0f);
    }

    private static void MixBureauEvents(Campaign c, ref ulong hash)
    {
        foreach (var item in c.ScheduledEvents)
            if (item.Bureau is { } queued) MixBureauCase(queued, ref hash);
        foreach (var item in c.PendingEvents) MixPendingBureau(item, ref hash);
    }

    private static void MixPendingBureau(PendingCampaignEvent item, ref ulong hash)
    {
        if (item.Bureau is not { } open) return;
        Mix(ref hash, item.Id); Mix(ref hash, item.NationId); MixText(ref hash, item.EraEventId);
        Mix(ref hash, item.CreatedDay); Mix(ref hash, item.ExpiresDay);
        MixBureauCase(open, ref hash);
    }

    private static void MixBureauCase(BureauCase paper, ref ulong hash)
    {
        MixText(ref hash, "bureau_case");
        Mix(ref hash, paper.Customer); Mix(ref hash, paper.Partner);
        MixText(ref hash, paper.Topic); MixText(ref hash, paper.EventId);
        Mix(ref hash, paper.Signed); Mix(ref hash, paper.Until); Mix(ref hash, paper.Separation);
        Mix(ref hash, paper.Date.Year); Mix(ref hash, paper.Date.Month); Mix(ref hash, paper.Date.Day);
        MixFloat(ref hash, paper.CustomerWork); MixFloat(ref hash, paper.PartnerWork);
        MixFloat(ref hash, paper.PriceFactor); MixFloat(ref hash, paper.CivilCost);
        MixFloat(ref hash, paper.Tariff.Listed); MixFloat(ref hash, paper.Tariff.Reference);
        MixFloat(ref hash, paper.Tariff.Minimum); MixFloat(ref hash, paper.Tariff.Maximum);
        Mix(ref hash, paper.Tariff.Days); MixFloat(ref hash, paper.Units); MixFloat(ref hash, paper.Payment);
        Mix(ref hash, paper.Step); Mix(ref hash, paper.Deadline);
    }
}
