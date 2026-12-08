using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 3 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.5 and Part III): the
/// party fields of governments and ideologies. Their values repeat what the code did - the five
/// democracies that <c>ElectoralPolitics.Democracies</c> and <c>ParliamentaryPolitics.Eligible</c>
/// listed are the five with <c>party_system: multi</c> and <c>parliament: true</c> - and those two
/// readers (and <c>OrganizationDiscipline.IsDemocratic</c>, the third copy of the list) now read the
/// data. A value name in a driver or an appeal is checked when the data loads, and a form a mod
/// wrote before these fields reads as <c>party_system: none</c>, or as it was for a known id.
/// </summary>
public static class PoliticsStepThreeTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("politics step 3: " + label);
        Console.WriteLine("PASS politics step 3: " + label);
    }

    /// <summary>The list the code held until step 3, in both readers.</summary>
    private static readonly HashSet<string> OldDemocracies = new(StringComparer.OrdinalIgnoreCase)
    { "parliamentary_republic", "presidential_republic", "federation", "constitutional_monarchy", "direct_democracy" };

    [TestSuite("--regime-data-only", Order = 2934, IncludeInDefaultRun = true,
        Description = "Governments and ideologies carry the party fields (party_system, parliament, seats, max_parties, amend_share, may_ban_parties, consent, allowed_ideologies, appeal_when, constituent_election_days, sway_openness; breadth, weighted prefers_governments, drivers, shocks, split_toward, dovish, ban_tendency, backlash_target, promises) with values that repeat the old sets; value names are checked on loading; a mod's form without the fields is party_system none.")]
    public static void RunRegimeData()
    {
        try
        {
            BaseData();
            LoadChecks();
            ModProbe();
        }
        finally
        {
            GovernmentCatalog.ResetCatalog();
            IdeologyCatalog.ResetCatalog();
        }
    }

    [TestSuite("--regime-data-readers-only", Order = 2935, IncludeInDefaultRun = true,
        Description = "ElectoralPolitics.Alternate, ParliamentaryPolitics.Eligible and OrganizationDiscipline.IsDemocratic read party_system and parliament from the data: no government id is left in their code, every base form answers as the old list did, and a mod that changes the fields changes the answer.")]
    public static void RunRegimeDataReaders()
    {
        try
        {
            Readers();
        }
        finally
        {
            GovernmentCatalog.ResetCatalog();
            IdeologyCatalog.ResetCatalog();
        }
    }

    private static void BaseData()
    {
        var errors = new List<string>();
        GovernmentCatalog.ResetCatalog(errors);
        IdeologyCatalog.ResetCatalog(errors);
        Check(errors.Count == 0, $"the base governments and ideologies load without a complaint ({string.Join(" | ", errors.Take(3))})");

        // Governments: the old sets, then the design's values.
        Check(GovernmentCatalog.All.Count == 11, $"eleven forms of government ({GovernmentCatalog.All.Count})");
        foreach (var g in GovernmentCatalog.All)
        {
            var old = OldDemocracies.Contains(g.Id);
            Check((g.PartySystem == PartySystemKind.Multi) == old && g.Parliament == old,
                $"{g.Id}: party_system {g.PartySystem}, parliament {g.Parliament} - as the old list ({(old ? "in" : "not in")} it)");
            // Bans: none in a democracy but the presidential republic's (dear), and none by a
            // provisional government that is there to hand over.
            var mayBan = g.Id switch { "presidential_republic" => true, "provisional_government" => false, _ => !old };
            Check(g.AmendShare == (old ? 0.66f : 0f) && g.MayBanParties == mayBan,
                $"{g.Id}: amend_share {g.AmendShare}, may_ban_parties {g.MayBanParties}");
            Check(g.MaxParties is >= 1 and <= 6 && g.Consent is > 0f and <= 1f && g.SeatThreshold is > 0f and < 0.5f,
                $"{g.Id}: max_parties {g.MaxParties}, consent {g.Consent}, threshold {g.SeatThreshold} in range");
            Check(g.AllowedIdeologies.Count == 0 && IdeologyCatalog.All.All(i => g.AllowsIdeology(i.Id)),
                $"{g.Id}: allowed_ideologies empty - every ideology may hold it, as today");
            foreach (var appeal in g.AppealWhen)
                Check(ScriptedValues.IsReadable(appeal.Value) && appeal.Factor > 0f,
                    $"{g.Id}: appeal_when `{appeal.Value}` is a value a country has, factor {appeal.Factor}");
        }
        var single = GovernmentCatalog.All.Where(g => g.PartySystem == PartySystemKind.Single).Select(g => g.Id).ToList();
        Check(single.SequenceEqual(new[] { "one_party_state" }), $"the one-party state is the one single-party form ({string.Join(", ", single)})");
        Check(GovernmentCatalog.Of("presidential_republic").Seats == SeatRule.Majoritarian &&
              GovernmentCatalog.All.Where(g => g.PartySystem == PartySystemKind.Multi && g.Id != "presidential_republic")
                  .All(g => g.Seats == SeatRule.Proportional && g.SeatThreshold == 0.05f),
            "seats: the presidential republic majoritarian, the other democracies proportional above 5%");
        Check(GovernmentCatalog.Of("parliamentary_republic").Consent == 0.9f && GovernmentCatalog.Of("military_junta").Consent == 0.1f,
            "consent: 0.9 in a parliamentary republic, 0.1 under a junta (the design's examples)");
        var junta = GovernmentCatalog.Of("military_junta");
        Check(junta.AppealWhen.Count == 1 && junta.AppealWhen[0] is { Value: "stability", Below: true, Line: 0.25f, Factor: 1.3f },
            "the junta appeals more below 25% stability (x1.3)");
        var provisional = GovernmentCatalog.Of("provisional_government");
        Check(provisional.ConstituentElectionDays == 365 && provisional.PartySystem == PartySystemKind.None && !provisional.Parliament,
            "the provisional government: a constituent vote in 365 days, still no elections of its own (its own step makes it multi)");
        var openness = new Dictionary<string, float>
        {
            ["parliamentary_republic"] = 1f, ["presidential_republic"] = 1f, ["federation"] = 1f, ["direct_democracy"] = 1f,
            ["constitutional_monarchy"] = 0.9f, ["provisional_government"] = 0.8f, ["technocracy"] = 0.6f,
            ["absolute_monarchy"] = 0.35f, ["theocracy"] = 0.35f, ["one_party_state"] = 0.35f, ["military_junta"] = 0.4f
        };
        foreach (var (id, value) in openness)
            Check(GovernmentCatalog.Of(id).SwayOpenness == value, $"sway_openness of {id} is {value} (II.6)");

        // Ideologies: the preferred forms are the lists they were; the new fields are sound.
        Check(IdeologyCatalog.All.Count == 12, $"twelve ideologies ({IdeologyCatalog.All.Count})");
        foreach (var ideology in IdeologyCatalog.All)
        {
            Check(ideology.PreferenceWeights.Count == ideology.PrefersGovernments.Count &&
                  ideology.PrefersGovernments.All(GovernmentCatalog.Knows),
                $"{ideology.Id}: a weight for each of its {ideology.PrefersGovernments.Count} preferred forms, all of them known");
            Check(ideology.Breadth > 0f && ideology.Dovish is >= 0f and <= 1f && ideology.BanTendency is >= 0f and <= 1f,
                $"{ideology.Id}: breadth {ideology.Breadth}, dovish {ideology.Dovish}, ban_tendency {ideology.BanTendency}");
            Check(ideology.Promises.Count > 0 && ideology.Promises.All(p => PromiseCatalog.Find(p) is not null),
                $"{ideology.Id}: its partners' promises ({string.Join(", ", ideology.Promises)}) are in common/promises");
            Check(ideology.SplitToward.Length == 0 || IdeologyCatalog.Knows(ideology.SplitToward),
                $"{ideology.Id}: split_toward `{ideology.SplitToward}` is empty or an ideology");
            foreach (var driver in ideology.Drivers)
                Check(ScriptedValues.IsReadable(driver.Value) && driver.Span > 0f,
                    $"{ideology.Id}: driver `{driver.Value}` is a value a country has");
            if (ideology.Id != "nationalism")
                Check(ideology.PreferenceWeights.All(w => w == 1f), $"{ideology.Id}: a plain list, every form weighs 1");
        }
        var nationalism = IdeologyCatalog.Of("nationalism");
        Check(nationalism.PrefersGovernments.SequenceEqual(new[] { "presidential_republic", "one_party_state", "military_junta", "absolute_monarchy" }) &&
              nationalism.PreferenceWeights.SequenceEqual(new[] { 1f, 0.7f, 0.5f, 0.4f }),
            "nationalism: the weighted form keeps the old list and its order, with weights 1, 0.7, 0.5, 0.4");
        Check(nationalism.PreferenceFor("military_junta", 0.15f) == 0.5f && nationalism.PreferenceFor("federation", 0.15f) == 0.15f &&
              IdeologyCatalog.Of("liberalism").PreferenceFor("federation", 0.15f) == 1f,
            "PreferenceFor: the weight inside the list, the fallback outside it");
        Check(nationalism.SplitToward == "fascism" && nationalism.BacklashTarget && nationalism.Dovish == 0.05f && nationalism.BanTendency == 0.6f,
            "nationalism: split toward fascism, a backlash target, dovish 0.05, ban_tendency 0.6 (the design's example)");

        // The mismatch reads only the list, so a weighted list leaves it as it was.
        var probe = new Nation { Id = 0, Tag = "PRB", Ideology = "nationalism" };
        foreach (var g in GovernmentCatalog.All)
        {
            probe.Government = g.Id;
            var listed = g.Id is "presidential_republic" or "one_party_state" or "military_junta" or "absolute_monarchy";
            Check(PoliticsCore.IsMismatched(probe) == !listed, $"nationalism in {g.Id}: mismatched {!listed}, as before");
        }
    }

    private static void LoadChecks()
    {
        // Ideology: drivers, shocks, weights and shares.
        var problems = Validate(IdeologyCatalog.Validate, """
        { "probe_creed": { "economic": 0.1, "authority": 0.1,
          "drivers": [
            { "value": "inflation", "above": 0.04, "span": 0.1, "push": 0.2 },
            { "value": "stability", "below": 0.3, "push": -0.1 },
            { "value": "stabilty", "below": 0.3, "push": 0.1 },
            { "value": "inflation", "above": 0.1, "below": 0.2, "push": 0.1 },
            { "value": "inflation", "above": 0.1 },
            { "value": "inflation", "above": 0.1, "span": 0, "push": 0.1 },
            { "value": "inflation", "above": 0.1, "push": 0.1, "factor": 2 }
          ],
          "shocks": { "war_started@target": 0.03, "sovereign_default": 0.01, "war_started@actor": 0.1 },
          "prefers_governments": { "parliamentary_republic": 1.0, "federation": 0.5, "theocracy": 0 },
          "breadth": 1.4, "dovish": 0.5, "ban_tendency": 1.5, "backlash_target": true,
          "promises": ["raise_the_floor"], "split_toward": "liberalism" } }
        """);
        Check(problems.Any(p => p.Contains("`stabilty` is not a value a country has") && p.Contains("Did you mean `stability`")),
            "a driver naming a value no country has is an error, with the nearest name");
        Check(problems.Any(p => p.Contains("takes one line")), "a driver with both `above` and `below` is an error");
        Check(problems.Any(p => p.Contains("says what it does (`push`)")), "a driver without `push` is an error");
        Check(problems.Any(p => p.Contains("`span` of `inflation` is above 0")), "a driver with span 0 is an error");
        Check(problems.Any(p => p.Contains("`factor` is not part of")), "a driver with a government's `factor` is an error");
        Check(problems.Any(p => p.Contains("war_started@actor")), "a shock with something other than @target is an error");
        Check(problems.Any(p => p.Contains("weight of `theocracy`")), "a preferred form weighing 0 is an error");
        Check(problems.Any(p => p.Contains("`ban_tendency` is a number from 0 to 1")), "ban_tendency 1.5 is an error");
        Check(problems.Count == 8, $"eight problems and nothing else ({string.Join(" | ", problems)})");

        var errors = new List<string>();
        IdeologyCatalog.Merge("""
        { "probe_creed": { "economic": 0.1, "authority": 0.1,
          "drivers": [ { "value": "inflation", "above": 0.04, "span": 0.1, "push": 0.2 },
                       { "value": "stability", "below": 0.3, "push": -0.1 },
                       { "value": "stabilty", "below": 0.3, "push": 0.1 } ],
          "shocks": { "war_started@target": 0.03, "sovereign_default": 0.01 },
          "prefers_governments": { "parliamentary_republic": 1.0, "federation": 0.5 },
          "breadth": 1.4, "dovish": 0.5, "ban_tendency": 1.5, "backlash_target": true,
          "promises": ["raise_the_floor"], "split_toward": "liberalism" } }
        """, errors);
        var creed = IdeologyCatalog.Of("probe_creed");
        Check(errors.Count == 2 && creed.Id == "probe_creed", $"the probe ideology merges with its two problems reported ({errors.Count})");
        Check(creed.Drivers.Count == 2 &&
              creed.Drivers[0] is { Value: "inflation", Below: false, Line: 0.04f, Span: 0.1f, Push: 0.2f } &&
              creed.Drivers[1] is { Value: "stability", Below: true, Line: 0.3f, Span: 1f, Push: -0.1f },
            "the sound drivers are read (span 1 when left out), the misspelt one is dropped and cannot read zero");
        Check(creed.Shocks.Count == 2 && creed.Shocks[0] is { Kind: "war_started", AtTarget: true, Amount: 0.03f } &&
              creed.Shocks[1] is { Kind: "sovereign_default", AtTarget: false, Amount: 0.01f },
            "shocks: the kind, whether it is the target's, and the amount");
        Check(creed.PrefersGovernments.SequenceEqual(new[] { "parliamentary_republic", "federation" }) &&
              creed.PreferenceWeights.SequenceEqual(new[] { 1f, 0.5f }) && creed.Breadth == 1.4f && creed.Dovish == 0.5f &&
              creed.BanTendency == 1f && creed.BacklashTarget && creed.Promises.SequenceEqual(new[] { "raise_the_floor" }) &&
              creed.SplitToward == "liberalism",
            "weights, breadth, dovish, ban_tendency (clamped to 1), backlash_target, promises and split_toward are read");
        IdeologyCatalog.ResetCatalog();

        // Government: the party system, seats, shares and appeal.
        problems = Validate(GovernmentCatalog.Validate, """
        { "probe_form": { "party_system": "two", "parliament": "yes", "seats": { "rule": "lottery", "threshold": 0.1 },
          "max_parties": 0, "consent": 2, "may_ban_parties": true, "constituent_election_days": -5,
          "allowed_ideologies": ["liberalism", 3],
          "appeal_when": [ { "value": "war_lost_recentt", "above": 0.5, "factor": 1.5 },
                           { "value": "stability", "below": 0.25, "factor": 0 },
                           { "value": "stability", "below": 0.25, "factor": 1.3 } ] } }
        """);
        Check(problems.Any(p => p.Contains("`party_system` is none, single or multi")), "an unknown party system is an error");
        Check(problems.Any(p => p.Contains("`parliament` is true or false")), "a parliament that is not true or false is an error");
        Check(problems.Any(p => p.Contains("proportional or majoritarian")), "an unknown seat rule is an error");
        Check(problems.Any(p => p.Contains("`max_parties` is a whole number from 1")), "max_parties 0 is an error");
        Check(problems.Any(p => p.Contains("`consent` is a number from 0 to 1")), "consent 2 is an error");
        Check(problems.Any(p => p.Contains("`constituent_election_days`")), "negative constituent days are an error");
        Check(problems.Any(p => p.Contains("`allowed_ideologies` holds ids")), "an id that is not a string is an error");
        Check(problems.Any(p => p.Contains("`war_lost_recentt` is not a value a country has")), "an appeal naming no value is an error");
        Check(problems.Any(p => p.Contains("`factor` of `stability` is above 0")), "an appeal with factor 0 is an error");
        Check(problems.Count == 9, $"nine problems and nothing else ({string.Join(" | ", problems)})");

        errors.Clear();
        GovernmentCatalog.Merge("""
        { "probe_form": { "party_system": "multi", "seats": { "rule": "majoritarian", "threshold": 0.1 },
          "max_parties": 3, "consent": 0.7, "sway_openness": 0.2, "allowed_ideologies": ["liberalism"],
          "appeal_when": [ { "value": "stability", "below": 0.25, "factor": 1.3 } ] } }
        """, errors);
        var form = GovernmentCatalog.Of("probe_form");
        Check(errors.Count == 0 && form.PartySystem == PartySystemKind.Multi && form.Parliament && form.AmendShare == 0.66f &&
              !form.MayBanParties, "a mod's multi-party form: a parliament, amend_share 0.66 and no bans when left out");
        Check(form.Seats == SeatRule.Majoritarian && form.SeatThreshold == 0.1f && form.MaxParties == 3 && form.Consent == 0.7f &&
              form.SwayOpenness == 0.2f && form.AllowsIdeology("Liberalism") && !form.AllowsIdeology("fascism") &&
              form.AppealWhen.Count == 1 && form.AppealWhen[0] is { Value: "stability", Below: true, Line: 0.25f, Factor: 1.3f },
            "seats, max_parties, consent, sway_openness, allowed_ideologies and appeal_when are read");
        GovernmentCatalog.ResetCatalog();
    }

    private static void ModProbe()
    {
        // A real mod written before these fields: the template's three forms load clean and hold no elections.
        var root = FindRepoRoot();
        Check(root is not null, "the repository is found from the test's working directory");
        var file = Path.Combine(root, "mods", "_templates", "chronicles_of_aethelgard", "common", "governments", "50_aethelgard_governments.json");
        Check(File.Exists(file), "the template mod's governments are where they were");
        var errors = new List<string>();
        GovernmentCatalog.Merge(File.ReadAllText(file), errors);
        Check(errors.Count == 0, $"a mod's governments without the new fields load without a complaint ({string.Join(" | ", errors)})");
        var probe = new Nation { Id = 0, Tag = "PRB", Population = 1000, Ideology = "liberalism" };
        foreach (var id in new[] { "high_monarchy", "runic_council", "warden_conclave" })
        {
            var g = GovernmentCatalog.Of(id);
            Check(g.Id == id && g.PartySystem == PartySystemKind.None && !g.Parliament && g.AmendShare == 0f && g.MayBanParties &&
                  g.MaxParties == 6 && g.Consent == 0.5f && g.SwayOpenness == 0.7f && g.AllowedIdeologies.Count == 0,
                $"{id}: works as party_system none, with the defaults");
            probe.Government = id;
            Check(!ParliamentaryPolitics.Eligible(probe) && !OrganizationDiscipline.IsDemocratic(probe),
                $"{id}: no parliament and not a democracy");
        }

        // A mod that redefines a known democracy in the old fields only keeps what it had.
        errors.Clear();
        GovernmentCatalog.Merge("""
        { "parliamentary_republic": { "name": "Old-style republic", "centralisation": 0.4, "war_restraint": 1.4 },
          "one_party_state": { "name": "Old-style party state", "centralisation": 0.9 } }
        """, errors);
        var republic = GovernmentCatalog.Of("parliamentary_republic");
        Check(errors.Count == 0 && republic.Name == "Old-style republic" && republic.PartySystem == PartySystemKind.Multi &&
              republic.Parliament && republic.AmendShare == 0.66f && !republic.MayBanParties,
            "a known democracy redefined without the fields keeps multi and its parliament (the code's list as fallback)");
        Check(GovernmentCatalog.Of("one_party_state").PartySystem == PartySystemKind.Single,
            "a one-party state redefined without the fields stays single");
        probe.Government = "parliamentary_republic";
        Check(ParliamentaryPolitics.Eligible(probe) && OrganizationDiscipline.IsDemocratic(probe),
            "and it still sits a parliament and counts as a democracy");
        GovernmentCatalog.ResetCatalog();
    }

    private static void Readers()
    {
        // 0. The code: the list of democracies is gone from the three readers. (OrganizationDiscipline
        //    still asks whether a member is a junta: a coup's own form, not a list of democracies.)
        var scripts = FindScriptsRoot();
        Check(scripts is not null, "Scripts/ is found from the test's working directory");
        foreach (var name in new[] { "ElectoralPolitics.cs", "ParliamentaryPolitics.cs", "OrganizationDiscipline.cs" })
        {
            var source = StripComments(File.ReadAllText(Path.Combine(scripts, "Simulation", name)));
            var named = OldDemocracies.Where(id => source.Contains($"\"{id}\"", StringComparison.Ordinal)).ToList();
            Check(named.Count == 0, $"{name} names none of the five democracies ({string.Join(", ", named)})");
        }
        Check(typeof(ElectoralPolitics).GetField("Democracies", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public) is null,
            "ElectoralPolitics keeps no list of democracies");

        // 1. Every base form answers as the old lists did, under every ideology.
        var probe = new Nation { Id = 0, Tag = "PRB", Population = 1000 };
        foreach (var g in GovernmentCatalog.All)
        foreach (var ideology in IdeologyCatalog.All)
        {
            probe.Government = g.Id;
            probe.Ideology = ideology.Id;
            var old = OldDemocracies.Contains(g.Id);
            Check(ParliamentaryPolitics.Eligible(probe) == old && OrganizationDiscipline.IsDemocratic(probe) == (old && ideology.Authority < 0.5f),
                $"{g.Id} under {ideology.Id}: parliament {old}, democratic {old && ideology.Authority < 0.5f}, as before");
        }
        probe.Government = "no_such_form";
        Check(!ParliamentaryPolitics.Eligible(probe) && !OrganizationDiscipline.IsDemocratic(probe) && !OrganizationDiscipline.IsDemocratic(null),
            "a form the data does not know has no parliament and is no democracy");

        // 2. Metamorphic: the election's swing of creed follows party_system, and the chamber follows parliament.
        var alternate = typeof(ElectoralPolitics).GetMethod("Alternate", BindingFlags.Static | BindingFlags.NonPublic);
        Check(alternate is not null, "ElectoralPolitics.Alternate is there to be called");
        var c = Campaign.CreateBootstrap(17);
        var n = c.Nations.First(x => !x.IsHuman && x.Movement is null && x.Population > 0 && !x.IsSubject);
        var creed = n.Ideology;
        bool Swings(string government)
        {
            PoliticsCore.SetRegime(c, n, government, creed, RegimeCause.Console);
            n.PoliticsChangedDay = c.ElapsedDays - 10000;
            alternate.Invoke(null, new object[] { c, n });
            var swung = !string.Equals(n.Ideology, creed, StringComparison.Ordinal);
            PoliticsCore.SetRegime(c, n, null, creed, RegimeCause.Console);
            return swung;
        }
        Check(Swings("parliamentary_republic") && Swings("direct_democracy"), "an election in a multi-party form swings the creed");
        Check(!Swings("technocracy") && !Swings("one_party_state"), "it does not in a form without competing parties");

        var errors = new List<string>();
        GovernmentCatalog.Merge("""
        { "technocracy": { "name": "Elected technocracy", "party_system": "multi" },
          "parliamentary_republic": { "name": "Republic without a chamber", "party_system": "multi", "parliament": false },
          "direct_democracy": { "name": "Assembly without parties", "party_system": "none", "parliament": true } }
        """, errors);
        Check(errors.Count == 0, $"the mod's three forms load ({string.Join(" | ", errors)})");
        Check(Swings("technocracy"), "a mod that makes technocracy multi-party gives it the election's swing");
        Check(!Swings("direct_democracy") && Swings("parliamentary_republic"),
            "a mod that takes the parties away takes the swing; one that keeps them keeps it");
        probe.Ideology = "liberalism";
        foreach (var (id, chamber, democratic) in new[] { ("technocracy", true, true), ("parliamentary_republic", false, true), ("direct_democracy", true, false) })
        {
            probe.Government = id;
            Check(ParliamentaryPolitics.Eligible(probe) == chamber && OrganizationDiscipline.IsDemocratic(probe) == democratic,
                $"{id} as the mod writes it: parliament {chamber}, democratic {democratic}");
        }
        GovernmentCatalog.ResetCatalog();
        Check(Swings("parliamentary_republic") && !Swings("technocracy"), "the base data back, the base answers back");
    }

    private static List<string> Validate(Action<JsonElement, List<string>> validate, string json)
    {
        var problems = new List<string>();
        using var document = JsonDocument.Parse(json);
        validate(document.RootElement, problems);
        return problems;
    }

    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string StripComments(string source) => Comments.Replace(source, "");

    private static string FindScriptsRoot()
    {
        var root = FindRepoRoot();
        return root is null ? null : Path.Combine(root, "Scripts");
    }

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "Scripts", "Simulation")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "mods", "_templates")))
                    return dir.FullName;
        return null;
    }
}
