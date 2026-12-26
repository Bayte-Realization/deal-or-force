using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FallenDoctrineTests
{
    [TestSuite("--fallen-doctrine-only", Order = 2703,
        Description = "A fallen government stops studying until it has land or a movement again.")]
    public static void Run()
    {
        Exercise("land");
        Exercise("exile");
        Exercise("underground");
    }

    private static void Exercise(string returnAs)
    {
        var c = new Campaign(713) { ScenarioId = "fallen_doctrine" };
        var senior = new Nation { Tag = "ONE", Name = "Senior", MapIndex = 51, Population = 900_000, Gdp = 20f };
        var local = new Nation { Tag = "TWO", Name = "Partner", MapIndex = 52, Population = 40_000, Gdp = 1f,
            ArmyExperience = 500f, AirExperience = 500f, NavalExperience = 500f, PoliticalPoints = 500f };
        c.AddNation(senior);
        c.AddNation(local);
        c.ConfigureSinglePlayer(senior.Id);
        var regions = new ushort[12];
        var owners = new ushort[12];
        foreach (var n in c.Nations)
        {
            regions[5 + n.Id] = (ushort)(n.Id + 1);
            owners[5 + n.Id] = (ushort)n.MapIndex;
            c.States.Add(new ScenarioState { Id = "reg" + n.Id, Name = n.Name, MapIndex = n.Id + 1,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population });
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, 4, 3, _ => false));
        var home = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .Single(p => c.ProvinceMap.ProvinceToNation[p] == local.MapIndex);
        var book = TacticalDoctrineCatalog.Find("fire");
        var first = book.Nodes.First(node => node.Requires.Count == 0);
        var staff = TacticalDoctrineCatalog.Find("staff");
        var order = staff.Nodes.First(node => node.Requires.Count == 0);
        string Refusal() => TacticalDoctrines.Refusal(c, local, staff.Id, order.Id, rush: true);
        Check(TacticalDoctrines.Study(c, local, book.Id, first.Id, rush: false) && Refusal() == "",
            "ordinary study and rush orders are available before integration");
        var track = TacticalDoctrines.TrackFor(local, book);
        var due = track.LearningDoneDay;
        Check(SubjectSystem.Subjugate(c, senior, local, "protectorate", out var why), "dependency formed " + why);
        local.SubjectIntegrationProgress = 1f;
        SubjectInteractions.ForceAnnexIntegrated(c, senior, local);
        Check(LongCampaign.FallenGovernment(c, local) && local.RetiredDay < 0 && !c.HasOwnedLand(local) &&
              Delegation.RunByAi(local, Delegation.Command), "fallen record still present on the AI roster");

        // A course is due AND it is this government's AI review day.
        var review = due + (7 - (due + local.Id) % 7) % 7;
        void Day(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        Day(review);
        var funds = (local.ArmyExperience, local.AirExperience, local.NavalExperience, local.PoliticalPoints);
        var rush = new StudyDoctrineCommand { IssuerId = local.Id, BranchId = staff.Id, NodeId = order.Id, Rush = true };
        var drop = new AbandonDoctrineCommand { IssuerId = local.Id, BranchId = book.Id };
        var cancel = new CancelDoctrineStudyCommand { IssuerId = local.Id, BranchId = book.Id };
        rush.Apply(c);
        drop.Apply(c);
        cancel.Apply(c);
        Check(rush.Refusal.Length > 0 && drop.Refusal.Length > 0 && cancel.Refusal.Length > 0,
            "orders left behind cannot buy, discard or cancel an article");
        TacticalDoctrines.Tick(c);
        int Articles() => c.Chronicle.Entries.Count(e => e.Kind == "doctrine_article" && e.ActorId == local.Id);
        Check(Articles() == 0 && !TacticalDoctrines.Known(local, first.Id) && track.LearningNode == first.Id &&
              track.LearningDoneDay == due &&
              funds == (local.ArmyExperience, local.AirExperience, local.NavalExperience, local.PoliticalPoints),
            "no article, spending or completion until a government returns");

        if (returnAs == "land")
        {
            // The old 'no land' index is warm. Give back the province and ask
            // about study first, before the weekly return or another land lookup.
            var state = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[home]);
            state.NationId = local.Tag;
            state.NationMapIndex = local.MapIndex;
            c.ProvinceMap.ProvinceToNation[home] = (ushort)local.MapIndex;
            c.SetProvinceController(home, (ushort)local.MapIndex);
            c.InvalidateStateIndex();
            Check(Refusal() == "" && local.Population == 0 && c.Fallen.Contains(local.Id),
                "restored ownership counts even before the roster catches up");
            Check(MovementFall.ReturnTheLanded(c) == 1 && local.Population > 0 && !c.Fallen.Contains(local.Id),
                "the ordinary return recognises restored territory");
        }
        else
        {
            local.Movement = new MovementState { Landless = true, Exile = true,
                Id = returnAs == "exile" ? "exile_two" : MovementCatalog.UndergroundPrefix + "two" };
            Check(MovementFall.GovernmentInExile(local.Movement) == (returnAs == "exile") && Refusal() == "",
                returnAs + " remains eligible for doctrine orders");
        }
        Day(review + 1);
        TacticalDoctrines.Tick(c);
        TacticalDoctrines.Tick(c);
        Check(Articles() == 1 && TacticalDoctrines.Known(local, first.Id) &&
              TacticalDoctrines.Study(c, local, staff.Id, order.Id, rush: true),
            returnAs + " resumes the paid course once and can start a new one");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("fallen doctrine: " + detail);
        Console.WriteLine("PASS fallen doctrine: " + detail);
    }
}
