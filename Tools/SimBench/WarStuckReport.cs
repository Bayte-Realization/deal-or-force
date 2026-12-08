using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Why a war is still on the map after a year.
///
/// The simulation already writes down what its last attempt at peace came to (WarCore.LastNegotiation)
/// and whether an offer is sitting unanswered. Ten years of the bench showed wars at a hundred
/// points - decided by every measure the game keeps - running for five hundred days; this prints the
/// war's own account of why, instead of guessing from the score.
/// </summary>
internal static class WarStuckReport
{
    public static int Run(Campaign c, int days)
    {
        c.IsPaused = false;
        var tally = new Tally(c);
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (c.SimulationFault.Length > 0)
            {
                Console.WriteLine($"WARS_FAULT day={c.ElapsedDays} fault={c.SimulationFault}");
                return 1;
            }
            tally.Observe(c);
            if (day % 90 == 0 || day == days) Report(c);
        }
        tally.Print(c);
        return 0;
    }

    /// <summary>
    /// The whole run in one line, for an A/B: wars begun and ended, how long the ended ones lasted,
    /// how many ended inside a month (a blitz) and how many are over a year old (a freeze), and how
    /// often ground changed hands between countries at war. Wars are followed by id, because an
    /// ended war may be dropped from the list before the run is over.
    /// </summary>
    private sealed class Tally
    {
        private readonly Dictionary<int, int> started = new();
        private readonly Dictionary<int, int> ended = new();
        private readonly HashSet<int> initial = new();
        private readonly Dictionary<int, string> names = new();
        private ushort[] control;
        private long changes;
        // The peace caucus (ParliamentaryPolitics; step 6 of the parties design reads it from the
        // seats): parliament-days at war, of them with a peace mandate and with the budget cut,
        // mandates begun, the countries that ever had one, and the dovish share at war.
        private long warDays, mandateDays, cutDays, mandatesBegun;
        private double dovishAtWar;
        private readonly HashSet<int> mandated = new();
        // The same world read by two shadow chambers on every review day (ParliamentaryPolitics'
        // own arithmetic, nothing applied): the chamber of before, from approval, and the chamber of
        // seats. The worlds of an A/B part after a few months (wars begun differ by a third), so their
        // mandates count different wars; the shadows count the same ones.
        private readonly Shadow byApproval = new(false), bySeats = new(true);

        private sealed class Shadow
        {
            public readonly bool Seats;
            public readonly Dictionary<int, (float Dovish, bool Active)> State = new();
            public readonly HashSet<int> Mandated = new();
            public long Begun, Days;
            public Shadow(bool seats) => Seats = seats;
        }

        private static void Review(Campaign c, Nation n, bool atWar, Shadow shadow)
        {
            var approval = ElectoralPolitics.Approval(c, n);
            var seated = PartyPolitics.Seated(c, n, out var government, out var governmentDoves, out var oppositionDoves) && shadow.Seats;
            shadow.State.TryGetValue(n.Id, out var state);
            if (!atWar)
            {
                ParliamentaryPolitics.PeaceChamber(approval, seated, government, governmentDoves, oppositionDoves, out var dovish, out _);
                shadow.State[n.Id] = (dovish, false);
                return;
            }
            if (!shadow.State.ContainsKey(n.Id)) state = (0.10f, false);
            var fatigue = WarWeariness.NationalFatigue(c, n);
            var debt = n.DebtCondition >= DebtCondition.Stressed ? 0.15f : 0f;
            var shortage = n.ShortageIndex > 0.20f ? 0.15f : 0f;
            ParliamentaryPolitics.WarChamber(state.Dovish, fatigue, debt, shortage, approval, seated, government, governmentDoves, oppositionDoves,
                out var next, out _, out var opposition);
            var active = state.Active;
            if (ParliamentaryPolitics.MandateCalled(c.Defines, next, opposition, fatigue))
            {
                if (!active) { shadow.Begun++; shadow.Mandated.Add(n.Id); }
                active = true;
            }
            else if (fatigue < 0.20f) active = false;
            shadow.State[n.Id] = (next, active);
        }

        public Tally(Campaign c)
        {
            control = (ushort[])c.ProvinceController?.Clone();
            foreach (var war in c.Wars) if (!war.Ended) { initial.Add(war.Id); started[war.Id] = war.StartedDay; Name(c, war); }
        }

        private void Name(Campaign c, StrategicWar war)
        {
            if (!names.ContainsKey(war.Id))
                names[war.Id] = $"{c.NationById(war.AttackerId)?.Tag}->{c.NationById(war.DefenderId)?.Tag} '{war.Name}'";
        }

        public void Observe(Campaign c)
        {
            var live = new HashSet<int>();
            foreach (var war in c.Wars)
            {
                if (!started.ContainsKey(war.Id)) started[war.Id] = war.StartedDay;
                Name(c, war);
                if (war.Ended) { if (!ended.ContainsKey(war.Id)) ended[war.Id] = war.EndedDay >= 0 ? war.EndedDay : c.ElapsedDays; }
                else live.Add(war.Id);
            }
            foreach (var id in started.Keys)
                if (!live.Contains(id) && !ended.ContainsKey(id)) ended[id] = c.ElapsedDays;
            var interval = Math.Max(1, c.Defines.ParliamentReviewDays);
            var reviewDay = c.ElapsedDays > 0 && c.ElapsedDays % interval == 19;
            foreach (var n in c.Nations)
            {
                if (n.Parliament is not { } p || !ParliamentaryPolitics.Eligible(n) || c.Fallen.Contains(n.Id)) continue;
                if (p.PeaceMandateActive && p.PeaceMandateDay == c.ElapsedDays) { mandatesBegun++; mandated.Add(n.Id); }
                var atWar = false;
                foreach (var war in c.Wars) if (!war.Ended && war.Involves(n.Id)) { atWar = true; break; }
                if (reviewDay)
                {
                    Review(c, n, atWar, byApproval);
                    Review(c, n, atWar, bySeats);
                }
                if (!atWar) continue;
                if (byApproval.State.TryGetValue(n.Id, out var a) && a.Active) byApproval.Days++;
                if (bySeats.State.TryGetValue(n.Id, out var b) && b.Active) bySeats.Days++;
                warDays++;
                dovishAtWar += p.DovishShare;
                if (p.PeaceMandateActive) mandateDays++;
                if (p.MilitaryBudgetCutActive) cutDays++;
            }
            var now = c.ProvinceController;
            if (now is null || control is null || now.Length != control.Length) { control = (ushort[])now?.Clone(); return; }
            for (var p = 1; p < now.Length; p++)
                if (now[p] != control[p]) { changes++; control[p] = now[p]; }
        }

        public void Print(Campaign c)
        {
            var lengths = ended.Select(kv => kv.Value - started[kv.Key]).OrderBy(x => x).ToArray();
            var open = started.Keys.Where(id => !ended.ContainsKey(id)).Select(id => c.ElapsedDays - started[id]).ToArray();
            Console.WriteLine($"WARS_SUMMARY days={c.ElapsedDays} begun={started.Count - initial.Count} initial={initial.Count} " +
                $"ended={lengths.Length} median_days={(lengths.Length > 0 ? lengths[lengths.Length / 2] : 0)} " +
                $"ended_within_30={lengths.Count(x => x <= 30)} ended_within_90={lengths.Count(x => x <= 90)} " +
                $"open={open.Length} open_over_year={open.Count(x => x >= 365)} control_changes={changes}");
            // Each war by name: what the opening had, what began and what ended, for reading a run
            // against another rather than only counting.
            foreach (var id in started.Keys.OrderBy(id => started[id]).ThenBy(id => id))
                Console.WriteLine($"WAR_LINE {(initial.Contains(id) ? "opening" : "begun")} day={started[id]} " +
                                  $"{(ended.TryGetValue(id, out var end) ? $"ended={end}" : "open")} {names.GetValueOrDefault(id, "?")}");
            Console.WriteLine($"WARS_PARLIAMENT party_elections={c.Defines.PartyElections} parliament_days_at_war={warDays} " +
                $"mandate_days={mandateDays} ({(warDays > 0 ? mandateDays / (double)warDays : 0):0.000}) budget_cut_days={cutDays} " +
                $"({(warDays > 0 ? cutDays / (double)warDays : 0):0.000}) mandates_begun={mandatesBegun} countries_mandated={mandated.Count} " +
                $"mean_dovish_at_war={(warDays > 0 ? dovishAtWar / warDays : 0):0.000}");
            Console.WriteLine($"WARS_PARLIAMENT_SHADOW same world, approval chamber: mandates_begun={byApproval.Begun} countries_mandated={byApproval.Mandated.Count} " +
                $"mandate_days={byApproval.Days} ({(warDays > 0 ? byApproval.Days / (double)warDays : 0):0.000}); seats chamber: mandates_begun={bySeats.Begun} " +
                $"countries_mandated={bySeats.Mandated.Count} mandate_days={bySeats.Days} ({(warDays > 0 ? bySeats.Days / (double)warDays : 0):0.000})");
        }
    }

    private static void Report(Campaign c)
    {
        var open = c.Wars.Count(w => !w.Ended);
        var old = c.Wars.Where(w => !w.Ended && c.ElapsedDays - w.StartedDay >= 365)
            .OrderByDescending(w => c.ElapsedDays - w.StartedDay).Take(6).ToArray();
        Console.WriteLine($"DAY {c.ElapsedDays}: open={open} older_than_a_year={old.Length}");
        foreach (var war in old)
        {
            Console.WriteLine($"  WAR {c.NationById(war.AttackerId)?.Tag}->{c.NationById(war.DefenderId)?.Tag} " +
                              $"civil={(war.CivilConflict ? 1 : 0)} " +
                              $"age={c.ElapsedDays - war.StartedDay} score={war.WarScore:0.0} " +
                              $"attOcc={war.AttackerOccupiedValue:0.00} defOcc={war.DefenderOccupiedValue:0.00} " +
                              $"pending={war.PendingOfferFromId} lastProposal={war.LastPeaceProposalDay} " +
                              $"stalled={(war.Stalled ? 1 : 0)} last=[{war.LastNegotiation}]");
            // What the score is made of, and what the war has cost each side.
            Console.WriteLine($"    PARTS occ={war.OccupationScore:0.0} cap={war.CapitalScore:0.0} army={war.ArmyScore:0.0} " +
                              $"battle={war.BattleScore:0.0} goal={war.ObjectiveScore:0.0} lossA={war.AttackerLosses:0} lossD={war.DefenderLosses:0} " +
                              $"leftA={war.AttackerStrengthLeft:0.00} leftD={war.DefenderStrengthLeft:0.00}");
            // The numbers the decision is actually made of, so a war that never speaks can be told
            // apart from one that speaks and is refused.
            var a = c.NationById(war.AttackerId);
            var d = c.NationById(war.DefenderId);
            if (a is null || d is null) continue;
            Console.WriteLine($"    WHY budgetA={PeaceConference.Budget(c, war, a.Id):0.0} " +
                              $"floorA={WarAims.PeaceFloor(c, a):0.0} budgetD={PeaceConference.Budget(c, war, d.Id):0.0} " +
                              $"floorD={WarAims.PeaceFloor(c, d):0.0} stopA={WarWeariness.TimeToStop(c, war, true)} " +
                              $"stopD={WarWeariness.TimeToStop(c, war, false)} sinceLast={c.ElapsedDays - war.LastPeaceProposalDay} " +
                              $"interval={c.Defines.AiPeaceProposalInterval} minDays={c.Defines.AiMinimumWarDays} " +
                              $"acceptWhiteA={PeaceNegotiation.Acceptance(c, war, a.Id, PeaceTerms.WhitePeace):0.0} " +
                              $"acceptWhiteD={PeaceNegotiation.Acceptance(c, war, d.Id, PeaceTerms.WhitePeace):0.0} " +
                              $"acceptStatusA={PeaceNegotiation.Acceptance(c, war, a.Id, PeaceTerms.StatusQuo):0.0} " +
                              $"acceptStatusD={PeaceNegotiation.Acceptance(c, war, d.Id, PeaceTerms.StatusQuo):0.0} " +
                              $"supportA={a.WarSupport:0.00} supportD={d.WarSupport:0.00}");
            // The gates the statecraft pass walks through before the side that is ahead writes
            // anything: which of them is shut tells why a war won on points never gets its paper.
            var winner = war.WarScore >= 0f ? a : d;
            var loser = ReferenceEquals(winner, a) ? d : a;
            var demand = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
            var decisive = AiStatecraft.WriteDecisiveSettlement(c, winner, war, new PeaceLedger(c, war, winner.Id), demand);
            Console.WriteLine($"    GATES winner={winner.Tag} locked={CivilWarPersistence.NegotiationLocked(c, war)} " +
                              $"overrunA={AiStatecraft.SideOverrun(c, war, true)} overrunD={AiStatecraft.SideOverrun(c, war, false)} " +
                              $"loserSurrenders={Reintegration.ShouldSurrender(c, war, loser)} " +
                              $"nothingByLineWinner={Factions.SideKeepsNothingByTheLine(c, war, war.IsAttacking(winner.Id))} " +
                              $"frozenReadyWinner={AiStatecraft.CivilFrozenOfferReady(c, war, winner.Id)} " +
                              $"reclaimingWinner={Reintegration.Reclaiming(c, war, winner.Id)} " +
                              $"claimsState={Reintegration.ClaimsStateInCivilWar(c, war, winner, loser)} " +
                              $"decisive={decisive} block=[{(decisive ? PeaceConference.BlockReason(c, war, demand) : "")}] " +
                              $"winnerRebel={WarAims.IsRebel(winner)} loserRebel={WarAims.IsRebel(loser)} winnerAi={!winner.IsPlayer}");
        }
    }
}
