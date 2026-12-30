using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Opt in per scenario. An absent switch on an older save keeps the legacy rules.
    public bool ServicePoolEnabled { get; set; }
    public float ServiceMajorCeiling { get; set; } = 1.15f;
    public float ServiceTotalCeiling { get; set; } = 1.50f;
    public float ServiceMajorIntake { get; set; } = 1.5f;
}

public readonly record struct ServiceSnapshot(
    long WorkingAge, long Eligible, long Serving, long Training, long Recovering, long Captive,
    long Available, long Headroom, long ExpectedIntake, long WeeklyIntake, long WeeklyChange,
    bool HasWeek, bool Invaded, bool MajorWar, bool TotalWar, float CeilingShare,
    float Divisions, int Batches);

/// <summary>
/// A person's status changes, not their residence. The free trained reserve is the
/// existing saved Nation.ManpowerReserve. No new population, unit or service ledger.
/// </summary>
public static class ServicePool
{
    public static bool Enabled(Campaign c) => c?.Defines.ServicePoolEnabled == true;
    private static bool Applies(Campaign c, Nation n) => Enabled(c) && n is { Movement: null };

    private struct Taken
    {
        public long Serving, Training;
        public double Wounded, Prisoners;
        public int Intensity, Batches;
        public float Divisions;
        public bool Invaded;
        public long Busy => Serving + Training + Count(Wounded) + Count(Prisoners);
    }

    private readonly record struct Week(int Day, long Closing, long Intake, long Change, bool Complete);
    private sealed class Book
    {
        // Diagnostic history and scratch only. A simulation decision must never depend
        // on a HUD having (or not having) asked for a snapshot.
        internal readonly Dictionary<int, Week> Reports = new();
        internal readonly Dictionary<int, Taken> Weekly = new(), Market = new(), Preview = new();
        internal (long Hours, int Revision, int Map, int Wars, int Armies, int Queue, int Support, int Training) PreviewKey;
        internal bool HasPreview;
    }

    private static readonly ConditionalWeakTable<Campaign, Book> Books = new();
    private static long Count(double people) => double.IsFinite(people) && people > 0
        ? (long)Math.Min(people, long.MaxValue / 2d) : 0L;

    // Partisans.Reform musters whole people from one region at a time. A fighter
    // waiting to return cannot fill a second call-up or take a civilian job.
    private static long InHiding(Nation nation)
    {
        if (nation is null) return 0;
        long total = 0;
        foreach (var men in nation.FightersGoneToGround.Values) total += Count(men);
        return total;
    }

    private static Taken CountHidden(Campaign c, Dictionary<int, Taken> all, int only)
    {
        if (all is null) return new Taken { Serving = InHiding(c.NationById(only)) };
        all.Clear();
        foreach (var nation in c.Nations)
            if (nation.FightersGoneToGround.Count > 0)
                all[nation.Id] = new Taken { Serving = InHiding(nation) };
        return default;
    }

    // A single linear census for the economic or military pass. For live commands
    // we can instead inspect just one country, without building a dictionary.
    private static Taken Census(Campaign c, Dictionary<int, Taken> all, int only = -1)
    {
        var one = CountHidden(c, all, only);
        ref Taken Row(int id, ref Taken single)
        {
            if (all is null) return ref single;
            return ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(all, id, out _);
        }
        foreach (var a in c.Armies)
        {
            int id = a.LentById >= 0 ? a.LentById : a.NationId;
            if (only >= 0 && id != only && a.NationId != only) continue;
            if (only < 0 || a.NationId == only)
                Row(a.NationId, ref one).Divisions += Math.Max(0, a.Divisions);
            if (a.ContractUntilDay >= 0 || only >= 0 && id != only) continue;
            ref var row = ref Row(id, ref one);
            row.Serving += Math.Max(0, a.Personnel) + a.SowingLeave;
            row.Wounded += Math.Max(0, a.Recovering);
        }
        foreach (var order in c.Recruitment)
        {
            if (only >= 0 && order.NationId != only) continue;
            ref var row = ref Row(order.NationId, ref one);
            row.Training += Math.Max(0, order.PersonnelPerDivision) * (long)Math.Max(0, order.Count);
            row.Batches++;
        }
        // Support strength includes equipment and readiness. It is not a head count.
        foreach (var unit in c.SupportFormations)
            if ((only < 0 || unit.NationId == only) && SupportTypeCatalog.TryGet(unit.TypeId, out var type))
                Row(unit.NationId, ref one).Serving += Math.Max(0, type.Personnel);
        foreach (var order in c.SupportOrders)
            if (only < 0 || order.NationId == only)
                Row(order.NationId, ref one).Training += Math.Max(0, order.Personnel);

        foreach (var war in Warfare.OpenWars(c))
        {
            if (war is null || war.Ended) continue;
            if (only >= 0)
            {
                if (!war.Involves(only)) continue;
                one.Prisoners += Math.Max(0, war.Prisoners.GetValueOrDefault(only));
                one.Intensity = Math.Max(one.Intensity, war.Intensity);
                one.Invaded |= (war.IsAttacking(only) ? war.AttackerOccupiedValue : war.DefenderOccupiedValue) > .02f;
                continue;
            }
            for (int i = 0; i < 2; i++)
            {
                bool side = i == 0;
                bool invaded = (side ? war.AttackerOccupiedValue : war.DefenderOccupiedValue) > .02f;
                foreach (var id in war.Side(side))
                {
                    ref var row = ref Row(id, ref one);
                    row.Intensity = Math.Max(row.Intensity, war.Intensity);
                    row.Invaded |= invaded;
                }
            }
            foreach (var pair in war.Prisoners)
                Row(pair.Key, ref one).Prisoners += Math.Max(0, pair.Value);
        }
        return one;
    }

    private static long Ceiling(Campaign c, ServiceLimits limits, int intensity)
    {
        var d = c.Defines;
        float multiplier = intensity >= 2 ? d.ServiceTotalCeiling : intensity == 1 ? d.ServiceMajorCeiling : 1f;
        return Math.Min(ServiceEligibility.FitPopulation(c, limits.WorkingAge),
            Count(limits.Eligible * (double)Math.Clamp(multiplier, 0f, 4f)));
    }

    private static long Capacity(Campaign c, Nation n, Taken t) =>
        Math.Max(0, Ceiling(c, ServiceEligibility.Evaluate(c, n), t.Intensity) - t.Busy);

    public static float AvailableNow(Campaign c, Nation n)
    {
        if (n is null) return 0f;
        if (!Applies(c, n)) return n.ManpowerReserve;
        return Math.Min(Math.Max(0, n.ManpowerReserve), Capacity(c, n, Census(c, null, n.Id)));
    }

    public static long Room(Campaign c, Nation n) => !Applies(c, n) ? 0 :
        Math.Max(0, Capacity(c, n, Census(c, null, n.Id)) - Count(n.ManpowerReserve));

    public static float CallUp(Campaign c, Nation n, float requested)
    {
        if (!Applies(c, n) || !float.IsFinite(requested) || requested <= 0f) return 0;
        var before = n.ManpowerReserve;
        var capacity = Capacity(c, n, Census(c, null, n.Id));
        if (before >= capacity) return 0f;
        n.ManpowerReserve = Math.Min(capacity, before + requested);
        return n.ManpowerReserve - before;
    }

    // Rules are in headcounts per year or per seven days. A country in two total
    // wars gets one call, not two. Occupation accelerates it only once as well.
    private static double Intake(Campaign c, Nation n, ServiceLimits limits, Taken t)
    {
        var d = c.Defines;
        int days = Math.Max(1, d.EconomyTickDays);
        double rate = Math.Max(0f, d.ManpowerGrowthPerYear) * days / 365d;
        if (t.Intensity >= 1) rate *= Math.Clamp(d.ServiceMajorIntake, 0f, 10f);
        if (t.Invaded) rate *= Math.Max(1f, d.MobilisationMultiplier * Math.Max(.25f, n.WarSupport));
        if (t.Intensity >= 2) rate += Math.Max(0f, d.TotalWarMobilisation) * days / 7d;
        return Math.Max(0d, n.Population * rate * limits.IntakeFactor);
    }

    private static float Restricted(float reserve, long capacity) => Math.Min(Math.Max(0f, reserve), capacity);

    // Used immediately after the population recount on a secession. Existing troops
    // and training commitments survive even when they alone exceed the civil limit.
    internal static void Reconcile(Campaign c, Nation n)
    {
        if (Applies(c, n)) n.ManpowerReserve = AvailableNow(c, n);
    }

    internal static void Start(Campaign c)
    {
        if (!Enabled(c)) return;
        var b = Books.GetOrCreateValue(c);
        Census(c, b.Weekly);
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null) continue;
            var t = b.Weekly.GetValueOrDefault(n.Id);
            n.ManpowerReserve = Restricted(n.ManpowerReserve, Capacity(c, n, t));
            b.Reports[n.Id] = new(c.ElapsedDays, Count(n.ManpowerReserve), 0, 0, false);
        }
    }

    internal static void Mobilise(Campaign c)
    {
        var b = Books.GetOrCreateValue(c);
        Census(c, b.Weekly);
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null) continue;
            var t = b.Weekly.GetValueOrDefault(n.Id);
            var limits = ServiceEligibility.Evaluate(c, n);
            var free = Math.Max(0, Ceiling(c, limits, t.Intensity) - t.Busy);
            var before = Restricted(n.ManpowerReserve, free);
            var intake = Intake(c, n, limits, t);
            // When eligible headroom remains unmustered (e.g. after enacting an expanded service law
            // or rebuilding a small realm's levy in 1619/1854), draw naturally towards the legal cap
            // rather than waiting years on demographic growth alone.
            if (c.HistoricalEra is { Continuous: true } && free > before && limits.IntakeFactor > 0f)
            {
                var gap = free - before;
                var muster = gap * 0.08 * Math.Max(0.5, limits.IntakeFactor);
                if (muster > intake) intake = muster;
            }
            // Keep fractional accrual in the existing float so a village can accumulate one recruit.
            n.ManpowerReserve = (float)Math.Min(free, before + intake);
            long closing = Count(n.ManpowerReserve);
            bool full = b.Reports.TryGetValue(n.Id, out var previous) &&
                previous.Day + Math.Max(1, c.Defines.EconomyTickDays) == c.ElapsedDays;
            b.Reports[n.Id] = new(c.ElapsedDays, closing, closing - Count(before), full ? closing - previous.Closing : 0, full);
        }
        b.HasPreview = false;
    }

    // Prepared on the main simulation thread just before parallel market calculation.
    internal static void PrepareEconomy(Campaign c)
    {
        if (Enabled(c)) Census(c, Books.GetOrCreateValue(c).Market);
    }

    internal static long UnavailableWorkers(Campaign c, Nation n) => Applies(c, n) &&
        Books.TryGetValue(c, out var b) ? b.Market.GetValueOrDefault(n.Id).Busy : 0;

    // Caller holds a simulation read fence. The first request builds one table;
    // repeated HUD and tooltip reads of that revision do not walk the army list.
    public static ServiceSnapshot Read(Campaign c, Nation n)
    {
        if (c is null || n is null) return default;
        var b = Books.GetOrCreateValue(c);
        var key = (c.ElapsedHours, c.StrategicRevision, c.MapRevision, c.WarRevision,
            c.Armies.Count, c.Recruitment.Count, c.SupportFormations.Count, c.SupportOrders.Count);
        Taken t;
        lock (b.Preview)
        {
            if (!b.HasPreview || key != b.PreviewKey)
            {
                Census(c, b.Preview);
                b.PreviewKey = key;
                b.HasPreview = true;
            }
            t = b.Preview.GetValueOrDefault(n.Id);
        }
        var limits = ServiceEligibility.Evaluate(c, n);
        var cap = Ceiling(c, limits, t.Intensity);
        var available = Applies(c, n) ? Count(Restricted(n.ManpowerReserve, Math.Max(0, cap - t.Busy))) : Count(n.ManpowerReserve);
        var room = Math.Max(0, cap - t.Busy - available);
        var next = Count((float)Math.Min(Math.Max(0, cap - t.Busy),
            Math.Max(0, n.ManpowerReserve) + Intake(c, n, limits, t)));
        var w = b.Reports.GetValueOrDefault(n.Id);
        return new(limits.WorkingAge, cap, t.Serving, t.Training, Count(t.Wounded), Count(t.Prisoners),
            available, room, Math.Max(0, next - available), w.Intake, w.Change,
            w.Complete, t.Invaded, t.Intensity >= 1, t.Intensity >= 2, n.Population > 0 ? cap / (float)n.Population : 0f,
            t.Divisions, t.Batches);
    }
}
