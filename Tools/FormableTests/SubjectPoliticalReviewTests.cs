// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class SubjectPoliticalReviewTests
{
    [TestSuite("--subject-political-review-only", Order = 3307, IncludeInDefaultRun = false,
        Description = "Dated foreign backing, local decisions, player consent and automatic review limits.")]
    public static void Run()
    {
        PolicyCases();
        PlayedCountry();
        Persistence();
        AutomaticMerge();
        RebellionCalls();
    }

    internal static void PolicyCases()
    {
        Networks();
        Opposition();
        Coalition();
        ReviewSlots();
        Defaults();
        NoCascade();
    }

    private static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException("subject policy " + text);
        Console.WriteLine("PASS subject policy " + text);
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, (long)day * 24);

    private static Campaign Fixture()
    {
        var c = new Campaign(733, new Defines()) { ScenarioId = "subject_policy" };
        c.Defines.SubjectLocalConsent = true;
        c.Defines.SubjectPoliticalReview = true;
        for (int id = 0; id < 6; id++)
        {
            c.Nations.Add(new Nation
            {
                Id = id, MapIndex = 800 + id, Tag = $"QP{id}", Name = $"Country {id}",
                Treasury = 40f, Gdp = 60f, Population = 15_000_000, Stability = .8f, StandardOfLiving = .7f
            });
        }
        foreach (var id in new[] { 1, 2 })
        {
            var local = c.Nations[id];
            local.OverlordId = 0;
            local.SubjectType = "satellite";
            local.SubjectSinceDay = 0;
            local.LibertyDesire = .30f;
        }
        c.ConfigureSinglePlayer(5);
        Day(c, 1200);
        return c;
    }

    private static void Networks()
    {
        var c = Fixture(); var local = c.Nations[1]; var a = c.Nations[3]; var b = c.Nations[4];
        Check(!SubjectBacking.AiOpportunity(c, a, local), "a healthy administration offers no automatic opening");
        local.LibertyDesire = .75f;
        Check(SubjectBacking.AiOpportunity(c, a, local), "a genuinely discontented subject is a possible target");
        SubjectBacking.Record(c, a, local);
        Check(!SubjectBacking.AiOpportunity(c, b, local), "a second sponsor cannot stack AI agitation on the same day");
        Day(c, 1260);
        SubjectBacking.Record(c, b, local);
        Day(c, 1380);
        SubjectBacking.Refresh(c, local);
        Check(local.SubjectForeignBackers.Count == 1 && SubjectBacking.Live(c, local, b.Id),
            "a later sponsor does not renew the first");
        b.RetiredDay = 1380;
        SubjectBacking.Refresh(c, local);
        Check(local.SubjectForeignBackers.Count == 0 && local.SubjectBackingTerms is null,
            "a retired sponsor cannot contribute");
        local.SubjectForeignBackers.Add(a.Id);
        SubjectBacking.Refresh(c, local);
        Check(local.SubjectForeignBackers.Count == 0, "missing dates confer no permanent support");
        SubjectBacking.Record(c, a, local);
        local.OverlordId = b.Id;
        Check(!SubjectBacking.Live(c, local, a.Id), "the previous senior was the target of the promise");
        SubjectPolitics.Reparent(c, local, 0);
        Check(local.SubjectBackingTerms is null && local.SubjectForeignBackers.Count == 0, "a transferred network is cleared");
    }

    private static void Opposition()
    {
        var c = Fixture(); var senior = c.Nations[0]; var local = c.Nations[1]; var peer = c.Nations[2];
        var sponsor = c.Nations[3];
        SubjectPolitics.AlertPeers(c, senior, local);
        var operation = new CovertOperationDefinition { Effect = "opposition", Power = 1 };
        SubjectBacking.CovertPressure(c, sponsor, senior, operation);
        Check(peer.SubjectLibertyModifier == 0f && peer.SubjectForeignBackers.Count == 0,
            "operations aimed elsewhere do not recruit a satisfied neighbour");
        local.LibertyDesire = .70f;
        SubjectBacking.Direct(c, sponsor, local, .2f);
        Check(local.LastForeignAgitationDay == 1200 && SubjectBacking.Live(c, local, sponsor.Id),
            "indirect channels also date their pledge");
        SubjectPolitics.SettlePressure(c, senior, local, true);
        Check(MathF.Abs(local.SubjectLibertyModifier - .165f) < .00001f, "a week clears seven days of positive pressure");
    }

    private static void Coalition()
    {
        var c = Fixture(); var senior = c.Nations[0]; var lead = c.Nations[1]; var peer = c.Nations[2];
        lead.SubjectConspiring = peer.SubjectConspiring = true;
        lead.LibertyDesire = .92f;
        Check(!SubjectPolitics.Joins(c, senior, lead, peer), "an old pact cannot draft a satisfied administration");
        SubjectPolitics.SettlePressure(c, senior, peer, true);
        Check(!peer.SubjectConspiring, "a settled administration leaves the old pact");
        peer.LibertyDesire = .70f; peer.SubjectConspiring = true;
        Check(SubjectPolitics.Joins(c, senior, lead, peer), "current discontent and an active pact still form a coalition");
        Day(c, 80);
        Check(!SubjectPolitics.Joins(c, senior, lead, peer), "ordinary pressure respects the charter");
        senior.Stability = .2f;
        Check(SubjectPolitics.Joins(c, senior, lead, peer) && SubjectConsent.WeeklyRisk(c, senior, lead) > 0,
            "a genuine crisis can provoke an early armed response");
        peer.IsHuman = true;
        Check(!SubjectPolitics.Joins(c, senior, lead, peer) && !SubjectPolitics.MayAct(c, peer),
            "the computer never volunteers a played subject");
    }

    private static void ReviewSlots()
    {
        var c = Fixture(); var senior = c.Nations[0]; var local = c.Nations[1];
        var used = new HashSet<int>();
        Day(c, 2);
        Check(SubjectPolitics.ReviewAvailable(c, senior, used, true), "a review week has an available place");
        local.SubjectIntegrating = true;
        if (SubjectPolitics.UsedReview(c, senior, local, false)) used.Add(senior.Id);
        Check(!SubjectPolitics.ReviewAvailable(c, senior, used, true), "another subject cannot start on the same review");
        Check(!SubjectPolitics.ReviewAvailable(c, senior, null, false), "a day between weekly settlements is not a new review");
        Day(c, 9);
        Check(!SubjectPolitics.ReviewAvailable(c, senior, new(), true), "the following week is not already due");
        Day(c, 184);
        Check(SubjectPolitics.ReviewAvailable(c, senior, new(), true), "a later review is possible");
    }

    private static void Defaults()
    {
        var c = Fixture(); var senior = c.Nations[0]; var local = c.Nations[1]; var peer = c.Nations[2];
        c.Defines.SubjectPoliticalReview = false;
        SubjectPolitics.AlertPeers(c, senior, local);
        Check(peer.SubjectLibertyModifier == .08f, "the previous behaviour remains available");
        SubjectBacking.Record(c, c.Nations[3], local);
        Check(local.SubjectBackingTerms is null, "a legacy world does not create new clocks");
    }

    private static void NoCascade()
    {
        var c = Fixture(); var safe = c.Nations[1]; var senior = c.Nations[0];
        safe.SubjectConspiring = true;
        Check(!SubjectPolitics.PactMember(c, senior, safe), "an obsolete pact provides no population or strength");
        SubjectPolitics.Commit(c, safe, false);
        Check(safe.SubjectLibertyModifier == 0f, "a new recruit cannot repeatedly reward the same instigator");
        safe.LibertyDesire = .5f;
        var type = SubjectCatalog.Of(safe.SubjectType);
        SubjectPolitics.EaseDuringGrace(c, safe, type, false);
        Check(safe.LibertyDesire == .5f, "the weekly compact does not clear a week of pressure every day");
        SubjectPolitics.EaseDuringGrace(c, safe, type, true);
        Check(safe.LibertyDesire < .5f, "settling during grace still applies on the economic week");
    }

    private static void PlayedCountry()
    {
        var c = Fixture(); var senior = c.Nations[0]; var local = c.Nations[1];
        local.IsHuman = true;
        Check(SubjectInteractions.TriggerSubjectRebellion(c, senior, local) is null && local.IsSubject,
            "a played subject chooses its own independence war");
        Check(SubjectInteractions.Execute(c, senior, local, SubjectInteractionKind.ToggleIntegration, out _) &&
              !local.SubjectIntegrating && c.PendingEvents.Count == 1, "the diplomatic question still reaches its player");
        Check(SubjectPolitics.UsedReview(c, senior, local, false), "the pending question consumes a review");
        SubjectInteractions.ConsentToIntegration(c, senior, local);
        Check(local.SubjectIntegrating, "a voluntary answer starts integration");
        var sponsor = c.Nations[5];
        Check(SubjectInteractions.CanInteract(c, sponsor, c.Nations[2], SubjectInteractionKind.AgitateIndependence, out _),
            "the AI targeting policy does not censor manual actions");
    }

    private static void AttachTestMap(Campaign c)
    {
        const int block = 6;
        int width = c.Nations.Count * block;
        var states = new ushort[width * block];
        var owners = new ushort[states.Length];
        foreach (var n in c.Nations)
        {
            c.States.Add(new ScenarioState
            {
                Id = $"test_{n.Id}", Name = $"District {n.Id}", MapIndex = 8100 + n.Id,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population
            });
        }
        for (int p = 0; p < states.Length; p++)
        {
            int id = p % width / block;
            states[p] = (ushort)(8100 + id);
            owners[p] = (ushort)c.Nations[id].MapIndex;
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, block, _ => false));
    }

    private static void Persistence()
    {
        var c = Fixture(); var local = c.Nations[1]; var sponsor = c.Nations[3];
        AttachTestMap(c);
        var baseline = CampaignFingerprint.Of(c);
        c.Defines.SubjectPoliticalReview = false;
        Check(baseline != CampaignFingerprint.Of(c), "the opt-in rule is part of the world hash");
        c.Defines.SubjectPoliticalReview = true;
        SubjectBacking.Record(c, sponsor, local);
        var before = CampaignFingerprint.Of(c);
        var date = local.SubjectBackingTerms[sponsor.Id];
        local.SubjectBackingTerms[sponsor.Id] = date with { UntilDay = date.UntilDay + 1 };
        Check(before != CampaignFingerprint.Of(c), "the expiry date changes the world hash");
        local.SubjectBackingTerms[sponsor.Id] = date;
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, "policy");
        Check(snapshot.Length > 0, "the populated test map exports a network snapshot");
        var result = SaveSystem.ImportNetworkSnapshot(snapshot, "policy");
        Check(result.Success, "network import " + result.Warning);
        var loaded = result.Campaign;
        Check(loaded.Defines.SubjectPoliticalReview, "review survives a network snapshot");
        Check(loaded.Nations[1].SubjectBackingTerms?.GetValueOrDefault(sponsor.Id) == date,
            "the support term survives a network snapshot");
        c.ScenarioId = "2024";
        var data = SaveSystem.CampaignSave.Capture(c, "policy");
        Check(data.SubjectReviewOverride is { LocalConsent: true }, "a 2024 mod retains its policy without storing all defines");
    }

    private static void RebellionCalls()
    {
        ParallelRebellions(true, 1);
        ParallelRebellions(false, 3);
        ExistingWar("claim");
        ExistingWar("secession");
        OtherCalls();
    }

    private static void ParallelRebellions(bool policy, int size)
    {
        var c = Fixture();
        AttachTestMap(c);
        c.Defines.SubjectPoliticalReview = c.Defines.SubjectLocalConsent = policy;
        var senior = c.Nations[0];
        var peers = c.Nations.GetRange(2, size);
        foreach (var peer in peers)
        {
            peer.OverlordId = senior.Id;
            peer.SubjectType = "satellite";
            peer.SubjectSinceDay = 0;
            peer.LibertyDesire = .30f;
        }
        var first = SubjectInteractions.TriggerSubjectRebellion(c, senior, c.Nations[1]);
        Check(first is { SubjectRebellion: true, CivilConflict: true } && first.Name.Length > 0,
            "the first rising uses the normal declaration path");
        Check(!first.Involves(peers[0].Id), "the senior did not draft a sibling");
        NoRedraft(c, first, peers[0]);

        foreach (var peer in peers) peer.LibertyDesire = .90f;
        var second = SubjectInteractions.TriggerSubjectRebellion(c, senior, peers[0]);
        Check(second is { SubjectRebellion: true } && second != first, "another rising is still possible");
        Check(!first.Ended && !second.Ended, "parallel risings stay open");
        foreach (var peer in peers)
        {
            Check(second.Opposes(senior.Id, peer.Id), "the later rebel opposes the senior");
            Check(!first.Involves(peer.Id), "a later rebel never entered the earlier suppression force");
            Check(!CampaignDiplomacy.AtWar(c, peer.Id, first.DefenderId), "no inherited war between rebels");
        }
    }

    private static void NoRedraft(Campaign c, StrategicWar war, Nation peer)
    {
        int senior = war.AttackerId;
        Check(!Statecraft.CallableAllies(c, war, senior).Contains(peer.Id), "no invalid follow-up call in the list");
        Check(Statecraft.CallRefusal(c, war, senior, peer.Id).Length > 0, "a direct call reports the restriction");
        Check(!Statecraft.AskAllyToJoin(c, war, senior, peer.Id, out _), "a direct command cannot bypass the list");
        Check(!WarInterventions.CanSubmit(c, senior, peer.Id, war.Id).Allowed, "no intervention request by another route");
        Check(!CampaignDiplomacy.JoinWar(c, war, peer.Id, defending: false), "the entry check enforces the same rule");
    }

    private static void ExistingWar(string cause)
    {
        var c = Fixture();
        AttachTestMap(c);
        var senior = c.Nations[0]; var peer = c.Nations[2];
        SubjectSystem.Release(c, c.Nations[1]);
        var old = CampaignDiplomacy.DeclareWar(c, senior.Id, 1, 8101, cause, onOwnInitiative: false);
        Check(old is { SubjectRebellion: false } && old.IsAttacking(peer.Id), "existing call rule for " + cause);
        if (!old.CivilConflict)
            Check(CampaignDiplomacy.JoinWar(c, old, 3, defending: false), "an ordinary ally can join");
        Day(c, 1201);
        var rising = SubjectInteractions.TriggerSubjectRebellion(c, senior, peer);
        Check(rising is not null && rising.Opposes(senior.Id, peer.Id), "an older war is no veto on independence");
        Check(!old.Ended && old.IsAttacking(peer.Id), "no forced peace or withdrawal in " + cause);
        if (!old.CivilConflict) Check(old.IsAttacking(3), "unrelated allies retain their commitments");
    }

    private static void OtherCalls()
    {
        var c = Fixture();
        AttachTestMap(c);
        c.Nations[2].IsHuman = true;
        var war = SubjectInteractions.TriggerSubjectRebellion(c, c.Nations[0], c.Nations[1]);
        Check(c.InterventionRequests.Count == 0, "a human sibling receives no invalid call");
        var helper = c.Nations[3];
        helper.OverlordId = war.DefenderId;
        helper.SubjectType = "satellite";
        Check(CampaignDiplomacy.JoinWar(c, war, helper.Id, defending: true),
            "the defender's own dependencies keep their defensive right");
    }

    private static void AutomaticMerge()
    {
        var c = Fixture(); var senior = c.Nations[0]; var a = c.Nations[1]; var b = c.Nations[2];
        a.DeclaredCulture = "group-one"; b.DeclaredCulture = "group-two";
        c.Defines.SubjectLocalConsent = false;
        Check(!SubjectBlocs.MayConsolidateAutomatically(c, senior, a, b), "no automatic merger between unrelated neighbours");
        c.Defines.SubjectPoliticalReview = false;
        Check(SubjectBlocs.MayConsolidateAutomatically(c, senior, a, b), "the historical charter check remains opt-in");
    }
}
