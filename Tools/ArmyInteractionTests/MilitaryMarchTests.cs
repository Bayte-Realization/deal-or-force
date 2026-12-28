// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class MilitaryMarchTests
{
    private static Campaign Replacements(int count)
    {
        var c = new Campaign(7241) { ScenarioId = "march_shares" };
        c.Nations.Add(new Nation { Id = 0, MapIndex = 500, Tag = "MA0", Population = 1_000_000,
            Gdp = 100, Treasury = 20, ManpowerReserve = 1000, ReinforcementCapacity = 120 });
        for (int i = 0; i < count; i++)
            c.Armies.Add(new Army { Id = 100 + i, NationId = 0, Divisions = 1, Strength = .5f,
                Personnel = 7500, SupplyLevel = 1f, Entrenchment = 1f, LastReinforced = -1f });
        return c;
    }

    [TestSuite("--march-isolation-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void IsolatedShares()
    {
        var solo = Replacements(2);
        MilitaryOperations.Tick(solo);
        var first = Replacements(2);
        var second = Replacements(1);
        using var pass = MilitaryOperations.TickStages(first).GetEnumerator();
        if (!pass.MoveNext() || first.Nations[0].ManpowerReserve != 1000)
            throw new Exception("Expected a pause after weighing replacements and before paying them");
        MilitaryOperations.Tick(second);
        if (pass.MoveNext()) throw new Exception("Two formations should fit in the first march batch");
        if (second.Armies[0].LastReinforced != 120f || first.Armies[0].LastReinforced != 60f ||
            first.Armies[1].LastReinforced != 60f || first.Nations[0].ManpowerReserve != 880f ||
            CampaignFingerprint.Of(first) != CampaignFingerprint.Of(solo) || first.Random.State != solo.Random.State)
            throw new Exception("An interleaved campaign changed the first army's replacement shares");
        Console.WriteLine("PASS march isolation: paused and uninterrupted replacements, fingerprint and RNG agree");
    }

    [TestSuite("--march-batches-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void ChangedPermission()
    {
        var c = Replacements(0);
        c.Nations.Add(new Nation { Id = 1, MapIndex = 501, Tag = "MA1", Population = 1_000_000, Gdp = 100, Treasury = 20 });
        var map = FriendlyRouteSearchTests.Map();
        map.ProvinceToNation[2] = map.ProvinceToNation[3] = 501;
        for (int p = 1; p <= 8; p++)
            c.States.Add(new ScenarioState { Id = "march_" + p, MapIndex = 2000 + p, NationMapIndex = map.ProvinceToNation[p],
                NationId = "MA" + (map.ProvinceToNation[p] - 500), Population = 100_000 });
        c.AttachProvinceTopology(map);
        c.Armies.Clear();
        c.ConfigureSinglePlayer(0);
        c.Defines.MarchProgressPerDay = .1f;
        for (int i = 0; i < 513; i++)
        {
            var army = new Army { Id = 100 + i, NationId = 0, Divisions = 1f, ProvinceId = 2, StateMapIndex = 2002,
                SupplyLevel = .1f, CutOff = true, LastReinforced = -1f };
            army.Route.Add(3);
            c.Armies.Add(army);
        }

        // One visitor starts at home and asks about entry into the same
        // host. Its marching permission must expire with the return decision.
        var entering = c.Armies[512];
        entering.ProvinceId = 1;
        entering.StateMapIndex = 2001;
        entering.Route[0] = 2;

        using var pass = MilitaryOperations.TickStages(c).GetEnumerator();
        if (!pass.MoveNext() || !pass.MoveNext() || c.Armies[254].CutOff || !c.Armies[255].CutOff)
            throw new Exception("Closed passage should provision the first 255 visitors before the next pause");
        new MilitaryAccessCommand { IssuerId = 1, TargetId = 0, Action = MilitaryAccessAction.Grant }.Apply(c);
        if (!pass.MoveNext() || !c.Armies[255].CutOff || c.Armies[255].MoveProgress <= 0f ||
            c.Armies[510].MoveProgress <= 0f || c.Armies[511].LastReinforced != -1f)
            throw new Exception("The next 256 visitors did not see the grant between batches");
        new MilitaryAccessCommand { IssuerId = 0, TargetId = 1, Action = MilitaryAccessAction.Renounce }.Apply(c);
        if (MilitaryAccess.CanEnter(c, 0, 501)) throw new Exception("The grant was not renounced");
        // Renunciation itself clears illegal routes and returns visitors.
        // Recreate stale positions/orders to exercise both cached questions
        // inside the resumed march, independently of that immediate cleanup.
        var visitor = c.Armies[511];
        visitor.ProvinceId = 2;
        visitor.StateMapIndex = 2002;
        visitor.CutOff = true;
        visitor.SupplyLevel = .1f;
        entering.Route.Clear();
        entering.Route.Add(2);
        entering.LastMoveResult = ArmyMoveResult.None;
        if (pass.MoveNext() || visitor.CutOff || visitor.MoveProgress != 0f)
            throw new Exception("The last visitor kept a revoked permission");
        if (entering.Route.Count != 0 || entering.LastMoveResult != ArmyMoveResult.RouteInterrupted)
            throw new Exception("The last march crossed a revoked border");
        Console.WriteLine("PASS march batches: grant and renunciation take effect at the original 255/511 boundaries");
    }
}
