using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A paid first field unit for small early polities. No new save fields.
/// Only the recruitment menu is dated. Orders and existing formations keep their template.</summary>
internal static class HistoricalLevy
{
    internal const string Id = "local_levy_1619";
    internal const int People = 1_500;
    internal const float Equipment = .72f;
    private const float MilitiaPeople = 9_000f;
    private const float MilitiaPrice = .10f;

    // One tenth of a division is the smallest formation seen by the combat and occupation rules.
    // Price and depot demand follow the same headcount and equipment fraction of a militia muster.
    internal static readonly UnitTypeDefinition Template = new(Id, "levy.name", "infantry", .36f, .60f, .80f, 12f, .55f)
    {
        SoftAttack = .36f, HardAttack = .04f, Breakthrough = .13f, Armour = 0f, Piercing = .08f,
        Hardness = 0f, Organisation = .48f, Recovery = .80f, RecruitmentPersonnel = People,
        TrainingDays = 28, RecruitmentCost = MilitiaPrice * (People / MilitiaPeople) * Equipment
    };

    // An explicitly authored mod unit with this ID owns its own rules.
    internal static bool Is(string id) => id == Id && ReferenceEquals(UnitTypeCatalog.Get(id), Template);

    internal static bool Window(Campaign c) => c?.IdentityFolder == "1619" &&
        c.HistoricalEra is { Continuous: true, Id: "confessional" or "absolutism" } && Is(Id);

    internal static bool Eligible(Campaign c, Nation n)
    {
        if (n is null || n.Movement is not null || n.Population is <= 0 or > 150_000 || !Window(c)) return false;
        // An affordable regular or mod formation takes priority. Compare the same live depot prices.
        var available = ServicePool.AvailableNow(c, n);
        foreach (var t in UnitTypeCatalog.ForRecruitment(c))
        {
            if (t.RecruitmentPersonnel > available ||
                !RecruitmentSystem.IsTemplateAvailable(c, n, t.Id)) continue;
            if (n.Treasury >= RecruitmentSystem.TotalBatchCost(c, n, t, 1, MobilisationMode.Standard, out _))
                return false;
        }
        return true;
    }

    internal static bool HasOrderOrUnit(Campaign c, Nation n)
    {
        foreach (var order in c.Recruitment)
            if (order.NationId == n.Id && order.TemplateId == Id) return true;
        foreach (var army in c.Armies)
            if (army.NationId == n.Id && army.TemplateId == Id) return true;
        return false;
    }

    internal static void AdjustBill(Dictionary<string, float> bill)
    {
        foreach (var key in bill.Keys)
        {
            // Light equipment saves metal and arms, not rations.
            var share = People / MilitiaPeople * (key == "Food" ? 1f : Equipment);
            bill[key] = StableMath.Round(bill[key] * share, 3);
        }
    }

    // Only the staff's decision to submit an order belongs here. The ordinary command
    // verifies ownership, pays the full invoice, takes men and stores and queues training.
    internal static bool TryRaise(Campaign c, Nation n, int home)
    {
        if (home < 0 || !Delegation.ComputerRuns(n, Delegation.Army) || !RecruitmentSystem.Enabled(c) ||
            (n.IsHuman && !n.Delegated.Contains(Delegation.Army)) ||
            ServicePool.AvailableNow(c, n) < People || !RecruitmentSystem.IsTemplateAvailable(c, n, Id) ||
            c.Recruitment.Any(o => o.NationId == n.Id) || c.Armies.Any(a => a.NationId == n.Id)) return false;
        var price = RecruitmentSystem.TotalBatchCost(c, n, Template, 1, MobilisationMode.Standard, out _);
        var reserve = ConstructionQueue.Bill(c, n, c.Defines.ArmyStaffConstructionReserveWeeks);
        if (!float.IsFinite(price) || price <= 0 || n.Treasury < price + reserve) return false;
        var command = new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = home, TemplateId = Id, Divisions = 1f };
        command.Apply(c);
        return command.FailureReason.Length == 0 && HasOrderOrUnit(c, n);
    }
}
