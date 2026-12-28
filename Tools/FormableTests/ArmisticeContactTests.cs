// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class ArmisticeContactTests
{
    [TestSuite("--armistice-contact-only", IncludeInDefaultRun = false,
        Description = "A distant armistice does not immediately start another fight")]
    internal static void Run()
    {
        bool previous = NativeKernelsLoader.EnableEscalationReview;
        try
        {
            foreach (bool native in new[] { false, true })
            {
                NativeKernelsLoader.EnableEscalationReview = native;
                Check();
            }
        }
        finally { NativeKernelsLoader.EnableEscalationReview = previous; }
        Console.WriteLine("PASS distant armistice, local forces and continuing hostilities");
    }

    private static void Check()
    {
        const int nations = 40, width = nations * 4;
        var c = new Campaign(360);
        for (int id = 0; id < nations; id++)
        {
            c.AddNation(new Nation { Tag = $"A{id}", Name = $"Country {id}", Population = 1000000,
                MapIndex = 51 + id, Gdp = 100, ManpowerReserve = 10000, Ideology = "liberalism" });
            c.States.Add(new ScenarioState { Id = $"armistice_{id}", MapIndex = 3201 + id,
                NationId = $"A{id}", NationMapIndex = 51 + id, Population = 1000000 });
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Range(0, width * 2).Select(i => (ushort)(3201 + i % width / 4)).ToArray(),
            Enumerable.Range(0, width * 2).Select(i => (ushort)(51 + i % width / 4)).ToArray(), width, 2, _ => false));
        c.Fleets.Clear();
        foreach (int id in new[] { 0, 2 })
            c.Fleets.Add(new Fleet { Id = id + 1, NationId = id, Hulls = 2, Latitude = 10f, Longitude = 15f });

        c.Defines.EscalationReviewDays = 7;
        c.Defines.TensionRiseRate = c.Defines.TensionFallRate = 0f;
        c.Defines.TensionCrisisAt = 50f;
        c.Defines.TensionClashesAt = 70f;
        c.Defines.TensionHysteresis = 6f;
        c.Defines.QuarrelStep = false;
        c.Defines.IncidentChance = 0f;
        c.Defines.BorderWarChancePerWeek = 0f;
        c.Defines.ClashLossesPerWeek = 10f;
        void Day(int d) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, d * 24L);
        DiplomaticRelation Pair(int id) => CampaignDiplomacy.Get(c, 0, id);
        Day(2);
        for (int id = 1; id < nations; id++)
        {
            var row = Pair(id);
            row.TensionStage = (int)TensionStage.War;
            row.Tension = 100f;
            row.TruceUntil = id == 5 ? 2 : 200;
            row.Stance = DiplomaticStance.Truce;
        }
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 4 });
        c.MarkWarsChanged();
        Escalation.Tick(c);
        if (Pair(3).ClashLosses > 0 || Pair(3).Tension != c.Defines.TensionCrisisAt ||
            Escalation.StageOf(Pair(3)) != TensionStage.Crisis)
            throw new Exception("Distant truce inherited wartime shooting.");
        if (Pair(1).ClashLosses <= 0 || Pair(2).ClashLosses <= 0 || Pair(5).ClashLosses <= 0 ||
            Escalation.StageOf(Pair(4)) != TensionStage.War || Pair(4).Tension != 100f)
            throw new Exception("The armistice erased a border, fleet contact, elapsed truce or active war.");
        Pair(3).Tension = 69f;
        Pair(3).TensionStage = (int)TensionStage.Clashes;
        Day(9);
        Escalation.Tick(c);
        if (Pair(3).ClashLosses <= 0)
            throw new Exception("A later clash was suppressed during the same truce.");
    }
}
