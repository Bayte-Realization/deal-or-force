// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

public static partial class ForeignSway
{
    /// <summary>
    /// The programmes' week in one country (II.3.1), on its day, before the stakes move: each power's
    /// programmes are paid (money and credit, or a week unpaid; the fourth ends them), a war ends
    /// them, a week without the opinion one needs neither pays nor grows it, and what is paid grows:
    /// gain = Σ growth · eff, eff = aff · (1 − R) · (1 − S/100) · crowding · damping · the era's norm.
    /// Then each gain takes SwayErosion of itself from the others' stakes in proportion to them.
    /// Fills <paramref name="gains"/> and <paramref name="erosion"/> by the stake's place; false when
    /// nothing grows, and the week is then step 9's.
    /// </summary>
    private static bool ProgrammeWeek(Campaign c, Nation target, List<SwayStake> stakes, float[] gains, float[] erosion)
    {
        var count = Math.Min(stakes.Count, gains.Length);
        Array.Clear(gains, 0, count);
        Array.Clear(erosion, 0, count);
        var running = false;
        for (var i = 0; i < count; i++)
            if (stakes[i].Programmes != 0) { running = true; break; }
        if (!running) return false;
        // Step 11: parties checked and programmes found out before anything is counted or grows.
        if (SeamOn(c)) SeamWeek(c, target, stakes, count);

        float total = 0f;
        for (int i = 0; i < count; i++) total += stakes[i].Stake;
        var week = new ProgrammeReview(c, target, total);
        bool any = false;
        for (int i = 0; i < count; i++)
        {
            if (stakes[i].Programmes == 0) continue;
            gains[i] = week.Gain(stakes[i]);
            any |= gains[i] > 0f;
        }
        if (!any) return false;
        float share = Math.Clamp(c.Defines.SwayErosion, 0f, 1f);
        if (share > 0f) SpreadErosion(stakes, total, share, gains.AsSpan(0, count), erosion);
        return true;
    }

    private static void SpreadErosion(List<SwayStake> stakes, float total, float share,
        ReadOnlySpan<float> gains, float[] erosion)
    {
        for (int b = 0; b < gains.Length; b++)
        {
            if (!(gains[b] > 0f)) continue;
            float others = total - stakes[b].Stake;
            if (others <= 1e-4f) continue;
            float each = share * gains[b] / others;
            for (int a = 0; a < gains.Length; a++)
                if (a != b) erosion[a] += each * stakes[a].Stake;
        }
    }

    // One target's data lives on the stack. A country with no paid
    // programmes does not need to look up intelligence or resistance.
    private struct ProgrammeReview(Campaign c, Nation target, float total)
    {
        private readonly Defines _rules = c.Defines;
        private readonly int _sphere = Largest(target) is { Tier: 3 } holder ? holder.Actor : -1;
        private readonly float _damping = Math.Clamp(c.Defines.SwaySphereDamping, 0f, 1f);
        private readonly float _crowd = total > 100f ? 100f / total : 1f;
        private readonly float _norm = SponsorshipNorm(c);
        private readonly bool _thresholds = ThresholdsOn(c);
        private float _resistance = -1f;

        public float Gain(SwayStake stake)
        {
            var actor = c.NationById(stake.Actor);
            if (!IsCountry(c, actor))
            {
                EndProgrammes(c, target, stake, -1, null);
                return 0f;
            }
            var relation = CampaignDiplomacy.Peek(c, target.Id, actor.Id);
            if (CampaignDiplomacy.AtWar(c, target.Id, actor.Id)) EndIncompatible(stake);
            if (stake.Programmes == 0) return 0f;
            var bill = Invoice(stake, actor, relation);
            var paid = Pay(actor, stake, bill);
            var running = bill.Mask & stake.Programmes;
            float growth = ApplyGrowth(stake, actor, relation, paid ? running : running & TimedMask());
            if (!(growth > 0f) || relation?.Opinion < _rules.SwayNoGrowthOpinion) return 0f;
            if (_resistance < 0f) _resistance = Resistance(c, target);
            float damping = _sphere >= 0 && _sphere != stake.Actor ? _damping : 1f;
            float effect = Affinity(_rules, target, actor) * (1f - _resistance) *
                MathF.Max(0f, 1f - stake.Stake / 100f) * _crowd * damping * _norm;
            float gain = growth * effect;
            if (_thresholds) gain *= ThresholdGrowth(c, target, actor);
            return gain > 0f && float.IsFinite(gain) ? gain : 0f;
        }

        private readonly void EndIncompatible(SwayStake stake)
        {
            int mask = 0;
            for (int bits = stake.Programmes; bits != 0; bits &= bits - 1)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                if (ForeignSwayCatalog.ProgrammeAt(bit) is not { NotAtWar: false }) mask |= 1 << bit;
            }
            if (mask == 0) return;
            EndProgrammes(c, target, stake, mask, "sway_programmes_ended_war");
            c.SwayCounters.EndedAtWar++;
        }

        private readonly record struct Bill(int Mask, float Money, float Credit);

        private readonly Bill Invoice(SwayStake stake, Nation actor, DiplomaticRelation relation)
        {
            int runnable = 0;
            float money = 0f, credit = 0f, distance = -1f;
            for (int bits = stake.Programmes; bits != 0; bits &= bits - 1)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                var p = ForeignSwayCatalog.ProgrammeAt(bit);
                if (p is null) { stake.Programmes &= ~(1 << bit); continue; }
                if (!Holds(p, relation)) continue;
                runnable |= p.Bit;
                if (p.Timed) continue;
                if (distance < 0f) distance = DistanceFactor(_rules, actor, target);
                money += p.GdpCostShare * MathF.Max(0f, target.Gdp) * distance;
                credit += MathF.Max(0f, p.PoliticalPoints);
            }
            if (credit > 0f) credit *= SphereFee(c, actor.Id);
            return new Bill(runnable, money, credit);
        }

        private readonly bool Pay(Nation actor, SwayStake stake, Bill bill)
        {
            if (bill.Money <= 0f && bill.Credit <= 0f) return true;
            var counters = c.SwayCounters;
            if (float.IsFinite(actor.Treasury) && actor.Treasury >= bill.Money && CanPay(actor, bill.Credit))
            {
                var before = actor.Treasury;
                actor.Treasury -= bill.Money;
                actor.PoliticalPoints -= bill.Credit;
                MoneyLedger.Book(actor, MoneyFlow.Diplomacy, actor.Treasury - before);
                stake.UnpaidWeeks = 0;
                stake.LastPaidDay = c.ElapsedDays;
                counters.WeeksPaid++;
                counters.MoneyPaid += bill.Money;
                return true;
            }
            counters.WeeksUnpaid++;
            if (stake.UnpaidWeeks < byte.MaxValue) stake.UnpaidWeeks++;
            if (stake.UnpaidWeeks >= Math.Max(1, _rules.SwayUnpaidWeeksEnd))
            {
                EndProgrammes(c, target, stake, ~TimedMask(), "sway_programmes_ended_unpaid");
                counters.EndedUnpaid++;
            }
            return false;
        }

        private readonly float ApplyGrowth(SwayStake stake, Nation actor, DiplomaticRelation relation, int running)
        {
            float growth = 0f;
            for (int bits = running; bits != 0; bits &= bits - 1)
            {
                var p = ForeignSwayCatalog.ProgrammeAt(BitOperations.TrailingZeroCount(bits));
                if (p.Timed)
                {
                    if (stake.InvestmentWeeksLeft > 0)
                    {
                        growth += p.Growth * (relation is { TradeAgreement: true } ? p.TradeAgreementGrowth : 1f) *
                            GrowthFactor(c, target, p);
                        stake.InvestmentWeeksLeft--;
                    }
                    if (stake.InvestmentWeeksLeft == 0) EndProgrammes(c, target, stake, p.Bit, null);
                    continue;
                }
                growth += p.Growth * GrowthFactor(c, target, p);
                if (p.PublicImageWeekly > 0f && SocialMemory.ImagesEnabled(c))
                    SocialMemory.AddIncident(SocialMemory.Image(target, SocialMemory.NationKey(actor), create: true),
                        p.PublicImageWeekly, p.Name, c.ElapsedDays);
                if (p.ArmyExperienceWeekly > 0f && float.IsFinite(target.ArmyExperience))
                    target.ArmyExperience += p.ArmyExperienceWeekly * ChannelFactor(c, target, p.Reach);
            }
            return growth;
        }
    }
}
