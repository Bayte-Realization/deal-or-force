// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

static partial class DealTests
{
    private static void ReviewAndReplay()
    {
        ReviewScope();
        MixedCreditPreview();
        ReplayAndSnapshot();
    }

    private static void ReviewScope()
    {
        var (world, giver, recipient) = Setup();
        var offer = new Ultimatum.Deal(new Ultimatum.Side { Cash = 2 }, new());
        var initial = Ultimatum.ReviewDeal(world, giver, recipient, offer);
        Check(initial.Valid, "the baseline offer can be signed");
        giver.Treasury += 7;
        recipient.Treasury += 3;
        world.MarkMapChanged();
        Check(initial == Ultimatum.ReviewDeal(world, giver, recipient, offer),
            "unrelated balances and a map revision preserve an unchanged quote");
        offer.From.Cash = MathF.BitIncrement(offer.From.Cash);
        Check(initial != Ultimatum.ReviewDeal(world, giver, recipient, offer),
            "an exact in-place payment edit reopens review even below display precision");
        offer.From.Cash = 2;
        giver.Treasury = 1;
        Check(!Ultimatum.ReviewDeal(world, giver, recipient, offer).Valid, "insufficient funds disarm the offer");
        giver.Treasury = 100;
        var (other, a, b) = Setup();
        Check(initial != Ultimatum.ReviewDeal(other, a, b, offer), "another campaign cannot inherit old confirmation");
    }

    private static void MixedCreditPreview()
    {
        var (world, giver, recipient) = Setup();
        world.ConfigureSinglePlayer(recipient.Id);
        recipient.PublicDebt = 500;
        var deal = new Ultimatum.Deal(new Ultimatum.Side { Cash = 40, SovereignCredit = true }, new());
        var before = CampaignFingerprint.Of(world);
        var quote = Ultimatum.QuoteSettlement(world, giver, recipient, deal);
        var review = Ultimatum.ReviewDeal(world, giver, recipient, deal);
        var assessment = Ultimatum.AssessNegotiatedDeal(world, giver, recipient, deal);
        var summary = Ultimatum.DealSummary(world, giver, recipient, deal);
        Check(Ultimatum.SovereignCreditAmount(giver, recipient) == 25 && quote.From.CreditSent == 15 &&
            quote.To.DebtPaid == 15, "credit uses the 60 remaining after the 40 payment");
        Check(assessment.Valid && assessment.FromTreasuryAfter == 45 && assessment.ToTreasuryAfter == 140,
            "mixed credit preview gives the actual balances");
        Check(summary.Contains(Fmt.Money(15), StringComparison.Ordinal) && before == CampaignFingerprint.Of(world),
            "the readable credit matches the preview without moving money");
        giver.Treasury += 4;
        Check(review != Ultimatum.ReviewDeal(world, giver, recipient, deal), "a different credit amount requires another review");
        giver.Treasury -= 4;
        CheckAccepted(Ultimatum.ResolveAgreedDeal(world, giver, recipient, deal));
        Check(giver.Treasury == quote.From.Balance && recipient.Treasury == quote.To.Balance &&
            recipient.PublicDebt == 485, "signed balances and debt match mixed payment preview");
    }
}
