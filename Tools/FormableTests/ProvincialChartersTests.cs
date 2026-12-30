// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ProvincialChartersTests
{
    private const string Decision = "provincial_autonomy_charter";
    private const string Spirit = "provincial_charters";
    private const int Today = 7;

    [TestSuite("--provincial-charters-only", IncludeInDefaultRun = false,
        Description = "A single temporary reduction of current overstretch survives settlement and a save.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var (c, n) = World(human: true);
        var order = new TakeDecisionCommand { IssuerId = n.Id, DecisionId = Decision };
        var definition = DecisionCatalog.Find(Decision) ?? throw new Exception("Missing charter decision");
        Check(DecisionCatalog.BlockReason(c, n, definition).Length == 0, "eligible country");
        var cash = n.Treasury;
        order.Apply(c);
        Near(n.Treasury, cash - DecisionCatalog.Cost(n, definition), "old cash price");
        Near(n.PoliticalPoints, 40f, "old political price");
        Near(n.Stability, .448f, "one-off stability");
        Near(c.States[0].Radicalism, .235f, "one-off regional radicalism");
        Near(n.ImperialOverstretch, .06f, "immediate reduction");
        var view = ImperialStrainReport.Read(c, n).Estimate();
        Near(view.BeforeModifiers, .12f, "review shows full pressure");
        Near(view.Current, .06f, "review includes charter relief");
        Near(view.Projected, view.Current, "no regional remedy for a purely diplomatic burden");
        Check(n.DecisionAvailableDay[Decision] == Today + 450, "old cooldown");
        var fp = CampaignFingerprint.Of(c);
        order.Apply(c);
        var active = n.Modifiers.Single(m => m.Id == Spirit);
        Check(CampaignFingerprint.Of(c) == fp && active.DaysRemaining(Today) == 365, "no repeat");
        active.ExpiresDay++;
        Check(CampaignFingerprint.Of(c) != fp, "timer contributes to fingerprint");
        active.ExpiresDay--;
        SaveAndExpire(c);
        RefreshAndRevoke();
        LegacyAndAi();
    }

    private static (Campaign, Nation) World(bool human)
    {
        var (c, n, other) = TerritorialRecoveryTests.World(0);
        c.ConfigureSinglePlayer(human ? n.Id : other.Id);
        n.PoliticalPoints = 80f;
        n.Stability = .43f;
        n.Treasury = 200f;
        foreach (var state in c.StatesOf(n))
        {
            state.CoreTags.Add(n.Tag);
            state.Radicalism = .25f;
            state.PoliticalDivergence = 0;
        }
        for (int i = 0; i < 5; i++)
            c.AddNation(new Nation { Tag = "C" + i + "X", MapIndex = 550 + i, Name = "Charter " + i,
                Population = 1, SubjectType = "puppet", OverlordId = n.Id });
        Day(c, Today);
        n.ImperialOverstretch = StabilityCore.Overstretch(c, n);
        Near(n.ImperialOverstretch, .12f, "five subjects, two exempt");
        return (c, n);
    }

    private static void SaveAndExpire(Campaign c)
    {
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "charter"), "charter");
        Check(result.Success, "snapshot");
        var loaded = result.Campaign;
        var owner = loaded.Player;
        var active = owner.Modifiers.Single(m => m.Id == Spirit);
        Check(active.GrantedDay == Today && active.ExpiresDay == Today + 365, "both dates restored");
        var preview = CampaignFingerprint.Of(loaded);
        StabilityCore.Preview(loaded, owner);
        Check(CampaignFingerprint.Of(loaded) == preview, "preview is read-only");
        Day(loaded, Today + 364);
        ModifierSystem.Tick(loaded);
        for (int i = 0; i < 3; i++) StabilityCore.Target(loaded, owner);
        Near(owner.ImperialOverstretch, .06f, "no weekly accumulation");
        Check(active.DaysRemaining(loaded.ElapsedDays) == 1, "one day left");
        Day(loaded, Today + 365);
        ModifierSystem.Tick(loaded);
        Near(owner.ImperialOverstretch, .12f, "restored on expiry day");
        Check(!ModifierSystem.Has(owner, Spirit) && owner.DecisionAvailableDay[Decision] > loaded.ElapsedDays,
            "the charter ends before the next vote");
    }

    private static void RefreshAndRevoke()
    {
        var (c, n) = World(human: true);
        Check(ModifierSystem.Grant(c, n, Spirit), "grant");
        Day(c, Today + 10);
        Check(ModifierSystem.Grant(c, n, Spirit), "refresh");
        Check(n.Modifiers.Single(m => m.Id == Spirit).ExpiresDay == Today + 375, "refresh extends once");
        Near(StabilityCore.Overstretch(c, n), .06f, "no stacking");
        for (int i = 0; i < 24; i++)
            c.AddNation(new Nation { Tag = "H" + i.ToString("00"), MapIndex = 720 + i,
                Name = "Distant " + i, Population = 1, SubjectType = "puppet", OverlordId = n.Id });
        Near(StabilityCore.Overstretch(c, n), .94f, "relief follows the cap");
        foreach (var subject in c.Nations.Where(x => x.MapIndex >= 720))
            subject.SubjectType = "";
        c.Defines.BaseImperialCapacity = 1;
        Near(StabilityCore.Overstretch(c, n), 0f, "low strain never becomes negative");
        Check(ModifierSystem.Revoke(c, n, Spirit), "remove");
        Near(n.ImperialOverstretch, .04f, "restore current raw strain, not the original value");
    }

    private static void LegacyAndAi()
    {
        var (c, n) = World(human: false);
        ScriptedEffects.From(("imperial_overstretch", -.02f)).Apply(c, n);
        Near(n.ImperialOverstretch, .10f, "legacy instant effect");
        StabilityCore.Target(c, n);
        Near(n.ImperialOverstretch, .12f, "legacy effect remains transient");
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = Decision }.Apply(c);
        Near(n.ImperialOverstretch, .06f, "same decision for AI");
        Check(!ModifierSystem.Has(c.Player, Spirit), "no spill into the player's country");
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Near(float actual, float expected, string label) =>
        Check(MathF.Abs(expected - actual) < .000001f, label);

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("charter " + label);
        Console.WriteLine("PASS charter " + label);
    }
}
