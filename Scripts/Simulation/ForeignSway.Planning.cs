// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

public static partial class ForeignSway
{
    /// <summary>
    /// The computer's programmes, once a month on the country's own day (II.5), through the player's
    /// command. First it stops what does not pay off: a programme that has held the stake under 15 for
    /// half a year, or one it can no longer afford. Then, with a place free, it weighs at most a dozen
    /// countries - its stakes, its land neighbours, its three largest trade partners - and every kind
    /// its check allows there: score = value · aff · afford · room · fit · liking − risk, where value is
    /// its appetite (its character) times the country's place (its subject 1.5, a rival's sphere or its
    /// own weight under pressure 1.2) times (1 + the share of its trade with it), room the share of the
    /// stake still to win (less under another's sphere, more where it already runs a programme:
    /// SwayAiFocus), fit the kind's weight for the computer there (ai_weight, times ai_trade_agreement
    /// with a trade agreement and ai_ally in an ally or subject, less for each of that kind it already
    /// runs: SwayAiKindSpread), liking its character's taste for the kind (sway_programmes), and risk the yearly chance of being found
    /// out times the country's counter-intelligence. It starts the best above SwayAiStartScore. With no
    /// place or no money left it runs a public campaign instead, one at a time, half a year apart.
    /// </summary>
    internal static void AiMonth(Campaign c, Nation actor)
    {
        var d = c.Defines;
        var profile = AiStrategyCatalog.Of(c, actor);
        if (d.SwayResponsesEnabled) ReviewResponses(c, actor, profile.SwayVigilance);
        var appetite = MathF.Max(0f, profile.SwayAppetite);
        var counters = c.SwayCounters;
        var income = ConstructionQueue.WeeklyIncome(c, actor);
        var budget = MathF.Max(0f, d.SwayBudgetShare) * (float.IsFinite(income) ? MathF.Max(0f, income) : 0f);
        var held = Held(c).Of(actor.Id);
        var stopped = Scratch.AiStopped;
        stopped.Clear();
        if (held != null) StopUnproductive(c, actor, held, budget, stopped);
        if (!(appetite > 0f)) return;
        var candidates = Scratch.AiCandidates;
        Gather(c, actor, held, candidates, appetite);
        if (candidates.Count == 0) return;
        int run = ProgrammesRun(c, actor.Id);
        if (run < Places(actor))
        {
            var search = new ProgrammeSearch(c, actor, profile, run, budget);
            if (search.TryStart(held, candidates, stopped)) return;
        }
        if (d.SwayAiOutreach && TryOutreach(c, actor, candidates)) counters.OutreachByComputer++;
    }

    private static void StopUnproductive(Campaign c, Nation actor, List<int> held, float budget, List<int> stopped)
    {
        var d = c.Defines;
        foreach (int id in held)
        {
            var host = c.NationById(id);
            if (StakeOf(host, actor.Id) is not { Programmes: not 0 } stake) continue;
            bool patient = stake.ProgrammesSinceDay < 0 || c.ElapsedDays - stake.ProgrammesSinceDay < d.SwayAiPatienceDays ||
                           stake.Stake >= d.SwayAiKeepAbove;
            bool closed = false;
            for (int bits = stake.Programmes; bits != 0; bits &= bits - 1)
            {
                var p = ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits));
                if (p is null || p.Timed) continue;
                if (patient && Afford(WeeklyMoney(d, p, actor, host), budget) > 0f) continue;
                var stop = new SwayCommand { IssuerId = actor.Id, TargetId = id, Action = SwayAction.Stop, Programme = p.Id };
                stop.Apply(c);
                closed |= stop.Done;
            }
            if (closed) stopped.Add(id);
        }
    }

    private struct ProgrammeSearch(Campaign world, Nation actor, AiStrategyDefinition profile, int run, float budget)
    {
        private readonly Defines _d = world.Defines;
        private readonly bool _parties = SeamOn(world);
        private readonly float _focus = 1f + MathF.Max(0f, world.Defines.SwayAiFocus);
        private readonly float _spread = MathF.Max(0f, world.Defines.SwayAiKindSpread);
        private readonly float _caution = MathF.Max(0f, world.Defines.SwayAiCaution);
        private readonly float _closeness = Math.Clamp(world.Defines.SwayAiPartyCloseness, 0f, 1f);
        private readonly int[] _byKind = Scratch.KindsRun;
        private readonly float[] _worth = Scratch.KindWorth;
        private float _score = float.NegativeInfinity;
        private SwayProgramme _best;
        private int _target = -1;
        private string _party = "";

        internal bool TryStart(List<int> held, List<(int Id, float Value)> candidates, List<int> stopped)
        {
            CountKinds(held);
            float maxAffinity = MathF.Max(0f, _d.SwayAffinityBase) + MathF.Max(0f, _d.SwayAffinitySpan);
            float bestFit = BestFit();
            foreach (var (id, value) in candidates)
            {
                if (BelowCutoff(value * maxAffinity * _focus * bestFit)) break;
                if (stopped.Count > 0 && stopped.Contains(id)) continue;
                var host = world.NationById(id);
                if (!BelowCutoff(Estimate(host, value))) Consider(host);
            }
            if (_best is null || !(_score > _d.SwayAiStartScore)) return false;
            new SwayCommand { IssuerId = actor.Id, TargetId = _target, Action = SwayAction.Start,
                Programme = _best.Id, Party = _party }.Apply(world);
            return true;
        }

        private readonly bool BelowCutoff(float value) => value <= _d.SwayAiStartScore || value < _score;

        private readonly void CountKinds(List<int> held)
        {
            Array.Clear(_byKind);
            if (held == null || run <= 0) return;
            foreach (int id in held)
            {
                int bits = StakeOf(world.NationById(id), actor.Id)?.Programmes ?? 0;
                for (; bits != 0; bits &= bits - 1) _byKind[BitOperations.TrailingZeroCount(bits)]++;
            }
        }

        private readonly float BestFit()
        {
            float best = 0f;
            var kinds = ForeignSwayCatalog.Programmes;
            for (int k = 0; k < kinds.Count; k++)
            {
                var p = kinds[k];
                if (p.BacksParty && !_parties) continue;
                best = MathF.Max(best, MathF.Max(0f, p.AiWeight) * MathF.Max(1f, p.AiTradeAgreement) *
                    MathF.Max(1f, p.AiAlly) * profile.SwayPreference(p.Id) / (1f + _spread * _byKind[p.Index]));
            }
            return best;
        }

        private readonly float Estimate(Nation host, float value)
        {
            var stake = StakeOf(host, actor.Id);
            var pair = CampaignDiplomacy.Peek(world, host.Id, actor.Id);
            bool close = pair is { Stance: DiplomaticStance.Allied } || (host.IsSubject && host.OverlordId == actor.Id);
            var room = MathF.Max(0f, 1f - (stake?.Stake ?? 0f) / 100f) *
                (Largest(host) is { Tier: 3 } top && top.Actor != actor.Id ? Math.Clamp(_d.SwaySphereDamping, 0f, 1f) : 1f) *
                (stake is { Programmes: not 0 } ? _focus : 1f);
            float baseScore = value * Affinity(_d, host, actor) * room;
            float highest = 0f;
            var limits = DomesticPolicy(host);
            if (limits != null && !ApplySwayLaws(world, host)) limits = null;
            var kinds = ForeignSwayCatalog.Programmes;
            for (int k = 0; k < kinds.Count; k++)
            {
                var p = kinds[k];
                if (p.BacksParty && !_parties) { _worth[k] = 0f; continue; }
                float fit = MathF.Max(0f, p.AiWeight) *
                    (pair is { TradeAgreement: true } ? MathF.Max(0f, p.AiTradeAgreement) : 1f) *
                    (close ? MathF.Max(0f, p.AiAlly) : 1f) / (1f + _spread * _byKind[p.Index]);
                _worth[k] = baseScore * fit * profile.SwayPreference(p.Id) * ChannelFactor(limits, p.Reach);
                highest = MathF.Max(highest, _worth[k]);
            }
            return highest;
        }

        private void Consider(Nation host)
        {
            var kinds = ForeignSwayCatalog.Programmes;
            bool war = CampaignDiplomacy.AtWar(world, actor.Id, host.Id);
            float distance = DistanceFactor(_d, actor, host);
            float watch = -1f;
            PartyMatch legal = new(), any = new();
            for (int k = 0; k < kinds.Count; k++)
            {
                if (BelowCutoff(_worth[k])) continue;
                var p = kinds[k];
                float score = _worth[k];
                ref var match = ref (p.LegalPartyOnly ? ref legal : ref any);
                if (!TryRecipient(p, host, ref match, out var party)) continue;
                if (Check(world, actor, host, p, SwayAction.Start, run, war, distance, party?.Id ?? "") != SwayRefusal.None) continue;
                float weekly = Price(p, host, distance) / (p.Timed ? Math.Max(1, p.Weeks) : 1);
                float afford = Afford(weekly, budget);
                if (afford <= 0f) continue;
                score *= afford;
                if (party != null)
                {
                    score *= 1f - _closeness + _closeness * match.Near;
                    if (party.Role == PartyRole.Opposition) score *= OppositionLean(_d, host, actor);
                }
                if (BelowCutoff(score)) continue;
                score -= Risk(p, host, ref watch);
                if (!Better(score, host.Id, p)) continue;
                (_score, _target, _best, _party) = (score, host.Id, p, party?.Id ?? "");
            }
        }

        private readonly bool TryRecipient(SwayProgramme p, Nation host, ref PartyMatch match, out Party party)
        {
            party = null;
            if (!p.BacksParty) return true;
            if (match.Near < 0f) match.Party = ChooseParty(world, actor, host, p, out match.Near);
            party = match.Party;
            return party != null;
        }

        private readonly float Risk(SwayProgramme p, Nation host, ref float watch)
        {
            if (_caution <= 0f) return 0f;
            if (p.ExposureWatch > 0f)
                return MathF.Min(1f, ExposureRate(world, p, actor, host, ref watch) * 52f) * _caution;
            if (p.Exposure <= 0f) return 0f;
            if (watch < 0f) watch = IntelNetworks.CounterIntelligence(world, host);
            return MathF.Min(1f, p.Exposure * 52f) * watch * _caution;
        }

        private readonly bool Better(float score, int id, SwayProgramme p) => score > _score ||
            (score == _score && (id < _target || (id == _target && p.Index < _best.Index)));

        private struct PartyMatch()
        {
            public Party Party;
            public float Near = -1f;
        }
    }
}
