// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class PeaceMilitarySettlementTests
{
    [TestSuite("--peace-signature-only", IncludeInDefaultRun = false,
        Description = "Written peace: first refusal, coalition occupation, pricing and confirmation across languages.")]
    public static void SignatureChecks()
    {
        string previous = Loc.Language;
        try
        {
            foreach (bool attacking in new[] { true, false })
            {
                ReviewCoalition(attacking);
                FirstRefusal(attacking);
                var en = ConfirmWrittenBorder(attacking, "english", "russian");
                var ru = ConfirmWrittenBorder(attacking, "russian", "english");
                Check(en == ru, $"language order preserves the signed border, exact quote, fingerprint and RNG (attacking={attacking})");
            }
        }
        finally { Loc.Language = previous; }
    }

    private static void FirstRefusal(bool attacking)
    {
        var c = World(attacking, counterattack: false);
        var war = c.Wars[0];
        c.Nations[0].Treasury = 0f;
        var draft = Paper(c, false);
        draft.Reparations = draft.OfferReparations = true;
        draft.OfferProvinces.Add(1);
        var state = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        string english = null;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            draft.Provinces.Add(-1);
            Check(PeaceConference.BlockReason(c, war, draft, out var invalid) ==
                Loc.Get("The demand includes ground that is not theirs to give") && invalid is null,
                language + " bad title is refused before contradictory clauses");
            draft.Provinces.Clear();
            var reason = PeaceConference.BlockReason(c, war, draft, out var conflict);
            Check(reason == Loc.Get("peace.bilateral.err.contradictory_terms") && conflict is null &&
                !reason.StartsWith("peace.", StringComparison.Ordinal), language + " contradictory terms precede cash and capital checks");
            if (language == "english") english = reason;
            else Check(reason != english, "the reason changes language while the decision stays the same");
        }
        Check(state == CampaignFingerprint.Of(c) && rng == c.Random.State && draft.OfferProvinces.SetEquals(new[] { 1 }),
            "review does not mutate the country, random stream or unsent concession");
    }

    private static void ReviewCoalition(bool attacking)
    {
        var c = World(attacking, counterattack: false, allied: true);
        c.ConfigureSinglePlayer(0);
        var war = c.Wars[0];
        war.WarScore = 0f;
        c.Defines.PeaceCostPerProvince = 500f;
        var draft = Paper(c, false);
        draft.Provinces.UnionWith(Enumerable.Range(13, 4));
        for (int p = 9; p <= 20; p++)
            if (c.ProvinceMap.ProvinceToNation[p] == 2) Occupy(c, p, 1);

        foreach (var enabled in new[] { false, true })
        {
            c.Defines.ForcePeaceOnTotalOccupationOrFullScore = enabled;
            var ledger = new PeaceLedger(c, war, 0);
            float cost = ledger.Cost(PeaceConference.Round(c, war, draft));
            Check(cost > ledger.Budget && PeaceConference.BlockReason(c, war, draft, out var rejected) ==
                Loc.Format("peace.err.ally_unoccupied_cost", cost, ledger.Budget) && rejected is null,
                $"occupying only the leader still charges for a free ally (waiver={enabled})");
        }
        war.WarScore = attacking ? 99.49f : -99.49f;
        Check(PeaceConference.BlockReason(c, war, draft).Length > 0, "a score below the waiver still charges for the ally");
        war.WarScore = attacking ? 99.5f : -99.5f;
        Check(PeaceConference.BlockReason(c, war, draft).Length == 0, "the full-score waiver applies at the original threshold");
        war.WarScore = 0f;
        for (int p = 13; p <= 16; p++) Occupy(c, p, 1);
        Check(PeaceConference.BlockReason(c, war, draft, out var signed).Length == 0 &&
            signed.Provinces.SetEquals(draft.Provinces), "each ceded owner is now occupied");
    }

    private static (ulong State, uint Rng, int Price) ConfirmWrittenBorder(bool attacking, string sender, string recipient)
    {
        Loc.Language = sender;
        var c = World(attacking, counterattack: false);
        c.ConfigureSinglePlayer(0);
        c.Nations[1].IsHuman = true;
        var war = c.Wars[0];
        war.ClaimedStateMapIndex = 2;
        var draft = Paper(c, false);
        draft.Provinces.Add(9);
        Check(PeaceConference.BlockReason(c, war, draft, out var approved).Length == 0 &&
            approved.Provinces.SetEquals(Enumerable.Range(9, 4)) && draft.Provinces.SetEquals(new[] { 9 }),
            sender + " review rounds a goal without editing the original selection");
        float price = PeaceConference.Cost(c, war, approved);
        var send = WrittenPeaceCommand.From(draft);
        send.Apply(c);
        Loc.Language = recipient;
        var pending = war.PendingOffer;
        Check(send.Delivered && !war.Ended && pending is not null && pending.Provinces.SetEquals(approved.Provinces) &&
            price == PeaceConference.Cost(c, war, pending), recipient + " receives the priced border before signature");

        var answer = new AnswerPeaceOfferCommand { WarId = war.Id, IssuerId = 1, Accept = true };
        float oldRate = c.Defines.PeaceCostPerProvince;
        c.Defines.PeaceCostPerProvince = 500f;
        var refused = PeaceConference.BlockReason(c, war, pending);
        answer.Apply(c);
        Check(refused.Length > 0 && !war.Ended && war.LastNegotiation == refused &&
            ReferenceEquals(war.PendingOffer, pending) && c.ProvinceMap.ProvinceToNation[9] == 2,
            recipient + " rejects an unaffordable revised bill and retains the letter");

        c.Defines.PeaceCostPerProvince = oldRate;
        answer.Apply(c);
        Check(war.Ended && war.PendingOffer is null && approved.Provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == 1),
            recipient + " signs only after a fresh successful review");
        return (CampaignFingerprint.Of(c), c.Random.State, BitConverter.SingleToInt32Bits(price));
    }
}
