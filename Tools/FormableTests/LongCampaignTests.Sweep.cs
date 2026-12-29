using System;
using System.Linq;
using DealOrForce.Simulation;

static partial class LongCampaignTests
{
    private readonly record struct RetirementResult(int Busy, int Retired, int Closed, DiplomaticStance Stance);

    static void RetirementEndpoints()
    {
        long live = CampaignDiplomacy.PairKey(0, 1);
        long dead = CampaignDiplomacy.PairKey(0, 2);
        var unrelated = new RetirementResult(Busy: 0, Retired: 1, Closed: 0, Stance: DiplomaticStance.AtWar);
        var closed = new RetirementResult(Busy: 1, Retired: 0, Closed: 1, Stance: DiplomaticStance.Neutral);
        var blocked = new RetirementResult(Busy: 1, Retired: 0, Closed: 0, Stance: DiplomaticStance.AtWar);

        // A saved key can disagree with the row. Only the row determines who is busy.
        CheckPair(live, (0, 1), unrelated, "an unrelated retirement leaves two living countries at war");
        CheckPair(dead, (0, 2), closed, "an old war with a gone country closes before its retirement");
        CheckPair(live, (0, 2), closed, "a key for two living countries cannot hide a gone endpoint");
        CheckPair(dead, (0, 1), unrelated, "a stale key cannot close a war between living countries");
        CheckPair(-1, (0, 2), closed, "a negative dictionary key does not identify a country");
        CheckPair(999999L << 32, (0, 2), closed, "an oversized high half is ignored");
        CheckPair(999999, (0, 2), closed, "an oversized low half is ignored");
        CheckPair(dead, (-1, 2), blocked, "a missing left end keeps the known candidate busy");
        CheckPair(dead, (2, 999999), blocked, "a missing right end cannot prove a war stale");
        CheckPair(dead, (0, -1), unrelated, "an incomplete unrelated row leaves retirement alone");
    }

    static void CheckPair(long key, (int A, int B) ends, RetirementResult expected, string note)
    {
        var c = new Campaign(61130, new Defines { RetireDeadAfterDays = 10 });
        for (int id = 0; id < 3; id++)
            c.AddNation(new Nation
            {
                Tag = $"Z{id}", MapIndex = id + 1, Population = id == 2 ? 0 : 1_000,
                GoneSinceDay = id == 2 ? 1 : -1, IsHuman = id == 0
            });
        c.Fallen.Add(2);
        SetDay(c, 84);
        var row = new DiplomaticRelation { A = ends.A, B = ends.B, Stance = DiplomaticStance.AtWar };
        c.Relations.Add(key, row);
        var rng = c.Random.State;
        var report = LongCampaign.Run(c);
        var result = new RetirementResult(report.Busy, report.Retired, report.StaleWarsClosed, row.Stance);
        Check(report.Gone == 1 && result == expected && c.Random.State == rng, note);
    }

    static bool RetiredWithoutOrphans(World world) =>
        world.LongDead.RetiredDay == Today &&
        world.C.DormantRelations.Values.All(r => r.A != world.LongDead.Id && r.B != world.LongDead.Id);

    static bool MatchesDirectSweep(World staged, World direct, LongCampaign.Report actual, LongCampaign.Report expected) =>
        actual.ToString() == expected.ToString() &&
        staged.C.DormantRelations.Keys.SequenceEqual(direct.C.DormantRelations.Keys) &&
        CampaignFingerprint.Of(staged.C) == CampaignFingerprint.Of(direct.C);

    static void InterruptedSweep()
    {
        var direct = Build();
        var staged = Build();
        var other = Build();
        var rng = staged.C.Random.State;
        LongCampaign.Sweep(direct.C);
        var expected = LongCampaign.Last;
        using var pass = LongCampaign.SweepStages(staged.C).GetEnumerator();
        Check(pass.MoveNext() && RetiredWithoutOrphans(staged),
            "a pause after retirement exposes no orphaned sleeping relation");
        var first = LongCampaign.Last;
        other.C.Defines.RetireDeadAfterDays = 0;
        var second = LongCampaign.Run(other.C);
        var otherPrint = CampaignFingerprint.Of(other.C);
        Check(!ReferenceEquals(first, second) && second.Retired == 0,
            "a second world completes a different sweep during a pause");
        Check(pass.MoveNext() && ReferenceEquals(LongCampaign.Last, first),
            "pruning resumes the first world's report");
        LongCampaign.Run(other.C);
        Check(!pass.MoveNext() && ReferenceEquals(LongCampaign.Last, first) &&
              MatchesDirectSweep(staged, direct, first, expected) && staged.C.Random.State == rng &&
              CampaignFingerprint.Of(other.C) == otherPrint,
            "interleaved and direct sweeps agree in every decision, table order, world and RNG");
        SetDay(staged.C, Today + 7);
        Check(!LongCampaign.SweepStages(staged.C).Any(), "an ordinary week does no monthly work");
        SetDay(staged.C, Today + 28);
        staged.C.Defines.LongCampaignEnabled = false;
        Check(!LongCampaign.SweepStages(staged.C).Any(), "a disabled monthly sweep stays disabled");
    }
}
