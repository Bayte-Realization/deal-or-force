using System;
using System.Linq;
using DealOrForce.Simulation;

static class OrganizationTests
{
    static void Check(bool ok, string text) { if (!ok) throw new Exception(text); Console.WriteLine("PASS organization: " + text); }

    static void CommonFundLoans()
    {
        var c = new Campaign(83);
        c.Defines.AiMayFoundOrganizations = false;
        for (var i = 0; i < 4; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 600 + i, Tag = "L" + i, Name = "Borrowing fixture " + i,
                Population = 1_000_000, Treasury = 20f, Gdp = 100f, IsHuman = true });
        foreach (var n in c.Nations)
            c.States.Add(new ScenarioState { MapIndex = 4001 + n.Id, Id = "loan_" + n.Id, Name = n.Name,
                NationMapIndex = n.MapIndex, NationId = n.Tag, Population = n.Population });
        var cells = Enumerable.Range(0, 8192).Select(i => (ushort)(4001 + i % 128 / 32)).ToArray();
        var flags = Enumerable.Range(0, 8192).Select(i => (ushort)(600 + i % 128 / 32)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, flags, 128, 64, _ => false));
        c.ConfigureSinglePlayer(0);
        foreach (var n in c.Nations) n.IsHuman = true;
        var org = InternationalOrganizations.Seed(c, "Lending council", "development", new[] { 0, 1, 2 });
        org.Budget = 5f;
        var debtor = c.NationById(0);

        bool Request(int issuer, int target)
        {
            var cmd = new OrganizationCommand { IssuerId = issuer, OrganizationId = org.Id,
                Action = "propose", Kind = OrganizationLoans.Kind, TargetId = target, Amount = 2f };
            cmd.Apply(c);
            return cmd.Changed;
        }
        void Vote(int issuer, bool yes) =>
            new OrganizationCommand { IssuerId = issuer, OrganizationId = org.Id, Action = "vote",
                MotionId = org.Motion.Id, Yes = yes }.Apply(c);
        void CloseVote()
        {
            DomesticCrisesTests.Day(c, org.Motion.EndsDay);
            InternationalOrganizations.Tick(c);
        }
        float Cash() => c.Nations.Sum(n => n.Treasury) + org.Budget;
        Check(!Request(1, 0) && !Request(3, 3), "organization loans are requested only by the seated borrower");
        Check(Request(0, 0) && org.Loans is null && org.Budget == 5f && debtor.Treasury == 20f, "a motion does not fund a loan");
        Vote(0, false); Vote(1, true); Vote(2, true); CloseVote();
        Check(org.LastOutcome == "loan_rejected" && org.Loans is null, "majority cannot impose a loan after borrower withdraws yes");
        Check(Request(0, 0), "borrower may request again after rejection");
        Vote(1, true); Vote(2, true); org.Budget = .1f; CloseVote();
        Check(org.LastOutcome == "loan_rejected" && org.Loans is null, "assembly rechecks available cash when funding");
        org.Budget = 5f;
        Check(Request(0, 0), "new funding can be tabled after a cash rejection");
        Vote(1, true); Vote(2, true);
        var cash = Cash(); CloseVote();
        var loan = org.Loans.Single();
        Check(org.LastOutcome == "loan_passed" && Math.Abs(loan.Remaining - 2.1f) < .00001f &&
            Math.Abs(Cash() - cash) < .0001f, "approved fixed-term loan is a transfer and records one fixed total");
        var afterIssue = debtor.Treasury;
        InternationalOrganizations.Tick(c);
        Check(debtor.Treasury == afterIssue && !Request(0, 0), "same-day review and a second application cannot issue twice");
        foreach (var id in new[] { 0, 1, 2 })
            new OrganizationCommand { IssuerId = id, OrganizationId = org.Id, Action = "leave" }.Apply(c);
        Check(org.Dissolved && loan.Remaining == loan.Total, "leaving and dissolution preserve outstanding principal and premium");
        var paidCash = Cash();
        DomesticCrisesTests.Day(c, loan.IssuedDay + 7);
        InternationalOrganizations.Tick(c);
        Check(org.Budget > 0f && loan.Remaining < loan.Total && Math.Abs(Cash() - paidCash) < .0001f,
            "a living former member repays the dissolved institution's estate");
        var balance = loan.Remaining;
        InternationalOrganizations.Tick(c);
        Check(loan.Remaining == balance, "repeat review cannot repay the same day twice");
        var snap = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "organization loans"), "organization loans");
        Check(snap.Success && snap.Campaign.Organizations.Single().Loans.Single().Remaining == balance,
            "organization receivable and its payment clock survive a host snapshot");
        snap.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        var lost = snap.Campaign.NationById(debtor.Id);
        var lostRegion = snap.Campaign.StatesOf(lost).Single();
        StatePartition.Annex(snap.Campaign, snap.Campaign.ProvinceMap.ProvincesOfState(lostRegion.MapIndex).ToArray(),
            snap.Campaign.NationById(1));
        Check(!snap.Campaign.HasOwnedLand(lost), "the indebted member has actually lost its last region");
        lost.Movement = new MovementState { Landless = true };
        LandlessFinance.EndState(snap.Campaign, lost);
        var estate = snap.Campaign.Organizations.Single();
        Check(estate.Loans.Single().WrittenOff == balance && estate.Budget == org.Budget,
            "a dissolved fund writes off the unpaid remainder without gaining cash");
        var resaved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(snap.Campaign,
            "exile debts"), "exile debts");
        var closed = resaved.Campaign?.Organizations.Single().Loans.Single();
        Check(resaved.Success && closed is { Remaining: 0f } && closed.WrittenOff == balance,
            $"a write-off survives a second network snapshot and stays distinct from a repayment {resaved.Warning} " +
            $"written off {closed?.WrittenOff} of {balance}, still due {closed?.Remaining}");
        DomesticCrisesTests.Day(c, loan.IssuedDay + OrganizationLoans.Weeks * 7);
        InternationalOrganizations.Tick(c);
        Check(loan.Remaining == 0f && Math.Abs(org.Budget - loan.Total) < .0001f &&
            Math.Abs(Cash() - paidCash) < .0001f, "maturity collects only the fixed total, with no second interest charge");
    }
    private static Campaign Assembly(int count = 0)
    {
        var c = new Campaign(82);
        for (var i = 0; i < 4; i++) c.Nations.Add(new Nation { Id = i, MapIndex = 500+i, Tag = "O"+i,
            Name = "Country " + i, Population = 1000000, Treasury = 20, PoliticalPoints = 100, Gdp = 100, IsHuman = true });
        c.ScenarioId = "org_fixture";
        foreach (var n in c.Nations) c.States.Add(new ScenarioState { MapIndex = 3001 + n.Id, Id = "org_" + n.Id, Name = "Region " + n.Id,
            NationMapIndex = n.MapIndex, NationId = n.Tag, Population = n.Population });
        var cells = Enumerable.Range(0, 8192).Select(i => (ushort)(3001 + i % 128 / 32)).ToArray();
        var flags = Enumerable.Range(0, 8192).Select(i => (ushort)(500 + i % 128 / 32)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, flags, 128, 64, _ => false));
        c.ConfigureSinglePlayer(0); foreach (var n in c.Nations) n.IsHuman = true;
        if (count > 0) c.Defines.AiMayFoundOrganizations = false;
        for (int i = 0; i < count; i++)
            InternationalOrganizations.Seed(c, $"Council {i}", "development", new[] { 0, 1, 2 });
        if (count > 0) DomesticCrisesTests.Day(c, 7);
        return c;
    }

    private static bool ReviewIntact(bool weekly)
    {
        static System.Collections.Generic.IEnumerable<int> Steps(Campaign c, bool week) =>
            week ? OrganizationDynamics.TickStages(c) : InternationalOrganizations.TickStages(c);

        var expected = Assembly(16);
        var actual = Assembly(16);
        var other = Assembly(1);
        foreach (var _ in Steps(expected, weekly)) { }
        using var pass = Steps(actual, weekly).GetEnumerator();
        if (!pass.MoveNext()) throw new Exception("No review boundary observed");
        foreach (var _ in Steps(other, weekly)) { }
        while (pass.MoveNext()) { }
        return actual.Organizations.Zip(expected.Organizations).All(pair =>
            pair.First.LastReviewDay == pair.Second.LastReviewDay &&
            pair.First.PeakMembers == pair.Second.PeakMembers &&
            pair.First.Cohesion == pair.Second.Cohesion && pair.First.Budget == pair.Second.Budget)
            && actual.Nations.Select(n => n.Treasury).SequenceEqual(expected.Nations.Select(n => n.Treasury))
            && CampaignFingerprint.Of(actual) == CampaignFingerprint.Of(expected);
    }

    private static bool AdmissionAtWar()
    {
        var c = Assembly(1);
        var org = c.Organizations.Single();
        new OrganizationCommand { IssuerId = 0, OrganizationId = org.Id, Action = "propose",
            Kind = "admission", TargetId = 3 }.Apply(c);
        var vote = org.Motion ?? throw new Exception("Admission vote expected");
        vote.Votes[1] = vote.Votes[2] = true;
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 3, DefenderId = 1 });
        DomesticCrisesTests.Day(c, vote.EndsDay);
        if (!CampaignDiplomacy.AtWar(c, 3, 1)) throw new Exception("War must be active at close");
        InternationalOrganizations.Tick(c);
        return org.Motion == null && org.Invitations.Count == 0 &&
            org.LastYes == 3 && org.LastVoters == 3 && org.LastOutcome == "admission_rejected";
    }

    private static void DefenceThresholds()
    {
        var c = Assembly();
        var a = InternationalOrganizations.Seed(c, "First", "collective_defence", new[] { 0, 1, 2 });
        var b = InternationalOrganizations.Seed(c, "Second", "collective_defence", new[] { 0, 1, 3 });
        int[] Partners() => InternationalOrganizations.DefencePartners(c, 0).ToArray();
        var first = AiStatecraft.AcquireDiplomaticLod(c);
        Check(first.DefencePartners.Count == 5 && Partners().SequenceEqual(new[] { 1, 2, 3 }),
            "two overlapping pacts count a shared ally once, in membership order");

        a.Cohesion = b.Cohesion = .24f;
        var below = AiStatecraft.AcquireDiplomaticLod(c);
        Check(Partners().Length == 0 && below.DefencePartners.Count == 0 &&
              first.DefencePartners.Count == 5, "two simultaneous drops suspend both pacts and retain the prior snapshot");
        a.Cohesion = b.Cohesion = .25f;
        var restored = AiStatecraft.AcquireDiplomaticLod(c);
        Check(Partners().SequenceEqual(new[] { 1, 2, 3 }) && restored.DefencePartners.SetEquals(first.DefencePartners) &&
              below.DefencePartners.Count == 0, "both pacts resume at the exact threshold without changing old results");
        a.Cohesion = .24f;
        Check(Partners().SequenceEqual(new[] { 1, 3 }), "only the remaining charter binds the shared members");
        a.Cohesion = .25f;
        b.Cohesion = .24f;
        Check(Partners().SequenceEqual(new[] { 1, 2 }), "same-size pacts can exchange roles without keeping the wrong allies");
    }

    public static void Run()
    {
        CommonFundLoans();
        DefenceThresholds();
        var previous = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            Check(ReviewIntact(false), "another campaign between daily assemblies cannot skip members or their dues");
            Check(ReviewIntact(true), "weekly cohesion still visits every council after a second world takes a turn");
        }
        finally { Campaign.StageOverdueOverride = previous; }
        Check(AdmissionAtWar(), "a war during admission preserves the tally but prevents a false invitation success");

        var c = Assembly();
        var create = new OrganizationCommand { IssuerId = 0, Action = "create", Name = "A council", CharterId = "development" };
        create.Apply(c); var o = c.Organizations.Single();
        Check(create.Changed && o.Members.SequenceEqual(new[] {0}) && o.Budget == .25f && c.NationById(0).Treasury == 19.75f,
            "founding moves a real deposit into a separate entity");
        create.Apply(c); Check(c.Organizations.Count == 1 && c.NationById(0).Treasury == 19.75f, "duplicate creation cannot charge again");
        var invite = new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "admission", TargetId = 1 };
        invite.Apply(c); Check(o.Motion is not null && !o.Members.Contains(1), "proposing admission does not force membership");
        DomesticCrisesTests.Day(c, o.Motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.Invitations.Contains(1) && !o.Members.Contains(1), "assembly approval creates an invitation requiring consent");
        new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "join" }.Apply(c);
        Check(o.Members.Contains(1), "invited country makes its own accession decision");
        new OrganizationCommand { IssuerId = 2, OrganizationId = o.Id, Action = "join" }.Apply(c);
        Check(!o.Members.Contains(2), "uninvited outsiders cannot silently join");
        var total = c.Nations.Sum(n => n.Treasury) + o.Budget;
        DomesticCrisesTests.Day(c, 28); InternationalOrganizations.Tick(c);
        Check(Math.Abs(c.Nations.Sum(n => n.Treasury) + o.Budget - total) < .0001f, "weekly dues conserve money");
        var budget = o.Budget; InternationalOrganizations.Tick(c); Check(o.Budget == budget, "repeat review cannot collect dues twice");
        new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "grant", TargetId = 1, Amount = .1f }.Apply(c);
        var motion = o.Motion; Check(motion is not null, "a member can table a real grant");
        new OrganizationCommand { IssuerId = 2, OrganizationId = o.Id, Action = "vote", MotionId = motion.Id, Yes = true }.Apply(c);
        Check(!motion.Votes.ContainsKey(2), "an outsider cannot vote");
        new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "vote", MotionId = motion.Id, Yes = false }.Apply(c);
        DomesticCrisesTests.Day(c, motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.LastOutcome == "grant_rejected", "one of two is not an assembly majority");
        new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "grant", TargetId = 1, Amount = .1f }.Apply(c);
        motion = o.Motion; new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "vote", MotionId = motion.Id, Yes = true }.Apply(c);
        var receiver = c.NationById(1).Treasury; budget = o.Budget;
        var receiverDues = (motion.EndsDay - o.FoundedDay) % 7 == 0 ? InternationalOrganizations.Dues(c, o, c.NationById(1)) : 0;
        DomesticCrisesTests.Day(c, motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.LastOutcome == "grant_passed" && Math.Abs(c.NationById(1).Treasury - receiver - .1f + receiverDues) < .0001f && o.Budget <= budget,
            "approved aid is funded, not conjured");
        var snap = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "organizations"), "organizations");
        Check(snap.Success && snap.Campaign.Organizations.Single().Members.Count == 2, "organizations survive host snapshots: " + snap.Warning);
        var defence = InternationalOrganizations.Seed(c, "Defence", "collective_defence", new[] {0,1,2});
        Check(InternationalOrganizations.DefencePartners(c, 0).SequenceEqual(new[]{1,2}) && CampaignDiplomacy.Peek(c,0,1)?.Stance != DiplomaticStance.Allied,
            "common defence is not a web of bilateral alliance records");
        var war = new StrategicWar { Id=1,AttackerId=3,DefenderId=0 }; c.Wars.Add(war);
        var answer = new OrganizationCommand { IssuerId=2,OrganizationId=defence.Id,Action="defend",WarId=war.Id };
        var beforeDefence = CampaignFingerprint.Of(c);
        Check(InternationalOrganizations.Refusal(c,answer)=="" && beforeDefence==CampaignFingerprint.Of(c), "human defence-call preview is read-only");
        answer.Apply(c); Check(war.IsDefending(2) && !war.IsAttacking(2), "a member explicitly joins the existing defensive side, not a second war");
        beforeDefence=CampaignFingerprint.Of(c); answer.Apply(c);
        Check(beforeDefence==CampaignFingerprint.Of(c), "the same collective-defence call cannot be answered twice");
        war.Ended=true;
        var admission = new OrganizationCommand { IssuerId=0,OrganizationId=defence.Id,Action="propose",Kind="admission",TargetId=3 };
        admission.Apply(c); var defenceMotion=defence.Motion;
        new OrganizationCommand { IssuerId=1,OrganizationId=defence.Id,Action="vote",MotionId=defenceMotion.Id,Yes=true }.Apply(c);
        new OrganizationCommand { IssuerId=2,OrganizationId=defence.Id,Action="vote",MotionId=defenceMotion.Id,Yes=false }.Apply(c);
        DomesticCrisesTests.Day(c,defenceMotion.EndsDay); InternationalOrganizations.Tick(c);
        Check(!defence.Invitations.Contains(3) && defence.LastOutcome=="admission_rejected", "one explicit veto defeats an otherwise supported unanimity motion");
        // Leadership & challenger calculation:
        c.NationById(0).Gdp = 500; c.NationById(1).Gdp = 320; c.NationById(2).Gdp = 80;
        Check(InternationalOrganizations.Leader(c, defence)?.Id == 0 && InternationalOrganizations.Challenger(c, defence)?.Id == 1,
            "leading power and challenger are derived from member weight");
        // Doctrine proposal and adoption:
        var docCmd = new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "doctrine", Subject = "common_market" };
        docCmd.Apply(c);
        Check(o.Motion is not null && o.Motion.Kind == "doctrine" && o.Motion.Subject == "common_market",
            "a member can propose a bloc doctrine");
        new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "vote", MotionId = o.Motion.Id, Yes = true }.Apply(c);
        var beforeDocHash = CampaignFingerprint.Of(c);
        DomesticCrisesTests.Day(c, o.Motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.DoctrineId == "common_market" && o.LastOutcome == "doctrine_passed" && CampaignFingerprint.Of(c) != beforeDocHash,
            "approved bloc doctrine takes effect and moves the campaign fingerprint");
        Check(InternationalOrganizations.Refusal(c, new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "doctrine", Subject = "common_market" }).Length > 0,
            "cannot propose a doctrine already in force");
        // Multilateral sanctions resolution:
        Check(InternationalOrganizations.Refusal(c, new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "sanction", TargetId = 1 }).Length > 0,
            "an organization cannot vote collective sanctions against its own member");
        var sanctionCmd = new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "sanction", TargetId = 3 };
        sanctionCmd.Apply(c);
        new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "vote", MotionId = o.Motion.Id, Yes = true }.Apply(c);
        DomesticCrisesTests.Day(c, o.Motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.LastOutcome == "sanction_passed" &&
              o.Members.All(m => CampaignDiplomacy.Peek(c, m, 3)?.EmbargoBy(m) == true),
            "passed multilateral sanctions resolution imposes an embargo from every member onto the target");
        var liftCmd = new OrganizationCommand { IssuerId = 0, OrganizationId = o.Id, Action = "propose", Kind = "lift_sanction", TargetId = 3 };
        liftCmd.Apply(c);
        new OrganizationCommand { IssuerId = 1, OrganizationId = o.Id, Action = "vote", MotionId = o.Motion.Id, Yes = true }.Apply(c);
        DomesticCrisesTests.Day(c, o.Motion.EndsDay); InternationalOrganizations.Tick(c);
        Check(o.LastOutcome == "lift_sanction_passed" &&
              o.Members.All(m => CampaignDiplomacy.Peek(c, m, 3)?.EmbargoBy(m) != true),
            "passed lift-sanctions resolution lifts members' embargoes on the target");
        new OrganizationCommand { IssuerId = 1, OrganizationId = defence.Id, Action = "leave" }.Apply(c);
        Check(!InternationalOrganizations.DefencePartners(c,0).Contains(1) && CampaignDiplomacy.Peek(c,0,1).TruceUntil > c.ElapsedDays,
            "leaving actually removes the obligation and creates a cooling-off truce");
        // Collective sanctions: the assembly's embargo is every member's own embargo switch
        // thrown together by a vote - Article 16 as a motion rather than as a script.
        var council = InternationalOrganizations.Seed(c, "Sanctions council", "cooperation", new[] { 0, 1, 2 });
        var againstMember = new OrganizationCommand { IssuerId = 0, OrganizationId = council.Id, Action = "propose", Kind = "sanction", TargetId = 1 };
        Check(InternationalOrganizations.Refusal(c, againstMember).Length > 0, "sanctions cannot name a member of the assembly");
        var noEmbargoLift = new OrganizationCommand { IssuerId = 0, OrganizationId = council.Id, Action = "propose", Kind = "lift_sanction", TargetId = 3 };
        Check(InternationalOrganizations.Refusal(c, noEmbargoLift).Length > 0, "lifting needs an embargo actually in force");
        var sanction = new OrganizationCommand { IssuerId = 0, OrganizationId = council.Id, Action = "propose", Kind = "sanction", TargetId = 3 };
        sanction.Apply(c); var sanctionMotion = council.Motion;
        Check(sanctionMotion is { Kind: "sanction" }, "a member can table a collective-sanctions vote");
        new OrganizationCommand { IssuerId = 1, OrganizationId = council.Id, Action = "vote", MotionId = sanctionMotion.Id, Yes = true }.Apply(c);
        DomesticCrisesTests.Day(c, sanctionMotion.EndsDay); InternationalOrganizations.Tick(c);
        Check(council.LastOutcome == "sanction_passed", "two of three members carry a sanctions resolution");
        Check(new[] { 0, 1, 2 }.All(id => CampaignDiplomacy.Peek(c, id, 3)?.EmbargoBy(id) == true),
            "every member's embargo follows the resolution, including the abstaining one");
        var lift = new OrganizationCommand { IssuerId = 2, OrganizationId = council.Id, Action = "propose", Kind = "lift_sanction", TargetId = 3 };
        lift.Apply(c); var liftMotion = council.Motion;
        new OrganizationCommand { IssuerId = 0, OrganizationId = council.Id, Action = "vote", MotionId = liftMotion.Id, Yes = true }.Apply(c);
        new OrganizationCommand { IssuerId = 1, OrganizationId = council.Id, Action = "vote", MotionId = liftMotion.Id, Yes = true }.Apply(c);
        DomesticCrisesTests.Day(c, liftMotion.EndsDay); InternationalOrganizations.Tick(c);
        Check(council.LastOutcome == "lift_sanction_passed" && new[] { 0, 1, 2 }.All(id => CampaignDiplomacy.Peek(c, id, 3)?.EmbargoBy(id) == false),
            "the same assembly can lift what it imposed");
        c.FeatureOverrides["organizations"] = false;
        var before = CampaignFingerprint.Of(c); InternationalOrganizations.Tick(c);
        new OrganizationCommand { IssuerId = 3, Action = "create", Name = "Disabled", CharterId = "cooperation" }.Apply(c);
        Check(before == CampaignFingerprint.Of(c) && !InternationalOrganizations.DefencePartners(c,0).Any(), "feature switch freezes actions and obligations");
        Check(NetworkCommandCodec.TryEncode(invite, out var kind, out var json) && NetworkCommandCodec.TryDecode(kind, json, out var decoded) && decoded is OrganizationCommand,
            "assembly commands use the real whitelisted network codec");
    }
}
