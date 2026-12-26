using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class SubjectAnnexationTests
{
    [TestSuite("--subject-annexation-only", Order = 2701,
        Description = "A dependency survives occupation and partial cession, but not the loss of its last province.")]
    public static void Run()
    {
        ExercisePeace(whole: false);
        ExercisePeace(whole: true);
        ExercisePeace(whole: true, annexSenior: true);
    }

    private static void ExercisePeace(bool whole, bool annexSenior = false)
    {
        // A junior ally between its sovereign and the opposing war leader. The sovereign's
        // real country id is zero, also the number used after clearing a dependency.
        var c = new Campaign(713) { ScenarioId = "subject_treaty_fixture" };
        c.Defines.SeparatePeaceEnabled = true;
        c.Defines.ForcePeaceOnTotalOccupationOrFullScore = true;
        var senior = new Nation { Id = 0, MapIndex = 901, Tag = "XSA", Name = "Senior", Population = 900_000, Gdp = 20f };
        var local = new Nation { Id = 1, MapIndex = 902, Tag = "XSB", Name = "Territory", Population = 400_000, Gdp = 5f };
        var rival = new Nation { Id = 2, MapIndex = 903, Tag = "XSC", Name = "Rival", Population = 800_000, Gdp = 16f };
        c.Nations.AddRange(new[] { senior, local, rival });
        var owners = whole ? new[] { rival, local, senior } : new[] { rival, local, local, senior };
        const int block = 6;
        int width = block * owners.Length;
        var regions = new ushort[width * block];
        var nations = new ushort[width * block];
        for (int col = 0; col < owners.Length; col++)
        {
            var owner = owners[col];
            c.States.Add(new ScenarioState
            {
                Id = $"strip_{col}", Name = $"District {col}", MapIndex = 8501 + col,
                NationId = owner.Tag, NationMapIndex = owner.MapIndex,
                Population = owner == local && !whole ? local.Population / 2 : owner.Population
            });
            for (int y = 0; y < block; y++)
            for (int x = col * block; x < (col + 1) * block; x++)
            {
                regions[y * width + x] = (ushort)(8501 + col);
                nations[y * width + x] = (ushort)owner.MapIndex;
            }
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, nations, width, block, _ => false));
        Check(SubjectSystem.Subjugate(c, senior, local, "dependent_territory", out var why), "dependency formed " + why);
        var war = new StrategicWar { Id = 91, Name = "Coalition war", StartedDay = -200, AttackerId = rival.Id, DefenderId = senior.Id };
        war.DefenderAllies.Add(local.Id);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        foreach (var member in new[] { senior, local })
            CampaignDiplomacy.Get(c, member.Id, rival.Id).Stance = DiplomaticStance.AtWar;

        var map = c.ProvinceMap;
        var residents = c.States.Sum(s => s.Population);
        var district = PeaceConference.ProvincesOfState(map, 8502);
        var ceded = c.StateByMapIndex(8502).Population;
        Check(SeparatePeace.Refusal(c, war, local.Id).Length > 0, "the territory follows its sovereign into war");
        void Occupy(int p)
        {
            war.OriginalController[p] = c.ProvinceController[p];
            c.SetProvinceController(p, (ushort)rival.MapIndex);
            c.ProvinceOccupation[p] = 1f;
        }
        for (int p = 1; p <= map.ProvinceCount; p++)
            if (map.ProvinceToNation[p] == local.MapIndex) Occupy(p);
        SubjectSystem.Tick(c);
        Check(local.AnswersTo(senior.Id) && c.HasOwnedLand(local) &&
              PeaceNegotiation.IsTotallyOccupiedInWar(c, war, local), "even total occupation preserves the dependency");

        if (annexSenior)
        {
            var full = new PeaceDemand { WarId = war.Id, ProposerId = rival.Id };
            war.WarScore = 100f;
            for (int p = 1; p <= map.ProvinceCount; p++)
            {
                if (map.ProvinceToNation[p] == rival.MapIndex) continue;
                if (map.ProvinceToNation[p] == senior.MapIndex) Occupy(p);
                full.Provinces.Add(p);
            }
            Check(PeaceConference.Resolve(c, war, full) && !c.HasOwnedLand(senior) &&
                  !c.HasOwnedLand(local) && !local.IsSubject, "one treaty annexes both allies");
            Check(!OpinionSystem.Has(CampaignDiplomacy.Peek(c, local.Id, senior.Id), "let_us_go"),
                "losing both allies in the same treaty grants no gratitude for a voluntary release");
            return;
        }

        var consent = SubjectInteractions.IntegrationConsentKey(senior.Id);
        local.DecisionAvailableDay[consent] = int.MaxValue;
        var deal = new PeaceDemand { WarId = war.Id, ProposerId = rival.Id, SeparateMemberId = local.Id };
        foreach (var p in district) deal.Provinces.Add(p);
        Check(SeparatePeace.SignWritten(c, war, deal), "the occupied member signs a separate peace " + war.LastNegotiation);
        Check(!war.Ended && war.Involves(senior.Id) && !war.Involves(local.Id) &&
              district.All(p => map.ProvinceToNation[p] == rival.MapIndex) &&
              c.StatesOf(rival).Sum(s => s.Population) == 800_000 + ceded && c.States.Sum(s => s.Population) == residents,
              "only the territory leaves the war and its people move with the ceded district");
        if (!whole)
        {
            Check(c.HasOwnedLand(local) && local.AnswersTo(senior.Id) && local.DecisionAvailableDay.ContainsKey(consent),
                "a remaining district keeps the same dependency and consent");
            local.Population = 0;
            SubjectSystem.Tick(c);
            Check(local.AnswersTo(senior.Id) && local.Population == 0,
                "a broken census alone stays visible and cannot dissolve a territorial dependency");
            SubjectSystem.Release(c, local);
            Check(OpinionSystem.Has(CampaignDiplomacy.Peek(c, local.Id, senior.Id), "let_us_go"),
                "a genuine voluntary release still has its ordinary diplomatic effect");
            return;
        }
        Check(!c.HasOwnedLand(local) && !local.IsSubject && !local.DecisionAvailableDay.ContainsKey(consent),
            "losing the final province ends the obligation and its consent at signature");
        var relation = CampaignDiplomacy.Peek(c, local.Id, senior.Id);
        Check(!OpinionSystem.Has(relation, "let_us_go") && !OpinionSystem.Has(relation, "broke_away_from_us"),
            "foreign annexation counts as neither voluntary release nor revolt");

        // A pre-fix save may already have turned the former government into a movement.
        local.SubjectType = "puppet";
        local.OverlordId = senior.Id;
        local.SubjectConspiring = local.SubjectIntegrating = true;
        local.SubjectIntegrationProgress = .5f;
        local.SubjectForeignBackers.Add(rival.Id);
        local.WeeklyTaxIncome = 10f;
        local.Population = 0;
        local.Movement = new MovementState { Landless = true, Exile = true };
        c.Fallen.Add(local.Id);
        var receiverCash = senior.Treasury;
        SubjectSystem.Tick(c);
        Check(!local.IsSubject && !local.SubjectIntegrating && local.SubjectIntegrationProgress == 0f &&
              !local.SubjectConspiring && local.SubjectForeignBackers.Count == 0 && senior.Treasury == receiverCash &&
              local.Landless && local.Population == 0 && c.States.Sum(s => s.Population) == residents &&
              !c.Chronicle.Entries.Any(e => e.ActorId == local.Id && e.Kind == "subject_broke_free"),
              "a legacy movement loses stale demands before tribute or rebellion and keeps its exile");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Subject annexation: " + label);
        Console.WriteLine("PASS subject annexation " + label);
    }
}
