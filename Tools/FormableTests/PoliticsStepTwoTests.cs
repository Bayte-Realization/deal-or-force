using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

/// <summary>
/// Step 2 of the parties design (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, 1.3 and Part III):
/// determinism and three small repairs. The weekly review of <see cref="GovernanceEvents"/> rolls
/// its die from the country and the day (<see cref="Escalation.Roll"/>) instead of the campaign's
/// shared stream, and keeps what it changed in the campaign rather than a static list; an imposed
/// government starts the cooling-off; a paid coup leaves a remembered reason
/// (<c>helped_us_to_power</c>) instead of a number written over the opinion.
/// </summary>
public static class PoliticsStepTwoTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("politics step 2: " + label);
        Console.WriteLine("PASS politics step 2: " + label);
    }

    private const string ProbeId = "step2_probe";

    [TestSuite("--governance-roll-only", Order = 2932, IncludeInDefaultRun = true,
        Description = "GovernanceEvents: the weekly die is Escalation.Roll of the country and the day (no campaign.Random draw), one country's outcome does not depend on the others', and the day's reports live in the campaign, not in a static list.")]
    public static void RunGovernanceRoll()
    {
        // 0. The code: no shared stream and no static list of reports or countries.
        var root = FindScriptsRoot();
        Check(root is not null, "Scripts/ is found from the test's working directory");
        var source = StripComments(File.ReadAllText(Path.Combine(root, "Simulation", "GovernanceEvents.cs")));
        Check(!Regex.IsMatch(source, @"\.Random\b"), "GovernanceEvents.cs reads nothing from campaign.Random");
        var pinning = typeof(GovernanceEvents).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericArguments()
                .Any(t => t == typeof(GovernanceReport) || t == typeof(Nation)))
            .Select(f => f.Name).ToList();
        Check(pinning.Count == 0, $"GovernanceEvents keeps no static list of reports or countries ({string.Join(", ", pinning)})");

        try
        {
            // 1. Nothing passes the die: countries are eligible, and the shared stream is untouched.
            //    The old review drew campaign.Random.Chance once for every eligible country.
            var quiet = Restless(11, 0f, out var probe);
            var eligible = quiet.Nations.Count(n => !n.IsHuman && GovernanceEvents.Eligible(quiet, n, probe));
            Check(quiet.ElapsedDays % 7 == 0 && eligible > 50, $"fixture: a review day and {eligible} eligible countries");
            var stream = quiet.Random.State;
            GovernanceEvents.Tick(quiet);
            Check(quiet.Random.State == stream && GovernanceEvents.Recent(quiet).Count == 0,
                "with base 0 the review changes nobody and draws nothing from campaign.Random");

            // 2. A review that does change countries: deterministic for the same seed.
            var a = Restless(11, 0.25f, out _);
            GovernanceEvents.Tick(a);
            var changedA = Reports(a);
            var again = Restless(11, 0.25f, out _);
            GovernanceEvents.Tick(again);
            Check(changedA.Count >= 10 && changedA.SequenceEqual(Reports(again)),
                $"the same seed, the same review: {changedA.Count} changes, the same countries and transitions");

            // 3. Metamorphic: take the first country that changed out of the review (it is still
            //    settling) and every other country's outcome stays exactly what it was. With one
            //    shared stream, every country after it drew different numbers.
            var first = changedA[0];
            var b = Restless(11, 0.25f, out _);
            b.NationByTag(first.Tag).PoliticsChangedDay = b.ElapsedDays;
            GovernanceEvents.Tick(b);
            var changedB = Reports(b);
            var expected = changedA.Skip(1).ToList();
            Check(changedB.SequenceEqual(expected),
                $"one country taken out of the review leaves the other {expected.Count} changes as they were (got {changedB.Count})");

            // 4. The reports belong to their campaign: two campaigns in one process do not share them.
            Check(GovernanceEvents.Recent(a).All(r => a.Nations.Any(n => ReferenceEquals(n, r.Nation))) &&
                  GovernanceEvents.Recent(b).All(r => b.Nations.Any(n => ReferenceEquals(n, r.Nation))),
                "every report names a country of its own campaign");
            var countA = GovernanceEvents.Recent(a).Count;
            var other = Restless(11, 0f, out _);
            GovernanceEvents.Tick(other);
            Check(GovernanceEvents.Recent(a).Count == countA && GovernanceEvents.Recent(other).Count == 0,
                "another campaign's review neither clears nor fills this one's reports");
            Check(ReferenceEquals(GovernanceEvents.Recent(a), a.GovernanceRecent) && GovernanceEvents.Recent(null).Count == 0,
                "Recent reads Campaign.GovernanceRecent, and no campaign is an empty list");

            // 5. The next day clears them, as it did before: a report lives for the day it was made.
            SetDay(a, a.ElapsedDays + 1);
            GovernanceEvents.Tick(a);
            Check(GovernanceEvents.Recent(a).Count == 0, "the next day's review starts with an empty list");
        }
        finally
        {
            GovernanceEvents.ResetCatalog();
        }
    }

    [TestSuite("--regime-aftermath-only", Order = 2933, IncludeInDefaultRun = true,
        Description = "An accepted ultimatum's imposed government starts the cooling-off (player and computer alike); a paid coup leaves helped_us_to_power, scaled by the operation's power, that survives the weekly settle of the opinion.")]
    public static void RunRegimeAftermath()
    {
        // 1. The ultimatum: the computer's country and the player's, the same rule.
        foreach (var playerTarget in new[] { false, true })
        {
            var who = playerTarget ? "player" : "computer";
            var (c, _, demander, target, _, _) = UltimatumTests.Setup();
            if (playerTarget) c.ConfigureSinglePlayer(target.Id);
            Check(PoliticsCore.SetRegime(c, demander, "parliamentary_republic", null, RegimeCause.Console) == "" &&
                  PoliticsCore.SetRegime(c, target, "absolute_monarchy", null, RegimeCause.Console) == "",
                $"{who}: fixture regimes");
            target.PoliticsChangedDay = -9999;
            Check(target.IsHuman == playerTarget, $"{who}: fixture seat");
            var demand = new Ultimatum.Demand { ChangeGovernment = true };
            var outcome = playerTarget
                ? Ultimatum.ResolveAnswered(c, demander, target, demand, Ultimatum.Answer.Yield)
                : Ultimatum.Resolve(c, demander, target, demand, Ultimatum.Answer.Yield);
            Check(outcome.Accepted && target.Government == "parliamentary_republic",
                $"{who}: the demand replaces the government");
            Check(target.PoliticsChangedDay == c.ElapsedDays,
                $"{who}: the imposed government starts the cooling-off today (PoliticsChangedDay)");
            var other = GovernmentCatalog.All.First(g => !string.Equals(g.Id, target.Government, StringComparison.OrdinalIgnoreCase)).Id;
            Check(PoliticsCore.Refusal(c, target, other, null).Length > 0,
                $"{who}: a change of its own is refused while it settles");
            var transition = GovernanceEvents.All.FirstOrDefault(t => t.Crisis.Length == 0);
            Check(transition is null || !GovernanceEvents.Eligible(c, target, transition),
                $"{who}: the weekly review leaves a settling government alone");
        }

        // 2. The paid coup: a reason the opinion is worked out from, not a number written over it.
        var item = OpinionCatalog.Find("helped_us_to_power");
        Check(item is { Opinion: 20f, Days: 1825, Decays: true, MaxStacks: 1 },
            "common/opinion_modifiers declares helped_us_to_power: +20, 1825 days, fading, one stack");
        var definition = CovertOperations.Find("coup");
        Check(definition is not null && definition.Effect == "coup", "the coup operation is in the data");
        foreach (var playerBacker in new[] { false, true })
        {
            var who = playerBacker ? "player" : "computer";
            var c = Campaign.CreateBootstrap(13);
            var owner = playerBacker ? c.Player : c.Nations.First(n => !n.IsHuman && n.Population > 0);
            var target = c.Nations.First(n => !n.IsHuman && n.Population > 0 && !n.IsSubject && n.Id != owner.Id &&
                                              CampaignDiplomacy.Get(c, n.Id, owner.Id) is { } r && MathF.Abs(r.Opinion) < 60f);
            target.Stability = 0.01f;
            var relation = CampaignDiplomacy.Get(c, target.Id, owner.Id);
            Check(!OpinionSystem.Has(relation, "helped_us_to_power"), $"{who}: fixture: no debt yet");
            Check(CovertOperations.Strike(c, owner, target, definition, null, 1f, 1f) is not null,
                $"{who}: the coup succeeds on a failing government");
            var reason = relation.Reasons.FirstOrDefault(r => r.Id == "helped_us_to_power");
            Check(reason is not null && reason.Scale == definition.Power && reason.ExpiresDay == c.ElapsedDays + 1825,
                $"{who}: the new government remembers who paid, scaled by the operation's power ({definition.Power})");

            // What the weekly settle does to it: works the opinion out again, and the reason is in it.
            OpinionSystem.Settle(c, relation);
            var with = relation.Opinion;
            OpinionSystem.Forget(c, relation, "helped_us_to_power");
            var without = relation.Opinion;
            Check(MathF.Abs(with - without - 20f * definition.Power) < 0.01f,
                $"{who}: the settled opinion carries +{20f * definition.Power:0.#} for it ({without:0.##} -> {with:0.##})");

            // A second coup by the same backer refreshes the debt; it does not double it.
            var struck = 0;
            for (var i = 0; i < 2; i++)
            {
                target.Stability = 0.01f;
                if (CovertOperations.Strike(c, owner, target, definition, null, 1f, 1f) is not null) struck++;
            }
            Check(struck == 2 && relation.Reasons.Count(r => r.Id == "helped_us_to_power") == 1 &&
                  relation.Reasons.First(r => r.Id == "helped_us_to_power").Stacks == 1,
                $"{who}: a second paid coup refreshes the debt, one stack");
        }

        var root = FindScriptsRoot();
        var covert = StripComments(File.ReadAllText(Path.Combine(root, "Simulation", "CovertOperations.cs")));
        Check(!Regex.IsMatch(covert, @"\.Opinion\s*[-+*/]?=(?!=)"), "CovertOperations writes no opinion directly");
    }

    /// <summary>
    /// A bootstrap campaign on a review day with every country at the floor of its stability, and
    /// a transition with no conditions (to a creed most countries do not hold) at the given base.
    /// </summary>
    private static Campaign Restless(int seed, float rate, out GovernanceTransition probe)
    {
        var c = Campaign.CreateBootstrap(seed);
        var creed = IdeologyCatalog.All
            .OrderBy(i => c.Nations.Count(n => string.Equals(n.Ideology, i.Id, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(i => i.Id, StringComparer.Ordinal).First().Id;
        GovernanceEvents.ResetCatalog();
        GovernanceEvents.Merge($"{{ \"base\": {rate.ToString(System.Globalization.CultureInfo.InvariantCulture)}, " +
                               $"\"transitions\": {{ \"{ProbeId}\": {{ \"ideology\": \"{creed}\", \"weight\": 1 }} }} }}");
        probe = GovernanceEvents.All.First(t => t.Id == ProbeId);
        if (c.ElapsedDays % 7 != 0) SetDay(c, c.ElapsedDays + 7 - c.ElapsedDays % 7);
        foreach (var n in c.Nations) n.Stability = 0.05f;
        return c;
    }

    private static List<(string Tag, string Transition)> Reports(Campaign c) =>
        GovernanceEvents.Recent(c).Select(r => (r.Nation.Tag, r.TransitionId)).ToList();

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty("ElapsedHours", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(c, day * 24L);

    private static readonly Regex Comments = new(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string StripComments(string source) => Comments.Replace(source, "");

    private static string FindScriptsRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Scripts");
                if (Directory.Exists(Path.Combine(candidate, "Simulation"))) return candidate;
            }
        return null;
    }
}
