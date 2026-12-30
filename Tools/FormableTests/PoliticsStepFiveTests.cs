using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 5 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.2-I.3.3, I.5-I.9 and
/// Part III): parties without new elections. At most six per country, each an ideology and the form
/// it wants, with support in waves, organisation, cohesion and two reasons; founded where an
/// ideology has nobody to vote for, split when cohesion is lost, merged when two small ones want the
/// same, dissolved when nobody follows - every roll Escalation.Roll. The ruling party is the
/// country's (Nation.Ideology, Nation.Government) on a new campaign, an old save and after every
/// SetRegime. Names come from the patterns and templates; real parties only with the option.
/// </summary>
public static class PoliticsStepFiveTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("politics step 5: " + label);
        Console.WriteLine("PASS politics step 5: " + label);
    }

    [TestSuite("--parties-only", Order = 2939, IncludeInDefaultRun = true,
        Description = "Parties: the data (defines, patterns, templates, translated noun-first Russian names within 28 letters, real parties flagged), the seeding of a new campaign and of a step-4 save (ruling party = Nation.Ideology + Nation.Government, nothing drawn), the invariants every day of two years of passes (at most max_parties, one ruling party of the country's ideology, ΣS + nobody = 1, no wings), and a save that comes back the same parties.")]
    public static void RunParties()
    {
        Data();
        Seeding();
        OldSave();
        Invariants();
        RoundTrip();
    }

    [TestSuite("--parties-life-only", Order = 2940, IncludeInDefaultRun = true,
        Description = "Parties' lives, each set as a scene: a founding where an ideology has no party (legal under a multi-party form, underground under none, a chronicle line), a split of a party that lost cohesion (support conserved, the old party at 0.6), a merger of two small close parties, a dissolution after a year under 1%, the cap of max_parties and PartyMaximum, SetRegime moving the ruling party, the rolls the same twice, names unique in a country and real ones only with the option.")]
    public static void RunLife()
    {
        Founding();
        Splitting();
        Merging();
        Dissolving();
        Capping();
        RegimeFollows();
        Names();
    }

    [TestSuite("--parties-reasons-only", Order = 2941, IncludeInDefaultRun = true,
        Description = "Parties' reasons and reading: a chronicle push names `events` first for the party of the pushed ideology, organisation and cohesion move by their rules, a banned party loses organisation and the regime's pressure rises, the switch stops everything, no steady garbage, the fingerprint takes the parties in (to 0.001), and the dossier's Society tab lists them with one new button and translated text that says «ты».")]
    public static void RunReasons()
    {
        Reasons();
        Growth();
        Switch();
        Garbage();
        Fingerprint();
        Interface();
    }

    [TestSuite("--parties-world-only", Order = 2942, IncludeInDefaultRun = true,
        Description = "Parties and the rest of the world: a hundred and fifty days of party life leave the world outside the parties where no party life leaves it (shipped defines), and with MandateFromPopularity off the step-4 fingerprints of seed 1 at days 30-90; crackdowns counted on the movement past the chronicle's capacity, old saves restored from the chronicle; party lines in the chronicle read without translation keys; the head of government's party; the mandate switch; the movement's ideology bar.")]
    public static void RunWorld()
    {
        WorldUntouched();
        Crackdowns();
        ChronicleText();
        Office();
        MandateSwitch();
        MovementBar();
    }

    // ---- data ---------------------------------------------------------------------------------------

    private static void Data()
    {
        var defines = Campaign.CreateBootstrap(6).Defines;
        Check(defines.PartyMaximum == 6 && defines.FoundingGap == 0.08f && defines.FoundingChance == 0.5f &&
              defines.SplitCohesion == 0.3f && defines.SplitChance == 0.35f && defines.MergeDistance == 0.25f &&
              defines.PartyMomentumKeep == 0.6f && defines.PlatformWeight == 0.5f,
            "common/defines/80_parties.json carries the design's numbers (6 parties, gap 0.08, chances 0.5 and 0.35, merge 0.25, waves 0.6)");
        // Measured, departs from the design (step 5 review; the reasons are in 80_parties.json).
        Check(defines.PartyTemperature == 0.25f && defines.UnrepresentedDistance == 0.55f && defines.OrganisationWeight == 2f &&
              defines.IncumbencyBase == 2f && defines.IncumbencyApproval == 0.8f && defines.UndergroundAppeal == 0.05f &&
              defines.SplitVotersShare == 0.2f && defines.SeedParties == 5 && defines.SplitRoomSupport == 0.08f,
            "the calibrated numbers of the step-5 review: τ 0.25, nobody at 0.55, organisation squared, power ×2, underground ×0.05, mixed voters 20%, five seeded, room at 8%");
        Check(!defines.RealPartyNames, "real party names are off by default (the owner's decision of 7 December 2026)");
        Check(defines.MandateFromPopularity, "the mandate reads the kept popularity by default (I.3.1, `\"MandateFromPopularity\": true`)");
        var errors = new List<string>();
        PartyCatalog.ResetCatalog(errors);
        Check(errors.Count == 0 && PartyCatalog.Pattern("*").Count >= 4 && PartyCatalog.Templates.Count > 0,
            $"common/parties loads without a complaint: {PartyCatalog.AllPatterns.Count} pattern keys, {PartyCatalog.Templates.Count} templates ({string.Join(" | ", errors.Take(3))})");
        Check(IdeologyCatalog.All.All(i => PartyCatalog.Pattern(i.Id).Count > 0),
            "every ideology of the base game has names of its own");
        Check(PartyCatalog.Templates.Where(t => t.Id.Contains('_') && t.Names.Any(n => n.Contains(".real."))).All(t => t.Real),
            "every template that names a real party is marked real");

        var names = PartyCatalog.AllPatterns.Values.SelectMany(v => v).Concat(PartyCatalog.Templates.SelectMany(t => t.Names))
            .Append(PartyCatalog.FallbackName).Distinct().ToList();
        var root = Path.Combine(Directory.GetParent(FindScriptsRoot())!.FullName, "game", "localization");
        var russian = Table(Path.Combine(root, "russian", "zz_490_parties.json"));
        var english = Table(Path.Combine(root, "english", "zz_490_parties.json"));
        var missing = names.Where(n => !russian.ContainsKey(n) || !english.ContainsKey(n)).ToList();
        Check(missing.Count == 0, $"all {names.Count} party names are translated in Russian and English ({string.Join(", ", missing.Take(5))})");
        var nouns = new[] { "Партия", "Союз", "Фронт", "Лига", "Форум", "Авангард", "Легион", "Собрание", "Совет", "Комитет" };
        var generated = names.Where(n => !n.Contains(".real.")).ToList();
        var long28 = generated.Where(n => russian[n].Length > 28).Select(n => russian[n]).ToList();
        var notNoun = generated.Where(n => !nouns.Any(w => russian[n].StartsWith(w, StringComparison.Ordinal))).Select(n => russian[n]).ToList();
        Check(long28.Count == 0 && notNoun.Count == 0,
            $"every generated Russian name begins with its noun and keeps within 28 letters ({string.Join(", ", long28.Concat(notNoun).Take(5))})");

        // A template must name a known ideology and form; a misspelt one is an error and is dropped.
        var problems = new List<string>();
        PartyCatalog.Validate(JsonDocument.Parse("""
            { "probe": { "ideology": "liberalismm", "names": ["party_name.liberal_union"] },
              "patterns": { "socialism|monarchy_of_mars": ["party_name.left_union"] } }
            """).RootElement, problems);
        Check(problems.Count == 2 && problems.Any(p => p.Contains("ideology")) && problems.Any(p => p.Contains("form of government")),
            $"a template with an unknown ideology and a pattern with an unknown form are errors of data ({string.Join(" | ", problems)})");
    }

    private static Dictionary<string, string> Table(string path)
    {
        var text = Regex.Replace(File.ReadAllText(path), @"^\s*//.*$", "", RegexOptions.Multiline);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(text)!;
    }

    // ---- seeding ------------------------------------------------------------------------------------

    private static void Seeding()
    {
        var c = Campaign.CreateBootstrap(21);
        FillWeek(c);
        var living = Living(c).ToList();
        var bad = new List<string>();
        foreach (var n in living)
        {
            var s = n.Parties;
            if (s is not { Initialized: true, Parties.Count: > 0 }) { bad.Add($"{n.Tag}: not seeded"); continue; }
            var ruling = PartyPolitics.RulingOf(n);
            if (ruling is null || ruling.Ideology != n.Ideology || ruling.Platform != n.Government)
                bad.Add($"{n.Tag}: ruling {ruling?.Ideology}/{ruling?.Platform} against {n.Ideology}/{n.Government}");
            else if (ruling.Organisation != c.Defines.SeedRulingOrganisation || ruling.Status != PartyStatus.Legal)
                bad.Add($"{n.Tag}: ruling organisation {ruling.Organisation} status {ruling.Status}");
            if (s.Parties.Count > 1 + c.Defines.SeedParties) bad.Add($"{n.Tag}: {s.Parties.Count} parties seeded");
            if (s.GoverningIdeology != n.Ideology) bad.Add($"{n.Tag}: governing {s.GoverningIdeology}");
            var form = PoliticsCore.GovernmentOf(n);
            foreach (var p in s.Parties.Where(p => p.Role != PartyRole.Ruling))
            {
                var share = PartyPolitics.PopularityOf(c, n, p.Ideology);
                if (share < c.Defines.SeedPartyShare) bad.Add($"{n.Tag}: {p.Ideology} seeded at {share:0.000}");
                var legal = form.PartySystem == PartySystemKind.Multi && form.AllowsIdeology(p.Ideology);
                if ((p.Status == PartyStatus.Legal) != legal) bad.Add($"{n.Tag}: {p.Ideology} {p.Status} under {form.Id}");
            }
            if (s.Parties.Select(p => p.Ideology).Distinct().Count() != s.Parties.Count) bad.Add($"{n.Tag}: two seeded parties share an ideology");
        }
        Check(bad.Count == 0, $"all {living.Count} countries are seeded: the ruling party is their ideology and form, the others the strongest ideologies over 7%, standing by the form ({string.Join(" | ", bad.Take(4))})");
        Check(living.Sum(n => n.Parties.Parties.Count(p => p.Status == PartyStatus.Underground)) > 0 &&
              living.Any(n => n.Parties.Parties.Count >= 4),
            "a form without competing parties holds its opposition underground, and most countries start with several parties");
        Check(c.Player?.Parties is { Parties.Count: > 0 }, $"the player's country is seeded like any other ({c.Player?.Tag})");
        // Cohesion starts apart, by how mixed each party's people are, so the world does not split in one month.
        var d = c.Defines;
        var cohesions = living.SelectMany(n => n.Parties.Parties).Select(p => p.Cohesion).ToList();
        Check(cohesions.All(x => x <= d.CohesionRest + 1e-6f && x >= d.CohesionRest - d.SeedCohesionSpread - 1e-6f) &&
              cohesions.Distinct().Count() > living.Count && cohesions.Max() - cohesions.Min() > d.SeedCohesionSpread / 3,
            $"seeded cohesion lies between {d.CohesionRest - d.SeedCohesionSpread:0.00} and {d.CohesionRest:0.00} by how mixed each party's people are " +
            $"({cohesions.Distinct().Count()} values, {cohesions.Min():0.00}-{cohesions.Max():0.00})");

        // Nothing is drawn: the same world seeded twice is the same parties, support to the bit.
        var twin = Campaign.CreateBootstrap(21);
        FillWeek(twin);
        Check(living.All(n => Same(n.Parties.Parties, twin.NationById(n.Id).Parties.Parties)),
            "the same world seeded twice gives the same parties, names and support bit for bit");
    }

    /// <summary>A save from step 4: popularity kept, no parties. Its next review seeds them from what it is.</summary>
    private static void OldSave()
    {
        var c = Mapped(22);
        FillWeek(c);
        var living = Living(c).ToList();
        // What a step-4 save reads into: the new fields at their initial values.
        foreach (var n in living) { n.Parties.Parties = new List<Party>(6); n.Parties.DemandMonths = null; n.Parties.GoverningIdeology = ""; n.Parties.NextPartySerial = 0; n.Parties.LastLifeDay = -1; n.HeadOfGovernmentPartyId = ""; n.HeadOfStatePartyId = ""; }
        var popularity = living.ToDictionary(n => n.Id, n => (float[])n.Parties.Popularity.Clone());
        // Saved with no party lists, read back: the fields come back empty and the world is the same.
        var (b, warning) = Reload(c, "step5-old");
        var kept = b is null ? new List<string>() : Living(b).Where(n => n.Parties.Parties is { Count: > 0 }).Select(n => n.Tag).ToList();
        Check(b is not null && kept.Count == 0 && Living(b).Count() == living.Count,
            $"a save with popularity and no parties loads ({warning}; {Living(b ?? c).Count()} of {living.Count} filled; with parties: {string.Join(" ", kept.Take(5))})");
        var d0 = b.ElapsedDays;
        for (var day = 1; day <= 7; day++) { SetDay(b, d0 + day); PartyPolitics.Tick(b); }
        var bad = new List<string>();
        foreach (var n in Living(b))
        {
            if (!popularity.ContainsKey(n.Id)) continue;
            var ruling = PartyPolitics.RulingOf(n);
            if (ruling is null || ruling.Ideology != n.Ideology || ruling.Platform != n.Government || n.Parties.GoverningIdeology != n.Ideology)
                bad.Add($"{n.Tag}: {ruling?.Ideology}/{ruling?.Platform}");
            else if (n.HeadOfGovernmentPartyId != ruling.Id) bad.Add($"{n.Tag}: head of government's party '{n.HeadOfGovernmentPartyId}'");
        }
        Check(bad.Count == 0, $"its next review seeds every country's parties, the ruling one its ideology and form, and the head of government is of it (I.7) ({string.Join(" | ", bad.Take(4))})");
    }

    // ---- invariants --------------------------------------------------------------------------------

    private static void Invariants()
    {
        var c = Campaign.CreateBootstrap(23);
        FillWeek(c);
        var d0 = c.ElapsedDays;
        var bad = new List<string>();
        var before = (long[])PartyPolitics.Events.Clone();
        var rulingChanges = 0;
        var other = IdeologyCatalog.All.Select(i => i.Id).ToArray();
        for (var day = 1; day <= 730; day++)
        {
            SetDay(c, d0 + day);
            // Now and then a country changes course by SetRegime, as coups and elections do.
            if (day % 61 == 0)
            {
                var n = Living(c).ElementAt(day % Living(c).Count());
                var next = other[(day / 61) % other.Length];
                if (PoliticsCore.SetRegime(c, n, null, next, RegimeCause.Console) == "" && n.Ideology == next) rulingChanges++;
            }
            PartyPolitics.Tick(c);
            foreach (var n in Living(c))
            {
                if (n.Parties is not { Parties: { Count: > 0 } parties } s) continue;
                var cap = Math.Min(c.Defines.PartyMaximum, PoliticsCore.GovernmentOf(n).MaxParties);
                var rulers = parties.Where(p => p.Role == PartyRole.Ruling).ToList();
                var sum = parties.Sum(p => (double)p.Support);
                if (parties.Count > cap) bad.Add($"day {day} {n.Tag}: {parties.Count} > {cap}");
                if (rulers.Count != 1) bad.Add($"day {day} {n.Tag}: {rulers.Count} ruling");
                else if (rulers[0].Ideology != n.Ideology || rulers[0].Status != PartyStatus.Legal) bad.Add($"day {day} {n.Tag}: ruling {rulers[0].Ideology} {rulers[0].Status} under {n.Ideology}");
                if (s.GoverningIdeology != n.Ideology) bad.Add($"day {day} {n.Tag}: governing {s.GoverningIdeology} != {n.Ideology}");
                if (Math.Abs(sum + s.Unrepresented - 1) > 1e-4) bad.Add($"day {day} {n.Tag}: ΣS {sum} + {s.Unrepresented}");
                if (parties.Any(p => p.Role == PartyRole.Wing || !float.IsFinite(p.Support) || p.Support < 0 ||
                                     p.Organisation is < 0f or > 1f || p.Cohesion is < 0f or > 1f))
                    bad.Add($"day {day} {n.Tag}: a wing, or a number out of range");
                if (parties.Select(p => p.Id).Distinct().Count() != parties.Count) bad.Add($"day {day} {n.Tag}: two parties share an id");
                if (bad.Count > 20) break;
            }
            if (bad.Count > 20) break;
        }
        Check(bad.Count == 0, $"every day of two years of passes: at most max_parties, one legal ruling party of the country's ideology, ΣS + nobody = 1, no wings, numbers in range ({string.Join(" | ", bad.Take(4))})");
        var events = PartyPolitics.Events.Zip(before, (a, b) => a - b).ToArray();
        Console.WriteLine("INFO politics step 5: two years of passes on seed 23: " +
                          string.Join(", ", Enum.GetValues<PartyPolitics.PartyEvent>().Select(k => $"{k} {events[(int)k]}")) + $"; {rulingChanges} courses changed");
        Check(events[(int)PartyPolitics.PartyEvent.Founded] > 0 && events[(int)PartyPolitics.PartyEvent.Split] > 0 &&
              events[(int)PartyPolitics.PartyEvent.Dissolved] + events[(int)PartyPolitics.PartyEvent.Merged] > 0,
            "in two years parties are founded and split, and some merge or dissolve");
        Check(rulingChanges > 0 && events[(int)PartyPolitics.PartyEvent.RulingChanged] >= rulingChanges,
            $"each change of course moved the ruling party ({events[(int)PartyPolitics.PartyEvent.RulingChanged]} for {rulingChanges})");
    }

    private static void RoundTrip()
    {
        var c = Mapped(24);
        FillWeek(c);
        Passes(c, 120);
        var (b, _) = Reload(c, "step5");
        Check(b is not null && c.Nations.All(n => Same(n.Parties?.Parties, b.NationById(n.Id).Parties?.Parties)) &&
              CampaignFingerprint.Of(b) == CampaignFingerprint.Of(c),
            "a save comes back with every party bit for bit: ids, names, support, momentum, organisation, cohesion, history, reasons");
        Passes(c, 90);
        Passes(b, 90);
        Check(c.Nations.All(n => Same(n.Parties?.Parties, b.NationById(n.Id).Parties?.Parties)) && CampaignFingerprint.Of(b) == CampaignFingerprint.Of(c),
            "and the loaded world and the one that went on live the next ninety days alike, foundings and splits included");
    }

    // ---- lives, as scenes ---------------------------------------------------------------------------

    /// <summary>A seeded country under a multi-party form, with room for one more party.</summary>
    private static (Campaign C, Nation N) Scene(int seed, string government = null)
    {
        var c = Campaign.CreateBootstrap(seed);
        FillWeek(c);
        var n = Living(c).Where(x => x.Population > 1_000_000 && PoliticsCore.GovernmentOf(x).PartySystem == PartySystemKind.Multi && x.Parties.Parties.Count >= 4)
            .OrderBy(x => x.Id).First();
        // Four parties, so that a scene has room for what it sets up (a seeded country holds as many as it may).
        while (n.Parties.Parties.Count > 4) n.Parties.Parties.Remove(n.Parties.Parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Support).ThenBy(p => p.Id).First());
        if (government is not null) n.Government = government;
        return (c, n);
    }

    /// <summary>Months of life, one every PartyLifeDays, until <paramref name="done"/> or the months run out.</summary>
    private static int LiveUntil(Campaign c, Nation n, Func<bool> done, int months = 40)
    {
        var d0 = c.ElapsedDays;
        for (var m = 1; m <= months; m++)
        {
            SetDay(c, d0 + m * c.Defines.PartyLifeDays);
            PartyPolitics.LiveMonth(c, n);
            if (done()) return m;
        }
        return -1;
    }

    private static void Founding()
    {
        foreach (var government in new[] { (string)null, "absolute_monarchy" })
        {
            var (c, n) = Scene(31, government);
            var parties = n.Parties.Parties;
            var cap = Math.Min(c.Defines.PartyMaximum, PoliticsCore.GovernmentOf(n).MaxParties);
            while (parties.Count >= cap) parties.Remove(parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Support).First());
            var own = parties.Select(p => p.Ideology).ToHashSet();
            var missing = c.PartyIdeologyOrder.Select((id, i) => (id, i)).First(x => !own.Contains(x.id));
            // The people of an ideology without a party: a third of the country.
            var pop = n.Parties.Popularity;
            for (var i = 0; i < pop.Length; i++) pop[i] = i == missing.i ? 0.34f : 0.66f / (pop.Length - 1);
            n.Parties.DemandMonths[missing.i] = (byte)(c.Defines.FoundingMonths - 1);
            var count = parties.Count;
            var lines = c.Chronicle.Entries.Count;
            var month = LiveUntil(c, n, () => parties.Count > count);
            var founded = parties.LastOrDefault();
            Check(month > 0 && founded!.Ideology == missing.id && founded.Support == 0f && founded.FoundedDay == c.ElapsedDays,
                $"{n.Tag} under {n.Government}: a party of {missing.id} is founded after {month} month(s) of a third of the people with nobody to vote for");
            var legal = PoliticsCore.GovernmentOf(n).PartySystem == PartySystemKind.Multi;
            Check(founded.Status == (legal ? PartyStatus.Legal : PartyStatus.Underground),
                $"{(legal ? "a multi-party form admits it" : "a form without competing parties sends it underground")} ({founded.Status})");
            Check(c.Chronicle.Entries.Skip(lines).Any(e => e.Kind == PartyPolitics.FoundedKind && e.ActorId == n.Id && e.Subject == founded.NameKey),
                "the founding is a public line of the chronicle, the party's name its subject");
            Check(n.Parties.DemandMonths[missing.i] == 0, "and the demand is answered");
        }
        // The roll: Escalation.Roll of the seed, the country, the ideology and the day - the same twice.
        var (a, na) = Scene(32);
        var (b, nb) = Scene(32);
        foreach (var (c, n) in new[] { (a, na), (b, nb) })
        {
            var pop = n.Parties.Popularity;
            var own = n.Parties.Parties.Select(p => p.Ideology).ToHashSet();
            var i0 = Array.FindIndex(c.PartyIdeologyOrder, id => !own.Contains(id));
            for (var i = 0; i < pop.Length; i++) pop[i] = i == i0 ? 0.3f : 0.7f / (pop.Length - 1);
        }
        var ma = LiveUntil(a, na, () => na.Parties.Parties.Count > 5, 24);
        var mb = LiveUntil(b, nb, () => nb.Parties.Parties.Count > 5, 24);
        Check(ma == mb && Same(na.Parties.Parties, nb.Parties.Parties), $"the same scene twice founds on the same month, the same party ({ma})");
    }

    private static void Splitting()
    {
        var (c, n) = Scene(33);
        var parties = n.Parties.Parties;
        var party = parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Id).First();
        party.Support = 0.3f;
        foreach (var other in parties.Where(p => p != party)) other.Support = (float)(0.5 / (parties.Count - 1));
        var total = parties.Sum(p => (double)p.Support);
        var lines = c.Chronicle.Entries.Count;
        var splits = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split];
        party.Cohesion = 0.1f;
        var month = LiveUntil(c, n, () =>
        {
            if (PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split] > splits) return true;
            // Nothing founded in the way: the demand is spent each month.
            Array.Clear(n.Parties.DemandMonths);
            party.Cohesion = 0.1f;
            party.Support = 0.3f;
            return false;
        });
        Check(month > 0, $"{n.Tag}: a party at cohesion 0.1 with 30% splits within {month} month(s) (a roll under 0.35 each month)");
        var splinter = parties.Last();
        var share = (1f - 0.1f) * c.Defines.SplitShare;
        Check(MathF.Abs(splinter.Support - 0.3f * share) < 1e-4f && MathF.Abs(party.Support - 0.3f * (1 - share)) < 1e-4f &&
              Math.Abs(parties.Sum(p => (double)p.Support) - total) < 1e-4,
            $"(1 − cohesion) · 0.4 of its support leaves ({splinter.Support:0.000} of 0.3) and none is lost");
        Check(party.Cohesion == c.Defines.SplitCohesionAfter && splinter.Id != party.Id &&
              (splinter.Ideology != party.Ideology || splinter.Platform != party.Platform),
            $"the old party is left at cohesion 0.6, the splinter a new party of {splinter.Ideology} wanting {splinter.Platform}");
        Check(c.Chronicle.Entries.Skip(lines).Any(e => e.Kind == PartyPolitics.SplitKind && e.Subject == splinter.NameKey && e.Place == party.NameKey),
            "the split is a public line naming both");

        // A full house: the splinter takes the place of the weakest party out of power, if that one is small.
        foreach (var small in new[] { true, false })
        {
            var (c2, n2) = Scene(33);
            var all = n2.Parties.Parties;
            var cap = Math.Min(c2.Defines.PartyMaximum, PoliticsCore.GovernmentOf(n2).MaxParties);
            for (var k = 0; all.Count < cap; k++)
                all.Add(new Party { Id = n2.Tag + ".p" + (90 + k), Ideology = all[0].Ideology, Platform = all[0].Platform, NameKey = "party_name.unity_party", Support = 0.1f, Organisation = 0.3f });
            var splitting = all.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Id).First();
            var weakest = all.Last();
            var split0 = PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split];
            bool Set()
            {
                if (PartyPolitics.Events[(int)PartyPolitics.PartyEvent.Split] > split0) return true;
                Array.Clear(n2.Parties.DemandMonths);
                foreach (var p in all) { p.Support = 0.1f; p.Cohesion = 0.7f; }
                splitting.Cohesion = 0.1f;
                splitting.Support = 0.3f;
                if (all.Contains(weakest)) weakest.Support = small ? c2.Defines.SplitRoomSupport * 0.5f : 0.1f;
                return false;
            }
            Set();
            var months = LiveUntil(c2, n2, Set, 24);
            if (small)
                Check(months > 0 && !all.Contains(weakest) && all.Count == cap && all.Last().Id != weakest.Id,
                    $"at the cap of {cap} a split folds the weakest party out of power (under {c2.Defines.SplitRoomSupport:0%}) into its nearest and takes its place (month {months})");
            else
                Check(months < 0 && all.Count == cap && all.Contains(weakest),
                    "with no party that small the split waits");
        }
    }

    private static void Merging()
    {
        var (c, n) = Scene(34);
        var parties = n.Parties.Parties;
        // Two small legal parties out of power, of one ideology and one platform.
        var ideology = parties.First(p => p.Role != PartyRole.Ruling && p.Status == PartyStatus.Legal).Ideology;
        var a = parties.First(p => p.Ideology == ideology);
        foreach (var other in parties) other.Support = 0.15f;
        a.Support = 0.03f; a.Organisation = 0.3f;
        var b = new Party { Id = n.Tag + ".p99", Ideology = ideology, Platform = a.Platform, NameKey = "party_name.unity_party", Support = 0.02f, Organisation = 0.2f };
        parties.Add(b);
        var total = parties.Sum(p => (double)p.Support);
        var lines = c.Chronicle.Entries.Count;
        PartyPolitics.LiveMonth(c, n);
        Check(!parties.Contains(b) && parties.Contains(a) && MathF.Abs(a.Support - 0.05f) < 1e-5f &&
              MathF.Abs(a.Organisation - (0.3f + 0.7f * 0.2f)) < 1e-5f && Math.Abs(parties.Sum(p => (double)p.Support) - total) < 1e-5,
            "two legal parties under 5% wanting one form merge: the larger takes the smaller's support and 70% of its organisation");
        Check(c.Chronicle.Entries.Skip(lines).Any(e => e.Kind == PartyPolitics.MergedKind && e.Subject == b.NameKey && e.Place == a.NameKey),
            "the merger is a line of the chronicle");
        // Not when one of them rules, or the platforms differ.
        var (c2, n2) = Scene(34);
        var ruling = PartyPolitics.RulingOf(n2);
        foreach (var other in n2.Parties.Parties) other.Support = 0.15f;
        ruling.Support = 0.03f;
        var small = new Party { Id = n2.Tag + ".p98", Ideology = ruling.Ideology, Platform = ruling.Platform, NameKey = "party_name.unity_party", Support = 0.02f };
        n2.Parties.Parties.Add(small);
        PartyPolitics.LiveMonth(c2, n2);
        Check(n2.Parties.Parties.Contains(small) && n2.Parties.Parties.Contains(ruling) && ruling.Support == 0.03f,
            "the ruling party takes nobody in, however small and close");
    }

    private static void Dissolving()
    {
        var (c, n) = Scene(35);
        var parties = n.Parties.Parties;
        var weak = parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Id).First();
        // The others too large to merge with it, so that only the year decides.
        foreach (var other in parties.Where(p => p != weak)) other.Support = 0.15f;
        weak.Support = 0.004f;
        weak.WeakMonths = c.Defines.DissolveMonths - 2;
        var total = parties.Sum(p => (double)p.Support);
        PartyPolitics.LiveMonth(c, n);
        Check(parties.Contains(weak) && weak.WeakMonths == c.Defines.DissolveMonths - 1, "eleven months under 1% is not yet a year");
        PartyPolitics.LiveMonth(c, n);
        Check(!parties.Contains(weak) && Math.Abs(parties.Sum(p => (double)p.Support) - total) < 1e-5,
            "the twelfth dissolves it, its support passing to the party nearest in ideology");
        var ruling = PartyPolitics.RulingOf(n);
        ruling.Support = 0.004f;
        ruling.WeakMonths = 50;
        PartyPolitics.LiveMonth(c, n);
        Check(parties.Contains(ruling), "the ruling party never dissolves");
    }

    private static void Capping()
    {
        var (c, n) = Scene(36);
        c.Defines.PartyMaximum = 2;
        var d0 = c.ElapsedDays;
        for (var day = 1; day <= 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        Check(Living(c).All(x => x.Parties.Parties.Count <= 2 && x.Parties.Parties.Count(p => p.Role == PartyRole.Ruling) == 1),
            "with PartyMaximum 2 every country is cut to two parties at its next review, the ruling one kept");
        c.Defines.PartyMaximum = 6;
        PoliticsCore.SetRegime(c, n, "military_junta", null, RegimeCause.Console);
        Check(n.Parties.Parties.Count <= GovernmentCatalog.Of("military_junta").MaxParties &&
              n.Parties.Parties.Where(p => p.Role != PartyRole.Ruling).All(p => p.Status == PartyStatus.Underground),
            "a junta holds at most its max_parties, and the opposition goes underground the day the form changes");
    }

    private static void RegimeFollows()
    {
        var (c, n) = Scene(37);
        var parties = n.Parties.Parties;
        var old = PartyPolitics.RulingOf(n);
        var oldCohesion = old.Cohesion;
        var target = parties.First(p => p.Role != PartyRole.Ruling && p.Status == PartyStatus.Legal);
        Check(PoliticsCore.SetRegime(c, n, null, target.Ideology, RegimeCause.Election) == "" && PartyPolitics.RulingOf(n) == target &&
              target.RulingSinceDay == c.ElapsedDays && n.Parties.GoverningIdeology == target.Ideology,
            $"a change of course to {target.Ideology} puts that ideology's party in power the same day");
        Check(old.Role == PartyRole.Opposition && MathF.Abs(old.Cohesion - (oldCohesion - c.Defines.CohesionLeaveGovernment)) < 1e-5f,
            "the party that fell loses 0.1 cohesion and goes into opposition");
        var missing = c.PartyIdeologyOrder.First(id => parties.All(p => p.Ideology != id));
        var count = parties.Count;
        PoliticsCore.SetRegime(c, n, null, missing, RegimeCause.Coup);
        var founded = PartyPolitics.RulingOf(n);
        Check(founded.Ideology == missing && founded.Platform == n.Government && parties.Count <= Math.Max(count, 6) &&
              parties.Count(p => p.Role == PartyRole.Ruling) == 1,
            $"a coup to {missing}, which has no party, founds the regime's own party (making room if it must)");
        Check(PoliticsCore.SetRegime(c, n, null, target.Ideology, RegimeCause.Console, partyId: target.Id) == "" && PartyPolitics.RulingOf(n) == target,
            "SetRegime with a party named puts that party in power");
    }

    private static void Names()
    {
        var c = Campaign.CreateBootstrap(38);
        FillWeek(c);
        Passes(c, 365);
        var bad = Living(c).Where(n => n.Parties.Parties.Select(p => p.NameKey).Distinct().Count() != n.Parties.Parties.Count)
            .Select(n => n.Tag + ": " + string.Join(", ", n.Parties.Parties.Select(p => p.NameKey))).ToList();
        Check(bad.Count == 0, $"no two parties of a country bear one name ({string.Join(" | ", bad.Take(2))})");
        var real = Living(c).SelectMany(n => n.Parties.Parties).Where(p => p.NameKey.Contains(".real.")).ToList();
        Check(real.Count == 0, "with the option off, no party bears a real party's name");
        var distinct = Living(c).SelectMany(n => n.Parties.Parties).Select(p => p.NameKey).Distinct().Count();
        Check(distinct >= 20, $"the names vary: {distinct} distinct names across the world");

        // The option on: a real party's template names a new party of its ideology in its country.
        var (c2, _) = Scene(39);
        c2.Defines.RealPartyNames = true;
        var gbr = c2.Nations.First(x => x.Tag == "GBR");
        // A real British party of an ideology Britain is not ruled by.
        var template = PartyCatalog.Templates.First(t => t.Real && t.Countries.Contains("GBR") && t.Ideology != gbr.Ideology);
        foreach (var p in gbr.Parties.Parties.Where(p => p.Ideology == template.Ideology && p.Role != PartyRole.Ruling).ToList()) gbr.Parties.Parties.Remove(p);
        while (gbr.Parties.Parties.Count >= 6) gbr.Parties.Parties.Remove(gbr.Parties.Parties.Last(p => p.Role != PartyRole.Ruling));
        var i = Array.IndexOf(c2.PartyIdeologyOrder, template.Ideology);
        var pop = gbr.Parties.Popularity;
        for (var k = 0; k < pop.Length; k++) pop[k] = k == i ? 0.4f : 0.6f / (pop.Length - 1);
        LiveUntil(c2, gbr, () => gbr.Parties.Parties.Any(p => p.Ideology == template.Ideology));
        var named = gbr.Parties.Parties.FirstOrDefault(p => p.Ideology == template.Ideology);
        Check(named is not null && named.NameKey == template.Names[0] && named.Template == template.Id,
            $"with the option on, a party of {template.Ideology} founded in Britain is named from its real template ({named?.NameKey})");
    }

    // ---- reasons, growth, switch, garbage, fingerprint, interface ----------------------------------

    private static void Reasons()
    {
        var c = Campaign.CreateBootstrap(41);
        FillWeek(c);
        Passes(c, 14);
        var n = Living(c).Where(x => x.Population > 1_000_000 && x.Parties.Parties.Count >= 3).OrderBy(x => x.Id).First();
        var party = n.Parties.Parties.Where(p => p.Role != PartyRole.Ruling).OrderBy(p => p.Id).First();
        var i = Array.IndexOf(c.PartyIdeologyOrder, party.Ideology);
        n.Parties.Shock[i] += 0.15f;
        var reviewed = n.Parties.LastReviewDay;
        var d0 = c.ElapsedDays;
        for (var day = 1; day <= 7 && n.Parties.LastReviewDay == reviewed; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        Check(party.CauseKind1 == PartyCause.Shock && party.CauseValue1 > 0f,
            $"{n.Tag}: a push of 0.15 to {party.Ideology} names `events` first for its party, upwards ({party.CauseKind1} {party.CauseValue1:+0.000;-0.000}, then {party.CauseKind2})");
        Check(Living(c).SelectMany(x => x.Parties.Parties).Count(p => p.CauseKind1 != PartyCause.None) > 100,
            "after two weeks most parties carry a reason");
        Check(Living(c).SelectMany(x => x.Parties.Parties).All(p => p.History.Length == 12),
            "each party keeps twelve months of history");
    }

    private static void Growth()
    {
        var (c, n) = Scene(42);
        var party = n.Parties.Parties.Where(p => p.Role != PartyRole.Ruling && p.Status == PartyStatus.Legal)
            .OrderBy(p => p.Platform == n.Government ? 1 : 0).ThenBy(p => p.Id).First();
        var pressure = n.Parties.RegimePressure;
        var support = party.Support;
        party.Status = PartyStatus.Banned;
        party.Organisation = 0.5f;
        // The week it is banned: its support falls a wave's step, and what is left presses in full,
        // where as a legal party (1 − consent) of it did.
        var reviewed = n.Parties.LastReviewDay;
        var d0 = c.ElapsedDays;
        var day = 0;
        while (n.Parties.LastReviewDay == reviewed && day < 7) { day++; SetDay(c, d0 + day); PartyPolitics.Tick(c); }
        Check(party.Support < support, $"a banned party's support falls at its next review ({support:0.000} → {party.Support:0.000})");
        if (party.Platform != n.Government && PoliticsCore.GovernmentOf(n).Consent > 0.5f)
            Check(n.Parties.RegimePressure > pressure,
                $"and what is left of it presses on the regime in full, where a legal party's goes to the polls (pressure {pressure:0.0000} → {n.Parties.RegimePressure:0.0000})");
        for (var more = 1; more <= 21; more++) { SetDay(c, d0 + day + more); PartyPolitics.Tick(c); }
        Check(party.Status == PartyStatus.Banned && party.Organisation < 0.5f - 3 * c.Defines.OrganisationBanned + 0.05f,
            $"a banned party stays banned and loses organisation ({party.Organisation:0.000} after four weeks)");
        var ruling = PartyPolitics.RulingOf(n);
        Check(ruling.Organisation > 0.05f && n.Parties.Parties.All(p => p.Organisation >= c.Defines.OrganisationFloor),
            "no party falls under the floor of organisation");
    }

    private static void Switch()
    {
        var c = Campaign.CreateBootstrap(43);
        FillWeek(c);
        c.FeatureOverrides["parties"] = false;
        var before = c.Nations.Where(n => n.Parties?.Parties is not null).ToDictionary(n => n.Id, n => Json(n.Parties.Parties));
        var n0 = Living(c).First();
        PoliticsCore.SetRegime(c, n0, null, c.PartyIdeologyOrder.First(id => id != n0.Ideology), RegimeCause.Console);
        Passes(c, 60);
        Check(c.Nations.Where(n => before.ContainsKey(n.Id)).All(n => Json(n.Parties.Parties) == before[n.Id]),
            "with the `parties` switch off no party moves, and a SetRegime moves none");
        c.FeatureOverrides.Remove("parties");
        Passes(c, 7);
        Check(PartyPolitics.RulingOf(n0)?.Ideology == n0.Ideology, "switched on again, the next review puts the country's ideology in power");
    }

    private static void Garbage()
    {
        var c = Campaign.CreateBootstrap(44);
        FillWeek(c);
        Passes(c, 120);
        var d0 = c.ElapsedDays;
        long bytes = 0;
        var days = 0;
        for (var day = 1; day <= 56; day++)
        {
            SetDay(c, d0 + day);
            var life = (d0 + day) % 7;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var events = PartyPolitics.Events.Sum();
            PartyPolitics.Tick(c);
            // A founding or a split makes its strings and a chronicle line: those days are not steady.
            if (PartyPolitics.Events.Sum() != events) continue;
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            days++;
            _ = life;
        }
        var perDay = bytes / (double)Math.Max(1, days);
        Check(days > 20 && perDay <= 256, $"no steady garbage with the parties: {perDay:0} bytes a day over {days} days without a founding, split, merger or dissolution");
    }

    private static void Fingerprint()
    {
        var c = Campaign.CreateBootstrap(45);
        FillWeek(c);
        var print = CampaignFingerprint.Of(c);
        var party = Living(c).First().Parties.Parties[0];
        var keep = party.Support;
        party.Support = keep + 0.002f;
        Check(CampaignFingerprint.Of(c) != print, "a party's support counts to 0.001");
        party.Support = keep;
        var name = party.NameKey;
        party.NameKey = "party_name.unity_party_probe";
        Check(CampaignFingerprint.Of(c) != print, "and its name");
        party.NameKey = name;
        party.Role = party.Role == PartyRole.Ruling ? PartyRole.Opposition : PartyRole.Ruling;
        Check(CampaignFingerprint.Of(c) != print, "and who rules");
        party.Role = party.Role == PartyRole.Ruling ? PartyRole.Opposition : PartyRole.Ruling;
        Check(CampaignFingerprint.Of(c) == print, "restored, the same number");
        var withoutAll = CampaignFingerprint.Of(c, true, parties: false);
        var lists = Living(c).ToDictionary(n => n.Id, n => n.Parties.Parties);
        foreach (var n in Living(c)) n.Parties.Parties = new List<Party>();
        var bare = CampaignFingerprint.Of(c);
        var bareWithoutAll = CampaignFingerprint.Of(c, true, parties: false);
        foreach (var n in Living(c)) n.Parties.Parties = lists[n.Id];
        Check(bare != print && bareWithoutAll == withoutAll && CampaignFingerprint.Of(c) == print,
            "a country with no parties yet (a step-4 save) mixes only its popularity; `parties: false` leaves the parties out too");
    }

    private static void Interface()
    {
        var root = FindScriptsRoot();
        var dossier = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountryDossierView.cs"));
        var telemetry = File.ReadAllText(Path.Combine(root, "ui", "Shell", "ShellCountryTelemetryView.cs"));
        var society = Regex.Match(dossier, @"public static void PopulateSociety\(.*?\n    }", RegexOptions.Singleline).Value;
        var rows = Regex.Match(telemetry, @"internal static void AddPartyRows\(.*?\n    }", RegexOptions.Singleline).Value;
        var row = Regex.Match(telemetry, @"private static VBoxContainer PartyRow\(.*?\n    }", RegexOptions.Singleline).Value;
        Check(society.Contains("ShellCountryTelemetryView.AddPartyRows(ctx, cabCard, world, nation)") &&
              society.IndexOf("AddPartyRows", StringComparison.Ordinal) > society.IndexOf("AddPopularityBar", StringComparison.Ordinal),
            "the Society tab lists the parties in the government card, under the popularity bar (no new window)");
        Check(Regex.Matches(rows, @"new Button\b").Count == 1 && !row.Contains("new Button") && rows.Contains("i < 3 || _allParties"),
            "three parties at rest and one button, «All», for the rest: rows open their reasons in place and are not buttons");
        Check(rows.Contains("clip: true, expand: true") && row.Contains("clip: true, expand: true") && row.Contains("ClipContents = true") &&
              !Regex.IsMatch(rows + row, @"new Color\("),
            "every text is clipped to the card, so a name of 28 letters fits a phone's 600 px; no raw colour");
        Check(row.Contains("PlayerCanInspect") || rows.Contains("PlayerCanInspect"),
            "underground and banned parties of a country the player cannot inspect show a range");
        var game = Path.Combine(Directory.GetParent(root)!.FullName, "game", "localization");
        var keys = new[] { "shell.parties", "shell.parties_hint", "shell.parties_all", "shell.parties_fewer", "shell.party_ruling",
            "shell.party_underground", "shell.party_banned", "shell.party_details", "shell.party_reasons", "shell.party_no_reasons",
            "shell.party_unrepresented", "shell.party_month", "shell.party_range", "chronicle.party_founded", "chronicle.party_split",
            "chronicle.party_merged", "chronicle.party_dissolved" }
            .Concat(Enum.GetValues<PartyCause>().Where(k => k != PartyCause.None).Select(k => "party_cause." + k.ToString().ToLowerInvariant()))
            .ToList();
        foreach (var language in new[] { "english", "russian" })
        {
            var table = Table(Path.Combine(game, language, "zz_490_parties.json"));
            var missing = keys.Where(k => !table.ContainsKey(k)).ToList();
            Check(missing.Count == 0, $"{language}: the parties' interface, chronicle and reasons are translated ({string.Join(", ", missing)})");
        }
        var russian = File.ReadAllText(Path.Combine(game, "russian", "zz_490_parties.json"));
        Check(!Regex.IsMatch(russian, @"\b(Вы|Вас|Вам|Ваш\w*|вы|вас|вам|ваш\w*)\b") && russian.Contains("Нажми"),
            "the Russian text says «ты» to the player, never «вы»");
        var news = File.ReadAllText(Path.Combine(Directory.GetParent(root)!.FullName, "game", "common", "news", "45_parties.json"));
        Check(news.Contains("\"party_split\": 2") && news.Contains("\"party_founded\": 1") && news.Contains("\"party_merged\": 0"),
            "the news ranks a split for the rail, a founding for the country, mergers and dissolutions for the chronicle (I.5)");
    }

    // ---- the world outside the parties --------------------------------------------------------------

    /// <summary>
    /// Party life writes public chronicle lines, and the chronicle keeps only its last 2048: a reader
    /// that counted on it would move with every party line (the step-5 review found the movements'
    /// crackdowns did, from day 90). The world outside the parties is the same with and without party
    /// life, and with the mandate switch off it is step 4's world, the fingerprints of seed 1 to the bit.
    /// </summary>
    // Shared with the party-free, four-switch projection in FingerprintPartsTests.
    internal const ulong StepFourDay30 = 3720516864081587162UL;

    private static void WorldUntouched()
    {
        var life = Mapped(1);
        var still = Mapped(1);
        still.Defines.PartyLifeDays = 1_000_000;
        // From step 6 party life reaches the world on purpose, through the seats: a split carries
        // seats out of the government, the chamber reads them, a coalition is mended on a promise.
        // What this holds is step 5's own claim - founding, splitting, merging and dissolving touch
        // nothing else - so both worlds run with elections from parties and the player's politics
        // as before step 6.
        foreach (var w in new[] { life, still })
        {
            w.Defines.PartyElections = false;
            w.Defines.PoliticsStrikesPlayers = false;
        }
        life.IsPaused = still.IsPaused = false;
        var bad = new List<string>();
        for (var day = 1; day <= 150; day++)
        {
            life.TickDay();
            still.TickDay();
            if (day % 30 != 0) continue;
            var a = CampaignFingerprint.Of(life, longCampaignClock: true, parties: false);
            var b = CampaignFingerprint.Of(still, longCampaignClock: true, parties: false);
            if (a != b) bad.Add($"day {day}: {a} against {b}");
        }
        var lines = life.Chronicle.Entries.Count(e => e.Kind is PartyPolitics.FoundedKind or PartyPolitics.SplitKind or PartyPolitics.MergedKind or PartyPolitics.DissolvedKind);
        Check(lines > 0 && life.Chronicle.Entries.Count == WorldChronicle.Capacity,
            $"in 150 days of seed 1 the chronicle is full and holds {lines} lines of party life");
        Check(bad.Count == 0, $"the world outside the parties is the same with party life and without it at days 30, 60, 90, 120 and 150 ({string.Join(" | ", bad.Take(3))})");

        // Seed 1 with the step-4 switches on the current economy and service rules.
        // Day 90 first changed with army homecoming. Both projections are recorded in
        // Tools/SimBench/reference/archive/2026-12-20-pre-homecoming. Keep the paired test above.
        var step4 = new Dictionary<int, ulong>
        {
            [30] = StepFourDay30, [60] = 15633686537245736132UL, [90] = 7673150781093357536UL
        };
        var before = Mapped(1);
        before.Defines.MandateFromPopularity = false;
        before.Defines.PartyElections = false;
        before.Defines.PoliticsStrikesPlayers = false;
        // Step 4's world had no foreign sway either (step 9 of the influence design).
        before.Defines.ForeignSwayEnabled = false;
        before.IsPaused = false;
        var off = new List<string>();
        for (var day = 1; day <= 90; day++)
        {
            before.TickDay();
            if (before.SimulationFault.Length > 0 || before.ElapsedDays != day)
                throw new Exception($"politics step 5: stopped on day {day}: {before.SimulationFault}");
            if (step4.TryGetValue(day, out var expected) && CampaignFingerprint.Of(before, longCampaignClock: true, parties: false) is var got && got != expected)
                off.Add($"day {day}: {got} against {expected}");
        }
        Check(off.Count == 0, $"with MandateFromPopularity, elections from parties and the player's same politics off, the world outside the parties matches the step-4 projection at days 30, 60 and 90 ({string.Join(" | ", off)})");
    }

    /// <summary>A host, a movement following in two of its regions, and nothing else (as MovementVoiceTests builds it).</summary>
    private static (Campaign C, Nation Host, Nation Movement) MovementScene(int seed)
    {
        var c = new Campaign(seed);
        var host = new Nation { Id = 0, MapIndex = 1, Tag = "FRA", Name = "France", Population = 1_000_000, Ideology = "liberalism", Government = "parliamentary_republic" };
        var movement = new Nation
        {
            Id = 1, MapIndex = 2, Tag = "LGE", Name = "The League", Population = 10_000,
            Movement = new MovementState { Id = "league", Landless = true, Legitimacy = 0.05f, Militancy = 0.35f }
        };
        movement.Movement.Support[5] = 0.8f;
        movement.Movement.Support[6] = 0.2f;
        c.Nations.Add(host);
        c.Nations.Add(movement);
        c.States.Add(new ScenarioState { MapIndex = 5, NationMapIndex = 1, Id = "lyon", Name = "Lyon", Population = 200_000, Radicalism = 0.9f, Literacy = 0.6f, Stability = 0.4f });
        c.States.Add(new ScenarioState { MapIndex = 6, NationMapIndex = 1, Id = "paris", Name = "Paris", Population = 2_000_000, Radicalism = 0.1f, Literacy = 0.95f, Stability = 0.8f });
        return (c, host, movement);
    }

    private static void Crackdowns()
    {
        var (c, host, movement) = MovementScene(46);
        MovementMethods.RememberCrackdown(c, movement.Movement);
        c.Chronicle.Record(c, "movement_crackdown", host.Id, movement.Id);
        for (var k = 0; k < WorldChronicle.Capacity + 64; k++) c.Chronicle.Record(c, PartyPolitics.FoundedKind, host.Id, -1, "party_name.unity_party");
        Check(c.Chronicle.Entries.All(e => e.Kind != "movement_crackdown") && MovementMethods.CrackdownsWithinYear(c, movement.Movement) == 1,
            "a crackdown pushed out of the chronicle by 2,100 other lines still counts for the movement");
        SetDay(c, c.ElapsedDays + 366);
        Check(MovementMethods.CrackdownsWithinYear(c, movement.Movement) == 0, "a year and a day later it no longer does");

        // A save from before: nothing remembered, the year's lines in the chronicle.
        var (old, oldHost, target) = MovementScene(46);
        old.Chronicle.Record(old, "movement_crackdown", oldHost.Id, target.Id);
        old.Chronicle.Record(old, "movement_crackdown", oldHost.Id, target.Id);
        MovementMethods.RestoreCrackdowns(old);
        var restored = MovementMethods.CrackdownsWithinYear(old, target.Movement);
        MovementMethods.RestoreCrackdowns(old);
        Check(restored == 2 && MovementMethods.CrackdownsWithinYear(old, target.Movement) == 2,
            "an old save takes the year's crackdowns from its chronicle once, and a second load adds none");
    }

    private static void ChronicleText()
    {
        var c = Campaign.CreateBootstrap(47);
        FillWeek(c);
        var n = Living(c).First(x => x.Parties.Parties.Count >= 2);
        var a = n.Parties.Parties[0];
        var b = n.Parties.Parties[^1];
        c.Chronicle.Record(c, PartyPolitics.FoundedKind, n.Id, -1, a.NameKey);
        c.Chronicle.Record(c, PartyPolitics.SplitKind, n.Id, -1, b.NameKey, a.NameKey);
        var lines = CampaignChronicle.Read(c, n).Take(2).ToList();
        Check(lines.Count == 2 && lines.All(l => !l.Text.Contains("party_name.", StringComparison.Ordinal)) &&
              lines.Any(l => l.Text.Contains(Loc.Get(a.NameKey), StringComparison.Ordinal)),
            $"a party's line in the country's chronicle names it in words, never by its key ({lines.FirstOrDefault().Text})");
    }

    private static void Office()
    {
        var c = Campaign.CreateBootstrap(48);
        FillWeek(c);
        var living = Living(c).ToList();
        var bad = living.Where(n => PartyPolitics.RulingOf(n) is not { } ruling || n.HeadOfGovernmentPartyId != ruling.Id ||
                                    n.HeadOfStatePartyId != (Rulers.HasDualExecutive(n) ? "" : ruling.Id))
            .Select(n => $"{n.Tag}: {n.HeadOfGovernmentPartyId}/{n.HeadOfStatePartyId}").ToList();
        Check(bad.Count == 0 && living.Any(Rulers.HasDualExecutive) && living.Any(n => !Rulers.HasDualExecutive(n)),
            $"seeding names the ruling party as the head of government's, and the head of state's where one person holds both offices (I.7) ({string.Join(" | ", bad.Take(3))})");
        var (c2, n2) = Scene(48);
        var next = n2.Parties.Parties.First(p => p.Role != PartyRole.Ruling && p.Status == PartyStatus.Legal && p.Ideology != n2.Ideology);
        PoliticsCore.SetRegime(c2, n2, null, next.Ideology, RegimeCause.Election);
        Check(PartyPolitics.RulingOf(n2) == next && n2.HeadOfGovernmentPartyId == next.Id,
            "a change of course moves the head of government's party with the ruling party");
        CheckPartyLeaderReadout(FindScriptsRoot());
    }

    private static void CheckPartyLeaderReadout(string scripts)
    {
        var view = File.ReadAllText(Path.Combine(scripts, "ui", "Shell", "ShellCountryTelemetryView.cs"));
        var office = File.ReadAllText(Path.Combine(scripts, "ui", "OfficeReadout.cs"));
        var localization = Path.Combine(Directory.GetParent(scripts)!.FullName, "game", "localization");
        Check(view.Contains("nation.HeadOfGovernmentPartyId == party.Id", StringComparison.Ordinal) &&
              view.Contains("new OfficeReadout(world, nation, ruler).Party", StringComparison.Ordinal),
            "a party's open row uses its own ruler's office");
        Check(office.Contains("Loc.Format(\"shell.party_leader\", Title, Name)", StringComparison.Ordinal),
            "a personal office names the ruler and title");
        Check(office.Contains("Loc.Format(\"shell.party_leader\", Representative, \"· \" + Body)", StringComparison.Ordinal),
            "a collective office identifies the representative's governing body");
        Check(new[] { "english", "russian" }.All(l => Table(Path.Combine(localization, l, "zz_490_parties.json")).ContainsKey("shell.party_leader")),
            "a party's open row names the ruler who comes from it (I.1), in both languages");
    }

    private static void MandateSwitch()
    {
        var c = Campaign.CreateBootstrap(49);
        var unseen = c.Nations.First(n => n.Population > 0 && n.Movement is null && IdeologyCatalog.Knows(n.Ideology));
        var instant = PoliticalMood.Mandate(c, unseen);
        c.Defines.MandateFromPopularity = false;
        Check(MathF.Abs(PoliticalMood.Mandate(c, unseen) - instant) < 1e-6f, "before its first review a country's mandate is today's share either way");
        c.Defines.MandateFromPopularity = true;
        FillWeek(c);
        // A month of reviews, so the kept popularity has moved off the share it was filled from.
        Passes(c, 28);
        var countries = Living(c).Where(n => IdeologyCatalog.Knows(n.Ideology)).ToList();
        var kept = countries.Where(n => PoliticalMood.Mandate(c, n) != PartyPolitics.PopularityOf(c, n, n.Ideology)).Select(n => n.Tag).ToList();
        c.Defines.MandateFromPopularity = false;
        var moved = countries.Count(n => PoliticalMood.Mandate(c, n) != PartyPolitics.PopularityOf(c, n, n.Ideology));
        Check(kept.Count == 0 && moved > countries.Count / 2,
            $"with MandateFromPopularity the mandate is the kept popularity of the governing ideology; off, today's share ({moved} of {countries.Count} differ) ({string.Join(" ", kept.Take(5))})");
    }

    private static void MovementBar()
    {
        var (c, _, movement) = MovementScene(50);
        var print = CampaignFingerprint.Of(c);
        var shares = PartyPolitics.MovementIdeologies(c, movement);
        Check(shares.Count == IdeologyCatalog.All.Count && MathF.Abs(shares.Sum(x => x.Share) - 1f) < 1e-3f &&
              shares.Zip(shares.Skip(1)).All(x => x.First.Share >= x.Second.Share) && CampaignFingerprint.Of(c) == print,
            $"{movement.Tag}: its followers' ideologies are the regions' shares weighted by its followers, sum 1, largest first, read without moving the world ({shares[0].Ideology.Id} {shares[0].Share:0.00})");
        var root = FindScriptsRoot();
        var ui = File.ReadAllText(Path.Combine(root, "ui", "MovementUI.cs"));
        var bar = Regex.Match(ui, @"private void MovementIdeologyBar\(.*?\n    }", RegexOptions.Singleline).Value;
        Check(ui.IndexOf("MovementIdeologyBar(nation);", StringComparison.Ordinal) > ui.IndexOf("MovementHeading(\"ITS FOLLOWING\")", StringComparison.Ordinal) &&
              bar.Length > 0 && !bar.Contains("new Button") && bar.Contains("ExpandFill") && bar.Contains("Ellipsed("),
            "the movement's panel shows the bar under its following: no button, stretched to the panel, names cut to it");
        var game = Path.Combine(Directory.GetParent(root)!.FullName, "game", "localization");
        foreach (var language in new[] { "english", "russian" })
        {
            var table = Table(Path.Combine(game, language, "100_movements.json"));
            Check(table.ContainsKey("Its followers' ideologies") && table.Keys.Any(k => k.StartsWith("What the people who follow it think", StringComparison.Ordinal)),
                $"{language}: the bar's words are translated");
        }
    }

    // ---- helpers ------------------------------------------------------------------------------------

    /// <summary>Saved to a file and read back, as a player's save is.</summary>
    private static (Campaign Loaded, string Warning) Reload(Campaign c, string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-parties-" + Guid.NewGuid().ToString("N"));
        try
        {
            SaveSystem.Save(folder, name, c, "tests");
            var loaded = SaveSystem.Load(folder, name, "tests");
            return (loaded.Campaign, loaded.Warning ?? "");
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static Campaign Mapped(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message))
            throw new Exception(message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            map.AttachHydrology(hydrology);
        c.AttachProvinceTopology(map);
        return c;
    }

    private static IEnumerable<Nation> Living(Campaign c) =>
        c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null && n.Parties is { Initialized: true });

    private static string Json(List<Party> parties) =>
        parties is null ? "null" : JsonSerializer.Serialize(parties, new JsonSerializerOptions { IncludeFields = true });

    private static bool Same(List<Party> a, List<Party> b) => Json(a) == Json(b);

    private static void Passes(Campaign c, int days)
    {
        var d0 = c.ElapsedDays;
        for (var day = 1; day <= days; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
    }

    private static void FillWeek(Campaign c)
    {
        var d0 = c.ElapsedDays;
        for (var day = 0; day < 7; day++) { SetDay(c, d0 + day); PartyPolitics.Tick(c); }
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static string FindScriptsRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Scripts");
                if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
            }
        throw new Exception("Scripts/ not found from the test's working directory");
    }
}
