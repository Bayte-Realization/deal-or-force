using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class RegionalPolitics
{
    private static string Text(string key) => Loc.Get("regional.case." + key);
    private static string Percent(float share) => (100 * share).ToString("0.#");

    public static IReadOnlyList<RegionalPoliticsView> Views(Campaign c, Nation n)
    {
        if (!Enabled(c) || Desk(c, n) is not { } d) return Array.Empty<RegionalPoliticsView>();
        var rows = new List<RegionalPoliticsView>(d.Regions.Count);
        var ruling = PartyPolitics.RulingOf(n);
        var ballot = ruling is not null && PartyPolitics.ElectsParties(c, n)
            ? Loc.Format("regional.case.ballot", ((VoteFactor(c, n, ruling.Id) - 1) * 100).ToString("+0.##;-0.##;0")) : "";
        var average = 1f - CountryConditions.Unemployment(c, n);
        foreach (var state in c.StatesOf(n))
        {
            if (!Live(state, n) || !d.Regions.TryGetValue(state.MapIndex, out var m) || m.StateId != state.Id) continue;
            var a = Current(c, n, d, state) ? d.Current : null;
            var partner = a is null ? null : Find(n, a.Partner);
            var sponsor = partner is null ? Text("council") : Loc.Get(partner.NameKey) + " · " + Text("partner");
            var status = a is null ? "stable" : a.Agreed ? "agreement" : "appeal";
            var detail = a is null ? Text("observing") : a.Agreed ?
                Loc.Format("regional.case.deadline", Percent(a.Low), Percent(a.Target)) :
                Loc.Format("regional.case.request", Percent(Jobs(state)), Percent(average));
            if (partner is not null && a.Severe && PartyPolitics.ElectionsGovern(c, n)) detail += " " + Text("risk");
            if (ballot.Length > 0) detail += " " + ballot;
            var history = m.LastOutcome.Length == 0 ? Text("empty") : m.LastOutcomeYear + " · " + Text(m.LastOutcome);
            if (m.Walkout) history += " · " + Text("walkout");
            if (m.LastParty.Length != 0) history += " " + Loc.Format("regional.case.party", Loc.Get(m.LastParty));
            var color = partner is null ? "" : IdeologyCatalog.Of(partner.Ideology)?.Colour ?? "";
            var rating = ruling is null ? 0f : m.Party == ruling.Id ? m.Memory :
                m.PreviousParty == ruling.Id ? m.PreviousMemory : 0f;
            rows.Add(new(state.MapIndex, Loc.Get(state.Name), a?.Before ?? m.Before, Jobs(state), rating,
                sponsor, partner is not null, Text(status), detail, history, a is null ? -1 : Math.Max(0, a.Deadline - c.ElapsedDays),
                a is not null, a is { Agreed: false } && a.Deadline > c.ElapsedDays, color, m.Jobs[..m.Count]));
        }
        rows.Sort((x,y) =>
        {
            if (x.Active != y.Active) return x.Active ? -1 : 1;
            var trust = x.Memory.CompareTo(y.Memory);
            return trust != 0 ? trust : x.Region.CompareTo(y.Region);
        });
        return rows;
    }

    public static IReadOnlyList<RegionalResponseView> Options(Campaign c, Nation n, int region)
    {
        var d = Desk(c, n);
        if (!Enabled(c) || d?.Current is not { Agreed: false } a || a.Region != region ||
            c.StateByMapIndex(region) is not { } state || !Current(c, n, d, state)) return Array.Empty<RegionalResponseView>();
        RegionalResponseView Option(string id, string detail)
        {
            var refusal = Refusal(c, n, d, state, id);
            return new(id, Text(id), detail, refusal == "" ? "" : Text(refusal), a.OpenDay);
        }
        return new[]
        {
            Option("relief", Loc.Format("regional.case.cost", Price(c, n, state).ToString("0.#####"))),
            Option("deal", Loc.Format("regional.case.promise", Points(c).ToString("0.#"), Percent(a.Target), DealDays(c))),
            Option("reject", Text("reject_cost"))
        };
    }
}

public static partial class CampaignFingerprint
{
    private static void MixRegionalDesk(ref ulong hash, RegionalDesk d)
    {
        if (d is null) return;
        MixText(ref hash, "regional_politics");
        Mix(ref hash, d.LastSurvey);
        Mix(ref hash, d.NextAppeal);
        Mix(ref hash, d.Opened);
        Mix(ref hash, d.Coalition);
        Mix(ref hash, d.Relief);
        Mix(ref hash, d.Deals);
        Mix(ref hash, d.Rejected);
        Mix(ref hash, d.Kept);
        Mix(ref hash, d.Broken);
        Mix(ref hash, d.Walkouts);
        Mix(ref hash, d.Regions.Count);
        foreach (var (id, m) in d.Regions.OrderBy(x => x.Key))
        {
            Mix(ref hash, id);
            MixText(ref hash, m.StateId);
            MixText(ref hash, m.Party);
            MixText(ref hash, m.PreviousParty);
            MixText(ref hash, m.LastOutcome);
            MixText(ref hash, m.LastParty);
            Mix(ref hash, m.Walkout ? 1 : 0);
            Mix(ref hash, m.LastDay);
            Mix(ref hash, m.LastOutcomeYear);
            MixFloat(ref hash, m.Memory);
            MixFloat(ref hash, m.PreviousMemory);
            Mix(ref hash, m.Count);
            for (int i = 0; i < m.Count; i++) MixFloat(ref hash, m.Jobs[i]);
        }
        if (d.Current is not { } a) return;
        MixText(ref hash, "regional_appeal");
        MixText(ref hash, a.Ruling);
        MixText(ref hash, a.Partner);
        Mix(ref hash, a.Leader);
        Mix(ref hash, a.Region);
        Mix(ref hash, a.OpenDay);
        Mix(ref hash, a.Deadline);
        MixFloat(ref hash, a.Before);
        MixFloat(ref hash, a.Low);
        MixFloat(ref hash, a.Target);
        Mix(ref hash, a.Agreed ? 1 : 0);
        Mix(ref hash, a.Severe ? 1 : 0);
    }
}
