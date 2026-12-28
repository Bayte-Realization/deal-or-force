using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CapitalReview CapitalProposal;
}

public sealed partial class Defines
{
    public int AiCapitalFrontDays { get; set; } = 60;
    public int AiCapitalRecoveryDays { get; set; } = 180;
    public int AiCapitalGrowthDays { get; set; } = 540;
    public int AiCapitalGrowthBasisPoints { get; set; } = 250;
    public int AiCapitalQuietYears { get; set; } = 5;
}

/// <summary>Consecutive cabinet reviews of a real alternative. Missing in older saves.</summary>
public sealed class CapitalReview
{
    public int From, To, Since, Last;
    public string City, Reason;
    public int InitialShare;
    public float InitialOutput;
    public int GrowthConfirmedDay = -1;
}

/// <summary>A voluntary permanent move, independent of the emergency seat in CapitalCore.</summary>
public static class AiCapitalPolicy
{
    private const string Front = "capital_move_front";
    private const string Recovery = "capital_move_recovery";
    private const string Growth = "capital_move_growth";

    private readonly record struct Choice(ScenarioState Region, string City, string Reason, int Share, double Score);

    // Called in the serial part of the economic review. One long interruption discards the proposal.
    public static bool Review(Campaign c, Nation n, bool atWar)
    {
        if (n is null) return false;
        var plan = n.CapitalProposal;
        int today = c.ElapsedDays;
        if (plan is not null && (plan.From != n.CapitalProvinceId || plan.Last > today ||
            plan.Since > plan.Last || today - plan.Last > 45)) plan = null;
        var pick = Choose(c, n, atWar, plan);
        if (pick.Region is null)
        {
            n.CapitalProposal = null;
            return false;
        }

        if (plan is null || plan.To != pick.Region.MapIndex || plan.Reason != pick.Reason || plan.City != pick.City)
        {
            n.CapitalProposal = new CapitalReview
            {
                From = n.CapitalProvinceId, To = pick.Region.MapIndex, City = pick.City, Reason = pick.Reason,
                Since = today, Last = today, InitialShare = pick.Share,
                InitialOutput = pick.Reason == Growth ? pick.Region.RegionalOutputValue : 0f
            };
            return false;
        }
        plan.Last = today;
        if (!Mature(c.Defines, plan, today, pick)) return false;

        var old = CityKey(n);
        var order = new MoveCapitalCommand { IssuerId = n.Id, StateMapIndex = plan.To, CityId = plan.City };
        order.Apply(c);
        n.CapitalProposal = null;
        if (!order.Moved) return false;
        c.Chronicle.Record(c, plan.Reason, n.Id, subject: old, place: CityKey(n));
        return true;
    }

    private static string CityKey(Nation n) => string.IsNullOrEmpty(n.CapitalCityId)
        ? n.CapitalName : "city." + n.CapitalCityId + ".name";

    private static bool Mature(Defines rules, CapitalReview plan, int today, Choice pick)
    {
        int days = today - plan.Since;
        if (plan.Reason == Front) return days >= Math.Max(30, rules.AiCapitalFrontDays);
        if (plan.Reason == Recovery) return days >= Math.Max(30, rules.AiCapitalRecoveryDays);

        // A collapse at home also increases the other region's share. Its own output
        // must have grown as well, at two separate reviews after deliberations.
        int gain = Math.Clamp(rules.AiCapitalGrowthBasisPoints, 1, 10000);
        if (days < Math.Max(30, rules.AiCapitalGrowthDays) || pick.Share - plan.InitialShare < gain ||
            !(plan.InitialOutput > 0) || pick.Region.RegionalOutputValue <= plan.InitialOutput)
        {
            plan.GrowthConfirmedDay = -1;
            return false;
        }
        if (plan.GrowthConfirmedDay < 0 || plan.GrowthConfirmedDay > today) plan.GrowthConfirmedDay = today;
        return today - plan.GrowthConfirmedDay >= 21;
    }

    private static Choice Choose(Campaign c, Nation n, bool atWar, CapitalReview plan)
    {
        if (!Eligible(c, n)) return default;
        var home = c.StateByMapIndex(n.CapitalStateMapIndex);
        if (home is not { Population: > 0 } || home.NationMapIndex != n.MapIndex) return default;
        string reason = Pressure(c, n, home, atWar);
        if (reason is null) return default;

        Choice best = default;
        bool funded = false;
        foreach (var state in c.StatesOf(n))
        {
            bool pending = plan?.To == state.MapIndex && plan.Reason == reason;
            if (!Viable(c, n, home, state, reason, pending)) continue;
            if (!funded)
            {
                var money = AiFiscalPolicy.Assess(c, n, 0.005f);
                if (!money.CanSpend || money.DiscretionaryCash < CapitalCore.Cost(c, n)) return default;
                funded = true;
            }
            double score = Merit(state, n.Population);
            bool better = best.Region is null || score > best.Score ||
                (score == best.Score && state.MapIndex < best.Region.MapIndex);
            if (!pending && !better) continue;
            string city = ReachableCity(c, n, state, atWar);
            if (city is null) continue;
            var option = new Choice(state, city, reason, Share(home, state), score);
            // A cabinet finishes a funded, safe project even when another city overtakes
            // it in the ranking. Losing access, war damage and occupation still veto it.
            if (pending && city == plan.City) return option;
            if (better) best = option;
        }
        return best;
    }

    private static bool Eligible(Campaign c, Nation n)
    {
        if (c?.ProvinceMap is not { } map || c.ProvinceController is not { } control ||
            c.IsHumanControlled(n) || n.Landless || n.RetiredDay >= 0 || n.IsSubject || n.Population <= 0 ||
            n.GovernmentSeatProvinceId != 0 || !MechanicFeatures.SystemEnabled(c, nameof(CapitalCore))) return false;
        int p = n.CapitalProvinceId;
        if (p <= 0 || p > map.ProvinceCount || p >= control.Length || control[p] != n.MapIndex ||
            map.ProvinceToNation[p] != n.MapIndex || c.DestroyedProvinces.Contains(p)) return false;
        int cooldown = Math.Max(c.Defines.CapitalMoveIntervalDays, 365 * Math.Clamp(c.Defines.AiCapitalQuietYears, 0, 100));
        return (long)c.ElapsedDays - n.CapitalMovedDay >= cooldown && n.Treasury >= CapitalCore.Cost(c, n) &&
            c.StatesOf(n).Length > 1;
    }

    private static string Pressure(Campaign c, Nation n, ScenarioState home, bool atWar)
    {
        if (atWar)
        {
            var danger = CapitalPeril.Of(c, n, 2);
            if (danger.Danger <= 0 || danger.Fallen) return null;
            foreach (var battle in c.Battles)
                if (!battle.Ended && battle.ProvinceId == n.CapitalProvinceId) return null;
            return Front;
        }
        if (home.WarDamage >= 0.2f && home.Stability < 0.55f) return Recovery;
        return home.RegionalOutputValue > 0 && float.IsFinite(home.RegionalOutputValue) ? Growth : null;
    }

    private static bool Viable(Campaign c, Nation n, ScenarioState home, ScenarioState next, string reason, bool pending)
    {
        if (next == home || next.Unclaimed || next.NationMapIndex != n.MapIndex ||
            next.Population <= 0 || !(next.Stability >= 0.50f) || !(next.WarDamage < 0.10f) ||
            next.SecessionPressure >= 0.35f || next.Radicalism >= 0.5f ||
            next.OwnerSinceDay > 0 && c.ElapsedDays - next.OwnerSinceDay < 1095 ||
            c.ElapsedDays - next.LastFoughtDay < 90) return false;
        if (reason == Growth && !GrowthCentre(home, next, pending)) return false;
        if (reason == Recovery && next.Stability < home.Stability + 0.12f) return false;
        return TerritorialClaims.TitleOf(c, n, next) == TerritorialTitle.Homeland &&
            StabilityCore.OccupiedShare(c, next, n) <= 0f;
    }

    private static bool GrowthCentre(ScenarioState home, ScenarioState next, bool pending) =>
        next.Population >= 1.25 * home.Population &&
        next.RegionalOutputValue >= 1.25 * home.RegionalOutputValue && float.IsFinite(next.RegionalOutputValue) &&
        next.Stability >= home.Stability + (pending ? 0.05f : 0.08f) && next.Urbanization >= home.Urbanization &&
        next.Buildings.GetValueOrDefault(BuildingKind.Infrastructure) >
        home.Buildings.GetValueOrDefault(BuildingKind.Infrastructure);

    // Basis points within this pair of regions. Confirm growth only from real production.
    private static int Share(ScenarioState home, ScenarioState next)
    {
        double pop = next.Population / ((double)next.Population + home.Population);
        double total = (double)next.RegionalOutputValue + home.RegionalOutputValue;
        double output = total > 0 && double.IsFinite(total) ? next.RegionalOutputValue / total : 0;
        return (int)Math.Round(5000 * (pop + Math.Clamp(output, 0, 1)));
    }

    private static double Merit(ScenarioState state, long population)
    {
        double people = Math.Min(1d, 6d * state.Population / population);
        int roads = Math.Clamp(state.Buildings.GetValueOrDefault(BuildingKind.Infrastructure), 0, 5);
        return people + 0.1 * roads + state.Stability - state.WarDamage + 0.25 * state.Urbanization;
    }

    private static string ReachableCity(Campaign c, Nation n, ScenarioState state, bool atWar)
    {
        var map = c.ProvinceMap;
        var cities = CityCatalog.ProvincesOf(map);
        int city = CapitalCore.FirstCity(c, n, state.MapIndex, controlledOnly: true);
        if (city < 0) return null;
        int p = cities[city];
        if (p == n.CapitalProvinceId || atWar && CapitalPeril.At(c, n, p, 3, includeForeign: true).Danger > 0)
            return null;
        ushort own = (ushort)n.MapIndex;
        var path = map.FindOperationalRoute(n.CapitalProvinceId, p, own, own, c.ProvinceController);
        if (path.Length == 0) return null;
        int prev = n.CapitalProvinceId;
        foreach (var step in path)
        {
            if (map.ProvinceToNation[step] != own || c.DestroyedProvinces.Contains(step) ||
                LandCrossings.ClosedTo(c, map.CrossingBetween(prev, step), n.Id)) return null;
            prev = step;
        }
        return CityCatalog.All[city].Id;
    }
}
