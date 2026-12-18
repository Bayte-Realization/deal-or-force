using System;
using DealOrForce.Simulation;

internal static class MovementSupportScanTests
{
    [TestSuite("--movement-support-scan-only", Order = 3345, IncludeInDefaultRun = false,
        Description = "Weekly movement reach and owner assessments agree with independent region queries.")]
    public static void Run()
    {
        var c = LandArrangementTests.Fixture();
        var host = c.Nations[0];
        var movement = new MovementState { Id = "reach_test", HeadquartersStateMapIndex = -1,
            HeadquartersLatitude = -37.25f, HeadquartersLongitude = 179.5f };
        var nation = c.AddNation(new Nation { Tag = "AID", Name = "Mission", Movement = movement, MapIndex = 900 });
        var definition = new MovementDefinition();
        definition.Peoples.Add("tenantish");
        SocialMemory.Image(host, SocialMemory.NationKey(nation), create: true).Esteem = .375f;
        var homes = new MovementReach.HomelandScan();
        var checks = 0;

        void Compare()
        {
            var before = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            for (int direction = 0; direction < 2; direction++)
            {
                homes.Reset();
                var scan = new MovementReach.SupportScan(c, nation, definition, homes);
                for (int j = 0; j < c.States.Count * 2; j++)
                {
                    var i = j % c.States.Count;
                    var region = c.States[direction == 0 ? i : c.States.Count - 1 - i];
                    var owner = MovementRules.OwnerOf(c, region);
                    var own = j < c.States.Count ? 100L : 0L;
                    var expected = MovementReach.SupportCeiling(c, nation, region, definition, own, 5, owner);
                    var actual = scan.Review(region, own, owner, out var foreign, out var esteem);
                    if (actual != expected || (actual > 0 &&
                        (foreign != (owner is not null && owner != nation && !MovementRules.OwnState(owner, definition)) ||
                         esteem != SocialMemory.Esteem(c, owner, nation))))
                        throw new Exception($"Support scan differs at {region.Id} in pass {direction}, check {checks}");
                    checks++;
                }
            }
            if (rng != c.Random.State || before != CampaignFingerprint.Of(c))
                throw new Exception("Movement support lookup changed the world");
        }

        // A missing centre uses (0, 0). Check adjacent float thresholds on both sides.
        c.States.Add(new ScenarioState { Id = "absent", MapIndex = 62000, NationMapIndex = host.MapIndex });
        var boundary = MovementReach.Distance(movement.HeadquartersLatitude, movement.HeadquartersLongitude, 0, 0);
        foreach (var reach in new[] { MathF.BitDecrement(boundary), boundary, MathF.BitIncrement(boundary), 0f, 6000f })
        {
            definition.OutreachKm = reach;
            Compare();
        }
        definition = new MovementDefinition { OutreachKm = 0f };
        definition.Peoples.Add("tenantish");
        definition.Homeland.AddRange(new[] { "LAND_0", "land_0", "old", "gone", "a", "b", "c", "d" });
        definition.Traits.Add("humanitarian");
        Compare();
        movement.RecognisedBy.Add(host.Id);
        movement.InvitedBy.Add(c.Nations[1].Id);
        Compare();
        movement.DesignatedBy.Add(host.Id);
        Compare();
        movement.DesignatedBy.Clear();
        c.Wars.Add(new StrategicWar { AttackerId = host.Id, DefenderId = nation.Id });
        Compare();
        movement.HeadquartersStateMapIndex = c.States[1].MapIndex;
        Compare();
        definition.Traits.Clear();
        definition.Traits.Add("diaspora_lobby");
        definition.DiasporaReachKm = 20000f;
        movement.HeadquartersLatitude = 25f;
        Compare();
        Console.WriteLine($"PASS movement support scan ({checks} ordered comparisons)");
    }
}
