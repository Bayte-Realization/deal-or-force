// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Effects = DealOrForce.Simulation.ScriptedEffects;

internal static class EventStatPreviewTests
{
    [TestSuite("--event-stat-preview-only", IncludeInDefaultRun = false,
        Description = "An event shows the credit, research and support change it can actually apply.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            foreach (var target in new[] { "english", "russian" })
            {
                Loc.Language = target;
                var world = ExclaveSupplyTests.Rack();
                var player = world.Nations[0];
                Credit(world, player);
                Research(world, player);
                Limits(world, player);
                Order(world, player);
            }
        }
        finally { Loc.Language = language; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException($"Event preview in {Loc.Language}: {detail}");
        Console.WriteLine($"PASS event preview {Loc.Language} {detail}");
    }

    private static string Read(Campaign world, Nation player, Effects.Effect effect)
    {
        var stamp = CampaignFingerprint.Of(world);
        var random = world.Random.State;
        var summary = Effects.InlineSummary(world, player, effect);
        Check(CampaignFingerprint.Of(world) == stamp && world.Random.State == random,
            "reading the offer leaves the world unchanged");
        return summary;
    }

    private static void Credit(Campaign world, Nation player)
    {
        var cost = Effects.From(("political_points", -8f));
        player.PoliticalPoints = 0f;
        Check(Read(world, player, cost).EndsWith("0 → 0"), "empty political credit cannot fall by eight");
        cost.Apply(world, player);
        Check(player.PoliticalPoints == 0f, "a zero balance stays at zero");
        player.PoliticalPoints = 3f;
        Check(Read(world, player, cost).EndsWith("−3"), "only three points can be lost");
        cost.Apply(world, player);
        Check(player.PoliticalPoints == 0f, "the preview and debit agree");
        Check(Effects.InlineSummary(null, null, cost).EndsWith("−8"), "a mod author still sees the scripted cost");
    }

    private static void Research(Campaign world, Nation player)
    {
        var delay = Effects.From(("research", -4f));
        player.CurrentResearch = "";
        Check(Read(world, player, delay).Length == 0, "no loss for an idle laboratory");
        player.CurrentResearch = "trial";
        player.ResearchProgress["trial"] = 2f;
        Check(Read(world, player, delay).EndsWith("−2"), "only two points of progress can be lost");
        delay.Apply(world, player);
        Check(player.ResearchProgress["trial"] == 0f, "research ends at its floor");
    }

    private static void Limits(Campaign world, Nation player)
    {
        var rise = Effects.From(("stability", .1f), ("war_support", .05f));
        player.Stability = .97f;
        player.WarSupport = .99f;
        var labels = Read(world, player, rise).Split(" · ");
        Check(labels.Length == 2 && labels.All(s => s.EndsWith("+1%")), "limits at 98% and 100% differ");
        rise.Apply(world, player);
        Check(player.Stability == .98f && player.WarSupport == 1f, "both reach their own ceiling");
        var cut = Effects.From(("credit_confidence", -.04f));
        player.CreditConfidence = .01f;
        Check(Read(world, player, cut).EndsWith(Loc.Format("fmt.points", "−1")), "confidence uses percentage points");
    }

    private static void Order(Campaign world, Nation player)
    {
        player.PoliticalPoints = 5f;
        var chain = Effects.From(("political_points_set", 3f), ("political_points", -8f),
            ("political_points_percent", .2f));
        var labels = Read(world, player, chain).Split(" · ");
        Check(labels.Length == 3 && labels[0].EndsWith("= 3") && labels[1].EndsWith("−3") && labels[2].EndsWith("0 → 0"),
            "a mod setting a balance then spending it shows each step in order");
        var detail = Effects.PreviewForNation(world, player, chain);
        Check(detail.Count == 3 && detail[1].Contains("3 → 0") && detail[2].Contains("0 → 0"),
            "detailed text uses the same running balance");
        chain.Apply(world, player);
        Check(player.PoliticalPoints == 0f, "the modded sequence ends at the advertised balance");
    }
}
