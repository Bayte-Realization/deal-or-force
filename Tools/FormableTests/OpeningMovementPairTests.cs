// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static class OpeningMovementPairTests
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL late pairs " + detail);
        Console.WriteLine("PASS late pairs " + detail);
    }

    [TestSuite("--opening-movement-pairs-only", IncludeInDefaultRun = false,
        Description = "An opening treaty can name a movement defined by a package loaded after the scenario.")]
    public static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-pairs-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(path, "school");
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        var loader = new ModLoader();
        try
        {
            var groups = Path.Combine(root, "common", "movements");
            Directory.CreateDirectory(groups);
            File.WriteAllText(Path.Combine(root, "manifest.json"), """{"id":"school","name":"School","enabled":true}""");
            var actors = Path.Combine(groups, "00_school.json");
            File.WriteAllText(actors, """
                {"school_test":{"tag":"ZQM","name":"School","headquarters":"jp_01",
                    "homeland":["jp_01"],"peoples":["japanese"],"traits":["humanitarian","nonviolence"]}}
                """);
            loader.Discover([path], new ContentSelection());
            loader.ApplyPresentation();
            var original = ScenarioLibrary.Discover([], null).Single(s => s.Id == "2024");
            loader.ApplyCampaignData(ScenarioLibrary.Create(original, 293));
            var draft = ScenarioHistoryDraft.Open(original, root, "school_start", true);
            draft.AddLink("JPN", "ZQM", Kind.Pact);
            draft.AddLink("ZQM", "KOR", Kind.Access);
            draft.AddLink("GBR", "ZQM", Kind.Guarantee);
            draft.AddLink("AUS", "ZQM", Kind.Alliance);
            draft.Save();

            var entry = ScenarioLibrary.Discover([root], null).Single(s => s.Id == draft.Id);
            Check(ScenarioHistoryDraft.Open(entry, root, "unused", true).LinksFor("ZQM").Count() == 4,
                "all four records reopen in the editor");
            MovementCatalog.ResetCatalog();
            Check(MovementCatalog.Of("school_test") == null, "no movement from a previous campaign");
            var first = Start(loader, entry);
            var second = Start(loader, entry);
            Check(CampaignFingerprint.Of(first) == CampaignFingerprint.Of(second), "cold and warm starts match");

            var opening = new OpeningPartners(first);
            using var group = JsonDocument.Parse("""{"members":["KOR","JPN","ZZZ"]}""");
            Check(!opening.Defer("alliances", group.RootElement) && !opening.Defer("organizations", group.RootElement),
                "a missing historical member does not delay a group");
            File.WriteAllText(actors, "{}");
            MovementCatalog.ResetCatalog();
            var without = ScenarioLibrary.Create(entry, 293);
            loader.ApplyCampaignData(without);
            if (!ScenarioWorldCheck.AttachMap(without, out var reason)) throw new InvalidOperationException(reason);
            Check(without.NationByTag("ZQM") == null, "a treaty cannot invent a missing actor");
        }
        finally
        {
            loader.StopCode();
            MapCatalog.SetModRoots([]);
            Loc.ResetCatalog();
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            MovementCatalog.ResetCatalog();
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    private static Campaign Start(ModLoader loader, ScenarioEntry entry)
    {
        var world = ScenarioLibrary.Create(entry, 293);
        loader.ApplyCampaignData(world);
        Check(world.NationByTag("ZQM") == null, "the party waits for the map");
        if (!ScenarioWorldCheck.AttachMap(world, out var reason)) throw new InvalidOperationException(reason);
        var school = world.NationByTag("ZQM");
        var uk = world.NationByTag("GBR");
        DiplomaticRelation Pair(string tag) => CampaignDiplomacy.Peek(world, school.Id, world.NationByTag(tag).Id);
        Check(school?.Movement?.Id == "school_test" && Pair("JPN")?.NonAggressionPact == true &&
            Pair("AUS")?.Stance == DiplomaticStance.Allied, "the pact and bilateral alliance apply");
        var guarantee = Pair("GBR");
        Check(guarantee != null && (guarantee.A == uk.Id ? guarantee.GuaranteeByA : guarantee.GuaranteeByB) &&
            Pair("KOR")?.GrantsMilitaryAccess(school.Id) == true, "access and guarantee keep their issuing side");
        return world;
    }
}
