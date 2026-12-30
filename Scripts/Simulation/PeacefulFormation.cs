using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// What became of a peaceful request between two countries - a union proposed, a merger, an accession
/// offered, a request to be taken under another's wing: refused before it could be put (the reason says
/// why), put to a player and waiting on their desk, declined by a government nobody plays, or done.
/// </summary>
public enum UnionAnswer { Refused, Asked, Declined, Accepted }

/// <summary>Accession is a treaty before it is a border change. Consent is stored in the
/// existing saved cooldown ledger, and expires: an invitation is not a permanent claim.</summary>
public static partial class PeacefulFormation
{
    public static string ConsentKey(int founder, string formable) => "union_consent/" + founder + "/" + formable;
    private static string OfferKey(int founder, string formable) => "union_offer/" + founder + "/" + formable;

    private static readonly HashSet<int> EmptyIntSet = new();

    public static int[] Territory(Campaign campaign, FormableNation definition)
    {
        if (campaign?.ProvinceMap is null || definition is null) return Array.Empty<int>();
        var cache = campaign.Caches.PeacefulFormation;
        lock (cache.TerritoryGate)
            return TerritoryUnlocked(campaign, cache, definition);
    }

    /// <summary>
    /// Scratch for building a definition's set of provinces. Kept per thread because the gate
    /// above serialises the build: the set holds a few thousand ints and it used to be allocated
    /// afresh for every definition on every change of the region layout, which measured as
    /// 6,4 MB of garbage over twelve days for numbers that are discarded the moment the array is
    /// published. The array itself is still fresh, because a caller keeps it.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _territoryScratch;

    private static int[] TerritoryUnlocked(Campaign campaign, CampaignCaches.PeacefulFormationCache cache, FormableNation definition)
    {
        var map = campaign.ProvinceMap;
        if (!ReferenceEquals(cache.TerritoryMap, map))
        {
            cache.TerritoryMap = map;
            cache.TerritoryRegionLayoutRevision = campaign.RegionLayoutRevision;
            cache.TerritoryStateCount = campaign.States.Count;
            cache.StaticTerritory.Clear();
            cache.StaticLandTerritory.Clear();
            cache.Territory.Clear();
            cache.LandTerritory.Clear();
        }
        else if (cache.TerritoryRegionLayoutRevision != campaign.RegionLayoutRevision ||
                 cache.TerritoryStateCount != campaign.States.Count)
        {
            cache.TerritoryRegionLayoutRevision = campaign.RegionLayoutRevision;
            cache.TerritoryStateCount = campaign.States.Count;
            cache.Territory.Clear();
            cache.LandTerritory.Clear();
        }

        // Definitions with no RequiredRegions depend ONLY on constant RequiredProvinces + RequiredTags
        // (authored scenario territories) — never invalidated by peace treaties or state partitions!
        var isStatic = definition.RequiredRegions.Length == 0;
        var dict = isStatic ? cache.StaticTerritory : cache.Territory;
        if (dict.TryGetValue(definition.Id, out var cached)) return cached;

        var set = _territoryScratch ??= new HashSet<int>();
        set.Clear();
        foreach (var p in definition.RequiredProvinces) set.Add(p);
        if (!isStatic)
            foreach (var p in RegionProvinces(campaign, definition)) set.Add(p);
        foreach (var tag in definition.RequiredTags)
        {
            var provinces = ScenarioWorld.BookmarkProvinces(campaign, tag);
            foreach (var p in provinces) set.Add(p);
        }
        var result = set.ToArray();
        dict[definition.Id] = result;
        return result;
    }

    internal static HashSet<int> LandTerritory(Campaign campaign, FormableNation definition)
    {
        if (campaign?.ProvinceMap is null || definition is null) return EmptyIntSet;
        var cache = campaign.Caches.PeacefulFormation;
        lock (cache.TerritoryGate)
        {
            var territory = TerritoryUnlocked(campaign, cache, definition);
            var isStatic = definition.RequiredRegions.Length == 0;
            var landDict = isStatic ? cache.StaticLandTerritory : cache.LandTerritory;
            if (landDict.TryGetValue(definition.Id, out var cached)) return cached;
            var map = campaign.ProvinceMap;
            var land = new HashSet<int>();
            for (var i = 0; i < territory.Length; i++)
            {
                var p = territory[i];
                if (p > 0 && p <= map.ProvinceCount && !map.WaterByProvince[p]) land.Add(p);
            }
            landDict[definition.Id] = land;
            return land;
        }
    }

    /// <summary>The provinces of a formable's named regions, and of the pieces a border has
    /// since cut out of them.</summary>
    public static IEnumerable<int> RegionProvinces(Campaign campaign, FormableNation definition) =>
        RegionProvinceList(campaign, definition);

    /// <summary>
    /// The same answer, worked out once per region layout instead of once per question.
    ///
    /// Evaluating one foundation asks for it, every candidate partner's refusal asks for it, and
    /// each answer walked every province in the world and built two sets of regions. Keyed on
    /// <see cref="Campaign.RegionLayoutRevision"/> and <see cref="Campaign.States"/> count so
    /// ordinary peace treaties never flush unchanged region shapes.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _regionNamedScratch;
    [ThreadStatic] private static HashSet<int> _regionWantedScratch;
    [ThreadStatic] private static List<int> _regionProvincesScratch;

    private static int[] RegionProvinceList(Campaign campaign, FormableNation definition)
    {
        if (definition is null || campaign?.ProvinceMap is null || definition.RequiredRegions.Length == 0)
            return Array.Empty<int>();
        var cache = campaign.Caches.PeacefulFormation;
        lock (cache.RegionGate)
        {
            var map = campaign.ProvinceMap;
            if (!ReferenceEquals(cache.RegionMap, map) ||
                cache.RegionLayoutRevision != campaign.RegionLayoutRevision ||
                cache.RegionStateCount != campaign.States.Count)
            {
                cache.RegionMap = map;
                cache.RegionLayoutRevision = campaign.RegionLayoutRevision;
                cache.RegionStateCount = campaign.States.Count;
                cache.Regions.Clear();
            }
            if (cache.Regions.TryGetValue(definition.Id, out var cached)) return cached;
            var named = _regionNamedScratch ??= new HashSet<int>();
            named.Clear();
            var required = definition.RequiredRegions;
            var states = campaign.States;
            for (var si = 0; si < states.Count; si++)
            {
                var st = states[si];
                for (var ri = 0; ri < required.Length; ri++)
                {
                    if (string.Equals(st.Id, required[ri], StringComparison.OrdinalIgnoreCase))
                    {
                        named.Add(st.MapIndex);
                        break;
                    }
                }
            }
            var wanted = _regionWantedScratch ??= new HashSet<int>();
            wanted.Clear();
            for (var si = 0; si < states.Count; si++)
            {
                var st = states[si];
                if (named.Contains(st.MapIndex) || named.Contains(st.ParentMapIndex))
                    wanted.Add(st.MapIndex);
            }
            var provinces = _regionProvincesScratch ??= new List<int>();
            provinces.Clear();
            for (var p = 1; p <= map.ProvinceCount; p++)
                if (wanted.Contains(map.ProvinceToState[p])) provinces.Add(p);
            var result = provinces.ToArray();
            provinces.Clear();
            named.Clear();
            wanted.Clear();
            cache.Regions[definition.Id] = result;
            return result;
        }
    }

    private static bool AtPeace(Campaign campaign, Nation nation)
    {
        var live = Warfare.LiveWars(campaign);
        for (var i = 0; i < live.Count; i++)
        {
            var w = live[i];
            if (!w.Ended && w.Involves(nation.Id)) return false;
        }
        return true;
    }

    // An observer watches; nobody sits at the country's desk to answer an invitation, so the
    // country answers it the way any government nobody plays would. Asked, it was handed a
    // window it could not see - and observer mode then took the first option, which signed
    // Spain into a Mexican union nobody had chosen.
    // The one test every peaceful request asks before it answers for a country: a person sits at
    // this desk, so the question goes on it instead of being answered by the computer.
    public static bool HumanControlled(Campaign campaign, Nation nation) =>
        campaign is not null && nation is not null &&
        (nation.IsHuman || nation.IsPlayer || campaign.HumanSeats.Contains(nation.Id)) && !campaign.NobodyPlays;

    public static bool Consented(Campaign campaign, Nation founder, Nation partner, FormableNation definition) =>
        definition.PeacefulAccession && partner.DecisionAvailableDay.Count > 0 &&
        partner.DecisionAvailableDay.TryGetValue(ConsentKey(founder.Id, definition.Id), out var until) &&
        until > campaign.ElapsedDays;

    public static bool Participates(Campaign campaign, Nation founder, Nation partner, FormableNation definition)
    {
        if (partner is null || partner.Id == founder.Id) return partner?.Id == founder.Id;
        if (!AtPeace(campaign, partner) || !FormableProclamationAi.EstablishedCountry(partner) || partner.Landless) return false;
        if (HumanControlled(campaign, partner))
            return campaign.HumanSeats.Count <= 1 && Consented(campaign, founder, partner, definition) &&
                   (!partner.IsSubject || OverlordFollows(campaign, founder, partner, definition));
        if (Consented(campaign, founder, partner, definition)) return !partner.IsSubject || OverlordFollows(campaign, founder, partner, definition);
        // A dependency follows its overlord: the founder's own, and those of a country that has signed
        // the accession treaty itself, go into the union with it - nobody asks them, as nobody asks a
        // satellite where its foreign policy goes. They used to need their own signature, or a liberty
        // desire under a quarter, and a sovereign's acceptance stalled on its own satellites. One already
        // ready to fight for its independence (UnionMaximumSubjectLiberty, by default the revolt
        // threshold) stays out; a person's country always answers for itself (above).
        return definition.SubjectIntegration && partner.IsSubject &&
               OverlordFollows(campaign, founder, partner, definition) &&
               partner.LibertyDesire < campaign.Defines.UnionMaximumSubjectLiberty;
    }

    /// <summary>Whether a subject's overlord is in the union: the founder itself, or a partner taking part.</summary>
    private static bool OverlordFollows(Campaign campaign, Nation founder, Nation subject, FormableNation definition)
    {
        if (subject.AnswersTo(founder.Id)) return true;
        // No foreign dependency is signed away by a government that is not itself joining.
        var overlord = campaign.NationById(subject.OverlordId);
        return overlord is not null && overlord.Id != subject.Id && Participates(campaign, founder, overlord, definition);
    }

    /// <summary>Related peoples make a proposal easier, but never replace consent.</summary>
    public static float CulturalAffinity(Nation founder, Nation partner)
    {
        var ours = DemographyCatalog.PrimaryCultures(founder.Tag);
        var theirs = DemographyCatalog.PrimaryCultures(partner.Tag);
        // Two handfuls of names: walked directly. This was three LINQ pipelines and a HashSet
        // built per pair, and it is asked once per candidate partner of every foundation.
        // By index: a foreach over the read-only list boxed an enumerator for every loop.
        for (var i = 0; i < ours.Count; i++)
        {
            var a = ours[i];
            for (var j = 0; j < theirs.Count; j++)
                if (string.Equals(a, theirs[j], StringComparison.OrdinalIgnoreCase)) return 1f;
        }
        for (var i = 0; i < ours.Count; i++)
        {
            var group = DemographyCatalog.Culture(ours[i])?.Group;
            if (string.IsNullOrWhiteSpace(group)) continue;
            for (var j = 0; j < theirs.Count; j++)
                if (string.Equals(DemographyCatalog.Culture(theirs[j])?.Group, group, StringComparison.OrdinalIgnoreCase)) return .5f;
        }
        return 0f;
    }

    public static float Willingness(Campaign campaign, Nation founder, Nation partner)
    {
        var relation = CampaignDiplomacy.Peek(campaign, founder.Id, partner.Id);
        return M.Clamp((relation?.Opinion ?? 0f) * campaign.Defines.UnionOpinionWeight + CulturalAffinity(founder, partner) * campaign.Defines.UnionCultureWeight +
            (relation?.Stance == DiplomaticStance.Allied ? campaign.Defines.UnionAllianceWeight : 0f) +
            (relation?.TradeAgreement == true ? campaign.Defines.UnionTradeAgreementWeight : 0f) +
            (founder.Government == partner.Government ? campaign.Defines.UnionGovernmentWeight : 0f) +
            (founder.Ideology == partner.Ideology ? campaign.Defines.UnionIdeologyWeight : 0f) +
            (partner.AnswersTo(founder.Id) ? (1f - partner.LibertyDesire) * campaign.Defines.UnionSubjectLoyaltyWeight : 0f) +
            (founder.Stability - campaign.Defines.UnionStabilityBaseline) * campaign.Defines.UnionStabilityWeight, 0f, 100f);
    }

    /// <param name="ignoreOfferCooldown">The partner offering accession itself: the founder's own recent
    /// invitation, which the partner may have turned down, does not stop the partner changing its mind.</param>
    public static string Refusal(Campaign campaign, Nation founder, Nation partner, FormableNation definition,
        bool ignoreOfferCooldown = false)
    {
        if (campaign is null || founder is null || partner is null || definition is null) return "Choose a founding country and a partner.";
        if (!definition.PeacefulAccession) return "This proclamation has no peaceful accession route.";
        if (!FormableNations.Eligible(campaign, founder, definition) || founder.Id == partner.Id || founder.IsSubject ||
            !FormableNations.CompatibleProclamation(founder, definition)) return "This country cannot lead the foundation.";
        if (campaign.ProvinceMap is null || campaign.ProvinceController is null) return "The territorial map is not ready yet.";
        if (!AtPeace(campaign, founder) || !AtPeace(campaign, partner)) return "Both countries must be at peace.";
        if (!FormableProclamationAi.EstablishedCountry(partner) || partner.Landless || (partner.IsSubject && !partner.AnswersTo(founder.Id)))
            return "The partner must control its own foreign policy.";
        if (HumanControlled(campaign, partner) && campaign.HumanSeats.Count > 1) return "Human-controlled countries cannot merge in multiplayer.";
        if (founder.Stability < definition.MinimumStability || partner.Stability < campaign.Defines.UnionMinimumPartnerStability)
            return "Both governments need a stable mandate.";
        if (!FormableNations.ReligionMandate(campaign, founder, definition))
            return "The founder lacks the required religious population mandate.";
        var map = campaign.ProvinceMap;
        var territory = Territory(campaign, definition);
        var ownsTerritory = false;
        for (var i = 0; i < territory.Length; i++)
        {
            var p = territory[i];
            if (p > 0 && p <= map.ProvinceCount && map.ProvinceToNation[p] == partner.MapIndex)
            {
                ownsTerritory = true;
                break;
            }
        }
        if (!ownsTerritory)
            return "The partner owns no territory required for this foundation.";
        if (Consented(campaign, founder, partner, definition)) return "The accession treaty is already signed.";
        for (var i = 0; i < campaign.PendingEvents.Count; i++)
        {
            var e = campaign.PendingEvents[i];
            if (e.NationId != partner.Id) continue;
            for (var oi = 0; oi < e.Options.Length; oi++)
            {
                var o = e.Options[oi];
                if (o.UnionFounderId == founder.Id && o.UnionFormableId == definition.Id)
                    return "The partner is considering the invitation.";
            }
        }
        if (!ignoreOfferCooldown && partner.DecisionAvailableDay.Count > 0 &&
            partner.DecisionAvailableDay.GetValueOrDefault(OfferKey(founder.Id, definition.Id)) > campaign.ElapsedDays)
            return "This partner was approached recently.";
        if ((CampaignDiplomacy.Peek(campaign, founder.Id, partner.Id)?.Opinion ?? 0f) < campaign.Defines.UnionMinimumOpinion)
            return Loc.Format("Relations must reach +{0:0} before accession talks.", campaign.Defines.UnionMinimumOpinion);
        return "";
    }

    public static bool Invite(Campaign campaign, Nation founder, Nation partner, FormableNation definition)
    {
        if (Refusal(campaign, founder, partner, definition).Length > 0) return false;
        partner.DecisionAvailableDay[OfferKey(founder.Id, definition.Id)] = campaign.ElapsedDays + Math.Max(1, campaign.Defines.UnionInvitationCooldownDays);
        if (!HumanControlled(campaign, partner))
        {
            if (Willingness(campaign, founder, partner) >= campaign.Defines.UnionAiAcceptance) return Accept(campaign, founder, partner, definition);
            campaign.Chronicle.Record(campaign, "accession_declined", partner.Id, founder.Id, subject: definition.Name);
            campaign.MarkStrategicChange();
            return false;
        }
        var id = campaign.PendingEvents.Count == 0 ? 1 : campaign.PendingEvents.Max(e => e.Id) + 1;
        campaign.PendingEvents.Add(new PendingCampaignEvent
        {
            Id = id, NationId = partner.Id, CreatedDay = campaign.ElapsedDays, ExpiresDay = campaign.ElapsedDays + Math.Max(1, campaign.Defines.UnionInvitationExpiryDays),
            Title = Loc.Format("Invitation to found {0}", Loc.Get(definition.Name)),
            Description = Loc.Format("{0} proposes a shared state. Consent lasts {1} days. Only declared foundation territory changes hands on proclamation; no land moves today.", founder.DisplayName, Math.Max(1, campaign.Defines.UnionConsentDays)),
            Options = new[]
            {
                new CampaignEventOption { Title = "Sign the accession treaty", Consequence = "Consent to join the declared foundation when it is proclaimed.", UnionFounderId = founder.Id, UnionFormableId = definition.Id },
                new CampaignEventOption { Title = "Retain our independence", Consequence = "No borders or institutions change." }
            }
        });
        campaign.MarkStrategicChange();
        return true;
    }

    public static bool Accept(Campaign campaign, Nation founder, Nation partner, FormableNation definition)
    {
        // Recheck irreversible facts when an old, saved invitation is answered.
        if (founder is null || partner is null || definition is null || !definition.PeacefulAccession ||
            !FormableNations.Eligible(campaign, founder, definition) || founder.IsSubject || founder.Id == partner.Id || !FormableNations.CompatibleProclamation(founder, definition) ||
            founder.Stability < definition.MinimumStability || partner.Stability < campaign.Defines.UnionMinimumPartnerStability ||
            !FormableNations.ReligionMandate(campaign, founder, definition) ||
            !AtPeace(campaign, founder) || !AtPeace(campaign, partner) ||
            (partner.IsSubject && !partner.AnswersTo(founder.Id)) || !FormableProclamationAi.EstablishedCountry(partner) || partner.Landless ||
            (HumanControlled(campaign, partner) && campaign.HumanSeats.Count > 1)) return false;
        if (campaign.ProvinceMap is null || !Territory(campaign, definition).Any(p => p > 0 && p <= campaign.ProvinceMap.ProvinceCount &&
            campaign.ProvinceMap.ProvinceToNation[p] == partner.MapIndex)) return false;
        partner.DecisionAvailableDay[ConsentKey(founder.Id, definition.Id)] = campaign.ElapsedDays + Math.Max(1, campaign.Defines.UnionConsentDays);
        campaign.Chronicle.Record(campaign, "accession_signed", partner.Id, founder.Id, subject: definition.Name);
        campaign.MarkStrategicChange();
        return true;
    }

    /// <summary>
    /// The union a country could ask to join: one another country may lead and has not proclaimed yet,
    /// open to peaceful accession, holding ground of both. The founder's own project first
    /// (Consolidation), then the one it holds most of. Null when there is none.
    /// </summary>
    public static FormableNation AccessionTarget(Campaign campaign, Nation partner, Nation founder)
    {
        if (campaign?.ProvinceMap is null || partner is null || founder is null || partner.Id == founder.Id ||
            !campaign.FeatureEnabled("formable_nations")) return null;
        FormableNation best = null;
        var bestShare = 0f;
        foreach (var definition in FormableNations.AvailableIn(campaign))
        {
            if (!definition.PeacefulAccession || !FormableNations.Eligible(campaign, founder, definition) ||
                !FormableNations.CompatibleProclamation(founder, definition) || Proclaimed(campaign, definition.Id)) continue;
            var (theirs, ours, total) = Holdings(campaign, definition, founder, partner);
            if (theirs == 0 || ours == 0 || total == 0) continue;
            var share = theirs / (float)total;
            if (string.Equals(founder.ConsolidationProject, definition.Id, StringComparison.OrdinalIgnoreCase)) share += 1f;
            if (best is not null && (share < bestShare || (share == bestShare &&
                string.CompareOrdinal(definition.Id, best.Id) >= 0))) continue;
            best = definition;
            bestShare = share;
        }
        return best;
    }

    private static bool Proclaimed(Campaign campaign, string definitionId)
    {
        foreach (var nation in campaign.Nations)
            if (string.Equals(nation.FormedNationId, definitionId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static (int Founder, int Partner, int Total) Holdings(Campaign campaign, FormableNation definition, Nation founder, Nation partner)
    {
        var map = campaign.ProvinceMap;
        int theirs = 0, ours = 0, total = 0;
        foreach (var p in Territory(campaign, definition))
        {
            if (p <= 0 || p > map.ProvinceCount || map.WaterByProvince[p]) continue;
            total++;
            var owner = map.ProvinceToNation[p];
            if (owner == founder.MapIndex) theirs++;
            else if (owner == partner.MapIndex) ours++;
        }
        return (theirs, ours, total);
    }

    /// <summary>
    /// Why this country cannot offer to join that founder's union, or empty. The same checks an
    /// invitation from the founder would have to pass - the partner's side is what is asked here - with
    /// two of the partner's own: an invitation already on its desk is answered there, and the founder's
    /// recent invitation does not stop it changing its mind.
    /// </summary>
    public static string AccessionOfferRefusal(Campaign campaign, Nation partner, Nation founder, FormableNation definition)
    {
        if (campaign is null || partner is null || founder is null || definition is null || partner.Id == founder.Id)
            return "Choose a country whose union you would join.";
        if (!campaign.FeatureEnabled("formable_nations")) return "Formable nations are disabled in this scenario.";
        if (Proclaimed(campaign, definition.Id)) return "This union has been proclaimed already.";
        foreach (var e in campaign.PendingEvents)
        {
            if (e.NationId != partner.Id || e.ExpiresDay <= campaign.ElapsedDays) continue;
            foreach (var o in e.Options)
                if (o.UnionFounderId == founder.Id && o.UnionFormableId == definition.Id)
                    return "Their invitation is already waiting for an answer; answer it there.";
        }
        return Refusal(campaign, founder, partner, definition, ignoreOfferCooldown: true);
    }

    /// <summary>
    /// A country asks to join another's union: it signs the accession treaty exactly as it would sign one
    /// it had been invited to (<see cref="Accept"/>), and the consent counts when the founder proclaims.
    /// A founder nobody plays needs no answer - it weighs the signature when it decides to proclaim; a
    /// founder somebody plays is told.
    /// </summary>
    public static UnionAnswer OfferAccession(Campaign campaign, Nation partner, Nation founder, FormableNation definition,
        out string result)
    {
        var refusal = AccessionOfferRefusal(campaign, partner, founder, definition);
        if (refusal.Length > 0) { result = Loc.Get(refusal); return UnionAnswer.Refused; }
        if (!Accept(campaign, founder, partner, definition))
        {
            result = Loc.Get("The accession treaty could not be signed.");
            return UnionAnswer.Refused;
        }
        if (HumanControlled(campaign, founder)) TellFounder(campaign, founder, partner, definition);
        DiagnosticLogs.Write("simulation",
            $"ACCESSION_OFFERED by={partner.Tag} to={founder.Tag} union={definition.Id} day={campaign.ElapsedDays}");
        result = Loc.Format("The accession treaty for {0} is signed: it counts when {1} proclaims it, for {2} days.",
            Loc.Get(definition.Name), founder.DisplayName, Math.Max(1, campaign.Defines.UnionConsentDays));
        return UnionAnswer.Accepted;
    }

    private static void TellFounder(Campaign campaign, Nation founder, Nation partner, FormableNation definition)
    {
        var id = campaign.PendingEvents.Count == 0 ? 1 : campaign.PendingEvents.Max(e => e.Id) + 1;
        campaign.PendingEvents.Add(new PendingCampaignEvent
        {
            Id = id, NationId = founder.Id, CreatedDay = campaign.ElapsedDays,
            ExpiresDay = campaign.ElapsedDays + Math.Max(1, campaign.Defines.UnionInvitationExpiryDays),
            Title = Loc.Format("{0} asks to join {1}", partner.DisplayName, Loc.Get(definition.Name)),
            Description = Loc.Format("{0} has signed the accession treaty for {1}. Its consent lasts {2} days: proclaim the union in that time and its share of the territory joins it.",
                partner.DisplayName, Loc.Get(definition.Name), Math.Max(1, campaign.Defines.UnionConsentDays)),
            Options = new[]
            {
                new CampaignEventOption { Title = "Noted", Consequence = "Nothing changes until the union is proclaimed." }
            }
        });
        campaign.MarkStrategicChange();
    }

    public static void Integrate(Campaign campaign, Nation founder, FormableNation definition)
    {
        var map = campaign.ProvinceMap;
        // Some restorations need only half of their historical homeland. Proclaiming one
        // is not permission to acquire the remainder from an unconsenting neighbour.
        var participating = campaign.Nations.Where(n => n.Id != founder.Id && Participates(campaign, founder, n, definition))
            .Select(n => n.MapIndex).ToHashSet();
        var provinces = Territory(campaign, definition).Where(p => p > 0 && p <= map.ProvinceCount &&
            p < campaign.ProvinceController.Length && participating.Contains(map.ProvinceToNation[p]) &&
            campaign.ProvinceController[p] == map.ProvinceToNation[p] &&
            !map.WaterByProvince[p]).ToArray();
        if (provinces.Length == 0) return;
        var partners = provinces.Select(p => map.ProvinceToNation[p]).Distinct()
            .Select(index => campaign.Nations.Find(n => n.MapIndex == index)).Where(n => n is not null).ToArray();
        var populations = partners.ToDictionary(n => n.Id, n => campaign.StatesOf(n).Sum(s => s.Population));
        // Convert legacy shares against each original economy, not the enlarged one.
        ProductionProgramme.MigrateLegacy(founder, ProductionProgramme.Allocate(campaign, founder));
        foreach (var partner in partners)
            ProductionProgramme.MigrateLegacy(partner, ProductionProgramme.Allocate(campaign, partner));
        var rawAnnual = founder.Gdp / MathF.Max(.0001f, founder.OutputScale);
        StatePartition.Annex(campaign, provinces, founder, asConquest: false, byConsent: true);
        foreach (var partner in partners)
        {
            var remaining = campaign.StatesOf(partner).Sum(s => s.Population);
            var share = populations[partner.Id] > 0 ? M.Clamp01(1f - remaining / (float)populations[partner.Id]) : 0f;
            var gdp = partner.Gdp * share;
            rawAnnual += gdp / MathF.Max(.0001f, partner.OutputScale);
            founder.Gdp += gdp;
            partner.Gdp -= gdp;
            partner.Population = remaining;
            if (campaign.StatesOf(partner).Length > 0) continue;
            // Joining is not defeat. Keep people, savings, equipment, training and research.
            // The former government signed its accession, rather than fleeing a conquest.
            // Retain its homeland titles for future organic separatism, but do not create
            // a government in exile on the very next MovementFall pass.
            SovereignFinance.MergeAccounts(campaign, founder, partner);
            LandlessFinance.Retire(campaign, partner);
            founder.ManpowerReserve += partner.ManpowerReserve; partner.ManpowerReserve = 0;
            founder.ConvertedCivilianUnits = (int)Math.Min(int.MaxValue, (long)founder.ConvertedCivilianUnits + partner.ConvertedCivilianUnits);
            foreach (var line in partner.ProductionLines.Where(l => l is not null))
            {
                var existing = founder.ProductionLines.Find(l => l is not null && l.Good == line.Good);
                if (existing is null) founder.ProductionLines.Add(new ProductionLine { Good = line.Good, Units = line.Units });
                else existing.Units = (int)Math.Min(int.MaxValue, (long)existing.Units + line.Units);
            }
            partner.ProductionLines.Clear(); partner.ConvertedCivilianUnits = 0;
            foreach (var culture in DemographyCatalog.PrimaryCultures(founder.Tag).Concat(partner.FoundedCultures)
                         .Concat(DemographyCatalog.PrimaryCultures(partner.Tag)))
                if (!founder.FoundedCultures.Contains(culture, StringComparer.OrdinalIgnoreCase)) founder.FoundedCultures.Add(culture);
            InheritResearch(founder, partner);
            foreach (var army in campaign.Armies.Where(a => a.NationId == partner.Id)) army.NationId = founder.Id;
            foreach (var group in campaign.ArmyGroups.Where(a => a.NationId == partner.Id)) group.NationId = founder.Id;
            foreach (var line in campaign.FrontLines.Where(a => a.NationId == partner.Id))
            { line.NationId = founder.Id; line.BorderRevision = int.MinValue; line.PostsDay = int.MinValue; }
            foreach (var fleet in campaign.Fleets.Where(a => a.NationId == partner.Id)) fleet.NationId = founder.Id;
            foreach (var unit in campaign.SupportFormations.Where(a => a.NationId == partner.Id)) unit.NationId = founder.Id;
            foreach (var order in campaign.SupportOrders.Where(a => a.NationId == partner.Id)) order.NationId = founder.Id;
            foreach (var order in campaign.Recruitment.Where(a => a.NationId == partner.Id)) order.NationId = founder.Id;
            foreach (var project in campaign.Construction.Where(a => a.NationId == partner.Id)) project.NationId = founder.Id; campaign.Construction.Touch();
            foreach (var child in campaign.Nations.Where(n => n.AnswersTo(partner.Id))) SubjectPolitics.Reparent(campaign, child, founder.Id);
            SubjectSystem.Release(campaign, partner);
            partner.CapitalStateMapIndex = 0; partner.CapitalProvinceId = 0;
            partner.GovernmentSeatProvinceId = 0;
            if (HumanControlled(campaign, partner)) campaign.HandSeatOver(partner.Id, founder.Id);
        }
        founder.Population = campaign.StatesOf(founder).Sum(s => s.Population);
        if (founder.FoundedCultures.Count > 0) DemographyCatalog.Declare(founder.Tag, founder.FoundedCultures);
        if (rawAnnual > .0001f) founder.OutputScale = founder.Gdp / rawAnnual;
        var allocation = ProductionProgramme.Allocate(campaign, founder);
        founder.ArmsFocus = allocation.RawCivilian == 0 ? 0 : allocation.Converted / (float)allocation.RawCivilian;
        campaign.LocateCapitals(preserveExisting: true);
        SupportCore.IndexReach(campaign);
        campaign.MarkStrategicChange();
    }

    private static void InheritResearch(Nation founder, Nation partner)
    {
        var known = founder.Technologies.Count;
        foreach (var technology in partner.Technologies)
            if (!founder.Technologies.Contains(technology)) founder.Technologies.Add(technology);
        // A warmed modifier total otherwise overlooks the inherited technology
        // until its next unrelated rebuild. Progress alone grants no bonus.
        if (founder.Technologies.Count != known) NationalModifiers.Invalidate(founder);
        foreach (var progress in partner.ResearchProgress)
            founder.ResearchProgress[progress.Key] = Math.Max(founder.ResearchProgress.GetValueOrDefault(progress.Key), progress.Value);
    }

    // SimBench checks a seceding country's entire handover before its former regions
    // change again. With no observer implementation in the game this call is erased.
    static partial void ObserveIntegration(Campaign campaign, Nation founder, Nation partner, IReadOnlyList<int> provinces);

    /// <summary>Direct bilateral integration of a partner state (e.g. cultural shard or consented merger).</summary>
    public static void IntegratePartner(Campaign campaign, Nation founder, Nation partner, bool transferPlayerSeat = true,
        bool combineCultures = true)
    {
        if (campaign is null || founder is null || partner is null || founder.Id == partner.Id) return;
        var map = campaign.ProvinceMap;
        List<int> provinces = null;
        if (map is not null)
        {
            provinces = new List<int>();
            for (var p = 1; p <= map.ProvinceCount; p++)
            {
                if (map.ProvinceToNation[p] == partner.MapIndex && !map.WaterByProvince[p])
                    provinces.Add(p);
            }
            if (provinces.Count > 0)
                StatePartition.Annex(campaign, provinces, founder, asConquest: false, byConsent: true);
        }

        ProductionProgramme.MigrateLegacy(founder, ProductionProgramme.Allocate(campaign, founder));
        ProductionProgramme.MigrateLegacy(partner, ProductionProgramme.Allocate(campaign, partner));

        var rawAnnual = founder.Gdp / MathF.Max(.0001f, founder.OutputScale);
        var gdp = partner.Gdp;
        rawAnnual += gdp / MathF.Max(.0001f, partner.OutputScale);
        founder.Gdp += gdp;
        partner.Gdp = 0;
        partner.Population = 0;

        SovereignFinance.MergeAccounts(campaign, founder, partner);
        LandlessFinance.Retire(campaign, partner);
        founder.ManpowerReserve += partner.ManpowerReserve; partner.ManpowerReserve = 0;
        founder.ConvertedCivilianUnits = (int)Math.Min(int.MaxValue, (long)founder.ConvertedCivilianUnits + partner.ConvertedCivilianUnits);
        foreach (var line in partner.ProductionLines.Where(l => l is not null))
        {
            var existing = founder.ProductionLines.Find(l => l is not null && l.Good == line.Good);
            if (existing is null) founder.ProductionLines.Add(new ProductionLine { Good = line.Good, Units = line.Units });
            else existing.Units = (int)Math.Min(int.MaxValue, (long)existing.Units + line.Units);
        }
        partner.ProductionLines.Clear(); partner.ConvertedCivilianUnits = 0;
        if (combineCultures)
            foreach (var culture in DemographyCatalog.PrimaryCultures(founder.Tag).Concat(partner.FoundedCultures)
                         .Concat(DemographyCatalog.PrimaryCultures(partner.Tag)))
                if (!founder.FoundedCultures.Contains(culture, StringComparer.OrdinalIgnoreCase)) founder.FoundedCultures.Add(culture);
        InheritResearch(founder, partner);
        foreach (var army in campaign.Armies.Where(a => a.NationId == partner.Id)) army.NationId = founder.Id;
        foreach (var group in campaign.ArmyGroups.Where(a => a.NationId == partner.Id)) group.NationId = founder.Id;
        foreach (var line in campaign.FrontLines.Where(a => a.NationId == partner.Id))
        { line.NationId = founder.Id; line.BorderRevision = int.MinValue; line.PostsDay = int.MinValue; }
        foreach (var fleet in campaign.Fleets.Where(a => a.NationId == partner.Id)) fleet.NationId = founder.Id;
        foreach (var unit in campaign.SupportFormations.Where(a => a.NationId == partner.Id)) unit.NationId = founder.Id;
        foreach (var order in campaign.SupportOrders.Where(a => a.NationId == partner.Id)) order.NationId = founder.Id;
        foreach (var order in campaign.Recruitment.Where(a => a.NationId == partner.Id)) order.NationId = founder.Id;
        foreach (var project in campaign.Construction.Where(a => a.NationId == partner.Id)) project.NationId = founder.Id; campaign.Construction.Touch();
        foreach (var child in campaign.Nations.Where(n => n.AnswersTo(partner.Id))) SubjectPolitics.Reparent(campaign, child, founder.Id);
        SubjectSystem.Release(campaign, partner);
        partner.CapitalStateMapIndex = 0; partner.CapitalProvinceId = 0;
        partner.GovernmentSeatProvinceId = 0;
        if (partner.IsHuman && transferPlayerSeat) campaign.HandSeatOver(partner.Id, founder.Id);

        founder.Population = campaign.StatesOf(founder).Sum(s => s.Population);
        if (founder.FoundedCultures.Count > 0) DemographyCatalog.Declare(founder.Tag, founder.FoundedCultures);
        if (rawAnnual > .0001f) founder.OutputScale = founder.Gdp / rawAnnual;
        var allocation = ProductionProgramme.Allocate(campaign, founder);
        founder.ArmsFocus = allocation.RawCivilian == 0 ? 0 : allocation.Converted / (float)allocation.RawCivilian;
        campaign.LocateCapitals(preserveExisting: true);
        SupportCore.IndexReach(campaign);
        campaign.MarkStrategicChange();
        ObserveIntegration(campaign, founder, partner, provinces);
    }
}

public sealed class InviteFormationCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int PartnerId { get; init; }
    public string FormableId { get; init; } = "";
    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        PeacefulFormation.Invite(campaign, campaign.NationById(IssuerId),
            campaign.NationById(PartnerId), FormableNations.Find(FormableId));
    }
}

/// <summary>
/// Ask to join another country's union (PeacefulFormation.OfferAccession): the issuer signs the
/// accession treaty for the founder's formable, the way it would sign one it had been invited to.
/// </summary>
public sealed class OfferAccessionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int FounderId { get; init; }
    public string FormableId { get; init; } = "";
    public UnionAnswer Answer { get; private set; } = UnionAnswer.Refused;
    public string Result { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Answer = PeacefulFormation.OfferAccession(campaign, campaign.NationById(IssuerId), campaign.NationById(FounderId),
            FormableNations.Find(FormableId), out var result);
        Result = result;
    }
}
