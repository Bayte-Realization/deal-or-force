// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class RegionalAccountsTests
{
    private const long People = 55_948_156;
    private readonly record struct Books(float Output, float Cash, float Debt, float DebtArrears, float Bills)
    {
        public static Books Of(Nation n) => new(n.Gdp, n.Treasury, n.PublicDebt, n.DebtArrears, n.PaymentArrears);
        public static Books operator +(Books a, Books b) => new(a.Output + b.Output, a.Cash + b.Cash,
            a.Debt + b.Debt, a.DebtArrears + b.DebtArrears, a.Bills + b.Bills);
    }

    [TestSuite("--regional-accounts-only", Order = 2927, IncludeInDefaultRun = true,
        Description = "Two regions leaving by agreement or uprising retain the same population and accounts.")]
    public static void Run()
    {
        foreach (long people in new[] { 13_987_039L, 2544L })
        foreach (float cash in new[] { 30f, -3f })
        {
            var signed = Divide(people, cash, false, 0);
            var rising = Divide(people, cash, true, 0);
            Require(signed == rising, $"same accounts by both routes, residents {people}, treasury {cash}");
        }
        foreach (bool armed in new[] { false, true })
        foreach (float cash in new[] { 30f, -3f })
            Divide(2544L, cash, armed, 1.25f);
        RejectNonFiniteParent();
    }

    private static Books Divide(long people, float cash, bool armed, float fund)
    {
        var c = World(people, cash);
        var parent = c.Nations[0];
        var earlier = Books.Of(parent) with { Cash = cash + fund };
        var options = Release();
        if (fund > 0)
        {
            var former = c.AddNation(new Nation { Tag = "FMR", MapIndex = 511, Name = "Assembly", Treasury = fund,
                Movement = new MovementState { Id = "exile_fmr", Exile = true, Landless = true,
                    Homeland = { "sec_1", "sec_2" } } });
            c.Fallen.Add(former.Id);
            options.RestoredTag = former.Tag;
        }
        var result = armed ? SecessionEvents.Uprising(c, parent, c.States.Skip(1).ToArray(), null)?.Seceded :
            CountryRelease.Release(c, parent, options, out _);
        string label = $"armed={armed} residents={people} cash={cash} fund={fund}";
        Require(result != null && (fund == 0 || result.Tag == "FMR") && result.Population == people &&
            parent.Population == People - people && c.StatesOf(result).Length == 2, label + " population and regions");
        Require(result.ProductionReferencePopulation == people, label + " productive base uses the returning population");
        Require(!c.Fallen.Contains(result.Id) && result.Movement is null, label + " restored sovereign seat");
        float share = (float)(people / (double)People);
        var child = Books.Of(result);
        var total = Books.Of(parent) + child;
        Require(Close(child.Output, 601f * share) && Close(child.Debt, 40f * share) &&
            Close(child.DebtArrears, .875f * share) && Close(child.Bills, 2.375f * share), label + " proportional accounts");
        Require(Close(child.Cash, fund + Math.Max(0, cash) * share) && (cash >= 0 || parent.Treasury == cash),
            label + " the new treasury keeps only its existing fund and its share of positive cash");
        Require(Close(total.Output, earlier.Output) && Close(total.Cash, earlier.Cash) &&
            Close(total.Debt, earlier.Debt) && Close(total.DebtArrears, earlier.DebtArrears) &&
            Close(total.Bills, earlier.Bills), label + " national accounts conserved");
        Console.WriteLine(FormattableString.Invariant(
            $"REGION_BOOKS armed={armed} residents={people} cash={cash:R} fund={fund:R} gdp={child.Output:R} treasury={child.Cash:R} debt={child.Debt:R} interest={child.DebtArrears:R} bills={child.Bills:R}"));
        return child;
    }

    private static CountryRelease.ReleaseOptions Release() =>
        new() { StateMapIndices = new() { 3002, 3003 }, AsSubject = false, Culture = "english" };

    private static void RejectNonFiniteParent()
    {
        var c = World(2544, 30);
        var parent = c.Nations[0];
        parent.DebtArrears = float.NaN;
        Require(!CountryRelease.CanRelease(c, parent, Release(), out var why) && !string.IsNullOrEmpty(why),
            "invalid accounts rejected in the preview");
        Require(CountryRelease.Release(c, parent, Release(), out _) == null &&
            SecessionEvents.Uprising(c, parent, c.States.Skip(1).ToArray(), null) == null &&
            c.Nations.Count == 1 && c.StatesOf(parent).Length == 3, "no orphan seat or changed borders on invalid accounts");
    }

    private static Campaign World(long departing, float cash)
    {
        var c = new Campaign(730) { ScenarioId = "regional_accounts" };
        var n = c.AddNation(new Nation { Tag = "ORT", MapIndex = 501, Name = "Original", Population = People,
            Government = "presidential_republic", Stability = .8f, WarSupport = .8f, CapitalStateMapIndex = 3001,
            Gdp = 601f, PublicDebt = 40f, DebtArrears = .875f, PaymentArrears = 2.375f,
            ManpowerReserve = 20000, DebtInitialized = true, DebtMechanicActive = true });
        long first = departing / 3;
        foreach (long population in new[] { People - departing, first, departing - first })
        {
            var region = new ScenarioState { Id = "sec_" + c.States.Count, Name = "Site " + c.States.Count,
                MapIndex = 3001 + c.States.Count, NationId = n.Tag, NationMapIndex = n.MapIndex, Population = population };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "english", Size = population });
            c.States.Add(region);
        }
        c.InvalidateStateIndex();
        var cells = Enumerable.Range(0, 384).Select(i => (ushort)(3001 + i % 48 / 16)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, Enumerable.Repeat((ushort)501, cells.Length).ToArray(), 48, 8, _ => false));
        c.ConfigureSinglePlayer(n.Id);
        n.CapitalStateMapIndex = 3001;
        // AddNation settles opening overdrafts. Model a later cash deficit
        // just before the two routes divide the regions, not a starting debt.
        n.Treasury = cash;
        return c;
    }

    private static bool Close(float a, float b) => MathF.Abs(a - b) <= 2e-6f * MathF.Max(.001f, MathF.Abs(b));

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Partition: " + description);
        Console.WriteLine("PASS partition " + description);
    }
}
