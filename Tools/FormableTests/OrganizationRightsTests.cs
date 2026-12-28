// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class OrganizationRightsTests
{
    [TestSuite("--organization-rights-only", IncludeInDefaultRun = false,
        Description = "A reserved seat confers no customs preference, concession or power of initiative.")]
    internal static void Run()
    {
        var faults = new List<string>();
        void Check(bool ok, string detail)
        {
            if (!ok) faults.Add(detail);
            Console.WriteLine((ok ? "PASS " : "FAIL ") + detail);
        }
        foreach (var size in new[] { 1, 65 })
        {
            float outside = InsidePurchases(size, "outside");
            float active = InsidePurchases(size, "active");
            float former = InsidePurchases(size, "former");
            float exile = InsidePurchases(size, "exile");
            float restored = InsidePurchases(size, "restored");
            Check(active > outside && restored == active,
                $"restored seller receives the same preference, unions={size}, active={active}, outsider={outside}");
            Check(former == outside && exile == outside,
                $"inactive sellers compete on ordinary terms, unions={size}, former={former}, exile={exile}, outsider={outside}");
        }

        var c = World();
        var org = InternationalOrganizations.Seed(c, "Assembly", "cooperation", new[] { 0, 1, 2 });
        Check(OrganizationCrises.Open(c, org, c.Nations[2]), "a seated government may bargain");
        c.Fallen.Add(2);
        var pay = new OrganizationCommand { IssuerId = 0, Action = "concede", OrganizationId = org.Id };
        pay.Apply(c);
        Check(!pay.Changed && c.Nations[0].Treasury == 30f && c.Nations[2].Treasury == 30f &&
              CampaignDiplomacy.Peek(c, 0, 2) == null, "an old crisis cannot transfer money to a fallen government");
        c.Fallen.Remove(2);
        if (org.CrisisMemberId < 0) OrganizationCrises.Open(c, org, c.Nations[2]);
        pay.Apply(c);
        Check(pay.Changed && c.Nations[2].Treasury > 30f, "a lawful concession still reaches its recipient");

        var (seat, council) = Suspended();
        var cmd = new OrganizationCommand { IssuerId = 0, OrganizationId = council.Id,
            Action = "propose", Kind = "readmit", TargetId = 2 };
        cmd.Apply(seat);
        if (!cmd.Changed) throw new InvalidOperationException(InternationalOrganizations.Refusal(seat, cmd));
        new OrganizationCommand { IssuerId = 1, OrganizationId = council.Id,
            Action = "vote", MotionId = council.Motion.Id, Yes = true }.Apply(seat);
        seat.Nations[2].Movement = new MovementState { Landless = true, Exile = true };
        typeof(Campaign).GetProperty(nameof(seat.ElapsedHours))!.SetValue(seat, council.Motion.EndsDay * 24L);
        InternationalOrganizations.Tick(seat);
        Check(council.LastOutcome == "readmit_rejected" && !council.Members.Contains(2),
            "readmission checks the target again on decision day");
        if (faults.Count > 0) throw new InvalidOperationException("Bad organization rights: " + faults.Count);
    }

    private static Campaign World()
    {
        var c = new Campaign(280);
        for (int id = 0; id < 4; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = $"X{id}", Name = $"Country {id}",
                IsHuman = true, Population = 1_000_000, Gdp = 100f, Treasury = 30f });
        return c;
    }

    private static (Campaign, InternationalOrganization) Suspended()
    {
        var c = World();
        var council = InternationalOrganizations.Seed(c, "Council", "cooperation", new[] { 0, 1 });
        council.Suspended[2] = 0;
        return (c, council);
    }

    private static float InsidePurchases(int count, string status)
    {
        var c = World();
        for (int i = 0; i < count; i++)
            c.Organizations.Add(new InternationalOrganization { Id = i + 1, CharterId = "development",
                DoctrineId = c.Defines.CustomsUnionDoctrine, Members = new List<int> { 0, status == "outside" ? 3 : 2 } });
        for (int i = 0; i < 3; i++)
            c.Nations[i].Market[Commodity.Food] = new MarketQuote { Commodity = Commodity.Food, Price = 1f,
                Demand = i == 0 ? 10f : 0f, Production = i == 0 ? 0f : 20f };
        if (status is "former" or "restored") c.Fallen.Add(2);
        if (status == "restored") c.Fallen.Remove(2);
        if (status == "exile") c.Nations[2].Movement = new MovementState { Landless = true, Exile = true };
        TradeNetwork.Route(c);
        return c.TradeRoutes.Where(r => r.Commodity == Commodity.Food && r.BuyerId == 0 && r.SellerId == 2).Sum(r => r.Value);
    }
}
