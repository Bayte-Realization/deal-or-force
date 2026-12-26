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
        draft.SetNeutralStart(true);
        Check(draft.NeutralStart && draft.Dirty, "neutral start is an explicit scenario edit");
        draft.Undo();
        Check(!draft.NeutralStart && !draft.Dirty, "undo restores the previous diplomatic starting point");
        draft.Redo();
        Check(draft.NeutralStart, "redo reinstates the neutral start");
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
            Check(manifest.NeutralStart, "neutral start survives the manifest");
            var savedEntry = ScenarioLibrary.Discover(new[] { mod }, null).Single(x => x.Id == draft.Id);
            var reopened = ScenarioMapDraft.OpenForEditing(savedEntry, c.ProvinceMap.ProvinceCount, mod, "unused");
            Check(reopened.NeutralStart && reopened.StartingRelations().Count == 6, "editable exceptions survive reopening");
            Check(manifest.StartingWars.Count == 1 && manifest.StartingAlliances.Count == 1 && manifest.StartingTruces.Count == 1 &&
                  manifest.StartingDiplomacyJson.Contains("\"subjects\"") && manifest.StartingDiplomacyJson.Contains("\"guarantees\"") &&
                  manifest.StartingDiplomacyJson.Contains("\"pacts\""), "every kind is in the manifest");

            var world = Campaign.CreateBootstrap(224);
            var warnings = ScenarioRulesApplier.Apply(world, manifest);
            Check(world.Wars.Count == 1 && world.Nations.Count(n => n.IsSubject) == 1 &&
                world.Organizations.Count == 0, "only the author's explicit opening commitments survive");
            Nation N(string tag) => world.NationByTag(tag);
            Check(world.Wars.Any(w => w.Name == "Strait War" && w.AttackerId == N("JPN").Id && w.DefenderId == N("KOR").Id), "the war opens with its name and sides");
            Check(CampaignDiplomacy.Get(world, N("USA").Id, N("KOR").Id).Stance == DiplomaticStance.Allied, "the alliance holds");
            Check(CampaignDiplomacy.Get(world, N("CHN").Id, N("IND").Id).TruceUntil >= world.ElapsedDays + 90, "the truce runs its days");
            Check(CampaignDiplomacy.Get(world, N("RUS").Id, N("CHN").Id).NonAggressionPact, "the pact is signed");
            var guarantee = CampaignDiplomacy.Get(world, N("FRA").Id, N("BEL").Id);
            Check(N("FRA").Id == guarantee.A ? guarantee.GuaranteeByA : guarantee.GuaranteeByB, "the guarantee stands");
            Check(N("BLR").OverlordId == N("RUS").Id && N("BLR").SubjectType == "puppet", "the subject answers to its overlord");
            Check(warnings.Count == 0, "and nothing was refused: " + string.Join("; ", warnings));
            VerifyHistoryFiles(mod, manifestPath, savedEntry, reopened);
        }
        finally { if (Directory.Exists(mod)) Directory.Delete(mod, true); }
    }

    private static void VerifyHistoryFiles(string mod, string manifestPath, ScenarioEntry entry, ScenarioMapDraft draft)
    {
        var dir = Path.Combine(mod, "history");
        var pacts = Path.Combine(dir, "diplomacy", draft.Id, "00_pacts.json");
        var wars = Path.Combine(dir, "conflicts", draft.Id, "05_opening_wars.json");
        Check(File.Exists(pacts) && File.Exists(wars) && File.ReadAllText(wars).Contains("opening_wars") &&
            !File.ReadAllText(manifestPath).Contains("starting_wars"), "history lists have one editable source");
        var docs = draft.OpeningDocuments().ToDictionary(p => p.Key, p => p.Value);
        draft.ApplyOpeningDocuments(docs);
        Check(!draft.Dirty, "applying unchanged text keeps the draft clean");
        var warKey = docs.Keys.Single(k => k.Contains("conflicts"));
        var dealKey = docs.Keys.Single(k => k.Contains("diplomacy"));
        docs[dealKey] = docs[dealKey].Replace("BLR", "ZZZ_NOT_A_COUNTRY");
        docs[warKey] = "{\"opening_wars\":[]}";
        var rejected = false;
        try { draft.ApplyOpeningDocuments(docs); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && !draft.Dirty && draft.StartingRelations().Count == 6, "invalid edits apply neither tab");
        docs[dealKey] = draft.OpeningDocuments()[dealKey];
        draft.ApplyOpeningDocuments(docs);
        Check(draft.StartingRelations().Count == 5 && draft.Dirty, "history editor can remove a war");
        draft.Undo();
        Check(!draft.Dirty && draft.StartingRelations().Any(r => r.Kind == "war"), "one undo restores the previous history");
        var originalWorld = File.ReadAllText(entry.WorldFile);
        var edit = File.ReadAllText(wars).Replace("Strait War", "Changed on disk");
        File.WriteAllText(wars, edit);
        rejected = false;
        draft.SetNeutralStart(false);
        try { draft.Save(mod); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && draft.Dirty && File.ReadAllText(entry.WorldFile) == originalWorld &&
            File.ReadAllText(wars) == edit, "stale history cannot partially write a scenario");
        var updated = ScenarioMapDraft.OpenForEditing(entry, draft.ProvinceCount, mod, "unused");
        Check(updated.StartingRelations().Single(r => r.Kind == "war").Detail == "Changed on disk",
            "reopening reads manual changes from the history directory");
        updated.AddStartingRelation("pact", "FRA", "JPN");
        updated.Save(mod);
        Check(File.ReadAllText(wars) == edit && ScenarioManifestLoader.TryParseFile(manifestPath, out var saved, out _) &&
            saved.StartingWars.Single().Name == "Changed on disk", "the game sees the manual edit after another save");
        File.Delete(wars);
        Check(!ScenarioManifestLoader.TryParseFile(manifestPath, out var missing, out _) && missing is null,
            "missing history fails closed instead of silently losing wars");
    }
}
