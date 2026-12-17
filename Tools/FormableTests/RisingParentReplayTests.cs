using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class RisingParentReplayTests
{
    private const string Front = "rising:regional_revolutionary_front@fr_30@Gard:FRA:France";

    [TestSuite("--rising-parent-replay-only", Order = 3298, IncludeInDefaultRun = false,
        Description = "A loaded regional front keeps its original parent and the same settlement as uninterrupted play.")]
    public static void Run()
    {
        var live = Fixture();
        var front = live.NationByTag("F15");
        var loaded = Reload(live);
        var back = loaded.NationByTag("F15");
        Check(front.DisplayName == back.DisplayName && front.MapName == back.MapName &&
            !CountryNames.HasRisingRecipe(back.DisplayName) && !CountryNames.HasRisingRecipe(back.MapName),
            "map and UI use the public identity");
        Check(back.Name == Front && CountryNames.RisingParent(back).Tag == "FRA" &&
            back.SecededFromId == loaded.NationByTag("F03").Id,
            "the original FRA claim and the immediate F03 predecessor remain distinct");
        Check(NationNaming.MigrateLegacy(loaded) == 0, "repeated migration leaves this front alone");

        Settle(live);
        Settle(loaded);
        Check(front.FormedNationId == "restore_fra" && back.FormedNationId == front.FormedNationId &&
            back.FoundNameKind == "tag" && back.FoundNameId == "FRA" && back.SecededFromId == -1 &&
            back.CustomName == front.CustomName && back.CapitalProvinceId == front.CapitalProvinceId &&
            back.NameSettledDay == 7507 && back.PoliticsChangedDay == 7507,
            "both winning fronts assume the same identity and seat");

        var former = Fixture();
        var settled = former.NationByTag("F15");
        settled.SecededFromId = -1;
        Check(NationNaming.MigrateLegacy(former) > 0 && !CountryNames.HasRisingRecipe(settled.Name),
            "a former front without a live secession link is still cleaned");
        var corrupt = Fixture();
        var damaged = corrupt.NationByTag("F15");
        damaged.FoundNameBase = Front;
        Check(NationNaming.MigrateLegacy(corrupt) > 0 && !CountryNames.HasRisingRecipe(damaged.FoundNameBase),
            "a leaked public name is still repaired");
    }

    private static Campaign Fixture()
    {
        var c = new Campaign(20260830, new Defines()) { ScenarioId = "rising_parent_fixture" };
        var original = c.AddNation(new Nation { Tag = "FRA", Name = "France", MapIndex = 501, Color = "#224488" });
        var claimant = c.AddNation(new Nation { Tag = "F03", Name = "Military Command of France",
            MapIndex = 502, Population = 500_000, Gdp = 10, Color = "#994466" });
        var front = c.AddNation(new Nation { Tag = "F15", MapIndex = 503, Population = 500_000,
            Gdp = 10, Color = "#556699", Government = "parliamentary_republic", Ideology = "liberalism" });
        var other = c.AddNation(new Nation { Tag = "F02", Name = "Opponent", MapIndex = 504 });
        foreach (var (index, id, label, owner) in new[] {
            (3001, "fr_34", "Herault", claimant), (3002, "fr_30", "Gard", front) })
        {
            var state = new ScenarioState { Id = id, Name = label, MapIndex = index, NationId = owner.Tag,
                NationMapIndex = owner.MapIndex, Population = 500_000 };
            state.PopulationGroups.Add(new PopulationGroup { Culture = "french", Size = state.Population });
            c.States.Add(state);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 7305);
        var cells = Enumerable.Range(0, 128).Select(i => (ushort)(i % 16 < 8 ? 3001 : 3002)).ToArray();
        var owners = cells.Select(cell => (ushort)(cell == 3001 ? claimant.MapIndex : front.MapIndex)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 16, 8, _ => false));
        c.ConfigureSinglePlayer(claimant.Id);
        c.Homelands[original.Id] = new() { 3002 };
        c.Homelands[front.Id] = new() { 3002 };
        front.Name = Front;
        front.FoundNameKind = "region";
        front.FoundNameId = "fr_30";
        front.FoundNameForm = "republic";
        front.FoundNameBase = "Gard";
        front.FoundedInRevolt = "discontent";
        front.SecededFromId = front.RevoltParentId = front.ReleasedFromId = claimant.Id;
        c.Wars.Add(new StrategicWar { Id = 364, StartedDay = 7257, AttackerId = other.Id, DefenderId = front.Id });
        return c;
    }

    private static Campaign Reload(Campaign c)
    {
        // The disk loader performs name migration. A network-only round trip would miss the bug.
        var folder = Directory.CreateTempSubdirectory("dof-rising-parent-");
        var path = Path.Combine(folder.FullName, "front" + SaveSystem.Extension);
        try
        {
            using (var file = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
                SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
            var save = SaveSystem.Load(folder.FullName, "front", "");
            Check(save.Success, "disk load " + save.Warning);
            save.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            return save.Campaign;
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void Settle(Campaign c)
    {
        DomesticCrisesTests.Day(c, 7507);
        Check(!c.HasOwnedLand(c.NationByTag("FRA")) && c.HasOwnedLand(c.NationByTag("F03")),
            "the original state is gone but the immediate predecessor still holds ground");
        var war = c.Wars.Single(w => w.Id == 364);
        war.Ended = true;
        war.EndedDay = c.ElapsedDays;
        war.WinnerId = c.NationByTag("F15").Id;
        Factions.SettleCivilWarSurvivors(c, war);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Rising parent replay: " + label);
        Console.WriteLine("PASS rising parent replay: " + label);
    }
}
