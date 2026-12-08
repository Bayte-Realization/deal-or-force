using System;
using System.Linq;
using DealOrForce.Platform;
using DealOrForce.Simulation;

/// <summary>
/// 8 December 2026, bug hunt batch 3 (items 14, 15, 16, 19, 21, 22 of docs/BUG_HUNT_0_10_1_5_RU.md):
/// the economy window reads the one settled balance the top panel reads (it used to add up only the lines
/// the player sets and left out administration, policing, tariffs and trade), the balance meter is a ratio
/// with a marker, "week(s)" is a counted plural in both languages, the lost-homeland notes name what is counted,
/// the guarantee buttons have an icon, and the phone emulation's profile takes the phone's map branch.
/// </summary>
public static class BugHuntBatch3Tests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL bug hunt batch 3: " + text);
        _passed++;
        Console.WriteLine("PASS bug hunt batch 3: " + text);
    }

    [TestSuite("--bughunt-batch3-only", Order = 2927, IncludeInDefaultRun = true,
        Description = "One settled balance for window and top panel, balance meter ratio, plural weeks, guarantee icons, homeland wording, phone emulation profile")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            SettledBalance();
            MeterIsARatio();
            WeeksEnglish();
            Homeland();
            GuaranteeIcons();
            PhoneEmulationProfile();
            Loc.Language = "russian";
            WeeksRussian();
            HomelandRussian();
        }
        finally { Loc.Language = language; }
        Console.WriteLine("bug hunt batch 3: " + _passed + " checks");
    }

    static void SettledBalance()
    {
        var c = Campaign.CreateBootstrap(17);
        var kor = c.NationByTag("KOR");
        c.ConfigureSinglePlayer(kor.Id);
        var week = kor.Gdp / 52f;
        var reading = BudgetReading.Of(kor, week, false);
        Check(MathF.Abs(reading.Balance - kor.WeeklyBalance) < 1e-6f, "the window's balance is the nation's settled WeeklyBalance, the figure the top panel reads");
        Check(MathF.Abs(reading.Revenue - reading.Expenses - reading.Balance) < 1e-5f, "settled revenue less spending is the balance");
        Check(reading.Expenses == kor.WeeklyExpenses, "settled spending is the nation's WeeklyExpenses");

        // What the window used to show: the rows the player sets only.
        float rows = 0f;
        foreach (var line in BudgetCore.FiscalLines)
        {
            var amount = BudgetCore.Amount(kor, line, week, false);
            rows += line.Side == BudgetSide.Revenue ? amount : -amount;
        }
        Check(MathF.Abs(rows - reading.Balance) > 0.1f,
            $"the row sum ({rows:0.000}) is a different figure from the settled balance ({reading.Balance:0.000}): it leaves out the lines nobody sets");
        var all = BudgetCore.All.Where(l => !BudgetCore.FiscalLines.Contains(l)).Sum(l =>
            l.Side == BudgetSide.Revenue ? BudgetCore.Amount(kor, l, week, false) : -BudgetCore.Amount(kor, l, week, false));
        Check(MathF.Abs(rows + all - BudgetCore.Evaluate(kor, week, false).Balance) < 1e-4f, "set lines plus the lines nobody sets are the planned balance");
        Check(!reading.PlannedDiffers, "at the start the plan and the settled week agree, so no 'at current rates' line is shown");
        // GDP, market and debt drift between weekly passes: that alone is not a reason to show the line.
        var gdp = kor.Gdp;
        kor.Gdp = gdp * 1.02f;
        Check(!BudgetReading.Of(kor, kor.Gdp / 52f, false).PlannedDiffers, "drift of the economy between weekly passes does not raise the 'at current rates' line");
        kor.Gdp = gdp;

        var tax = BudgetCore.FiscalLines.First(l => l.Side == BudgetSide.Revenue && l.Charge == BudgetBasis.Output);
        BudgetCore.SetRate(kor, tax, BudgetCore.RateOf(kor, tax) + 0.05f);
        var moved = BudgetReading.Of(kor, week, false);
        Check(moved.Balance == reading.Balance && moved.PlannedBalance != reading.PlannedBalance && moved.PlannedDiffers,
            "a moved slider changes the planned figure only; the settled one waits for the weekly pass");
        BudgetCore.SetRate(kor, tax, BudgetCore.RateOf(kor, tax) - 0.05f);

        var empty = new Nation { Id = 77, Tag = "QZZ" };
        Check(BudgetReading.Of(empty, 10f, false).Balance == BudgetReading.Of(empty, 10f, false).PlannedBalance,
            "before any weekly pass the plan is the only figure there is");
    }

    static void MeterIsARatio()
    {
        // +503M a week: revenue above spending.
        Check(BudgetReading.MeterFill(2.0f, 1.497f) == 1f && BudgetReading.MeterMarker(2.0f, 1.497f) is > 0.74f and < 0.76f,
            "a surplus fills the well and the tick stands short of the end");
        // -831M a week: spending above revenue; used to be a full red bar.
        var fill = BudgetReading.MeterFill(1.0f, 1.831f);
        Check(fill is > 0.54f and < 0.55f && BudgetReading.MeterMarker(1.0f, 1.831f) == 1f,
            "a deficit is a red fill that stops short of a tick at the end, not a full bar");
        Check(BudgetReading.MeterFill(0f, 0f) == 0f && BudgetReading.MeterMarker(0f, 0f) == 0f, "an empty budget draws nothing and does not divide by zero");
    }

    static void WeeksEnglish()
    {
        const string key = "About {0} week at this pace.";
        var text = new[] { 1, 2, 5, 21 }.Select(n => Loc.Format(Plural.Key(key, n), n)).ToArray();
        Check(text[0] == "About 1 week at this pace.", "one week: " + text[0]);
        Check(text[1] == "About 2 weeks at this pace." && text[2] == "About 5 weeks at this pace." && text[3] == "About 21 weeks at this pace.",
            "other counts say weeks: " + string.Join(" / ", text));
        Check(Loc.Format(Plural.Key("Once unlocked: {0} week at this pace.", 3), 3) == "Once unlocked: 3 weeks at this pace.", "the blocked variant is counted too");
    }

    static void WeeksRussian()
    {
        const string key = "About {0} week at this pace.";
        string Say(int n) => Loc.Format(Plural.Key(key, n), n);
        Check(Say(1) == "Примерно 1 неделя при нынешнем темпе.", "1: " + Say(1));
        Check(Say(2) == "Примерно 2 недели при нынешнем темпе.", "2: " + Say(2));
        Check(Say(5) == "Примерно 5 недель при нынешнем темпе.", "5: " + Say(5));
        Check(Say(21) == "Примерно 21 неделя при нынешнем темпе.", "21: " + Say(21));
        Check(Say(12) == "Примерно 12 недель при нынешнем темпе.", "12: " + Say(12));
        Check(Loc.Format(Plural.Key("Once unlocked: {0} week at this pace.", 22), 22).Contains("22 недели"), "the blocked variant has three forms");
    }

    static void Homeland()
    {
        string They(int n) => Loc.Format(Plural.Key("dyn.ui.revanchism_they_claim_fmt", n), n, "Eastern North Hwanghae");
        string We(int n) => Loc.Format(Plural.Key("dyn.ui.revanchism_we_claim_fmt", n), n, "Eastern North Hwanghae");
        Check(They(1) == "They claim 1 region we hold as their homeland (Eastern North Hwanghae)", "one region they claim: " + They(1));
        Check(They(3).Contains("3 regions we hold as their homeland"), "three regions they claim: " + They(3));
        Check(We(1) == "They hold 1 region of our homeland (Eastern North Hwanghae)" && We(2).Contains("2 regions of our homeland"), "what they hold of ours has a noun: " + We(1));

        // The piece in the report: held by South Korea on the map, which is where the claim comes from.
        var c = Campaign.CreateBootstrap(17);
        var kor = c.NationByTag("KOR");
        var prk = c.NationByTag("PRK");
        Check(ScenarioWorldCheck.AttachMap(c, out _), "the map attaches");
        var held = c.StatesOf(kor).Where(s => TerritorialClaims.TitleOf(c, prk, s) == TerritorialTitle.Homeland).ToArray();
        // KNOWN DEFECT (bug hunt item 30): the state raster labels Ganghwa (province 20893) kp_06, so South Korea holds a
        // piece of "Eastern North Hwanghae". The claim wording is what this test is about; it accepts the defect and
        // the fixed data (no region held) alike, and nothing else.
        Check(held.Length <= 1 && held.All(h => h.Name == "Eastern North Hwanghae" && h.NationMapIndex == kor.MapIndex),
            "what North Korea counts as homeland and South Korea holds is at most the known split piece (item 30), owned by South Korea on the map");
    }

    static void HomelandRussian()
    {
        string They(int n) => Loc.Format(Plural.Key("dyn.ui.revanchism_they_claim_fmt", n), n, "X");
        Check(They(1).Contains("1 регион,") && They(2).Contains("2 региона,") && They(5).Contains("5 регионов,"), "three forms in Russian: " + They(1) + " / " + They(2) + " / " + They(5));
    }

    static void GuaranteeIcons()
    {
        InterfaceSkin.ResetCatalog();
        foreach (var caption in new[] { "Guarantee", "Request guarantee", "Grant guarantee", "Withdraw guarantee" })
            Check(CampaignUiCatalog.ActionIcon(caption).Length > 0, "the button '" + caption + "' has an icon role");
    }

    static void PhoneEmulationProfile()
    {
        // A 16 GB desktop through the code GodotPlatformBridge.EmulatePhone runs.
        var pc = new PlatformSnapshot(
            OsName: "Windows", HasMobileFeature: false, HasTouchscreen: false, ScreenWidthPx: 2560, ScreenHeightPx: 1440, ScreenDpi: 96f,
            SafeAreaRawPx: SafeAreaInsets.FromRects(2560, 1440, 0, 0, 2560, 1440), SystemMemoryMb: 16384, IsLowEndGpu: false, ViewportHeightLogical: 1080f);
        var plain = PlatformProfile.Evaluate(pc);
        var emulated = PlatformProfile.Evaluate(PhoneEmulation.Apply(pc, 720f));
        Check(!plain.ShouldUseCompactTextureBudget, "a 16 GB desktop keeps the full texture budget");
        Check(emulated.IsTouchPrimary && emulated.GraphicsQualityTier == PlatformGraphicsTier.MobileMedium,
            "the emulated phone is touch-first and takes a mobile graphics tier");
        Check(emulated.ShouldUseCompactTextureBudget, "the emulated phone reports the S22's 8 GB, so it takes the compact texture budget a PC would not");
    }
}
