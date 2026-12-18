using System;
using DealOrForce.Simulation;
using static DealOrForce.Simulation.GeopoliticalCycle;

internal static class EscalationReviewTests
{
    [TestSuite("--escalation-review-only", IncludeInDefaultRun = false,
        Description = "Escalation ordered war lookups and exact tension after live conflict and membership changes.")]
    public static void Run()
    {
        var c = new Campaign(20261218);
        for (int id = 0; id < 8; id++)
            c.Nations.Add(new Nation { Id = id, MapIndex = id + 1, Tag = "X" + id, Name = "Country " + id, Population = 1000000 });
        void SetDay(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        SetDay(42733);
        var query = new Escalation.ReviewWars();
        query.BeginSlice(c);
        var count = 0;
        void Check(int first, int second)
        {
            var a = c.Nations[first];
            var b = c.Nations[second];
            var before = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            var expected = CampaignDiplomacy.AtWar(c, first, second);
            var observed = query.Opposed(c, first, second, out var cycle);
            if (expected != observed) throw new Exception($"War differs at {first}/{second}");
            var offset = OriginalOffset(c);
            if (!observed) Exact(cycle, offset);
            Exact(GlobalTensionOffset(c), offset);
            var regime = RegimeForOffset(c, offset);
            if (regime != OriginalRegime(c)) throw new Exception("Regime differs");
            Exact(PairBias(c, a, b, regime), OriginalBias(c, a, b));
            Exact(BilateralRealignmentBias(c, b, a), OriginalBias(c, b, a));
            if (before != CampaignFingerprint.Of(c) || rng != c.Random.State)
                throw new Exception("Conflict review changed the world");
            count++;
        }

        Check(0, 1);
        var war = new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1, Intensity = 1 };
        c.Wars.Add(war);
        Check(0, 1);
        Check(0, 2);
        war.DefenderAllies.Add(2);
        c.MarkWarsChanged();
        Check(0, 2);
        war.Ended = true;
        Check(0, 2);
        var replacement = new StrategicWar { Id = 2, AttackerId = 3, DefenderId = 0 };
        c.Wars[0] = replacement;
        Check(0, 3);
        replacement.AttackerLosses = 50000;
        Check(0, 4);
        replacement.DefenderLosses = 1;
        Check(0, 4);
        for (int i = 1; i < 7; i++)
        {
            c.Wars.Add(new StrategicWar { Id = i + 2, AttackerId = i, DefenderId = i + 1, Intensity = 1 });
            Check(0, 4);
        }
        foreach (var day in new[] { 1, 179, 3650, 36501, 73049 })
        {
            SetDay(day);
            query.BeginSlice(c);
            for (int i = 0; i < 7; i++)
                for (int j = i + 1; j < 8; j++) Check(i, j);
        }
        var missing = new Nation { Id = 23, Tag = "" };
        var accented = new Nation { Id = 2, Tag = "ŁÓDŹ" };
        Exact(BilateralRealignmentBias(c, missing, accented), OriginalBias(c, missing, accented));
        Console.WriteLine($"PASS escalation ({count} exact pair checks)");
    }

    private static void Exact(float observed, float expected)
    {
        if (BitConverter.SingleToInt32Bits(observed) != BitConverter.SingleToInt32Bits(expected))
            throw new Exception($"Escalation mismatch {observed:R} vs {expected:R}");
    }

    // Unbatched calculations from dee14fc9, independent of the shared prefix and capped scan.
    private static uint OriginalPair(int seed, Nation a, Nation b, int epoch, int salt)
    {
        var first = a;
        var second = b;
        if (a is not null && b is not null)
        {
            var cmp = string.Compare(a.Tag, b.Tag, StringComparison.OrdinalIgnoreCase);
            if (cmp > 0 || (cmp == 0 && a.Id > b.Id))
            {
                first = b;
                second = a;
            }
        }
        var hash = Fnv1aInit();
        hash = Fnv1aMixInt(hash, seed);
        hash = Fnv1aMixTag(hash, first?.Tag);
        hash = Fnv1aMixTag(hash, second?.Tag);
        if (string.IsNullOrEmpty(first?.Tag) || string.IsNullOrEmpty(second?.Tag))
        {
            hash = Fnv1aMixInt(hash, first?.Id ?? -1);
            hash = Fnv1aMixInt(hash, second?.Id ?? -1);
        }
        hash = Fnv1aMixInt(hash, epoch);
        hash = Fnv1aMixInt(hash, salt);
        return hash;
    }

    private static float Smoothstep(float t)
    {
        var c = Math.Clamp(t, 0f, 1f);
        return c * c * (3f - 2f * c);
    }

    private static float OriginalOffset(Campaign campaign)
    {
        if (campaign is null || campaign.ElapsedDays <= 0) return 0f;
        var days = campaign.ElapsedDays;
        var phaseShift6y = HashToUnit(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), 0x0610)) * (2.0 * Math.PI);
        var phase6y = days * (2.0 * Math.PI / 2190.0) + phaseShift6y;
        var wave = (float)Math.Sin(phase6y);
        var secondaryWave = (float)Math.Sin(phase6y * 2.3 + 1.2) * 0.35f;
        var phaseShift35y = HashToUnit(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), 0x3510)) * (2.0 * Math.PI);
        var phaseShift137y = HashToUnit(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), 0x1370)) * (2.0 * Math.PI);
        var macroWave = (float)Math.Sin(days * (2.0 * Math.PI / 12775.0) + phaseShift35y) * 0.32f
                      + (float)Math.Sin(days * (2.0 * Math.PI / 50005.0) + phaseShift137y) * 0.24f;
        var decade = DecadeIndex(days);
        var century = CenturyIndex(days);
        var decadeT = Smoothstep((days % DaysPerDecade) / (float)DaysPerDecade);
        var tideNow = HashToSigned(Fnv1aMixInt(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), decade), century));
        var nextCentury = (days + DaysPerDecade) / DaysPerCentury;
        var tideNext = HashToSigned(Fnv1aMixInt(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), decade + 1), nextCentury));
        var decadeTide = M.Lerp(tideNow, tideNext, decadeT) * 0.30f;
        var activeMajorWars = 0;
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (!war.Ended && (war.Intensity >= 1 || war.AttackerLosses + war.DefenderLosses > 50_000))
                activeMajorWars++;
        }
        var warFeedback = MathF.Min(5f, activeMajorWars * 1.5f);
        return Math.Clamp((wave + secondaryWave + macroWave + decadeTide) * 5.2f + warFeedback, -8.0f, 10.0f);
    }

    private static GlobalEraRegime OriginalRegime(Campaign campaign)
    {
        if (campaign is null) return GlobalEraRegime.MultipolarConcert;
        var days = Math.Max(0, campaign.ElapsedDays);
        var decade = DecadeIndex(days);
        var century = CenturyIndex(days);
        var rollHash = Fnv1aMixInt(Fnv1aMixInt(Fnv1aMixInt(Fnv1aMixInt(Fnv1aInit(), campaign.Seed), decade), century), 0xE4A1);
        var bucket = (int)(rollHash % 4u);
        if (days <= 0) return (GlobalEraRegime)bucket;
        var offset = OriginalOffset(campaign);
        if (offset >= 4.2f) return bucket % 2 == 0 ? GlobalEraRegime.RevisionistTide : GlobalEraRegime.PostImperialTurbulence;
        if (offset <= -3.5f) return bucket % 2 == 0 ? GlobalEraRegime.MultipolarConcert : GlobalEraRegime.ArmedDetente;
        return (GlobalEraRegime)bucket;
    }

    private static float OriginalBias(Campaign campaign, Nation a, Nation b)
    {
        if (campaign is null || a is null || b is null || a.Id == b.Id || campaign.ElapsedDays <= 0) return 0f;
        var days = campaign.ElapsedDays;
        var decade = DecadeIndex(days);
        var century = CenturyIndex(days);
        var decadeT = Smoothstep((days % DaysPerDecade) / (float)DaysPerDecade);
        var cur = HashToSigned(OriginalPair(campaign.Seed, a, b, decade, 0xB10C));
        var next = HashToSigned(OriginalPair(campaign.Seed, a, b, decade + 1, 0xB10C));
        var decadeBias = M.Lerp(cur, next, decadeT);
        var centuryBias = HashToSigned(OriginalPair(campaign.Seed, a, b, century, 0xCE47));
        var eraShift = OriginalRegime(campaign) switch
        {
            GlobalEraRegime.MultipolarConcert => 0.12f,
            GlobalEraRegime.ArmedDetente => 0.04f,
            GlobalEraRegime.RevisionistTide => -0.10f,
            GlobalEraRegime.PostImperialTurbulence => -0.14f,
            _ => 0f
        };
        var ramp = MathF.Min(1f, days / 180f);
        return Math.Clamp((decadeBias * 0.68f + centuryBias * 0.32f + eraShift) * ramp, -1f, 1f);
    }
}
