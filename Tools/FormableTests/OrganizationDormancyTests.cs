// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class OrganizationDormancyTests
{
    [TestSuite("--organization-dormancy-only", IncludeInDefaultRun = false,
        Description = "A council with no eligible members keeps its accounts and can resume business.")]
    internal static void Run()
    {
        var faults = new List<string>();
        void Check(bool ok, string detail)
        {
            if (!ok) faults.Add(detail);
            Console.WriteLine((ok ? "PASS " : "FAIL ") + detail);
        }
        var c = new Campaign(276);
        for (int id = 0; id < 3; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = $"X{id}", Name = $"Country {id}",
                IsHuman = true, Population = 1_000_000, Gdp = 1000f, Treasury = 30f });
        var org = InternationalOrganizations.Seed(c, "Forum", "cooperation", new[] { 0, 1 });
        org.Budget = 10f;
        org.Cohesion = .50f;
        var former = c.Nations[0];
        former.Movement = new MovementState { Landless = true, Exile = true };
        c.Fallen.Add(1);
        org.Invitations.Add(2);
        var loan = new OrganizationLoan { MotionId = 1, BorrowerId = 2, IssuedDay = 0,
            Principal = 26f, Total = 26f, Remaining = 26f, NextReviewDay = 7 };
        org.Loans = new() { loan };

        Check(InternationalOrganizations.Leader(c, org) == null &&
              InternationalOrganizations.Challenger(c, org) == null &&
              InternationalOrganizations.Influence(c, org, former) == 0f,
            "a movement and a fallen state do not lead a council");
        SetDay(c, 7);
        InternationalOrganizations.Tick(c);
        Check(org.Cohesion == .50f, $"no dues bonus without a contributor, cohesion={org.Cohesion}");
        Check(loan.Remaining < 26f && loan.NextReviewDay == 14 && org.Budget > 10f &&
              c.Nations[2].Treasury < 30f, "a former member still repays its loan");
        float before = org.Cohesion;
        int review = 371 - org.Id * 3;
        SetDay(c, review);
        OrganizationDynamics.Tick(c);
        Check(org.Cohesion == before && !org.Dissolved && org.Members.Count == 2 &&
              org.Invitations.Contains(2) && !former.OrganizationBelongingAtStart.ContainsKey(org.Id),
            $"no political review while dormant, cohesion={org.Cohesion}");

        var join = new OrganizationCommand { IssuerId = 2, Action = "join", OrganizationId = org.Id };
        join.Apply(c);
        Check(join.Changed && InternationalOrganizations.Leader(c, org)?.Id == 2 &&
              InternationalOrganizations.Challenger(c, org) == null,
            "an approved invitation survives and only the eligible country leads");
        former.Movement = null;
        Check(InternationalOrganizations.Leader(c, org)?.Id == 0 &&
              InternationalOrganizations.Challenger(c, org)?.Id == 2,
            "a restored country regains influence without a fresh application");
        SetDay(c, 371);
        InternationalOrganizations.Tick(c);
        Check(org.Cohesion > before && former.Treasury < 30f && c.Nations[1].Treasury == 30f,
            "dues and cohesion resume for current members only");

        c.Nations[1].IsHuman = false;
        c.Nations[2].IsHuman = false;
        SetDay(c, 388);
        InternationalOrganizations.Tick(c);
        Check(org.Motion?.ProposerId == 2, "a fallen candidate does not block the next eligible speaker");

        org.Members.Clear();
        org.Members.Add(1);
        Check(InternationalOrganizations.Leader(c, org) == null, "an inactive single seat cannot lead either");
        var map = new Campaign(277);
        for (int id = 0; id < 2; id++)
        {
            var n = new Nation { Id = id, Tag = $"Y{id}", Name = $"Country {id}", MapIndex = 701 + id,
                Population = 1_000_000, Gdp = 100f, Treasury = 30f };
            map.Nations.Add(n);
            map.States.Add(new ScenarioState { Id = $"zone{id}", MapIndex = 4001 + id,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population });
        }
        map.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Range(0, 8).Select(i => (ushort)(4001 + i / 4)).ToArray(),
            Enumerable.Range(0, 8).Select(i => (ushort)(701 + i / 4)).ToArray(), 8, 1, _ => false));
        var pair = InternationalOrganizations.Seed(map, "Pair", "cooperation", new[] { 0, 1 });
        var country = map.Nations[0];
        var land = Enumerable.Range(1, map.ProvinceMap.ProvinceCount)
            .Where(p => map.ProvinceMap.ProvinceToNation[p] == country.MapIndex).ToArray();
        StatePartition.Annex(map, land, map.Nations[1], asConquest: false);
        Check(land.Length > 0 && !map.HasOwnedLand(country) &&
              InternationalOrganizations.Leader(map, pair)?.Id == 1, "loss of the last province takes away leadership");
        map.Fallen.Remove(0);
        StatePartition.Annex(map, land, country, asConquest: false);
        Check(map.HasOwnedLand(country) && InternationalOrganizations.Eligible(map, country) &&
              pair.Members.Contains(0) && InternationalOrganizations.Influence(map, pair, country) > 0f,
            "return of the province restores the existing seat");
        if (faults.Count > 0) throw new InvalidOperationException("Bad organization dormancy: " + faults.Count);
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(c.ElapsedHours))!.SetValue(c, day * 24L);
}
