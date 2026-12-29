using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

static partial class ScenarioRelationsTests
{
    private static void VerifyTransferredRelations(string source, ScenarioMapDraft original)
    {
        var temp = Directory.CreateTempSubdirectory("dof-relation-transfer-");
        try
        {
            var first = Transfer(source, Path.Combine(temp.FullName, "first"));
            var draft = OpenTransferred(first, original);
            var docs = draft.OpeningDocuments().ToDictionary(p => p.Key, p => p.Value);
            var path = docs.Keys.Single(k => k.Contains("diplomacy"));
            docs[path] = """
                {"alliances":[{"members":["usa","KOR"]}],"subjects":[],
                 "pacts":[["rus","CHN"]],"truces":[{"between":["chn","IND"],"days":61}],
                 "guarantees":[{"by":"FRA","to":["BEL","usa"]}]}
                """;
            draft.ApplyOpeningDocuments(docs);
            draft.Save(first);

            var second = Transfer(first, Path.Combine(temp.FullName, "second"));
            var returned = OpenTransferred(second, original);
            CheckTransferredPairs(returned);
            returned.AddStartingRelation("guarantee", "USA", "FRA");
            returned.RemoveStartingRelation(returned.StartingRelations().Single(r => r.Kind == "pact"));
            returned.Save(second);
            var result = OpenTransferred(second, original).StartingRelations();
            Check(result.Count(r => r.Kind == "guarantee") == 2 && result.All(r => r.Kind != "pact"),
                "an independent reverse guarantee and removal of the imported pact both survive saving");
        }
        finally { temp.Delete(true); }
    }

    private static string Transfer(string source, string profile)
    {
        var archive = ModPackageTools.Export(source, Path.Combine(profile, "exports"));
        return ModPackageTools.Import(archive, Path.Combine(profile, "mods"), replace: false).Folder;
    }

    private static ScenarioMapDraft OpenTransferred(string root, ScenarioMapDraft original)
    {
        var entry = ScenarioLibrary.Discover([root], null).Single(x => x.Id == original.Id);
        var draft = ScenarioMapDraft.OpenForEditing(entry, original.ProvinceCount, root, "unwanted_copy");
        Check(draft.HasSavedVersion && draft.Id == original.Id, "an imported snapshot opens in place in the new workspace");
        return draft;
    }

    private static void CheckTransferredPairs(ScenarioMapDraft draft)
    {
        void Refuse(Action edit, string label)
        {
            try { edit(); }
            catch (InvalidDataException) { Check(!draft.Dirty && !draft.CanUndo, label); return; }
            throw new InvalidOperationException("Accepted duplicate " + label);
        }

        Refuse(() => draft.AddStartingRelation("war", "KOR", "JPN"), "reverse war");
        Refuse(() => draft.AddStartingRelation("pact", "CHN", "RUS"), "mixed-case pact");
        Refuse(() => draft.AddStartingRelation("alliance", "KOR", "USA"), "mixed-case bilateral alliance");
        Refuse(() => draft.AddStartingRelation("truce", "IND", "CHN", "17"), "second truce");
        Refuse(() => draft.AddStartingRelation("guarantee", "FRA", "USA"), "one recipient in a group guarantee");

        var docs = draft.OpeningDocuments().ToDictionary(p => p.Key, p => p.Value);
        var path = docs.Keys.Single(k => k.Contains("conflicts"));
        docs[path] = """
            {"opening_wars":[{"attacker":"JPN","defender":"KOR"},{"attacker":"kor","defender":"jpn"}]}
            """;
        Refuse(() => draft.ApplyOpeningDocuments(docs), "reverse war in the text editor");
    }
}
