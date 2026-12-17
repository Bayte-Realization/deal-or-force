using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // ---- the parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.2-I.3.3; step 5) ------------

    /// <summary>The most parties a country holds, legal or not; a form's <c>max_parties</c> may ask for fewer.</summary>
    public int PartyMaximum { get; set; } = 6;

    /// <summary>How much an ideology's voters want a form outside its <c>prefers_governments</c>.</summary>
    public float PlatformOutsideWeight { get; set; } = 0.15f;

    /// <summary>The power γ on how much the people want a party's platform in its attraction.</summary>
    public float PlatformWeight { get; set; } = 0.5f;

    /// <summary>What each year in power takes off the ruling party's attraction...</summary>
    public float PartyFatigue { get; set; } = 0.04f;

    /// <summary>...up to this share.</summary>
    public float PartyFatigueCap { get; set; } = 0.3f;

    /// <summary>The ruling party's attraction: (base + approval · this) · (1 − fatigue).</summary>
    public float IncumbencyBase { get; set; } = 2.0f;
    public float IncumbencyApproval { get; set; } = 0.8f;

    /// <summary>How far, in the distance of the popularity's mixture, the people who vote for nobody stand from every party.</summary>
    public float UnrepresentedDistance { get; set; } = 0.55f;

    /// <summary>
    /// τ of a party's people: a party draws on each ideology's people by exp(−distance / τ). Narrower
    /// than the popularity's PoliticalMoodTemperature (0.5), at which six parties split the people
    /// almost evenly whatever the popularity said (measured, step 5 review: 5.4 effective parties of 6).
    /// </summary>
    public float PartyTemperature { get; set; } = 0.25f;

    /// <summary>
    /// A seeded party's cohesion is CohesionRest less this times the share of its attraction that
    /// other ideologies' people give: a party of mixed people starts nearer a split, and the parties of
    /// a world seeded on one day do not all reach SplitCohesion in the same month.
    /// </summary>
    public float SeedCohesionSpread { get; set; } = 0.6f;

    /// <summary>What a party's wave keeps of itself each review: 0 slides smoothly, nearer 1 overshoots and comes back.</summary>
    public float PartyMomentumKeep { get; set; } = 0.6f;

    /// <summary>The attraction of a party underground and of a banned one, against a legal one's 1.</summary>
    public float UndergroundAppeal { get; set; } = 0.05f;
    public float BannedAppeal { get; set; } = 0.02f;

    /// <summary>Days between two months of the parties' lives: a multiple of PopularityReviewDays, so the month falls on a review.</summary>
    public int PartyLifeDays { get; set; } = 28;

    /// <summary>A party is founded when an ideology's people stand this far above what its parties gather...</summary>
    public float FoundingGap { get; set; } = 0.08f;

    /// <summary>...for this many months in a row...</summary>
    public int FoundingMonths { get; set; } = 2;

    /// <summary>...and a roll comes under this.</summary>
    public float FoundingChance { get; set; } = 0.5f;

    /// <summary>A party splits when its cohesion is under this, its support above SplitSupport, and a roll comes under SplitChance.</summary>
    public float SplitCohesion { get; set; } = 0.3f;
    public float SplitSupport { get; set; } = 0.10f;
    public float SplitChance { get; set; } = 0.35f;

    /// <summary>The share of support and organisation that leaves in a split: (1 − cohesion) · this.</summary>
    public float SplitShare { get; set; } = 0.4f;

    /// <summary>The cohesion the old party keeps after a split.</summary>
    public float SplitCohesionAfter { get; set; } = 0.6f;

    /// <summary>
    /// A split in a country that holds all the parties it may: the weakest party out of power, if it
    /// is under this support, folds into its nearest (a dissolution) and the splinter takes its place;
    /// with no party that small the split waits.
    /// </summary>
    public float SplitRoomSupport { get; set; } = 0.08f;

    /// <summary>Two legal parties out of power merge when they want one form, stand closer than this (IdeologicalDistance) and are both under MergeSupport.</summary>
    public float MergeDistance { get; set; } = 0.25f;
    /// <summary>The design's 0.05 never found two such parties in one country in three measured years; 0.08 is the measured value.</summary>
    public float MergeSupport { get; set; } = 0.08f;

    /// <summary>What the larger party keeps of the smaller one's organisation.</summary>
    public float MergeOrganisationKeep { get; set; } = 0.7f;

    /// <summary>A party out of power dissolves after DissolveMonths months in a row under this support.</summary>
    public float DissolveSupport { get; set; } = 0.01f;
    public int DissolveMonths { get; set; } = 12;

    /// <summary>The first review of a country seeds the ruling party and up to this many more...</summary>
    public int SeedParties { get; set; } = 5;

    /// <summary>...from the ideologies with at least this share, largest first.</summary>
    public float SeedPartyShare { get; set; } = 0.07f;

    /// <summary>The organisation the ruling party starts with; the others start at 0.3.</summary>
    public float SeedRulingOrganisation { get; set; } = 0.6f;

    /// <summary>
    /// The power on (0.5 + organisation) in a party's attraction: 1 is the design's factor; above 1 an
    /// organised party gathers more of the people near it than a loose one of the same size, and
    /// organisation follows support, so the large parties hold their place.
    /// </summary>
    public float OrganisationWeight { get; set; } = 2f;

    /// <summary>Org ← Org + rate · (√S + power bonus − Org) each review; banned and underground parties lose more; never under the floor.</summary>
    public float OrganisationRate { get; set; } = 0.05f;
    public float OrganisationRulingBonus { get; set; } = 0.2f;
    public float OrganisationBanned { get; set; } = 0.04f;
    public float OrganisationUnderground { get; set; } = 0.01f;
    public float OrganisationFloor { get; set; } = 0.05f;

    /// <summary>Coh ← Coh + pull · (rest − Coh) each review.</summary>
    public float CohesionRest { get; set; } = 0.7f;
    public float CohesionPull { get; set; } = 0.02f;

    /// <summary>
    /// A party loses this cohesion each review while voters of another ideology give at least
    /// SplitVotersShare of its attraction. The design's 0.4 left every party whole and none split in
    /// three measured years; 0.2 is the measured value with PartyTemperature 0.25 (common/defines/80_parties.json).
    /// </summary>
    public float CohesionSplitVoters { get; set; } = 0.01f;
    public float SplitVotersShare { get; set; } = 0.2f;

    /// <summary>The ruling party gains this each review while it holds more than half the parties' support.</summary>
    public float CohesionMajority { get; set; } = 0.01f;

    /// <summary>What a party loses when it falls from power.</summary>
    public float CohesionLeaveGovernment { get; set; } = 0.1f;

    /// <summary>
    /// Whether PoliticalMood.Mandate reads the kept popularity of the governing ideology (I.3.1)
    /// instead of today's instantaneous share; the radicalisation threshold 2 / N is unchanged.
    /// SimBench --soak before and after measures what the switch does.
    /// </summary>
    public bool MandateFromPopularity { get; set; } = true;

    /// <summary>
    /// Whether templates of real parties (<c>"real": true</c> in common/parties) may name parties.
    /// Off by default: names come from the shared patterns. The campaign option
    /// <c>real_party_names</c>, which SettingsApply writes; not read from common/defines.
    /// </summary>
    public bool RealPartyNames { get; set; }
}

/// <summary>
/// The parties of a country (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.2 and I.3.3; step 5 of
/// the build order): no more than six, each an ideology and the form of government it wants. Their
/// support follows how close the people's ideologies stand to them, how much the people want their
/// platform, their organisation and cohesion, their legal standing and, for the ruling party, its
/// approval and years in power - in waves. Once a month (every <see cref="Defines.PartyLifeDays"/>,
/// on a weekly review) parties are founded where an ideology has nobody to vote for, split when they
/// lose cohesion, merge when two small ones want the same thing, and dissolve when nobody follows them.
///
/// Elections read them from step 6 (PartyPolitics.Elections.cs): a multi-party country's vote goes to
/// its parties, the seats put a government together and the course follows; any other writer of the
/// regime moves the ruling party through <see cref="OnRegimeChanged"/>. Same rules for every country,
/// played or not; the rolls are Escalation.Roll; strings are made only when a party is founded.
/// </summary>
public static partial class PartyPolitics
{
    // Escalation.Roll salts of this step. 0x5A01 and 0x5A02 are the weekly review of GovernanceEvents
    // (step 2, its own stream 0x60E); 0x5A10 is kept for the election noise of step 6.
    internal const int FoundingSalt = 0x5A21, SplitSalt = 0x5A22, NameSalt = 0x5A23;

    /// <summary>What happens to parties, counted since the process began. Diagnostics for the bench and the tests; never read by the simulation.</summary>
    public enum PartyEvent
    {
        Seeded, Founded, Split, Merged, Dissolved, RulingChanged,
        // Step 6: elections from parties. An election held from the parties' votes; one the ruling
        // party lost (the largest party is another); a government put together (by an election, a
        // hand-over or a broken coalition mended); one with partners; one without a majority; the
        // course changed by a government; a partner that left; a snap election called.
        Election, ElectionLost, Government, Coalition, Minority, CourseChanged, PartnerLeft, SnapElection
    }

    public static readonly long[] Events = new long[Enum.GetValues<PartyEvent>().Length];

    /// <summary>The chronicle kinds of a party's life, public lines with the party's name as subject.</summary>
    public const string FoundedKind = "party_founded", SplitKind = "party_split", MergedKind = "party_merged", DissolvedKind = "party_dissolved";

    // ---- scratch, per thread, grown with the catalogue ------------------------------------------
    [ThreadStatic] private static float[] _undriven, _drive, _driveMean, _effect, _dCond, _dDrv, _dShock, _want, _lnWant, _wantPow;
    [ThreadStatic] private static bool[] _wantReady;
    [ThreadStatic] private static double[] _attract;
    [ThreadStatic] private static float[] _proximity, _other, _lnPlatform, _lnOrg, _lnCoh, _lnStatus, _lnInc, _star;
    [ThreadStatic] private static int[] _otherIdeology;
    // Step 11, the seam with foreign sway: the week's capped outside push by ideology, and each party's
    // backing b, its attraction's factor m and ln m.
    [ThreadStatic] private static float[] _dForeign, _backing, _foreignM, _lnForeign;
    [ThreadStatic] private static bool _backed;

    private static void PartyScratch(int count, int values, int forms)
    {
        if (_undriven is null || _undriven.Length < count)
        {
            var size = Math.Max(16, count);
            _undriven = new float[size]; _dCond = new float[size]; _dDrv = new float[size]; _dShock = new float[size];
            _dForeign = new float[size];
        }
        if (_drive is null || _drive.Length < values * count) _drive = new float[Math.Max(64, values * count)];
        if (_driveMean is null || _driveMean.Length < values) _driveMean = new float[Math.Max(16, values)];
        if (_effect is null || _effect.Length < values) _effect = new float[Math.Max(16, values)];
        if (_want is null || _want.Length < forms)
        {
            var size = Math.Max(16, forms);
            _want = new float[size]; _lnWant = new float[size]; _wantPow = new float[size]; _wantReady = new bool[size];
        }
        if (_attract is null)
        {
            const int most = 16;
            _attract = new double[most]; _proximity = new float[most]; _other = new float[most]; _otherIdeology = new int[most];
            _lnPlatform = new float[most]; _lnOrg = new float[most]; _lnCoh = new float[most]; _lnStatus = new float[most];
            _lnInc = new float[most]; _star = new float[most];
            _backing = new float[most]; _foreignM = new float[most]; _lnForeign = new float[most];
        }
    }

    /// <summary>How near two ideologies stand for the people, exp(−distance / τ), at one temperature.</summary>
    private sealed class NearCache
    {
        public readonly float Temperature;
        public readonly float[] Values;

        public NearCache(float temperature, float[] values) { Temperature = temperature; Values = values; }
    }

    /// <summary>
    /// exp(−Distance / τ) between every two ideologies, [i * Count + j]: worked out once per plan and
    /// temperature instead of a dozen exponentials per party per review (the same floats, so nothing
    /// moves). Published whole, so a reader never pairs one temperature with another's table.
    /// </summary>
    private static float[] NearTable(Plan plan, float temperature)
    {
        var cache = System.Threading.Volatile.Read(ref plan.Near);
        if (cache is not null && cache.Temperature == temperature && cache.Values.Length == plan.Distance.Length) return cache.Values;
        var values = new float[plan.Distance.Length];
        for (var k = 0; k < values.Length; k++) values[k] = MathF.Exp(-plan.Distance[k] / temperature);
        System.Threading.Volatile.Write(ref plan.Near, new NearCache(temperature, values));
        return values;
    }

    /// <summary>How much each ideology wants each form, PlatformOutsideWeight put in for a form outside its list, by form: [g * Count + i].</summary>
    private sealed class WantCache
    {
        public readonly float Outside;
        public readonly float[] Values;

        public WantCache(float outside, float[] values) { Outside = outside; Values = values; }
    }

    private static float[] WantTable(Plan plan, float outside)
    {
        var cache = System.Threading.Volatile.Read(ref plan.Want);
        if (cache is not null && cache.Outside == outside && cache.Values.Length == plan.Preference.Length) return cache.Values;
        var forms = plan.Governments.Length;
        var count = plan.Count;
        var values = new float[forms * count];
        for (var g = 0; g < forms; g++)
            for (var i = 0; i < count; i++)
            {
                var pref = plan.Preference[i * forms + g];
                values[g * count + i] = pref < 0f ? outside : pref;
            }
        System.Threading.Volatile.Write(ref plan.Want, new WantCache(outside, values));
        return values;
    }

    /// <summary>The temperature of a party's people (Defines.PartyTemperature), never below 0.05.</summary>
    private static float PartyTemperatureOf(Defines d) => MathF.Max(.05f, d.PartyTemperature);

    /// <summary>The country's form as an index of the plan, -1 for a form the catalogue does not know.</summary>
    private static int FormAt(Plan plan, Nation nation) =>
        plan.GovernmentIndex.TryGetValue(nation.Government ?? "", out var g) ? g : -1;

    /// <summary>The party's ideology as an index of the plan, -1 for one the catalogue no longer has; cached on the party.</summary>
    private static int IdeologyAt(Plan plan, Party party)
    {
        if (party.IndexStamp != plan.Stamp) Index(plan, party);
        return party.IdeologyAt;
    }

    /// <summary>The party's platform as an index of the plan's forms, -1 for an unknown form; cached on the party.</summary>
    private static int PlatformAt(Plan plan, Party party)
    {
        if (party.IndexStamp != plan.Stamp) Index(plan, party);
        return party.PlatformAt;
    }

    private static void Index(Plan plan, Party party)
    {
        party.IdeologyAt = plan.IdeologyIndex.TryGetValue(party.Ideology ?? "", out var i) ? i : -1;
        party.PlatformAt = plan.GovernmentIndex.TryGetValue(party.Platform ?? "", out var g) ? g : -1;
        party.IndexStamp = plan.Stamp;
    }

    private static int Cap(Campaign c, Nation nation, Plan plan, int form) =>
        Math.Clamp(Math.Min(c.Defines.PartyMaximum, form >= 0 ? plan.MaxParties[form] : PoliticsCore.GovernmentOf(nation).MaxParties), 1, 16);

    /// <summary>Whether a party of this ideology is legal under the form: a multi-party form that admits it.</summary>
    private static bool LegalUnder(Plan plan, Nation nation, int form, Party party)
    {
        var i = IdeologyAt(plan, party);
        if (form >= 0 && i >= 0) return plan.Legal[form * plan.Count + i];
        var definition = PoliticsCore.GovernmentOf(nation);
        return definition.PartySystem == PartySystemKind.Multi && definition.AllowsIdeology(party.Ideology);
    }

    // ---- the weekly review of the parties (I.3.2) ------------------------------------------------

    /// <summary>
    /// The parties' half of a weekly review, after the popularity has moved: the forms the people
    /// want, each party's attraction and target, the wave, organisation and cohesion, the opposition's
    /// pressure, the two reasons of each party; and once a month their lives. A country with no
    /// parties (its first review, or a save from step 4) is seeded instead.
    /// </summary>
    private static void ReviewParties(Campaign c, Nation nation, PartySystemState state, Plan plan, float rate, bool reasons)
    {
        state.Parties ??= new List<Party>(6);
        if (state.DemandMonths is null || state.DemandMonths.Length != plan.Count) state.DemandMonths = new byte[plan.Count];
        if (state.Parties.Count == 0)
        {
            Seed(c, nation, state, plan);
            return;
        }
        var form = FormAt(plan, nation);
        Settle(c, nation, state, plan, form);
        // What the people want of the forms is read once a review: the attraction, the month's
        // splits and foundings all take it from here.
        Wants(c, nation, state, plan, _want);
        Backing(c, nation, state);
        Attract(c, nation, state, plan, out _);
        var parties = state.Parties;
        var d = c.Defines;
        var keep = M.Clamp01(d.PartyMomentumKeep);
        double total = 0;
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            var star = _star[p];
            if (reasons) Reasons(c, nation, party, plan, p, rate, star);
            Remember(c, party, p);
            party.Momentum = keep * party.Momentum + (1f - keep) * (star - party.Support);
            party.Support = MathF.Max(0f, party.Support + party.Momentum);
            total += party.Support;
        }
        if (total > 1.0)
            for (var p = 0; p < parties.Count; p++) parties[p].Support = (float)(parties[p].Support / total);
        // The part of each party made from abroad, within its cap (II.4); 0 where nobody backs it.
        for (var p = 0; p < parties.Count; p++)
            parties[p].ForeignSupport = _backed ? ForeignSway.ForeignShare(d, parties[p].Support, _foreignM[p]) : 0f;
        Tally(c, nation, state, plan, form);
        Grow(c, nation, state, plan);
        if (c.ElapsedDays - state.LastLifeDay >= Math.Max(1, d.PartyLifeDays))
        {
            Life(c, nation, state, plan, form);
            Tally(c, nation, state, plan, form);
        }
        // The government's seats between elections (step 6): seats for a country that has none yet,
        // and a majority lost to a split or a partner that left mended, or a snap election called.
        Maintain(c, nation, state, plan, form);
    }

    /// <summary>Σ S and the share of nobody; the regime's support and the pressure against it (I.3.2, 8).</summary>
    private static void Tally(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var parties = state.Parties;
        double total = 0, support = 0, pressure = 0;
        var consent = form >= 0 ? plan.Consent[form] : PoliticsCore.GovernmentOf(nation).Consent;
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            total += party.Support;
            if (form >= 0 ? PlatformAt(plan, party) == form : string.Equals(party.Platform, nation.Government, StringComparison.OrdinalIgnoreCase))
                support += party.Support;
            else pressure += party.Support * party.Organisation * (1f - (party.Status == PartyStatus.Legal ? consent : 0f));
        }
        state.Unrepresented = (float)Math.Max(0.0, 1.0 - total);
        state.RegimeSupport = (float)support;
        state.RegimePressure = (float)pressure;
    }

    /// <summary>
    /// How much the people want each form of government (I.3.2, 1): Σ_i P_i · pref_i(g), times the
    /// form's <c>appeal_when</c> factors that hold, scaled to one. Into <paramref name="want"/>.
    /// </summary>
    private static void Wants(Campaign c, Nation nation, PartySystemState state, Plan plan, float[] want)
    {
        var forms = plan.Governments.Length;
        var count = plan.Count;
        var table = WantTable(plan, MathF.Max(0f, c.Defines.PlatformOutsideWeight));
        var popularity = state.Popularity;
        Array.Clear(_wantReady, 0, forms);
        var total = 0f;
        for (var g = 0; g < forms; g++)
        {
            var sum = 0f;
            var row = g * count;
            for (var i = 0; i < count; i++) sum += popularity[i] * table[row + i];
            var factor = 1f;
            var rules = plan.GovernmentAppeal[g];
            for (var r = 0; r < rules.Length; r++)
            {
                var rule = rules[r];
                var value = rule.Reader(c, nation);
                if (!float.IsFinite(value)) continue;
                if (rule.Below ? value < rule.Line : value > rule.Line) factor *= MathF.Max(0f, rule.Factor);
            }
            want[g] = sum * factor;
            total += want[g];
        }
        for (var g = 0; g < forms; g++) want[g] = total > 0f ? want[g] / total : 1f / Math.Max(1, forms);
    }

    /// <summary>γ · ln G_g and G_g^γ of this review's wants, worked out the first time a party of the form asks.</summary>
    private static float PlatformLog(int g, float gamma)
    {
        if (!_wantReady[g])
        {
            var log = gamma * MathF.Log(MathF.Max(_want[g], 1e-4f));
            _lnWant[g] = log;
            _wantPow[g] = MathF.Exp(log);
            _wantReady[g] = true;
        }
        return _lnWant[g];
    }

    /// <summary>
    /// Each party's attraction and target share (I.3.2, 2-3) into the scratch arrays: closeness of the
    /// people's ideologies, the platform's appeal, organisation, cohesion, standing, power; and the
    /// share of nobody, A_0 = Σ P · exp(−UnrepresentedDistance / τ). Writes each party's logarithmic
    /// factors for the reasons and its voters' strongest other ideology for cohesion and splits.
    /// </summary>
    private static void Attract(Campaign c, Nation nation, PartySystemState state, Plan plan, out float unrepresented)
    {
        var d = c.Defines;
        var count = plan.Count;
        var parties = state.Parties;
        var popularity = state.Popularity;
        var temperature = PartyTemperatureOf(d);
        var nobody = MathF.Exp(-MathF.Max(0f, d.UnrepresentedDistance) / temperature);
        var gamma = MathF.Max(0f, d.PlatformWeight);
        var delta = MathF.Max(0f, d.OrganisationWeight);
        var near = NearTable(plan, temperature);
        var approval = -1f;
        // Where the parties fight the elections the power of the party in power tires by ElectedFatigue's
        // curve (step 6 review); elsewhere by PartyFatigue's.
        var elected = ElectsParties(c, nation);
        float lnUnderground = float.NaN, lnBanned = float.NaN;
        // A coalition partner shares PartnerIncumbencyShare of the ruling party's power over its
        // attraction (I.3.2, 2); worked out once, from the ruling party, the first time a partner asks.
        var partnerIncumbency = float.NaN;
        double sum = nobody;
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            float proximity;
            var other = 0f;
            var otherIdeology = -1;
            var j = IdeologyAt(plan, party);
            if (j >= 0)
            {
                proximity = 0f;
                for (var i = 0; i < count; i++)
                {
                    var part = popularity[i] * near[i * count + j];
                    proximity += part;
                    if (i != j && part > other) { other = part; otherIdeology = i; }
                }
            }
            else proximity = nobody;
            // The factors multiply; their logarithms are kept for the reasons (one each, and the
            // platform's and the standing's once a review, not once a party).
            var g = PlatformAt(plan, party);
            float platform, lnPlatform;
            if (g >= 0) { lnPlatform = PlatformLog(g, gamma); platform = _wantPow[g]; }
            else { lnPlatform = gamma * MathF.Log(1e-4f); platform = MathF.Exp(lnPlatform); }
            var lnOrg = delta * MathF.Log(0.5f + M.Clamp01(party.Organisation));
            var organisation = delta == 1f ? 0.5f + M.Clamp01(party.Organisation) : MathF.Exp(lnOrg);
            var cohesion = 0.75f + 0.25f * M.Clamp01(party.Cohesion);
            float status = 1f, lnStatus = 0f;
            if (party.Status == PartyStatus.Underground)
            {
                status = MathF.Max(1e-4f, d.UndergroundAppeal);
                if (float.IsNaN(lnUnderground)) lnUnderground = MathF.Log(status);
                lnStatus = lnUnderground;
            }
            else if (party.Status == PartyStatus.Banned)
            {
                status = MathF.Max(1e-4f, d.BannedAppeal);
                if (float.IsNaN(lnBanned)) lnBanned = MathF.Log(status);
                lnStatus = lnBanned;
            }
            float incumbency = 1f, lnInc = 0f;
            if (party.Role == PartyRole.Ruling)
            {
                if (approval < 0f) approval = M.Clamp01(ElectoralPolitics.Approval(c, nation));
                incumbency = RulingIncumbency(c, party, approval, elected);
                lnInc = MathF.Log(incumbency);
            }
            else if (party.Role == PartyRole.Partner)
            {
                if (float.IsNaN(partnerIncumbency))
                {
                    var ruling = RulingOf(nation);
                    if (approval < 0f) approval = M.Clamp01(ElectoralPolitics.Approval(c, nation));
                    var share = MathF.Max(0f, d.PartnerIncumbencyShare);
                    partnerIncumbency = ruling is null ? 1f : MathF.Max(1e-4f, 1f + share * (RulingIncumbency(c, ruling, approval, elected) - 1f));
                }
                incumbency = partnerIncumbency;
                lnInc = MathF.Log(incumbency);
            }
            var attraction = proximity * platform * organisation * cohesion * status * incumbency;
            // Foreign backing (I.3.2, 2; step 11): × (1 + BackingAppeal · b), held to the cap of II.4.
            if (_backed && _foreignM[p] > 1f) attraction *= _foreignM[p];
            _attract[p] = float.IsFinite(attraction) ? attraction : 0f;
            _proximity[p] = proximity;
            _other[p] = other;
            _otherIdeology[p] = otherIdeology;
            _lnPlatform[p] = lnPlatform; _lnOrg[p] = lnOrg; _lnCoh[p] = MathF.Log(cohesion); _lnStatus[p] = lnStatus; _lnInc[p] = lnInc;
            sum += _attract[p];
        }
        for (var p = 0; p < parties.Count; p++) _star[p] = sum > 0 ? (float)(_attract[p] / sum) : 0f;
        unrepresented = sum > 0 ? (float)(nobody / sum) : 1f;
    }

    /// <summary>
    /// Each party's foreign backing b (ForeignSway.PartyBacking, II.4) and its attraction's factor
    /// m = 1 + BackingAppeal · b held to the cap of II.4 at the party's support now (step 11), into
    /// the scratch. <see cref="_backed"/> is false when no power backs a party here, and then nothing
    /// of the review reads them: its arithmetic is the one before the seam.
    /// </summary>
    private static void Backing(Campaign c, Nation nation, PartySystemState state)
    {
        _backed = ForeignSway.AnyBacking(c, nation);
        if (!_backed) return;
        var parties = state.Parties;
        var d = c.Defines;
        for (var p = 0; p < parties.Count && p < _backing.Length; p++)
        {
            var b = ForeignSway.PartyBacking(c, nation, parties[p], out _);
            var m = ForeignSway.BackingFactor(d, b, parties[p].Support);
            _backing[p] = b;
            _foreignM[p] = m;
            _lnForeign[p] = m > 1f ? MathF.Log(m) : 0f;
        }
    }

    /// <summary>
    /// The ruling party's power over its attraction: (base + approval · weight) · (1 − fatigue of its
    /// years in power); the fatigue by ElectedFatigue's curve where the parties fight the elections.
    /// </summary>
    private static float RulingIncumbency(Campaign c, Party party, float approval, bool elected)
    {
        var d = c.Defines;
        var years = Math.Max(0, c.ElapsedDays - Math.Max(0, party.RulingSinceDay)) / 365f;
        var fatigue = elected
            ? MathF.Min(MathF.Max(0f, d.ElectedFatigueCap), MathF.Max(0f, d.ElectedFatigue) * MathF.Pow(years, MathF.Max(1f, d.ElectedFatiguePower)))
            : MathF.Min(MathF.Max(0f, d.PartyFatigueCap), MathF.Max(0f, d.PartyFatigue) * years);
        return MathF.Max(1e-4f, (d.IncumbencyBase + d.IncumbencyApproval * approval) * (1f - fatigue));
    }

    /// <summary>The factors of this review's attraction, kept for the next review's reasons.</summary>
    private static void Remember(Campaign c, Party party, int p)
    {
        party.LastPlatform = _lnPlatform[p];
        party.LastOrganisation = _lnOrg[p];
        party.LastCohesion = _lnCoh[p];
        party.LastStatus = _lnStatus[p];
        party.LastIncumbency = _lnInc[p];
        party.LastForeign = _backed ? _lnForeign[p] : 0f;
        party.AppealDay = c.ElapsedDays;
    }

    /// <summary>
    /// The two largest reasons the party's attraction moved since its last review (I.3.2, 5), as
    /// shares of the people: the change of each factor's logarithm, the popularity's own change split
    /// into the conditions, the drivers (named by the value that pulled hardest) and the chronicle's
    /// pushes, each weighted by how close the moving ideology stands to the party.
    /// </summary>
    private static void Reasons(Campaign c, Nation nation, Party party, Plan plan, int p, float rate, float star)
    {
        party.CauseKind1 = party.CauseKind2 = PartyCause.None;
        party.CauseValue1 = party.CauseValue2 = 0f;
        party.CauseDriver1 = party.CauseDriver2 = "";
        if (party.AppealDay < 0) return;
        var count = plan.Count;
        var temperature = PartyTemperatureOf(c.Defines);
        float conditions = 0f, drivers = 0f, shock = 0f, outside = 0f;
        var proximity = _proximity[p];
        var j = IdeologyAt(plan, party);
        var known = j >= 0;
        var table = NearTable(plan, temperature);
        if (known && proximity > 0f)
        {
            for (var i = 0; i < count; i++)
            {
                var near = table[i * count + j];
                conditions += _dCond[i] * near;
                drivers += _dDrv[i] * near;
                shock += _dShock[i] * near;
                outside += _dForeign[i] * near;
            }
            conditions /= proximity; drivers /= proximity; shock /= proximity; outside /= proximity;
        }
        Span<float> value = stackalloc float[9];
        value[(int)PartyCause.Conditions - 1] = conditions;
        value[(int)PartyCause.Drivers - 1] = drivers;
        value[(int)PartyCause.Shock - 1] = shock;
        // Foreign: the outside push on its people and the change of its backing's factor (step 11).
        value[(int)PartyCause.Foreign - 1] = outside + ((_backed ? _lnForeign[p] : 0f) - party.LastForeign);
        value[(int)PartyCause.Incumbency - 1] = _lnInc[p] - party.LastIncumbency;
        value[(int)PartyCause.Status - 1] = _lnStatus[p] - party.LastStatus;
        value[(int)PartyCause.Organisation - 1] = _lnOrg[p] - party.LastOrganisation;
        value[(int)PartyCause.Cohesion - 1] = _lnCoh[p] - party.LastCohesion;
        value[(int)PartyCause.Platform - 1] = _lnPlatform[p] - party.LastPlatform;
        int first = -1, second = -1;
        for (var k = 0; k < value.Length; k++)
        {
            var size = MathF.Abs(value[k]);
            if (!(size > 1e-6f)) continue;
            if (first < 0 || size > MathF.Abs(value[first])) { second = first; first = k; }
            else if (second < 0 || size > MathF.Abs(value[second])) second = k;
        }
        // A change of ln A moves the target share by about S*(1 − S*) times itself.
        var scale = star * (1f - star);
        if (first >= 0)
        {
            party.CauseKind1 = (PartyCause)(first + 1);
            party.CauseValue1 = value[first] * scale;
            if (party.CauseKind1 == PartyCause.Drivers) party.CauseDriver1 = StrongestDriver(plan, j, known, drivers, table);
        }
        if (second >= 0)
        {
            party.CauseKind2 = (PartyCause)(second + 1);
            party.CauseValue2 = value[second] * scale;
            if (party.CauseKind2 == PartyCause.Drivers) party.CauseDriver2 = StrongestDriver(plan, j, known, drivers, table);
        }
    }

    /// <summary>
    /// The value whose drivers moved the party's people most this review, to first order: value v
    /// pulls ideology i's aim by Tn_i · (D_vi − Σ_k Tn_k D_vk), weighted by closeness to the party.
    /// Walks only the drivers the ideologies have (a few each), not every value for every ideology.
    /// A string of the plan; nothing is allocated.
    /// </summary>
    private static string StrongestDriver(Plan plan, int j, bool known, float sign, float[] near)
    {
        var values = plan.Values.Length;
        if (!known || values == 0) return "";
        var count = plan.Count;
        var effect = _effect;
        Array.Clear(effect, 0, values);
        var weight = 0f;
        for (var i = 0; i < count; i++)
        {
            var w = near[i * count + j] * _undriven[i];
            weight += w;
            // D_vi already sums every rule of i on v: each distinct value once.
            var read = plan.DriverValues[i];
            for (var r = 0; r < read.Length; r++)
            {
                var v = read[r];
                effect[v] += w * _drive[v * count + i];
            }
        }
        var best = -1;
        var bestSize = 0f;
        for (var v = 0; v < values; v++)
        {
            var e = effect[v] - _driveMean[v] * weight;
            // The value that pulled the same way the drivers did in all.
            var size = MathF.Sign(e) == MathF.Sign(sign) ? MathF.Abs(e) : 0f;
            if (size > bestSize) { bestSize = size; best = v; }
        }
        return best >= 0 ? plan.Values[best] : "";
    }

    /// <summary>Organisation and cohesion move after the support (I.3.2, 6-7).</summary>
    private static void Grow(Campaign c, Nation nation, PartySystemState state, Plan plan)
    {
        var d = c.Defines;
        var parties = state.Parties;
        double legal = 0;
        for (var p = 0; p < parties.Count; p++)
            if (parties[p].Status == PartyStatus.Legal) legal += parties[p].Support;
        var floor = M.Clamp01(d.OrganisationFloor);
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            var ruling = party.Role == PartyRole.Ruling;
            var org = party.Organisation;
            var backing = _backed && _backing[p] > 0f ? MathF.Max(0f, d.OrganisationBacking) * _backing[p] : 0f;
            if (backing > 0f)
                org += d.OrganisationRate * (MathF.Sqrt(MathF.Max(0f, party.Support)) + backing + (ruling ? d.OrganisationRulingBonus : 0f) - org);
            else
                org += d.OrganisationRate * (MathF.Sqrt(MathF.Max(0f, party.Support)) + (ruling ? d.OrganisationRulingBonus : 0f) - org);
            if (party.Status == PartyStatus.Banned) org -= d.OrganisationBanned;
            else if (party.Status == PartyStatus.Underground) org -= d.OrganisationUnderground;
            party.Organisation = Math.Clamp(org, floor, 1f);

            var coh = party.Cohesion + d.CohesionPull * (d.CohesionRest - party.Cohesion);
            if (_proximity[p] > 0f && _other[p] >= d.SplitVotersShare * _proximity[p]) coh -= d.CohesionSplitVoters;
            if (ruling && legal > 0 && party.Support > 0.5 * legal) coh += d.CohesionMajority;
            party.Cohesion = M.Clamp01(coh);
        }
    }

    // ---- standing: who rules, who is legal ---------------------------------------------------------

    /// <summary>
    /// Whatever wrote the regime, the parties agree with it at every review: exactly one ruling party,
    /// of the country's ideology (a loader, a mod or a save edited by hand may have written the fields
    /// without SetRegime); each party's standing as the form allows; no more parties than it holds;
    /// parties of an ideology the catalogue lost dissolve.
    /// </summary>
    private static void Settle(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var parties = state.Parties;
        Party ruling = null;
        var rulers = 0;
        for (var p = 0; p < parties.Count; p++)
            if (parties[p].Role == PartyRole.Ruling) { rulers++; ruling ??= parties[p]; }
        // The course is the ideology of a party in government (I.3.4): the ruling party's, or with a
        // coalition (step 6) a partner's that stands nearer the coalition's seats.
        if (rulers != 1 || ruling is null || !GovernmentHolds(state, nation.Ideology) ||
            !string.Equals(state.GoverningIdeology, nation.Ideology, StringComparison.Ordinal))
            EnsureRuling(c, nation, state, plan, null, form);
        else
            Office(nation, ruling); // a second head of government may have been named since (Rulers.HasDualExecutive)
        for (var p = parties.Count - 1; p >= 0; p--)
            if (parties[p].Role != PartyRole.Ruling && IdeologyAt(plan, parties[p]) < 0)
                Dissolve(c, nation, state, plan, parties[p], record: true);
        Standing(c, nation, state, plan, form);
        Trim(c, nation, state, plan, form);
        if (!Competes(plan, nation, form)) Unseat(state);
    }

    /// <summary>Whether a party of the ruling party or a coalition partner holds this ideology.</summary>
    private static bool GovernmentHolds(PartySystemState state, string ideology)
    {
        foreach (var party in state.Parties)
            if (party.Role is PartyRole.Ruling or PartyRole.Partner && string.Equals(party.Ideology, ideology, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>
    /// The party the executive comes from (I.2, I.7): the head of government is of the ruling party,
    /// and so is the head of state where one person holds both offices; a head of state beside a
    /// government (a monarch, a president above the parties) is of none.
    /// </summary>
    private static void Office(Nation nation, Party ruling)
    {
        nation.HeadOfGovernmentPartyId = ruling?.Id ?? "";
        nation.HeadOfStatePartyId = ruling is not null && !Rulers.HasDualExecutive(nation) ? ruling.Id : "";
    }

    /// <summary>Each party's standing under the form: legal if it rules or the form admits its ideology; banned stays banned.</summary>
    private static void Standing(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        foreach (var party in state.Parties)
        {
            if (party.Role == PartyRole.Ruling) { party.Status = PartyStatus.Legal; continue; }
            if (party.Status != PartyStatus.Banned)
                party.Status = LegalUnder(plan, nation, form, party) ? PartyStatus.Legal : PartyStatus.Underground;
            // A partner the form no longer admits is out of the government (step 6).
            if (party.Role == PartyRole.Partner && party.Status != PartyStatus.Legal) LeaveGovernment(c, party);
        }
    }

    /// <summary>A partner out of the government: in opposition, its condition dropped, its cohesion paying for the exit.</summary>
    private static void LeaveGovernment(Campaign c, Party party)
    {
        party.Role = PartyRole.Opposition;
        party.PromiseId = "";
        party.Cohesion = M.Clamp01(party.Cohesion - c.Defines.CohesionLeaveGovernment);
    }

    /// <summary>No more parties than the form holds: the weakest out of power dissolve.</summary>
    private static void Trim(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var cap = Cap(c, nation, plan, form);
        while (state.Parties.Count > cap)
        {
            // The opposition first; a cap lower than the government itself cuts its weakest partner
            // too (step 6), and the government then mends its majority or seeks one (Maintain).
            var weakest = Weakest(state, exclude: null);
            if (weakest is null)
                foreach (var party in state.Parties)
                    if (party.Role == PartyRole.Partner && (weakest is null || party.Support < weakest.Support)) weakest = party;
            if (weakest is null) break;
            Dissolve(c, nation, state, plan, weakest, record: true);
        }
    }

    private static Party Weakest(PartySystemState state, Party exclude)
    {
        Party weakest = null;
        // Only a party in opposition: the government's partners are not made room with (step 6).
        foreach (var party in state.Parties)
            if (party.Role == PartyRole.Opposition && party != exclude && (weakest is null || party.Support < weakest.Support)) weakest = party;
        return weakest;
    }

    /// <summary>
    /// The regime was written (PoliticsCore.SetRegime): the ruling party follows the country's
    /// ideology - the party named, a party of that ideology wanting today's form, any party of it,
    /// or one founded for it - and the form's rules decide who else is legal. Called for every
    /// writer; a country with no parties yet is left to its first review.
    /// </summary>
    public static void OnRegimeChanged(Campaign c, Nation nation, RegimeCause cause, string partyId = null)
    {
        if (c is null || nation?.Parties is not { Initialized: true } state || state.Parties is not { Count: > 0 }) return;
        if (!Enabled(c)) return;
        var plan = CurrentPlan();
        var form = FormAt(plan, nation);
        // A government an election or a coalition put together (step 6) has its roles already, and
        // its course is the ideology of one of its parties: nothing to find.
        if (cause is RegimeCause.Election or RegimeCause.Coalition && RulingOf(nation) is { } formed &&
            GovernmentHolds(state, nation.Ideology ?? ""))
        {
            state.GoverningIdeology = nation.Ideology ?? "";
            Office(nation, formed);
        }
        else EnsureRuling(c, nation, state, plan, partyId, form);
        Standing(c, nation, state, plan, form);
        Trim(c, nation, state, plan, form);
        if (!Competes(plan, nation, form)) Unseat(state);
        Tally(c, nation, state, plan, form);
    }

    private static void EnsureRuling(Campaign c, Nation nation, PartySystemState state, Plan plan, string partyId, int form)
    {
        var parties = state.Parties;
        var ideology = nation.Ideology ?? "";
        Party current = null;
        foreach (var party in parties)
            if (party.Role == PartyRole.Ruling) { current = party; break; }
        Party next = null;
        if (!string.IsNullOrEmpty(partyId))
            foreach (var party in parties)
                if (party.Id == partyId && string.Equals(party.Ideology, ideology, StringComparison.Ordinal)) { next = party; break; }
        if (next is null && current is not null && string.Equals(current.Ideology, ideology, StringComparison.Ordinal)) next = current;
        if (next is null)
        {
            // A party of the ideology that wants today's form, then any of it, the strongest first.
            foreach (var party in parties)
                if (party.Status != PartyStatus.Banned && string.Equals(party.Ideology, ideology, StringComparison.Ordinal) &&
                    string.Equals(party.Platform, nation.Government, StringComparison.OrdinalIgnoreCase) &&
                    (next is null || party.Support > next.Support)) next = party;
            if (next is null)
                foreach (var party in parties)
                    if (party.Status != PartyStatus.Banned && string.Equals(party.Ideology, ideology, StringComparison.Ordinal) &&
                        (next is null || party.Support > next.Support)) next = party;
        }
        if (next is null)
        {
            // Found the regime's own party, making room by dissolving the weakest out of power.
            if (parties.Count >= Cap(c, nation, plan, form) && Weakest(state, current) is { } room)
                Dissolve(c, nation, state, plan, room, record: true);
            next = Found(c, nation, state, plan, ideology, nation.Government ?? "", record: true);
            next.Organisation = Math.Max(next.Organisation, 0.5f * c.Defines.SeedRulingOrganisation);
        }
        // Any other party marked ruling (a hand-edited save) steps down with the one that fell.
        foreach (var party in parties)
        {
            if (party == next || party.Role != PartyRole.Ruling) continue;
            party.Role = PartyRole.Opposition;
            party.RulingSinceDay = -1;
            party.Cohesion = M.Clamp01(party.Cohesion - c.Defines.CohesionLeaveGovernment);
        }
        if (next.Role != PartyRole.Ruling)
        {
            // Whatever put another party in power by another road than the seats (a coup, a
            // transition, a course) ends the coalition that was (step 6).
            foreach (var party in parties)
                if (party != next && party.Role == PartyRole.Partner) LeaveGovernment(c, party);
            next.Role = PartyRole.Ruling;
            next.RulingSinceDay = c.ElapsedDays;
            next.Status = PartyStatus.Legal;
            next.PromiseId = "";
            Events[(int)PartyEvent.RulingChanged]++;
            // It governs on whatever seats it has until the next election: the seats do not undo a
            // coup by mending a coalition round it.
            state.CoalitionDeadlineDay = -1;
            state.Minority = true;
        }
        state.GoverningIdeology = ideology;
        Office(nation, next);
    }

    // ---- seeding (I.7) -----------------------------------------------------------------------------

    /// <summary>
    /// A country's first parties, from what it is and thinks today and nothing drawn: the ruling party
    /// is (Nation.Ideology, Nation.Government) with organisation SeedRulingOrganisation; then up to
    /// SeedParties more from the strongest other ideologies with at least SeedPartyShare, each wanting
    /// the form its people want most; standing by the form; support from the attraction once, no wave.
    /// </summary>
    private static void Seed(Campaign c, Nation nation, PartySystemState state, Plan plan)
    {
        var d = c.Defines;
        var parties = state.Parties;
        parties.Clear();
        if (state.DemandMonths is null || state.DemandMonths.Length != plan.Count) state.DemandMonths = new byte[plan.Count];
        else Array.Clear(state.DemandMonths);
        var day = c.ElapsedDays;
        var ruling = Found(c, nation, state, plan, nation.Ideology ?? "", nation.Government ?? "", record: false);
        ruling.Role = PartyRole.Ruling;
        ruling.RulingSinceDay = nation.PoliticsChangedDay >= 0 && nation.PoliticsChangedDay <= day ? nation.PoliticsChangedDay : day;
        ruling.Organisation = M.Clamp01(d.SeedRulingOrganisation);
        state.GoverningIdeology = nation.Ideology ?? "";

        var form = FormAt(plan, nation);
        var cap = Cap(c, nation, plan, form);
        var popularity = state.Popularity;
        var count = plan.Count;
        Span<bool> taken = stackalloc bool[Math.Min(count, 256)];
        if (plan.IdeologyIndex.TryGetValue(ruling.Ideology, out var own) && own < taken.Length) taken[own] = true;
        Wants(c, nation, state, plan, _want);
        for (var added = 0; added < Math.Max(0, d.SeedParties) && parties.Count < cap; added++)
        {
            var best = -1;
            for (var i = 0; i < Math.Min(count, taken.Length); i++)
                if (!taken[i] && popularity[i] >= d.SeedPartyShare &&
                    (best < 0 || popularity[i] > popularity[best] ||
                     popularity[i] == popularity[best] && string.CompareOrdinal(plan.Ids[i], plan.Ids[best]) < 0))
                    best = i;
            if (best < 0) break;
            taken[best] = true;
            Found(c, nation, state, plan, plan.Ids[best], BestPlatform(c, nation, plan, best, _want, c.Defines.PlatformOutsideWeight, null), record: false);
        }
        Standing(c, nation, state, plan, form);
        // Parties just seeded have no backer yet (step 11).
        _backed = false;
        // Cohesion from how mixed each party's people are (nothing drawn): the share of its
        // attraction other ideologies' people give, read once with every party at rest.
        Attract(c, nation, state, plan, out _);
        var spread = MathF.Max(0f, d.SeedCohesionSpread);
        for (var p = 0; p < parties.Count; p++)
        {
            var j = IdeologyAt(plan, parties[p]);
            var mixed = j >= 0 && _proximity[p] > 0f ? M.Clamp01(1f - popularity[j] / _proximity[p]) : 0f;
            parties[p].Cohesion = M.Clamp01(d.CohesionRest - spread * mixed);
        }
        Attract(c, nation, state, plan, out _);
        for (var p = 0; p < parties.Count; p++)
        {
            var party = parties[p];
            party.Support = _star[p];
            party.Momentum = 0f;
            Array.Fill(party.History, Share250(party.Support));
            Remember(c, party, p);
        }
        Tally(c, nation, state, plan, form);
        Office(nation, ruling);
        state.LastLifeDay = day;
        Events[(int)PartyEvent.Seeded]++;
        // Seats from the support, nothing drawn, and a coalition round the ruling party if it has no
        // majority - its course kept until the next government is put together (I.7, step 6).
        SeatFromSupport(c, nation, state, plan, form);
    }

    private static byte Share250(float share) => (byte)Math.Clamp((int)MathF.Round(share * 250f), 0, 250);

    /// <summary>The form ideology i's people want most: argmax_g pref_i(g) · G_g, the first in the catalogue on a tie; <paramref name="except"/> skipped.</summary>
    private static string BestPlatform(Campaign c, Nation n, Plan plan, int i, float[] want, float outside, string except)
    {
        var forms = plan.Governments.Length;
        var best = -1;
        var bestValue = float.MinValue;
        for (var g = 0; g < forms; g++)
        {
            if (except is not null && string.Equals(plan.Governments[g], except, StringComparison.OrdinalIgnoreCase)) continue;
            if (HistoricalPolitics.Active(c) && !Availability.Allowed(c, n, Availability.Governments, plan.Governments[g])) continue;
            var pref = plan.Preference[i * forms + g];
            var value = (pref < 0f ? outside : pref) * want[g];
            if (value > bestValue) { bestValue = value; best = g; }
        }
        return best >= 0 ? plan.Governments[best] : except ?? "";
    }

    /// <summary>A new party: id, name from a template or the patterns, standing by the form. Support 0; the waves raise it.</summary>
    private static Party Found(Campaign c, Nation nation, PartySystemState state, Plan plan, string ideology, string platform, bool record)
    {
        if (HistoricalPolitics.Active(c))
        {
            ideology = HistoricalPolitics.Ideology(c, nation, ideology);
            platform = HistoricalPolitics.Government(c, nation, platform);
        }
        var serial = ++state.NextPartySerial;
        var tag = string.IsNullOrEmpty(nation.Tag) ? "C" + nation.Id : nation.Tag;
        var party = new Party
        {
            Id = tag + ".p" + serial,
            Ideology = ideology,
            Platform = platform,
            FoundedDay = c.ElapsedDays
        };
        (party.NameKey, party.Template) = ChooseName(c, nation, state, ideology, platform, serial);
        var form = PoliticsCore.GovernmentOf(nation);
        party.Status = form.PartySystem == PartySystemKind.Multi && form.AllowsIdeology(ideology) ? PartyStatus.Legal : PartyStatus.Underground;
        state.Parties.Add(party);
        if (record)
        {
            Events[(int)PartyEvent.Founded]++;
            c.Chronicle.Record(c, FoundedKind, nation.Id, -1, party.NameKey);
        }
        return party;
    }

    // A legacy save may already contain anachronistic parties. Keep identifiers,
    // seats, backing, organisation and support history. Repair only blocked fields.
    private static void RepairHistoricalParties(Campaign c, Nation n)
    {
        n.Government = HistoricalPolitics.Government(c, n, n.Government);
        n.Ideology = HistoricalPolitics.Ideology(c, n, n.Ideology);
        if (!string.IsNullOrEmpty(n.PreviousIdeology))
            n.PreviousIdeology = HistoricalPolitics.Ideology(c, n, n.PreviousIdeology);
        if (n.Parties is not { } state) return;
        state.Dormant = !c.FeatureEraOpen("parties");
        if (state.Dormant) return;
        if (!string.IsNullOrEmpty(state.GoverningIdeology) && !HistoricalPolitics.Allows(c, n, state.GoverningIdeology))
            state.GoverningIdeology = n.Ideology;
        if (state.Parties is null) return;
        foreach (var party in state.Parties)
        {
            var ideology = HistoricalPolitics.Ideology(c, n, party.Ideology);
            var platform = HistoricalPolitics.Government(c, n, party.Platform);
            if (ideology == party.Ideology && platform == party.Platform) continue;
            party.Ideology = ideology;
            party.Platform = platform;
            party.IndexStamp = -1;
            (party.NameKey, party.Template) = ChooseName(c, n, state, ideology, platform, party.FoundedDay);
            party.NameArg = "";
        }
    }

    // ---- names (I.5) -------------------------------------------------------------------------------

    /// <summary>
    /// A name for a new party: the first template (common/parties) for its ideology and platform whose
    /// country list and trigger fit and that no party here uses - real parties only with the campaign
    /// option - or else a pattern, the most particular first ("ideology|form", "ideology", "*|form",
    /// "*"), a name no party here bears, chosen by a roll. Only at founding; allocates a little.
    /// </summary>
    private static (string Name, string Template) ChooseName(Campaign c, Nation nation, PartySystemState state, string ideology, string platform, int serial)
    {
        foreach (var template in PartyCatalog.Templates)
        {
            if (template.Real && !c.Defines.RealPartyNames) continue;
            if (!string.Equals(template.Ideology, ideology, StringComparison.OrdinalIgnoreCase)) continue;
            if (template.Government.Length > 0 && !string.Equals(template.Government, platform, StringComparison.OrdinalIgnoreCase)) continue;
            if (template.Countries.Count > 0 && !template.Countries.Contains(nation.Tag ?? "")) continue;
            if (Uses(state, template.Id, template: true)) continue;
            if (template.Trigger is { IsEmpty: false } trigger && !trigger.Matches(c, nation)) continue;
            foreach (var name in template.Names)
                if (!Uses(state, name, template: false)) return (name, template.Id);
        }
        var roll = Escalation.Roll(c.Seed, nation.Id, serial, c.ElapsedDays, NameSalt);
        foreach (var key in new[] { ideology + "|" + platform, ideology, "*|" + platform, "*" })
        {
            var names = PartyCatalog.Pattern(key);
            if (names.Count == 0) continue;
            var free = 0;
            foreach (var name in names) if (!Uses(state, name, template: false)) free++;
            if (free == 0) continue;
            var pick = Math.Min(free - 1, (int)(roll * free));
            foreach (var name in names)
            {
                if (Uses(state, name, template: false)) continue;
                if (pick-- == 0) return (name, "");
            }
        }
        return (PartyCatalog.FallbackName, "");
    }

    private static bool Uses(PartySystemState state, string value, bool template)
    {
        foreach (var party in state.Parties)
            if (string.Equals(template ? party.Template : party.NameKey, value, StringComparison.Ordinal)) return true;
        return false;
    }

    // ---- a month of the parties' lives (I.3.3) ---------------------------------------------------------

    /// <summary>
    /// Once every <see cref="Defines.PartyLifeDays"/>, on a weekly review: the history moves on, the
    /// months of weakness and of unanswered demand are counted, and then at most one of each happens,
    /// in this order so that a slot freed can be taken: a dissolution, a merger, a split, a founding.
    /// Each is a public line of the chronicle.
    /// </summary>
    private static void Life(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var d = c.Defines;
        var day = c.ElapsedDays;
        state.LastLifeDay = day;
        var parties = state.Parties;
        foreach (var party in parties)
        {
            party.History ??= new byte[12];
            if (party.History.Length > 1) Array.Copy(party.History, 1, party.History, 0, party.History.Length - 1);
            if (party.History.Length > 0) party.History[^1] = Share250(party.Support);
            party.WeakMonths = party.Role == PartyRole.Opposition && party.Support < d.DissolveSupport ? party.WeakMonths + 1 : 0;
        }
        var count = plan.Count;
        var popularity = state.Popularity;
        Span<float> gathered = stackalloc float[Math.Min(count, 256)];
        Gathered(plan, parties, gathered);
        for (var i = 0; i < gathered.Length; i++)
            state.DemandMonths[i] = popularity[i] - gathered[i] > d.FoundingGap ? (byte)Math.Min(255, state.DemandMonths[i] + 1) : (byte)0;

        // A party nobody follows dissolves: the weakest of those a year under the line.
        Party gone = null;
        foreach (var party in parties)
            if (party.Role == PartyRole.Opposition && party.WeakMonths >= Math.Max(1, d.DissolveMonths) && (gone is null || party.Support < gone.Support))
                gone = party;
        if (gone is not null) Dissolve(c, nation, state, plan, gone, record: true);

        Merge(c, nation, state, plan);
        Split(c, nation, state, plan, form);
        Founding(c, nation, state, plan, form);
    }

    /// <summary>What the parties of each ideology gather, in the plan's order (a gathered span as long as the catalogue, or shorter).</summary>
    private static void Gathered(Plan plan, List<Party> parties, Span<float> gathered)
    {
        gathered.Clear();
        foreach (var party in parties)
            if (IdeologyAt(plan, party) is var j and >= 0 && j < gathered.Length) gathered[j] += party.Support;
    }

    /// <summary>Two small legal parties out of power that want one form and stand close: the larger takes the smaller in.</summary>
    private static void Merge(Campaign c, Nation nation, PartySystemState state, Plan plan)
    {
        var d = c.Defines;
        var parties = state.Parties;
        Party a = null, b = null;
        var closest = float.MaxValue;
        for (var x = 0; x < parties.Count; x++)
        {
            var left = parties[x];
            var i = IdeologyAt(plan, left);
            if (!Mergeable(left, d) || i < 0) continue;
            for (var y = x + 1; y < parties.Count; y++)
            {
                var right = parties[y];
                var j = IdeologyAt(plan, right);
                if (!Mergeable(right, d) || j < 0) continue;
                if (!string.Equals(left.Platform, right.Platform, StringComparison.OrdinalIgnoreCase)) continue;
                var apart = plan.Apart[i * plan.Count + j];
                if (apart < d.MergeDistance && apart < closest) { closest = apart; a = left; b = right; }
            }
        }
        if (a is null) return;
        var (big, small) = b.Support > a.Support ? (b, a) : (a, b);
        big.Support += small.Support;
        big.Votes += small.Votes;
        big.Seats += small.Seats;
        big.Organisation = M.Clamp01(big.Organisation + M.Clamp01(d.MergeOrganisationKeep) * small.Organisation);
        parties.Remove(small);
        // Whoever backed the smaller party backs the party that took it in (II.3.7).
        ForeignSway.PartyMerged(nation, small.Id, big.Id);
        Events[(int)PartyEvent.Merged]++;
        c.Chronicle.Record(c, MergedKind, nation.Id, -1, small.NameKey, big.NameKey);
    }

    private static bool Mergeable(Party party, Defines d) =>
        party.Role == PartyRole.Opposition && party.Status == PartyStatus.Legal && party.Support < d.MergeSupport;

    /// <summary>
    /// A party that has lost its cohesion may split: a share (1 − Coh) · SplitShare of its support and
    /// organisation leaves for a new party of its ideology's split_toward or of its voters' strongest
    /// other ideology - keeping the platform if that ideology is at home in it - or, with nowhere else
    /// to go, of its own ideology wanting the people's next form. The old party is left at SplitCohesionAfter.
    /// </summary>
    private static void Split(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var d = c.Defines;
        var parties = state.Parties;
        Party splitting = null;
        foreach (var party in parties)
        {
            if (party.Cohesion >= d.SplitCohesion || party.Support <= d.SplitSupport) continue;
            if (Escalation.Roll(c.Seed, nation.Id, Serial(party), c.ElapsedDays, SplitSalt) >= d.SplitChance) continue;
            splitting = party;
            break;
        }
        if (splitting is null || IdeologyAt(plan, splitting) is not (var j and >= 0)) return;
        if (parties.Count >= Cap(c, nation, plan, form))
        {
            // A full house: the weakest party out of power, if small enough, makes way for the splinter.
            if (Weakest(state, splitting) is not { } room || room.Support >= d.SplitRoomSupport) return;
            Dissolve(c, nation, state, plan, room, record: true);
        }
        var count = plan.Count;
        var near = NearTable(plan, PartyTemperatureOf(d));
        var toward = plan.SplitToward[j];
        if (toward >= 0 && !HistoricalPolitics.Allows(c, nation, plan.Ids[toward])) toward = -1;
        if (toward < 0)
        {
            var strongest = 0f;
            for (var i = 0; i < count; i++)
            {
                if (i == j) continue;
                var part = state.Popularity[i] * near[i * count + j];
                if (part > strongest) { strongest = part; toward = i; }
            }
        }
        if (toward < 0) toward = j;
        var forms = plan.Governments.Length;
        string platform;
        if (toward == j) platform = BestPlatform(c, nation, plan, j, _want, d.PlatformOutsideWeight, splitting.Platform);
        else if (PlatformAt(plan, splitting) is var g and >= 0 && plan.Preference[toward * forms + g] >= 0f) platform = splitting.Platform;
        else platform = BestPlatform(c, nation, plan, toward, _want, d.PlatformOutsideWeight, null);
        var share = M.Clamp01((1f - M.Clamp01(splitting.Cohesion)) * d.SplitShare);
        var splinter = Found(c, nation, state, plan, plan.Ids[toward], platform, record: false);
        splinter.Support = splitting.Support * share;
        splinter.Organisation = Math.Max(M.Clamp01(d.OrganisationFloor), splitting.Organisation * share);
        Array.Fill(splinter.History, Share250(splinter.Support));
        splitting.Support -= splinter.Support;
        // The splinter takes its share of the seats into opposition (step 6); a government it leaves
        // short of a majority looks for a partner (Maintain).
        splinter.Seats = splitting.Seats * share;
        splitting.Seats -= splinter.Seats;
        splinter.Votes = splitting.Votes * share;
        splitting.Votes -= splinter.Votes;
        splitting.Organisation = Math.Max(M.Clamp01(d.OrganisationFloor), splitting.Organisation * (1f - share));
        splitting.Cohesion = M.Clamp01(d.SplitCohesionAfter);
        Events[(int)PartyEvent.Split]++;
        c.Chronicle.Record(c, SplitKind, nation.Id, -1, splinter.NameKey, splitting.NameKey);
    }

    /// <summary>The serial in a party's id ("SRB.p7" → 7), the stream of its rolls.</summary>
    private static int Serial(Party party)
    {
        var id = party.Id;
        var at = id.LastIndexOf(".p", StringComparison.Ordinal);
        var serial = 0;
        if (at < 0) return 0;
        for (var k = at + 2; k < id.Length && char.IsAsciiDigit(id[k]); k++) serial = serial * 10 + (id[k] - '0');
        return serial;
    }

    /// <summary>
    /// Where an ideology's people have stood FoundingGap above its parties for FoundingMonths months
    /// and there is room, a party is founded - the widest gap first, each behind a roll; at most one a
    /// month. It wants the form its people want most; under a form without competing parties, or an
    /// ideology the form does not admit, it is born underground.
    /// </summary>
    private static void Founding(Campaign c, Nation nation, PartySystemState state, Plan plan, int form)
    {
        var d = c.Defines;
        if (state.Parties.Count >= Cap(c, nation, plan, form)) return;
        var count = plan.Count;
        Span<bool> tried = stackalloc bool[Math.Min(count, 256)];
        Span<float> gathered = stackalloc float[tried.Length];
        Gathered(plan, state.Parties, gathered);
        while (true)
        {
            var best = -1;
            var widest = float.MinValue;
            for (var i = 0; i < tried.Length; i++)
            {
                if (tried[i] || state.DemandMonths[i] < Math.Max(1, d.FoundingMonths)) continue;
                var gap = state.Popularity[i] - gathered[i];
                if (gap > widest) { widest = gap; best = i; }
            }
            if (best < 0) return;
            tried[best] = true;
            if (Escalation.Roll(c.Seed, nation.Id, best, c.ElapsedDays, FoundingSalt) >= d.FoundingChance) continue;
            Found(c, nation, state, plan, plan.Ids[best], BestPlatform(c, nation, plan, best, _want, d.PlatformOutsideWeight, null), record: true);
            state.DemandMonths[best] = 0;
            return;
        }
    }

    /// <summary>A party dissolves: its organisation and support pass to the party nearest in ideology.</summary>
    private static void Dissolve(Campaign c, Nation nation, PartySystemState state, Plan plan, Party gone, bool record)
    {
        var parties = state.Parties;
        if (!parties.Remove(gone)) return;
        Party nearest = null;
        var closest = float.MaxValue;
        var i = IdeologyAt(plan, gone);
        foreach (var party in parties)
        {
            var j = IdeologyAt(plan, party);
            var apart = i >= 0 && j >= 0 ? plan.Apart[i * plan.Count + j] : 1f;
            if (apart < closest) { closest = apart; nearest = party; }
        }
        if (nearest is not null)
        {
            nearest.Support += gone.Support;
            nearest.Organisation = M.Clamp01(nearest.Organisation + gone.Organisation);
            nearest.Votes += gone.Votes;
            nearest.Seats += gone.Seats;
        }
        if (!record) return;
        Events[(int)PartyEvent.Dissolved]++;
        c.Chronicle.Record(c, DissolvedKind, nation.Id, -1, gone.NameKey);
    }

    // ---- reading them ------------------------------------------------------------------------------

    /// <summary>The country's parties, largest first (by id on a tie), for a window. Allocates its list; empty before the first review.</summary>
    public static List<Party> PartiesOf(Nation nation)
    {
        var list = new List<Party>(6);
        if (nation?.Parties is not { Dormant: false, Parties: { } parties }) return list;
        list.AddRange(parties);
        list.Sort(static (a, b) =>
        {
            var bySupport = b.Support.CompareTo(a.Support);
            return bySupport != 0 ? bySupport : string.CompareOrdinal(a.Id, b.Id);
        });
        return list;
    }

    /// <summary>The ruling party, or null before the country's first review.</summary>
    public static Party RulingOf(Nation nation)
    {
        if (nation?.Parties is not { Dormant: false, Parties: { } parties }) return null;
        foreach (var party in parties)
            if (party.Role == PartyRole.Ruling) return party;
        return null;
    }

    /// <summary>
    /// What a movement's people think (I.2): PoliticalMood.RegionShares of every region where it has
    /// support, weighted by the people who follow it there (its support times the region's people),
    /// largest first (by id on a tie). Movements keep no popularity of their own; this is worked out
    /// when a window asks. Allocates its answer; empty for a movement with no following.
    /// </summary>
    public static List<(IdeologyDefinition Ideology, float Share)> MovementIdeologies(Campaign c, Nation movement)
    {
        var list = new List<(IdeologyDefinition Ideology, float Share)>();
        if (c is null || movement?.Movement is not { } state) return list;
        var all = IdeologyCatalog.All;
        var sums = new double[all.Count];
        double weight = 0;
        foreach (var (mapIndex, support) in state.Support)
        {
            if (!(support > 0f)) continue;
            var region = mapIndex > 0 ? c.StateByMapIndex(mapIndex) : c.States.Find(s => s.MapIndex == mapIndex);
            if (region is null || region.Population <= 0 || c.NationByMapIndex(region.NationMapIndex) is not { } owner) continue;
            var people = support * (double)region.Population;
            var shares = PoliticalMood.RegionShares(c, region, owner);
            for (var k = 0; k < shares.Count; k++)
                for (var i = 0; i < all.Count; i++)
                    if (string.Equals(all[i].Id, shares[k].Ideology, StringComparison.OrdinalIgnoreCase)) { sums[i] += people * shares[k].Share; break; }
            weight += people;
        }
        if (!(weight > 0)) return list;
        if (HistoricalPolitics.Active(c))
        {
            weight = 0;
            for (var i = 0; i < all.Count; i++)
                if (HistoricalPolitics.Allows(c, movement, all[i].Id)) weight += sums[i];
            if (!(weight > 0)) return list;
        }
        for (var i = 0; i < all.Count; i++)
            if (HistoricalPolitics.Allows(c, movement, all[i].Id))
                list.Add((all[i], (float)(sums[i] / weight)));
        list.Sort(static (a, b) =>
        {
            var byShare = b.Share.CompareTo(a.Share);
            return byShare != 0 ? byShare : string.CompareOrdinal(a.Ideology.Id, b.Ideology.Id);
        });
        return list;
    }

    /// <summary>The support a month ago (the last monthly history cell), or the support itself for a party younger than that.</summary>
    public static float MonthAgo(Party party) =>
        party?.History is { Length: > 0 } history ? history[^1] / 250f : party?.Support ?? 0f;

    /// <summary>One month of a seeded country's party life today, out of turn: for the tests, which set a scene and watch it.</summary>
    internal static void LiveMonth(Campaign c, Nation nation)
    {
        if (c is null || nation?.Parties is not { Initialized: true } state || state.Parties is not { Count: > 0 }) return;
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        if (state.DemandMonths is null || state.DemandMonths.Length != plan.Count) state.DemandMonths = new byte[plan.Count];
        var form = FormAt(plan, nation);
        Wants(c, nation, state, plan, _want);
        Life(c, nation, state, plan, form);
        Tally(c, nation, state, plan, form);
    }

    /// <summary>One weekly review of one country now, as the pass would make it on the country's day. For the tests.</summary>
    internal static void ReviewOnce(Campaign c, Nation nation)
    {
        if (c is null || !Enabled(c) || nation?.Parties is not { Initialized: true } state) return;
        var plan = CurrentPlan();
        Align(c, plan);
        Review(c, nation, state, plan);
    }

    /// <summary>The outside push the next review would add to each ideology (capped, in the plan's order) and the ids. For the tests; allocates its answer.</summary>
    internal static (string[] Ids, float[] Pull) ForeignPullOf(Campaign c, Nation nation)
    {
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        var pull = new float[plan.Count];
        if (ForeignPull(c, nation, plan, plan.Count)) Array.Copy(_dForeign, pull, plan.Count);
        return ((string[])plan.Ids.Clone(), pull);
    }

    /// <summary>The target share of each party today (in list order), as the next review would aim at it. For the tests; allocates its answer.</summary>
    internal static float[] TargetsOf(Campaign c, Nation nation)
    {
        if (c is null || nation?.Parties is not { Parties.Count: > 0 } state) return Array.Empty<float>();
        var plan = CurrentPlan();
        PartyScratch(plan.Count, plan.Values.Length, plan.Governments.Length);
        Wants(c, nation, state, plan, _want);
        Backing(c, nation, state);
        Attract(c, nation, state, plan, out _);
        var targets = new float[state.Parties.Count];
        Array.Copy(_star, targets, targets.Length);
        return targets;
    }
}
