using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Unifications1854Tests
{
    private const string Italy = "italian_unification";
    private const string Germany = "german_unification";
    private const string Arabia = "arabian_unification";

    [TestSuite("--unifications-1854-only", Order = 4692, IncludeInDefaultRun = false,
        Description = "1854 Italy, Germany and Arabia on three maps, accession, competing claims and saved identities")]
    public static void Run()
    {
        var savedMap = MapCatalog.ActiveMapId;
        try
        {
            SpriteCatalog.Load();
            foreach (var size in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
            {
                Require(MapCatalog.SetActiveMap(size), "missing map " + size);
                ProvinceOwnership.ResetCatalog();
                var c = Start("1854");
                Require(ScenarioWorldCheck.AttachMap(c, out var error), "attach " + error);
                Inspect(c, Italy, 7, "PAP", "SAR", "TSI", "PRM", "MOD", "TUS", "SMR");
                Inspect(c, Germany, 29, "PRU", "BAV", "SAX", "HAN", "WUR", "BAD", "FFM", "HAM", "HEH");
                Inspect(c, Arabia, 10, "SAU", "JAB", "ASL");
                Require(!FormableNations.Eligible(c, c.NationByTag("AUT"), FormableNations.Find(Germany)) &&
                    !FormableNations.Eligible(c, c.NationByTag("AUT"), FormableNations.Find(Italy)),
                    "the imperial government is not a founder");
                var imperial = FormableRestorations.Authored(c, "AUT").ToHashSet();
                var german = FormableNations.Land(c, c.NationByTag("PRU"), FormableNations.Find(Germany)).ToHashSet();
                Require(!german.Overlaps(imperial) && FormableRestorations.Authored(c, "PRU")
                    .Where(p => !c.ProvinceMap.IsWater(p)).All(german.Contains), "Prussia is whole and Austria stays out");
                Require(!imperial.IsSubsetOf(FormableNations.Land(c, c.NationByTag("PAP"), FormableNations.Find(Italy))),
                    "Italy does not include the entire Austrian Empire");
                Require(!FormableRestorations.Authored(c, "OTT").All(
                    FormableNations.Land(c, c.NationByTag("SAU"), FormableNations.Find(Arabia)).ToHashSet().Contains),
                    "Arabia does not require the Ottoman Empire");
                if (size == MapCatalog.StandardId)
                {
                    Proclaim(c, Italy, "PAP", "PRM", "MOD");
                    Proclaim(c, Germany, "PRU", "HAN", "BAD");
                    Proclaim(c, Arabia, "SAU", "JAB", "sa_03");
                    var reload = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
                    Require(reload.Success, "restore " + reload.Warning);
                    foreach (var (tag, id) in new[] { ("PAP", Italy), ("PRU", Germany), ("SAU", Arabia) })
                    {
                        var restored = reload.Campaign.NationByTag(tag);
                        Require(restored.FormedNationId == id && restored.FormedNationHistory.Contains(id) &&
                            CountryNames.Resolve(restored, true) == Loc.Get(FormableNations.Find(id).Name),
                            "saved state " + id);
                    }
                }
                else if (size == MapCatalog.TacticalId)
                {
                    Proclaim(c, Italy, "SAR", "PRM", "MOD");
                    Proclaim(c, Germany, "BAV", "HAN", "BAD");
                    Proclaim(c, Arabia, "JAB", "ASL", "sa_03");
                }
                else Proclaim(c, Arabia, "ASL", "JAB", "sa_03");
            }
            var invalid = new List<string>();
            using var patch = JsonDocument.Parse("""{"italian_unification":{"mandate_regions":["sa_01"]}}""");
            FormableNations.Merge(patch.RootElement, invalid);
            Require(invalid.Count > 0 && FormableNations.Find(Italy).MandateRegions.Length == 0,
                "a mod cannot silently require a region outside the defined territory");
            foreach (var year in new[] { "1986", "2024" })
            {
                var world = Start(year);
                foreach (var id in new[] { Italy, Germany, Arabia })
                    Require(FormableNations.Find(world, id) is null, id + " leaked into " + year);
                Require((FormableNations.Find("german_reunification") is not null) == (year == "1986"),
                    "the old German reunification remains scenario-specific");
            }
            // 1619 has its own early-modern unification definitions (SAX/BRG/SAV, not 1854 PRU/SAR).
            {
                var world1619 = Start("1619");
                var g1619 = FormableNations.Find(world1619, Germany);
                var i1619 = FormableNations.Find(world1619, Italy);
                Require(g1619 is not null && g1619.EligibleTags.Contains("SAX") && !g1619.EligibleTags.Contains("PRU"),
                    "1619 uses its own German unification definition rather than 1854's");
                Require(i1619 is not null && i1619.EligibleTags.Contains("SAV") && !i1619.EligibleTags.Contains("SAR"),
                    "1619 uses its own Italian unification definition rather than 1854's");
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(savedMap);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioContent.Clear();
            ProvinceOwnership.ResetCatalog();
            FormableNations.ResetCatalog();
        }
    }

    private static Campaign Start(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        return c;
    }

    private static void Inspect(Campaign c, string id, int expected, params string[] leaders)
    {
        var d = FormableNations.AvailableIn(c).Single(item => item.Id == id);
        Require(d.EligibleTags.Length == expected && d.AiFoundation && d.PeacefulAccession &&
            d.SubjectIntegration && d.RequiredShare == .8f && d.MinimumComponentShare == .5f,
            "projection rules " + id);
        Require(leaders.All(tag => d.EligibleTags.Contains(tag)), "missing founder " + id);
        foreach (var tag in d.RequiredTags)
            Require(FormableRestorations.Authored(c, tag).Any(p => !c.ProvinceMap.IsWater(p)),
                "empty founding territory " + tag);
        foreach (var tag in d.EligibleTags)
        {
            var n = c.NationByTag(tag);
            Require(n is not null && n.Population > 0 && c.HasOwnedLand(n) &&
                FormableNations.Eligible(c, n, d) && FormableNations.CompatibleProclamation(n, d),
                id + " missing real claimant " + tag);
            var opening = FormableNations.Evaluate(c, n, d);
            Require(opening.Owned < opening.Required && !opening.CanForm &&
                !FormableNations.CanForm(c, n, d) && !FormableNations.EvaluateCanForm(c, n, d, out _),
                id + " must still unite the land " + tag);
        }
    }

    private static void Proclaim(Campaign c, string id, string tag, string treatyTag, string holdout)
    {
        var n = c.NationByTag(tag);
        var partner = c.NationByTag(treatyTag);
        c.ConfigureSinglePlayer(n.Id);
        var d = FormableNations.Find(c, id);
        n.Stability = partner.Stability = .9f;
        n.Treasury = MathF.Max(100f, n.Gdp);
        var map = c.ProvinceMap;
        var land = FormableNations.Land(c, n, d);
        var treaty = land.Where(p => map.ProvinceToNation[p] == partner.MapIndex).ToHashSet();
        var core = id == Arabia ? land.Where(p =>
        {
            var state = c.StateByMapIndex(map.ProvinceToState[p]);
            return state is not null && (state.Id == holdout ||
                (state.ParentMapIndex > 0 && c.StateByMapIndex(state.ParentMapIndex)?.Id == holdout));
        }).ToArray() : FormableRestorations.Authored(c, holdout).Where(p => !map.IsWater(p)).ToArray();
        Require(treaty.Count > 0 && core.Length > 0 && !treaty.Overlaps(core), tag + " fixture");
        var missing = core.Skip((int)MathF.Ceiling(core.Length * d.MinimumComponentShare) - 1).ToHashSet();

        // Establish a near-complete union with one genuine treaty partner. The
        // remaining half of a component is only occupied, never acquired.
        StatePartition.Annex(c, land.Where(p => !treaty.Contains(p) && !missing.Contains(p)), n);
        Require(PeacefulFormation.Accept(c, n, partner, d), tag + " accession " +
            PeacefulFormation.Refusal(c, n, partner, d));
        foreach (var p in missing) c.SetProvinceController(p, (ushort)n.MapIndex);
        var partial = FormableNations.Evaluate(c, n, d);
        Require(partial.Owned >= partial.Required && !partial.CanForm &&
            !FormableNations.CanForm(c, n, d) && !FormableNations.EvaluateCanForm(c, n, d, out _),
            tag + " majority alone or occupation cannot replace " + holdout);
        var command = new FormNationCommand { IssuerId = n.Id, FormableId = id };
        var cash = n.Treasury;
        command.Apply(c);
        Require(n.Treasury == cash && n.FormedNationId != id &&
            treaty.All(p => map.ProvinceToNation[p] == partner.MapIndex), tag + " no premature debit or transfer");
        StatePartition.Annex(c, missing, n);
        var ready = FormableNations.Evaluate(c, n, d);
        Require(ready.CanForm && FormableNations.CanForm(c, n, d) &&
            FormableNations.EvaluateCanForm(c, n, d, out var cost) && cost == ready.Cost,
            tag + " readiness " + string.Join(" / ", ready.Requirements.Where(r => !r.Met).Select(r => r.Label)));
        var owners = map.ProvinceToNation.ToArray();
        var government = n.Government;
        command.Apply(c);
        Require(n.Tag == tag && n.Government == government && n.FormedNationId == id &&
            n.FormedNationHistory.Contains(id) && CountryNames.Resolve(n, true) == Loc.Get(d.Name),
            tag + " actual proclamation, institutions and name");
        var banner = FlagCatalog.Resolve(c, n);
        Require(banner.StartsWith("flag_formable_" + id, StringComparison.Ordinal) &&
            !string.IsNullOrEmpty(SpriteCatalog.TextureOf(banner)), tag + " new flag " + banner);
        for (var p = 1; p <= map.ProvinceCount; p++)
            if (treaty.Contains(p) ? map.ProvinceToNation[p] != n.MapIndex : map.ProvinceToNation[p] != owners[p])
                throw new InvalidOperationException(tag + " unexpected territorial change " + p);
        var balance = n.Treasury;
        command.Apply(c);
        Require(n.Treasury == balance && !FormableNations.CanForm(c, n, d) &&
            FormableNations.Evaluate(c, partner, d).Requirements.Any(r => !r.Met &&
                r.Label == Loc.Get("No other country has proclaimed this state")),
            tag + " repeat and rival identity blocked");
        Console.WriteLine($"PASS {MapCatalog.ActiveMapId} {tag} {id} held={ready.Owned}/{ready.Required} treaty={treaty.Count} flag={banner}");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Unifications 1854 " + MapCatalog.ActiveMapId + " " + detail);
    }
}
