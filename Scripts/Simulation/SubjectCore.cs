using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Subjects and overlords: vassals, satellites, client states, dominions and the
/// whole range from "we sign what you put in front of us" to "we pay tribute".
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — how subjects work:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// A SUBJECT is a country that answers to another. It keeps its flag and its army,
/// but the overlord has first call on its foreign policy and a share of its income.
///
/// THE KINDS are data, in `game/common/subjects/*.json`:
///
///   Satellite    — joins the overlord's wars, pays tribute, cannot declare its own.
///   Puppet       — the same, with less lip service.
///   Client state — the money and weapons flow one way; the patron owes nothing back.
///   Dominion     — largely self-governing, the overlord handles defence and foreign affairs.
///   Protectorate — the overlord defends it (the one obligation that runs upward).
///   Personal union — a dynastic claim, dormant for ordinary peace treaties.
///
/// EACH KIND STATES:
///   Tribute       — share of the subject's weekly tax that goes to the overlord.
///   Manpower      — share of the subject's manpower growth that goes with it.
///   JoinsWars     — whether the overlord's wars call it to arms.
///   MayDeclareWar — whether it can start its own.
///   OverlordDefends — whether the overlord comes when the subject is attacked.
///   Integration   — what share of it has been absorbed, if the kind allows it.
///   LibertyDesire  — internal: how much it wants out, driven by opinion, distance,
///                    own strength and the overlord's behaviour.
///
/// WHAT THE OVERLORD CAN DO:
///   • Subjugate in a peace conference (the terms).
///   • Grant regions to an existing subject (RegionalAdministration).
///   • Integrate over time (when the kind allows it — satellite yes, client no).
///   • Release it (making it sovereign again).
///
/// WHAT THE SUBJECT CAN DO:
///   • Conspire with the overlord's rivals (SubjectInteractions).
///   • Rise, if liberty desire runs high and a foreign backer funds it.
///
/// A mod adds a kind by adding a file to `common/subjects/` with the fields above.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public sealed partial class Nation
{
    /// <summary>
    /// Whether this country answers to anybody - read from the kind, never from the id.
    ///
    /// "No overlord" is written as an id of zero, and zero is a country: the first in the
    /// table, Indonesia. Everything that asked `OverlordId == indonesia.Id` was told yes about
    /// every free country in the world, so a player in Jakarta saw two hundred subjects with
    /// an Annex button each, and Indonesia's own subjects were skipped as free.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSubject => !string.IsNullOrEmpty(SubjectType);

    /// <summary>Whether this country is a subject of that one.</summary>
    public bool AnswersTo(int overlordId) => IsSubject && OverlordId == overlordId;
}

/// <summary>One kind of dependency, as `common/subjects` describes it.</summary>
public sealed class SubjectType
{
    public string Id = "";
    public string Name = "";
    public string Description = "";

    /// <summary>Share of the subject's weekly tax that goes to the overlord.</summary>
    public float Tribute;

    /// <summary>Share of the subject's manpower growth that goes with it.</summary>
    public float Manpower;

    public bool JoinsWars = true;
    public bool DraggedIntoWars;
    public bool MayDeclareWar;

    /// <summary>
    /// Whether the OVERLORD comes when the subject is attacked - the obligation running the
    /// other way, and the one that decides whether a dependency is worth being.
    ///
    /// True for everything signed. False for a client state, where nobody signed anything:
    /// the money and the weapons come from one direction and the patron is free to discover
    /// that it was never a commitment, which is the whole history of client states.
    /// </summary>
    public bool OverlordDefends = true;

    /// <summary>What it wants before circumstances are counted. See <see cref="SubjectSystem"/>.</summary>
    public float LibertyDesire;

    /// <summary>How long it is given before it begins wanting out at all.</summary>
    public int GraceDays = 365;

    /// <summary>
    /// What imposing this arrangement costs at a peace conference, in war score.
    ///
    /// Here rather than in the defines because it is a fact about the kind: a mod that adds
    /// a tributary should be able to say what a tributary is worth without editing a second
    /// file, and a game that priced every kind the same would be saying that a dominion and
    /// a puppet are the same demand.
    /// </summary>
    public float DemandCost = 55f;

    /// <summary>
    /// How long it has to have answered before its overlord may absorb it outright, or -1
    /// for a kind that never ends that way.
    ///
    /// Most dependencies in history ended inside the country holding them, and a mechanic
    /// with no way to do that leaves the player with a permanent tenant. A dominion is the
    /// counter-example and is why this is per-kind: every dominion that ever existed either
    /// walked away or is still there, and none of them were annexed.
    /// </summary>
    public int AnnexAfterDays = -1;

    /// <summary>And how contented it has to be to go quietly.</summary>
    public float AnnexBelowLiberty = 0.25f;

    /// <summary>
    /// What a subject of this kind costs its overlord's capacity of influence against a sphere of the
    /// same country (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md II.12: a protectorate 1.5, a satellite 2).
    /// </summary>
    public float CapacityUpkeepMult = 1f;

    /// <summary>
    /// Whether it is governed the way its overlord is. A leased territory has no politics of
    /// its own to speak of: Baikonur is run by the people who run Russia, and a Baikonur that
    /// stayed a liberal parliamentary republic while Russia changed was a fiction.
    /// </summary>
    public bool SharesOverlordPolitics;

    /// <summary>
    /// Whether foreign money can raise an independence movement inside it. Rented land has no
    /// people of its own to raise: Guantanamo and Baikonur "rose" against the states running
    /// them in the first year of every campaign until this said they cannot.
    /// </summary>
    public bool Agitable = true;

    /// <summary>
    /// Whether it leaves by war. An overseas territory or a freely associated state that wants
    /// out holds a referendum; a war of independence by Norfolk Island against Australia read
    /// as farce. When false, reaching the breaking point releases it peacefully.
    /// </summary>
    public bool ArmedRebellion = true;

    /// <summary>
    /// Whether a peace can make a country this. False for the arrangements history writes and no
    /// treaty does - a lease, an overseas territory, a free association: a peace that ended a
    /// war in Kachin State by making Myanmar a "dependent territory" of the United States read
    /// like a parody of the game.
    /// </summary>
    public bool Imposable = true;

    /// <summary>
    /// Whether this kind of dependency can receive administrative land grants. A dependent
    /// or leased territory is a piece of the sovereign's own state, not a regional
    /// administration that should be grown into half the metropolis; Macau must not become a
    /// mainland blob because a cultural-group match made it a convenient recipient.
    /// </summary>
    public bool ReceivesLandGrants = true;
}

/// <summary>The numbers that decide how a dependency ages, all of them from the same file.</summary>
public sealed class SubjectWeights
{
    public float SizePull = 0.55f;
    public float OverlordInstabilityPull = 0.40f;
    public float OverlordAtWarPull = 0.20f;
    public float OverlordStrengthHold = 0.35f;
    public float BreakAt = 1.0f;
    /// <summary>
    /// How far one subject's breaking point lies from BreakAt, either way, drawn from the seed for
    /// each pair of subject and overlord. Without it the same dependency broke on the same day in
    /// every world - Palestine rose against Syria on day 2 813 of two campaigns with different
    /// seeds - and a played-again campaign retold the same history.
    /// </summary>
    public float BreakJitter = 0.12f;
    public float DriftPerWeek = 0.02f;
    public float AnnexSizeLimit = 0.25f;
    /// <summary>
    /// How much a subject resents being integrated while it has only just begun. It fades as
    /// the work is done: at the start a dependency sees its institutions taken over, at the end
    /// it is governed as part of the country.
    /// </summary>
    public float IntegrationPull = 0.14f;
    /// <summary>
    /// How much finished integration holds a subject, at a hundred per cent. It used to be the
    /// other way: integration only ever added resentment, so a player who integrated Northern
    /// Cyprus to a hundred per cent watched it walk out "amid the crisis of the metropolis"
    /// the next time Turkey had a bad month.
    /// </summary>
    public float IntegrationHold = 0.45f;
}

/// <summary>
/// What kinds of dependency exist, read from `common/subjects`.
///
/// Nothing in the code names a kind. A mod that wants a Commonwealth realm, a tributary or
/// an occupation zone writes a row and it exists; the only thing the simulation knows is
/// the shape of a row.
/// </summary>
public static class SubjectCatalog
{
    private static readonly Dictionary<string, SubjectType> Types = new(StringComparer.OrdinalIgnoreCase);

    public static SubjectWeights Weights { get; private set; } = new();
    public static IReadOnlyCollection<SubjectType> All => Types.Values;

    /// <summary>The kinds a peace or a demand can make a country: every kind but the ones only history writes.</summary>
    public static IEnumerable<SubjectType> Imposable => Types.Values.Where(type => type.Imposable);

    static SubjectCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Types.Clear();
        Weights = new SubjectWeights();
        foreach (var document in GameDataLoader.DataDocuments("common", "subjects"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static SubjectType Of(string id) =>
        id is not null && Types.TryGetValue(id, out var type) ? type : null;

    public static bool Knows(string id) => id is not null && Types.ContainsKey(id);

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal) ||
                entry.Value.ValueKind != JsonValueKind.Object) continue;

            if (string.Equals(entry.Name, "weights", StringComparison.OrdinalIgnoreCase))
            {
                var weights = Weights;
                Read(entry.Value, "size_pull", value => weights.SizePull = value);
                Read(entry.Value, "overlord_instability_pull", value => weights.OverlordInstabilityPull = value);
                Read(entry.Value, "overlord_at_war_pull", value => weights.OverlordAtWarPull = value);
                Read(entry.Value, "overlord_strength_hold", value => weights.OverlordStrengthHold = value);
                Read(entry.Value, "break_at", value => weights.BreakAt = value);
                Read(entry.Value, "break_jitter", value => weights.BreakJitter = value);
                Read(entry.Value, "drift_per_week", value => weights.DriftPerWeek = value);
                Read(entry.Value, "annex_size_limit", value => weights.AnnexSizeLimit = M.Clamp01(value));
                Read(entry.Value, "integration_pull", value => weights.IntegrationPull = value);
                Read(entry.Value, "integration_hold", value => weights.IntegrationHold = value);
                continue;
            }

            if (GameDataLoader.IsRemoved(entry.Value, $"common/subjects:{entry.Name}"))
            {
                Types.Remove(entry.Name);
                continue;
            }

            if (!Types.TryGetValue(entry.Name, out var type))
                Types[entry.Name] = type = new SubjectType { Id = entry.Name, Name = Titled(entry.Name) };

            var value2 = entry.Value;
            if (value2.TryGetProperty("name", out var name)) type.Name = name.GetString() ?? type.Name;
            if (value2.TryGetProperty("description", out var about))
                type.Description = about.GetString() ?? type.Description;
            Read(value2, "tribute", v => type.Tribute = M.Clamp01(v));
            Read(value2, "manpower", v => type.Manpower = M.Clamp01(v));
            Read(value2, "liberty_desire", v => type.LibertyDesire = M.Clamp01(v));
            if (value2.TryGetProperty("grace_days", out var grace) && grace.TryGetInt32(out var days))
                type.GraceDays = Math.Max(0, days);
            Flag(value2, "joins_wars", v => type.JoinsWars = v);
            Flag(value2, "dragged_into_wars", v => type.DraggedIntoWars = v);
            Flag(value2, "may_declare_war", v => type.MayDeclareWar = v);
            Flag(value2, "overlord_defends", v => type.OverlordDefends = v);
            Flag(value2, "shares_overlord_politics", v => type.SharesOverlordPolitics = v);
            Flag(value2, "agitable", v => type.Agitable = v);
            Flag(value2, "armed_rebellion", v => type.ArmedRebellion = v);
            Flag(value2, "imposable", v => type.Imposable = v);
            Flag(value2, "receives_land_grants", v => type.ReceivesLandGrants = v);
            Read(value2, "demand_cost", v => type.DemandCost = Math.Max(0f, v));
            Read(value2, "annex_below_liberty", v => type.AnnexBelowLiberty = M.Clamp01(v));
            Read(value2, "capacity_upkeep_mult", v => type.CapacityUpkeepMult = Math.Clamp(v, 0f, 10f));
            if (value2.TryGetProperty("annex_after_days", out var absorb) && absorb.TryGetInt32(out var after))
                type.AnnexAfterDays = after;

            if (type.Tribute > 0.9f)
                errors?.Add($"subjects/{entry.Name}: a tribute of {type.Tribute:P0} leaves the subject nothing.");
        }
    }

    private static void Read(JsonElement element, string key, Action<float> set)
    {
        if (element.TryGetProperty(key, out var value) && value.TryGetSingle(out var number)) set(number);
    }

    private static void Flag(JsonElement element, string key, Action<bool> set)
    {
        if (element.TryGetProperty(key, out var value) &&
            value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            set(value.GetBoolean());
    }

    private static string Titled(string value) =>
        string.IsNullOrWhiteSpace(value) ? "" :
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_', ' '));
}

/// <summary>
/// The week in the life of a country that answers to another one.
///
/// A dependency is a bargain about power, and the whole of this is the observation that the
/// bargain is renegotiated the moment the power changes. A subject pays its tribute and
/// turns up to its overlord's wars while the arrangement holds; what decides whether it
/// holds is worked out weekly from things that move - how big the subject has grown against
/// its overlord, whether the overlord can govern itself, whether the overlord is winning.
///
/// So nothing here is a timer. A satellite of a stable, enormous overlord can sit for a
/// century; the same satellite of an overlord that has just lost half a war and a third of
/// its stability will be gone inside two years, and it will have been visible coming.
/// </summary>
public static class SubjectSystem
{
    /// <summary>Every country that answers to this one.</summary>
    public static List<Nation> SubjectsOf(Campaign campaign, Nation overlord)
    {
        var found = new List<Nation>();
        if (campaign is null || overlord is null) return found;
        foreach (var nation in campaign.Nations)
            if (nation.AnswersTo(overlord.Id)) found.Add(nation);
        return found;
    }

    /// <summary>Zero-allocation count of direct dependencies for scripted triggers.</summary>
    internal static int SubjectCount(Campaign campaign, Nation overlord)
    {
        if (campaign is null || overlord is null) return 0;
        var count = 0;
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
            if (nations[i].AnswersTo(overlord.Id)) count++;
        return count;
    }

    public static Nation OverlordOf(Campaign campaign, Nation subject) =>
        subject is null || !subject.IsSubject ? null : campaign?.NationById(subject.OverlordId);

    /// <summary>
    /// Make one country answer to another.
    ///
    /// Refuses the arrangements that are not arrangements: a country cannot be its own
    /// subject, a subject cannot be handed to its own subject, and a country already
    /// answering to somebody has to be released first. The last one is deliberate - a
    /// dependency changing hands is a thing that happens, and it should happen as two
    /// decisions rather than one silent one.
    /// </summary>
    public static bool Subjugate(Campaign campaign, Nation overlord, Nation subject, string typeId,
        out string refusal)
    {
        refusal = "";
        if (campaign is null || overlord is null || subject is null) { refusal = "no such country"; return false; }
        if (overlord.Id == subject.Id) { refusal = "a country cannot answer to itself"; return false; }
        if (!SubjectCatalog.Knows(typeId))
        {
            refusal = $"no such kind of dependency as '{typeId}'";
            return false;
        }
        if (subject.IsSubject)
        {
            refusal = $"{subject.Tag} already answers to " +
                      (campaign.NationById(subject.OverlordId)?.Tag ?? "somebody");
            return false;
        }
        if (overlord.AnswersTo(subject.Id))
        {
            refusal = $"{overlord.Tag} already answers to {subject.Tag}";
            return false;
        }

        subject.OverlordId = overlord.Id;
        subject.SubjectType = typeId;
        WarCoalition.InvalidateRoutes(campaign);
        Warfare.InvalidateAccessRoutes(campaign);
        subject.SubjectSinceDay = campaign.ElapsedDays;
        subject.LibertyDesire = 0f;

        // A war between the two is over by definition; one of them has just won it.
        foreach (var war in Warfare.OpenWars(campaign))
            if (!war.Ended && war.Involves(overlord.Id) && war.Involves(subject.Id))
            {
                war.Ended = true;
                campaign.MarkWarsChanged();
                war.EndedDay = campaign.ElapsedDays;
                war.WinnerId = overlord.Id;
                war.PeaceSummary = $"{subject.Name} became a {SubjectCatalog.Of(typeId)?.Name ?? typeId}.";
            }

        OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, subject.Id, overlord.Id),
            "made_us_a_subject");
        campaign.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"SUBJECT overlord={overlord.Tag} subject={subject.Tag} kind={typeId} day={campaign.ElapsedDays}");
        return true;
    }

    /// <summary>Let one go. `broke` records whether it left rather than being released.</summary>
    public static void Release(Campaign campaign, Nation subject, bool broke = false) =>
        EndDependency(campaign, subject, broke, annexed: false);

    // A treaty can take the last province from a junior ally while its sovereign fights on.
    // An occupied province still belongs to the subject. Neither a census nor control of
    // the capital establishes a transfer of sovereignty.
    internal static bool EndAnnexedDependency(Campaign campaign, Nation subject)
    {
        if (!subject.IsSubject || campaign.ProvinceMap is null || campaign.StatesOf(subject).Length != 0 ||
            campaign.HasOwnedLand(subject)) return false;
        EndDependency(campaign, subject, broke: false, annexed: true);
        return true;
    }

    private static void EndDependency(Campaign campaign, Nation subject, bool broke, bool annexed)
    {
        if (campaign is null || subject is null || !subject.IsSubject) return;
        var overlord = campaign.NationById(subject.OverlordId);
        // A player's consent to integration was given to this overlord for this dependency, not for good.
        if (subject.DecisionAvailableDay.Count > 0)
            subject.DecisionAvailableDay.Remove(SubjectInteractions.IntegrationConsentKey(subject.OverlordId));
        subject.OverlordId = 0;
        subject.SubjectType = "";
        subject.SubjectSinceDay = -9999;
        WarCoalition.InvalidateRoutes(campaign);
        Warfare.InvalidateAccessRoutes(campaign);
        subject.LibertyDesire = 0f;
        subject.SubjectIntegrating = false;
        subject.SubjectIntegrationProgress = 0f;
        subject.SubjectConspiring = false;
        subject.SubjectForeignBackers.Clear();

        if (overlord is not null && !annexed)
            OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, subject.Id, overlord.Id),
                broke ? "broke_away_from_us" : "let_us_go");
        campaign.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"SUBJECT_END subject={subject.Tag} overlord={overlord?.Tag} broke={broke} annexed={annexed} day={campaign.ElapsedDays}");
    }

    /// <summary>
    /// Whether an overlord may simply take a subject into itself, and why not.
    ///
    /// The end most dependencies had. It is deliberately not a reward for waiting: a
    /// subject that has spent those years wanting out cannot be absorbed at all, so holding
    /// one badly - losing wars, losing stability, letting it grow - costs the overlord the
    /// option. That is the whole bargain restated at its end.
    /// </summary>
    public static bool MayAnnex(Campaign campaign, Nation overlord, Nation subject, out string refusal) =>
        MayAnnexCore(campaign, overlord, subject, formatRefusal: true, out refusal);

    private static bool MayAnnexQuiet(Campaign campaign, Nation overlord, Nation subject) =>
        MayAnnexCore(campaign, overlord, subject, formatRefusal: false, out _);

    private static bool MayAnnexCore(Campaign campaign, Nation overlord, Nation subject, bool formatRefusal, out string refusal)
    {
        refusal = "";
        if (campaign is null || overlord is null || subject is null) { if (formatRefusal) refusal = "no such country"; return false; }
        if (!subject.AnswersTo(overlord.Id))
        {
            if (formatRefusal) refusal = $"{subject.Tag} does not answer to {overlord.Tag}";
            return false;
        }
        // A player's country is taken in only on its player's yes (SubjectInteractions.ConsentToIntegration).
        if (!SubjectInteractions.IntegrationConsented(campaign, overlord, subject))
        {
            if (formatRefusal) refusal = Loc.Format("{0} is a player's country; it joins only by its own consent.", subject.DisplayName);
            return false;
        }
        var type = SubjectCatalog.Of(subject.SubjectType);
        if (type is null) { if (formatRefusal) refusal = $"no such kind as '{subject.SubjectType}'"; return false; }
        var wasReleasedByOverlord = subject.ReleasedFromId == overlord.Id || subject.SecededFromId == overlord.Id;
        var integrated = subject.SubjectIntegrationProgress >= 0.999f;
        if (type.AnnexAfterDays < 0 && !wasReleasedByOverlord && !integrated)
        {
            if (formatRefusal) refusal = $"a {type.Name.ToLowerInvariant()} is not a thing a country absorbs";
            return false;
        }
        var held = campaign.ElapsedDays - subject.SubjectSinceDay;
        var requiredDays = integrated ? 0
            : wasReleasedByOverlord ? (type.AnnexAfterDays >= 0 ? Math.Min(type.AnnexAfterDays, 365) : 365)
            : type.AnnexAfterDays;
        if (held < requiredDays)
        {
            if (formatRefusal)
                refusal = $"{subject.Tag} has answered for {held / 365.0:0.0} year(s) of the " +
                          $"{requiredDays / 365.0:0.0} it takes";
            return false;
        }
        var maxLiberty = type.AnnexBelowLiberty > 0f ? type.AnnexBelowLiberty : 0.55f;
        if (subject.LibertyDesire > maxLiberty)
        {
            if (formatRefusal)
                refusal = $"{subject.Tag} wants out {subject.LibertyDesire:P0} of the way, and " +
                          $"{maxLiberty:P0} is as much as goes quietly";
            return false;
        }
        // A neighbour, or a country whose capital and coast are a strait away - the reach a
        // peace treaty has (PeaceShapeBridgeheadKm). Greece absorbed Latvia, Brazil Austria,
        // Indonesia Australia, Italy Czechia: a dependency anywhere became a province of its
        // overlord the day the years ran out. One across an ocean, or behind somebody else's
        // country with no coast to cross to, stays what it is.
        if (!PeaceShape.Near(campaign, overlord, subject))
        {
            if (formatRefusal)
                refusal = $"{subject.Tag} is too far from {overlord.Tag} to be taken in: no border, and no crossing of " +
                          $"{campaign.Defines.PeaceShapeBridgeheadKm:0} km or less from its coast to its capital";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Take it in. Every province it owns changes hands the ordinary way, so the regions
    /// the new border cuts are cut exactly as any other border change would cut them.
    /// </summary>
    public static bool Annex(Campaign campaign, Nation overlord, Nation subject, out string refusal)
    {
        if (!MayAnnex(campaign, overlord, subject, out refusal)) return false;
        var topology = campaign.ProvinceMap;
        if (topology is null) { refusal = "the map is not ready"; return false; }

        var taken = new List<int>();
        for (var province = 1; province <= topology.ProvinceCount; province++)
            if (topology.ProvinceToNation[province] == subject.MapIndex) taken.Add(province);

        var kind = SubjectCatalog.Of(subject.SubjectType)?.Name ?? subject.SubjectType;
        // A subject that has served its years and no longer wants out is written into its overlord the
        // way an integrated one is: by consent, with its treasury, debts, armies and fleets. It used to
        // count as a conquest - infamy, no acceptance, its armies left behind and a government in exile -
        // while the same subject integrated a week earlier joined as a friend.
        IntegrateSubject(campaign, overlord, subject, taken);
        campaign.MarkMapChanged();
        campaign.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"SUBJECT_ANNEX overlord={overlord.Tag} subject={subject.Tag} kind={kind} " +
            $"provinces={taken.Count} day={campaign.ElapsedDays}");
        return true;
    }

    // Both years of service and paid integration end here, including when a
    // weekly review completes the process without a button press.
    internal static void IntegrateSubject(Campaign c, Nation overlord, Nation subject, List<int> provinces)
    {
        var wasSubject = subject.AnswersTo(overlord.Id);
        PeacefulFormation.IntegratePartner(c, overlord, subject, combineCultures: false);
        if (!wasSubject || provinces.Count == 0 || !c.Fallen.Contains(subject.Id) ||
            subject.IsSubject || subject.Population != 0 || c.HasOwnedLand(subject)) return;
        foreach (var p in provinces)
            if (c.ProvinceMap.ProvinceToNation[p] != overlord.MapIndex || c.ProvinceController?[p] != overlord.MapIndex)
                return;
        c.Chronicle.RecordSubjectIntegration(c, overlord, subject);
    }

    /// <summary>
    /// What a subject wants this week, on a scale where one is "gone".
    ///
    /// Public because the interface has to be able to show it. A dependency the player
    /// cannot watch decaying is one that ends as a surprise, and a surprise is the one
    /// thing a mechanic about power should never be.
    /// </summary>
    public static float LibertyDesireOf(Campaign campaign, Nation subject)
    {
        var type = SubjectCatalog.Of(subject?.SubjectType);
        var overlord = OverlordOf(campaign, subject);
        if (type is null || overlord is null) return 0f;

        var weights = SubjectCatalog.Weights;
        var want = type.LibertyDesire;

        // How big it has grown against the country holding it - or how big the whole conspiracy
        // of subjects is when they have bound themselves together in a secret liberty pact.
        var theirs = Math.Max(1L, overlord.Population);
        var effectivePop = subject.Population;
        if (subject.SubjectConspiring)
        {
            var conspirators = 0;
            long pactPop = 0;
            foreach (var peer in campaign.Nations)
            {
                if (!peer.AnswersTo(overlord.Id) || !peer.SubjectConspiring) continue;
                conspirators++;
                pactPop += Math.Max(0L, peer.Population);
            }
            if (conspirators >= 2)
            {
                effectivePop = Math.Max(effectivePop, pactPop);
                want += Math.Min(0.28f, 0.10f + (conspirators - 1) * 0.06f);
            }
        }
        want += M.Clamp01(effectivePop / (float)theirs) * weights.SizePull;

        // Whether that country can govern itself.
        want += (1f - M.Clamp01(overlord.Stability)) * weights.OverlordInstabilityPull;

        // And whether it is busy.
        var civilWar = false;
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (war.Ended || !war.Involves(overlord.Id)) continue;
            want += weights.OverlordAtWarPull;
            if (war.CivilConflict) civilWar = true;
            break;
        }
        if (civilWar) want += weights.OverlordAtWarPull * 1.25f;
        if (campaign.FeatureEnabled("public_debt") && overlord.DebtCondition >= DebtCondition.Default)
            want += weights.OverlordInstabilityPull * 0.65f;
        if (overlord.ImperialOverstretch > 0.05f)
            want += overlord.ImperialOverstretch * 0.35f;
        // Integration chafes while it is new and binds once it is done: the resentment fades with
        // the work, and what has been built - offices, roads, a shared budget - holds the subject
        // even when the integration is paused.
        var integrated = M.Clamp01(subject.SubjectIntegrationProgress);
        if (subject.SubjectIntegrating)
            want += weights.IntegrationPull * (1f - integrated);
        want -= weights.IntegrationHold * integrated;

        // Foreign powers actively agitating or sponsoring this subject's independence.
        if (subject.SubjectForeignBackers.Count > 0)
        {
            var backerBoost = 0f;
            foreach (var backerId in subject.SubjectForeignBackers)
            {
                var backer = campaign.NationById(backerId);
                if (backer is null || backer.Id == overlord.Id || backer.IsSubject || !campaign.HasOwnedLand(backer)) continue;
                var weight = M.Clamp(backer.Population / (float)theirs, 0.25f, 1.5f);
                backerBoost += 0.18f + 0.08f * weight;
            }
            want += Math.Min(0.55f, backerBoost);
        }

        // Against all of which: being small and held by something enormous is an argument.
        var ratio = effectivePop <= 0 ? 1f : M.Clamp01(effectivePop / (float)theirs);
        want -= (1f - ratio) * weights.OverlordStrengthHold;
        if (SubjectConsent.Active(campaign)) want = SubjectConsent.Adjust(campaign, overlord, subject, want);
        want += subject.SubjectLibertyModifier;
        // Foreign sway (II.3.4): the overlord's stake holds a subject, the rivals' stakes stir it.
        want += ForeignSway.LibertyTerm(campaign, subject, overlord);

        return Math.Max(0f, want);
    }

    internal static bool HistoricalReviews(Campaign c) =>
        c.Defines.HistoricalSubjectReviewDays > 0 && EstateCouncil.BeforeMassPolitics(c);

    // One review week per overlord per interval. Subjects from a bookmark can
    // all reach their tenure on the same day. No saved timer or RNG is needed.
    internal static bool ReviewDue(Campaign c, Nation senior)
    {
        long weeks = (c.Defines.HistoricalSubjectReviewDays + 6L) / 7L;
        return weeks > 0 && c.ElapsedDays / 7 % weeks == (uint)senior.Id % weeks;
    }

    // AI policy only. The same legal requirements (especially player consent)
    // still apply to the transaction. A union inherits the junior's debts too.
    internal static bool CanAbsorb(Campaign c, Nation senior, Nation local, float weeklyCost = 0f)
    {
        if (senior.ImperialOverstretch >= c.Defines.AiReleaseOverstretchThreshold ||
            senior.Stability < .48f || local.SubjectConspiring ||
            SubjectConsent.Local(c, senior, local) < .48f ||
            AiFiscalPolicy.AtWar(c, senior) || AiFiscalPolicy.AtWar(c, local)) return false;
        if (c.FeatureEnabled("public_debt") && (senior.DebtCondition >= DebtCondition.Default ||
            local.DebtCondition >= DebtCondition.Default ||
            local.DebtArrears + local.PaymentArrears > MathF.Max(.000001f, local.Gdp * .0000001f))) return false;
        var fiscal = AiFiscalPolicy.Assess(c, senior, c.Defines.AiTreasuryFloor);
        return fiscal.CanSpend && fiscal.DiscretionaryCash >= weeklyCost;
    }

    /// <summary>The weekday (`ElapsedDays % 7`) tribute, the levy and integration are settled on.</summary>
    public const int WeeklySlot = 2;

    /// <summary>The whole pass with the week's accounts settled now, whatever day it is.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign, weekNow: true)) { }
    }

    /// <summary>
    /// The day's call, yielded between subjects.
    ///
    /// The accounts - tribute, the levy of men, integration's progress and its price - are written as a
    /// week's figures and settled on <see cref="WeeklySlot"/> only; until December 2026 they ran every
    /// day, seven times over, and a computer overlord swallowed a client in five weeks. The temper of a
    /// subject (the drift towards leaving, conspiracy, sabotage, rising) still moves daily on purpose:
    /// it was balanced that way, and slowed to a week it lets a rival's monthly money outlast it -
    /// measured, the United States lost Puerto Rico and the Virgin Islands inside a year.
    /// </summary>
    public static IEnumerable<int> TickStages(Campaign campaign, bool weekNow = false)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(SubjectSystem))) yield break;
        if (campaign is null) yield break;

        // Collected before anything is changed, because a subject that breaks free inside
        // the loop would otherwise be walked over while the list it is in is being edited.
        var leaving = new List<Nation>();
        var absorbing = new List<Nation>();

        var week = weekNow || campaign.ElapsedDays % 7 == WeeklySlot;
        var reviewed = week && HistoricalReviews(campaign) ? new HashSet<int>() : null;
        // The figures shown are the last week's, so they stand until the next.
        if (week)
            foreach (var nation in campaign.Nations)
            {
                nation.TributePaidWeekly = 0f;
                nation.TributeTakenWeekly = 0f;
            }
        yield return 0;

        var tick = 0;
        var activeSubjects = 0;
        foreach (var subject in campaign.Nations)
        {
            if (++tick % 32 == 0 || Campaign.StageOverdue()) yield return 0;
            if (!subject.IsSubject) continue;
            // Older saves can still list a landless administration. End its obligations
            // before a tribute, integration payment or independence war can be triggered.
            if (EndAnnexedDependency(campaign, subject)) continue;
            if (activeSubjects++ > 0) yield return 0;
            var type = SubjectCatalog.Of(subject.SubjectType);
            var overlord = campaign.NationById(subject.OverlordId);
            if (type is null || overlord is null)
            {
                // The overlord is gone, or the kind was removed by a mod between saves.
                // Either way this country answers to nobody now.
                leaving.Add(subject);
                continue;
            }

            // Tribute is taken from what the subject actually raised, not from what it has.
            // A dependency that is not earning does not pay, which is what makes holding a
            // ruined country a cost rather than a windfall.
            var tribute = !week || subject.SubjectTributeHolidayUntilDay > campaign.ElapsedDays
                ? 0f
                : Math.Max(0f, subject.WeeklyTaxIncome) * type.Tribute;
            if (tribute > 0f && SubjectConsent.Active(campaign))
                tribute = MathF.Min(tribute, MathF.Max(0f, subject.Treasury));
            if (tribute > 0f)
            {
                { var ledgerBefore = subject.Treasury; subject.Treasury -= tribute; MoneyLedger.Book(subject, MoneyFlow.Tribute, subject.Treasury - ledgerBefore); }
                { var ledgerBefore = overlord.Treasury; overlord.Treasury += tribute; MoneyLedger.Book(overlord, MoneyFlow.Tribute, overlord.Treasury - ledgerBefore); }
                subject.TributePaidWeekly += tribute;
                overlord.TributeTakenWeekly += tribute;
            }

            if (type.SharesOverlordPolitics &&
                (subject.Government != overlord.Government || subject.Ideology != overlord.Ideology))
            {
                PoliticsCore.SetRegime(campaign, subject, overlord.Government, overlord.Ideology, RegimeCause.Overlord, overlord.Id);
                subject.PoliticsChangedDay = campaign.ElapsedDays;
            }

            var levy = week ? Math.Max(0f, subject.ManpowerReserve) * type.Manpower * 0.01f : 0f;
            if (levy > 0f)
            {
                subject.ManpowerReserve -= levy;
                overlord.ManpowerReserve += levy;
            }

            // And what it thinks about all that.
            bool review = reviewed is null || (!reviewed.Contains(overlord.Id) && ReviewDue(campaign, overlord));
            bool integrating = subject.SubjectIntegrating;
            using (SimProfiler.Measure("  sub:week"))
                SubjectInteractions.TickSubjectWeek(campaign, overlord, subject, week, review);
            if (reviewed is not null && (!subject.IsSubject || !integrating && subject.SubjectIntegrating))
                reviewed.Add(overlord.Id);
            if (!subject.IsSubject) continue;
            // In its grace period a subject does not start wanting out - and what agitation
            // stirred up settles back towards the kind's own level rather than staying for
            // twenty years, which is what let foreign money build a rebellion out of nothing.
            if (campaign.ElapsedDays - subject.SubjectSinceDay < type.GraceDays)
            {
                if (subject.LibertyDesire > type.LibertyDesire)
                    subject.LibertyDesire = Math.Max(type.LibertyDesire, subject.LibertyDesire - SubjectCatalog.Weights.DriftPerWeek);
                continue;
            }
            var compact = SubjectConsent.Active(campaign);
            if (compact && !week) continue;
            if (compact && subject.SubjectConspiring && subject.LibertyDesire < .40f &&
                !SubjectConsent.Ready(campaign, overlord, subject)) subject.SubjectConspiring = false;
            var want = LibertyDesireOf(campaign, subject);
            var weights = SubjectCatalog.Weights;
            var drift = weights.DriftPerWeek * (subject.SubjectConspiring || subject.SubjectForeignBackers.Count > 0 ? 1.6f : 1f);
            subject.LibertyDesire = want > subject.LibertyDesire
                ? Math.Min(want, subject.LibertyDesire + drift)
                : Math.Max(want, subject.LibertyDesire - weights.DriftPerWeek);

            var breakAt = weights.BreakAt + weights.BreakJitter *
                (2f * Escalation.Roll(campaign.Seed, subject.Id, overlord.Id, 0, 0xB7E) - 1f);
            // A subject integrated to the end is governed as part of the country: it does not
            // drift out of it in a bad month. It can still rise in arms (a conspiracy or a foreign
            // backer turns leaving into a war, below), but a quiet "breaks free amid the crisis of
            // the metropolis" a week before the annexation is signed is not something it can do.
            var bound = subject.SubjectIntegrationProgress >= 0.999f &&
                        !subject.SubjectConspiring && subject.SubjectForeignBackers.Count == 0;
            if (subject.LibertyDesire >= breakAt && !bound && (!compact || want >= breakAt))
            {
                leaving.Add(subject);
                continue;
            }

            // And the other ending. A country steering itself decides this for itself; the
            // rest take the option when they have it and the subject is small enough that
            // taking it is a formality rather than a decision.
            // Every person's country, not only the one this machine looks through: in a network game
            // campaign.Player differs from machine to machine, and the computer took the decision for
            // the other players.
            if (overlord.IsHuman) continue;
            var wasReleased = subject.ReleasedFromId == overlord.Id || subject.SecededFromId == overlord.Id;
            var sizeCap = wasReleased ? Math.Max(weights.AnnexSizeLimit, 0.55f) : weights.AnnexSizeLimit;
            if (subject.Population > overlord.Population * sizeCap) continue;
            if (reviewed is not null && (!review || reviewed.Contains(overlord.Id) ||
                subject.SubjectIntegrating || !CanAbsorb(campaign, overlord, subject))) continue;
            if (MayAnnexQuiet(campaign, overlord, subject))
            {
                absorbing.Add(subject);
                reviewed?.Add(overlord.Id);
            }
        }
        yield return 0;

        foreach (var subject in leaving)
        {
            if (!subject.IsSubject) continue;
            var overlord = campaign.NationById(subject.OverlordId);
            // A subject somebody plays walks out without a war: a war of independence is theirs to declare.
            if (overlord is not null && (subject.SubjectConspiring || subject.SubjectForeignBackers.Count > 0) &&
                !SubjectInteractions.PlayedSubject(campaign, subject))
            {
                using (SimProfiler.Measure("  sub:rebel"))
                    SubjectInteractions.TriggerSubjectRebellion(campaign, overlord, subject);
                yield return 0;
                continue;
            }
            var overlordId = subject.OverlordId;
            using (SimProfiler.Measure("  sub:release"))
                Release(campaign, subject, broke: true);
            if (overlordId >= 0) campaign.Chronicle.Record(campaign, "subject_broke_free", subject.Id, overlordId);
            yield return 0;
        }
        foreach (var subject in absorbing)
        {
            var overlord = campaign.NationById(subject.OverlordId);
            if (overlord is not null)
                using (SimProfiler.Measure("  sub:annex"))
                    Annex(campaign, overlord, subject, out _);
            yield return 0;
        }
        using (var release = CountryRelease.TickAiStages(campaign).GetEnumerator())
        {
            while (true)
            {
                bool more;
                using (SimProfiler.Measure("  sub:country_release")) more = release.MoveNext();
                if (!more) break;
                yield return 0;
            }
        }
    }
}
