using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class DebtExampleTests
{
    [TestSuite("--debt-examples-only", Order = 3198, IncludeInDefaultRun = false,
        Description = "Documented principal payments, neighbouring cabinets, stale terms and standing orders.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try { Verify(); }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Verify()
    {
        var c = Campaign.CreateBootstrap(42);
        Check(ScenarioWorldCheck.AttachMap(c, out _), "the opening map attaches");
        var source = c.NationByTag("DEU");
        var recipient = c.NationByTag("POL");
        Check(source.Population > 0 && recipient.Population > 0 &&
            CampaignDiplomacy.Neighbours(c, recipient.MapIndex).Contains(source.MapIndex),
            "the two cabinets represent populated countries sharing a real border");
        c.ConfigureSinglePlayer(recipient.Id);
        new StartPoliticalCareersCommand { IssuerId = recipient.Id }.Apply(c);
        PartyPolitics.PrepareForCareers(c, source);
        PoliticalCareers.Sync(c, source);
        var d = c.Defines;
        d.DebtExamplesEnabled = true;
        d.PopularityReviewDays = 7;
        d.MandateDebtStep = .02f;
        d.MandateDurationDays = 182;
        d.DebtExamplePeriodDays = 28;
        d.DebtExampleMaxPayment = .005f;

        // Start each term at the same principal, with the same cabinet and no arrears.
        var openingGdp = source.Gdp;
        PoliticalMandate Begin()
        {
            if (PoliticalCareers.Mandate(c, source) is { } prior) Day(c, prior.NextDay);
            source.Gdp = openingGdp;
            Prepare(source);
            new AdoptPoliticalMandateCommand { IssuerId = source.Id, Goal = "debt" }.Apply(c);
            var active = PoliticalCareers.Mandate(c, source);
            Check(active is { Active: true, Audit: not null } &&
                active.Audit.OpeningPrincipal == source.PublicDebt && active.Audit.OpeningGdp == source.Gdp,
                "a fresh term records its opening balance sheet");
            return active;
        }
        void Pay(float share) => new ManageDebtCommand
            { IssuerId = source.Id, Action = "repay", Amount = openingGdp * share }.Apply(c);

        void Complete(PoliticalMandate active)
        {
            var kept = active.Kept;
            Day(c, active.DueDay - d.PopularityReviewDays);
            PoliticalMandates.Review(c, source);
            Check(active.Active && active.MetAtReview && active.Example is null,
                "one good review does not publish an example");
            Day(c, active.DueDay);
            PoliticalMandates.Review(c, source);
            Check(!active.Active && active.Kept == kept + 1, "the ratio target held through both reviews");
        }

        var m = Begin();
        source.Gdp *= 1.1f;
        Complete(m);
        Check(m.Example is null, "GDP growth alone earns no example");

        m = Begin();
        source.PublicDebt -= openingGdp * .03f;
        Complete(m);
        Check(m.Example is null, "a principal write-off without payment earns no example");

        m = Begin();
        var opening = source.PublicDebt;
        Pay(.03f);
        source.PublicDebt = opening;
        source.Gdp *= 1.1f;
        Complete(m);
        Check(m.Example is null, "paying and re-borrowing leaves no net principal reduction");

        m = Begin();
        Pay(.012f);
        Pay(.011f);
        Complete(m);
        var record = m.Example;
        Check(record is { Adopted: 0 } && record.PublishedDay == c.ElapsedDays &&
            record.After < record.Before && Near(record.LargestShare, .012f),
            "two actual repayments publish the largest individual share, not their sum");

        Prepare(recipient);
        var relation = CampaignDiplomacy.Get(c, recipient.Id, source.Id);
        relation.Stance = DiplomaticStance.Friendly;
        var distant = c.Nations.First(n => n != source && n != recipient && n.Population > 0 &&
            n.Movement is null && !c.IsRetired(n) && !CampaignDiplomacy.Neighbours(c, n.MapIndex).Contains(source.MapIndex));
        Check(PoliticalMandates.ReferenceCabinet(c, distant, .8f) is null,
            "a publication does not leak to a distant cabinet");
        var issued = record.PublishedDay;
        AdoptPoliticalMandateCommand Import(int day) => new()
            { IssuerId = recipient.Id, Goal = "debt", SourceId = source.Id, SourceDay = day };
        var before = CampaignFingerprint.Of(c);
        var offer = PoliticalMandates.ReferenceCabinet(c, recipient, CountryConditions.DebtRatio(recipient));
        _ = PoliticalMandates.Summary(c, source);
        _ = PoliticalMandates.Choices(c, recipient);
        Check(offer == source && before == CampaignFingerprint.Of(c),
            "finding and reading the neighbour's offer leaves state and RNG unchanged");

        void Reject(int day, string reason)
        {
            var stamp = CampaignFingerprint.Of(c);
            Import(day).Apply(c);
            Check(stamp == CampaignFingerprint.Of(c) && record.Adopted == 0 &&
                PoliticalCareers.Mandate(c, recipient) is null, reason);
        }

        Reject(issued - 1, "wrong publication date cannot charge the cabinet");
        relation.Stance = DiplomaticStance.Rival;
        Reject(issued, "a former partner that became a rival cannot supply the rule");
        relation.Stance = DiplomaticStance.Friendly;
        var cash = recipient.Treasury;
        recipient.Treasury = 0;
        Reject(issued, "a stale forecast does not authorise an unaffordable payment");
        recipient.Treasury = cash;
        d.DebtExamplesEnabled = false;
        Reject(issued, "a disabled rule cannot be imported");
        d.DebtExamplesEnabled = true;
        var lifetime = d.DebtExampleLifetimeDays;
        d.DebtExampleLifetimeDays = 1;
        Day(c, issued + 2);
        Reject(issued, "an expired publication cannot be imported");
        d.DebtExampleLifetimeDays = lifetime;

        var command = Import(issued);
        Check(NetworkCommandCodec.TryEncode(command, out var type, out var json), "import command encodes");
        Check(NetworkCommandCodec.TryDecode(type, json, out var decoded), "import command decodes");
        var debt = recipient.PublicDebt;
        var organisation = PartyPolitics.RulingOf(recipient).Organisation;
        decoded.Apply(c);
        var accepted = PoliticalCareers.Mandate(c, recipient);
        var paid = debt - recipient.PublicDebt;
        Check(accepted is { Active: true, Audit: not null } && accepted.Audit.SourceId == source.Id &&
            accepted.Audit.SourceDay == issued && record.Adopted == 1 &&
            PartyPolitics.RulingOf(recipient).Organisation == organisation - d.MandateOrganisationCost,
            "import fixes the publication and charges the recipient exactly once");
        var audit = accepted.Audit;
        Check(paid > 0 && Near(paid / recipient.Gdp, d.DebtExampleMaxPayment) &&
            Near(paid, cash - recipient.Treasury) && Near(audit.Paid, paid) && audit.LastOrderDay == c.ElapsedDays,
            "first order spends cash and honours the host country limit");

        before = CampaignFingerprint.Of(c);
        command.Apply(c);
        PoliticalMandates.Review(c, recipient);
        PoliticalMandates.PayDownDebt(c, recipient, AiFiscalPolicy.Assess(c, recipient, d.AiTreasuryFloor));
        Check(record.Adopted == 1 && before == CampaignFingerprint.Of(c),
            "replay, repeat review and ordinary budget tick cannot double-charge");
        audit.LastOrderDay++;
        Check(before != CampaignFingerprint.Of(c), "order timing participates in the campaign fingerprint");
        audit.LastOrderDay--;
        record.Adopted++;
        Check(before != CampaignFingerprint.Of(c), "the import count participates in the campaign fingerprint");
        record.Adopted--;
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "examples"), "examples");
        Check(restored.Success, "network snapshot round trip " + restored.Warning);
        var copy = restored.Campaign;
        var saved = PoliticalCareers.Mandate(copy, copy.NationById(recipient.Id))?.Audit;
        Check(saved is not null && saved.SourceDay == issued && saved.SourceId == source.Id &&
            saved.LastOrderDay == audit.LastOrderDay && saved.Paid == audit.Paid && saved.Limit == audit.Limit &&
            saved.Period == audit.Period && PoliticalCareers.Mandate(copy, copy.NationById(source.Id))?.Example?.Adopted == 1,
            "source publication, payment history and next order terms survive reload");

        var firstDay = audit.LastOrderDay;
        var after = recipient.PublicDebt;
        Day(c, firstDay + audit.Period - 1);
        PoliticalMandates.Review(c, recipient);
        Check(recipient.PublicDebt == after, "no premature second payment");
        d.DebtExamplesEnabled = false;
        Day(c, firstDay + audit.Period);
        PoliticalMandates.Review(c, recipient);
        Check(recipient.PublicDebt == after && audit.LastOrderDay == firstDay, "disabled standing orders stay dormant");
        d.DebtExamplesEnabled = true;
        Day(c, firstDay + audit.Period + d.PopularityReviewDays);
        PoliticalMandates.Review(c, recipient);
        Check(recipient.PublicDebt < after && audit.LastOrderDay == c.ElapsedDays && record.Adopted == 1,
            "the next payment is not another import");
    }

    private static void Prepare(Nation n)
    {
        PartyPolitics.RulingOf(n).Organisation = .8f;
        n.DebtMechanicActive = n.DebtInitialized = true;
        n.DebtCondition = DebtCondition.Current;
        n.DebtArrears = n.PaymentArrears = n.DebtIssuedWeekly = 0;
        n.PublicDebt = n.Gdp * .8f;
        n.Treasury = n.Gdp * .5f;
        n.WeeklyBalance = 0;
        n.WeeklyExpenses = n.Gdp * .005f;
    }

    private static bool Near(float x, float y) => MathF.Abs(x - y) <= .00001f * MathF.Max(1f, MathF.Abs(x));

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Check(bool success, string description)
    {
        if (!success) throw new InvalidOperationException("Debt examples: " + description);
        Console.WriteLine("PASS debt examples: " + description);
    }
}
