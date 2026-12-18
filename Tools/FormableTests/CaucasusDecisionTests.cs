using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class CaucasusDecisionTests
{
    private sealed record Story(string Tag, string Entry, string First, string Second, int Wait,
        float OpeningShare, float FirstShare, float SecondShare)
    {
        public string Id(string key) => $"h1619_{Tag.ToLowerInvariant()}_{key}";
    }

    private static readonly Story[] Stories =
    {
        new("KZY", "route", "turns", "escort", 60, .0005f, .0025f, .001f),
        new("KBT", "fords", "approaches", "guests", 45, .0004f, .003f, .001f),
        new("MCH", "council", "relief", "watch", 30, .0004f, .002f, .0007f)
    };

    [TestSuite("--caucasus-decisions-only", Order = 3406, IncludeInDefaultRun = false,
        Description = "Kuban, Terek and Michik choices, army quotes, cabinet, eligibility and save continuity")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            foreach (var s in Stories)
            {
                var n = c.NationByTag(s.Tag);
                Check(n is not null && !n.IsHuman, s.Tag + " starts under AI");
                Quote(c, n);
                foreach (var key in new[] { s.Entry, s.First, s.Second })
                {
                    var d = Def(s.Id(key));
                    Check(d.Chapter is not null && d.AiWillDo == "ai_" + d.Id && ScriptLibrary.HasScore(d.AiWillDo) &&
                          !DecisionCatalog.Visible(c, c.NationByTag("CIR"), d) &&
                          DecisionCatalog.Visible(c, n, d) == (key == s.Entry), d.Id + " country and chapter gate");
                }
            }

            // Every branch starts with identical funds, manpower and date. No weekly income is credited.
            var start = SaveSystem.ExportNetworkSnapshot(c, "");
            foreach (var s in Stories)
            {
                var n = c.NationByTag(s.Tag);
                var opening = Def(s.Id(s.Entry));
                var cash = n.Treasury;
                AiStatecraft.RunTheCabinet(c, n);
                Check(n.DecisionAvailableDay.ContainsKey(opening.Id) && n.Treasury == cash - n.Gdp * s.OpeningShare,
                    s.Tag + " cabinet pays the opening cost from its actual treasury");
            }
            Later(c, 60);
            foreach (var s in Stories)
            {
                var n = c.NationByTag(s.Tag);
                var cash = n.Treasury;
                AiStatecraft.RunTheCabinet(c, n);
                Check(n.DecisionAvailableDay.ContainsKey(s.Id(s.First)) && !n.DecisionAvailableDay.ContainsKey(s.Id(s.Second)) &&
                    n.Treasury == cash - n.Gdp * s.FirstShare, s.Tag + " cabinet chooses the peacetime option at full cost");
            }

            foreach (var s in Stories)
            {
                var world = Load(start);
                world.ConfigureSinglePlayer(world.NationByTag(s.Tag).Id);
                var n = world.Player;
                var cost = DecisionCatalog.Cost(n, Def(s.Id(s.Entry)));
                var cash = n.Treasury;
                n.Treasury = cost / 2;
                Take(world, n, s.Id(s.Entry));
                Check(n.Treasury == cost / 2 && !n.DecisionAvailableDay.ContainsKey(s.Id(s.Entry)),
                    s.Tag + " insufficient cash prevents opening");
                n.Treasury = cash;
                Commit(world, n, s.Id(s.Entry), s.OpeningShare);
                Later(world, s.Wait - 1);
                var fork = SaveSystem.ExportNetworkSnapshot(world, "");
                foreach (var first in new[] { true, false })
                    Choose(Load(fork), s, first);
                world.Date = new GameDate(1622, 1, 1);
                cash = n.Treasury;
                foreach (var name in new[] { s.First, s.Second })
                {
                    Take(world, n, s.Id(name));
                    Check(!DecisionCatalog.Visible(world, n, Def(s.Id(name))) && n.Treasury == cash &&
                        !n.DecisionAvailableDay.ContainsKey(s.Id(name)), s.Id(name) + " expired");
                }
            }
            ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            foreach (var s in Stories)
                Check(DecisionCatalog.Find(s.Id(s.Entry)) is null && !ScriptLibrary.HasScore("ai_" + s.Id(s.Entry)),
                    s.Tag + " story and cabinet score left with the 1619 scenario");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
        }
    }

    private static void Quote(Campaign c, Nation n)
    {
        var regions = QuickAmountRules.EligibleRecruitRegions(c, n).ToArray();
        Check(regions.Length > 0, n.Tag + " has an eligible recruitment region");
        var troops = MilitaryBootstrap.Personnel(n.Tag, n.Population);
        var divisions = c.Armies.Count(a => a.NationId == n.Id);
        Console.WriteLine(FormattableString.Invariant($"MARCHES {n.Tag} pop={n.Population} gdp={n.Gdp:R} treasury={n.Treasury:R} soldiers={troops:R} formations={divisions} reserve={n.ManpowerReserve:R}"));
        foreach (var t in UnitTypeCatalog.All.Where(t => RecruitmentSystem.IsTemplateAvailable(c, n, t.Id)))
        {
            var price = RecruitmentSystem.TotalBatchCost(c, n, t, 1, MobilisationMode.Standard, out var extra);
            var reasons = regions.Select(r => RecruitmentSystem.Validate(c, n.Id, r.MapIndex, t.Id, 1)).Distinct().ToArray();
            Console.WriteLine(FormattableString.Invariant($"RECRUIT {n.Tag} {t.Id} need={t.RecruitmentPersonnel} days={t.TrainingDays} cost={price:R} extra={extra:R} ok={reasons.Contains("")} reasons={string.Join("|", reasons)}"));
        }
    }

    private static void Choose(Campaign c, Story s, bool first)
    {
        var n = c.NationByTag(s.Tag);
        var key = first ? s.First : s.Second;
        var id = s.Id(key);
        var alternative = s.Id(first ? s.Second : s.First);
        var cash = n.Treasury;
        Take(c, n, id);
        Check(Def(id).Chapter.Wait(c, n) == 1 && n.Treasury == cash && !n.DecisionAvailableDay.ContainsKey(id),
            id + " locked one day before the deadline after reloading");
        Later(c, 1);
        Check(!DecisionCatalog.IsBlocked(c, n, Def(alternative)), alternative + " available too");
        var home = c.StatesOf(n).First();
        var unrest = home.Radicalism;
        var living = home.StandardOfLiving;
        var stability = n.Stability;
        var credit = n.CreditConfidence;
        var capacity = n.ConstructionCapacity;
        var support = n.WarSupport;
        var prestige = n.Prestige;
        var manpower = n.ManpowerReserve;
        int armies = c.Armies.Count;
        Commit(c, n, id, first ? s.FirstShare : s.SecondShare);
        static bool Near(float actual, float want) => MathF.Abs(actual - want) < .00001f;
        Check(key switch
        {
            "turns" => Near(n.Stability, stability + .016f),
            "escort" => Near(n.Prestige, prestige + 2f) && Near(home.Radicalism, unrest + .006f),
            "approaches" => Near(n.ConstructionCapacity, capacity + .016f),
            "guests" => Near(n.CreditConfidence, credit + .018f) && Near(n.WarSupport, support - .008f),
            "relief" => Near(home.StandardOfLiving, living + .012f) && Near(n.WarSupport, support - .009f),
            "watch" => Near(n.WarSupport, support + .021f) && Near(home.Radicalism, unrest + .007f),
            _ => false
        }, id + " intended benefits and costs");
        cash = n.Treasury;
        Take(c, n, alternative);
        Take(c, n, id);
        Check(!DecisionCatalog.Visible(c, n, Def(alternative)) && !n.DecisionAvailableDay.ContainsKey(alternative) &&
            n.Treasury == cash && n.ManpowerReserve == manpower && c.Armies.Count == armies,
            id + " closes the alternative and grants no free forces");
    }

    private static DecisionDefinition Def(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing " + id);

    private static void Take(Campaign c, Nation n, string id) =>
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = id }.Apply(c);

    private static void Commit(Campaign c, Nation n, string id, float share)
    {
        var cash = n.Treasury;
        var cost = DecisionCatalog.Cost(n, Def(id));
        Check(cost == n.Gdp * share && cost > 0 && !DecisionCatalog.IsBlocked(c, n, Def(id)), id + " affordable");
        Take(c, n, id);
        Check(n.Treasury == cash - cost && n.DecisionAvailableDay.ContainsKey(id), id + " booked");
    }

    private static Campaign Load(byte[] data)
    {
        var result = SaveSystem.ImportNetworkSnapshot(data, "");
        Check(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _), "reload " + result.Warning);
        return result.Campaign;
    }

    private static void Later(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Caucasus choices: " + label);
        Console.WriteLine("PASS Caucasus choices " + label);
    }
}
