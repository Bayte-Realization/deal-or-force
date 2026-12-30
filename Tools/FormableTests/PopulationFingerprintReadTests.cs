// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class PopulationFingerprintReadTests
{
    [TestSuite("--population-fingerprint-read-only", IncludeInDefaultRun=false,
        Description="Fingerprint retains unexposed population slices and respects pending edits and partial states")]
    public static void Run() => Verify(Campaign.CreateBootstrap(42));

    private static void Require(bool ok,string detail)
    {
        if (!ok) throw new InvalidOperationException("Population fingerprint: " + detail);
    }

    private static ScenarioState Region(int id)
    {
        var state=new ScenarioState { MapIndex=id };
        state.PopulationGroups.Add(new PopulationGroup { Culture="x", Religion="y", Profession="z", Size=13 });
        return state;
    }

    private static List<ScenarioState> Partial(PopulationSoA data)
    {
        var rows=new List<ScenarioState> { Region(5001),Region(5002),Region(5003),new() { MapIndex=5004 },Region(5005) };
        var first=rows[0].PopulationGroups[0];
        first.Profession=null;
        first.Wealth=BitConverter.Int32BitsToSingle(0x7FC00067);
        first.Employment=-0f;
        first.Size=long.MaxValue;
        data.BindAndImportFromStates(rows);
        rows[1].PopulationGroups.Add(new PopulationGroup { Culture="pending",Size=29 });
        Require(data.TryGetStateSlice(2,out var offset,out _),"missing source");
        data.Size[offset]=47;
        data.ProfessionId[offset]=ushort.MaxValue;
        data.MarkStateModifiedBySoa(2);
        data.UpdateStateSliceCountAfterInPlaceEdit(4,0);
        rows.Add(Region(5006)); // A detached state has no column slot.
        return rows;
    }

    internal static void Verify(Campaign world)
    {
        var data=new PopulationSoA();
        var rows=Partial(data);
        int start=world.States.Count;
        world.States.AddRange(rows);
        try
        {
            var hash=CampaignFingerprint.Of(world);
            Require(hash==CampaignFingerprint.Of(world),"repeat changed the result");
            CheckFlags(data);
            CheckEdits(world,rows[1],hash);
            CheckSuppressed(world,hash);
            CheckFlags(data);
            foreach (var state in rows) _=state.PopulationGroups;
            Require(CampaignFingerprint.Of(world)==hash,"legacy list differs");
            Require(rows[2].PopulationGroups[0].Size==47 && rows[4].PopulationGroups.Count==0,"stale materialization");
        }
        finally
        {
            world.States.RemoveRange(start,rows.Count);
        }
    }

    private static void CheckEdits(Campaign world,ScenarioState state,ulong hash)
    {
        var pending=state.PopulationGroups[1];
        pending.Size++;
        Require(CampaignFingerprint.Of(world)!=hash,"pending edit missing");
        pending.Size--;
        Require(CampaignFingerprint.Of(world)==hash,"restored edit differs");
    }

    private static void CheckFlags(PopulationSoA data)
    {
        for (int i=0;i<data.StateCount;i++)
            Require(data.IsStateExposed(i)==(i==1),"unexpected exposure at "+i);
    }

    private static void CheckSuppressed(Campaign world,ulong hash)
    {
        bool old=ScenarioState.SuppressPopulationGroupsJson;
        try
        {
            ScenarioState.SuppressPopulationGroupsJson=true;
            Require(CampaignFingerprint.Of(world)!=hash,"JSON suppression ignored");
        }
        finally
        {
            ScenarioState.SuppressPopulationGroupsJson=old;
        }
    }
}
