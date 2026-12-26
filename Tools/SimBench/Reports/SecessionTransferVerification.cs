using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class SecessionTransferVerification
{
    [SimBenchReport("--secession-ownership", SimBenchPhase.AfterMap, Order = 296,
        Description = "Check integrations after secession, or replay one day with --load DIR SLOT --secession-ownership FROM TO.")]
    public static int Run(SimBenchContext ctx)
    {
        if (ctx.Has("--load"))
            return BenchChecks.Check("a subject's completed integration transfers every province and army",
                Replay(ctx.Campaign, ctx.Arg("--secession-ownership"), ctx.Arg("--secession-ownership", 2)));

        var failures = 0;
        void Expect(bool ok, string detail) =>
            failures += BenchChecks.Check("secession integration " + detail, ok ? "" : "unexpected verdict");

        CheckHandover(Expect);
        CheckInvalidTransfers(Expect);
        return failures == 0 ? 0 : 1;
    }

    private static void CheckHandover(Action<bool, string> Expect)
    {
        var joined = World();
        var c = joined.World;
        var audit = c.SecessionIntegrations;
        var country = joined.From;
        Expect(!audit.AccountsFor(c, country, out _), "requires the end-of-day handover");
        audit.CloseDay(c);
        Expect(audit.AccountsFor(c, country, out var transfer) && transfer.ProvinceCount == 2 &&
               transfer.FromId == country.Id && transfer.ToId == joined.To.Id, "confirms the territory and both parties");
        Expect(c.Armies.Single().NationId == joined.To.Id && !country.IsSubject &&
               !c.Wars.Any(w => w.Involves(country.Id)), "recognises a completed protectorate integration without war");
        var unobserved = World(observe: false);
        Expect(CampaignFingerprint.Of(c) == CampaignFingerprint.Of(unobserved.World),
            "leaves the campaign fingerprint unchanged");
        var late = new SecessionTransferAudit();
        late.CloseDay(unobserved.World);
        Expect(!late.AccountsFor(unobserved.World, unobserved.From, out _),
            "a fallen flag and an empty ledger alone cannot prove a transfer");
        country.Population = 1;
        audit.CloseDay(c);
        country.Population = 0;
        audit.CloseDay(c);
        Expect(!audit.AccountsFor(c, country, out _), "revival retires the previous transfer record");
    }

    private static void CheckInvalidTransfers(Action<bool, string> Expect)
    {
        void Reject(Action<Campaign, Nation> corrupt, string label)
        {
            var broken = World();
            corrupt(broken.World, broken.From);
            broken.World.SecessionIntegrations.CloseDay(broken.World);
            Expect(!broken.World.SecessionIntegrations.AccountsFor(broken.World, broken.From, out _), label);
        }

        Reject((w, n) => w.Fallen.Remove(n.Id), "rejects a live government with no ground");
        Reject((w, n) => n.Population = 1, "rejects residents left with a landless country");
        Reject((w, n) => n.GovernmentSeatProvinceId = 2, "rejects a surviving government seat");
        Reject((w, n) => w.Fallen.Add(w.Nations[0].Id), "rejects a fallen recipient");
        Reject((w, n) => w.SetProvinceController(4, (ushort)n.MapIndex), "rejects surviving control outside the union");
        Reject((w, n) => w.Armies.Single().NationId = n.Id, "rejects a stranded army");
        Reject((w, n) => w.SetProvinceController(2, 3), "requires control of each transferred province");
        Reject((w, n) => w.ProvinceMap.ProvinceToNation[3] = 3, "requires ownership of every transferred province");
        Reject((w, n) => w.StateByMapIndex(2).NationMapIndex = 3, "requires matching regional ownership");
        Reject((w, n) =>
        {
            foreach (var p in new[] { 2, 3 })
            {
                w.ProvinceMap.ProvinceToNation[p] = 3;
                w.SetProvinceController(p, 3);
            }
            w.StateByMapIndex(2).NationMapIndex = 3;
        }, "rejects a complete handover to the wrong successor");
    }

    private static string Replay(Campaign c, string from, string to)
    {
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || c.ProvinceMap is null ||
            c.NationByTag(from) is not { } subject || c.NationByTag(to) is not { } overlord ||
            !subject.AnswersTo(overlord.Id) || !subject.SubjectIntegrating || !c.HasOwnedLand(subject))
            return "load the day before an integrating subject joins its overlord, then specify both tags";
        var provinces = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .Where(p => c.ProvinceMap.ProvinceToNation[p] == subject.MapIndex && !c.ProvinceMap.IsWater(p)).ToArray();
        var armies = c.Armies.Where(a => a.NationId == subject.Id).Select(a => a.Id).ToArray();
        var audit = c.SecessionIntegrations = new SecessionTransferAudit();
        Console.WriteLine($"  before day={c.ElapsedDays} {from}->{to} progress={subject.SubjectIntegrationProgress:R} " +
                          $"people={subject.Population} fingerprint={CampaignFingerprint.Of(c)}");
        c.IsPaused = false;
        if (!SimulationReportProgress.TickDay(c, out var failure)) return failure;
        audit.CloseDay(c);
        if (!audit.AccountsFor(c, subject, out var transfer) || transfer.ToId != overlord.Id ||
            transfer.ProvinceCount != provinces.Length || provinces.Any(p =>
                c.ProvinceMap.ProvinceToNation[p] != overlord.MapIndex || c.ProvinceController[p] != overlord.MapIndex) ||
            armies.Any(id => !c.Armies.Any(a => a.Id == id && a.NationId == overlord.Id)))
            return $"day {c.ElapsedDays} did not complete the witnessed transfer from {from} to {to}";
        var notices = c.Chronicle.Entries.Where(e => e.Day == transfer.Day &&
            e.Kind == WorldChronicle.SubjectIntegrated && e.TargetId == subject.Id).ToArray();
        if (notices.Length != 1 || !notices[0].Public || notices[0].ActorId != overlord.Id)
            return $"expected one public notice for {from} joining {to} on day {transfer.Day}";
        Console.WriteLine($"  news {notices[0].Date.Display()} {NewsFeed.TextFor(c, notices[0])}");
        Console.WriteLine($"  joined day={transfer.Day} {from}->{to} provinces={string.Join(",", provinces)} " +
                          $"armies={string.Join(",", armies)} fingerprint={CampaignFingerprint.Of(c)}");
        return "";
    }

    // Two provinces form the joining country. The third country makes it
    // possible to separate an actual integration from any change of colour.
    private static (Campaign World, Nation From, Nation To) World(bool observe = true)
    {
        var c = new Campaign(907) { ScenarioId = "secession_integration" };
        foreach (var tag in new[] { "ONE", "TWO", "THR" })
        {
            var index = c.Nations.Count + 1;
            c.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = index, Population = 100_000, CapitalStateMapIndex = index });
            c.States.Add(new ScenarioState { Id = "reg" + index, Name = tag, MapIndex = index,
                NationMapIndex = index, NationId = tag, Population = 100_000 });
        }
        var states = new ushort[18];
        var pixels = new byte[states.Length * 3];
        states[7] = 1;
        states[8] = states[9] = 2;
        states[10] = 3;
        for (byte p = 1; p <= 4; p++)
            pixels[(6 + p) * 3 + 2] = p;
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, (ushort[])states.Clone(), 6, 3,
            new RgbDataMap(6, 3, pixels), Enumerable.Range(1, 4).ToDictionary(p => p)));
        var founder = c.Nations[0];
        var partner = c.Nations[1];
        partner.SecededFromId = c.Nations[2].Id;
        partner.OverlordId = founder.Id;
        partner.SubjectType = "protectorate";
        partner.SubjectIntegrating = true;
        partner.SubjectIntegrationProgress = 1f;
        c.Armies.Add(new Army { Id = 1, NationId = partner.Id, ProvinceId = 2, StateMapIndex = 2, Divisions = 1 });
        if (observe) c.SecessionIntegrations = new SecessionTransferAudit();
        SubjectInteractions.ForceAnnexIntegrated(c, founder, partner);
        return (c, partner, founder);
    }
}
