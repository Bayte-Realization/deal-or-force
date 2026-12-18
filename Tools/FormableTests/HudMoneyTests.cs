using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

internal static class HudMoneyTests
{
    [TestSuite("--hud-money-only", Order = 3412, IncludeInDefaultRun = false,
        Description = "Treasury, sub-million weekly changes and a deficit with its unit in both HUDs.")]
    public static void Run()
    {
        var previous = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var ru = language == "russian";
                var thousand = ru ? "тыс." : "k";
                var million = ru ? "млн" : "M";
                Check(HudMoney.Split(.0002168f) == (ru ? "$216,8" : "$216.8", thousand), "KBT opening cash");
                Check(HudMoney.Split(.0002168f - .0001508f) == ("$66", thousand), "cash after a small purchase");
                Check(HudMoney.Split(-.0000474f) == (ru ? "−$47,4" : "−$47.4", thousand), "negative cash below 100k");
                Check(HudMoney.Split(.001f) == ("$1", million), "one million boundary");
                Check(HudMoney.Split(0f) == ("$0", "") && HudMoney.Change(0f, true) == "" &&
                      HudMoney.Change(0f) == "—", "literal zero has no direction or invented unit");
                var loss = HudMoney.Change(-.0474f, true).Replace("\u00a0", " ").Replace("\u202f", " ");
                Check(loss == (ru ? "▼$47,4 млн" : "▼$47.4M"), "Faryab weekly deficit retains the unit");
                Check(HudMoney.Change(-.0000474f) == "−" + Fmt.Money(.0000474f) &&
                      HudMoney.Change(.0002168f, true) == "▲" + Fmt.Money(.0002168f), "small weekly flows");
                Check(HudMoney.Detail(.0002168f) == Fmt.Money(.0002168f) &&
                      HudMoney.Detail(80f) == Fmt.MoneyExact(80f), "tooltips keep the relevant precision");
            }
        }
        finally { Loc.Language = previous; }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception($"HUD money ({Loc.Language}): {message}");
        Console.WriteLine($"PASS HUD money ({Loc.Language}): {message}");
    }
}
