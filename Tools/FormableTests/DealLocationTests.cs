// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

static partial class BorderDiplomacyTests
{
    [TestSuite("--deal-locations-only", IncludeInDefaultRun = false,
        Description = "Signed territorial deals retain their original provincial footprint.")]
    static void DealLocationChecks()
    {
        using var catalogs = new ScenarioCatalogScope();
        MapCatalog.RequireActiveMap(MapCatalog.StandardId);
        FairSwap();
        EnclaveBought();
        AutomaticSaleRespectsHomeland();
        DirectGift();
        ManualExchange();
        NonTerritorial();
    }

    static DealLocation ExpectedLand(Campaign c, Nation giver, Nation receiver, int region) =>
        new(giver.Id, receiver.Id, c.ProvinceMap.ProvincesOfState(region).ToArray());

    static void CheckReportedLand(Campaign c, string kind, params DealLocation[] expected)
    {
        foreach (var name in new[] { "deal_signed", kind })
        {
            var entry = c.Chronicle.Entries.Single(e => e.Kind == name);
            Check(MatchesLand(DealLocations.For(c, entry), expected), name + " reports both directions");
            var line = NewsFeed.Lines(c).Single(item => item.Sequence == entry.Sequence);
            Check(MatchesLand(DealLocations.For(c, line), expected), name + " dispatch locates the signed land");
        }
    }

    static bool MatchesLand(IReadOnlyList<DealLocation> actual, DealLocation[] expected) =>
        actual.Count == expected.Length && actual.Zip(expected).All(pair =>
            pair.First.GiverId == pair.Second.GiverId && pair.First.ReceiverId == pair.Second.ReceiverId &&
            pair.First.Provinces.SequenceEqual(pair.Second.Provinces));

    static (Campaign c, Nation a, Nation b) PlainWorld() => World(Array.Empty<(int, int)>(), Array.Empty<(int, int)>());

    static void DirectGift()
    {
        var (c, a, b) = PlainWorld();
        int region = Region(4, 1);
        var expected = new[] { ExpectedLand(c, a, b, region) };
        // The extra bend in the border has a cost. Cover it so this case exercises a signed gift.
        var command = new ProposeDealCommand { IssuerId = a.Id, ToId = b.Id, FromRegions = new[] { region }, FromCash = 10 };
        command.Apply(c);
        Check(command.Outcome.Accepted && c.DealOffers.Count == 0, "ordinary command settles without a paper: " + command.Outcome.Note);
        var entry = c.Chronicle.Entries.Single(e => e.Kind == "deal_signed");
        Check(MatchesLand(DealLocations.For(c, entry), expected), "ordinary signature stores the ceded provinces");
        var line = NewsFeed.Lines(c).Single(e => e.Sequence == entry.Sequence);
        for (var i = 0; i < WorldChronicle.Capacity; i++) c.Chronicle.Record(c, "test", a.Id, isPublic: false);
        Check(DealLocations.For(c, entry).Count == 0 && DealLocations.For(c, line).Count == 0,
            "a stale line or a retained entry cannot borrow a new location");
    }

    static void ManualExchange()
    {
        var (c, a, b) = PlainWorld();
        c.ConfigureSinglePlayer(b.Id);
        c.Defines.DealHistoryLimit = 0;
        var source = c.States.First(s => s.NationMapIndex == b.MapIndex && s.MapIndex != b.CapitalStateMapIndex &&
            c.ProvinceMap.ProvincesOfState(s.MapIndex).Length > 1);
        var p = c.ProvinceMap.ProvincesOfState(source.MapIndex)[0];
        StatePartition.Annex(c, new[] { p }, a, asConquest: false, byConsent: true);
        int part = c.ProvinceMap.ProvinceToState[p];
        Check(part != source.MapIndex, "one province is now a separate region");
        var from = new[] { part, Region(2, 1) };
        var other = c.States.First(s => s.NationMapIndex == b.MapIndex && s.MapIndex != source.MapIndex &&
            s.MapIndex != b.CapitalStateMapIndex);
        var expected = from.OrderBy(id => id).Select(id => ExpectedLand(c, a, b, id))
            .Append(ExpectedLand(c, b, a, other.MapIndex)).ToArray();
        Sign(c, a, b, from, other.MapIndex);
        StatePartition.Reunify(c);
        Check(c.ProvinceMap.ProvinceToState[p] == source.MapIndex && c.DealOffers.Count == 0,
            "reunion and removal of the receipt leave the chronicle as sole evidence");
        RecycleStateNumber(c, b, part, other);
        var entry = c.Chronicle.Entries.Single(e => e.Kind == "deal_signed");
        var subject = entry.Subject;
        source.Name = "A renamed region";
        other.Name = source.Name;
        var hash = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        CheckBoth(c, expected);
        Check(entry.Subject == subject && hash == CampaignFingerprint.Of(c) && random == c.Random.State,
            "reading the renamed regions preserves text, fingerprint and random stream");
        RoundTrips(c, expected);
        WrongMap(c, p);
        CheckColumns(c, entry);
    }

    static void RecycleStateNumber(Campaign c, Nation b, int part, ScenarioState other)
    {
        var region = c.States.Last(s => s.NationMapIndex == other.NationMapIndex && s != other &&
            s.MapIndex != Region(0, 0) && c.ProvinceMap.ProvincesOfState(s.MapIndex).Length > 1);
        var unrelated = c.ProvinceMap.ProvincesOfState(region.MapIndex)[0];
        StatePartition.Annex(c, new[] { unrelated }, b, asConquest: false, byConsent: true);
        Check(c.ProvinceMap.ProvinceToState[unrelated] == part, "an unrelated split reuses the departed region number");
    }

    static void Sign(Campaign c, Nation a, Nation b, int[] from, int other)
    {
        var proposal = new ProposeDealCommand { IssuerId = a.Id, ToId = b.Id, FromRegions = from, ToRegions = new[] { other } };
        proposal.Apply(c);
        var id = proposal.Outcome.PendingOfferId;
        Check(id > 0 && !c.Chronicle.Entries.Any(DealLocations.HasSnapshot), "an unanswered proposal is not news");
        var reply = new RespondDealCommand { IssuerId = b.Id, OfferId = id, Reply = DealReply.Accept };
        reply.Apply(c);
        Check(reply.Outcome.Accepted, "human signs the exact terms");
    }

    static void CheckBoth(Campaign c, DealLocation[] expected)
    {
        var entry = c.Chronicle.Entries.Single(e => e.Kind == "deal_signed");
        var line = NewsFeed.Lines(c).Single(e => e.Sequence == entry.Sequence);
        Check(MatchesLand(DealLocations.For(c, entry), expected) && MatchesLand(DealLocations.For(c, line), expected),
            "chronicle and news retain all three original groups");
        Check(DealLocations.For(c, line with { Day = line.Day + 1 }).Count == 0 &&
            DealLocations.For(c, entry with { }).Count == 0, "unrelated lines and detached records do not resolve");
    }

    static void RoundTrips(Campaign c, DealLocation[] expected)
    {
        var root = Directory.CreateTempSubdirectory("dof-deal-land-").FullName;
        try
        {
            foreach (var text in new[] { true, false })
            {
                c.Defines.SaveTextFormat = text;
                var slot = text ? "text" : "binary";
                SaveSystem.Save(root, slot, c, "test");
                Reload(SaveSystem.Load(root, slot, "test", c.ProvinceMap.ProvinceCount));
            }
            Reload(SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "test"), "test"));
        }
        finally { Directory.Delete(root, true); }

        void Reload(SaveLoadResult result)
        {
            if (!result.Success) throw new Exception(result.Warning);
            var copy = result.Campaign;
            Check(DealLocations.For(copy, copy.Chronicle.Entries.Single(e => e.Kind == "deal_signed")).Count == 0,
                "an unattached campaign offers no location");
            copy.AttachProvinceTopology(PlainWorld().c.ProvinceMap);
            CheckBoth(copy, expected);
            Check(copy.Chronicle.Entries.Single(e => e.Kind == "deal_signed") ==
                c.Chronicle.Entries.Single(e => e.Kind == "deal_signed"), "structural chronicle equality");
        }
    }

    static void WrongMap(Campaign c, int p)
    {
        var entry = c.Chronicle.Entries.Single(e => e.Kind == "deal_signed");
        var original = c.MapId;
        c.MapId = "another_map";
        Check(DealLocations.HasSnapshot(entry) && DealLocations.For(c, entry).Count == 0, "different map of identical size");
        c.MapId = original;
        c.ProvinceMap.ProvinceCenterCell[p]++;
        Check(DealLocations.For(c, entry).Count == 0, "a changed centre rejects a recycled province id");
        c.ProvinceMap.ProvinceCenterCell[p]--;
    }

    static void CheckColumns(Campaign c, ChronicleEntry entry)
    {
        var raw = JsonSerializer.Serialize(entry);
        var old = JsonNode.Parse(raw).AsArray();
        old.RemoveAt(14);
        old[13] = 1;
        Check(!DealLocations.HasSnapshot(old.Deserialize<ChronicleEntry>()), "older numeric public flag and 14 columns");
        Check(!DealLocations.HasSnapshot(JsonSerializer.Deserialize<ChronicleEntry>("{\"Kind\":\"deal_signed\",\"Public\":true}")),
            "legacy chronicle object");
        var row = JsonNode.Parse(raw).AsArray();
        row[13] = false;
        var closed = row.Deserialize<ChronicleEntry>();
        c.Chronicle.Restore(new[] { closed });
        Check(!DealLocations.HasSnapshot(closed) && !NewsFeed.Lines(c).Any() &&
            JsonNode.Parse(JsonSerializer.Serialize(closed)).AsArray().Count == 14, "a private record never carries the extension");
        foreach (var extra in new[] { "[]", "[1]", "[9]", "[1,\"x\",2147483647,3,3,[1,1,1]]",
            "[1,\"x\",1,3,3,[0,0,1]]", "[1,\"x\",1,3,3,[0,1,1],[1,1,1]]" })
        {
            row[13] = true;
            row[14] = JsonNode.Parse(extra);
            var parsed = JsonSerializer.Deserialize<ChronicleEntry[]>("[" + row.ToJsonString() + "," + raw + "]");
            c.Chronicle.Restore(new[] { parsed[0] });
            Check(DealLocations.HasSnapshot(parsed[0]) && parsed[0].Land.Areas.Length == 0 &&
                DealLocations.For(c, parsed[0]).Count == 0 && parsed[1] == entry, "invalid geometry cannot redirect the next row");
        }
    }

    static void NonTerritorial()
    {
        var (c, a, b) = PlainWorld();
        var result = Ultimatum.ResolveDeal(c, a, b, new(new() { Cash = 2 }, new()));
        var entry = c.Chronicle.Entries.Single(e => e.Kind == "deal_signed");
        Check(result.Accepted && !DealLocations.HasSnapshot(entry) &&
            JsonNode.Parse(JsonSerializer.Serialize(entry)).AsArray().Count == 14, "cash only retains the old row");
    }
}
