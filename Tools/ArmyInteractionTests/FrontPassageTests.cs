using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

// Compare the historical directory walk, sparse native batch, and managed
// reference in one process. Compare in order, not merely by membership.
static class FrontPassageTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL front passage: " + label);
    }

    static Campaign World(int count)
    {
        var c = new Campaign(2054) { ScenarioId = "front_passage_fixture" };
        for (int id = 0; id < count; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = 100 + id, Tag = "F" + id, Population = 10_000 });
        return c;
    }

    static void Compare(Campaign c, int guest, params ushort[] expected)
    {
        var random = c.Random.State;
        NativeKernelsLoader.EnablePassage = false;
        var reference = MilitaryAccess.Controllers(c, guest);
        if (expected.Length > 0) Check(reference.SequenceEqual(expected), $"fixture country {guest}");
        NativeKernelsLoader.EnablePassage = true;
        foreach (bool sparse in new[] { false, true })
        {
            NativePassage.FrontPassageEnabled = sparse;
            var actual = MilitaryAccess.Controllers(c, guest);
            Check(reference.SequenceEqual(actual), $"ordered hosts for {guest} sparse={sparse}");
            if (!NativePassage.Enabled(c)) continue;
            var direct = new HashSet<ushort> { 65535 };
            Check(NativePassage.TryFill(c, guest, c.NationById(guest), direct) &&
                direct.First() == 65535 && direct.Skip(1).SequenceEqual(reference),
                $"direct batch preserves prior entries and order for {guest} sparse={sparse}");
        }
        Check(random == c.Random.State, "read-only passage preserves randomness");
    }

    static void Changes()
    {
        var c = World(300);
        var other = World(300);
        var forward = CampaignDiplomacy.Get(c, 0, 1);
        var reverse = CampaignDiplomacy.Get(other, 0, 1);
        forward.MilitaryAccessByB = true;
        reverse.MilitaryAccessByA = true;
        Compare(c, 0, 100, 101);
        Compare(other, 0, 100);
        Compare(c, 1, 101);
        Compare(other, 1, 100, 101);
        c.Relations.Remove(1L);
        c.DormantRelations[1L] = forward;
        Compare(c, 0, 100, 101);
        Check(c.DormantRelations.ContainsKey(1L) && !c.Relations.ContainsKey(1L), "a read does not wake a dormant grant");
        c.DormantRelations.Remove(1L);
        c.Relations[1L] = forward;
        forward.Stance = DiplomaticStance.AtWar;
        Compare(c, 0, 100);
        forward.Stance = DiplomaticStance.Neutral;
        forward.MilitaryAccessByB = false;
        c.Nations[12].SubjectType = "vassal";
        c.Nations[12].OverlordId = 0;
        Compare(c, 0, 100, 112);
        Compare(c, 12, 100, 112);
        c.Nations[12].OverlordId = 1;
        Compare(c, 0, 100);
        Compare(c, 1, 101, 112);
        c.Nations[12].SubjectType = "";
        Compare(c, 1, 101);
        other.Nations[12].OverlordId = 1;
        other.Nations[12].SubjectType = "vassal";
        Compare(c, 1, 101);
        Compare(other, 1, 100, 101, 112);
        other.Nations[12].SubjectType = "";
        Compare(other, 1, 100, 101);
        c.Nations[12].SubjectType = "puppet";
        Compare(c, 1, 101, 112);
        c.Nations[12].SubjectType = "";
        Compare(c, 1, 101);
        var war = new StrategicWar { Id = 17, AttackerId = 0, DefenderId = 9 };
        war.AttackerAllies.Add(7);
        war.AttackerAllies.Add(5);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        Compare(c, 0, 100, 105, 107);
        war.AttackerAllies.Remove(5);
        war.DefenderAllies.Add(5);
        c.Nations[5].SubjectType = "vassal";
        c.Nations[5].OverlordId = 0;
        Compare(c, 0, 100, 107);
        c.Nations.Add(new Nation { Id = 300, MapIndex = 599, Tag = "NEW", SubjectType = "vassal", OverlordId = 0 });
        Compare(c, 0, 100, 107, 599);
        var shared = World(260);
        shared.Nations[1].MapIndex = 100;
        shared.Nations[2].MapIndex = 0;
        shared.Nations[3].MapIndex = -1;
        shared.Nations[4].MapIndex = 8;
        shared.Nations[4].OverlordId = 1;
        shared.Nations[4].SubjectType = "vassal";
        Compare(shared, 1, 100, 8);
        Compare(shared, 2);
        Console.WriteLine("PASS front passage active roster, mirrored grants, sovereignty, coalition changes and shared map codes");
    }

    static Campaign Mixed(int size)
    {
        var c = World(size);
        var rand = new Random(2054);
        for (int i = 0; i < size / 40; i++)
        {
            var a = rand.Next(size / 4);
            var b = rand.Next(size / 4, size);
            var war = new StrategicWar { Id = i, AttackerId = a, DefenderId = b };
            war.AttackerAllies.Add((a + 11) % (size / 4));
            war.DefenderAllies.Add((b - 3) % size);
            c.Wars.Add(war);
        }
        for (int i = 1; i < size; i += 23)
        {
            c.Nations[i].OverlordId = rand.Next(i);
            c.Nations[i].SubjectType = "puppet";
        }
        for (int i = 2; i < size; i += 97)
        {
            var relation = CampaignDiplomacy.Get(c, rand.Next(i), i);
            relation.MilitaryAccessByA = (i & 1) != 0;
            relation.MilitaryAccessByB = (i & 2) != 0;
        }
        c.MarkWarsChanged();
        return c;
    }

    static void RestoredAccess()
    {
        var c = AdvanceTargetTests.Fixture();
        c.ConfigureSinglePlayer(0);
        for (int i = c.Nations.Count; i < 260; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 500 + i, Tag = "R" + i, Population = 10_000 });
        var permit = CampaignDiplomacy.Get(c, 0, 3);
        permit.MilitaryAccessByB = true;
        Compare(c, 0, 500, 503);
        c.Nations[13].SubjectType = "vassal";
        c.Nations[13].OverlordId = 0;
        Compare(c, 0, 500, 503, 513);
        var bytes = SaveSystem.ExportNetworkSnapshot(c, "front-passage");
        permit.MilitaryAccessByB = false;
        c.Nations[13].SubjectType = "";
        Compare(c, 0, 500);
        var restored = SaveSystem.ImportNetworkSnapshot(bytes, "front-passage");
        Check(restored.Success, "restore live access: " + restored.Warning);
        Compare(restored.Campaign, 0, 500, 503, 513);
        Compare(c, 0, 500);
        CampaignDiplomacy.Get(restored.Campaign, 0, 3).MilitaryAccessByB = false;
        Compare(restored.Campaign, 0, 500, 513);
        restored.Campaign.Nations[13].SubjectType = "";
        Compare(restored.Campaign, 0, 500);
        Console.WriteLine("PASS front passage restored grants stay scoped to the loaded world");
    }

    static Campaign Assault()
    {
        var c = AdvanceTargetTests.Fixture();
        c.ConfigureSinglePlayer(0);
        c.StepOpensNewDay = false;
        for (int i = 0; i < 39; i++)
        {
            var a = AdvanceTargetTests.Unit(c, i, 0, 14, ArmyOrder.Spearhead);
            a.DirectOrder = true;
            a.OrderProvinceId = 15;
            a.PlannedRoute.Add(15);
            a.ReadyDay = i < 3 ? 5 : 0;
        }
        AdvanceTargetTests.Unit(c, 39, 1, 15, ArmyOrder.DefendFront);
        return c;
    }

    static void SlicedAdvance()
    {
        var old = Campaign.StageOverdueOverride;
        try
        {
            var eager = Assault();
            var sliced = Assault();
            var changed = Assault();
            Campaign.StageOverdueOverride = static () => false;
            Warfare.Tick(eager);
            Campaign.StageOverdueOverride = static () => true;
            Warfare.Tick(sliced);
            Check(eager.Battles.Single().Attackers.Count == 36 &&
                eager.Battles[0].Attackers.SequenceEqual(sliced.Battles.Single().Attackers) &&
                CampaignFingerprint.Of(eager) == CampaignFingerprint.Of(sliced) &&
                eager.Random.State == sliced.Random.State, "yield boundaries preserve formation order and world state");
            bool paused = false;
            foreach (var _ in Warfare.TickStages(changed))
            {
                if (paused || changed.Battles.Count == 0 || changed.Battles[0].Attackers.Count != 15) continue;
                paused = true;
                changed.Armies[18].PlanActive = false;
            }
            Check(paused && !changed.Armies[18].InBattle &&
                changed.Battles.Single().Attackers.SequenceEqual(eager.Battles[0].Attackers.Where(id => id != 18)),
                "resuming rechecks the unprocessed order at the yield boundary");
            Console.WriteLine("PASS front advance sliced and eager parity, plus a cancelled order between slices");
        }
        finally { Campaign.StageOverdueOverride = old; }
    }

    static void Bench(Campaign c, bool sparse)
    {
        NativePassage.FrontPassageEnabled = sparse;
        const int rounds = 4096;
        var result = new HashSet<ushort>();
        var timer = new Stopwatch();
        int total = 0;
        for (var i = 0; i < 256; i++)
        {
            result.Clear();
            MilitaryAccess.FillControllers(c, i, result);
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        timer.Restart();
        for (int i = 0; i < rounds; i++)
        {
            result.Clear();
            MilitaryAccess.FillControllers(c, i % c.Nations.Count, result);
            total += result.Count;
        }
        timer.Stop();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine(FormattableString.Invariant($"PASSAGE_BENCH sparse={sparse} calls={rounds} hosts={c.Nations.Count} returned={total} ms={timer.Elapsed.TotalMilliseconds:F3} allocated={bytes}"));
    }

    [TestSuite("--front-passage-only", Phase = ArmySuitePhase.PreCampaign, IncludeInDefaultRun = false)]
    public static void Run(string[] args)
    {
        var old = (NativeKernelsLoader.EnablePassage, NativePassage.FrontPassageEnabled, NativeKernelsLoader.SimulateUnavailableForTests);
        try
        {
            bool native = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapPassage, "dof_front_passage_v2", out _);
            bool legacy = NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPassage);
            Check(!args.Contains("--require-front-passage") || native, "requested native export must be present");
            Check(!args.Contains("--require-legacy-passage") || (legacy && !native), "requested legacy-only library must be loaded");
            Check(!args.Contains("--require-managed-passage") || !legacy, "requested managed path must be active");
            Changes();
            RestoredAccess();
            SlicedAdvance();
            var c = Mixed(4896);
            for (int i = 0; i < 512; i++) Compare(c, i * 31 % c.Nations.Count);
            var expected = MilitaryAccess.Controllers(c, 0);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(MilitaryAccess.Controllers(c, 0).SequenceEqual(expected), "unavailable library uses managed reference");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Console.WriteLine($"PASS front passage 512 guests, ordered fallback, native v1={legacy} v2={native}");
            if (args.Contains("--front-passage-bench") && native)
                foreach (bool mode in new[] { false, true, true, false }) Bench(c, mode);
        }
        finally
        {
            (NativeKernelsLoader.EnablePassage, NativePassage.FrontPassageEnabled, NativeKernelsLoader.SimulateUnavailableForTests) = old;
        }
    }
}
