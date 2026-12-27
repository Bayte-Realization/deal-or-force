// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class ForeignSwayResponseTests
{
    [TestSuite("--sway-responses-only", Order = 3317, IncludeInDefaultRun = true,
        Description = "Domestic influence responses, law effects, prices, AI, network, saves and expiry.")]
    public static void Run()
    {
        Restrictions();
        Counter();
        ChangesOfGovernment();
        Policy();
        ChannelReforms();
        ReformAdvice();
        ReformMods();
        Computer();
        Check("russian");
        Check("english");
        Console.WriteLine("PASS domestic influence restrictions, weekly measures, politics, saves and command parity");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Sway response " + detail);
    }

    private static Campaign World()
    {
        var c = new Campaign(32, new Defines { SwayPartiesEnabled = false }) { ScenarioId = "sway_response" };
        c.FeatureOverrides["laws"] = true;
        for (int i = 0; i < 4; i++)
        {
            var n = c.AddNation(new Nation { Tag = "SR" + (char)('A' + i), Name = "Participant " + i,
                MapIndex = 640 + i, Population = 1_000_000, Gdp = 100, PoliticalPoints = 40,
                CapitalLatitude = 50, CapitalLongitude = 10 + i, Treasury = 100, Stability = .7f,
                Government = "parliamentary_republic", Ideology = "liberalism" });
            TacticalDoctrines.EnsureShelves(n);
            n.CapitalStateMapIndex = 800 + i;
            c.States.Add(new ScenarioState { Id = "sr" + i, NationId = n.Tag, NationMapIndex = n.MapIndex,
                MapIndex = n.CapitalStateMapIndex, Population = n.Population });
        }
        ushort[] states = Enumerable.Range(0, 40).Select(i => (ushort)(800 + i % 20 / 5)).ToArray();
        ushort[] owners = Enumerable.Range(0, 40).Select(i => (ushort)(640 + i % 20 / 5)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, 20, 2, _ => false));
        c.SetPlayer(0);
        DomesticCrisesTests.Day(c, 28);
        ForeignSway.Fill(c);
        var home = c.Nations[0];
        home.SwayStakes = new()
        {
            new SwayStake { Actor = 1, SinceDay = 7, Passive = 10, Stake = 60, Tier = 3 },
            new SwayStake { Actor = 2, SinceDay = 7, Passive = 5, Stake = 8, Tier = 0 }
        };
        c.SwayHeld = null;
        return c;
    }

    private static Campaign Restore(Campaign source)
    {
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(source, "sr"), "sr");
        Require(result.Success, result.Warning);
        result.Campaign.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
        return result.Campaign;
    }

    private static SwayCommand Order(SwayAction action) =>
        new() { IssuerId = 0, TargetId = 1, Action = action };

    private static void Restrictions()
    {
        var c = World();
        var home = c.Nations[0];
        var stake = home.SwayStakes[0];
        var start = new SwayCommand { IssuerId = 1, TargetId = 0, Programme = "presence" };
        start.Apply(c);
        Require(start.Done && stake.Programmes != 0, "power can start programme");
        Require(ForeignSway.Check(c, 0, 2, SwayAction.Restrict, "") == SwayRefusal.NoPresence, "minimum stake");
        Require(ForeignSway.Check(c, 0, 0, SwayAction.Restrict, "") == SwayRefusal.NoCountry, "cannot restrict oneself");
        Require(ForeignSway.Check(c, 0, 1, (SwayAction)253, "presence") == SwayRefusal.UnknownProgramme, "invalid action");
        c.Defines.SwayResponsesEnabled = false;
        Require(ForeignSway.Check(c, 0, 1, SwayAction.Restrict, "") == SwayRefusal.Off, "toggle");
        c.Defines.SwayResponsesEnabled = true;
        var request = Order(SwayAction.Restrict);
        home.PoliticalPoints = 24;
        var before = CampaignFingerprint.Of(c);
        request.Apply(c);
        Require(!request.Done && request.Refused == SwayRefusal.ResponsePrice && before == CampaignFingerprint.Of(c),
            "unaffordable refusal is a read");
        home.PoliticalPoints = 26;
        string type = "", json = "";
        c.Commands.SubmitInterceptor = cmd => NetworkCommandCodec.TryEncode(cmd, out type, out json);
        c.Commands.Enqueue(request);
        c.Commands.ApplyAll(c);
        Require(home.PoliticalPoints == 26 && stake.Programmes != 0, "a client cannot apply the order");
        Require(NetworkCommandCodec.TryDecode(type, json, out var host), "command roundtrip");
        c.Commands.SubmitInterceptor = null;
        c.Commands.Enqueue(host);
        c.Commands.ApplyAll(c);
        Require(host is SwayCommand { Done: true } && home.PoliticalPoints == 1, "host charged once");
        Require(stake.Stake == 42 && stake.Tier == 2 && stake.Programmes == 0 &&
            stake.BlockedUntilDay == 393 && home.SwayStakes[1].Stake == 8, "one targeted restriction");
        Require(OpinionSystem.Has(CampaignDiplomacy.Peek(c, 0, 1), "expelled_our_programmes"), "diplomatic reaction");
        request.Apply(c);
        Require(!request.Done && request.Refused == SwayRefusal.AlreadyRestricted && home.PoliticalPoints == 1, "duplicate");
        var hash = CampaignFingerprint.Of(c);
        stake.BlockedUntilDay++;
        Require(hash != CampaignFingerprint.Of(c), "block included in checksum");
        stake.BlockedUntilDay--;
        var copy = Restore(c);
        Require(ForeignSway.StakeOf(copy.Nations[0], 1)?.BlockedUntilDay == 393, "restriction restored");
        DomesticCrisesTests.Day(copy, 392);
        Require(ForeignSway.Check(copy, 1, 0, SwayAction.Start, "presence") == SwayRefusal.Barred, "last barred day");
        DomesticCrisesTests.Day(copy, 393);
        Require(ForeignSway.Check(copy, 1, 0, SwayAction.Start, "presence") == SwayRefusal.None, "inclusive opening date");
        home.SwayStakes[0].Stake = 0;
        home.SwayStakes[0].Passive = 0;
        ForeignSway.PrepareReviews(c);
        ForeignSway.Review(c, home, true);
        Require(ForeignSway.Restricted(c, ForeignSway.StakeOf(home, 1)), "low-stake cleanup cannot defeat the ban");
    }

    private static void Counter()
    {
        var c = World();
        var home = c.Nations[0];
        var stake = home.SwayStakes[0];
        home.PoliticalPoints = .5f;
        var start = Order(SwayAction.Counter);
        start.Apply(c);
        Require(start.Done && home.PoliticalPoints == 0 && ForeignSway.ExtraDecay(c.Defines, stake) == 1, "first payment");
        var hash = CampaignFingerprint.Of(c);
        stake.CounteredUntilDay++;
        Require(hash != CampaignFingerprint.Of(c), "counter included in checksum");
        stake.CounteredUntilDay--;
        var back = Restore(c);
        Require(ForeignSway.StakeOf(back.Nations[0], 1)?.CounteredUntilDay == stake.CounteredUntilDay, "prepayment restored");
        DomesticCrisesTests.Day(c, 35);
        ForeignSway.Review(c, home, false);
        Require(stake.Stake == 58 && home.PoliticalPoints == 0, "last half-point buys a full cycle");
        DomesticCrisesTests.Day(c, 42);
        ForeignSway.Review(c, home, false);
        Require(stake.CounteredUntilDay == -1 && Math.Abs(stake.Stake - 57.04f) < .0001f &&
            home.PoliticalPoints == 0, "unpaid renewal lapses without new debt");
        home.PoliticalPoints = 1;
        start.Apply(c);
        DomesticCrisesTests.Day(c, 49);
        ForeignSway.Review(c, home, false);
        DomesticCrisesTests.Day(c, 56);
        ForeignSway.Review(c, home, false);
        Require(home.PoliticalPoints == 0 && stake.CounteredUntilDay >= 0, "rolls once per review");
        Order(SwayAction.EndCounter).Apply(c);
        Require(stake.CounteredUntilDay == -1, "free stop");
        stake.Passive = stake.Stake;
        Require(ForeignSway.Check(c, 0, 1, SwayAction.Counter, "") == SwayRefusal.NoExcess, "no pointless renewal");
        c.Defines.SwayRestrictionDays = 30;
        c.Defines.SwayRestrictionPoints = 0;
        c.Defines.SwayRestrictionKept = .5f;
        var prior = stake.Stake;
        Order(SwayAction.Restrict).Apply(c);
        Require(stake.Stake == prior / 2 && stake.BlockedUntilDay == 86, "overridden costs and expiry");
    }

    private static void ChangesOfGovernment()
    {
        var c = World();
        var home = c.Nations[0];
        var power = c.Nations[1];
        var first = home.SwayStakes[0];
        Require(first.BlockedUntilDay == -1 && first.CounteredUntilDay == -1,
            "older stakes have no domestic expense or ban");
        Order(SwayAction.Counter).Apply(c);
        c.SetPlayer(2);
        var other = c.Nations[2];
        var oldFunds = other.PoliticalPoints;
        float paid = home.PoliticalPoints;
        DomesticCrisesTests.Day(c, 35);
        ForeignSway.Review(c, home, false);
        DomesticCrisesTests.Day(c, 42);
        ForeignSway.Review(c, home, false);
        Require(home.PoliticalPoints == paid - .5f && other.PoliticalPoints == oldFunds,
            "switching countries does not transfer a commitment");
        power.Population = 0;
        paid = home.PoliticalPoints;
        DomesticCrisesTests.Day(c, 49);
        ForeignSway.Review(c, home, false);
        Require(first.CounteredUntilDay == -1 && home.PoliticalPoints == paid, "a missing power cannot consume credit");
        power.Population = 1000000;
        Order(SwayAction.Restrict).Apply(c);
        Require(ForeignSway.Restricted(c, first), "ban active before state disappears");
        home.Population = 0;
        DomesticCrisesTests.Day(c, 56);
        foreach (var _ in ForeignSway.TickStages(c)) { }
        Require(ForeignSway.StakeOf(home, 1) == null && other.PoliticalPoints == oldFunds,
            "landless state loses inbound commitments at the next review");
        Require(ForeignSway.Check(c, 0, 1, SwayAction.Counter, "") == SwayRefusal.NoCountry,
            "a stale command from a landless state is refused");
    }

    private static void Policy()
    {
        var c = World();
        var n = c.Nations[0];
        var p = ForeignSwayCatalog.Programme("presence");
        void Enact(string id)
        {
            var policy = PoliticalPolicyCatalog.Find(id);
            Require(policy != null, "loaded law " + id);
            n.Laws[PoliticalPolicies.Slot(policy)] = new AdoptedLaw { Id = id };
        }
        Require(ForeignSway.GrowthFactor(c, n, p) == 1 && ForeignSway.ExposureFactor(c, n) == 1, "open framework");
        Enact("media_ownership_limits");
        Require(ForeignSway.GrowthFactor(c, n, p) == .5f && ForeignSway.GrowthFactor(c, n,
            ForeignSwayCatalog.Programmes.First(x => x.Id != "presence")) == 1, "media only");
        Enact("media_directed");
        Require(Math.Abs(ForeignSway.GrowthFactor(c, n, p) - .15f) < .00001f, "media laws compose");
        Enact("foreign_agents_registry");
        Enact("media_plural");
        Require(Math.Abs(ForeignSway.GrowthFactor(c, n, p) - .66f) < .00001f &&
            ForeignSway.ExposureFactor(c, n) == 2, "registry replaces media limits");
        c.Defines.SwayResponsesEnabled = false;
        Require(ForeignSway.GrowthFactor(c, n, p) == 1 && ForeignSway.ExposureFactor(c, n) == 1, "responses off");
        Require(!PoliticalPolicies.CanAdopt(c, n, PoliticalPolicyCatalog.Find("media_ownership_limits"),
            "", 0, false, out var off) && off == Loc.Get("sway.law.off"), "inactive protection cannot be purchased");
        Require(!ForeignSway.LawUnavailable(c, "foreign_influence_open"), "can repeal existing restrictions");
        c.Defines.SwayResponsesEnabled = true;
        c.FeatureOverrides["laws"] = false;
        Require(ForeignSway.GrowthFactor(c, n, p) == 1 && ForeignSway.ExposureFactor(c, n) == 1, "laws off");
    }

    private static void Computer()
    {
        var c = World();
        var n = c.Nations[0];
        CampaignDiplomacy.Get(c, 0, 1).Stance = DiplomaticStance.Rival;
        ForeignSway.ReviewResponses(c, n, 0);
        Require(n.PoliticalPoints == 40, "no vigilance");
        ForeignSway.ReviewResponses(c, n, 1);
        Require(n.PoliticalPoints == 15 && n.SwayStakes[0].Stake == 42, "AI pays the same tariff");
        ForeignSway.ReviewResponses(c, n, 1);
        Require(n.PoliticalPoints == 14.5f && n.SwayStakes[0].CounteredUntilDay >= 0, "counter an ongoing excess");
        var c2 = World();
        c2.Nations[0].Movement = new MovementState { Landless = true };
        Require(ForeignSway.Check(c2, 0, 1, SwayAction.Restrict, "") == SwayRefusal.NoCountry, "landless host");
    }

    private static void Check(string language)
    {
        Loc.Language = language;
        var c = World();
        c.Nations[0].PoliticalPoints = 0;
        var text = Order(SwayAction.Restrict).Refusal(c);
        Require(!string.IsNullOrEmpty(text) && text.Contains("25") && !text.Contains("sway."), "localized price");
    }
}
