// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class MaritimeUnionTests
{
    private static readonly (string Id, string Tags)[] Projects =
    {
        ("bissau_praia", "GNB CPV"),
        ("atlantic_africa", "AGO CPV GNB STP"),
        ("mano_river_federation", "GIN LBR SLE"),
        ("lanka_maldives", "LKA MDV"),
        ("central_pacific_union", "KIR NRU TUV")
    };

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Maritime unions: " + detail);
    }

    [TestSuite("--maritime-unions-only", Order = 4797, IncludeInDefaultRun = false,
        Description = "Five maritime projects, treaty access, component mandates, names and flags")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            SpriteCatalog.Load();
            var c = Campaign.CreateBootstrap(20261105);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "2024 province map");
            CheckWorld(c);
        }
        finally
        {
            DemographyCatalog.ResetCatalog();
            Loc.Language = language;
        }
    }

    internal static void CheckWorld(Campaign c)
    {
        var patterns = new HashSet<string>();
        var random = c.Random.State;
        var before = CampaignFingerprint.Of(c);
        foreach (var (id, tags) in Projects)
        {
            var d = FormableNations.Find(id);
            var expected = tags.Split(' ');
            Require(d != null && d.AliasOf.Length == 0 && d.AiFoundation && d.PeacefulAccession &&
                expected.SequenceEqual(d.RequiredTags) && expected.SequenceEqual(d.EligibleTags), id + " participants");
            Require(FormableNations.All.Count(row => row.RequiredTags.Order().SequenceEqual(expected.Order()) &&
                row.RequiredRegions.Length == 0 && row.RequiredProvinces.Length == 0) == 1, id + " unique territory");
            foreach (var lang in new[] { "english", "russian" })
                foreach (var key in new[] { d.Name, d.Description, "formable." + id + ".name", "formable." + id + ".map" })
                    Require(!string.IsNullOrWhiteSpace(Loc.TextIn(lang, key)), lang + " " + key);
            var sprite = "flag_formable_" + id;
            var art = SpriteCatalog.ActiveDesign(sprite);
            Require(art != null && patterns.Add(art.Pattern) && art.Colours.Count >= 2 &&
                art.Emblems.All(e => string.IsNullOrEmpty(e.Sprite) && e.Shape is "star" or "diamond"),
                id + " independent geometric flag");
            foreach (var tag in expected)
            {
                var country = c.NationByTag(tag);
                Require(country != null && !country.IsSubject && c.HasOwnedLand(country) &&
                    FormableNations.Eligible(c, country, d) && !FormableNations.Evaluate(c, country, d).CanForm,
                    id + " eligible but incomplete at opening " + tag);
                Require(FlagCatalog.ResolveFormationPreview(c, country, id) == sprite, id + " flag preview " + tag);
            }
            Require(!FormableNations.Eligible(c, c.NationByTag("FRA"), d), id + " unrelated founder");
        }
        Require(before == CampaignFingerprint.Of(c) && random == c.Random.State, "previews are read-only");
        // Angola has enough provinces in aggregate before a single treaty.
        // São Tomé and Príncipe must count even then.
        var angola = c.NationByTag("AGO");
        angola.Stability = .94f;
        angola.Treasury = 200;
        var broad = FormableNations.Find("atlantic_africa");
        var alone = FormableNations.Evaluate(c, angola, broad);
        Require(alone.Owned >= alone.Required && !alone.CanForm, "Angola needs the island components");
        const string personal = "flag_prt_court_1619";
        var first = c.NationByTag("GNB");
        var old = first.CustomFlag;
        first.CustomFlag = personal;
        Require(FlagCatalog.ResolveFormationPreview(c, first, "bissau_praia") == personal,
            "the flag chosen by the player survives a union preview");
        Form(c, "bissau_praia", "GNB", "CPV");
        Require(FlagCatalog.Resolve(c, first) == personal, "explicit flag survives proclamation");
        first.CustomFlag = old;
        Require(FlagCatalog.Resolve(c, first) == "flag_formable_bissau_praia", "return to union flag");
        Form(c, "atlantic_africa", "GNB", "AGO", "STP");
        Require(c.NationByTag("GNB").FormedNationHistory.Contains("bissau_praia"), "first charter retained");
        Form(c, "mano_river_federation", "LBR", "GIN", "SLE");
        Form(c, "lanka_maldives", "MDV", "LKA");
        Form(c, "central_pacific_union", "KIR", "TUV", "NRU");
        Console.WriteLine("PASS five maritime unions and a two-step Atlantic proclamation");
        CheckSave(c);
    }

    private static void CheckSave(Campaign c)
    {
        c.FinishStep();
        var before = CampaignFingerprint.Of(c);
        var saved = SaveSystem.ExportNetworkSnapshot(c, "maritime-check");
        var result = SaveSystem.ImportNetworkSnapshot(saved, "maritime-check");
        Require(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _),
            "reload " + result.Warning);
        var restored = result.Campaign;
        Require(CampaignFingerprint.Of(restored) == before, "same world after load");
        foreach (var tag in new[] { "GNB", "LBR", "MDV", "KIR" })
        {
            var n = restored.NationByTag(tag);
            var expected = c.NationByTag(tag).FormedNationId;
            var project = FormableNations.Find(expected);
            Require(n.FormedNationId == expected && n.Color == project.Colour &&
                FlagCatalog.Resolve(restored, n) == "flag_formable_" + expected, tag + " restored flag");
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                Require(n.DisplayName == Loc.Get(project.Name), tag + " restored name in " + language);
            }
        }
        Require(restored.NationByTag("GNB").FormedNationHistory.Contains("bissau_praia"), "first charter after load");
        Console.WriteLine("PASS maritime snapshot, flag, names and both Atlantic charters");
    }

    private static void Form(Campaign c, string id, string tag, params string[] partners)
    {
        var d = FormableNations.Find(id);
        var founder = c.NationByTag(tag);
        c.ConfigureSinglePlayer(founder.Id);
        founder.Stability = .94f;
        founder.Treasury = 200;
        var command = new FormNationCommand { IssuerId = founder.Id, FormableId = id };
        foreach (var partnerTag in partners)
        {
            var partner = c.NationByTag(partnerTag);
            var pending = FormableNations.Evaluate(c, founder, d);
            Require(!pending.CanForm, id + " requires " + partnerTag);
            if (partnerTag is "NRU" or "STP")
                Require(pending.Owned >= pending.Required, id + " separate mandate for " + partnerTag);
            var previous = founder.FormedNationId;
            var money = founder.Treasury;
            command.Apply(c);
            Require(founder.FormedNationId == previous && founder.Treasury == money, id + " incomplete order");
            partner.Stability = .94f;
            var ties = CampaignDiplomacy.Get(c, founder.Id, partner.Id);
            ties.Stance = DiplomaticStance.Allied;
            ties.AllianceSinceDay = c.ElapsedDays;
            OpinionSystem.Remember(c, ties, "alliance");
            OpinionSystem.Remember(c, ties, "opening_goodwill", 75f);
            AgreementSystem.Sign(c, ties, AgreementKind.TradeAgreement);
            var refusal = PeacefulFormation.Refusal(c, founder, partner, d);
            Require(refusal.Length == 0, id + " " + partnerTag + " " + refusal);
            new InviteFormationCommand { IssuerId = founder.Id, PartnerId = partner.Id, FormableId = id }.Apply(c);
            Require(PeacefulFormation.Consented(c, founder, partner, d) && c.HasOwnedLand(partner),
                id + " treaty signed before transfer " + partnerTag);
        }

        founder.Stability = d.MinimumStability - .01f;
        Require(!FormableNations.Evaluate(c, founder, d).CanForm, id + " stability floor");
        founder.Stability = .94f;
        founder.Treasury = 0;
        Require(!FormableNations.Evaluate(c, founder, d).CanForm, id + " empty treasury");
        founder.Treasury = 200;
        var status = FormableNations.Evaluate(c, founder, d);
        Require(status.CanForm && status.Cost > 0 && status.Owned == status.Total,
            id + " after accession " + string.Join(", ", status.Requirements.Where(r => !r.Met).Select(r => r.Label)));
        var chosenFlag = FlagCatalog.ResolveFormationPreview(c, founder, id);
        command.Apply(c);
        Require(founder.FormedNationId == id && founder.Color == d.Colour &&
            FlagCatalog.Resolve(c, founder) == chosenFlag && partners.All(t => !c.HasOwnedLand(c.NationByTag(t))),
            id + " real proclamation, territory and flag");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            Require(founder.DisplayName == Loc.Get(d.Name), id + " translated country " + founder.DisplayName);
        }
        var paid = founder.Treasury;
        command.Apply(c);
        Require(founder.Treasury == paid && !FormableNations.Evaluate(c, founder, d).CanForm, id + " no repeat payment");
        Console.WriteLine($"PASS {tag} {id} threshold={status.Required}/{status.Total} price={status.Cost}");
    }
}
