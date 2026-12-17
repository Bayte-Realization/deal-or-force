using System;
using DealOrForce.Simulation;

internal static class FoundBaseReloadTests
{
    [TestSuite("--found-base-reload-only", Order = 3297, IncludeInDefaultRun = false,
        Description = "An old rising token cannot rename a settled country during migration.")]
    public static void Run()
    {
        var world = new Campaign(20260830);
        world.AddNation(new Nation { Tag = "GBR", Name = "Britain", MapIndex = 1, Population = 100 });
        var former = new Nation
        {
            Tag = "G63", MapIndex = 2, Population = 100,
            Name = "rising:regional_revolutionary_front@au_nt@Northern Territory:GBR:British Empire",
            FoundNameKind = "region", FoundNameId = "au_nt", FoundNameForm = "republic",
            FoundNameBase = "Northern Territory", ReleasedFromId = 0
        };
        world.AddNation(former);
        world.States.Add(new ScenarioState
        {
            Id = "au_nt", MapIndex = 100, NationMapIndex = 2,
            Name = "Modern Atlas Label", Population = 100
        });
        var display = former.DisplayName;
        var map = former.MapName;
        var fp = CampaignFingerprint.Of(world);
        Check(NationNaming.MigrateLegacy(world) == 1, "repair internal token once");
        Check(!CountryNames.HasRisingRecipe(former.Name), "no internal token in the cleaned name");
        Check(former.FoundNameKind == "region" && former.FoundNameId == "au_nt" &&
              former.FoundNameBase == "Northern Territory", "original identity kept");
        Check(former.DisplayName == display && former.MapName == map, "UI and map labels stable");
        Check(CampaignFingerprint.Of(world) == fp, "no simulation drift from label repair");
        Check(NationNaming.MigrateLegacy(world) == 0, "second migration leaves it alone");

        former.FoundNameBase = "rising:transitional_council:GBR:British Empire";
        Check(NationNaming.MigrateLegacy(world) > 0 && !CountryNames.HasRisingRecipe(former.FoundNameBase),
            "an actual damaged founding base is still repaired");
        former.CustomName = "Owner's name";
        former.Name = "rising:regional_transitional_council:GBR:British Empire";
        Check(NationNaming.MigrateLegacy(world) == 0 && former.CustomName == "Owner's name",
            "custom names are never remapped");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Founding base: " + label);
        Console.WriteLine("PASS founding base: " + label);
    }
}
