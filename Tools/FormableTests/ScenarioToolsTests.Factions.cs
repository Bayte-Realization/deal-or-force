using System.IO;
using System.Linq;
using DealOrForce.Simulation;

public static partial class ScenarioToolsTests
{
    // A mod's own files can use arbitrary tags. Each malformed or unrelated reference
    // uses a different tag because DayZero reports the first occurrence per country.
    private static void FactionPackageReferences()
    {
        var root = Directory.CreateTempSubdirectory("dof-faction-references-");
        try
        {
            WriteFactionFixture(root.FullName);
            ScenarioHistory.Use("fixture", root.FullName);
            var campaign = new Campaign(7) { OwnWorld = true, ScenarioFlags = new() { ScenarioWorld.SeedsFactions } };
            campaign.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "AAA" });
            campaign.FeatureOverrides["de_facto_factions"] = false;
            var world = new ScenarioWorld { HistoryFolder = "fixture" };
            var named = ScenarioWorldCheck.NamedTags(campaign, world);
            Check(named.Count(t => t.Tag == "FCT") == 5,
                "the public inventory keeps the declaration, both offices in one row, client, war and tension");
            var errors = ScenarioWorldCheck.DayZero(campaign, world).Failures.Where(f => f.Contains(" names ")).ToList();
            var expected = new[] { "BAD", "TYP", "FOR", "PAR", "SPN", "SUB", "OUT", "UNT", "MIX", "WRP" };
            Check(errors.Count == expected.Length && expected.All(tag => errors.Any(f => f.Contains($" names {tag},"))),
                "only direct, valid faction references are dormant: " + string.Join(", ", errors));
            campaign.FeatureOverrides["de_facto_factions"] = true;
            Check(ScenarioWorldCheck.DayZero(campaign, world).Failures.Any(f => f.Contains(" names FCT,")),
                "an enabled mod faction still needs to exist on day zero");
        }
        finally
        {
            ScenarioHistory.UseBase();
            root.Delete(recursive: true);
        }
    }

    private static void WriteFactionFixture(string root)
    {
        void Write(string category, string json)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "history", category, "fixture"));
            File.WriteAllText(Path.Combine(folder.FullName, "data.json"), json);
        }

        Write("factions", """
            {
              "factions": [
                {"tag":"FCT","parent":"PAR","allies":[{"tag":"SUB"}]},
                {"tag":"PAR","parent":"AAA"}, {"tag":"SPN","parent":"AAA"},
                {"tag":"SUB","parent":"AAA"}, {"tag":"OUT","parent":"AAA"},
                {"tag":"UNT","parent":"AAA"}, {"tag":"MIX","parent":"AAA"},
                {"tag":"WRP","parent":"AAA"}
              ],
              "sponsorships": [
                {"sponsor":"SPN","client":"FCT","war":["AAA","FCT"]},
                {"sponsor":"AAA","client":"BAD","war":["AAA","TYP"]}
              ],
              "tensions": [
                {"between":["FCT","FOR"]}, {"between":["WRP"]}
              ]
            }
            """);
        Write("countries", """
            {
              "FCT":{"head_of_state":"A","head_of_government":"B","gov_age":50,"gov_trait":"ideologue"},
              "MIX":{"head_of_state":"C","government":"republic"}
            }
            """);
        Write("units", """{"UNT":{}}""");
        Write("conflicts", """{"tensions":[{"between":["AAA","OUT"]}]}""");
    }
}
