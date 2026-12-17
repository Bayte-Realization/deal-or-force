using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class EraFaithTests
{
    [TestSuite("--era-faith-only", Order = 3218, IncludeInDefaultRun = false,
        Description = "BOH state atheism, secular neutrality, release, inherited policies and era transitions")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "1619 map");
            var boh = c.NationByTag("BOH");
            var fra = c.NationByTag("FRA");
            Require(boh != null && fra != null && c.HistoricalEra is { Id: "confessional" }, "historical start");
            c.ConfigureSinglePlayer(boh.Id);
            // The reported date is just a fixture. All phase checks below use the same calendar.
            c.Date = new GameDate(1632, 1, 1);
            Require(boh.IsHuman && !fra.IsHuman && c.FeatureEnabled("state_identity"), "human and AI seats");
            foreach (var n in new[] { boh, fra })
            {
                n.DeclaredReligion = "catholic";
                n.IdentityChangedDay = -9999;
            }
            var before = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            foreach (var n in new[] { boh, fra })
            {
                Choices(c, n, false);
                foreach (var id in new[] { "atheism", "state_atheism", "AtHeIsM", "STATE_ATHEISM" })
                {
                    Require(StateIdentity.BlockReason(c, n, id, "") == StateIdentity.AtheismOpens &&
                            StateIdentity.AtheismOpens.Length > 0, "era refusal for " + id);
                    Declare(c, n, id);
                    Require(n.DeclaredReligion == "catholic" && n.IdentityChangedDay == -9999,
                        "blocked command from " + n.Tag);
                }
            }
            Require(CampaignFingerprint.Of(c) == before && c.Random.State == rng, "blocked commands have no effects");
            Console.WriteLine("PASS 1632 BOH and AI: command, choices, aliases, fingerprint and RNG");

            var release = new CountryRelease.ReleaseOptions { AsSubject = false, Religion = "irreligion" };
            var region = CountryRelease.ReleasableStates(c, fra).First();
            release.StateMapIndices.Add(region.MapIndex);
            Require(CountryRelease.CanRelease(c, fra, release, out _), "neutral release possible");
            release.Religion = "state_atheism";
            Require(!CountryRelease.CanRelease(c, fra, release, out var reason) && reason == StateIdentity.AtheismOpens,
                "release policy uses the same era");
            var oldCount = c.Nations.Count;
            new ReleaseCountryCommand { IssuerId = fra.Id, AsSubject = false, Religion = "atheism",
                StateMapIndices = new[] { region.MapIndex } }.Apply(c);
            Require(oldCount == c.Nations.Count && region.NationMapIndex == fra.MapIndex, "release command cannot bypass gate");

            var rebel = new ScenarioState { Radicalism = .9f, Population = 1000 };
            rebel.PopulationGroups.Add(new PopulationGroup { Religion = "atheism", Culture = "french", Size = 1000 });
            Require(BeliefDynamics.RebelFaith(c, fra, new[] { rebel }) == StateIdentity.SecularChoice,
                "early founders have no state church");
            var believers = StateIdentity.ReligionShare(c, boh, "atheism");
            Declare(c, boh, StateIdentity.SecularChoice);
            Require(boh.DeclaredReligion == StateIdentity.SecularChoice &&
                    StateIdentity.ReligionShare(c, boh, "atheism") == believers, "neutrality remains available");
            boh.DeclaredReligion = "state_atheism";
            boh.IdentityChangedDay = -9999;
            StateIdentity.EnsureDeclared(c, strain: false);
            Choices(c, boh, true);
            Require(boh.DeclaredReligion == "state_atheism", "existing early declaration is kept");
            Declare(c, boh, "secularism");
            Require(StateIdentity.IsSecular(boh.DeclaredReligion), "existing policy can be abandoned");
            boh.IdentityChangedDay = -9999;
            Choices(c, boh, false);
            Console.WriteLine("PASS neutrality, existing declaration, release and new country defaults");

            foreach (var stage in new[] { 1, 2, 3, 4, 9 })
            {
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, 0, 0, 0, 0));
                var open = stage >= 3;
                foreach (var n in new[] { boh, fra })
                {
                    Choices(c, n, open);
                    Require((StateIdentity.BlockReason(c, n, "atheism", "").Length == 0) == open,
                        "era " + c.HistoricalEra.Id + " for " + n.Tag);
                }
                Require(CountryRelease.CanRelease(c, fra, release, out _) == open, "release in " + c.HistoricalEra.Id);
                Require(BeliefDynamics.RebelFaith(c, fra, new[] { rebel }) == (open ? "atheism" : StateIdentity.SecularChoice),
                    "founding creed in " + c.HistoricalEra.Id);
            }
            Require(rebel.PopulationGroups.Single().Religion == "atheism" && rebel.PopulationGroups.Single().Size == 1000,
                "residents retain their own faith");
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
            foreach (var n in new[] { boh, fra })
            {
                var oldShare = StateIdentity.ReligionShare(c, n, "atheism");
                Declare(c, n, "state_atheism");
                Require(n.DeclaredReligion == "atheism" && n.IdentityChangedDay == c.ElapsedDays &&
                        StateIdentity.ReligionShare(c, n, "atheism") == oldShare, "industrial command " + n.Tag);
            }
            Console.WriteLine("PASS industrial transition on unchanged 1632 calendar and unchanged population");

            foreach (var year in new[] { "1854", "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Require(StateIdentity.FaithAllowedInEra(world, "state_atheism"), "later scenario " + year);
            }
            Console.WriteLine("PASS 1854, 1986, 2024");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Choices(Campaign campaign, Nation nation, bool available)
    {
        var list = StateIdentity.ReligionChoices(campaign, nation);
        Require(list.Count(x => StateIdentity.IsSecular(x.Id)) == 1 &&
                list.Count(x => StateIdentity.IsAtheist(x.Id)) == (available ? 1 : 0),
            "declaration list for " + nation.Tag);
    }

    private static void Declare(Campaign c, Nation n, string religion) =>
        new DeclareStateIdentityCommand { IssuerId = n.Id, Religion = religion }.Apply(c);

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Era faith: " + detail);
    }
}
