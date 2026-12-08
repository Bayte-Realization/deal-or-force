using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

/// <summary>
/// What stopped a world of every region a country (docs/STRESS_1000_COUNTRIES_RU.md).
///
/// A released or seceding country takes a tag from <see cref="SecessionEvents.FreeTag"/>: three
/// letters of its people's name, then the initial numbered 01 to 99. Splitting 2024 into every
/// region ran a busy initial out of numbers, and 125 regions were refused with "could not
/// allocate a new country tag". The engine is meant to carry such a world, so a tag must still
/// be found after the ninety-ninth, and it must still be one nobody holds.
/// </summary>
public static class ThousandCountriesTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("thousand countries: " + label);
        Console.WriteLine("PASS thousand countries: " + label);
    }

    [TestSuite("--thousand-countries-only", Order = 2510, IncludeInDefaultRun = true,
        Description = "A new country still finds a free tag after its initial's ninety-nine numbered tags are taken.")]
    public static void Run()
    {
        var campaign = Campaign.CreateBootstrap(7);
        const string culture = "zqxw";   // ZQX, then ZXW, then Z01..Z99: a letter nobody in 2024 uses
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in campaign.Nations) taken.Add(nation.Tag);

        // Six hundred countries of the same people, one after another, as a split world makes them.
        var made = 0;
        var wrong = "";
        for (var index = 0; index < 600; index++)
        {
            var tag = SecessionEvents.FreeTag(campaign, culture, "USA");
            if (tag.Length == 0) break;
            if (tag.Length != 3 && wrong.Length == 0) wrong = $"tag {index + 1} is '{tag}', not three characters";
            if (!taken.Add(tag) && wrong.Length == 0) wrong = $"tag {index + 1} ({tag}) is already held";
            campaign.Nations.Add(new Nation { Tag = tag });
            made++;
        }
        Check(made == 600, $"six hundred countries of one people all found a tag ({made}); the old fallback stopped at 101");
        Check(wrong.Length == 0, "every tag has three characters and nobody else holds it" + (wrong.Length > 0 ? ": " + wrong : ""));
        Check(campaign.NationByTag("Z99") is not null && campaign.NationByTag("ZA0") is not null,
            "after Z99 the initial goes on with a letter and a digit");

        // And the ordinary path is untouched: a fresh world hands out the people's own letters first.
        var fresh = Campaign.CreateBootstrap(7);
        Check(SecessionEvents.FreeTag(fresh, culture, "USA") == "ZQX", "a fresh world still gives the people's own three letters first");
    }
}
