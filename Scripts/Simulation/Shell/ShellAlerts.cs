using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation.Shell;

public enum ShellAlertSeverity
{
    Critical = 0,
    Warning = 1,
    Important = 2,
    Opportunity = 3,
    NextHint = 4
}

public sealed record ShellAlertEntry(
    string Id,
    string TopicKey,
    string Title,
    string Summary,
    ShellAlertSeverity Severity,
    CampaignAlertRoute Route,
    int TargetId,
    int DaysRemaining,
    string DeadlineLabel,
    bool IsViewed,
    bool Snoozable,
    bool IsNextHint,
    string Why = "",
    string RouteKind = "")
{
    internal CapitalPeril.Notice Capital { get; init; }
    internal WarScoreBadge Score { get; init; }
    internal int ConfirmedDay { get; init; } = -1;
}

public sealed record ShellOutlinerRow(
    string Id,
    string TopicKey,
    string Title,
    string Value,
    ShellAlertSeverity Severity,
    string RouteKind,
    int TargetId)
{
    public string Detail { get; init; } = "";
    public string Hint { get; init; } = "";
    public float Fraction { get; init; } = -1;
}

public sealed record ShellOutlinerGroup(
    string TopicKey,
    string Title,
    IReadOnlyList<ShellOutlinerRow> Rows);

public sealed record ShellAlertSnapshot(
    IReadOnlyList<ShellAlertEntry> Alerts,
    int HiddenAlertCount,
    IReadOnlyList<ShellOutlinerGroup> OutlinerGroups,
    bool NextHintShown,
    IReadOnlyList<ShellAlertEntry> More = null)
{
    /// <summary>What stands behind the "more" row, in the same order of weight. Never null.</summary>
    public IReadOnlyList<ShellAlertEntry> Rest => More ?? Array.Empty<ShellAlertEntry>();
}

/// <summary>
/// Unified alert + "Watching" outliner pipeline enforcing Rules 1-7:
/// single source of obligations, no top-bar / DEFCON duplication, ranking by what a matter costs
/// if it is left (MatterRanking, weights in common/attention) with one sentence on why it counts
/// now, non-truncating deadline labels, viewed checkmarks, "Next" strictly last in opening days,
/// three matters on the sheet and every other one behind the "more" row, max 4 rows folded / 3
/// with the outliner open, and zero empty outliner groups or duplicated topics.
/// </summary>
public static class ShellAlerts
{
    public static ShellAlertSnapshot BuildSnapshot(
        Campaign campaign,
        Nation nation,
        bool outlinerOpen,
        bool nextHintsEnabled,
        bool observer = false,
        IReadOnlySet<string> viewedIds = null,
        CampaignAlertSnoozes snoozes = null,
        IReadOnlySet<Commodity> watchedGoods = null,
        bool touchMode = false,
        bool moreOpen = false,
        CapitalReadMarks confirmations = null)
    {
        if (campaign is null || nation is null || observer)
        {
            confirmations?.Clear();
            return new(Array.Empty<ShellAlertEntry>(), 0, Array.Empty<ShellOutlinerGroup>(), false);
        }

        var maxAlerts = outlinerOpen
            ? (int)InterfaceSkin.Metric("shell.alerts_max_outliner", 3f)
            : (int)InterfaceSkin.Metric("shell.alerts_max_folded", 4f);
        if (maxAlerts < 1) maxAlerts = 1;
        var top = Math.Min(maxAlerts, TopCount);

        var raw = CampaignAlerts.Read(campaign, nation, observer: false);
        snoozes?.Reconcile(raw, campaign.ElapsedDays);

        var candidates = new List<(ShellAlertEntry Row, Matter Matter)>(raw.Count + 1);
        var seenTopics = new HashSet<string>(StringComparer.Ordinal);

        // Several wars can involve the same enemy. Explain a single capital
        // emergency and keep every other war with its own score and destination.
        var alertTopics = new HashSet<string>(StringComparer.Ordinal);
        CapitalPeril.Reading? peril = null;
        foreach (var alert in raw)
        {
            var hidden = snoozes is not null && snoozes.Hidden(alert, campaign.ElapsedDays);
            if (hidden && alert.Route != CampaignAlertRoute.War) continue;

            // Rule 2: no duplicate DEFCON/World overview bar (lives on DatePlate World strip)
            var topic = TopicOfAlert(alert);
            if (string.Equals(topic, "world_strip", StringComparison.Ordinal))
                continue;
            if (!seenTopics.Add(topic))
                continue;

            var daysLeft = EstimateDaysRemaining(campaign, nation, alert);
            var sev = MapSeverity(alert.Group);
            var deadline = FormatDeadline(daysLeft);
            var matter = alert.Route == CampaignAlertRoute.War
                ? PlayerMatters.War(campaign, nation, alert, daysLeft, peril ??= CapitalPeril.Of(campaign, nation))
                : PlayerMatters.Of(campaign, nation, alert, daysLeft);
            CapitalPeril.Notice capital = default;
            if (matter.Matter.Key is "war.capital_danger" or "war.capital_lost")
            {
                var risk = peril.GetValueOrDefault();
                var review = alert.GovernmentReviewDays > 0 ? campaign.ElapsedDays + alert.GovernmentReviewDays : -1;
                capital = new(nation.Id, nation.CapitalProvinceId, risk.EnemyId, risk.Provinces, review);
                sev = ShellAlertSeverity.Critical;
                peril = default(CapitalPeril.Reading);
            }
            var readDay = confirmations?.ViewedOn(capital) ?? -1;
            if (hidden && snoozes.StillHidden(alert.Id, capital))
            {
                alertTopics.Add(topic);
                continue;
            }
            var viewed = capital.Active ? readDay >= 0 :
                viewedIds is not null && (viewedIds.Contains(alert.Id) || viewedIds.Contains(topic));
            candidates.Add((new ShellAlertEntry(
                alert.Id,
                topic,
                matter.Title,
                alert.Summary,
                sev,
                alert.Route,
                alert.TargetId,
                daysLeft,
                deadline,
                viewed,
                Snoozable: alert.Group != CampaignAlertGroup.Must,
                IsNextHint: false,
                Why: matter.Why) { Score = alert.Score, Capital = capital, ConfirmedDay = readDay }, matter.Matter));
        }
        confirmations?.Finish();

        // Rule 3: what costs most if it is left comes first; a deadline presses the more the nearer it is.
        candidates = MatterRanking.Rank(candidates, entry => entry.Matter, MatterWeights.Player);

        // Rule 5: optional early-game "Next" guidance goes strictly LAST and only within first 60 days
        ShellAlertEntry nextEntry = null;
        var nextCutoff = (int)InterfaceSkin.Metric("shell.next_hint_days", 60f);
        if (nextHintsEnabled && campaign.ElapsedDays < nextCutoff)
            nextEntry = BuildEarlyGameNextHint(campaign, nation, touchMode);

        var shown = new List<ShellAlertEntry>(maxAlerts);
        var rest = new List<ShellAlertEntry>();
        foreach (var (row, _) in candidates)
            (shown.Count < top ? shown : rest).Add(row);

        // The hint has a row of its own only while there is no "more" row; otherwise it closes the list behind it.
        var nextAdded = false;
        if (nextEntry is not null)
        {
            nextAdded = rest.Count == 0 && shown.Count < maxAlerts;
            (nextAdded ? shown : rest).Add(nextEntry);
        }

        // Rule 7: Outliner contains ONLY non-empty live groups whose topics don't repeat active alerts above
        foreach (var row in shown) alertTopics.Add(row.TopicKey);
        if (moreOpen)
            foreach (var row in rest)
                if (row.Route == CampaignAlertRoute.War) alertTopics.Add(row.TopicKey);
        var outlinerGroups = BuildOutlinerGroups(campaign, nation, alertTopics, watchedGoods);

        return new ShellAlertSnapshot(shown, rest.Count, outlinerGroups, nextAdded, rest);
    }

    /// <summary>How many matters stand on the sheet before the "more" row.</summary>
    public static int TopCount => Math.Clamp((int)InterfaceSkin.Metric("shell.alerts_top", 3f), 1, 6);

    /// <summary>A matter of the world as a row of the column: no player, nothing to hide, no deadline.</summary>
    public static ShellAlertEntry WorldRow(WorldMatters.Entry matter, int readDay = -1) => new(
        matter.Matter.Id,
        matter.Matter.Id,
        matter.Title,
        matter.Why,
        matter.Matter.Key switch
        {
            "nuclear_strike" or "nuclear_alert" or "war.world" or "capital_danger" or "capital_lost" => ShellAlertSeverity.Critical,
            "war.new" or "collapse" or "civil_war" or "coup" => ShellAlertSeverity.Warning,
            _ => ShellAlertSeverity.Important
        },
        matter.Route switch
        {
            "Wars" => CampaignAlertRoute.War, "Defcon" => CampaignAlertRoute.Defcon, _ => CampaignAlertRoute.Situation
        },
        matter.TargetId,
        -1,
        "",
        readDay >= 0,
        false,
        false,
        matter.Why,
        matter.Route) { Score = matter.Score, Capital = matter.Capital, ConfirmedDay = readDay };

    public static string TopicOfAlert(CampaignAlert alert)
    {
        if (alert.Id.StartsWith("war:", StringComparison.Ordinal)) return alert.Id;
        if (alert.Id == "active_battles") return "battles";
        if (alert.Id == "research_idle") return "research";
        if (alert.Id == "construction_frozen") return "construction";
        if (alert.Id is "world_overview" or "defcon_status") return "world_strip";
        if (alert.Id.StartsWith("event:", StringComparison.Ordinal)) return alert.Id;
        return alert.Id;
    }

    private static ShellAlertSeverity MapSeverity(CampaignAlertGroup group) => group switch
    {
        CampaignAlertGroup.Must => ShellAlertSeverity.Critical,
        CampaignAlertGroup.Should => ShellAlertSeverity.Warning,
        CampaignAlertGroup.Important => ShellAlertSeverity.Important,
        _ => ShellAlertSeverity.Opportunity
    };

    private static int EstimateDaysRemaining(Campaign campaign, Nation nation, CampaignAlert alert)
    {
        if (alert.GovernmentReviewDays > 0) return alert.GovernmentReviewDays;
        if (alert.Situation is { DeadlineDay: >= 0 } situation)
            return Math.Max(0, situation.DeadlineDay - campaign.ElapsedDays);

        if (alert.Id.StartsWith("event:", StringComparison.Ordinal))
        {
            var idText = alert.Id["event:".Length..];
            if (int.TryParse(idText, out var eventId))
            {
                var ev = campaign.PendingEvents.FirstOrDefault(e => e.NationId == nation.Id && e.Id == eventId);
                if (ev is not null && ev.ExpiresDay >= 0)
                    return Math.Max(0, ev.ExpiresDay - campaign.ElapsedDays);
            }
        }

        if (alert.Id == "nuclear_struck" && nation.NuclearStruckDay >= 0)
            return Math.Max(0, campaign.Defines.NuclearRetaliationDays - (campaign.ElapsedDays - nation.NuclearStruckDay));

        if (alert.Id == "election_handover" && nation.Elections is { } election && election.TransferOnDay >= campaign.ElapsedDays)
            return Math.Max(0, election.TransferOnDay - campaign.ElapsedDays);

        if (alert.Id == "election_calendar" && nation.NextElectionDay >= campaign.ElapsedDays)
            return Math.Max(0, nation.NextElectionDay - campaign.ElapsedDays);

        return -1;
    }

    public static string FormatDeadline(int daysRemaining)
    {
        if (daysRemaining < 0) return "";
        if (daysRemaining == 0) return Loc.Get("Now");
        var unit = Loc.Get("shell.day_suffix");
        return $"{daysRemaining}{unit}";
    }

    private static ShellAlertEntry BuildEarlyGameNextHint(Campaign campaign, Nation nation, bool touchMode)
    {
        if (campaign.FeatureEnabled("research") && string.IsNullOrEmpty(nation.CurrentResearch) && ResearchSystem.AvailableTo(campaign, nation).Any())
            return new("next:research", "next_hint", Loc.Get("Next: Choose research"),
                Loc.Get("Pick an opening research priority for your state."), ShellAlertSeverity.NextHint,
                CampaignAlertRoute.Research, -1, -1, "", false, false, true);

        if (ConstructionQueue.Sites(campaign, nation).Count == 0 && nation.Treasury > 0)
            return new("next:build", "next_hint", Loc.Get("Next: Start construction"),
                Loc.Get("Commission an economic or infrastructure site in Economy."), ShellAlertSeverity.NextHint,
                CampaignAlertRoute.Decisions, -1, -1, "", false, false, true);

        var advanceTitle = Loc.Get("Next: Advance time [Space]");
        if (touchMode) advanceTitle = advanceTitle.Replace(" [Space]", "", StringComparison.Ordinal).TrimEnd();
        return new("next:time", "next_hint", advanceTitle,
            Loc.Get("Unpause time when your opening plans are ready."), ShellAlertSeverity.NextHint,
            CampaignAlertRoute.Situation, -1, -1, "", false, false, true);
    }

    private static IReadOnlyList<ShellOutlinerGroup> BuildOutlinerGroups(
        Campaign campaign,
        Nation nation,
        HashSet<string> activeAlertTopics,
        IReadOnlySet<Commodity> watchedGoods)
    {
        var groups = new List<ShellOutlinerGroup>();
        var diplomatic = DiplomaticWatch.Rows(campaign, nation, out var credit);
        if (diplomatic.Count > 0)
            groups.Add(new("diplomatic_work", Loc.Get("watch.diplomacy"), diplomatic));
        if (credit is { Count: > 0 })
            groups.Add(new("contract_credit", Loc.Get("credit.outliner"), credit));

        // Wars group (deduplicated against "war:<id>" alert rows)
        var warRows = new List<ShellOutlinerRow>();
        foreach (var war in Warfare.OpenWars(campaign).Where(w => !w.Ended && w.Involves(nation.Id)).OrderBy(w => w.Id).Take(4))
        {
            var topic = "war:" + war.Id;
            if (activeAlertTopics.Contains(topic)) continue;
            var enemyId = war.EnemyLeaderOf(nation.Id);
            var enemyName = campaign.NationById(enemyId)?.DisplayName ?? Loc.Get("Enemy");
            warRows.Add(new("outliner:" + topic, topic, enemyName, WarScoreBadge.Read(campaign, war, nation).Text,
                ShellAlertSeverity.Important, "Wars", war.Id));
        }
        if (warRows.Count > 0)
            groups.Add(new("wars", Loc.Get("Wars"), warRows));

        // Active Battles group (skip if alert row already tracks battles)
        if (!activeAlertTopics.Contains("battles"))
        {
            var battleRows = new List<ShellOutlinerRow>();
            foreach (var battle in campaign.Battles.Where(b => !b.Ended && (b.AttackerId == nation.Id || b.DefenderId == nation.Id)).Take(3))
            {
                var side = battle.AttackerId == nation.Id ? battle.DefenderId : battle.AttackerId;
                var other = campaign.NationById(side)?.DisplayName ?? Loc.Get("Front");
                battleRows.Add(new("outliner:battle:" + battle.Id, "battles", other, Loc.Get("Live"),
                    ShellAlertSeverity.Warning, "Battle", battle.Id));
            }
            if (battleRows.Count > 0)
                groups.Add(new("battles", Loc.Get("Battles"), battleRows));
        }

        // Construction group (only if non-empty & not already flagged as frozen in top alerts)
        var sites = ConstructionQueue.Sites(campaign, nation);
        if (sites.Count > 0 && !activeAlertTopics.Contains("construction"))
        {
            var lead = sites[0];
            var siteName = Loc.Get(BuildingEraPresentation.Definition(campaign, lead.Building).Name);
            var same = sites.Count(s => s.Building == lead.Building);
            var forecast = ConstructionQueue.Schedule(campaign, nation, sites, 1)[0];
            var region = campaign.StateByMapIndex(lead.StateMapIndex)?.DisplayName ?? "";
            var rows = new List<ShellOutlinerRow>
            {
                new("outliner:construction:lead", "construction",
                    same > 1 ? $"{siteName} ×{same}" : siteName,
                    Fmt.Pc($"{Math.Clamp(lead.Progress * 100f, 0f, 100f):0}%"),
                    ShellAlertSeverity.Important, "Economy", -1)
                {
                    Detail = forecast.Funded ? Loc.Format("watch.site.eta", region, forecast.FinishDays)
                        : Loc.Format("watch.site.frozen", region),
                    Hint = ConstructionQueue.When(forecast), Fraction = Math.Clamp(lead.Progress, 0, 1)
                }
            };
            groups.Add(new("construction", Loc.Get("Construction"), rows));
        }

        // Active Research (only when actually researching something)
        if (campaign.FeatureEnabled("research") && !string.IsNullOrEmpty(nation.CurrentResearch) && !activeAlertTopics.Contains("research"))
        {
            var tech = TechnologyCatalog.Of(nation.CurrentResearch);
            var techTitle = tech is not null ? Loc.Get(tech.Name) : nation.CurrentResearch;
            var invested = nation.ResearchProgress.GetValueOrDefault(nation.CurrentResearch);
            var pct = tech is not null && tech.Cost > 0f
                ? Math.Clamp(invested / tech.Cost * 100f, 0f, 100f)
                : 0f;
            groups.Add(new("research", Loc.Get("Research"), new[]
            {
                new ShellOutlinerRow("outliner:research", "research", techTitle, Fmt.Pc($"{pct:0}%"),
                    ShellAlertSeverity.Opportunity, "Research", -1)
            }));
        }

        // Watchlist commodities (only if player starred >= 1 commodity)
        if (watchedGoods is { Count: > 0 })
        {
            var marketRows = new List<ShellOutlinerRow>();
            foreach (var good in watchedGoods.Where(g => HistoricalMarkets.Traded(campaign.HistoricalEra, g)).Take(4))
            {
                if (!nation.Market.TryGetValue(good, out var quote)) continue;
                var def = CommodityCatalog.Get(good);
                marketRows.Add(new("outliner:good:" + good, "watchlist:" + good,
                    Loc.Get(def.Name), Fmt.Pc($"{Math.Clamp(quote.Satisfaction * 100f, 0f, 100f):0}%"),
                    quote.Satisfaction < 0.7f ? ShellAlertSeverity.Warning : ShellAlertSeverity.Opportunity,
                    "Trade", (int)good));
            }
            if (marketRows.Count > 0)
                groups.Add(new("watchlist", Loc.Get("Watching"), marketRows));
        }

        return groups;
    }
}
