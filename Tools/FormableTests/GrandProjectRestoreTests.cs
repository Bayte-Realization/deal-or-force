using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class GrandProjectRestoreTests
{
    [TestSuite("--project-modifiers-restore-only", Order = 3300, IncludeInDefaultRun = false,
        Description = "Host and partner effects of completed projects on the first day after restore.")]
    public static void Run()
    {
        var c = new Campaign(20260830) { ScenarioId = "project_restore_fixture" };
        var host = c.AddNation(new Nation { Tag = "KEN", MapIndex = 17, Population = 1_000_000,
            Gdp = 100, Treasury = 10, Stability = .7f, OutputScale = 1f, CapitalStateMapIndex = 29 });
        var partner = c.AddNation(new Nation { Tag = "TZA", MapIndex = 19, Population = 1_000_000,
            Gdp = 100, Treasury = 10, Stability = .7f, OutputScale = 1f, CapitalStateMapIndex = 31 });
        foreach (var n in c.Nations)
        {
            var region = new ScenarioState { Id = "region_" + n.Tag, MapIndex = n.CapitalStateMapIndex,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population,
                Stability = .7f, StandardOfLiving = .55f, Radicalism = .1f };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = n.Population });
            c.States.Add(region);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 270);
        c.AttachProvinceTopology(ProvinceTopology.Build(new ushort[] { 29, 29, 31, 31 },
            new ushort[] { 17, 17, 19, 19 }, 4, 1, _ => false));
        c.ConfigureSinglePlayer(host.Id);
        SovereignFinance.NormalizeAccounts(c);
        var relationship = CampaignDiplomacy.Get(c, host.Id, partner.Id);
        relationship.Stance = DiplomaticStance.Allied;
        var project = new GrandProjectInstance
        {
            Id = 1, DefinitionId = "metropolitan_renewal_plan", HostNationId = host.Id, StateMapIndex = 29,
            Stage = 3, Status = GrandProjectStatus.Completed, StartedDay = 45, CompletedDay = 246,
            PartnerNationId = partner.Id, PartnerActive = true, PartnerJoinedDay = 47
        };
        c.GrandProjects.Add(project);
        c.NextGrandProjectId = 2;
        GrandProjects.RebuildAllModifiers(c);
        var expectedHost = Effects(host);
        var expectedPartner = Effects(partner);
        Check(expectedHost.ContainsKey("living_weekly") && expectedHost.ContainsKey("radicalism_weekly") &&
            expectedPartner.ContainsKey("stability_weekly"), "loaded project has real host and partner bonuses");

        var dir = Directory.CreateTempSubdirectory("dof-kenya-restore-");
        try
        {
            SaveSystem.Save(dir.FullName, "day270", c, "");
            var disk = SaveSystem.Load(dir.FullName, "day270", "");
            Check(disk.Success, "disk checkpoint opens " + disk.Warning);
            var back = disk.Campaign;
            Check(Same(Effects(back.NationById(host.Id)), expectedHost) &&
                Same(Effects(back.NationById(partner.Id)), expectedPartner),
                "saved region and alliance both exist when project modifiers are rebuilt");
            back.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            Check(Same(Effects(back.NationById(host.Id)), expectedHost) &&
                Same(Effects(back.NationById(partner.Id)), expectedPartner), "attaching the map preserves each bonus once");
            Check(FirstPayment(c) == FirstPayment(back), "day 271 pays exactly the same living, radicalism and stability changes");
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }

        Campaign Reload()
        {
            var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Check(result.Success, "snapshot opens " + result.Warning);
            return result.Campaign;
        }

        var network = Reload();
        Check(Same(Effects(network.NationById(host.Id)), expectedHost) &&
            Same(Effects(network.NationById(partner.Id)), expectedPartner), "network restore rebuilds both contributions");
        relationship.EmbargoByA = true;
        var embargo = Reload();
        Check(Same(Effects(embargo.NationById(host.Id)), expectedHost) &&
            Effects(embargo.NationById(partner.Id)).Count == 0, "an embargo prevents only the partner dividend");
        relationship.EmbargoByA = false;
        c.FeatureOverrides[GrandProjects.FeatureId] = false;
        var disabled = Reload();
        Check(Effects(disabled.NationById(host.Id)).Count == 0 && Effects(disabled.NationById(partner.Id)).Count == 0,
            "a disabled project system grants no bonuses on restore");
    }

    // The modifier phase precedes the daily grand-project repair pass.
    private static (float Living, float Radicalism, float HostStability, float PartnerStability) FirstPayment(Campaign c)
    {
        DomesticCrisesTests.Day(c, 271);
        NationalModifiers.Tick(c);
        var region = c.StateByMapIndex(29);
        return (region.StandardOfLiving, region.Radicalism, c.NationByTag("KEN").Stability, c.NationByTag("TZA").Stability);
    }

    private static Dictionary<string, float> Effects(Nation n)
    {
        var effects = new Dictionary<string, float>();
        GrandProjects.AddTo(effects, n);
        return effects;
    }

    private static bool Same(Dictionary<string, float> actual, Dictionary<string, float> expected) =>
        actual.Count == expected.Count && expected.All(pair => actual.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Project restore: " + label);
        Console.WriteLine("PASS project restore: " + label);
    }
}
