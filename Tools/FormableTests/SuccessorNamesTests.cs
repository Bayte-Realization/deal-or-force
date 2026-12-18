using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class SuccessorNamesTests
{
    [TestSuite("--successor-names-only", IncludeInDefaultRun = false,
        Description = "New officeholder name weights, saved identities, cohort stability, mods and deterministic sampling.")]
    public static void Run()
    {
        Rulers.ResetCatalog();
        try
        {
            var c = new Campaign(20261218) { ScenarioId = "2024" };
            var n = new Nation { Id = 0, MapIndex = 41, Tag = "ZZQ", Name = "Test",
                Government = "parliamentary_republic", DeclaredCulture = "russian", Population = 1000000 };
            c.Nations.Add(n);
            Rulers.Found(c);
            var baseline = CampaignFingerprint.Of(c);
            var random = c.Random.State;
            foreach (var role in new[] { NewOffice.State, NewOffice.Government, NewOffice.Candidate })
                Sample(c, n, role, role == NewOffice.State ? .06f : .10f);
            Check(CampaignFingerprint.Of(c) == baseline && c.Random.State == random, "previews preserve fingerprint and RNG");

            var opening = Rulers.HeadOfState(c, n).Name;
            var oldName = Rulers.GenerateName(n, 123, true, c.Seed, c);
            c.ScenarioId = "mod_world";
            Check(Rulers.NewOfficeName(c, n, 123, NewOffice.State) == oldName, "unlisted world keeps original generator");
            c.ScenarioId = "2024";
            n.Government = "mod_council";
            Check(Rulers.NewOfficeName(c, n, 123, NewOffice.State) == oldName, "unlisted government keeps original generator");
            n.Government = "parliamentary_republic";
            c.ScenarioId = "1619";
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            c.ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "confessional" };
            LateModernEra.Start(c);
            Sample(c, n, NewOffice.Candidate, .0025f);

            c.ScenarioId = "1986";
            c.HistoricalEra = null;
            c.ScenarioMeta = new() { EraSet = "late_modern", Era = "late_cold_war" };
            c.Date = new GameDate(1986, 1, 1);
            LateModernEra.Start(c);
            var slate = Rulers.CandidatePool(c, n, 24).Select(p => p.Name).ToArray();
            Check(slate.Length == 24, "full candidate slate");
            foreach (var day in new[] { 0, 364, 728 })
            {
                typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
                var date = new HistoricalDate(1986, 1, 1).AddDays(day);
                c.Date = new GameDate(date.Year, date.Month, date.Day);
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(1, 0, day, 0, 0));
                var expected = day == 0 ? .04f : day == 364 ? .055f : .07f;
                Check(SuccessorNames.Weight(c, n, NewOffice.Government) is float w && Math.Abs(w - expected) < .000001f,
                    "live office blend at day " + day);
                Check(Rulers.CandidatePool(c, n, 24).Select(p => p.Name).SequenceEqual(slate), "stable cohort through transition");
                Check(Rulers.HeadOfState(c, n).Name == opening, "implicit opening name is stable");
            }
            Check(c.Random.State == random, "era and cohort reads consume no RNG");

            c.ScenarioId = "2024";
            c.HistoricalEra = null;
            c.ScenarioMeta = null;
            foreach (var tag in new[] { "PAP", "VAT" })
            {
                var office = new Nation { Tag = tag, Government = "theocracy" };
                Check(SuccessorNames.Weight(c, office, NewOffice.State) == 0f, "pontifical office " + tag);
                office.Government = "presidential_republic";
                Check(SuccessorNames.Weight(c, office, NewOffice.State) == .13f, "institution follows its form of government");
            }
            using var patch = JsonDocument.Parse("""
                {"successor_names":{"profiles":{"test":{"multipolar":1}},
                 "offices":{"parliamentary_republic":{"head_of_state":"test"},
                            "absolute_monarchy":{"head_of_state":"test"}}}}
                """);
            var errors = new List<string>();
            Rulers.MergeCommon(patch.RootElement, errors);
            Check(errors.Count == 0 && SuccessorNames.Weight(c, n, NewOffice.State) == 1f &&
                SuccessorNames.Weight(c, n, NewOffice.Government) == .10f, "role-specific mod override");
            var forced = Expected(c, n, 3, true, true);
            Check(Rulers.NewOfficeName(c, n, 3, NewOffice.State) == forced, "mod controls new names");
            Check(Rulers.GenerateName(n, 123, true, c.Seed, c) == oldName, "generic draws unaffected");
            using var author = JsonDocument.Parse("""{"ZZQ":{"head_of_state":"Named person","state_age":52}}""");
            Rulers.MergeHistory(author.RootElement);
            Check(Rulers.HeadOfState(c, n).Name == "Named person", "authored identity takes priority");
            n.HeadOfStateName = "Saved person";
            Check(Rulers.HeadOfState(c, n).Name == "Saved person", "saved identity takes priority");
            n.Government = "absolute_monarchy";
            Check(Rulers.NewOfficeName(c, n, 3, NewOffice.State) == forced, "neutral crown can use a profile");
            n.Tag = "GBR";
            Check(Rulers.NewOfficeName(c, n, 3, NewOffice.State) == Rulers.GenerateName(n, 3, true, c.Seed, c),
                "gender-specific crown title retains its former convention");
        }
        finally { Rulers.ResetCatalog(); }
    }

    private static void Sample(Campaign c, Nation n, NewOffice role, float value)
    {
        Check(SuccessorNames.Weight(c, n, role) == value, "profile loaded for " + role);
        const int trials = 32768;
        int women = 0;
        for (int serial = 1; serial <= trials; serial++)
        {
            var draw = SuccessorNames.Draw(c, n, serial, role, value);
            if (draw) women++;
            if (serial > 512) continue;
            var name = Rulers.NewOfficeName(c, n, serial, role);
            if (name != Expected(c, n, serial, role == NewOffice.State, draw) ||
                name != Rulers.NewOfficeName(c, n, serial, role))
                throw new Exception("Unstable generated name " + serial);
        }
        var spread = Math.Sqrt(trials * (double)value * (1 - value));
        Check(Math.Abs(women - trials * value) <= 6 * spread + 1,
            $"{c.ScenarioId} {role}, female list drawn {women}/{trials} times at weight {value:R}");
    }

    private static string Expected(Campaign c, Nation n, int serial, bool state, bool woman)
    {
        if (!PersonNameCatalog.TryGenerate(n.Tag, "russian", serial, c.Seed, state ? 17 : 31, out var person, woman))
            throw new Exception("Missing fixture names");
        return person.FullName;
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("Successor names: " + description);
        Console.WriteLine("PASS successor names: " + description);
    }
}
