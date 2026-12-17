using System;
using System.Collections.Generic;
using System.Threading;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How many days a country's popularity of ideologies takes to close the whole gap to what its
    /// conditions call for, read linearly: each weekly review closes 7/140 of it, so about half the
    /// gap is gone in fourteen weeks (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.1).
    /// </summary>
    public float PopularityResponseDays { get; set; } = 140f;

    /// <summary>The share no ideology falls below, so that one that has all but gone can come back.</summary>
    public float PopularityFloor { get; set; } = 0.005f;

    /// <summary>What is left of a push from the chronicle after each review: 0.75 gives a push four times its size in all.</summary>
    public float ShockKeep { get; set; } = 0.75f;

    /// <summary>Days between two reviews of one country; each country is reviewed on its own day, (day + id) % this == 0.</summary>
    public int PopularityReviewDays { get; set; } = 7;

    /// <summary>How long a lost war reads as fully lost (<c>war_lost_recent</c> = 1) after the peace...</summary>
    public int WarLostRecentDays { get; set; } = 730;

    /// <summary>...and how many days it then takes to fade to 0.</summary>
    public int WarLostFadeDays { get; set; } = 730;
}

/// <summary>
/// The parties' state of one country (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.2): the popularity
/// of ideologies with its memory (step 4) and the parties (step 5). Null on a country that has never
/// been reviewed - a save from before the parties, a movement, a country founded today - and filled
/// by its first review from what it thinks now; a save from step 4 has the popularity and no parties,
/// and its next review seeds them.
/// </summary>
public sealed class PartySystemState
{
    // Older builds created parties even in the court era. Keep their saved
    // identity/history but exclude them from elections, AI and display.
    internal bool Dormant;
    public bool Initialized;
    public int LastReviewDay = -1;

    /// <summary>The share of each ideology, in the order of <see cref="Campaign.PartyIdeologyOrder"/>; the sum is 1.</summary>
    public float[] Popularity;

    /// <summary>Pushes from the chronicle not yet spent, in the same order; each review adds them and keeps <see cref="Defines.ShockKeep"/> of them.</summary>
    public float[] Shock;

    /// <summary>
    /// The parties, at most <see cref="Defines.PartyMaximum"/> and the form's <c>max_parties</c>, in
    /// the order they were founded (a stable order: the review walks it, the fingerprint mixes it).
    /// Exactly one rules once the country has been seeded.
    /// </summary>
    public List<Party> Parties = new(6);

    /// <summary>The share of the people no party speaks for: 1 − Σ Support.</summary>
    public float Unrepresented;

    /// <summary>The course the government holds; equal to Nation.Ideology (the ruling party follows every SetRegime).</summary>
    public string GoverningIdeology = "";

    /// <summary>The share behind parties whose platform is today's form, and the organised share pressing for another (I.3.2, 8).</summary>
    public float RegimeSupport, RegimePressure;

    /// <summary>The number the next party's id takes ("SRB.p7").</summary>
    public int NextPartySerial;

    /// <summary>
    /// For each ideology, in the order of <see cref="Popularity"/>: how many party reviews in a row
    /// (every <see cref="Defines.PartyLifeDays"/>) its people have stood more than
    /// <see cref="Defines.FoundingGap"/> above what its parties gather. Two and a party may be founded.
    /// </summary>
    public byte[] DemandMonths;

    /// <summary>The day the parties last lived a month (founding, splitting, merging, dissolving, history); -1 before.</summary>
    public int LastLifeDay = -1;

    // ---- the government (step 6: elections from parties, I.3.4) ----

    /// <summary>The day the government (the ruling party and its partners) was last put together; -1 before the first seats.</summary>
    public int GovernmentFormedDay = -1;

    /// <summary>
    /// A government that lost its majority between elections (a partner left, a split) has until this
    /// day to find a partner; -1 when none is being sought. Past it a snap election is called.
    /// </summary>
    public int CoalitionDeadlineDay = -1;

    /// <summary>The day of the snap election called when a broken coalition found no partner; -1 when none is due.</summary>
    public int SnapElectionDay = -1;

    /// <summary>
    /// The government governs without a majority it was meant to have: an election, a seeding or a
    /// lapsed deadline gave it fewer than half the seats. Such a government seeks no partner until the
    /// next election; one that loses a majority it had looks for one (<see cref="CoalitionDeadlineDay"/>).
    /// </summary>
    public bool Minority;
}

public enum PartyStatus : byte { Legal, Underground, Banned }

/// <summary>A party's place: <see cref="Partner"/> and <see cref="Wing"/> come with coalitions (step 6) and wings (step 8a).</summary>
public enum PartyRole : byte { Opposition, Partner, Ruling, Wing }

/// <summary>Why a party's support moved at its last review (I.3.2, 5); each has its own line of translation.</summary>
public enum PartyCause : byte
{
    None, Conditions, Drivers, Shock, Foreign, Incumbency, Status, Organisation, Cohesion, Platform
}

/// <summary>
/// One party (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.2): an ideology and the form of government
/// it wants (its platform), with support, organisation and cohesion. Public fields are saved as they
/// are; the numbers are not rounded, so a loaded world goes on exactly as the saved one would have.
/// </summary>
public sealed class Party
{
    /// <summary>The country's tag and a serial: "SRB.p7". Never reused within the country.</summary>
    public string Id = "";
    /// <summary>The template (common/parties) the party was founded from; "" for a name from the shared patterns.</summary>
    public string Template = "";
    public string Ideology = "";
    /// <summary>The form of government the party wants: an id in common/governments.</summary>
    public string Platform = "";
    /// <summary>The name as a key of translation; NameArg is reserved for a name with a part to fill.</summary>
    public string NameKey = "", NameArg = "";
    public PartyStatus Status;
    public PartyRole Role;
    /// <summary>The share of the whole people behind the party, and the wave it rides (I.3.2, 4).</summary>
    public float Support, Momentum;
    public float Organisation = .3f, Cohesion = .7f;
    public int FoundedDay, RulingSinceDay = -1;
    /// <summary>Party reviews of the month in a row under <see cref="Defines.DissolveSupport"/>.</summary>
    public int WeakMonths;
    /// <summary>The support at each of the last twelve monthly reviews, × 250, oldest first: the arrow and the sparkline.</summary>
    public byte[] History = new byte[12];
    /// <summary>The two largest reasons its support moved at the last review, as shares of the people (signed).</summary>
    public PartyCause CauseKind1, CauseKind2;
    public float CauseValue1, CauseValue2;
    /// <summary>For a <see cref="PartyCause.Drivers"/> reason: the value that drove it (a key a trigger reads, e.g. "inflation").</summary>
    public string CauseDriver1 = "", CauseDriver2 = "";
    /// <summary>
    /// What the party's attraction was made of at its last review, as logarithms of the factors of
    /// I.3.2 (2): the form it wants, organisation, cohesion, legal standing, being in power. The next
    /// review's reasons are the change in each. <see cref="AppealDay"/> is -1 until the first review.
    /// </summary>
    public float LastPlatform, LastOrganisation, LastCohesion, LastStatus, LastIncumbency;
    public int AppealDay = -1;

    /// <summary>
    /// The party's share of the votes and of the seats at the last election (step 6, I.3.4); seats
    /// pass on with a split, a merger or a dissolution between elections. 0 for a party founded since,
    /// and for every party under a form without competing parties.
    /// </summary>
    public float Votes, Seats;

    /// <summary>A coalition partner's condition: the government promise (common/promises) it joined on; "" for none.</summary>
    public string PromiseId = "";

    /// <summary>The day the party walked out of a government over a broken promise; it is not asked back before the next election. -1 otherwise.</summary>
    public int LeftGovernmentDay = -1;

    /// <summary>
    /// The part of <see cref="Support"/> made from abroad at the last review (step 11, II.4):
    /// S · (m − 1) / m for the attraction's factor m = 1 + BackingAppeal · b (ForeignSway.PartyBacking),
    /// at most min(ForeignSupportCap, ForeignSupportPartyShare · S). 0 for a party nobody backs.
    /// </summary>
    public float ForeignSupport;

    /// <summary>ln m of the last review, for the next review's reasons (<see cref="PartyCause.Foreign"/>).</summary>
    public float LastForeign;

    // Where the party stands in the parties' tables (its ideology and platform as indexes), worked
    // out once per plan instead of two dictionary lookups per review. Internal: not saved, not in
    // the fingerprint. Ideology and Platform are written only when a party is founded.
    internal int IndexStamp = -1, IdeologyAt = -1, PlatformAt = -1;
}

public sealed partial class Nation
{
    /// <summary>The popularity of ideologies and, from step 5 of the parties design, the parties (PartyPolitics).</summary>
    public PartySystemState Parties;

    /// <summary>
    /// The parties the executive comes from (I.2, I.7): the head of government's is the ruling
    /// party's id from the country's first review on; the head of state's too where one person holds
    /// both offices, "" beside a separate head of government. "" before the parties are seeded.
    /// </summary>
    public string HeadOfGovernmentPartyId = "";
    public string HeadOfStatePartyId = "";

    /// <summary>
    /// The course before the last one an election or a coalition set, and the day it changed
    /// (PoliticsCore.SetRegime, step 6): alliances and organisations read the nearer of the two for
    /// IdeologyGraceDays (PoliticsCore.SettledDistance). "" and -1 before any such change.
    /// </summary>
    public string PreviousIdeology = "";
    public int PreviousIdeologyDay = -1;
}

public sealed partial class Campaign
{
    /// <summary>
    /// The ideology ids, in the order every country's <see cref="PartySystemState.Popularity"/> is
    /// written in. Saved with the campaign: a save read under a catalogue a mod changed is put back
    /// in order by id, never by index (PartyPolitics.Align).
    /// </summary>
    public string[] PartyIdeologyOrder;

    /// <summary>The <see cref="IdeologyCatalog.Revision"/> the arrays were last put in order for. Not saved.</summary>
    internal int PartyOrderRevision = int.MinValue;

    /// <summary>The day each country last lost a war, by id (CountryConditions.WarLostRecent). Not saved: worked out from the wars.</summary>
    internal int[] WarLostDayById = Array.Empty<int>();
    internal int WarLostRevision = int.MinValue;
    internal int WarLostWarCount = -1;
}

/// <summary>
/// The values the popularity of ideologies is driven by that the game did not have as one number:
/// unemployment, urbanisation, the debt against the economy, a lost war, occupation. Each is read by
/// a trigger through <see cref="ScriptedValues.TryRead"/> under the same name, so a driver, an
/// event's condition and a government's <c>appeal_when</c> read one number.
/// </summary>
public static class CountryConditions
{
    /// <summary>
    /// The share of the working people without work: one minus the employment of the country's
    /// regions (ScenarioState.EmploymentTarget, the households' own figure), weighted by their people.
    /// Not 1 − Nation.EmployedShare: that is the share of the jobs the country can staff, which falls
    /// when there are too few workers, not too few jobs.
    /// </summary>
    public static float Unemployment(Campaign c, Nation n)
    {
        if (c is null || n is null) return 0f;
        var regions = c.StatesOf(n);
        double people = 0, employed = 0;
        for (var i = 0; i < regions.Length; i++)
        {
            var region = regions[i];
            if (region.Population <= 0) continue;
            people += region.Population;
            employed += region.Population * (double)M.Clamp01(region.EmploymentTarget);
        }
        return UnemploymentOf(people, employed);
    }

    /// <summary>The arithmetic of <see cref="Unemployment"/>, shared with the weekly review that sums the regions once for all three.</summary>
    internal static float UnemploymentOf(double people, double employed) =>
        people > 0 ? M.Clamp01(1f - (float)(employed / people)) : 0f;

    /// <summary>The share of the people who live in towns: the regions' urbanisation weighted by their people.</summary>
    public static float Urbanisation(Campaign c, Nation n)
    {
        if (n is null) return 0f;
        if (c is null) return M.Clamp01(n.Urbanisation);
        var regions = c.StatesOf(n);
        double people = 0, urban = 0;
        for (var i = 0; i < regions.Length; i++)
        {
            var region = regions[i];
            if (region.Population <= 0) continue;
            people += region.Population;
            urban += region.Population * (double)M.Clamp01(region.Urbanization);
        }
        return UrbanisationOf(n, people, urban);
    }

    internal static float UrbanisationOf(Nation n, double people, double urban) =>
        people > 0 ? (float)(urban / people) : M.Clamp01(n.Urbanisation);

    /// <summary>Public debt against the economy, as the ratio a newspaper prints (0.9 = 90% of GDP).</summary>
    public static float DebtRatio(Nation n) =>
        n is null || !float.IsFinite(n.PublicDebt) || !float.IsFinite(n.Gdp) ? 0f : MathF.Max(0f, n.PublicDebt) / MathF.Max(0.01f, n.Gdp);

    /// <summary>
    /// 1 for <see cref="Defines.WarLostRecentDays"/> after a peace the country signed on the losing
    /// side, then falling evenly to 0 over <see cref="Defines.WarLostFadeDays"/>. The losing side is
    /// the one the winner (StrategicWar.WinnerId) did not fight on: its leader and its allies alike.
    /// </summary>
    public static float WarLostRecent(Campaign c, Nation n)
    {
        if (c is null || n is null) return 0f;
        var lost = LastWarLostDay(c, n.Id);
        if (lost < 0) return 0f;
        var since = c.ElapsedDays - lost;
        var full = Math.Max(0, c.Defines.WarLostRecentDays);
        if (since <= full) return 1f;
        var fade = Math.Max(1, c.Defines.WarLostFadeDays);
        return M.Clamp01(1f - (since - full) / (float)fade);
    }

    /// <summary>
    /// The day the country last signed a peace as a loser, or -1. Worked out again each time the
    /// wars change: every way a war ends with a winner (PeaceConference, PeaceCore, SubjectCore,
    /// Factions) moves Campaign.WarRevision as it sets StrategicWar.WinnerId, and a war that ends
    /// without one changes nothing here - so the table read after a load is the table kept.
    /// </summary>
    internal static int LastWarLostDay(Campaign c, int nationId)
    {
        if (c.WarLostRevision != c.WarRevision || c.WarLostWarCount != c.Wars.Count)
            RebuildWarLost(c);
        var table = c.WarLostDayById;
        return (uint)nationId < (uint)table.Length ? table[nationId] : -1;
    }

    private static void RebuildWarLost(Campaign c)
    {
        // A country's id is its place in Campaign.Nations, and a country that fought an ended war
        // was in the list when it ended.
        var size = c.Nations.Count;
        var table = c.WarLostDayById;
        if (table.Length < size) table = c.WarLostDayById = new int[Math.Max(size, table.Length * 2)];
        Array.Fill(table, -1);
        var wars = c.Wars;
        for (var w = 0; w < wars.Count; w++)
        {
            var war = wars[w];
            if (!war.Ended || war.WinnerId < 0 || war.EndedDay < 0) continue;
            if (war.IsAttacking(war.WinnerId))
            {
                Lost(table, war.DefenderId, war.EndedDay);
                foreach (var ally in war.DefenderAllies) Lost(table, ally, war.EndedDay);
            }
            else if (war.IsDefending(war.WinnerId))
            {
                Lost(table, war.AttackerId, war.EndedDay);
                foreach (var ally in war.AttackerAllies) Lost(table, ally, war.EndedDay);
            }
        }
        c.WarLostRevision = c.WarRevision;
        c.WarLostWarCount = wars.Count;
    }

    private static void Lost(int[] table, int id, int day)
    {
        if ((uint)id < (uint)table.Length && day > table[id]) table[id] = day;
    }

    /// <summary>
    /// The share of the country's people living in its regions another country holds: regions most
    /// of whose provinces another country's army controls (ScenarioState.HeldById, HeldRegions -
    /// by an advance, or troops that stayed after an armistice), weighted by their people. A
    /// region an enemy has only cut into is not counted until it holds most of it.
    /// </summary>
    public static float OccupiedShare(Campaign c, Nation n)
    {
        if (c is null || n is null) return 0f;
        var regions = c.StatesOf(n);
        double people = 0, held = 0;
        for (var i = 0; i < regions.Length; i++)
        {
            var region = regions[i];
            if (region.Population <= 0) continue;
            people += region.Population;
            if (region.HeldById >= 0 && region.HeldById != n.Id) held += region.Population;
        }
        return OccupiedShareOf(people, held);
    }

    internal static float OccupiedShareOf(double people, double held) =>
        people > 0 ? M.Clamp01((float)(held / people)) : 0f;
}

/// <summary>
/// The popularity of ideologies, with memory (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.1; step 4
/// of the build order). <see cref="PoliticalMood"/> says what a country leans towards today and has
/// no memory; this keeps a share for every ideology that the conditions pull slowly, the country's
/// own figures (drivers in common/ideologies) bend, and public lines of the chronicle push
/// (shocks). The parties (step 5, PartyPolitics.Parties.cs) stand on it: their support follows how
/// close the people are to them and what they want, and they are founded, split, merge and dissolve.
///
/// Same rules for every country, played or not, and every country is reviewed: no level of detail.
/// No random number is drawn from the campaign: the parties' few rolls are Escalation.Roll. Each
/// country is reviewed once a week on its own day, (day + id) % <see cref="Defines.PopularityReviewDays"/>
/// == 0, with no allocation once it has its arrays.
/// </summary>
public static partial class PartyPolitics
{
    /// <summary>A driver of one ideology, its value named by index into <see cref="Plan.Values"/>.</summary>
    private readonly struct DriverRule
    {
        public readonly int Value;
        public readonly bool Below;
        public readonly float Line, Span, Push;

        public DriverRule(int value, bool below, float line, float span, float push)
        {
            Value = value; Below = below; Line = line; Span = span; Push = push;
        }
    }

    /// <summary>One ideology's answer to a kind of chronicle line.</summary>
    internal readonly struct Reaction
    {
        public readonly int Ideology;
        public readonly bool AtTarget;
        public readonly float Amount;
        /// <summary>Its place in the plan's tallies (<see cref="Plan.Landed"/> and the two beside it).</summary>
        public readonly int Slot;

        public Reaction(int ideology, bool atTarget, float amount, int slot)
        {
            Ideology = ideology; AtTarget = atTarget; Amount = amount; Slot = slot;
        }
    }

    /// <summary>The values the review takes from its own walk over the regions rather than walking them again.</summary>
    private enum Fused : byte { None, Unemployment, Urbanisation, OccupiedShare }

    /// <summary>
    /// What the walk over a country's regions for the target also sums, in the order and the
    /// arithmetic of CountryConditions: three of the values the drivers read come out of it bit for
    /// bit (the tests hold them to the trigger's number), so the regions are walked once, not four times.
    /// </summary>
    private struct Totals
    {
        public double People, Employed, Urban, Held;
    }

    /// <summary>
    /// What the catalogue says, laid out for the weekly review and the chronicle: the ideologies in
    /// catalogue order, the distinct values their drivers read, and a table from a kind of chronicle
    /// line to the ideologies that answer it - one lookup per public line. Rebuilt when
    /// <see cref="IdeologyCatalog.Revision"/> moves.
    /// </summary>
    private sealed class Plan
    {
        public int Revision = int.MinValue;
        /// <summary>Unique to this plan (above zero once built): a party's cached places in its tables are good while it matches.</summary>
        public int Stamp = -2;
        public string[] Ids = Array.Empty<string>();
        public float[] Economic = Array.Empty<float>();
        public float[] Authority = Array.Empty<float>();
        public float[] Breadth = Array.Empty<float>();
        public string[] Values = Array.Empty<string>();
        public Func<Campaign, Nation, float>[] Readers = Array.Empty<Func<Campaign, Nation, float>>();
        /// <summary>For each value, whether the review takes it from the sums of its own walk over the regions (see <see cref="Totals"/>) instead of its reader.</summary>
        public Fused[] FusedValues = Array.Empty<Fused>();
        public DriverRule[][] Drivers = Array.Empty<DriverRule[]>();
        public Dictionary<string, Reaction[]> Shocks = new(StringComparer.Ordinal);
        /// <summary>
        /// For each answer (its <see cref="Reaction.Slot"/>): its kind, and how many of its pushes
        /// landed in a country, fell on a movement (which has no popularity, so a side that only ever
        /// names a movement never lands) or on no reviewed country (a line without a target, a
        /// country not filled yet or gone). Diagnostics for the bench and the tests, never read by
        /// the simulation; they start again with the plan.
        /// </summary>
        public string[] SlotKind = Array.Empty<string>();
        public Reaction[] Slots = Array.Empty<Reaction>();
        public long[] Landed = Array.Empty<long>(), OnMovement = Array.Empty<long>(), Unreviewed = Array.Empty<long>();
        public int Count => Ids.Length;

        // ---- the parties (step 5) ----
        /// <summary>The <see cref="GovernmentCatalog.Revision"/> the forms below were read at.</summary>
        public int GovernmentRevision = int.MinValue;
        public Dictionary<string, int> IdeologyIndex = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>L1 distance between two ideologies' positions, as PoliticalMood measures it: [i * Count + j].</summary>
        public float[] Distance = Array.Empty<float>();
        /// <summary>PoliticsCore.IdeologicalDistance between two ideologies: [i * Count + j].</summary>
        public float[] Apart = Array.Empty<float>();
        /// <summary>Where a split of each ideology's party goes (split_toward), or -1 for the voters' second ideology.</summary>
        public int[] SplitToward = Array.Empty<int>();
        public string[] Governments = Array.Empty<string>();
        public Dictionary<string, int> GovernmentIndex = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>How much ideology i wants form g: [i * Governments.Length + g]; below zero means outside its list (PlatformOutsideWeight).</summary>
        public float[] Preference = Array.Empty<float>();
        /// <summary>Each form's appeal_when, its value read like a driver's.</summary>
        public AppealRule[][] GovernmentAppeal = Array.Empty<AppealRule[]>();
        /// <summary>exp(−Distance / τ) for the temperature last asked for (PartyPolitics.NearTable).</summary>
        public NearCache Near;
        /// <summary>How much ideology i wants form g, PlatformOutsideWeight put in, laid out by form: [g * Count + i] (PartyPolitics.WantTable).</summary>
        public WantCache Want;
        /// <summary>Whether a party of ideology i is legal under form g (a multi-party form that admits it): [g * Count + i].</summary>
        public bool[] Legal = Array.Empty<bool>();
        /// <summary>Each form's party system and how many parties it holds.</summary>
        public PartySystemKind[] PartySystems = Array.Empty<PartySystemKind>();
        public int[] MaxParties = Array.Empty<int>();
        public float[] Consent = Array.Empty<float>();
        /// <summary>The distinct values each ideology's drivers read (a value read by two rules of one ideology once).</summary>
        public int[][] DriverValues = Array.Empty<int[]>();
    }

    /// <summary>One <c>appeal_when</c> of a form of government, its value read straight.</summary>
    private readonly struct AppealRule
    {
        public readonly Func<Campaign, Nation, float> Reader;
        public readonly bool Below;
        public readonly float Line, Factor;

        public AppealRule(Func<Campaign, Nation, float> reader, bool below, float line, float factor)
        {
            Reader = reader; Below = below; Line = line; Factor = factor;
        }
    }

    private static readonly object PlanLock = new();
    private static Plan _plan = new();
    private static int _stamps;

    private static Plan CurrentPlan()
    {
        var plan = Volatile.Read(ref _plan);
        if (plan.Revision == IdeologyCatalog.Revision && plan.GovernmentRevision == GovernmentCatalog.Revision) return plan;
        lock (PlanLock)
        {
            plan = _plan;
            var revision = IdeologyCatalog.Revision;
            if (plan.Revision == revision && plan.GovernmentRevision == GovernmentCatalog.Revision) return plan;
            plan = Build(revision);
            Volatile.Write(ref _plan, plan);
            return plan;
        }
    }

    private static Plan Build(int revision)
    {
        var all = IdeologyCatalog.All;
        var plan = new Plan
        {
            Revision = revision,
            Stamp = Interlocked.Increment(ref _stamps),
            Ids = new string[all.Count],
            Economic = new float[all.Count],
            Authority = new float[all.Count],
            Breadth = new float[all.Count],
            Drivers = new DriverRule[all.Count][]
        };
        var values = new List<string>();
        var shocks = new Dictionary<string, List<Reaction>>(StringComparer.Ordinal);
        var slots = new List<Reaction>();
        var slotKinds = new List<string>();
        for (var i = 0; i < all.Count; i++)
        {
            var ideology = all[i];
            plan.Ids[i] = ideology.Id;
            plan.Economic[i] = ideology.Economic;
            plan.Authority[i] = ideology.Authority;
            plan.Breadth[i] = ideology.Breadth > 0f && float.IsFinite(ideology.Breadth) ? ideology.Breadth : 1f;
            var drivers = new DriverRule[ideology.Drivers.Count];
            for (var d = 0; d < drivers.Length; d++)
            {
                var driver = ideology.Drivers[d];
                var key = driver.Value.Trim().ToLowerInvariant();
                var index = values.IndexOf(key);
                if (index < 0) { index = values.Count; values.Add(key); }
                drivers[d] = new DriverRule(index, driver.Below, driver.Line, MathF.Max(1e-6f, driver.Span), driver.Push);
            }
            plan.Drivers[i] = drivers;
            foreach (var shock in ideology.Shocks)
            {
                if (!shocks.TryGetValue(shock.Kind, out var list)) shocks[shock.Kind] = list = new List<Reaction>(2);
                var reaction = new Reaction(i, shock.AtTarget, shock.Amount, slots.Count);
                list.Add(reaction);
                slots.Add(reaction);
                slotKinds.Add(shock.Kind);
            }
        }
        plan.Values = values.ToArray();
        plan.DriverValues = new int[all.Count][];
        for (var i = 0; i < all.Count; i++)
        {
            var distinct = new List<int>(plan.Drivers[i].Length);
            foreach (var rule in plan.Drivers[i])
                if (!distinct.Contains(rule.Value)) distinct.Add(rule.Value);
            plan.DriverValues[i] = distinct.ToArray();
        }
        plan.Readers = new Func<Campaign, Nation, float>[plan.Values.Length];
        plan.FusedValues = new Fused[plan.Values.Length];
        for (var v = 0; v < plan.Values.Length; v++)
        {
            plan.Readers[v] = ReaderOf(plan.Values[v]);
            plan.FusedValues[v] = plan.Values[v] switch
            {
                "unemployment" => Fused.Unemployment,
                "urbanisation" => Fused.Urbanisation,
                "occupied_share" => Fused.OccupiedShare,
                _ => Fused.None
            };
        }
        foreach (var (kind, list) in shocks) plan.Shocks[kind] = list.ToArray();
        plan.Slots = slots.ToArray();
        plan.SlotKind = slotKinds.ToArray();
        plan.Landed = new long[slots.Count];
        plan.OnMovement = new long[slots.Count];
        plan.Unreviewed = new long[slots.Count];
        BuildParties(plan, all);
        return plan;
    }

    /// <summary>What the parties read from both catalogues, laid out once per revision of either.</summary>
    private static void BuildParties(Plan plan, IReadOnlyList<IdeologyDefinition> all)
    {
        var count = all.Count;
        plan.GovernmentRevision = GovernmentCatalog.Revision;
        plan.Distance = new float[count * count];
        plan.Apart = new float[count * count];
        plan.SplitToward = new int[count];
        for (var i = 0; i < count; i++)
        {
            plan.IdeologyIndex[all[i].Id] = i;
            for (var j = 0; j < count; j++)
            {
                var economic = all[i].Economic - all[j].Economic;
                var authority = all[i].Authority - all[j].Authority;
                plan.Distance[i * count + j] = MathF.Abs(economic) + MathF.Abs(authority);
                // PoliticsCore.IdeologicalDistance, from the two positions.
                plan.Apart[i * count + j] = Math.Clamp(MathF.Sqrt(economic * economic + authority * authority) / 2.8284f, 0f, 1f);
            }
        }
        for (var i = 0; i < count; i++)
            plan.SplitToward[i] = !string.IsNullOrWhiteSpace(all[i].SplitToward) && plan.IdeologyIndex.TryGetValue(all[i].SplitToward.Trim(), out var toward) && toward != i
                ? toward : -1;
        var forms = GovernmentCatalog.All;
        plan.Governments = new string[forms.Count];
        plan.Preference = new float[count * forms.Count];
        plan.GovernmentAppeal = new AppealRule[forms.Count][];
        plan.Legal = new bool[forms.Count * count];
        plan.PartySystems = new PartySystemKind[forms.Count];
        plan.MaxParties = new int[forms.Count];
        plan.Consent = new float[forms.Count];
        for (var g = 0; g < forms.Count; g++)
        {
            var form = forms[g];
            plan.Governments[g] = form.Id;
            plan.GovernmentIndex[form.Id] = g;
            plan.PartySystems[g] = form.PartySystem;
            plan.MaxParties[g] = form.MaxParties;
            plan.Consent[g] = form.Consent;
            for (var i = 0; i < count; i++)
                plan.Legal[g * count + i] = form.PartySystem == PartySystemKind.Multi && form.AllowsIdeology(all[i].Id);
            var rules = new AppealRule[form.AppealWhen.Count];
            for (var r = 0; r < rules.Length; r++)
            {
                var appeal = form.AppealWhen[r];
                rules[r] = new AppealRule(ReaderOf(appeal.Value.Trim().ToLowerInvariant()), appeal.Below, appeal.Line, appeal.Factor);
            }
            plan.GovernmentAppeal[g] = rules;
            for (var i = 0; i < count; i++)
                plan.Preference[i * forms.Count + g] = all[i].PreferenceFor(form.Id, -1f);
        }
    }

    /// <summary>
    /// How a driver's value is read: the value ScriptedValues.TryRead gives under the same name, with
    /// the plain fields and the five conditions read straight (no string switch per country and
    /// value); any other name - a prefix, a mod's - goes through TryRead itself. The tests hold the
    /// two to the same number for every country.
    /// </summary>
    internal static Func<Campaign, Nation, float> ReaderOf(string key) => key switch
    {
        "inflation" => static (_, n) => n.Inflation,
        "stability" => static (_, n) => n.Stability,
        "standard_of_living" => static (_, n) => n.StandardOfLiving,
        "literacy" => static (_, n) => n.Literacy,
        "war_support" => static (_, n) => n.WarSupport,
        "public_debt" => static (_, n) => n.PublicDebt,
        "credit_confidence" => static (_, n) => n.CreditConfidence,
        "tax_rate" => static (_, n) => n.TaxRate,
        "brain_drain" => static (_, n) => n.BrainDrainRate,
        "unemployment" => static (c, n) => CountryConditions.Unemployment(c, n),
        "urbanisation" => static (c, n) => CountryConditions.Urbanisation(c, n),
        "debt_ratio" => static (_, n) => CountryConditions.DebtRatio(n),
        "war_lost_recent" => static (c, n) => CountryConditions.WarLostRecent(c, n),
        "occupied_share" => static (c, n) => CountryConditions.OccupiedShare(c, n),
        _ => (c, n) => ScriptedValues.TryRead(c, n, key, out var read) ? read : 0f
    };

    /// <summary>The kinds of chronicle line some ideology answers, for the tests and the bench.</summary>
    public static IReadOnlyCollection<string> ShockKinds => CurrentPlan().Shocks.Keys;

    /// <summary>The distinct values the drivers of the catalogue read.</summary>
    public static IReadOnlyList<string> DriverValues => CurrentPlan().Values;

    /// <summary>How many pushes from the chronicle have landed in a country since the process began. Diagnostics only.</summary>
    public static long ShocksApplied;

    /// <summary>One answer of an ideology to a kind of chronicle line, and where its pushes went.</summary>
    public readonly record struct ShockTally(string Kind, string Ideology, bool AtTarget, float Amount, long Landed, long OnMovement, long Unreviewed)
    {
        public string Key => AtTarget ? Kind + "@target" : Kind;
    }

    /// <summary>
    /// Every answer of the catalogue with its pushes since the plan was built or the last
    /// <see cref="ResetShockTallies"/>: landed, fallen on a movement, fallen on no reviewed country.
    /// An answer whose pushes all fall on a movement can never move anything. Diagnostics only.
    /// </summary>
    public static List<ShockTally> ShockTallies()
    {
        var plan = CurrentPlan();
        var list = new List<ShockTally>(plan.Slots.Length);
        for (var s = 0; s < plan.Slots.Length; s++)
        {
            var reaction = plan.Slots[s];
            list.Add(new ShockTally(plan.SlotKind[s], plan.Ids[reaction.Ideology], reaction.AtTarget, reaction.Amount,
                plan.Landed[s], plan.OnMovement[s], plan.Unreviewed[s]));
        }
        return list;
    }

    public static void ResetShockTallies()
    {
        var plan = CurrentPlan();
        Array.Clear(plan.Landed);
        Array.Clear(plan.OnMovement);
        Array.Clear(plan.Unreviewed);
    }

    // ---- scratch: one set per thread, grown when the catalogue grows, never per review ----------
    [ThreadStatic] private static double[] _target;
    [ThreadStatic] private static float[] _appeal;
    [ThreadStatic] private static float[] _falloff;
    [ThreadStatic] private static float[] _values;

    private static void Scratch(int count, int values)
    {
        if (_target is null || _target.Length < count) _target = new double[Math.Max(16, count)];
        if (_appeal is null || _appeal.Length < count) _appeal = new float[Math.Max(16, count)];
        if (_falloff is null || _falloff.Length < count) _falloff = new float[Math.Max(16, count)];
        if (_values is null || _values.Length < values) _values = new float[Math.Max(16, values)];
    }

    private static bool Enabled(Campaign c) =>
        MechanicFeatures.SystemEnabled(c, nameof(PartyPolitics)) && MechanicFeatures.OnUnlessOff(c, "parties");

    // ---- the pass ----------------------------------------------------------------------------

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>
    /// The daily pass (SimulationPass.Parties, right after PoliticalMood): the countries whose day it
    /// is, (day + id) % <see cref="Defines.PopularityReviewDays"/> == 0, are reviewed; one that has
    /// never been (a save from before the parties, a new campaign, a country founded or come back) is
    /// filled by that first review from what it thinks today (I.7). A country's id is its place in
    /// Campaign.Nations, so today's countries are every seventh from the first whose day it is: the
    /// pass touches only them, not the whole world, which on a day of the full game is what keeps it
    /// inside its budget. Yields every sixteen countries and when the frame is overdue.
    /// </summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !Enabled(c)) yield break;
        var plan = CurrentPlan();
        if (plan.Count == 0) yield break;
        Align(c, plan);
        var interval = Math.Clamp(c.Defines.PopularityReviewDays, 1, 28);
        var day = c.ElapsedDays;
        var nations = c.Nations;
        var done = 0;
        for (var id = (interval - day % interval) % interval; id < nations.Count; id += interval)
        {
            var nation = nations[id];
            if (nation is null || nation.Id != id || nation.Population <= 0 || nation.Movement is not null || c.IsRetired(nation)) continue;
            if (HistoricalPolitics.HasLimits(c)) RepairHistoricalParties(c, nation);
            var state = nation.Parties;
            // Arrays of another length than the catalogue (a save edited by hand, a mod's leftovers
            // Align could not place) are filled again rather than read past their end.
            if (state is not { Initialized: true } || state.Popularity?.Length != plan.Count || state.Shock?.Length != plan.Count)
                Initialize(c, nation, plan);
            else if (state.LastReviewDay != day)
                Review(c, nation, state, plan);
            else continue;
            PoliticalCareers.Review(c, nation);
            if (++done % 16 == 0 || Campaign.StageOverdue()) yield return 0;
        }
    }

    /// <summary>
    /// A country's first review: its popularity is what <see cref="PoliticalMood.Shares"/> says it
    /// leans towards today (the old instantaneous shares, so nothing jumps), raised to the floor.
    /// No push is carried over, and nothing is drawn: the result depends on the save alone.
    /// </summary>
    private static void Initialize(Campaign c, Nation nation, Plan plan)
    {
        var state = nation.Parties ??= new PartySystemState();
        if (state.Popularity is null || state.Popularity.Length != plan.Count) state.Popularity = new float[plan.Count];
        if (state.Shock is null || state.Shock.Length != plan.Count) state.Shock = new float[plan.Count];
        else Array.Clear(state.Shock);
        if (!PoliticalMood.SharesInto(c, nation, state.Popularity))
            Array.Fill(state.Popularity, 1f / plan.Count);
        ApplyAvailableFloor(c, nation, state, plan);
        state.Initialized = true;
        state.LastReviewDay = c.ElapsedDays;
        // The parties are seeded from the same shares (I.7), with nothing drawn; a country filled
        // again with its parties standing (a mod changed the catalogue) keeps them.
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        ReviewParties(c, nation, state, plan, 0f, reasons: false);
    }

    /// <summary>One weekly review (I.3.1): the target from the regions, bent by the drivers, approached; the pushes added and spent.</summary>
    private static void Review(Campaign c, Nation nation, PartySystemState state, Plan plan)
    {
        var count = plan.Count;
        var valueCount = plan.Values.Length;
        Scratch(count, valueCount);
        PartyScratch(count, valueCount, plan.Governments.Length);
        var target = _target;
        var popularity = state.Popularity;
        var shock = state.Shock;
        if (!TargetInto(c, nation, plan, target, _appeal, out var totals))
            for (var i = 0; i < count; i++) target[i] = popularity[i];

        // What the conditions alone call for, and each value's part of each ideology's drivers: the
        // parties' reasons (step 5) split this review's change by them. Kept beside the arithmetic of
        // step 4, which is unchanged to the bit.
        var undriven = _undriven;
        var drive = _drive;
        Array.Clear(drive, 0, valueCount * count);
        double unbent = 0;
        for (var i = 0; i < count; i++) { undriven[i] = (float)target[i]; unbent += target[i]; }

        // Drivers: each distinct value read once, then D_i = Σ push · clamp((v − line) / span, 0, 1).
        var values = _values;
        ReadValues(c, nation, plan, totals, values);
        double sum = 0;
        for (var i = 0; i < count; i++)
        {
            var drivers = plan.Drivers[i];
            var push = 0f;
            for (var d = 0; d < drivers.Length; d++)
            {
                var rule = drivers[d];
                var x = rule.Below ? rule.Line - values[rule.Value] : values[rule.Value] - rule.Line;
                var part = rule.Push * M.Clamp01(x / rule.Span);
                push += part;
                drive[rule.Value * count + i] += part;
            }
            var bent = target[i] * MathF.Max(0f, 1f + push);
            target[i] = bent;
            sum += bent;
        }
        if (!(sum > 0)) for (var i = 0; i < count; i++) { target[i] = popularity[i]; sum += popularity[i]; }
        if (!(unbent > 0)) { unbent = 0; for (var i = 0; i < count; i++) { undriven[i] = (float)target[i]; unbent += target[i]; } }
        for (var i = 0; i < count; i++) undriven[i] = unbent > 0 ? (float)(undriven[i] / unbent) : 0f;
        for (var v = 0; v < valueCount; v++)
        {
            var mean = 0f;
            for (var i = 0; i < count; i++) mean += undriven[i] * drive[v * count + i];
            _driveMean[v] = mean;
        }

        var days = Math.Max(1, c.ElapsedDays - Math.Max(0, state.LastReviewDay));
        var rate = (float)Math.Min(1.0, days / Math.Max(1.0, c.Defines.PopularityResponseDays));
        var keep = M.Clamp01(c.Defines.ShockKeep);
        // The outside push F_i (I.3.1, 4; step 11): foreign sway's pull on the ideologies, capped at
        // ForeignPullWeeklyCap each way. Without one the arithmetic is step 4's to the bit.
        var foreign = ForeignPull(c, nation, plan, count);
        for (var i = 0; i < count; i++)
        {
            var aim = (float)(target[i] / sum);
            _dCond[i] = (undriven[i] - popularity[i]) * rate;
            _dDrv[i] = (aim - undriven[i]) * rate;
            _dShock[i] = shock[i];
            popularity[i] += (aim - popularity[i]) * rate + shock[i];
            if (foreign) popularity[i] += _dForeign[i];
            shock[i] *= keep;
        }
        ApplyAvailableFloor(c, nation, state, plan);
        state.LastReviewDay = c.ElapsedDays;
        ReviewParties(c, nation, state, plan, rate, reasons: true);
    }

    /// <summary>
    /// The outside push of the week (I.3.1, 4; step 11): foreign sway's pull on each ideology
    /// (ForeignSway.IdeologyPull), capped at ForeignPullWeeklyCap each way, into <see cref="_dForeign"/>.
    /// False, with it cleared, when nothing pulls here.
    /// </summary>
    private static bool ForeignPull(Campaign c, Nation nation, Plan plan, int count)
    {
        if (!ForeignSway.IdeologyPull(c, nation, plan.Ids, plan.Economic, plan.Authority, count, _dForeign)) return false;
        var cap = MathF.Max(0f, c.Defines.ForeignPullWeeklyCap);
        for (var i = 0; i < count; i++) _dForeign[i] = Math.Clamp(_dForeign[i], -cap, cap);
        return true;
    }

    private static void ReadValues(Campaign c, Nation nation, Plan plan, in Totals totals, float[] values)
    {
        for (var v = 0; v < plan.Readers.Length; v++)
        {
            var read = plan.FusedValues[v] switch
            {
                Fused.Unemployment => CountryConditions.UnemploymentOf(totals.People, totals.Employed),
                Fused.Urbanisation => CountryConditions.UrbanisationOf(nation, totals.People, totals.Urban),
                Fused.OccupiedShare => CountryConditions.OccupiedShareOf(totals.People, totals.Held),
                _ => plan.Readers[v](c, nation)
            };
            values[v] = float.IsFinite(read) ? read : 0f;
        }
    }

    /// <summary>
    /// The values the drivers read, as the weekly review reads them (three from its walk over the
    /// regions), by name. For the tests; allocates its answer.
    /// </summary>
    internal static Dictionary<string, float> ReviewValuesOf(Campaign c, Nation nation)
    {
        var plan = CurrentPlan();
        Scratch(plan.Count, plan.Values.Length);
        TargetInto(c, nation, plan, _target, _appeal, out var totals);
        ReadValues(c, nation, plan, totals, _values);
        var read = new Dictionary<string, float>(StringComparer.Ordinal);
        for (var v = 0; v < plan.Values.Length; v++) read[plan.Values[v]] = _values[v];
        return read;
    }

    /// <summary>
    /// What the country's conditions call for: each region's people lean by the distance from their
    /// position (with the laws they live under, PoliticalMood.RegionPositionWithLaws) to each
    /// ideology's, over the temperature times the ideology's breadth, and the regions are summed by
    /// their people (I.3.1, step 1). A split country stays split. False when nobody lives anywhere.
    /// </summary>
    private static bool TargetInto(Campaign c, Nation nation, Plan plan, double[] target, float[] appeal, out Totals totals)
    {
        totals = default;
        var count = plan.Count;
        Array.Clear(target, 0, count);
        var atWar = false;
        var wars = Warfare.LiveWars(c);
        for (var w = 0; w < wars.Count; w++)
        {
            var war = wars[w];
            if (!war.Ended && war.Involves(nation.Id)) { atWar = true; break; }
        }
        var governing = PoliticalMood.GoverningOf(nation);
        var temperature = MathF.Max(.05f, c.Defines.PoliticalMoodTemperature);
        var falloff = _falloff;
        for (var i = 0; i < count; i++)
            falloff[i] = HistoricalPolitics.Allows(c, nation, plan.Ids[i]) ? 1f / (temperature * plan.Breadth[i]) : -1;
        double people = 0;
        var regions = c.StatesOf(nation);
        for (var r = 0; r < regions.Length; r++)
        {
            var region = regions[r];
            if (region.Population <= 0) continue;
            totals.People += region.Population;
            totals.Employed += region.Population * (double)M.Clamp01(region.EmploymentTarget);
            totals.Urban += region.Population * (double)M.Clamp01(region.Urbanization);
            if (region.HeldById >= 0 && region.HeldById != nation.Id) totals.Held += region.Population;
            var (economic, authority) = PoliticalMood.RegionPositionWithLaws(c, region, governing, atWar);
            var total = Appeals(plan, economic, authority, falloff, appeal);
            if (!(total > 0f)) continue;
            double weight = region.Population;
            people += weight;
            for (var i = 0; i < count; i++) target[i] += weight * (appeal[i] / total);
        }
        if (people > 0)
        {
            for (var i = 0; i < count; i++) target[i] /= people;
            return true;
        }
        // No region with people yet: the country's own figures, as PoliticalMood.PopularPosition does.
        var (nationalEconomic, nationalAuthority) = PoliticalMood.PopularPosition(c, nation);
        var national = Appeals(plan, nationalEconomic, nationalAuthority, falloff, appeal);
        if (!(national > 0f)) return false;
        for (var i = 0; i < count; i++) target[i] = appeal[i] / national;
        return true;
    }

    private static float Appeals(Plan plan, float economic, float authority, float[] falloff, float[] appeal)
    {
        var total = 0f;
        for (var i = 0; i < plan.Count; i++)
        {
            if (falloff[i] < 0) { appeal[i] = 0; continue; }
            var distance = MathF.Abs(economic - plan.Economic[i]) + MathF.Abs(authority - plan.Authority[i]);
            var value = StableMath.Exp(-distance * falloff[i]);
            appeal[i] = value;
            total += value;
        }
        return total;
    }

    // Keep saved catalogue slots stable. A minimum share belongs only to a
    // position that can exist here, including when a shock or foreign pull fired.
    private static void ApplyAvailableFloor(Campaign c, Nation n, PartySystemState state, Plan plan, bool loading = false)
    {
        var popularity = state.Popularity;
        if (!HistoricalPolitics.HasLimits(c))
        {
            ApplyFloor(popularity, c.Defines.PopularityFloor);
            return;
        }
        if (popularity is null || popularity.Length != plan.Count) return;
        Span<int> slots = plan.Count <= 256 ? stackalloc int[plan.Count] : new int[plan.Count];
        int count = 0;
        bool changed = false;
        for (int i = 0; i < plan.Count; i++)
        {
            if (HistoricalPolitics.Allows(c, n, plan.Ids[i])) { slots[count++] = i; continue; }
            changed |= popularity[i] != 0;
            popularity[i] = 0;
            if (state.Shock is { } shock && i < shock.Length) shock[i] = 0;
            if (state.DemandMonths is { } demand && i < demand.Length) demand[i] = 0;
        }
        if (loading && !changed) return; // A valid save preserves every float bit.
        Span<float> legal = count <= 256 ? stackalloc float[count] : new float[count];
        for (int i = 0; i < count; i++) legal[i] = popularity[slots[i]];
        ApplyFloor(legal, c.Defines.PopularityFloor);
        for (int i = 0; i < count; i++) popularity[slots[i]] = legal[i];
    }

    /// <summary>
    /// Every share at least <paramref name="floor"/> and the sum exactly one: what is above the floor is
    /// scaled, so a share at the floor stays there and the others keep their proportions.
    /// </summary>
    internal static void ApplyFloor(Span<float> shares, float floor)
    {
        var count = shares.Length;
        if (count == 0) return;
        floor = float.IsFinite(floor) ? Math.Clamp(floor, 0f, 1f / count) : 0f;
        double excess = 0;
        for (var i = 0; i < count; i++)
        {
            var share = float.IsFinite(shares[i]) ? MathF.Max(shares[i], floor) : floor;
            shares[i] = share;
            excess += share - floor;
        }
        var free = 1.0 - count * (double)floor;
        if (!(excess > 0))
        {
            for (var i = 0; i < count; i++) shares[i] = 1f / count;
            return;
        }
        var scale = free / excess;
        for (var i = 0; i < count; i++) shares[i] = (float)(floor + (shares[i] - floor) * scale);
    }

    // ---- the chronicle -------------------------------------------------------------------------

    /// <summary>
    /// A public line of the chronicle (WorldChronicle.Record): one lookup of its kind in the table
    /// built from the ideologies' <c>shocks</c>; a kind nobody answers stops there. Each answer adds
    /// its amount to the push of the country the line is about (the actor), or of its target for
    /// <c>@target</c>. Spent by that country's next reviews.
    /// </summary>
    public static void Witness(Campaign c, string kind, Nation actor, Nation target)
    {
        if (c is null || kind is null) return;
        var plan = CurrentPlan();
        if (!plan.Shocks.TryGetValue(kind, out var reactions)) return;
        if (!Enabled(c)) return;
        if (c.PartyOrderRevision != plan.Revision) Align(c, plan);
        for (var r = 0; r < reactions.Length; r++)
        {
            var reaction = reactions[r];
            var who = reaction.AtTarget ? target : actor;
            if (!HistoricalPolitics.Allows(c, who, plan.Ids[reaction.Ideology])) continue;
            if (who?.Parties is not { Initialized: true, Shock: { } shock } || (uint)reaction.Ideology >= (uint)shock.Length)
            {
                if (who?.Movement is not null) plan.OnMovement[reaction.Slot]++;
                else plan.Unreviewed[reaction.Slot]++;
                continue;
            }
            shock[reaction.Ideology] += reaction.Amount;
            plan.Landed[reaction.Slot]++;
            ShocksApplied++;
        }
    }

    // ---- the order of the arrays ----------------------------------------------------------------

    /// <summary>
    /// After a save is read: the order its arrays were written in, put in the order of the catalogue
    /// by id (<see cref="Align"/>). A save from before the parties has no order and no arrays.
    /// </summary>
    public static void AfterLoad(Campaign c, string[] savedOrder)
    {
        if (c is null) return;
        c.PartyIdeologyOrder = savedOrder is { Length: > 0 } ? (string[])savedOrder.Clone() : null;
        c.PartyOrderRevision = int.MinValue;
        // A world no review has reached yet (a save from before the parties, one written before the
        // first day) is read back as it was written, with no order: the first pass writes it, and
        // until then the loaded world is the saved one, fingerprint and all.
        if (c.PartyIdeologyOrder is not null || AnyState(c)) Align(c, CurrentPlan());
        if (!HistoricalPolitics.HasLimits(c)) return;
        var plan = CurrentPlan();
        foreach (var n in c.Nations)
        {
            if (HistoricalPolitics.Active(c)) SuspendEarlyInstitutions(c, n);
            // Correct a legacy baseline only if both fields still described the
            // opening regime before repair. Keep any genuine later change.
            bool atOpening = !string.IsNullOrEmpty(n.StartGovernment) &&
                n.StartGovernment == n.Government && n.StartIdeology == n.Ideology;
            RepairHistoricalParties(c, n);
            if (atOpening)
            {
                n.StartGovernment = n.Government;
                n.StartIdeology = n.Ideology;
            }
            if (n.Parties is { Initialized: true } state) ApplyAvailableFloor(c, n, state, plan, loading: true);
        }
    }

    private static void SuspendEarlyInstitutions(Campaign c, Nation n)
    {
        // Preserve the record of an old ballot, but a pending handover must not
        // depose a successor centuries later. The next eligible term starts fresh.
        if (!c.FeatureEraOpen("elections"))
        {
            n.NextElectionDay = -1;
            if (n.Elections is { } e)
            {
                e.Government = "";
                e.TransferOnDay = e.DisputedUntilDay = -1;
                e.Winner = e.WinnerPartyId = e.WinnerTrait = "";
                e.WinnerBirthYear = e.IncumbentTerms = 0;
            }
            if (n.Parties is { } state)
                state.SnapElectionDay = state.CoalitionDeadlineDay = -1;
        }
        if (!c.FeatureEraOpen("parliament") && n.Parliament is { } chamber)
        {
            chamber.MilitaryBudgetCutActive = chamber.PeaceMandateActive = false;
            chamber.LastReviewDay = chamber.PeaceMandateDay = -1;
            NationalModifiers.Invalidate(n);
        }
    }

    internal static void ResumeHistoricalParties(Campaign c)
    {
        if (c.PartyIdeologyOrder is null || !c.FeatureEraOpen("parties")) return;
        foreach (var n in c.Nations)
            if (n.Parties is { Dormant: true }) RepairHistoricalParties(c, n);
    }

    private static bool AnyState(Campaign c)
    {
        foreach (var nation in c.Nations)
            if (nation.Parties is not null) return true;
        return false;
    }

    private static void Align(Campaign c, Plan plan)
    {
        if (c.PartyOrderRevision == plan.Revision && c.PartyIdeologyOrder is not null) return;
        var old = c.PartyIdeologyOrder;
        if (old is null)
        {
            // No order on record: arrays of the catalogue's length were written in its order (a
            // scenario exported from a running campaign); anything else is filled again.
            foreach (var nation in c.Nations)
                if (nation.Parties is { } state && (state.Popularity?.Length ?? -1) != plan.Count)
                    state.Initialized = false;
        }
        else if (!SameOrder(old, plan.Ids))
            Reorder(c, old, plan);
        c.PartyIdeologyOrder = (string[])plan.Ids.Clone();
        c.PartyOrderRevision = plan.Revision;
    }

    private static bool SameOrder(string[] a, string[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>
    /// The arrays rewritten in the catalogue's order, by id: a share whose ideology is gone is
    /// shared out among the rest in proportion (the arrays are scaled back to one), an ideology the
    /// order did not have starts at the floor, and the pushes follow their ideology or are dropped.
    /// </summary>
    private static void Reorder(Campaign c, string[] old, Plan plan)
    {
        var from = new int[plan.Count];
        for (var j = 0; j < plan.Count; j++)
        {
            from[j] = -1;
            for (var i = 0; i < old.Length; i++)
                if (string.Equals(old[i], plan.Ids[j], StringComparison.OrdinalIgnoreCase)) { from[j] = i; break; }
        }
        var floor = c.Defines.PopularityFloor;
        // The same ideologies in another order: every value moves as it is, bit for bit.
        var permutation = old.Length == plan.Count && Array.IndexOf(from, -1) < 0;
        foreach (var nation in c.Nations)
        {
            if (nation.Parties is not { } state) continue;
            if (state.Popularity is null || state.Popularity.Length != old.Length)
            {
                state.Initialized = false;
                continue;
            }
            var popularity = new float[plan.Count];
            var shock = new float[plan.Count];
            var demand = new byte[plan.Count];
            for (var j = 0; j < plan.Count; j++)
            {
                var i = from[j];
                popularity[j] = i >= 0 ? state.Popularity[i] : floor;
                shock[j] = i >= 0 && state.Shock is { } pushes && i < pushes.Length ? pushes[i] : 0f;
                demand[j] = i >= 0 && state.DemandMonths is { } months && i < months.Length ? months[i] : (byte)0;
            }
            state.DemandMonths = demand;
            if (!permutation)
            {
                // The ideologies the save knew share what the new ones at the floor leave.
                double known = 0;
                var fresh = 0;
                for (var j = 0; j < popularity.Length; j++)
                    if (from[j] >= 0) known += popularity[j];
                    else fresh++;
                var room = Math.Max(0.0, 1.0 - fresh * (double)floor);
                if (known > 0)
                    for (var j = 0; j < popularity.Length; j++)
                        if (from[j] >= 0) popularity[j] = (float)(popularity[j] * room / known);
                ApplyFloor(popularity, floor);
            }
            state.Popularity = popularity;
            state.Shock = shock;
        }
    }

    // ---- reading it ---------------------------------------------------------------------------

    /// <summary>
    /// The country's popularity of ideologies, largest first, for a window: the kept shares by id,
    /// or what it leans towards today (<see cref="PoliticalMood.Shares"/>) before its first review.
    /// Reads only; safe on a paused world.
    /// </summary>
    public static List<(IdeologyDefinition Ideology, float Share)> PopularityOf(Campaign c, Nation nation, out bool kept)
    {
        var list = new List<(IdeologyDefinition Ideology, float Share)>(IdeologyCatalog.All.Count);
        kept = false;
        if (c is null || nation is null) return list;
        if (HistoricalPolitics.Active(c))
        {
            if (nation.Movement is not null) return MovementIdeologies(c, nation);
            if (nation.Landless || nation.Population <= 0) return list;
        }
        if (nation.Parties is { Dormant: false, Initialized: true, Popularity: { } popularity } && c.PartyIdeologyOrder is { } order &&
            order.Length == popularity.Length)
        {
            kept = true;
            for (var i = 0; i < order.Length; i++)
                if (IdeologyCatalog.Knows(order[i]) && HistoricalPolitics.Allows(c, nation, order[i]))
                    list.Add((IdeologyCatalog.Of(order[i]), popularity[i]));
        }
        else
            foreach (var share in PoliticalMood.Shares(c, nation))
                list.Add((IdeologyCatalog.Of(share.Ideology), share.Share));
        list.Sort(static (a, b) =>
        {
            var byShare = b.Share.CompareTo(a.Share);
            return byShare != 0 ? byShare : string.CompareOrdinal(a.Ideology.Id, b.Ideology.Id);
        });
        return list;
    }

    /// <summary>The kept share of one ideology, or -1 when the country has not been reviewed or the ideology is unknown.</summary>
    public static float PopularityOf(Campaign c, Nation nation, string ideology)
    {
        if (!HistoricalPolitics.Allows(c, nation, ideology)) return 0f;
        if (c?.PartyIdeologyOrder is not { } order || nation?.Parties is not { Dormant: false, Initialized: true, Popularity: { } popularity } ||
            order.Length != popularity.Length) return -1f;
        for (var i = 0; i < order.Length; i++)
            if (string.Equals(order[i], ideology, StringComparison.OrdinalIgnoreCase)) return popularity[i];
        return -1f;
    }

    /// <summary>
    /// The governing mandate as the parties keep it (I.3.1, <c>MandateFromPopularity</c>): the kept share
    /// of the ideology, or -1 with the switch off, the pass switched off (the kept shares no longer
    /// move) or before the country's first review - PoliticalMood.Mandate then reads today's share.
    /// </summary>
    public static float KeptMandate(Campaign c, Nation nation, string ideology) =>
        c is not null && c.Defines.MandateFromPopularity && Enabled(c) ? PopularityOf(c, nation, ideology) : -1f;

    /// <summary>
    /// What the review would aim at today, in the catalogue's order: the regions' target bent by the
    /// drivers (or not, for <paramref name="drivers"/> false) and scaled to one. For the tests and
    /// the bench; allocates its answer.
    /// </summary>
    public static float[] AimOf(Campaign c, Nation nation, bool drivers = true)
    {
        var plan = CurrentPlan();
        var aim = new float[plan.Count];
        if (c is null || nation is null || plan.Count == 0) return aim;
        Scratch(plan.Count, plan.Values.Length);
        if (!TargetInto(c, nation, plan, _target, _appeal, out _)) return aim;
        double sum = 0;
        for (var i = 0; i < plan.Count; i++)
        {
            var push = 0f;
            if (drivers)
                foreach (var rule in plan.Drivers[i])
                {
                    var value = ScriptedValues.TryRead(c, nation, plan.Values[rule.Value], out var read) && float.IsFinite(read) ? read : 0f;
                    var x = rule.Below ? rule.Line - value : value - rule.Line;
                    push += rule.Push * M.Clamp01(x / rule.Span);
                }
            _target[i] *= MathF.Max(0f, 1f + push);
            sum += _target[i];
        }
        for (var i = 0; i < plan.Count; i++) aim[i] = sum > 0 ? (float)(_target[i] / sum) : 0f;
        return aim;
    }
}
