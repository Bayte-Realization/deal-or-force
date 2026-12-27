// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class BatchNetworkTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Batch transport: " + detail);
        Console.WriteLine("PASS batch transport: " + detail);
    }

    private static Campaign Reconnect(Campaign source, int mySeat)
    {
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(source, "batches"), "batches");
        Check(result.Success, "a host checkpoint loads");
        var copy = result.Campaign;
        if (copy.ProvinceMap is null) copy.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
        copy.SetPlayer(mySeat);
        Equal(source, copy, "checkpoint");
        return copy;
    }

    private static void Equal(Campaign a, Campaign b, string phase)
    {
        var left = CampaignFingerprint.ForNetwork(a);
        var right = CampaignFingerprint.ForNetwork(b);
        Check(left == right, $"{phase} at the same hour ({left}/{right})");
    }

    private static ICampaignCommand Transfer(ICampaignCommand input, Campaign peer)
    {
        if (!NetworkCommandCodec.TryEncode(input, out var type, out var json) ||
            !NetworkCommandCodec.TryDecode(type, json, out var decoded))
            throw new Exception("Unable to transfer " + input?.GetType().Name);
        if (input is UndoBatchActionCommand)
            Check(!json.Contains("Refund") && !json.Contains("ConstructionIds") && !json.Contains("PolicyRates") &&
                  !json.Contains("RecruitmentItems") && json.Contains("Serial"),
                "an undo sends a receipt number and no refund amounts, stock or policy values");
        peer.Commands.Enqueue(decoded);
        peer.Commands.ApplyAll(peer);
        return decoded;
    }

    private static ICampaignCommand Send(Campaign guest, Action action)
    {
        var original = CampaignFingerprint.Of(guest);
        ICampaignCommand sent = null;
        guest.Commands.SubmitInterceptor = cmd =>
        {
            if (sent is not null) throw new Exception("More than one request");
            sent = cmd;
            return true;
        };
        try { action(); }
        finally { guest.Commands.SubmitInterceptor = null; }
        Check(sent is not null && CampaignFingerprint.Of(guest) == original,
            "a guest sends exactly one request and waits for the host");
        return sent;
    }

    [TestSuite("--network-batches-only", IncludeInDefaultRun = false,
        Description = "Two human seats, one wire request for each batch, host receipts, recovery and replay of undo")]
    public static void Run()
    {
        var host = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), 42);
        Check(ScenarioWorldCheck.AttachMap(host, out var error), "neutral world loads " + error);
        var a = host.NationByTag("ALB");
        var b = host.NationByTag("PSE");
        host.ConfigureSinglePlayer(a.Id);
        host.AddHumanSeat(b.Id);
        host.SetPlayer(a.Id);
        host.IsPaused = true;
        var guest = Reconnect(host, b.Id);
        var before = CampaignFingerprint.Of(host);
        var request = Send(guest, () => BatchActionUndo.ExecuteEverywhereConstruction(guest, guest.Player,
            null, BuildingKind.CivilianIndustry, 3));
        Check(request is BatchOrderCommand && !BatchActionUndo.CanUndo(guest, b.Id),
            "a request alone cannot create a receipt");
        var accepted = Transfer(request, host);
        Transfer(accepted, guest);
        Equal(host, guest, "civilian plants");
        var receiptHash = CampaignFingerprint.ForNetwork(host);
        var site = host.Construction[^1];
        var oldCost = site.Cost;
        site.Cost += .01f;
        Check(CampaignFingerprint.ForNetwork(host) != receiptHash, "unpaid orders have a network fingerprint");
        site.Cost = oldCost;
        var one = BatchActionUndo.Peek(host, b.Id);
        Check(one?.ItemCount == 3 && one.TotalCost == host.Construction.Where(p => p.NationId == b.Id).Sum(p => p.Cost),
            "only actual site costs enter the host receipt");
        var budget = new BatchOrderCommand { IssuerId = a.Id, Kind = BatchActionKind.Budget, AdjustTaxes = true };
        Transfer(budget, host);
        Transfer(budget, guest);
        Equal(host, guest, "a second seat balances taxes");
        var other = BatchActionUndo.CreateUndoCommand(host, a.Id);
        Check(other is not null && BatchActionUndo.CanUndo(host, b.Id), "both seats keep independent receipts");

        var rejoined = Reconnect(host, b.Id);
        var undo = Send(rejoined, () => BatchActionUndo.TryUndo(rejoined, b.Id, out _));
        var hostUndo = (UndoBatchActionCommand)Transfer(undo, host);
        Transfer(hostUndo, rejoined);
        Equal(host, rejoined, "construction undo after recovery");
        Check(hostUndo.UndoneCount == 3 && !BatchActionUndo.CanUndo(host, b.Id) && BatchActionUndo.CanUndo(host, a.Id),
            "one undo leaves the other seat's rates intact");
        Transfer(other, host);
        Transfer(other, rejoined);
        Check(CampaignFingerprint.Of(host) == before, "all rates, defaults and projects restored");
        Equal(host, rejoined, "second undo");

        Transfer(request, host);
        Transfer(request, rejoined);
        var price = CampaignFingerprint.Of(host);
        var stale = (UndoBatchActionCommand)Transfer(undo, host);
        Check(stale.UndoneCount == 0 && CampaignFingerprint.Of(host) == price && BatchActionUndo.CanUndo(host, b.Id),
            "a delayed repeated undo cannot cancel a later identical purchase");
        var dismiss = Send(rejoined, () => BatchActionUndo.Clear(rejoined));
        Transfer(dismiss, host);
        Transfer(dismiss, rejoined);
        Check(!BatchActionUndo.CanUndo(host, b.Id) && CampaignFingerprint.Of(host) == price,
            "dismissing the receipt keeps the paid order");
        Equal(host, rejoined, "dismiss");
        var empty = new BatchOrderCommand { IssuerId = b.Id, Kind = BatchActionKind.Construction,
            Building = BuildingKind.Infrastructure, Count = 2, Regions = Array.Empty<int>() };
        Transfer(empty, host);
        Check(CampaignFingerprint.Of(host) == price, "an empty area never buys nationwide");
        Check(!SaveSystem.ExportScenarioJson(host, "no_receipts").Contains("NetworkBatches", StringComparison.OrdinalIgnoreCase),
            "network receipts do not travel into a workshop scenario");
        Recruit(host, b);
    }

    private static void Recruit(Campaign host, Nation seat)
    {
        var guest = Reconnect(host, seat.Id);
        var cash = seat.Treasury;
        var men = seat.ManpowerReserve;
        var request = Send(guest, () => BatchActionUndo.ExecuteEverywhereRecruitment(guest, guest.Player, null,
            "line_infantry", MobilisationMode.Standard, 1, false));
        Transfer(Transfer(request, host), guest);
        Equal(host, guest, "training order");
        var hash = CampaignFingerprint.ForNetwork(host);
        host.Recruitment[^1].TrainedDays++;
        Check(CampaignFingerprint.ForNetwork(host) != hash, "even one training day is visible to the other seat");
        host.Recruitment[^1].TrainedDays--;
        Check(BatchActionUndo.CanUndo(host, seat.Id) && seat.Treasury < cash &&
              seat.ManpowerReserve < men, "unstarted training is paid for and reversible");
        var client = Reconnect(host, seat.Id);
        var undo = Send(client, () => BatchActionUndo.TryUndo(client, seat.Id, out _));
        var result = (UndoBatchActionCommand)Transfer(undo, host);
        Transfer(result, client);
        Check(result.RefundedCash > 0 && MathF.Abs(seat.Treasury - cash) < .00001f && seat.ManpowerReserve == men,
            "the training receipt restores only its actual price and personnel");
        Equal(host, client, "training undo after recovery");
        Transfer(undo, host);
        Equal(host, client, "a second delivery cannot refund twice");
    }
}
