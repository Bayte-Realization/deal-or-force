using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// Only SimBench contains this observer. It belongs to one campaign and has
// no effect on a second peer, the save format or the player's chronicle.
public sealed partial class Campaign
{
    internal SecessionTransferAudit SecessionIntegrations;
}

public static partial class PeacefulFormation
{
    static partial void ObserveIntegration(Campaign campaign, Nation founder, Nation partner, IReadOnlyList<int> provinces) =>
        campaign.SecessionIntegrations?.Record(campaign, founder, partner, provinces);
}

internal sealed class SecessionTransferAudit
{
    internal sealed record Transfer(int Day, int FromId, int FromMap, int ToId, int ToMap, int ProvinceCount);

    private readonly Dictionary<Nation, (Transfer Transfer, IReadOnlyList<int> Land)> _pending = new();
    private readonly Dictionary<Nation, Transfer> _verified = new();

    internal void Record(Campaign c, Nation founder, Nation partner, IReadOnlyList<int> land)
    {
        _pending.Remove(partner);
        _verified.Remove(partner);
        if (land is not { Count: > 0 }) return;
        var transfer = new Transfer(c.ElapsedDays, partner.Id, partner.MapIndex, founder.Id, founder.MapIndex, land.Count);
        if (Transferred(c, partner, transfer, land)) _pending.Add(partner, (transfer, land));
    }

    // The permanent roster also holds the dead. A returned government or a
    // movement cannot use the receipt from its former life on another loss.
    internal void CloseDay(Campaign c)
    {
        foreach (var (country, transfer) in _verified)
            if (!Ended(c, country, transfer)) _verified.Remove(country);
        VerifyPending(c);
    }

    private void VerifyPending(Campaign c)
    {
        foreach (var (country, receipt) in _pending)
            if (Transferred(c, country, receipt.Transfer, receipt.Land))
                _verified[country] = receipt.Transfer;
        _pending.Clear();
    }

    internal bool AccountsFor(Campaign c, Nation country, out Transfer transfer) =>
        _verified.TryGetValue(country, out transfer) && Ended(c, country, transfer) && NothingLeft(c, country);

    private static bool Ended(Campaign c, Nation country, Transfer transfer) =>
        OriginalCountry(c, country, transfer) && country.Population == 0 &&
        country.Movement is null && !country.IsSubject && !c.IsHumanControlled(country) &&
        c.Fallen.Contains(country.Id) && !LongCampaign.Revived(c, country);

    private static bool OriginalCountry(Campaign c, Nation country, Transfer transfer) =>
        country.Id == transfer.FromId && country.MapIndex == transfer.FromMap &&
        ReferenceEquals(c.NationById(country.Id), country);

    private static bool NothingLeft(Campaign c, Nation n) =>
        n.CapitalStateMapIndex == 0 && n.CapitalProvinceId == 0 && n.GovernmentSeatProvinceId == 0 &&
        c.StatesOf(n).Length == 0 && !c.Nations.Any(child => child.AnswersTo(n.Id)) &&
        !HasForces(c, n) && NoLand(c, n);

    private static bool HasForces(Campaign c, Nation n) =>
        c.Armies.Any(a => a.NationId == n.Id) || c.Fleets.Any(f => f.NationId == n.Id) ||
        c.SupportFormations.Any(f => f.NationId == n.Id);

    private static bool NoLand(Campaign c, Nation n) =>
        c.ProvinceController is { } control && Array.IndexOf(control, (ushort)n.MapIndex, 1) < 0 &&
        c.ProvinceMap is { } map && Array.IndexOf(map.ProvinceToNation, (ushort)n.MapIndex, 1) < 0;

    private static bool ValidRecipient(Campaign c, Transfer transfer)
    {
        if (transfer.FromId == transfer.ToId || transfer.FromMap == transfer.ToMap) return false;
        if (c.NationById(transfer.ToId) is not { Population: > 0 } receiver) return false;
        return receiver.MapIndex == transfer.ToMap && !c.Fallen.Contains(receiver.Id);
    }

    private static bool Transferred(Campaign c, Nation country, Transfer transfer, IReadOnlyList<int> land)
    {
        if (transfer.Day != c.ElapsedDays || transfer.ProvinceCount != land.Count) return false;
        if (!ValidRecipient(c, transfer) || !Ended(c, country, transfer) || !NothingLeft(c, country)) return false;
        // Reunify can renumber or remove a region. Check each original
        // province against its new owner, controller and current region.
        foreach (var p in land)
            if (!BelongsTo(c, p, transfer.ToMap)) return false;
        return true;
    }

    private static bool BelongsTo(Campaign c, int p, int recipient)
    {
        var map = c.ProvinceMap;
        if (p <= 0 || p > map.ProvinceCount || p >= c.ProvinceController.Length || map.IsWater(p)) return false;
        return map.ProvinceToNation[p] == recipient && c.ProvinceController[p] == recipient &&
               c.StateByMapIndex(map.ProvinceToState[p])?.NationMapIndex == recipient;
    }
}
