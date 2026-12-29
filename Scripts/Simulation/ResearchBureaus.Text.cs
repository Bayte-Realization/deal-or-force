// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

internal static partial class ResearchBureaus
{
    private static string PointsText(float value) => value.ToString("G6", Loc.Culture);

    internal static string Article(Campaign c, PendingCampaignEvent item)
    {
        var p = item.Bureau;
        var pair = Parties.From(c, p);
        var topic = TechnologyCatalog.Of(p.Topic);
        if (!pair.Complete || topic == null) return Loc.Get("bureau.changed");
        var total = (double)p.CustomerWork + p.PartnerWork;
        var date = p.Date.Display(c.Calendar);
        string Line(Nation n, float work) => Loc.Format("bureau.contribution", n.DisplayName,
            PointsText(work), (work / total).ToString("P1", Loc.Culture));
        return Loc.Get(item.Description) + "\n" +
            Loc.Format("bureau.inventory", Loc.Get(topic.Name), date,
                Math.Max(0, p.Until - c.ElapsedDays)) + "\n" +
            Line(pair.Customer, p.CustomerWork) + "\n" + Line(pair.Partner, p.PartnerWork);
    }

    private static string Terms(BureauCase paper, Parties pair, int step)
    {
        if (step == BureauRule.Civil)
            return Loc.Format("bureau.renew", pair.Customer.DisplayName, Fmt.ContractMoney(paper.CivilCost), paper.Tariff.Days);
        if (step == BureauRule.Sale && (paper is { Payment: <= 0 } or { Units: <= 0 })) return "";
        return Loc.Format("bureau.transfer", pair.Customer.DisplayName, Fmt.ContractMoney(paper.Payment),
            pair.Partner.DisplayName, PointsText(paper.Units));
    }

    private static string CivilRate()
    {
        if (ModifierCatalog.Get(CooperationModifier) is not { } spirit) return "";
        if (!spirit.Modifiers.TryGetValue("research_speed", out float speed) || speed == 0) return "";
        return " " + Loc.Format("bureau.rate", speed.ToString("+0.##%;-0.##%;0%", Loc.Culture));
    }

    internal static string Summary(Campaign c, PendingCampaignEvent item, int index)
    {
        var paper = item.Bureau;
        if (index == paper.Decline)
            return Loc.Get(paper.Step == BureauRule.Offer ? "bureau.keep" : "bureau.reject");
        var why = Refusal(c, item, index);
        var pair = Parties.From(c, paper);
        if (!pair.Complete) return Loc.Get("bureau.changed");
        var step = paper.ActionFor(index);
        var terms = Terms(paper, pair, step);
        if (terms.Length == 0) return why;
        if (why.Length != 0) return terms + " " + why;
        if (step == BureauRule.Civil) terms += CivilRate();
        return paper.Step == BureauRule.Offer ? terms + " " + Loc.Get("bureau.needs_consent") : terms;
    }
}
