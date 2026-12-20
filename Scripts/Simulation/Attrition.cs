using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// The army's lifecycle: what grows in war, what goes home in peace, and the one
/// thing that actually goes hungry — a pocket nobody relieved.
///
/// Despite the filename, this is NOT about peacetime attrition. (Yeah? NO SHIT, SHERLOCK! (addressing GLM 5.3, who wrote this)) Formations do not
/// decay in peace. They stand, they cost money (the military spending slider),
/// and only an UNPAID SURPLUS goes home — one division at a time, only when the
/// treasury cannot cover it, never one that is holding a front or an order.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — what this file actually does, in order of the Tick:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// 1. STARVE THE POCKETS — the only genuine attrition here: a formation cut off
///   from supply, its stores gone, loses people and organisation daily, down to a
///   floor and no further (PocketHunger*Floor). Hunger weakens a pocket; it takes an
///   enemy to destroy one. (LogisticsCore marks it CutOff, this bleeds it.)
///
/// 2. BURY THE BROKEN — removes formations that have reached zero. Bookkeeping.
///
/// 3. REBUILD THE LOST — the recruitment pass: fills the gap between the army a
///   country has and the one its situation calls for (bigger at war, smaller at
///   peace). One formation at a time in peace, several at a time in war.
///
/// 4. STAND DOWN THE SURPLUS — only at peace, only when the treasury cannot pay:
///   one surplus division goes home, the men return to the manpower reserve.
///   A division holding a front, fighting, or carrying out an order is never surplus.
///
/// WHAT TO CHANGE:
///   • Bigger armies in war → WarDivisionsPerPost, WarCeiling, WarCeilingOverrun.
///   • Faster recovery → WarRaiseBatch (more formations per pass).
///   • Peace that disarms → PeaceDisbandMargin (1.0 = any surplus goes home).
///   • Manpower as the real limit → ManpowerRecoveryRate in defines.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public sealed partial class Defines
{
    /// <summary>
    /// What a front asks of the army at war, in divisions a post of its own: a country at war
    /// raises past its peacetime establishment until it can hold its line this deep.
    /// </summary>
    public float ArmyWarDivisionsPerPost { get; set; } = 1.5f;

    /// <summary>How far past its peacetime establishment a country at war will go - and one being overrun.</summary>
    public float ArmyWarCeiling { get; set; } = 2.5f;
    public float ArmyWarCeilingOverrun { get; set; } = 3.5f;

    /// <summary>The most formations a country being overrun raises at once.</summary>
    public int ArmyEmergencyRaises { get; set; } = 3;

    /// <summary>
    /// The most formations a country short of its front raises in one look. Routine rebuilding
    /// stays one at a time - an army recovers over months, which is what losing one should
    /// cost - but a front that exists today cannot be held by a queue that delivers a single
    /// division a month: the shortage itself is the reason the queue runs several wide.
    /// </summary>
    public int ArmyWartimeRaiseBatch { get; set; } = 3;

    /// <summary>
    /// How far over its establishment a country at peace lets its army sit before one formation
    /// goes home at each look, and only when the treasury cannot pay that surplus. A country
    /// still fighting is not disarmed by a peace it has not made.
    /// </summary>
    public float ArmyPeaceDisbandMargin { get; set; } = 1.05f;
}

public sealed partial class Nation
{
    /// <summary>
    /// The army this country began with, learned the first time anybody asks and never
    /// changed after. The baseline everything below is a multiple of.
    /// </summary>
    public float FoundingDivisions;

    /// <summary>
    /// The army this country is trying to keep NOW.
    ///
    /// It used to be the founding figure and nothing else, with a ceiling of exactly one -
    /// so a country could replace what it lost, up to the army it had on the first morning,
    /// and not one division further. Nobody in the world could arm. A country that was
    /// threatened, voted itself a wartime budget and raised its taxes kept precisely the
    /// army it started with, which is the one thing no state under threat has ever done.
    ///
    /// Now it moves, slowly, towards what the country's own military budget implies - and
    /// that budget already answers to war, to a rival next door, to a neighbour's war and
    /// to what the treasury can bear. Counting the situation once, there, rather than twice.
    /// </summary>
    public float EstablishedDivisions;

    /// <summary>Formations this country has had destroyed, for the record and the ledger.</summary>
    public int FormationsLost;
}

/// <summary>
/// What a war actually costs an army, and how an army comes back.
///
/// Before this, a formation could not be destroyed. Losses came off its strength, and a
/// formation reduced to nothing simply stopped being useful - it stayed in the order of
/// battle, walked out of the line, and refilled itself from the national manpower pool as
/// though the week had not happened. Two years of the Russo-Ukrainian front cost three and a
/// half million casualties and not one formation on either side.
///
/// That is why battles here felt like weather rather than like fighting. Nothing could be
/// won: grinding an enemy division to zero achieved nothing, because it would be back at
/// full strength a fortnight later, and the front only ever moved when somebody walked into
/// a province nobody was standing in. Seven hundred and eleven of the world's captures were
/// walking into a gap; a hundred and eighty-five were winning a battle.
///
/// So a broken formation is destroyed. And because an army that can only shrink is an army
/// that loses every long war by arithmetic, a country below its establishment rebuilds -
/// through the same command a player uses, paying the same manpower and the same money. The
/// two together are what makes a battle worth fighting: breaking a division is permanent,
/// and replacing one is expensive.
/// </summary>
public static class Attrition
{
    // The burial and rebuilding passes keep these between frames: they belong to the campaign being stepped,
    // not to the process, so two campaigns on two threads do not share them.
    private sealed class Board
    {
        public readonly List<Army> Broken = new();
        public readonly Dictionary<int, float> Standing = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, Board> Boards = new();
    [ThreadStatic] private static Board Active;

    /// <summary>Points the scratch at this campaign's board; the stage runner calls it before every resume.</summary>
    internal static void Bind(Campaign campaign) => Active = Boards.GetOrCreateValue(campaign);

    private static List<Army> Broken => Active.Broken;

    /// <summary>
    /// The two ends a pocket can come to in the burial pass, as the outcome tally and the
    /// bench read them. The third and commonest end - beaten in a battle with no road out -
    /// is Warfare's, and carries its own words.
    /// </summary>
    public const string BrokenInAPocket = "destroyed: ground down in a pocket under attack";
    public const string DesertedInAPocket = "dissolved: deserted in a pocket";

    /// <summary>
    /// Formations that melted away in a pocket nobody was attacking, this process: a bench
    /// counter, not campaign state. Hunger alone no longer gets a formation here - only years of
    /// desertion do - so anything but a small number is a rule that has come loose.
    /// </summary>
    public static int StarvedInPockets;

    /// <summary>
    /// A bench's ear on every formation that leaves the world through <see cref="Destroy"/>, and
    /// the reason given. Null in the game; it reads and decides nothing (SimBench --pockets).
    /// </summary>
    public static Action<Campaign, Army, string, bool> Witness;
    private static Dictionary<int, float> Standing => Active.Standing;

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same attrition pass, yielded between its phases.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (campaign is not null) Bind(campaign);
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(Attrition))) yield break;
        if (campaign is null) yield break;
        if (campaign.Armies.Count < 512) StarveThePockets(campaign);
        else foreach (var _ in StarveThePocketsStages(campaign)) yield return 0;
        yield return 0;
        if (CollectBroken(campaign))
        {
            foreach (var _ in BuryTheBrokenStages(campaign)) yield return 0;
            yield return 0;
        }
        // Starving and burying are rates and take their share of the step. Rebuilding is a
        // decision a country makes on a day - it divides the day number by its own interval -
        // so at an hourly step it must happen once on that day rather than every hour of it.
        // Sending home the prisoners of a war that has ended is the same kind of thing.
        if (campaign.StepOpensNewDay)
        {
            foreach (var _ in RebuildTheLostStages(campaign)) yield return 0;
            yield return 0;
            WarLosses.Repatriate(campaign);
        }
    }

    private static void StarveThePockets(Campaign campaign)
    {
        foreach (var _ in StarveThePocketsStages(campaign)) { }
    }

    /// <summary>
    /// A pocket that cannot be relieved does not hold out for six years.
    ///
    /// Being cut off used to cost a formation forty-five thousandths of a per cent of its
    /// strength a day. At that rate an encircled division breaks in a little under six years,
    /// which is to say encirclement cost the encircled nothing at all - and so the one move
    /// that ought to decide a front was not worth making. Fronts moved when somebody walked
    /// into an empty province instead.
    ///
    /// So a pocket collapsed in about six weeks, sooner if it was attacked while it starved -
    /// and that turned out to be the same mistake from the other side. A pocket nobody
    /// touched was gone in a month by arithmetic alone: of the pockets that were never
    /// relieved, one in five was never attacked either (SimBench --pockets, November 2026), a
    /// rising cut off from its own seat starved among its own people, and the player who
    /// reported it put it exactly: divisions in a pocket should weaken, not die by themselves.
    ///
    /// Now hunger takes a pocket down to a floor and stops there: a third of its men, a
    /// quarter of its organisation, a trickle of supply (PocketHunger*Floor). At the floor it
    /// is worth about a hundredth of the division it was, so closing a ring is still the move
    /// that decides a front - but somebody has to come and take it. What destroys a pocket is
    /// a battle that spends its organisation to nothing with no road to fall back along
    /// (Warfare). What it loses on the way down is still counted, below.
    ///
    /// Two things it did not do. The loss is a rate per day and this runs every step, and it
    /// took a whole day's loss each time: at the hourly step a pocket was gone in two days,
    /// which is no time to relieve it and no time for the player to notice it had formed.
    /// And the men it cost were never counted - they came off the formation and out of the
    /// world, so the war that closed the pocket showed none of it. Now they are killed or
    /// taken, on the books of the war that is starving them (see WarLosses).
    ///
    /// The hunger starts when the pocket's own stores are gone, not when the ring closes: what
    /// was stockpiled where it stands feeds it first (StrandedGarrisons.AssessStores). And only
    /// in a war. A country at peace with everybody is not besieged in its own enclave; it
    /// buys bread through the neighbour (LogisticsSystem.AgeCutOff).
    /// </summary>
    private static IEnumerable<int> StarveThePocketsStages(Campaign campaign)
    {
        var defines = campaign.Defines;
        var scale = campaign.TickScale;
        var captured = M.Clamp01(defines.EncircledLossCapturedShare);
        var strengthFloor = M.Clamp01(defines.PocketHungerStrengthFloor);
        var organisationFloor = M.Clamp01(defines.PocketHungerOrganisationFloor);
        var scanned = 0;
        foreach (var army in campaign.Armies)
        {
            if (++scanned % 512 == 0) yield return 0;
            if (!army.CutOff || army.Divisions <= 0f)
            {
                if (!army.CutOff) army.DaysCutOff = 0;
                continue;
            }
            if (MilitaryAccess.MustReturn(campaign, army)) { MilitaryAccess.Provision(army); army.DaysCutOff = 0; continue; }
            // A pocket still living off its stores is fed: it starves when they are gone
            // (LogisticsSystem.AgeCutOff, StrandedGarrisons).
            if (army.PocketStores > 0f) continue;
            if (!LogisticsSystem.Besieged(campaign, army.NationId)) continue;
            // The day count is advanced once, by the supply pass, earlier on this step.
            // Counting it again made every retraced day two days older than the calendar.

            var dayFactor = army.DaysCutOff <= 3 ? 1.0f :
                            army.DaysCutOff <= 9 ? 1.0f + (army.DaysCutOff - 3) * 0.15f :
                            1.6f + MathF.Min(1.0f, (army.DaysCutOff - 9) * 0.2f);
            var pressed = (army.InBattle ? defines.EncircledUnderAttack : 1f) * scale * dayFactor;
            // Down to the floor and not through it. A formation already under a floor - a
            // battle put it there - is left where the battle left it: hunger never raises
            // anything, and it never finishes what the enemy started.
            var before = army.Strength;
            if (before > strengthFloor)
                army.Strength = MathF.Max(strengthFloor, before - defines.EncircledStrengthLoss * pressed);
            if (army.Organisation > organisationFloor)
                army.Organisation = MathF.Max(organisationFloor,
                    army.Organisation - defines.EncircledOrganisationLoss * pressed);

            var men = (before - army.Strength) * army.Divisions * MilitaryBootstrap.DivisionSize;
            if (army.TemplateId == MilitiaCore.TemplateId)
            {
                // One militia formation has its own establishment. Round the two endpoints
                // so hourly steps spend the same headcount as a single daily loss.
                var drop = MathF.Round(before * army.MaxPersonnel) - MathF.Round(army.Strength * army.MaxPersonnel);
                men = MathF.Min(army.Personnel, drop);
                if (men == army.Personnel && men >= 0f) army.Strength = 0f;
            }
            if (men <= 0f) continue;
            army.Personnel = Math.Max(0, army.Personnel - (int)MathF.Round(men));
            WarLosses.Record(WarLosses.WarOf(campaign, army), army.NationId,
                men * (1f - captured), 0f, men * captured);
        }
    }

    /// <summary>
    /// Formations that no longer exist in any meaningful sense are removed from the world.
    ///
    /// A division at five per cent strength is not a division that is losing; it is one that
    /// has lost. Keeping it in the order of battle is what made every engagement inconclusive
    /// and every front a treadmill.
    /// </summary>
    private static bool CollectBroken(Campaign campaign)
    {
        var floor = campaign.Defines.DivisionBrokenStrength;
        Broken.Clear();
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            if (army.Divisions < 0.05f || army.Strength <= floor)
                Broken.Add(army);
        }
        return Broken.Count > 0;
    }

    private static IEnumerable<int> BuryTheBrokenStages(Campaign campaign)
    {
        yield return 0;

        for (var bi = 0; bi < Broken.Count; bi++)
        {
            if (bi > 0 && bi % 8 == 0 && Campaign.StageOverdue()) yield return 0;
            var army = Broken[bi];
            // Three ways to be here, and they are three different stories. A pocket ground
            // down in a battle was taken: what is left of it are the other side's prisoners.
            // A pocket nobody was attacking cannot have starved to this - hunger stops at its
            // floor - so its men left it, a few each week, over years (Desertion); they are
            // already on the war's books, and nobody is captured. Anything else broke in the
            // open field.
            if (army.CutOff && army.InBattle)
            {
                WarLosses.Surrender(campaign, army);
                Destroy(campaign, army, BrokenInAPocket);
            }
            else if (army.CutOff)
            {
                StarvedInPockets++;
                Destroy(campaign, army, DesertedInAPocket);
            }
            else Destroy(campaign, army, "destroyed: broken in the field");
        }
        campaign.MarkStrategicChange();
    }

    /// <summary>
    /// Take one formation out of the world, wherever the reason came from.
    ///
    /// Shared with the retreat, which needs exactly this and used to have nothing: a
    /// formation beaten out of a province with no friendly ground next to it was left
    /// standing in the province it had just lost, and the code said so in a diagnostic
    /// marked `known_defect=true`. What has actually happened to such a formation is that
    /// it surrendered, so it is removed and counted.
    /// </summary>
    public static void Destroy(Campaign campaign, Army army, string reason, bool lost = true)
    {
        if (campaign is null || army is null) return;
        Witness?.Invoke(campaign, army, reason, lost);
        campaign.Armies.Remove(army);
        var owner = campaign.NationById(army.NationId);
        // A formation stood down is not a formation lost. The ledger, the attrition report
        // and the war tally are all about what a war cost, and a peacetime demobilisation
        // would read as casualties in every one of them.
        if (owner is not null && lost) owner.FormationsLost++;

        // The battle it was standing in, and the line it was posted to, both hold its id
        // rather than the formation itself. A dangling id is harmless where it is read -
        // the lookup simply misses - but leaving it would put it in a save, so it goes.
        var battles = campaign.Battles;
        for (var i = 0; i < battles.Count; i++)
        {
            var battle = battles[i];
            if (battle.Ended) continue;
            battle.Attackers.Remove(army.Id);
            battle.Defenders.Remove(army.Id);
        }
        var lines = campaign.FrontLines;
        for (var i = 0; i < lines.Count; i++) lines[i].Posts.Remove(army.Id);

        // The same tally the rest of warfare reports through, so the bench and the in-game
        // console say this out loud rather than leaving a formation to quietly vanish from
        // a list.
        if (lost) Warfare.OutcomeTally[reason] = Warfare.OutcomeTally.GetValueOrDefault(reason) + 1;
    }

    /// <summary>
    /// The army this country is trying to keep, and what decides it.
    ///
    /// One term, and it is deliberate: the military budget. A country at war votes sixteen
    /// per cent of its spending to the army, a threatened one nine, a quiet one four and a
    /// half - see AiStatecraft.Economy - so the whole of the geopolitics is already in that
    /// number, and reading it here counts the situation once rather than twice.
    ///
    /// Two things temper it. Men, because an establishment is people and a country whose
    /// reserve is empty is not keeping a larger army whatever it votes. And the country's
    /// own long habit: two neighbours with the same budget do not keep the same army, and a
    /// world where they did would have every border in it mirror-imaged.
    /// </summary>
    internal static float Establishment(Campaign campaign, Nation nation)
    {
        var defines = campaign.Defines;
        if (nation.FoundingDivisions <= 0f) return nation.EstablishedDivisions;

        var voted = nation.MilitarySpending / MathF.Max(0.0001f, defines.BaselineMilitarySpending);
        var demand = MathF.Pow(MathF.Max(0.05f, voted), defines.ArmyDemandElasticity);

        // Men. Measured against the army it began with, so a country that has spent its
        // reserve cannot vote itself divisions it has nobody to put in.
        var reserve = nation.ManpowerReserve /
                      MathF.Max(1f, nation.FoundingDivisions * MilitaryBootstrap.DivisionSize);
        demand *= M.Clamp(defines.ArmyManpowerFloor + reserve * defines.ArmyManpowerWeight,
            defines.ArmyManpowerFloor, 1.15f);

        // And its own habit, which is a hash rather than a roll: this is asked for every
        // country every cycle, and consuming the campaign's generator here would make every
        // other roll in the world land differently because one army moved.
        demand *= 1f + (Habit(campaign.Seed, nation.Id, campaign.ElapsedDays,
            defines.ArmyHabitSeasonDays) - 0.5f) * defines.ArmyHabitSpread;

        return nation.FoundingDivisions *
               M.Clamp(demand, defines.ArmyDemandFloor, defines.ArmyDemandCeiling);
    }

    /// <summary>A country's own slow wobble, nought to one, from the seed and the season.</summary>
    private static float Habit(int seed, int nationId, int day, int seasonDays)
    {
        unchecked
        {
            var hash = (uint)(seed * 73856093) ^ (uint)(nationId * 19349663) ^
                       (uint)(day / Math.Max(1, seasonDays) * 83492791);
            hash ^= hash >> 13;
            hash *= 2654435761u;
            hash ^= hash >> 16;
            return (hash & 0xFFFFFF) / (float)0x1000000;
        }
    }

    /// <summary>
    /// A country below the army it is built to keep raises another formation.
    ///
    /// Through <see cref="RaiseArmyCommand"/>, which is the command a player's own recruiting
    /// button issues: the same money, the same manpower, the same placement rules. An AI that
    /// rebuilt by a private path would sooner or later rebuild by different rules, and the
    /// first thing anybody would notice is that it was cheating.
    ///
    /// One formation at a time, and rarely, so an army recovers over months rather than
    /// between two frames - which is both what it should cost and what makes losing one feel
    /// like something.
    /// </summary>
    private static void RebuildTheLost(Campaign campaign)
    {
        foreach (var _ in RebuildTheLostStages(campaign)) { }
    }

    private static IEnumerable<int> RebuildTheLostStages(Campaign campaign)
    {
        var defines = campaign.Defines;

        // Every country's army, counted in one pass over the divisions rather than one pass
        // per country. The difference is three hundred thousand steps a day against thirteen
        // hundred, for the same answer.
        Standing.Clear();
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            Standing[army.NationId] = Standing.GetValueOrDefault(army.NationId) + army.Divisions;
        }

        var active = campaign.ActiveNations;
        var checkedCount = 0;
        for (var ni = 0; ni < active.Count; ni++)
        {
            var nation = active[ni];
            if (nation.Population <= 0) continue;
            if (++checkedCount % 16 == 0 && Campaign.StageOverdue()) yield return 0;
            var strength = Standing.GetValueOrDefault(nation.Id);

            // A country with no opening army would otherwise learn zero every day and
            // never visit the ordinary staff recruitment branch below.
            if (strength <= 0f && nation.Population <= 150_000 && HistoricalLevy.Window(campaign) &&
                (campaign.ElapsedDays + nation.Id) % Math.Max(1, defines.ArmyRebuildIntervalDays) == 0 &&
                HistoricalLevy.TryRaise(campaign, nation, HomeState(campaign, nation))) continue;

            // What it began with, learned on first sight and never changed after.
            if (nation.FoundingDivisions <= 0f)
            {
                nation.FoundingDivisions = strength;
                nation.EstablishedDivisions = strength;
                continue;
            }

            // A country being overrun rebuilds three times as often, and on credit (WarWeariness):
            // the money a country is short of is not a reason to stop defending it.
            var overrun = WarWeariness.Overrun(campaign, nation);
            // A country at war short of the army its front needs raises twice as often; one
            // being overrun three times as often, and several formations at once.
            var warNeed = WarNeed(campaign, nation);
            var shortOfFront = warNeed > strength;
            var interval = overrun ? Math.Max(1, defines.ArmyRebuildIntervalDays / 3)
                : shortOfFront ? Math.Max(1, defines.ArmyRebuildIntervalDays / 2)
                : defines.ArmyRebuildIntervalDays;
            if ((campaign.ElapsedDays + nation.Id) % interval != 0) continue;

            var mayRecruit = Delegation.ComputerRuns(nation, Delegation.Army);
            var mayReduce = Delegation.ComputerRuns(nation, Delegation.Demobilisation);
            if (!mayRecruit && !mayReduce) continue;

            // The establishment follows the country's own budget, and it follows it slowly:
            // an army is not raised or sent home in a fortnight, and a target that jumped
            // would have every country in the world lurching between two sizes.
            nation.EstablishedDivisions = M.Lerp(nation.EstablishedDivisions,
                Establishment(campaign, nation), defines.ArmyEstablishmentDrift);

            // Over establishment, and only at peace. A war the country is still fighting is
            // not a reason to send the army home. At peace the surplus goes only when the
            // treasury cannot pay for it: a country that can pay keeps the army it raised.
            // The same rule is the player's staff and every other government.
            var fighting = false;
            var liveWars = Warfare.LiveWars(campaign);
            for (var wi = 0; wi < liveWars.Count; wi++)
                if (!liveWars[wi].Ended && liveWars[wi].Involves(nation.Id)) { fighting = true; break; }
            if (mayReduce && !fighting && strength > nation.EstablishedDivisions * defines.ArmyPeaceDisbandMargin)
            {
                var surplus = MathF.Max(1f, strength - nation.EstablishedDivisions);
                var threatened = nation.WarPlanTargetId >= 0 || AiStatecraft.Threatened(campaign, nation);
                if (!threatened && (nation.Treasury < 0f || (nation.Treasury < defines.ArmyRebuildCost * surplus && nation.Gdp > 0 && nation.Treasury / nation.Gdp < 0.005f)))
                {
                    StandDown(campaign, nation);
                    continue;
                }
            }
            if (!mayRecruit) continue;
            // Over the wartime margin and not short of the front: do not raise further.
            if (fighting && strength > nation.EstablishedDivisions * defines.ArmyDisbandMargin &&
                strength >= warNeed) continue;

            // In peace the budget's army; at war the army the front needs, up to a ceiling of the
            // budget's - higher for a country whose ground is being taken. Sudan held ten posts
            // of its civil war with seven divisions and raised nothing, because seven was its
            // peacetime establishment.
            var target = nation.EstablishedDivisions * defines.ArmyRebuildCeiling;
            if (warNeed > target)
            {
                var budgetCeiling = nation.EstablishedDivisions *
                    (overrun ? defines.ArmyWarCeilingOverrun : defines.ArmyWarCeiling);
                target = MathF.Max(budgetCeiling, MathF.Min(warNeed, overrun ? warNeed : MathF.Max(budgetCeiling, warNeed * 0.75f)));
            }
            if (strength >= target) continue;
            // The staff can spend a player's cash, but delegating recruitment is
            // not permission to issue bonds. Emergency defence still takes priority
            // over the normal construction reserve.
            var urgent = overrun || shortOfFront;
            var mayBorrow = urgent && !nation.IsHuman;
            // What a division really costs this country (recruitment_cost and the depot bill), and the
            // weeks of queued construction the builders are owed. The check used to be the flat
            // ArmyRebuildCost (0.18) for a 0.60 division: Albania's staff spent 1.2 of a 1.53 treasury
            // on two divisions in five weeks and its only factory site stopped for the rest of the year.
            var reserve = urgent ? 0f : ConstructionQueue.Bill(campaign, nation, defines.ArmyStaffConstructionReserveWeeks);
            var staffTemplate = HistoricalInfantry.Current(campaign);
            if (!RecruitmentSystem.IsTemplateAvailable(campaign, nation, staffTemplate.Id)) continue;
            var floor = defines.ArmyRebuildCost * RecruitmentSystem.TreasuryScale(campaign, nation);
            var price = MathF.Max(floor, StaffDivisionCost(campaign, nation) + reserve);
            if (nation.Treasury < price && !mayBorrow) continue;

            var home = HomeState(campaign, nation);
            if (home < 0) continue;
            var raises = overrun ? Math.Max(1, Math.Min(defines.ArmyEmergencyRaises, (int)MathF.Ceiling((target - strength) / 3f)))
                : shortOfFront ? Math.Max(1, Math.Min(defines.ArmyWartimeRaiseBatch, (int)MathF.Ceiling(target - strength)))
                : 1;
            for (var raise = 0; raise < raises; raise++)
            {
                if (nation.ManpowerReserve < staffTemplate.RecruitmentPersonnel) break;
                // The reserve that refills the formations already in the field is not spent on new ones.
                if (!WarWeariness.MayRaise(campaign, nation)) break;
                if (nation.Treasury < price && !mayBorrow) break;
                var paidFrom = nation.Treasury;
                var queued = campaign.Recruitment.Count;
                var order = new RaiseArmyCommand
                {
                    IssuerId = nation.Id,
                    StateMapIndex = home,
                    TemplateId = staffTemplate.Id,
                    Divisions = 1f,
                    AllowDeficit = mayBorrow
                };
                order.Apply(campaign);
                if (campaign.Recruitment.Count == queued) break;
                // The staff acting for a player who delegated the army says so, with the bill: a
                // division raised on the player's money used to leave no line anywhere.
                if (nation.IsHuman && order.FailureReason.Length == 0)
                    campaign.Chronicle.Record(campaign, "army_raised_by_staff", nation.Id,
                        subject: Fmt.Money(MathF.Max(0f, paidFrom - nation.Treasury)),
                        place: campaign.StateByMapIndex(home)?.Name ?? "", isPublic: false);
                strength += HistoricalInfantry.Weight(staffTemplate, staffTemplate.RecruitmentPersonnel);
            }
            Standing[nation.Id] = strength;
        }
    }

    /// <summary>
    /// The army a country's fronts need: its own posts on every war it is fighting, so deep.
    /// Nothing at peace. A short border war is fought with the army there is.
    /// </summary>
    private static float WarNeed(Campaign campaign, Nation nation)
    {
        var controllers = campaign.ProvinceController;
        if (controllers is null) return 0f;
        var posts = 0;
        var wars = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < wars.Count; wi++)
        {
            var war = wars[wi];
            if (war.Ended || war.Limited || !war.Involves(nation.Id)) continue;
            foreach (var province in war.FriendlyFrontSet(nation.Id))
                if (province < controllers.Length && controllers[province] == (ushort)nation.MapIndex) posts++;
        }
        return posts * campaign.Defines.ArmyWarDivisionsPerPost;
    }

    /// <summary>
    /// Send one formation home.
    ///
    /// The weakest one that is not holding a war: not a battle, not a front, not ground
    /// taken from the enemy while the war is still on, and not a plan that is actually
    /// marching. A default plan flag on a garrison is not that. Most of its people go
    /// back into the reserve. The country is told why.
    /// </summary>
    private static void StandDown(Campaign campaign, Nation nation)
    {
        Army weakest = null;
        foreach (var army in campaign.Armies)
        {
            if (army.NationId != nation.Id || HoldingTheWar(campaign, nation, army)) continue;
            if (weakest is null || army.Power < weakest.Power) weakest = army;
        }
        if (weakest is null) return;

        // The same stand-down as a player's order (Demobilisation): the men to the reserve.
        Demobilisation.StandDown(campaign, nation, weakest, "unpaid_surplus");
    }

    /// <summary>
    /// A formation the country still needs for a war it is fighting: on that war's line,
    /// standing on ground it has taken, or carrying out an order. A plan flag with nowhere
    /// to go is a garrison and may be the surplus.
    /// </summary>
    private static bool HoldingTheWar(Campaign campaign, Nation nation, Army army)
    {
        if (army.InBattle || army.AssignedWarId >= 0 || army.FrontLineId >= 0) return true;
        if (army.PlanActive && (army.OrderProvinceId >= 0 || army.Route.Count > 0 || army.PlannedRoute.Count > 0))
            return true;
        if (army.ProvinceId <= 0) return false;
        var map = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        var liveWars = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < liveWars.Count; wi++)
        {
            var war = liveWars[wi];
            if (war.Ended || !war.Involves(nation.Id)) continue;
            if (war.FriendlyFrontSet(nation.Id).Contains(army.ProvinceId)) return true;
            if (map is null || controllers is null || army.ProvinceId >= map.ProvinceToNation.Length ||
                army.ProvinceId >= controllers.Length) continue;
            var owner = map.ProvinceToNation[army.ProvinceId];
            if (owner != 0 && owner != (ushort)nation.MapIndex &&
                controllers[army.ProvinceId] == (ushort)nation.MapIndex)
                return true;
        }
        return false;
    }

    /// <summary>Where a country raises troops: the most populous region it still holds.</summary>
    /// <summary>What one division of the staff's template costs this country, as RaiseArmyCommand will charge it.</summary>
    internal static float StaffDivisionCost(Campaign campaign, Nation nation)
    {
        var template = HistoricalInfantry.Current(campaign);
        return template is null ? campaign.Defines.ArmyRebuildCost * RecruitmentSystem.TreasuryScale(campaign, nation)
            : RecruitmentSystem.TotalBatchCost(campaign, nation, template, 1, MobilisationMode.Standard, out _);
    }

    private static int HomeState(Campaign campaign, Nation nation)
    {
        var states = campaign.StatesOf(nation);
        var best = -1;
        var people = 0L;
        for (var i = 0; i < states.Length; i++)
        {
            var state = states[i];
            if (state.Population > people)
            {
                people = state.Population;
                best = state.MapIndex;
            }
        }
        if (best >= 0 && RecruitmentSystem.DeploymentProvince(campaign, nation.Id, best) > 0)
            return best;

        var bestControlled = -1;
        var controlledPeople = 0L;
        for (var i = 0; i < states.Length; i++)
        {
            var state = states[i];
            if (state.Population > controlledPeople &&
                RecruitmentSystem.DeploymentProvince(campaign, nation.Id, state.MapIndex) > 0)
            {
                controlledPeople = state.Population;
                bestControlled = state.MapIndex;
            }
        }
        // A capital or largest region under occupation is not a place a division can be
        // trained. The emergency path uses the largest region the country still controls;
        // the ordinary path keeps its old answer when every region is occupied.
        return bestControlled >= 0 ? bestControlled : best;
    }
}
