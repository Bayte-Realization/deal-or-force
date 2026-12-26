using System;
using DealOrForce.Simulation;

static class MilitiaRosterTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL militia roster: " + label);
        Console.WriteLine("PASS militia roster: " + label);
    }

    // Countries 7 and above need no local region. A stale mobilisation mark
    // will be cleared only if the government has no other belligerent.
    const int Mark = 6901;
    static Campaign World(int warId)
    {
        var c = AdvanceTargetTests.Fixture();
        for (int id = 2; id < 18; id++)
        {
            var nation = new Nation { Id = id, MapIndex = 500 + id, Tag = $"RT{id}",
                Name = $"Country {id}", Population = 1_000_000 };
            nation.MilitiaReadiness[Mark] = 0.125f;
            c.Nations.Add(nation);
        }
        var war = c.Wars[0];
        war.Id = warId;
        war.AttackerAllies.Add(7);
        war.AttackerAllies.Add(10);
        war.DefenderAllies.Add(15);
        c.Wars.Add(new StrategicWar { Id = warId + 1, AttackerId = 9, DefenderId = 99999 });
        c.Wars[^1].AttackerAllies.Add(11);
        c.Wars.Add(new StrategicWar { Id = warId + 2, AttackerId = 14, DefenderId = 99998 });
        c.MarkWarsChanged();
        return c;
    }

    static bool Mobilised(Campaign campaign, int id) => campaign.Nations[id].MilitiaReadiness.ContainsKey(Mark);

    [TestSuite("--militia-roster-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Run()
    {
        var old = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => false;
            Mutations();
        }
        finally { Campaign.StageOverdueOverride = old; }
    }

    static void Mutations()
    {
        var c = World(801);
        using var pass = MilitiaCore.TickStages(c).GetEnumerator();
        Check(pass.MoveNext() && pass.MoveNext() && !Mobilised(c, 6) && Mobilised(c, 7),
            "the first group stops at the original frame boundary");
        var war = c.Wars[0];
        // Same count, same revision, changed membership while the pass yields.
        war.AttackerAllies.Remove(10);
        war.AttackerAllies.Add(8);
        c.Wars.Add(new StrategicWar { Id = 850, AttackerId = 12, DefenderId = 13 });
        Check(pass.MoveNext(), "the second group reaches its boundary");
        Check(Mobilised(c, 7) && Mobilised(c, 8) && !Mobilised(c, 10),
            "a live ally replaces a former member even on the same day");
        Check(Mobilised(c, 9) && Mobilised(c, 11) && !Mobilised(c, 14),
            "a valid co-belligerent counts even when the other side is missing");
        Check(!Mobilised(c, 12) && !Mobilised(c, 13),
            "a newly declared conflict first gets a roster on the next pass");
        war.Ended = true;
        c.MarkWarsChanged();
        while (pass.MoveNext()) { }
        Check(!Mobilised(c, 15), "a war ended between groups no longer mobilises its later participants");
        c.Nations[12].MilitiaReadiness[Mark] = 0.125f;
        MilitiaCore.Tick(c);
        Check(Mobilised(c, 12), "the following pass uses the new conflict");

        var duplicate = World(901);
        duplicate.Wars.Add(new StrategicWar { Id = 901, AttackerId = 16, DefenderId = 99999 });
        duplicate.MarkWarsChanged();
        MilitiaCore.Tick(duplicate);
        Check(!Mobilised(duplicate, 16) && Mobilised(duplicate, 7),
            "a duplicate legacy war id still uses its final daily roster");

        var first = World(1001);
        using var pending = MilitiaCore.TickStages(first).GetEnumerator();
        Check(pending.MoveNext() && pending.MoveNext(), "a second world can start mid-pass");
        MilitiaCore.Tick(World(1101));
        while (pending.MoveNext()) { }
        Check(Mobilised(first, 7) && Mobilised(first, 10) && Mobilised(first, 15),
            "another campaign cannot replace the paused campaign's mobilisation roster");
    }
}
