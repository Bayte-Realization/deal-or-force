// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

static partial class ConquestAftermathTests
{
    static void FormerGovernments()
    {
        FormerCountryCredit();
        TreatyAndSubjectCredit();
        RepeatRisingCredit();
        SplitCredit();
        IncompleteCredit();
        MemoryPersistence();
        MemoryDisabled();
    }

    static void Handover(Campaign c, ScenarioState s, Nation to, bool consent = false) =>
        StatePartition.Annex(c, Provinces(c, s.MapIndex), to, asConquest: !consent, byConsent: consent);

    static void FormerCountryCredit()
    {
        var c = Fixture();
        var a = c.Nations[0]; var b = c.Nations[1]; var third = c.Nations[2];
        third.SecededFromId = third.RevoltParentId = -1;
        var s = Region(c, "Zagreb");
        s.AcceptanceOf = a.Id; s.Acceptance = .8f;
        OccupyWithoutTransfer(c, s, a, b);
        Handover(c, s, b);
        Check(s.Acceptance == 0f && s.AcceptanceOf == b.Id, "the conqueror inherits no acceptance");
        var before = CampaignFingerprint.Of(c);
        var memory = AcceptanceMemory.Read(c, a, s);
        Check(memory.Known && memory.Remaining == .8f && !AcceptanceMemory.Read(c, b, s).Known &&
              before == CampaignFingerprint.Of(c), "reading the former holder leaves the world unchanged");
        Day(c, 1);
        Check(AcceptanceMemory.Read(c, a, s).Remaining is > .799f and < .8f, "a day away costs only a trace");
        s.Acceptance = .35f;
        Handover(c, s, third);
        Check(s.FormerAcceptance.Count == 2 && s.Acceptance == 0, "two earlier governments have separate records");
        Day(c, 12 * 365);
        var changed = new Nation { Id = a.Id, MapIndex = a.MapIndex, Tag = a.Tag };
        Check(!AcceptanceMemory.Read(c, changed, s).Known, "an unrelated object cannot borrow a former country's identity");
        Handover(c, s, a);
        Check(MathF.Abs(s.Acceptance - .4f) < 1e-6f && s.FormerAcceptance.Count == 1,
            "return after two other holders restores only our own half-life balance");
        Day(c, 12 * 365 + 1);
        Handover(c, s, b);
        Check(MathF.Abs(s.Acceptance - .175f) < 1e-6f, "the second holder has a different loss date and balance");
    }

    static void OccupyWithoutTransfer(Campaign c, ScenarioState s, Nation a, Nation b)
    {
        foreach (var p in Provinces(c, s.MapIndex)) c.SetProvinceController(p, (ushort)b.MapIndex);
        c.MarkMapChanged();
        ConquestAcceptance.Week(c, a, s);
        Check(s.Acceptance == .8f && s.FormerAcceptance is null, "occupation alone leaves earned acceptance in place");
    }

    static void TreatyAndSubjectCredit()
    {
        var c = Fixture(); var a = c.Nations[0]; var b = c.Nations[1];
        var s = Region(c, "Zagreb");
        s.AcceptanceOf = a.Id; s.Acceptance = .3f;
        s.CoreTags.Add(b.Tag);
        Handover(c, s, b, true);
        Check(MathF.Abs(s.Acceptance - .15f) < 1e-6f, "first transfer keeps the negotiated start");
        Day(c, 12 * 365);
        Handover(c, s, a, true);
        Check(MathF.Abs(s.Acceptance - .15f) < 1e-6f, "the other government's homeland bonus cannot raise our old balance");

        var home = Region(c, "Plovdiv");
        home.AcceptanceOf = b.Id; home.Acceptance = .8f;
        Handover(c, home, a);
        b.SubjectType = "vassal"; b.OverlordId = a.Id;
        Handover(c, home, b, true);
        Check(home.Acceptance == .8f, "a subject may recover its own acceptance");
        Handover(c, home, a, true);
        Check(home.Acceptance == 0f, "a fresh conquest cycled through its former subject cannot mint acceptance");
    }

    static void RepeatRisingCredit()
    {
        var c = Fixture(); var a = c.Nations[0]; var rebels = c.Nations[2];
        var s = Region(c, "Zagreb"); s.Acceptance = .8f; s.AcceptanceOf = a.Id;
        Handover(c, s, rebels);
        s.AcceptanceOf = rebels.Id; s.Acceptance = .9f;
        Handover(c, s, a);
        Check(s.Acceptance == .4f, "crushing a rising halves the parent's balance, never the rebels' balance");
        Handover(c, s, rebels);
        Handover(c, s, a);
        Check(s.Acceptance == .2f, "a second rising cannot retrieve an old high-water mark");
        Handover(c, s, rebels);
        Handover(c, s, a, true);
        Check(s.Acceptance == .2f, "a peaceful reunion keeps the last reduced amount once");
    }

    static void SplitCredit()
    {
        var c = Fixture(); var a = c.Nations[0]; var b = c.Nations[1];
        var s = Region(c, "Zagreb");
        var ground = Provinces(c, s.MapIndex);
        s.Acceptance = .8f; s.AcceptanceOf = a.Id;
        Handover(c, s, b);
        s.Acceptance = .4f;
        StatePartition.Annex(c, new[] { ground[0] }, a);
        var left = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[ground[0]]);
        var right = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[ground[1]]);
        Check(left.Acceptance == .8f && right.Acceptance == .4f &&
              AcceptanceMemory.Read(c, a, right).Remaining == .8f, "returning one part consumes only that part's record");
        left.Acceptance = .6f;
        Day(c, 12 * 365);
        var expected = (.6 * left.Population + .4 * right.Population) / (left.Population + right.Population);
        StatePartition.Annex(c, new[] { ground[0] }, b);
        var united = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[ground[0]]);
        Check(c.ProvinceMap.ProvinceToState[ground[1]] == united.MapIndex &&
              Math.Abs(AcceptanceMemory.Read(c, a, united).Remaining - expected) < 1e-6,
            "a reunion ages both portions to today and weights them by residents");
        Handover(c, united, a);
        Check(Math.Abs(united.Acceptance - expected) < 1e-6, "the merged balance restores once");
    }

    static void IncompleteCredit()
    {
        var c = Fixture(); var a = c.Nations[0]; var b = c.Nations[1];
        var s = Region(c, "Zagreb");
        s.AcceptanceOf = a.Id; s.Acceptance = .8f;
        Handover(c, s, b);
        Day(c, 12 * 365);
        var newcomers = new ScenarioState { Population = s.Population * 3, NationMapIndex = b.MapIndex };
        AcceptanceMemory.Merge(c, s, newcomers, b);
        var read = AcceptanceMemory.Read(c, a, s);
        Check(read.DaysAway == 4380 && read.Remaining == .1f,
            "a merger neither restarts the clock nor grants credit for people who never lived under that government");
    }

    static void MemoryPersistence()
    {
        var c = Fixture(); var a = c.Nations[0]; var b = c.Nations[1];
        var s = Region(c, "Zagreb");
        Handover(c, s, b);
        var untouched = Decompress(SaveSystem.ExportNetworkSnapshot(c, "aftermath"));
        Check(!untouched.Contains("\"FormerAcceptance\""), "a zero balance adds nothing to a save");
        var initial = CampaignFingerprint.Of(c);
        c.Defines.AcceptanceMemoryHalfLifeYears = 4;
        Check(initial != CampaignFingerprint.Of(c), "a different half-life changes the fingerprint");
        s.Acceptance = .6f;
        Day(c, 7);
        Handover(c, s, a);
        var written = CampaignFingerprint.Of(c);
        var entry = s.FormerAcceptance.Single();
        s.FormerAcceptance[0] = entry with { Day = 6 };
        Check(CampaignFingerprint.Of(c) != written, "even a one-day difference in a dormant record is visible to peers");
        s.FormerAcceptance[0] = entry;
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, "aftermath");
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "aftermath").Campaign;
        var copy = Region(loaded, "Zagreb");
        Check(copy.FormerAcceptance.Single() == entry && loaded.Defines.AcceptanceMemoryHalfLifeYears == 4,
            "network snapshots preserve dated acceptance and the campaign's rule");
        Day(loaded, 7 + 4 * 365);
        var read = AcceptanceMemory.Read(loaded, loaded.Nations[b.Id], copy);
        Check(read.Known && read.DaysAway == 1460 && read.Remaining == .3f,
            "loaded acceptance uses the configured half-life");
        c.ScenarioId = "2024";
        c.Defines.AcceptanceMemoryHalfLifeYears = 0;
        var disabled = SaveSystem.CampaignSave.Capture(c, "aftermath");
        Check(disabled.AcceptanceMemoryYears == 0 && disabled.ScenarioRules is null,
            "the sparse 2024 payload keeps an explicit opt-out");
    }

    static void MemoryDisabled()
    {
        var c = Fixture(); var a = c.Nations[0]; var b = c.Nations[1];
        var s = Region(c, "Zagreb"); s.Acceptance = .8f; s.AcceptanceOf = a.Id;
        c.Defines.AcceptanceMemoryHalfLifeYears = 0;
        Handover(c, s, b);
        Handover(c, s, a);
        Check(s.Acceptance == 0f && s.FormerAcceptance is null, "zero years restores the previous conquest rule");
    }
}
