using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>A scenario's first-morning diplomacy, as the map editor writes it and as a new campaign opens with it.</summary>
static class ScenarioRelationsTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL scenario relations: " + label);
        Console.WriteLine("PASS scenario relations: " + label);
    }

    [TestSuite("--scenario-relations-only", Description = "Starting wars, alliances, truces, pacts, guarantees and subjects: edited in the draft, saved, applied.")]
    public static void Run()
    {
        var c = Campaign.CreateBootstrap(223); c.ScenarioId = "relations_fixture";
        var kor = c.NationByTag("KOR");
        var region = c.States.First(s => s.NationMapIndex == kor.MapIndex);
        c.AttachProvinceTopology(ProvinceTopology.Build(Enumerable.Repeat((ushort)region.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)kor.MapIndex, 512).ToArray(), 32, 16, _ => false));
        c.Armies.Clear();
        var draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(c, "relations_copy"), c.ProvinceMap.ProvinceCount, "relations_copy");

        Check(draft.StartingRelations().Count == 0 && !draft.Dirty, "a new draft opens at peace");
        draft.AddStartingRelation("war", "JPN", "KOR", "Strait War");
        draft.AddStartingRelation("alliance", "USA", "KOR", "");
        draft.AddStartingRelation("truce", "CHN", "IND", "90");
        draft.AddStartingRelation("pact", "RUS", "CHN");
        draft.AddStartingRelation("guarantee", "FRA", "BEL");
        draft.AddStartingRelation("subject", "RUS", "BLR", "puppet");
        var relations = draft.StartingRelations();
        Check(relations.Count == 6 && draft.Dirty, "six relations are added and the draft has changed");
        Check(relations.Any(r => r.Kind == "truce" && r.Detail == "90") && relations.Any(r => r.Kind == "subject" && r.B == "BLR" && r.Detail == "puppet"),
            "each keeps its details");
        try { draft.AddStartingRelation("pact", "CHN", "RUS"); Check(false, "a pact the other way round is a duplicate"); }
        catch (InvalidDataException) { Check(true, "a pact the other way round is a duplicate"); }
        try { draft.AddStartingRelation("war", "JPN", "XXX"); Check(false, "a tag the scenario lacks is refused"); }
        catch (InvalidDataException) { Check(true, "a tag the scenario lacks is refused"); }
        try { draft.AddStartingRelation("subject", "RUS", "KAZ", "no_such_kind"); Check(false, "an unknown dependency is refused"); }
        catch (InvalidDataException) { Check(true, "an unknown dependency is refused"); }

        draft.RemoveStartingRelation(draft.StartingRelations().First(r => r.Kind == "pact"));
        Check(draft.StartingRelations().Count == 5, "a relation is removed");
        draft.Undo();
        Check(draft.StartingRelations().Count == 6, "undo brings it back");
        draft.Redo();
        Check(draft.StartingRelations().Count == 5, "and redo removes it again");
        draft.Undo();

        var mod = Path.Combine(Path.GetTempPath(), "dof-relations-" + Guid.NewGuid().ToString("N"));
        try
        {
            var manifestPath = draft.Save(mod);
            Check(ScenarioManifestLoader.TryParseFile(manifestPath, out var manifest, out var errors), "the saved manifest reads: " + string.Join("; ", errors));
            Check(manifest.StartingWars.Count == 1 && manifest.StartingAlliances.Count == 1 && manifest.StartingTruces.Count == 1 &&
                  manifest.StartingDiplomacyJson.Contains("\"subjects\"") && manifest.StartingDiplomacyJson.Contains("\"guarantees\"") &&
                  manifest.StartingDiplomacyJson.Contains("\"pacts\""), "every kind is in the manifest");

            var world = Campaign.CreateBootstrap(224);
            var warnings = ScenarioRulesApplier.Apply(world, manifest);
            Nation N(string tag) => world.NationByTag(tag);
            Check(world.Wars.Any(w => w.Name == "Strait War" && w.AttackerId == N("JPN").Id && w.DefenderId == N("KOR").Id), "the war opens with its name and sides");
            Check(CampaignDiplomacy.Get(world, N("USA").Id, N("KOR").Id).Stance == DiplomaticStance.Allied, "the alliance holds");
            Check(CampaignDiplomacy.Get(world, N("CHN").Id, N("IND").Id).TruceUntil >= world.ElapsedDays + 90, "the truce runs its days");
            Check(CampaignDiplomacy.Get(world, N("RUS").Id, N("CHN").Id).NonAggressionPact, "the pact is signed");
            var guarantee = CampaignDiplomacy.Get(world, N("FRA").Id, N("BEL").Id);
            Check(N("FRA").Id == guarantee.A ? guarantee.GuaranteeByA : guarantee.GuaranteeByB, "the guarantee stands");
            Check(N("BLR").OverlordId == N("RUS").Id && N("BLR").SubjectType == "puppet", "the subject answers to its overlord");
            Check(warnings.Count == 0, "and nothing was refused: " + string.Join("; ", warnings));
        }
        finally { if (Directory.Exists(mod)) Directory.Delete(mod, true); }
    }
}
