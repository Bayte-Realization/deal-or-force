// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class PresenceRequestTests
{
    private const int Holder = 0, Owner = 1, Region = 3003;

    [TestSuite("--presence-request-only", IncludeInDefaultRun = false,
        Description = "Troop entry requires a prior decision by the current owner, including a leased region.")]
    public static void Run()
    {
        PendingAndRefusal();
        Authority();
        Expiry();
        Permission();
        StaleGround();
        ChangedConditions();
        LeaseScope();
        LeaseCollision();
        Computer();
        StrongDefence();
        Snapshot();
        Legacy();
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Entry request: " + detail);
        Console.WriteLine("PASS entry request: " + detail);
    }

    private static Campaign World()
    {
        var c = LandArrangementTests.Fixture();
        c.ConfigureSinglePlayer(Owner);
        c.MapId = MapCatalog.ActiveMapId;
        return c;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, (long)day * 24);

    private static LandArrangementCommand Send(Campaign c)
    {
        var cmd = new LandArrangementCommand
        {
            IssuerId = Holder, RegionMapIndex = Region, Action = "send_troops",
            ArrangementId = LandArrangementSystem.Covering(c, Region)?.Id ?? -1
        };
        c.Commands.Enqueue(cmd);
        c.Commands.ApplyAll(c);
        return cmd;
    }

    private static PlayerLetter Request(Campaign c)
    {
        Check(!Send(c).Done, "issuing an order does not grant consent");
        return Pending(c);
    }

    private static PlayerLetter Pending(Campaign c) =>
        PlayerCorrespondence.Inspect(c, Owner).LatestEntry ?? throw new Exception("missing entry letter");

    private static void Reply(Campaign c, PlayerLetter letter, bool allow, int issuer = Owner)
    {
        var reply = new ReplyToLetterCommand { IssuerId = issuer, Letter = letter, Accept = allow };
        if (!NetworkCommandCodec.TryEncode(reply, out var type, out var json) ||
            !NetworkCommandCodec.TryDecode(type, json, out var command)) throw new Exception("reply codec");
        c.Commands.Enqueue(command);
        c.Commands.ApplyAll(c);
    }

    internal static void Allow(Campaign c)
    {
        Reply(c, Pending(c), true);
        Check(LandArrangementSystem.Covering(c, Region) is { Kind: "presence", HolderId: Holder, OwnerId: Owner },
            "only the owner's consent establishes the presence");
    }

    private static void Untouched(Campaign c, int post)
    {
        Check(c.Armies.Single(a => a.NationId == Owner).ProvinceId == post, "the garrison remains in place");
        Check(c.ProvinceMap.ProvincesOfState(Region).ToArray().All(p => c.ProvinceController[p] == 501),
            "the controller has not changed");
        Check(c.StateByMapIndex(Region).NationMapIndex == 501 && c.LandArrangements.Count == 0,
            "no title, possession or rent has been granted");
        Check(!c.Wars.Any(w => !w.Ended) && !c.Chronicle.Entries.Any(e => e.Kind == "troops_without_war"),
            "neither automatic war nor premature deployment news");
    }

    private static void PendingAndRefusal()
    {
        var c = World();
        int post = c.Armies.Single(a => a.NationId == Owner).ProvinceId;
        int next = c.NextLandArrangementId;
        var random = c.Random.State;
        float reputation = c.Nations[Holder].Notoriety;
        var letter = Request(c);
        Untouched(c, post);
        Check(next == c.NextLandArrangementId && c.Nations[Holder].Notoriety == reputation,
            "no agreement ID or diplomatic penalty before approval");
        Check(PlayerCorrespondence.Inspect(c, Owner).Urgent && PlayerCorrespondence.Inspect(c, Holder).LatestEntry is null,
            "immediately urgent for the owning seat only");
        Check(CampaignHudSnapshot.Capture(c, 1).Inbox.LatestEntry == letter, "worker snapshot sees the same request");
        c.DealOffers.Add(new() { Id = 99, FromId = Holder, ToId = Owner, ExpiresDay = 1 });
        var notice = PlayerCorrespondence.Inspect(c, Owner);
        Check(notice.First.Kind == LetterKind.Deal && notice.LatestEntry == letter, "an older deadline cannot hide the alert");
        Reply(c, letter, false);
        Untouched(c, post);
        Check(c.LeaseOffers.Single().State == "refused" && c.Random.State == random, "refusal is final without rolling dice");
        Check(!Send(c).Done && c.LeaseOffers.Count == 1, "no immediate retry after refusal");
    }

    private static void Authority()
    {
        var c = World();
        var letter = Request(c);
        var stamp = CampaignFingerprint.ForNetwork(c);
        Send(c);
        Reply(c, letter, true, Holder);
        Reply(c, letter with { Issued = letter.Issued + 1 }, true);
        Reply(c, letter with { Detail = Region + 1 }, true);
        Reply(c, letter with { Kind = LetterKind.Lease }, true);
        foreach (var action in new[] { "accept_offer", "refuse_offer", "permit_entry", "deny_entry" })
            new LandArrangementCommand { IssuerId = Owner, OfferId = letter.Id, Action = action }.Apply(c);
        Check(!LandArrangementSystem.Answer(c, c.Nations[Owner], letter.Id, true, out _),
            "ordinary lease approval cannot consume a troop letter");
        Check(stamp == CampaignFingerprint.ForNetwork(c) && Pending(c) == letter, "duplicate, foreign and stale orders are inert");
        c.FeatureOverrides["land_arrangements"] = false;
        Reply(c, letter, true);
        Check(c.LeaseOffers.Single().State == "pending", "the feature switch cannot be bypassed");
    }

    private static void Expiry()
    {
        var c = World();
        int post = c.Armies.Single(a => a.NationId == Owner).ProvinceId;
        var letter = Request(c);
        Check(letter.Expires == 7 && letter.Issued == 0, "seven days, day zero is a valid issue date");
        Day(c, 7);
        Reply(c, letter, true);
        Check(PlayerCorrespondence.Inspect(c, Owner).LatestEntry is null, "expiry is strict even before the daily sweep");
        LandArrangementSystem.Tick(c);
        Check(c.LeaseOffers.Single().State == "expired", "silence expires without waiting for weekly rent");
        Untouched(c, post);
        Day(c, 8);
        LandArrangementSystem.Tick(c);
        Check(c.LeaseOffers.Count == 0, "a closed request no longer pins either country");
        Day(c, 96);
        Check(!Send(c).Done && c.LeaseOffers.Count == 0, "90 days of protection after the deadline");
        Day(c, 97);
        var replacement = Request(c);
        Reply(c, letter, true);
        Check(replacement.Id != letter.Id && Pending(c) == replacement, "an old reply cannot sign the replacement");
    }

    private static void Permission()
    {
        var c = World();
        var letter = Request(c);
        Day(c, 6);
        Allow(c);
        var agreement = c.LandArrangements.Single();
        Check(agreement.StartDay == 6 && c.LeaseOffers.Single().State == "accepted", "the clock starts at consent");
        Check(c.Armies.Single(a => a.NationId == Owner).StateMapIndex != Region,
            "the garrison moves only after approval");
        Check(c.StateByMapIndex(Region).NationMapIndex == 501 && c.Wars.Count == 0,
            "control changes without immediate legal annexation or war");
        Check(c.ProvinceMap.ProvincesOfState(Region).ToArray().All(p => c.ProvinceController[p] == 500),
            "consent uses ordinary enforcement");
        var stamp = CampaignFingerprint.ForNetwork(c);
        Reply(c, letter, true);
        Reply(c, letter, false);
        Check(CampaignFingerprint.ForNetwork(c) == stamp, "replay cannot move a garrison or charge notoriety twice");
    }

    private static void StaleGround()
    {
        var c = World();
        var letter = Request(c);
        var provinces = c.ProvinceMap.ProvincesOfState(Region).ToArray();
        StatePartition.Annex(c, provinces, c.Nations[Holder], asConquest: false);
        StatePartition.Annex(c, provinces, c.Nations[Owner], asConquest: false);
        Check(c.LeaseOffers.Single().State == "expired", "a same-day round trip does not restore a signed envelope");
        Reply(c, letter, true);
        Check(c.LandArrangements.Count == 0 && !Send(c).Done && c.LeaseOffers.Count == 1, "returned land is protected from replay");
        c = World();
        letter = Request(c);
        c.StateByMapIndex(Region).Id = "replacement";
        Reply(c, letter, true);
        Check(c.LandArrangements.Count == 0, "index reuse alone cannot transfer permissions");
    }

    private static void ChangedConditions()
    {
        foreach (var change in new Action<Campaign>[]
        {
            c => c.Armies[0].CutOff = true,
            c => c.Armies[1].BattleId = 3,
            c => c.Nations[Owner].CapitalStateMapIndex = Region,
            c => c.StateByMapIndex(Region).Claims.Add(c.Nations[Holder].Tag),
            c => CampaignDiplomacy.Get(c, Owner, Holder).Stance = DiplomaticStance.Allied,
            c => CampaignDiplomacy.Get(c, Owner, Holder).Stance = DiplomaticStance.AtWar
        })
        {
            var c = World();
            var letter = Request(c);
            change(c);
            Reply(c, letter, true);
            Check(c.LandArrangements.Count == 0 && c.Armies[1].StateMapIndex == Region, "recheck basis and forces at execution");
        }
    }

    private static void LeaseScope()
    {
        var c = World();
        var lease = LandArrangementSystem.Grant(c, c.Nations[Owner], c.Nations[Holder],
            new[] { Region, 3004 }, 2, 1f, "base", "agreed");
        c.Armies[0].ProvinceId = c.ProvinceMap.ProvincesOfState(Region)[0];
        c.Armies[0].StateMapIndex = Region;
        var first = Request(c);
        Check(c.LeaseOffers.Single().ArrangementId == lease.Id, "bound to the actual contract");
        Reply(c, first, false);
        Check(c.LandArrangements.Single() == lease && lease.Regions.Count == 2, "refusal leaves both leased regions intact");
        Check(lease.RentPerYear == 1f && lease.LeavingOnDay < 0 && lease.EndDay == 730, "no forced notice or lease rewrite");
    }

    private static void LeaseCollision()
    {
        var c = World();
        var pending = Request(c);
        Check(LandArrangementSystem.LeaseRefusal(c, c.Nations[Holder], c.StateByMapIndex(Region)).Length == 0,
            "a deployment question is not a rental proposal");
        var lease = LandArrangementSystem.Grant(c, c.Nations[Owner], c.Nations[Holder],
            new[] { Region }, 3, 1f, "base", "agreed");
        Reply(c, pending, true);
        Check(c.LandArrangements.Single() == lease && lease.Kind == "lease", "a replacement contract requires new consent");
    }

    private static void Computer()
    {
        var c = LandArrangementTests.Fixture();
        var before = c.Random.State;
        CampaignDiplomacy.Get(c, Holder, Owner).Stance = DiplomaticStance.Rival;
        Check(!Send(c).Done && c.LeaseOffers.Count == 0, "an intact rival refuses entry despite local superiority");
        CampaignDiplomacy.Get(c, Holder, Owner).Stance = DiplomaticStance.Neutral;
        c.Nations[Owner].Stability = 0;
        Check(!Send(c).Done && c.Wars.Count == 0, "the same retry limit follows an immediate AI refusal");
        Day(c, 90);
        Check(Send(c).Done && c.Random.State == before, "a weaker government in crisis can yield without a new random draw");
    }

    private static void StrongDefence()
    {
        var c = LandArrangementTests.Fixture();
        c.Nations[Owner].Stability = 0f;
        c.Nations.Add(new Nation { Id = 2, MapIndex = 502, Tag = "CCC", Name = "Protector", Population = 1_000_000 });
        c.Armies.Add(new Army { Id = 3, NationId = 2, Divisions = 100, Strength = 1f, Equipment = 1f, Organisation = 1f });
        CampaignDiplomacy.Get(c, 2, Owner).Stance = DiplomaticStance.Allied;
        Check(!Send(c).Done, "an ally can deter the request even when the owner is in crisis");
        Check(c.Armies[1].StateMapIndex == Region && c.LandArrangements.Count == 0,
            "a refusal backed by allies leaves the boundary intact");
    }

    private static void Snapshot()
    {
        var c = World();
        var letter = Request(c);
        var stamp = CampaignFingerprint.ForNetwork(c);
        var paper = c.LeaseOffers.Single();
        var basis = paper.EntryClaim;
        paper.EntryClaim = "lease";
        Check(CampaignFingerprint.ForNetwork(c) != stamp, "the deployment basis is authoritative");
        paper.EntryClaim = basis;
        var holder = c.Nations[Holder];
        var key = holder.DecisionAvailableDay.Keys.First(x => x.StartsWith(LandArrangementSystem.EntryDelayPrefix, StringComparison.Ordinal));
        holder.DecisionAvailableDay[key]++;
        Check(CampaignFingerprint.ForNetwork(c) != stamp, "retry clocks enter the fingerprint");
        holder.DecisionAvailableDay[key]--;
        var data = SaveSystem.ExportNetworkSnapshot(c, "entry");
        var restored = SaveSystem.ImportNetworkSnapshot(data, "entry").Campaign ?? throw new Exception("entry snapshot");
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap)).SetValue(restored, c.ProvinceMap);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController)).SetValue(restored, c.ProvinceController.ToArray());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation)).SetValue(restored, c.ProvinceOccupation.ToArray());
        Check(Pending(restored) == letter && CampaignFingerprint.ForNetwork(restored) == stamp, "snapshot retains the exact request and state");
        Allow(restored);
        Allow(c);
        Check(CampaignFingerprint.ForNetwork(restored) == CampaignFingerprint.ForNetwork(c), "restored and live approval agree");
    }

    private static void Legacy()
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        var lease = JsonSerializer.Deserialize<LeaseOffer>("{\"Id\":4,\"ToId\":1}", options);
        var json = JsonSerializer.Serialize(lease, options);
        Check(!json.Contains("EntryClaim") && !json.Contains("EntryRegionId"), "legacy rental rows stay unchanged");
        Check((int)LetterKind.LeaseNotice == 16 && (int)LetterKind.TroopEntry == 17, "existing letter numbers remain stable");
    }
}
