using System;
using System.Linq;
using DealOrForce.Simulation;

static class AlienationBudgetTests
{
    [TestSuite("--alienation-budget-only", Order = 2706, IncludeInDefaultRun = false,
        Description = "A bounded crisis review reads clean population columns and respects edited lists.")]
    public static void Run()
    {
        var c = Campaign.CreateBootstrap(20261215);
        foreach (var n in c.Nations)
            if (string.IsNullOrEmpty(n.DeclaredCulture)) n.DeclaredCulture = "test culture";
        c.Population.FlushExposedStates(c.States);
        var table = PoliticalCohorts.AlienationFor(c) ?? throw new Exception("political cohorts are off");
        var previous = Campaign.StageOverdueOverride;
        var pauses = 0;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            using var stages = table.ReadStages(c, bounded: true).GetEnumerator();
            while (stages.MoveNext())
            {
                if (table.Holds(0, c.Nations[0], c.StatesOf(c.Nations[0])))
                    throw new Exception("partial alienation table was published");
                pauses++;
            }
        }
        finally
        {
            Campaign.StageOverdueOverride = previous;
        }
        if (pauses < 2 || Enumerable.Range(0, c.States.Count).Any(c.Population.IsStateExposed))
            throw new Exception("review did not yield between batches or exposed clean population lists");

        var compared = 0;
        for (var place = 0; place < c.Nations.Count; place++)
        {
            var n = c.Nations[place];
            var regions = c.StatesOf(n);
            if (!table.Holds(place, n, regions)) throw new Exception("missing finished row");
            var row = table.RowOf(place);
            for (var i = 0; i < regions.Length; i++)
            {
                var state = regions[i];
                _ = state.PopulationGroups;
                var walked = StateIdentity.RegionAlienation(c, n, state);
                var actual = row == -2 ? 0f : table.Values[row + i];
                if (BitConverter.SingleToInt32Bits(walked) != BitConverter.SingleToInt32Bits(actual))
                    throw new Exception($"alienation differs for {state.Id}");
                compared++;
            }
        }
        var owner = c.Nations.First(n => c.StatesOf(n).Any(s => s.Population > 0 && s.PopulationGroupCount > 0));
        var edited = c.StatesOf(owner).First(s => s.Population > 0 && s.PopulationGroupCount > 0);
        owner.DeclaredReligion = "";
        owner.DeclaredCulture = "test culture";
        foreach (var group in edited.PopulationGroups) group.Culture = "other culture";
        if (StateIdentity.RegionAlienation(c, owner, edited) != 1f) throw new Exception("unflushed change was lost");
        foreach (var group in edited.PopulationGroups) group.Culture = "TEST CULTURE";
        if (StateIdentity.RegionAlienation(c, owner, edited) != 0f) throw new Exception("case-insensitive match was lost");
        Console.WriteLine($"PASS bounded alienation: {pauses} pauses, {compared} exact regions, live edits retained.");
    }
}
