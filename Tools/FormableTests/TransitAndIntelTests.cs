// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using DealOrForce.Simulation;

internal static class TransitAndIntelTests
{
    [TestSuite("--transit-intel-only", IncludeInDefaultRun = false,
        Description = "Passage changes at a batch boundary and intelligence isolation across campaigns.")]
    public static void Run()
    {
        CheckAccess();
        CheckVision();
        CheckLateViewer();
        CheckParallelNetworks();
        CheckRelationRelease();
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Transit and intel: " + detail);
        Console.WriteLine("PASS transit and intel: " + detail);
    }

    private static Campaign Relations()
    {
        var c = new Campaign(267) { StepOpensNewDay = true };
        for (int id = 0; id < 48; id++)
        {
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = "A" + id, Population = 1000 });
            for (int other = 0; other < id; other++) CampaignDiplomacy.Get(c, other, id);
        }
        return c;
    }

    private static void CheckRelationRelease()
    {
        var closed = CloseIntelligenceReview();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!closed.IsAlive, "the last intelligence review releases its relation rows without opening another campaign");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CloseIntelligenceReview()
    {
        var c = Relations();
        c.FeatureOverrides["intelligence"] = true;
        c.Defines.CovertAiIncomeShare = 0f;
        var owner = c.Nations[0];
        owner.Gdp = owner.Treasury = 100f;
        var first = CampaignDiplomacy.Get(c, 0, 1);
        first.Stance = DiplomaticStance.Rival;
        CampaignDiplomacy.Get(c, 0, 2).Stance = DiplomaticStance.Rival;
        IntelNetworks.Tick(c);
        Check(owner.IntelNetworks.ContainsKey(1), "equally attractive intelligence targets follow relation table order");
        return new WeakReference(first);
    }

    private static void CheckAccess()
    {
        var first = Relations();
        var second = Relations();
        var rows = first.Relations.Values.ToArray();
        var other = second.Relations.Values.ToArray();
        var before = first.DealInboxRevision;
        foreach (var i in new[] { 510, 511, 1023 }) rows[i].MilitaryAccessRequestedBy = rows[i].A;
        rows[511].MilitaryAccessByA = true;
        other[511].MilitaryAccessByB = true;
        using var pass = MilitaryAccess.TickStages(first).GetEnumerator();
        using var parallel = MilitaryAccess.TickStages(second).GetEnumerator();
        Check(pass.MoveNext() && parallel.MoveNext() && rows[510].MilitaryAccessRequestedBy == -1 &&
              rows[511].MilitaryAccessRequestedBy >= 0 && first.DealInboxRevision == before + 1,
            "a pause precedes the 512th pair");
        rows[511].Stance = DiplomaticStance.AtWar;
        rows[511].MilitaryAccessByB = true;
        rows[512].MilitaryAccessRequestedBy = rows[512].B;
        Check(parallel.MoveNext() && pass.MoveNext() && !rows[511].MilitaryAccessByA &&
              !rows[511].MilitaryAccessByB && other[511].MilitaryAccessByB && !other[511].MilitaryAccessByA &&
              first.DealInboxRevision == before + 3 && rows[1023].MilitaryAccessRequestedBy >= 0,
            "the resumed pass reads new grants and requests in the proper world");
        rows[1023].MilitaryAccessRequestedDay = first.ElapsedDays;
        rows[1023].MilitaryAccessByA = rows[1023].MilitaryAccessByB = true;
        rows[1023].MilitaryAccessByA = false;
        Check(!pass.MoveNext() && !parallel.MoveNext() && MilitaryAccess.Pending(first, rows[1023]) &&
              !rows[1023].MilitaryAccessByA && rows[1023].MilitaryAccessByB &&
              first.DealInboxRevision == before + 3, "renewal and the opposite grant survive the second pause");
    }

    private static Campaign World(int target)
    {
        var c = ExclaveSupplyTests.Rack();
        c.Armies.Clear();
        c.Nations.Add(new Nation { Id = 2, MapIndex = 102, Tag = "EX2", Population = 1000 });
        c.FeatureOverrides["intelligence"] = true;
        Array.Fill(c.ProvinceController, (ushort)101);
        c.ProvinceController[4] = 102;
        c.Nations[0].IntelNetworks[target] = 1f;
        CampaignIntel.Invalidate(c);
        return c;
    }

    private static void CheckVision()
    {
        var c = World(1);
        Check(CampaignIntel.CanSeeProvince(c, 0, 3) && !CampaignIntel.CanSeeProvince(c, 0, 4),
            "a full network sees only the target's territory");
        var recall = new IntelNetworkCommand { IssuerId = 0, TargetId = 1, Action = "recall" };
        recall.Apply(c);
        Check(recall.Refusal.Length == 0 && !CampaignIntel.CanSeeProvince(c, 0, 3),
            "recalling the network restores fog in the same hour");

        c.Defines.BorderVisionDepth = 1;
        c.ProvinceController[1] = 100;
        CampaignIntel.Invalidate(c);
        var map = c.ProvinceMap;
        Check(!CampaignIntel.CanSeeProvince(c, 0, 4), "the far bank starts outside border vision");
        map.AttachCrossings(new[] { new ResolvedCrossing { Id = "intel", From = 1, To = 4 } });
        Check(CampaignIntel.CanSeeProvince(c, 0, 4), "a new crossing extends the current border");
        map.AttachCrossings(Array.Empty<ResolvedCrossing>());
        Check(!CampaignIntel.CanSeeProvince(c, 0, 4), "removing the crossing restores the original border");

        var enemy = new Army { Id = 73, NationId = 2, ProvinceId = 4 };
        var battle = new LandBattle { AttackerId = 0, DefenderId = 2, ProvinceId = 4 };
        battle.Defenders.Add(enemy.Id);
        c.Armies.Add(enemy);
        c.Battles.Add(battle);
        Check(CampaignIntel.CanSeeArmy(c, 0, enemy), "an active battle gives a contact");
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, null);
        Check(!CampaignIntel.CanSeeArmy(c, 0, enemy), "an absent map cannot reveal an old battle contact");
    }

    private static void CheckLateViewer()
    {
        const int viewer = 4_896;
        var world = World(1);
        while (world.Nations.Count <= viewer)
            world.Nations.Add(new Nation { Id = world.Nations.Count, MapIndex = 200 + world.Nations.Count });
        var late = world.Nations[viewer];
        late.Population = 1000;
        world.ProvinceController[4] = (ushort)late.MapIndex;
        world.Defines.BorderVisionDepth = 0;
        CampaignIntel.Invalidate(world);
        var view = CampaignIntel.Vision(world, viewer);
        var revision = view.Revision;
        Check(view.Sees(4) && ReferenceEquals(view, CampaignIntel.Vision(world, viewer)) &&
              view.Revision == revision, "a late viewer reuses the same published reach");

        world.ProvinceController[4] = 102;
        CampaignIntel.Invalidate(world);
        Check(!CampaignIntel.Vision(world, viewer).Sees(4),
            "a late viewer loses contact after the controller changes");
        Check(!CampaignIntel.Vision(world, int.MaxValue).Sees(4),
            "an unknown sparse identifier cannot borrow another country's view");
    }

    private static void CheckParallelNetworks()
    {
        var first = World(1);
        var second = World(2);
        Exception error = null;
        using var start = new ManualResetEventSlim(false);
        void Read(Campaign c, int own, int hidden)
        {
            try
            {
                start.Wait();
                for (int i = 0; i < 250; i++)
                {
                    CampaignIntel.Invalidate(c);
                    var view = CampaignIntel.Vision(c, 0);
                    if (!view.Sees(own) || view.Sees(hidden))
                        throw new Exception("intel crossed between campaigns");
                }
            }
            catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
        }
        var peer = new Thread(() => Read(second, 4, 3)) { IsBackground = true };
        peer.Start();
        start.Set();
        Read(first, 3, 4);
        peer.Join();
        if (error is not null) throw new Exception("concurrent networks", error);
        Check(true, "simultaneous campaigns keep their own intelligence targets");
    }
}
