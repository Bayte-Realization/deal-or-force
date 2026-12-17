using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class SoundDuesDecisionTests
{
    private const string Prefix = "h1854_sound_dues_";
    private const string Audit = Prefix + "audit", Ports = Prefix + "ports", Reserve = Prefix + "reserve";

    [TestSuite("--sound-dues-only", Order = 3148, IncludeInDefaultRun = false,
        Description = "Denmark's 1854 Sound Dues: domestic choices, real agenda, funding, save and era boundaries.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try
        {
            foreach (var scenario in new[] { "1619", "1986", "2024" })
            {
                Open(scenario);
                Check(!DecisionCatalog.All.Any(d => d.Id.StartsWith(Prefix, StringComparison.Ordinal)) &&
                    !ScriptLibrary.HasScore("ai_" + Audit), scenario + " cannot load 1854 content");
            }

            var c = Open("1854");
            Check(ScenarioWorldCheck.AttachMap(c, out _), "the opening uses the real 1854 map");
            var dnk = c.NationByTag("DNK") ?? throw new Exception("Missing Denmark");
            c.ConfigureSinglePlayer(dnk.Id);
            var pru = c.NationByTag("PRU") ?? throw new Exception("Missing Prussia");
            Check(!Rows(c, pru).Any() && DecisionCatalog.IsBlocked(c, pru, Find(Audit)), "Denmark owns the story");
            Check(Rows(c, dnk).Single().Id == Audit, "the real decisions agenda initially shows only the audit");
            Check(Rows(c, dnk).All(row => Loc.Get(row.Name) != row.Name && Loc.Get(row.Description) != row.Description),
                "the audit card has real display text");
            dnk.PoliticalPoints = 100;
            Check(Row(c, dnk, Audit).State == AgendaWorkspace.Status.Ready && dnk.Treasury > DecisionCatalog.Cost(dnk, Find(Audit)),
                "1854 starting cash can afford the audit");
            var openingCash = dnk.Treasury;
            dnk.Treasury = 0;
            Take(c, dnk, Audit);
            Check(Row(c, dnk, Audit).State == AgendaWorkspace.Status.Blocked &&
                !dnk.DecisionAvailableDay.ContainsKey(Audit) && dnk.PoliticalPoints == 100, "unfunded audit writes no flag and charges nothing");
            dnk.Treasury = openingCash;
            Take(c, dnk, Audit);
            Check(Row(c, dnk, Audit).State == AgendaWorkspace.Status.Completed && dnk.PoliticalPoints == 96 &&
                Near(openingCash - dnk.Treasury, DecisionCatalog.Cost(dnk, Find(Audit))), "audit spends its real costs once");
            Advance(c, 89);
            var (cash, points) = (dnk.Treasury, dnk.PoliticalPoints);
            Take(c, dnk, Ports);
            Take(c, dnk, Reserve);
            Check(Row(c, dnk, Ports).State == AgendaWorkspace.Status.Blocked &&
                Row(c, dnk, Reserve).State == AgendaWorkspace.Status.Blocked &&
                dnk.Treasury == cash && dnk.PoliticalPoints == points, "both branches wait 90 days without spending");
            Advance(c, 1);
            Check(Row(c, dnk, Ports).State == AgendaWorkspace.Status.Ready &&
                Row(c, dnk, Reserve).State == AgendaWorkspace.Status.Ready &&
                Rows(c, dnk).All(row => Loc.Get(row.Name) != row.Name && Loc.Get(row.Description) != row.Description),
                "exactly 90 days unlocks two localized agenda choices");
            Check(DecisionCatalog.Cost(dnk, Find(Ports)) > DecisionCatalog.Cost(dnk, Find(Reserve)),
                "trade-first branch has a higher upfront cost");
            var (productivity, construction, confidence, debt) = (dnk.Productivity, dnk.ConstructionCapacity, dnk.CreditConfidence, dnk.PublicDebt);
            Check(Score(c, dnk, Ports) > Score(c, dnk, Reserve) &&
                Score(c, dnk, Audit) > c.Defines.AiDecisionThreshold, "ordinary cabinet weighs the port response and can open the story");
            dnk.PublicDebt = dnk.Gdp;
            Check(Score(c, dnk, Reserve) > Score(c, dnk, Ports), "an indebted cabinet prefers the budget response");
            dnk.PublicDebt = debt;
            Take(c, dnk, Ports);
            Check(Near(cash - dnk.Treasury, DecisionCatalog.Cost(dnk, Find(Ports))) && dnk.PoliticalPoints == points - 10 &&
                Near(dnk.Productivity - productivity, .010f) && Near(dnk.ConstructionCapacity - construction, .025f) &&
                dnk.CreditConfidence == confidence && dnk.PublicDebt == debt, "ports pay domestic costs for productive capacity, with no transfer or debt issuance");
            var after = (dnk.Treasury, dnk.PoliticalPoints, dnk.Productivity, dnk.ConstructionCapacity);
            Take(c, dnk, Reserve);
            Take(c, dnk, Ports);
            Check(!Rows(c, dnk).Any(row => row.Id == Reserve) &&
                after == (dnk.Treasury, dnk.PoliticalPoints, dnk.Productivity, dnk.ConstructionCapacity),
                "choice excludes the other card and cannot charge twice");
            var folder = Directory.CreateTempSubdirectory("dof-sound-dues-");
            SaveLoadResult save;
            try
            {
                SaveSystem.Save(folder.FullName, "chapter", c, "");
                save = SaveSystem.Load(folder.FullName, "chapter", "");
            }
            finally
            {
                foreach (var file in folder.EnumerateFiles()) file.Delete();
                folder.Delete();
            }
            var loaded = save.Campaign?.NationByTag("DNK");
            Check(save.Success && loaded is not null &&
                loaded.DecisionAvailableDay.GetValueOrDefault(Ports) == dnk.DecisionAvailableDay[Ports] &&
                Near(loaded.Productivity, dnk.Productivity) && !Rows(save.Campaign, loaded).Any(row => row.Id == Reserve),
                "real campaign save round-trip keeps the port result and exclusivity: " + save.Warning);
            c.Date = new GameDate(1857, 4, 1);
            Check(!Rows(c, dnk).Any(), "decisions close after the historical window");

            c = Open("1854");
            dnk = c.NationByTag("DNK");
            dnk.PoliticalPoints = 100;
            Take(c, dnk, Audit);
            Advance(c, 90);
            (cash, points, productivity, construction, confidence, debt) =
                (dnk.Treasury, dnk.PoliticalPoints, dnk.Productivity, dnk.ConstructionCapacity, dnk.CreditConfidence, dnk.PublicDebt);
            Take(c, dnk, Reserve);
            Check(Near(cash - dnk.Treasury, DecisionCatalog.Cost(dnk, Find(Reserve))) && dnk.PoliticalPoints == points - 7 &&
                Near(dnk.CreditConfidence - confidence, .035f) && dnk.Productivity == productivity &&
                dnk.ConstructionCapacity == construction && dnk.PublicDebt == debt && !Rows(c, dnk).Any(row => row.Id == Ports),
                "budget branch buys confidence rather than ports, without foreign payment or new debt");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static Campaign Open(string id) =>
        ScenarioLibrary.Create(ScenarioLibrary.Find(id) ?? throw new Exception("Missing scenario " + id), 42);
    private static DecisionDefinition Find(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing decision " + id);
    private static float Score(Campaign c, Nation n, string id) => ScriptLibrary.Score(c, n, Find(id).AiWillDo);
    private static AgendaWorkspace.Entry Row(Campaign c, Nation n, string id) => Rows(c, n).Single(row => row.Id == id);
    private static IEnumerable<AgendaWorkspace.Entry> Rows(Campaign c, Nation n) =>
        AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions).Where(row => row.Id.StartsWith(Prefix, StringComparison.Ordinal));
    private static void Take(Campaign c, Nation n, string id) => new TakeDecisionCommand { IssuerId = n.Id, DecisionId = id }.Apply(c);
    private static void Advance(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }
    private static bool Near(float actual, float expected) => MathF.Abs(actual - expected) < .00001f;
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL Sound Dues: " + label);
        Console.WriteLine("PASS Sound Dues: " + label);
    }
}
