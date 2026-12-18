using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

/// <summary>Compare the front staff's lookup with the original live access walk.
/// No stopwatch thresholds, file fixtures or changes to the orders under test.</summary>
static class FrontManagerIndexTests
{
    [TestSuite("--front-manager-index-only", IncludeInDefaultRun = true,
        Description = "Front staff passage, route ties, safe holes and mutation during a suspended look")]
    public static void Run()
    {
        var c = World(granted: true);
        var other = World(granted: false);
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        using (var look = FrontManager.TickStages(c).GetEnumerator())
        {
            Check(look.MoveNext() && look.MoveNext(), "paused inside the front staff pass");
            // First direct reads, then the batched route-relation lookup. In both paths
            // the diplomatic policy, direction of the grant and insertion order must agree.
            for (var pass = 0; pass < 3; pass++)
                for (var guest = 0; guest < c.Nations.Count; guest++)
                    Compare(c, guest);
            Check(MilitaryAccess.Controllers(c, 0).SetEquals(new ushort[] { 10, 12, 13 }) &&
                  !MilitaryAccess.Controllers(c, 2).Contains(10), "dormant grant is directional");
            VerifyRoute(c, granted: true);
            FrontManager.Tick(other);
            VerifyRoute(other, granted: false);
            VerifyRoute(c, granted: true);
            Check(CampaignFingerprint.Of(c) == before && c.Random.State == random,
                "reads and a different campaign's pass preserve the first world's fingerprint and RNG");

            // No change in table size. Changing the grant must still invalidate the index.
            c.DormantRelations[2L].MilitaryAccessByB = false;
            Compare(c, 0);
            VerifyRoute(c, granted: false);
            c.DormantRelations[2L].MilitaryAccessByB = true;
            Compare(c, 0);
            VerifyRoute(c, granted: true);
            Check(!c.Relations.ContainsKey(2L), "looking up a sleeping grant never wakes it");
        }
        // An early return must release the borrowed index. In the next staff pass
        // an awake neutral record overrides the sleeping grant with the same pair key.
        c.Relations[2L] = new DiplomaticRelation { A = 0, B = 2 };
        using (var next = FrontManager.TickStages(c).GetEnumerator())
        {
            Check(next.MoveNext() && next.MoveNext(), "next staff pass starts independently");
            for (var i = 0; i < 7; i++) Compare(c, 0);
            VerifyRoute(c, granted: false);
        }
        c.Relations.Remove(2L);
        Check(CampaignFingerprint.Of(c) == before && c.Random.State == random,
            "restoring the test grant restores the original campaign exactly");
    }

    private static void Compare(Campaign c, int nation)
    {
        var reference = MilitaryAccess.Controllers(c, nation);
        var actual = new HashSet<ushort>();
        FrontManager.FillStaffPassage(c, nation, actual);
        if (!actual.SequenceEqual(reference))
            throw new Exception($"front staff controller set or order changed for nation {nation}");
    }

    private static void VerifyRoute(Campaign c, bool granted)
    {
        using var context = FrontDisengagement.SelectionContext.Obtain(c, c.Wars[0], 0, 4);
        Check(context.Safe(1) && context.Safe(3) && context.Safe(4) && !context.Safe(5) &&
              !context.PassagePrepared, "home, coalition and occupied cells need no passage table");
        Check(context.Safe(2) == granted && context.PassagePrepared, "first foreign post checks real permission");
        Check(context.Route(1).SequenceEqual(new[] { granted ? 2 : 3, 4 }),
            "equal-length routes keep the first legal neighbor in original BFS order");
        using var direct = FrontDisengagement.SelectionContext.Obtain(c, c.Wars[0], 0, 4);
        Check(!direct.PassagePrepared && direct.Route(1).SequenceEqual(new[] { granted ? 2 : 3, 4 }),
            "a search without a foreign safety probe builds its own access data");
    }

    private static Campaign World(bool granted)
    {
        var c = new Campaign(91837);
        for (var i = 0; i < 4; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 10 + i, Population = 1000, Tag = "F" + i });
        var owners = new ushort[] { 0, 10, 12, 13, 10, 11 };
        int[][] links = { Array.Empty<int>(), new[] { 2, 3 }, new[] { 1, 4 },
            new[] { 1, 4 }, new[] { 2, 3, 5 }, new[] { 4 } };
        var constructor = typeof(ProvinceTopology).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var map = (ProvinceTopology)constructor.Invoke(new object[]
        {
            new ushort[1], new ushort[] { 0, 1, 2, 3, 4, 5 }, owners,
            new int[owners.Length], links, 1, 1
        });
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, (ushort[])owners.Clone());
        var war = new StrategicWar { Id = 7, AttackerId = 0, DefenderId = 1 };
        war.AttackerAllies.Add(3);
        c.Wars.Add(war);
        c.Armies.Add(new Army { Id = 42, NationId = 1, ProvinceId = 5, Divisions = 1f, DirectOrder = true });
        c.DormantRelations[2L] = new DiplomaticRelation { A = 0, B = 2, MilitaryAccessByB = granted };
        return c;
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("FAIL front staff passage: " + description);
        Console.WriteLine("PASS front staff passage: " + description);
    }
}
