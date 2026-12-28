// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioBorderTests
{
    private const string PatronBookmark = "workshop_partners";
    private const string PatronNote = "\"author\":{\"note\":[null,1.2300e+4,\"берег\"]}, // private field\n";

    [TestSuite("--scenario-patrons-only", IncludeInDefaultRun = false,
        Description = "Two-sided faction patronage, founding terms and existing agreements in an exported native scenario.")]
    public static void CheckPatrons() => WithTables(path =>
    {
        try
        {
            PreparePatronPackage(path);
            ReadPatronPackage(path, revised: false);
            ReadPatronPackage(path, revised: true);
        }
        finally
        {
            Loc.ResetCatalog();
            MapCatalog.SetModRoots([]);
        }
    });

    internal static void PreparePatronPackage(string path)
    {
        var studio = ModStudioScaffolder.Scaffold(new(Path.Combine(path, "source"), "patron_studio",
            "Civic history", "Studio", ModScaffoldKind.Scenario));
        var draft = Draft.Open(ScenarioLibrary.Find("2024"), studio.ModRoot, PatronBookmark, nativeCopy: true);
        draft.SetCaptions(new("New neighbours", "Review the opening agreements."),
            new("Новые соседи", "Проверьте начальные договоры."));
        var party = draft.ParentTie("HTS", "SYR");
        var raw = draft.Text(party.Path);
        var row = ScenarioJsonFields.RowText(raw, "factions", party.Index).Row;
        var marked = ScenarioJsonFields.ReplaceItem(raw, "factions", party.Index, row.Insert(1, PatronNote));
        draft.SetText(party.Path, marked);
        ProtectPatrons(draft, party.Path);
        var untouched = new[] { "HTS", "SIG", "SDF" }.ToDictionary(tag => tag, tag => OtherFields(draft, tag));

        // A pact created in peace may not silently survive a later declaration of war.
        SetStance(draft, "HTS", "peace");
        draft.AddLink("HTS", "SYR", Kind.Pact);
        var prior = draft.Text(party.Path);
        string error = "";
        try { SetStance(draft, "HTS", "war"); }
        catch (InvalidDataException ex) { error = ex.Message; }
        Check(error.Contains("HTS") && error.Contains("SYR") && draft.Text(party.Path) == prior,
            "a rejected war names both parties and changes nothing");
        draft.RemoveLink("SYR", "HTS", Kind.Pact);
        SetStance(draft, "HTS", "war");
        Reject(() => draft.AddLink("SYR", "HTS", Kind.Pact), "the reverse order is also protected");

        SetStance(draft, "SIG", "peace");
        SetStance(draft, "HTS", "truce", 143);
        SetStance(draft, "SDF", "war");
        SeparateWarSupport(draft);
        var before = draft.ParentTie("SYR", "HTS").Row.DeepClone().AsObject();
        var contacts = draft.PatronBetween("ISL", "HTS");
        Check(!contacts.Active && contacts == draft.PatronBetween("hts", "isl"), "same patron in either order");
        draft.SetPatron(contacts, true);
        Check(draft.PatronsFor("ISL").Any(p => p.Partner("ISL") == "HTS") &&
            draft.PatronsFor("HTS").Any(p => p.Partner("HTS") == "ISL"), "both lists include the new relationship");
        Reject(() => draft.SetPatron(contacts, false), "a stale selection cannot remove newly written terms");
        var after = draft.ParentTie("HTS", "SYR").Row;
        before["patrons"] ??= new JsonArray();
        before["patrons"].AsArray().Add("ISL");
        Check(JsonNode.DeepEquals(before, after) && draft.Text(party.Path).Contains(PatronNote),
            "all other fields, original order, comments and unknown values survive");
        Check(untouched.All(pair => JsonNode.DeepEquals(pair.Value, OtherFields(draft, pair.Key))),
            "all unrelated fields of all three opening factions remain identical");
        var guarantee = draft.Links("JPN", "USA").Single(l => l.Kind == Kind.Guarantee);
        draft.RemoveMember(guarantee, "JPN");
        draft.AddLink("KOR", "JPN", Kind.Pact);
        draft.Save();

        var archive = ModPackageTools.Export(studio.ModRoot, Path.Combine(path, "exports"));
        using var stream = File.OpenRead(archive);
        var mod = ModPackageTools.Import(stream, Path.Combine(path, "mods"), false, Path.Combine(path, "profile.json"));
        Check(mod.Selected && !mod.Replaced && draft.Paths.All(file => draft.Text(file) ==
            File.ReadAllText(Path.Combine(mod.Folder, file))), "imported history matches the author's copy");
    }

    private static JsonObject OtherFields(Draft draft, string tag)
    {
        var copy = draft.ParentTie(tag, "SYR").Row.DeepClone().AsObject();
        foreach (var key in new[] { "relation", "truce_days", "patrons" }) copy.Remove(key);
        return copy;
    }

    private static void SeparateWarSupport(Draft draft)
    {
        Draft.Link Supply() => draft.Links("USA", "SDF").FirstOrDefault(link => link.Kind == Kind.Sponsor &&
            link.Row["sponsor"]?.ToString() == "USA" && link.Row["war"].AsArray().Any(tag => tag.ToString() == "SYR"));
        if (Supply() is null)
            draft.WriteLink("USA", "SDF", Kind.Sponsor, """{"sponsor":"USA","client":"SDF","war":["SYR","SDF"],"level":1}""");
        var prior = Supply().Row.DeepClone();
        var contact = draft.PatronBetween("SDF", "USA");
        if (!contact.Active) draft.SetPatron(contact, true);
        draft.SetPatron(draft.PatronBetween("USA", "SDF"), false);
        Check(!draft.PatronBetween("SDF", "USA").Active && JsonNode.DeepEquals(Supply().Row, prior),
            "removing a patron leaves that country's war support unchanged");
    }

    private static void ProtectPatrons(Draft draft, string path)
    {
        var text = draft.Text(path);
        var pair = draft.PatronBetween("HTS", "ISL");
        draft.NeutralStart = true;
        Reject(() => draft.SetPatron(pair, true), "a neutral opening cannot change patronage");
        draft.NeutralStart = false;
        Reject(() => draft.SetPatron(draft.PatronBetween("JPN", "ISL"), true), "two countries need a different relationship");
        Reject(() => draft.SetPatron(draft.PatronBetween("HTS", "SDF"), true), "two factions need a different relationship");
        Reject(() => SetStance(draft, "HTS", "truce", 0), "invalid duration is rejected");
        Check(draft.Text(path) == text, "rejected patronage and truce changes leave the source untouched");

        var row = ScenarioJsonFields.RowText(text, "factions", pair.Faction.Index).Row;
        foreach (var ambiguous in new JsonArray[] { new("IsL", "ISL"), new("ISL", new JsonObject()) })
        {
            var broken = ScenarioJsonFields.Set(row, new() { ["patrons"] = ambiguous });
            var data = ScenarioJsonFields.ReplaceItem(text, "factions", pair.Faction.Index, broken);
            draft.SetText(path, data);
            Reject(() => draft.SetPatron(draft.PatronBetween("ISL", "HTS"), false), "ambiguous patron lists need repair");
            Check(draft.Text(path) == data, "an ambiguous list is never rewritten");
        }
        var replacement = pair.Faction.Row.DeepClone().AsObject();
        replacement.Remove("patrons");
        draft.SetText(path, ScenarioJsonFields.Append(text, "factions", [replacement]));
        Reject(() => draft.SetPatron(pair, true), "a newer effective faction invalidates the old selection");
        draft.SetPatron(draft.PatronBetween("HTS", "ISL"), true);
        Check(draft.PatronBetween("HTS", "ISL").Active &&
            ScenarioJsonFields.RowText(draft.Text(path), "factions", pair.Faction.Index).Row == row,
            "only the active definition changes when an author overrides a faction in place");
        draft.SetText(path, text);
    }

    private static void SetStance(Draft draft, string tag, string status, int? duration = null)
    {
        var party = draft.ParentTie(tag, "SYR");
        var book = draft.FactionRecords(party.Path);
        var source = book.Read(book.Tables.Single(), party.Index);
        var row = ScenarioJsonFields.Object(source.Json);
        row["relation"] = status;
        if (duration is { } days) row["truce_days"] = days;
        book.Update(source, row.ToJsonString());
    }

    internal static void ReadPatronPackage(string path, bool revised)
    {
        var loader = new ModLoader();
        try
        {
            loader.Discover([Path.Combine(path, "mods")], ContentSelection.Load(Path.Combine(path, "profile.json")));
            loader.ApplyPresentation();
            var root = loader.Packages.Single().PhysicalRoot;
            var entry = Find(root, PatronBookmark);
            var draft = Draft.Open(entry, root, "ignored", nativeCopy: true);
            var world = ScenarioLibrary.Create(entry, 335);
            loader.ApplyCampaignData(world);
            if (!ScenarioWorldCheck.AttachMap(world, out var reason)) throw new InvalidOperationException(reason);
            Check(loader.ErrorCount == 0 && !draft.Dirty && draft.HasSavedVersion, "author package reopens without errors");
            var faction = draft.ParentTie("SYR", "HTS");
            Check(draft.Text(faction.Path).Contains(PatronNote) && faction.TruceDays == 143 &&
                draft.PatronBetween("HTS", "ISL").Active == !revised, "form retains the exact duration, private fields and patrons");
            var client = world.NationByTag("HTS");
            DiplomaticRelation Pair(string a, string b) =>
                CampaignDiplomacy.Peek(world, world.NationByTag(a).Id, world.NationByTag(b).Id);
            Check(Factions.Of(client).Patrons.Contains("ISL") == !revised &&
                (Pair("ISL", "HTS")?.Reasons.Any(r => r.Id == "armed_us") == true) == !revised &&
                (Pair("ISL", "SYR")?.Reasons.Any(r => r.Id == "armed_our_enemy") == true) == !revised &&
                !world.Sponsorships.Any(s => s.ClientId == client.Id && s.SponsorId == world.NationByTag("ISL").Id),
                "patronage reaches both sides without creating a war sponsorship");
            Check(Pair("HTS", "SYR") is { Stance: DiplomaticStance.Truce, TruceUntil: 143 } &&
                Pair("SIG", "SYR").Stance is not (DiplomaticStance.Truce or DiplomaticStance.AtWar) &&
                Pair("SDF", "SYR").Stance == DiplomaticStance.AtWar, "three different opening states with the same parent");
            var usa = world.NationByTag("USA").Id;
            var sdf = world.NationByTag("SDF");
            Check(!Factions.Of(sdf).Patrons.Contains("USA") &&
                world.Sponsorships.Any(s => !s.Ended && s.SponsorId == usa && s.ClientId == sdf.Id),
                "the selected wartime supplies still start without patronage");
            bool Guaranteed(DiplomaticRelation pair) => pair is not null && (usa == pair.A ? pair.GuaranteeByA : pair.GuaranteeByB);
            Check(Guaranteed(Pair("USA", "KOR")) && !Guaranteed(Pair("USA", "JPN")) &&
                (Pair("JPN", "KOR")?.NonAggressionPact == true) == !revised, "individual guarantee and pact edits reach the game");
            if (revised) return;
            draft.SetPatron(draft.PatronBetween("HTS", "ISL"), false);
            draft.RemoveLink("JPN", "KOR", Kind.Pact);
            draft.Save();
        }
        finally { loader.StopCode(); }
    }
}
